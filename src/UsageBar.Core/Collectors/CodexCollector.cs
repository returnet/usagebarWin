using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UsageBar.Core.Config;
using UsageBar.Core.Json;
using UsageBar.Core.Logic;
using UsageBar.Core.Models;
using UsageBar.Core.SystemUtil;

namespace UsageBar.Core.Collectors
{
    public sealed class CodexCollector
    {
        public const int LiveTimeoutSeconds = 20;
        public const int LogTailLimitBytes = 2000000;
        public const int LogTimeoutSeconds = 5;

        private readonly AppPaths _paths;
        private readonly IToolDiscovery _discovery;

        public CodexCollector(AppPaths paths, IToolDiscovery discovery)
        {
            _paths = paths;
            _discovery = discovery;
        }

        public static string RpcRequestsPayload()
        {
            return
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"usagebar\",\"version\":\"0.1\"}}}\n" +
                "{\"jsonrpc\":\"2.0\",\"method\":\"initialized\",\"params\":{}}\n" +
                "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"account/rateLimits/read\",\"params\":{}}\n";
        }

        public Dictionary<string, object> CollectLiveLimits(ResolvedCommand cmd)
        {
            if (cmd == null || string.IsNullOrEmpty(cmd.ExecutablePath)) return null;
            try
            {
                ProcessResult res = JobObjectProcess.RunRpcCommand(
                    cmd.ExecutablePath,
                    "app-server",
                    _paths.CacheDir,
                    LiveTimeoutSeconds,
                    RpcRequestsPayload(),
                    IsRateLimitsReply);

                if (res.ExitCode != 0 || string.IsNullOrEmpty(res.Stdout)) return null;
                Dictionary<string, object> msg = JsonCodec.TryParse(res.Stdout) as Dictionary<string, object>;
                if (msg == null) return null;
                if (JsonCodec.DictValue(msg, "error") != null) return null;
                Dictionary<string, object> resultObj;
                if (!JsonCodec.TryGetObject(msg, "result", out resultObj)) return null;
                Dictionary<string, object> rateLimits;
                if (!JsonCodec.TryGetObject(resultObj, "rateLimits", out rateLimits)) return null;
                return rateLimits;
            }
            catch
            {
                return null;
            }
        }

        public static bool IsRateLimitsReply(string line)
        {
            if (string.IsNullOrEmpty(line)) return false;
            Dictionary<string, object> msg = JsonCodec.TryParse(line) as Dictionary<string, object>;
            if (msg == null) return false;
            double id;
            if (!JsonCodec.TryGetDouble(msg, "id", out id) || id != 2.0) return false;
            if (msg.ContainsKey("method")) return false;
            return msg.ContainsKey("result") || msg.ContainsKey("error");
        }

        public List<UsageRow> Collect(double nowE, Dictionary<string, object> liveLimits)
        {
            ResolvedCommand cmd = _discovery.ResolveCommand("codex");
            if (cmd == null)
            {
                return new List<UsageRow> { RowModel.AbsentRow("Codex") };
            }

            List<UsageRow> liveRows = new List<UsageRow>();
            if (liveLimits != null)
            {
                liveRows = RowsFromLimits(liveLimits, nowE);
                if (HasQuotaWindow(liveRows)) return liveRows;
            }

            List<UsageRow> logRows = CollectFromLogs(nowE);
            if (logRows.Count > 0) return logRows;
            if (liveRows.Count > 0) return liveRows;
            return new List<UsageRow> { RowModel.ErrorRow("Codex", "no_data", "") };
        }

        public static List<UsageRow> RowsFromLimits(Dictionary<string, object> lims, double nowE)
        {
            return WindowRows(lims, "usedPercent", "windowDurationMins", "resetsAt", nowE, nowE);
        }

        public static List<UsageRow> WindowRows(
            Dictionary<string, object> lims,
            string usedKey,
            string minsKey,
            string resetKey,
            double captured,
            double nowE)
        {
            List<UsageRow> rows = new List<UsageRow>();
            string[] names = new[] { "primary", "secondary" };
            for (int i = 0; i < names.Length; i++)
            {
                Dictionary<string, object> win;
                if (JsonCodec.TryGetObject(lims, names[i], out win))
                {
                    object usedObj = JsonCodec.DictValue(win, usedKey);
                    object minsObj = JsonCodec.DictValue(win, minsKey);
                    object resetObj = JsonCodec.DictValue(win, resetKey);
                    string lbl = RowModel.WindowLabel(minsObj);
                    if (lbl != null)
                    {
                        rows.Add(RowModel.MakeRow("Codex", lbl, usedObj, resetObj, captured, nowE));
                    }
                    else
                    {
                        rows.Add(RowModel.ErrorRow("Codex", "read_failed", "invalid_window"));
                    }
                }
            }

            if (rows.Count == 2 && rows[0].Label == "7d")
            {
                UsageRow tmp = rows[0];
                rows[0] = rows[1];
                rows[1] = tmp;
            }

            if (rows.Count > 0)
            {
                string planName = "";
                string rawPlan;
                if (JsonCodec.TryGetString(lims, "planType", out rawPlan) ||
                    JsonCodec.TryGetString(lims, "plan_type", out rawPlan))
                {
                    planName = RowModel.ValidPlan(rawPlan);
                }
                if (planName.Length > 0)
                {
                    rows[0].Plan = planName;
                }
            }
            return rows;
        }

