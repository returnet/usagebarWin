using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UsageBar.Core.Collectors;
using UsageBar.Core.Json;
using UsageBar.Core.Logic;
using UsageBar.Core.SystemUtil;

namespace UsageBar.Core.Accounting
{
    public sealed class ScanResult
    {
        public double ApiUsd = -1;
        public string LogPlan = "";
        public bool LowerBound;
        public bool Calculating;
    }

    public static class UsageScanner
    {
        private static readonly Regex TimestampFieldRegex = new Regex(
            "\"timestamp\"\\s*:\\s*\"([^\"]+)\"",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex ClaudeAssistantRegex = new Regex(
            "\"type\"\\s*:\\s*\"assistant\"",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex CodexEventRegex = new Regex(
            "\"type\"\\s*:\\s*\"(?:turn_context|token_count)\"",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex PlanShapeRegex = new Regex(
            @"^[A-Za-z0-9][A-Za-z0-9_.-]{0,99}$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex OtherQuotaModelRegex = new Regex(
            @"^(?:claude|gpt)-",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private sealed class FileState
        {
            public long Size;
            public long MtimeTicks;
            public long Offset;
            public string Anchor = "";
            public string Model = "?";
            public string Previous = "";
            public double PlanTime;
            public string Plan = "";
            public HashSet<double> Incomplete = new HashSet<double>();
            public List<string> Events = new List<string>();
        }

        private sealed class UniqueEvent
        {
            public double Time;
            public string Model;
            public long N0, N1, N2, N3, N4;
        }

        public static ScanResult Scan(string agentName, string homeDir, string statePath, double startE, double nowE, double budgetSeconds)
        {
            bool isClaude = agentName == "Claude";
            bool isAgy = agentName == "Agy";
            double deadline = AtomicFile.MonotonicSeconds() + budgetSeconds;
            double since = Math.Floor(nowE - RowModel.WeekSeconds);
            if (startE < since) since = Math.Floor(startE);

            Dictionary<string, FileState> files = RestoreState(statePath, agentName, since);
            Dictionary<string, string> paths = new Dictionary<string, string>(StringComparer.Ordinal);
            HashSet<string> seenAgyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool incomplete = false;
            bool lower = false;

            FindLogs(agentName, homeDir, AtomicFile.UnixEpoch.AddSeconds(since), paths, seenAgyNames, ref lower);
            PruneState(files, paths, seenAgyNames, isAgy);

            List<string> sortedKeys = new List<string>(paths.Keys);
            sortedKeys.Sort(StringComparer.Ordinal);

            for (int i = 0; i < sortedKeys.Count && !incomplete; i++)
            {
                if (AtomicFile.MonotonicSeconds() >= deadline)
                {
                    incomplete = true;
                    break;
                }

                string key = sortedKeys[i];
                try
                {
                    if (isAgy) UpdateAgyState(files, key, paths[key], since);
                    else incomplete = !UpdateJsonlState(files, key, paths[key], isClaude, since, nowE, deadline);
                }
                catch
                {
                    files.Remove(key);
                    lower = true;
                }
            }

            // Build checksummed state file and aggregate unique events
            StringBuilder body = new StringBuilder();
            body.Append(((long)since).ToString(CultureInfo.InvariantCulture));
            body.Append('\n');

            string bestPlan = "";
            double bestPlanTime = 0;
            Dictionary<string, UniqueEvent> unique = new Dictionary<string, UniqueEvent>(StringComparer.Ordinal);

            List<string> finalKeys = new List<string>(files.Keys);
            finalKeys.Sort(StringComparer.Ordinal);
            for (int i = 0; i < finalKeys.Count; i++)
            {
                string key = finalKeys[i];
                FileState f = files[key];

                List<double> badSorted = new List<double>(f.Incomplete);
                badSorted.Sort();
                string[] bad = new string[badSorted.Count];
                for (int b = 0; b < badSorted.Count; b++)
                {
                    double t = badSorted[b];
                    if (t >= startE && t <= nowE) lower = true;
                    bad[b] = t.ToString("R", CultureInfo.InvariantCulture);
                }

                // Column order must match RestoreState.
                body.Append(string.Join("\t", new[]
                {
                    "F",
                    key,
                    f.Size.ToString(CultureInfo.InvariantCulture),
                    f.MtimeTicks.ToString(CultureInfo.InvariantCulture),
                    f.Offset.ToString(CultureInfo.InvariantCulture),
                    f.Anchor,
                    f.Model,
                    f.Previous,
                    f.PlanTime.ToString("R", CultureInfo.InvariantCulture),
                    f.Plan,
                    string.Join(",", bad)
                }));
                body.Append('\n');

                if (isAgy && f.Model == "?") lower = true;
                if (f.PlanTime > bestPlanTime)
                {
                    bestPlanTime = f.PlanTime;
                    bestPlan = f.Plan;
                }

                foreach (string evLine in f.Events)
                {
                    body.Append(evLine);
                    body.Append('\n');
                    if (!incomplete) AddUniqueEvent(unique, evLine, startE, nowE);
                }
            }

            try
            {
                string bodyText = body.ToString();
                string checksum = AtomicFile.ToSafeSha256Hex(bodyText);
                AtomicFile.WriteAllTextAtomic(statePath, checksum + "\n" + bodyText);
            }
            catch { }

            double sumMicroUsd = 0;
            foreach (UniqueEvent ue in unique.Values)
            {
                ModelPrice price = PricingTable.Get(ue.Model);
                if (price == null)
                {
                    lower = true;
                    continue;
                }
                sumMicroUsd += price.CalculateMicroUsd(ue.N0, ue.N1, ue.N2, ue.N3, ue.N4);
            }

            ScanResult res = new ScanResult();
            res.ApiUsd = incomplete ? -1 : sumMicroUsd / 1e6;
            res.LogPlan = bestPlan;
            res.LowerBound = lower;
            res.Calculating = incomplete;
            return res;
        }

        // Fills paths (key = hex of the path) with logs touched since sinceUtc.
        private static void FindLogs(string agentName, string homeDir, DateTime sinceUtc, Dictionary<string, string> paths, HashSet<string> seenAgyNames, ref bool lower)
        {
            string[] roots;
            if (agentName == "Agy")
            {
                roots = new[]
                {
                    Path.Combine(homeDir, ".gemini", "antigravity-cli", "conversations"),
                    Path.Combine(homeDir, ".gemini", "antigravity", "conversations")
                };
            }
            else if (agentName == "Claude")
            {
                roots = new[] { Path.Combine(homeDir, ".claude", "projects") };
            }
            else
            {
                roots = new[] { Path.Combine(homeDir, ".codex", "sessions") };
            }

            foreach (string root in roots)
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    if (agentName == "Agy")
                    {
                        foreach (string p in Directory.GetFiles(root, "*.db", SearchOption.TopDirectoryOnly))
                        {
                            FileInfo fi = new FileInfo(p);
                            if (IsReparsePoint(fi)) continue;
                            string walPath = p + "-wal";
                            DateTime walTime = File.Exists(walPath) ? File.GetLastWriteTimeUtc(walPath) : DateTime.MinValue;
                            if (fi.LastWriteTimeUtc < sinceUtc && walTime < sinceUtc) continue;
                            if (!seenAgyNames.Add(Path.GetFileName(p))) continue; // CLI folder wins
                            paths[HexEncode(p)] = p;
                        }
                    }
                    else if (agentName == "Claude")
                    {
                        EnumerateClaudeJsonl(root, sinceUtc, paths, ref lower);
                    }
                    else
                    {
                        List<FileInfo> rollouts = new List<FileInfo>();
                        CodexCollector.CollectRolloutFiles(root, 0, rollouts, ref lower);
                        foreach (FileInfo fi in rollouts) AddIfRecent(fi, sinceUtc, paths);
                    }
                }
                catch
                {
                    lower = true;
                }
            }
        }

        // Drop deleted logs that have no remaining events/incomplete markers.
        private static void PruneState(Dictionary<string, FileState> files, Dictionary<string, string> paths, HashSet<string> seenAgyNames, bool isAgy)
        {
            foreach (string key in new List<string>(files.Keys))
            {
                if (paths.ContainsKey(key)) continue;
                FileState f = files[key];
                // An Agy conversation that moved to the other folder replaces its old entry.
                if (isAgy && seenAgyNames.Contains(Path.GetFileName(HexDecode(key))))
                {
                    files.Remove(key);
                }
                else if (f.Events.Count == 0 && f.Incomplete.Count == 0)
                {
                    files.Remove(key);
                }
            }
        }

        // SQLite files are re-read whole whenever their signature changes or a WAL is pending.
        private static void UpdateAgyState(Dictionary<string, FileState> files, string key, string filePath, double since)
        {
            FileInfo fi = new FileInfo(filePath);
            string walPath = filePath + "-wal";
            bool hasWal = File.Exists(walPath) && new FileInfo(walPath).Length > 0;
            string sig = AtomicFile.ToSafeSha256Hex(fi.Length + ":" + fi.LastWriteTimeUtc.Ticks + ":" + fi.CreationTimeUtc.Ticks);

            FileState existing;
            if (files.TryGetValue(key, out existing) && existing.Anchor == sig && !hasWal) return;

            FileState fresh = new FileState();
            fresh.Anchor = hasWal ? "" : sig;
            fresh.Model = "";
            ScanAgyDb(filePath, fresh, since);
            files[key] = fresh;
        }

        // Reads lines appended since the last pass. False means the deadline passed mid-file.
        private static bool UpdateJsonlState(Dictionary<string, FileState> files, string key, string filePath, bool isClaude, double since, double nowE, double deadline)
        {
            using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long size = fs.Length;
                DateTime mtime = File.GetLastWriteTimeUtc(filePath);

                FileState f;
                bool needReset = !files.TryGetValue(key, out f)
                    || size < f.Size
                    || (size == f.Size && mtime.Ticks != f.MtimeTicks)
                    || f.Offset > size
                    || ComputeAnchor(fs, f.Offset) != f.Anchor;

                if (needReset)
                {
                    f = new FileState();
                    files[key] = f;
                }
                else if (f.Offset == size)
                {
                    f.MtimeTicks = mtime.Ticks;
                    return true;
                }

                f.Size = size;
                f.MtimeTicks = mtime.Ticks;
                fs.Seek(f.Offset, SeekOrigin.Begin);

                bool finished = true;
                byte[] lineBytes;
                while ((lineBytes = ReadCompleteLine(fs)) != null)
                {
                    RecordJsonlLine(f, Encoding.UTF8.GetString(lineBytes), isClaude, since, nowE, AtomicFile.ToEpoch(mtime));
                    f.Offset += lineBytes.Length;
                    if (AtomicFile.MonotonicSeconds() >= deadline)
                    {
                        finished = false;
                        break;
                    }
                }

                f.Anchor = ComputeAnchor(fs, f.Offset);
                return finished;
            }
        }

        // Event line: "time id model n0 n1 n2 n3 n4". The latest entry per id wins.
        private static void AddUniqueEvent(Dictionary<string, UniqueEvent> unique, string evLine, double startE, double nowE)
        {
            string[] parts = evLine.Split(' ');
            if (parts.Length != 8) return;
            double t;
            if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out t)) return;
            if (t < startE || t > nowE) return;