        public List<UsageRow> CollectFromLogs(double nowE)
        {
            string root = Path.Combine(_paths.HomeDir, ".codex", "sessions");
            if (!Directory.Exists(root)) return new List<UsageRow>();

            double deadline = AtomicFile.MonotonicSeconds() + LogTimeoutSeconds;
            List<FileInfo> rolloutFiles = new List<FileInfo>();
            bool readFailed = false;
            try
            {
                CollectRolloutFiles(root, 0, rolloutFiles, ref readFailed);
            }
            catch
            {
                readFailed = true;
            }

            rolloutFiles.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
            int count = Math.Min(5, rolloutFiles.Count);

            double? bestEpoch = null;
            List<UsageRow> bestRows = new List<UsageRow>();

            for (int i = 0; i < count; i++)
            {
                if (AtomicFile.MonotonicSeconds() >= deadline) break;
                try
                {
                    string[] lines = ReadTailCompleteLines(rolloutFiles[i].FullName, LogTailLimitBytes);
                    for (int j = lines.Length - 1; j >= 0; j--)
                    {
                        string line = lines[j];
                        if (line.IndexOf("token_count", StringComparison.Ordinal) < 0) continue;
                        Dictionary<string, object> ev = JsonCodec.TryParse(line) as Dictionary<string, object>;
                        if (ev == null) continue;
                        Dictionary<string, object> payload;
                        if (!JsonCodec.TryGetObject(ev, "payload", out payload)) continue;
                        string type;
                        if (!JsonCodec.TryGetString(payload, "type", out type) || type != "token_count") continue;
                        Dictionary<string, object> rateLimits;
                        if (!JsonCodec.TryGetObject(payload, "rate_limits", out rateLimits)) continue;
                        string ts;
                        if (!JsonCodec.TryGetString(ev, "timestamp", out ts)) continue;
                        double? eventEpoch = RowModel.IsoToEpoch(ts);
                        if (!eventEpoch.HasValue) continue;
                        if (bestEpoch.HasValue && eventEpoch.Value <= bestEpoch.Value) continue;

                        List<UsageRow> candidate = WindowRows(rateLimits, "used_percent", "window_minutes", "resets_at", eventEpoch.Value, nowE);
                        if (HasQuotaWindow(candidate))
                        {
                            bestEpoch = eventEpoch.Value;
                            bestRows = candidate;
                        }
                    }
                }
                catch
                {
                    readFailed = true;
                }
            }

            if (bestRows.Count == 0 && readFailed)
            {
                return new List<UsageRow> { RowModel.ErrorRow("Codex", "read_failed", "") };
            }
            return bestRows;
        }

        /// <summary>Appends rollout-*.jsonl files from the sessions/yyyy/mm/dd layout.</summary>
        public static void CollectRolloutFiles(string dir, int depth, List<FileInfo> results, ref bool readFailed)
        {
            if (depth == 3)
            {
                try
                {
                    string[] files = Directory.GetFiles(dir, "rollout-*.jsonl");
                    for (int i = 0; i < files.Length; i++)
                    {
                        results.Add(new FileInfo(files[i]));
                    }
                }
                catch { readFailed = true; }
                return;
            }

            string[] subDirs;
            try
            {
                subDirs = Directory.GetDirectories(dir);
            }
            catch
            {
                readFailed = true;
                return;
            }
            for (int i = 0; i < subDirs.Length; i++)
            {
                CollectRolloutFiles(subDirs[i], depth + 1, results, ref readFailed);
            }
        }

        private static string[] ReadTailCompleteLines(string path, int limit)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long size = fs.Length;
                bool partial = size > limit;
                long wanted = partial ? (long)limit + 1L : size;
                if (wanted == 0) return new string[0];
                fs.Seek(size - wanted, SeekOrigin.Begin);
                byte[] buf = new byte[wanted];
                int offset = 0;
                while (offset < buf.Length)
                {
                    int n = fs.Read(buf, offset, buf.Length - offset);
                    if (n == 0) break;
                    offset += n;
                }
                string text = Encoding.UTF8.GetString(buf, 0, offset).Replace("\r\n", "\n");
                string[] lines = text.Split('\n');
                int start = partial ? 1 : 0;
                int end = lines.Length - 1; // exclude unterminated final chunk
                if (end <= start) return new string[0];
                string[] complete = new string[end - start];
                Array.Copy(lines, start, complete, 0, end - start);
                return complete;
            }
        }

        public static bool HasQuotaWindow(IList<UsageRow> rows)
        {
            if (rows == null) return false;
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].State != "error") return true;
            }
            return false;
        }
    }
}