            string id = parts[1];
            UniqueEvent existing;
            if (unique.TryGetValue(id, out existing) && existing.Time > t) return;

            UniqueEvent ue = new UniqueEvent();
            ue.Time = t;
            ue.Model = parts[2];
            long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out ue.N0);
            long.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out ue.N1);
            long.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out ue.N2);
            long.TryParse(parts[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out ue.N3);
            long.TryParse(parts[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out ue.N4);
            unique[id] = ue;
        }

        private static void RecordJsonlLine(FileState f, string line, bool isClaude, double since, double nowE, double mtimeEpoch)
        {
            if (isClaude)
            {
                if (!ClaudeAssistantRegex.IsMatch(line) || line.IndexOf("\"usage\"", StringComparison.Ordinal) < 0) return;
            }
            else
            {
                if (!CodexEventRegex.IsMatch(line)) return;
            }

            Dictionary<string, object> ev = JsonCodec.TryParse(line) as Dictionary<string, object>;
            if (ev == null)
            {
                Match m = TimestampFieldRegex.Match(line);
                double? stamp = m.Success ? RowModel.IsoToEpoch(m.Groups[1].Value) : null;
                if (!isClaude && line.IndexOf("turn_context", StringComparison.Ordinal) >= 0) f.Model = "?";
                MarkIncomplete(f, stamp, since, nowE, mtimeEpoch);
                return;
            }

            string tsStr;
            double? t = JsonCodec.TryGetString(ev, "timestamp", out tsStr) ? RowModel.IsoToEpoch(tsStr) : null;

            string id;
            string model;
            long n0, n1, n2, n3, n4;

            if (isClaude)
            {
                string type;
                if (!JsonCodec.TryGetString(ev, "type", out type) || type != "assistant") return;
                Dictionary<string, object> msg;
                if (!JsonCodec.TryGetObject(ev, "message", out msg))
                {
                    MarkIncomplete(f, t, since, nowE, mtimeEpoch);
                    return;
                }
                if (!JsonCodec.TryGetString(msg, "model", out model)) model = "?";
                if (model == "<synthetic>") return;
                if (!t.HasValue)
                {
                    MarkIncomplete(f, null, since, nowE, mtimeEpoch);
                    return;
                }
                if (t.Value < since) return;

                Dictionary<string, object> usage;
                if (!JsonCodec.TryGetObject(msg, "usage", out usage))
                {
                    MarkIncomplete(f, t, since, nowE, mtimeEpoch);
                    return;
                }

                long inputTokens, cacheCreate, cacheRead, outputTokens;
                if (!TryGetNonNegInt(usage, "input_tokens", out inputTokens) ||
                    !TryGetNonNegInt(usage, "cache_creation_input_tokens", out cacheCreate) ||
                    !TryGetNonNegInt(usage, "cache_read_input_tokens", out cacheRead) ||
                    !TryGetNonNegInt(usage, "output_tokens", out outputTokens))
                {
                    MarkIncomplete(f, t, since, nowE, mtimeEpoch);
                    return;
                }

                long write1h = 0;
                object creationRaw = JsonCodec.DictValue(usage, "cache_creation");
                if (creationRaw != null)
                {
                    Dictionary<string, object> creationObj = creationRaw as Dictionary<string, object>;
                    if (creationObj == null)
                    {
                        MarkIncomplete(f, t, since, nowE, mtimeEpoch);
                    }
                    else if (creationObj.ContainsKey("ephemeral_1h_input_tokens"))
                    {
                        if (!TryGetNonNegInt(creationObj, "ephemeral_1h_input_tokens", out write1h))
                        {
                            MarkIncomplete(f, t, since, nowE, mtimeEpoch);
                        }
                    }
                }
                if (write1h > cacheCreate) write1h = cacheCreate;

                object msgId = JsonCodec.DictValue(msg, "id");
                object reqId = JsonCodec.DictValue(ev, "requestId");
                if (msgId != null || reqId != null)
                {
                    id = AtomicFile.ToSafeSha256Hex(JsonCodec.Encode(new List<object> { msgId, reqId }, false));
                }
                else
                {
                    id = AtomicFile.ToSafeSha256Hex(line);
                }

                n0 = inputTokens;
                n1 = cacheCreate - write1h;
                n2 = write1h;
                n3 = cacheRead;
                n4 = outputTokens;
            }
            else
            {
                Dictionary<string, object> payload;
                if (!JsonCodec.TryGetObject(ev, "payload", out payload)) return;
                string evType;
                JsonCodec.TryGetString(ev, "type", out evType);
                if (evType == "turn_context")
                {
                    string ctxModel;
                    f.Model = (JsonCodec.TryGetString(payload, "model", out ctxModel) && PricingTable.Contains(ctxModel))
                        ? ctxModel
                        : "?";
                    return;
                }
                string pType;
                if (!JsonCodec.TryGetString(payload, "type", out pType) || pType != "token_count") return;

                Dictionary<string, object> limits;
                if (t.HasValue && JsonCodec.TryGetObject(payload, "rate_limits", out limits))
                {
                    string planType;
                    if (JsonCodec.TryGetString(limits, "plan_type", out planType) &&
                        PlanShapeRegex.IsMatch(planType) &&
                        t.Value >= f.PlanTime)
                    {
                        f.PlanTime = t.Value;
                        f.Plan = planType;
                    }
                }

                object infoRaw = JsonCodec.DictValue(payload, "info");
                if (infoRaw == null) return; // quota-only update
                Dictionary<string, object> info = infoRaw as Dictionary<string, object>;
                Dictionary<string, object> lastUsage;
                if (!t.HasValue || info == null || !JsonCodec.TryGetObject(info, "last_token_usage", out lastUsage))
                {
                    MarkIncomplete(f, t, since, nowE, mtimeEpoch);
                    return;
                }

                long inputTokens, cachedInput, outputTokens;
                if (!TryGetNonNegInt(lastUsage, "input_tokens", out inputTokens) ||
                    !TryGetNonNegInt(lastUsage, "cached_input_tokens", out cachedInput) ||
                    !TryGetNonNegInt(lastUsage, "output_tokens", out outputTokens))
                {
                    MarkIncomplete(f, t, since, nowE, mtimeEpoch);
                    return;
                }

                object totalUsage = JsonCodec.DictValue(info, "total_token_usage");
                string digest = totalUsage != null
                    ? AtomicFile.ToSafeSha256Hex(JsonCodec.EncodeCanonical(new List<object> { totalUsage }))
                    : "";
                if (digest.Length > 0 && digest == f.Previous) return;
                f.Previous = digest;
                if (t.Value < since) return;

                // At 100% of a quota window, requests with credits are billed outside the subscription.
                if (JsonCodec.TryGetObject(payload, "rate_limits", out limits))
                {
                    Dictionary<string, object> credits;
                    if (JsonCodec.TryGetObject(limits, "credits", out credits))
                    {
                        bool hasCredits = false, unlimited = false;
                        JsonCodec.TryGetBool(credits, "has_credits", out hasCredits);
                        JsonCodec.TryGetBool(credits, "unlimited", out unlimited);
                        if (hasCredits || unlimited)
                        {
                            string[] wins = new[] { "primary", "secondary" };
                            for (int w = 0; w < wins.Length; w++)
                            {
                                Dictionary<string, object> winObj;
                                double pct;
                                if (JsonCodec.TryGetObject(limits, wins[w], out winObj) &&
                                    JsonCodec.TryGetDouble(winObj, "used_percent", out pct) &&
                                    pct >= 100.0)
                                {
                                    return;
                                }
                            }
                        }
                    }
                }

                if (cachedInput > inputTokens)
                {
                    MarkIncomplete(f, t, since, nowE, mtimeEpoch);
                    return;
                }

                id = AtomicFile.ToSafeSha256Hex(JsonCodec.EncodeCanonical(new List<object> { t.Value, digest, lastUsage }));
                model = f.Model;
                n0 = inputTokens - cachedInput;
                n1 = 0;
                n2 = 0;
                n3 = cachedInput;
                n4 = outputTokens;
            }

            if (!PricingTable.Contains(model)) model = "?";
            f.Events.Add(string.Format(
                CultureInfo.InvariantCulture,
                "{0:R} {1} {2} {3} {4} {5} {6} {7}",
                t.Value, id, model, n0, n1, n2, n3, n4));
        }

        private static void ScanAgyDb(string path, FileState f, double since)
        {
            using (WinSqlite3 db = WinSqlite3.OpenReadOnly(path))
            {
                db.TryExec("BEGIN DEFERRED");
                try
                {
                    Dictionary<string, Queue<double>> timestamps = new Dictionary<string, Queue<double>>(StringComparer.Ordinal);
                    using (WinSqlite3.Statement steps = db.Prepare("SELECT metadata FROM steps WHERE metadata IS NOT NULL ORDER BY idx"))
                    {
                        while (steps.Step() == WinSqlite3.SQLITE_ROW)
                        {
                            byte[] raw = steps.GetBlob(0);
                            if (raw == null || raw.Length == 0) continue;
                            Dictionary<int, ProtoValue> step = ProtobufLite.ReadFields(raw, 1, 7, 9);
                            ProtoValue usageBytes;
                            if (!step.TryGetValue(9, out usageBytes) || usageBytes.Bytes == null) continue;
                            ProtoValue stampPv;
                            if (!step.TryGetValue(7, out stampPv) && !step.TryGetValue(1, out stampPv)) continue;
                            if (stampPv.Bytes == null) continue;
                            Dictionary<int, ProtoValue> stamp = ProtobufLite.ReadFields(stampPv.Bytes, 1, 2);
                            ProtoValue secPv;
                            if (!stamp.TryGetValue(1, out secPv) || secPv.Varint == 0) continue;
                            ProtoValue nanoPv;
                            double nanos = stamp.TryGetValue(2, out nanoPv) ? nanoPv.Varint / 1e9 : 0;
                            double ts = secPv.Varint + nanos;

                            string uKey = Convert.ToBase64String(usageBytes.Bytes);
                            Queue<double> q;
                            if (!timestamps.TryGetValue(uKey, out q))
                            {
                                q = new Queue<double>();
                                timestamps[uKey] = q;
                            }
                            q.Enqueue(ts);
                        }
                    }

                    using (WinSqlite3.Statement calls = db.Prepare("SELECT idx, data FROM gen_metadata ORDER BY idx"))
                    {
                        while (calls.Step() == WinSqlite3.SQLITE_ROW)
                        {
                            long idx = calls.GetInt64(0);
                            byte[] raw = calls.GetBlob(1);
                            if (raw == null || raw.Length == 0) continue;
                            Dictionary<int, ProtoValue> outer = ProtobufLite.ReadFields(raw, 1);
                            ProtoValue innerPv;
                            if (!outer.TryGetValue(1, out innerPv) || innerPv.Bytes == null) continue;
                            Dictionary<int, ProtoValue> call = ProtobufLite.ReadFields(innerPv.Bytes, 4, 19);
                            ProtoValue uPv;
                            if (!call.TryGetValue(4, out uPv) || uPv.Bytes == null) continue;
                            Dictionary<int, ProtoValue> u = ProtobufLite.ReadFields(uPv.Bytes, 2, 3, 4, 5);
                            long nIn = GetProtoLong(u, 2);
                            long nOut = GetProtoLong(u, 3);
                            long nUnknown = GetProtoLong(u, 4);
                            long nRead = GetProtoLong(u, 5);
                            if (nIn + nOut + nUnknown + nRead == 0) continue;

                            string uKey = Convert.ToBase64String(uPv.Bytes);
                            double ts = 0;
                            Queue<double> q;
                            if (timestamps.TryGetValue(uKey, out q) && q.Count > 0)
                            {
                                ts = q.Dequeue();
                            }

                            ProtoValue modelPv;
                            string model = call.TryGetValue(19, out modelPv) ? modelPv.AsUtf8String() : "";
                            if (OtherQuotaModelRegex.IsMatch(model)) continue;
                            if (ts <= 0)
                            {
                                f.Model = "?";
                                continue;
                            }
                            if (ts < since) continue;
                            if (!PricingTable.Contains(model)) model = "?";

                            string id = AtomicFile.ToSafeSha256Hex(path + ":" + idx.ToString(CultureInfo.InvariantCulture));
                            f.Events.Add(string.Format(CultureInfo.InvariantCulture, "{0:R} {1} {2} {3} 0 0 {4} {5}", ts, id, model, nIn, nRead, nOut));
                            if (nUnknown > 0)
                            {
                                f.Events.Add(string.Format(CultureInfo.InvariantCulture, "{0:R} {1}u ? 0 0 0 0 0", ts, id));
                            }
                        }
                    }
                }
                finally
                {
                    db.TryExec("ROLLBACK");
                }
            }
        }

        private static long GetProtoLong(Dictionary<int, ProtoValue> d, int fieldId)
        {
            ProtoValue pv;
            return d.TryGetValue(fieldId, out pv) ? (long)pv.Varint : 0;
        }

        private static void MarkIncomplete(FileState f, double? t, double since, double nowE, double mtimeEpoch)
        {
            double val = t.HasValue ? t.Value : Math.Min(mtimeEpoch + 1.0, nowE);
            if (val >= since) f.Incomplete.Add(val);
        }

        private static bool TryGetNonNegInt(Dictionary<string, object> d, string key, out long value)
        {
            value = 0;
            double dv;
            if (!JsonCodec.TryGetDouble(d, key, out dv)) return false;
            if (dv < 0 || Math.Floor(dv) != dv) return false;
            value = (long)dv;
            return true;
        }

        private static Dictionary<string, FileState> RestoreState(string statePath, string agentName, double since)
        {
            Dictionary<string, FileState> saved = new Dictionary<string, FileState>(StringComparer.Ordinal);
            try
            {
                string raw = AtomicFile.ReadLimitedUtf8(statePath, 8 * 1024 * 1024);
                if (string.IsNullOrEmpty(raw)) return saved;
                int nl = raw.IndexOf('\n');
                if (nl < 0) return saved;
                string check = raw.Substring(0, nl);
                string body = raw.Substring(nl + 1);
                if (check != AtomicFile.ToSafeSha256Hex(body)) return saved;

                string[] lines = body.Split('\n');
                if (lines.Length == 0) return saved;
                double coverage;
                if (!double.TryParse(lines[0], NumberStyles.Float, CultureInfo.InvariantCulture, out coverage) || coverage > since)
                {
                    return saved;
                }

                FileState current = null;
                for (int i = 1; i < lines.Length; i++)
                {
                    string ln = lines[i];
                    if (ln.Length == 0) continue;
                    if (ln.StartsWith("F\t", StringComparison.Ordinal))
                    {
                        string[] cols = ln.Split('\t');
                        if (cols.Length != 11) return new Dictionary<string, FileState>(StringComparer.Ordinal);
                        FileState f = new FileState();
                        long.TryParse(cols[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out f.Size);
                        long.TryParse(cols[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out f.MtimeTicks);
                        long.TryParse(cols[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out f.Offset);
                        f.Anchor = cols[5];
                        f.Model = cols[6];
                        f.Previous = cols[7];
                        double.TryParse(cols[8], NumberStyles.Float, CultureInfo.InvariantCulture, out f.PlanTime);
                        f.Plan = cols[9];
                        if (agentName != "Codex" || !PlanShapeRegex.IsMatch(f.Plan))
                        {
                            f.PlanTime = 0;
                            f.Plan = "";
                        }
                        if (cols[10].Length > 0)
                        {
                            string[] bads = cols[10].Split(',');
                            for (int b = 0; b < bads.Length; b++)
                            {
                                double bt;
                                if (double.TryParse(bads[b], NumberStyles.Float, CultureInfo.InvariantCulture, out bt) && bt >= since)
                                {
                                    f.Incomplete.Add(bt);
                                }
                            }
                        }
                        saved[cols[1]] = f;
                        current = f;
                    }
                    else if (current != null)
                    {
                        string[] parts = ln.Split(' ');
                        if (parts.Length < 3) continue;
                        double et;
                        if (double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out et) && et >= since)
                        {
                            if (agentName == "Agy" && OtherQuotaModelRegex.IsMatch(parts[2])) continue;
                            current.Events.Add(ln);
                        }
                    }
                }
            }
            catch
            {
                return new Dictionary<string, FileState>(StringComparer.Ordinal);
            }
            return saved;
        }

        private static string ComputeAnchor(FileStream fs, long offset)
        {
            if (offset <= 0) return AtomicFile.ToSafeSha256Hex("");
            int len = offset < 4096 ? (int)offset : 4096;
            byte[] sample = new byte[len * 2];
            long savedPos = fs.Position;
            try
            {
                fs.Seek(0, SeekOrigin.Begin);
                ReadExact(fs, sample, 0, len);
                fs.Seek(offset - len, SeekOrigin.Begin);
                ReadExact(fs, sample, len, len);
            }
            finally
            {
                fs.Seek(savedPos, SeekOrigin.Begin);
            }
            using (SHA256 sha = SHA256.Create())
            {
                return AtomicFile.ToHex(sha.ComputeHash(sample));
            }
        }

        private static void ReadExact(Stream s, byte[] buf, int offset, int count)
        {
            int readTotal = 0;
            while (readTotal < count)
            {
                int n = s.Read(buf, offset + readTotal, count - readTotal);
                if (n == 0) break;
                readTotal += n;
            }
        }

        private static byte[] ReadCompleteLine(FileStream fs)
        {
            long start = fs.Position;
            using (MemoryStream ms = new MemoryStream())
            {
                int b;
                while ((b = fs.ReadByte()) >= 0)
                {
                    ms.WriteByte((byte)b);
                    if (b == '\n')
                    {
                        return ms.ToArray();
                    }
                }
            }
            // Unterminated final line: rewind so we re-read once completed.
            fs.Seek(start, SeekOrigin.Begin);
            return null;
        }

        private static void EnumerateClaudeJsonl(string dir, DateTime sinceUtc, Dictionary<string, string> paths, ref bool lower)
        {
            try
            {
                foreach (string file in Directory.GetFiles(dir, "*.jsonl"))
                {
                    AddIfRecent(new FileInfo(file), sinceUtc, paths);
                }
                foreach (string sub in Directory.GetDirectories(dir))
                {
                    EnumerateClaudeJsonl(sub, sinceUtc, paths, ref lower);
                }
            }
            catch
            {
                lower = true;
            }
        }

        private static void AddIfRecent(FileInfo fi, DateTime sinceUtc, Dictionary<string, string> paths)
        {
            if (IsReparsePoint(fi) || fi.LastWriteTimeUtc < sinceUtc) return;
            paths[HexEncode(fi.FullName)] = fi.FullName;
        }

        private static bool IsReparsePoint(FileInfo fi)
        {
            return (fi.Attributes & FileAttributes.ReparsePoint) != 0;
        }

        private static string HexEncode(string s)
        {
            return AtomicFile.ToHex(Encoding.UTF8.GetBytes(s));
        }

        private static string HexDecode(string hex)
        {
            if (string.IsNullOrEmpty(hex) || hex.Length % 2 != 0) return "";
            try
            {
                byte[] bytes = new byte[hex.Length / 2];
                for (int i = 0; i < bytes.Length; i++)
                {
                    bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
                }
                return Encoding.UTF8.GetString(bytes);
            }
            catch
            {
                return "";
            }
        }
    }
}
