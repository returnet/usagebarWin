using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UsageBar.Core.Config;
using UsageBar.Core.Json;
using UsageBar.Core.Logic;
using UsageBar.Core.Models;
using UsageBar.Core.SystemUtil;

namespace UsageBar.Core.Collectors
{
    public sealed class ClaudeCollector
    {
        public const int LiveTimeoutSeconds = 10;
        public const int PlanTimeoutSeconds = 4;
        private const int SnapshotByteLimit = 1048576;
        private const int HistoryByteLimit = 4000000;
        private const double SignedOutCooldownSeconds = 900.0;

        private static readonly Regex MaxTierRegex = new Regex(
            @"^(?:default[_ -])?(?:claude[_ -])?max[_ -]?(5|20)x$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex MaxSuffixRegex = new Regex(
            @"^(5|20)x$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private readonly AppPaths _paths;
        private readonly IToolDiscovery _discovery;

        public ClaudeCollector(AppPaths paths, IToolDiscovery discovery)
        {
            _paths = paths;
            _discovery = discovery;
        }

        public ResolvedCommand ResolveActiveCommand(double nowE)
        {
            ResolvedCommand cmd = _discovery.ResolveCommand("claude");
            if (cmd == null) return null;
            if (!cmd.IsBundledApp) return cmd;

            try
            {
                string marker = _paths.ClaudeAppSignedOutMarker;
                if (File.Exists(marker))
                {
                    double age = nowE - AtomicFile.ToEpoch(File.GetLastWriteTimeUtc(marker));
                    if (Math.Abs(age) < SignedOutCooldownSeconds)
                    {
                        return null;
                    }
                }
            }
            catch { }
            return cmd;
        }

        public List<UsageRow> CollectLive(ResolvedCommand cmd, double nowE)
        {
            List<UsageRow> rows = new List<UsageRow>();
            if (cmd == null || string.IsNullOrEmpty(cmd.ExecutablePath)) return rows;

            try
            {
                Dictionary<string, object> keep = new Dictionary<string, object>(StringComparer.Ordinal);
                string args = JobObjectProcess.JoinArgs(
                    "-p", "/usage",
                    "--safe-mode",
                    "--no-session-persistence",
                    "--verbose",
                    "--output-format", "stream-json");

                ProcessResult res = JobObjectProcess.RunCommand(
                    cmd.ExecutablePath,
                    args,
                    _paths.CacheDir,
                    LiveTimeoutSeconds,
                    JobObjectProcess.DefaultMaxStdoutBytes,
                    line =>
                    {
                        if (line.IndexOf("\"usage_report\"", StringComparison.Ordinal) < 0) return false;
                        ExtractUsageReportLimits(line, keep);
                        return false;
                    });

                if (res.ExitCode == 0 && keep.Count > 0)
                {
                    string[] keys = new[] { "session", "weekly_all" };
                    string[] labels = new[] { "5h", "7d" };
                    for (int i = 0; i < keys.Length; i++)
                    {
                        Dictionary<string, object> win;
                        if (JsonCodec.TryGetObject(keep, keys[i], out win))
                        {
                            object percentObj = JsonCodec.DictValue(win, "percent");
                            string resetStr;
                            double? resetE = JsonCodec.TryGetString(win, "resets_at", out resetStr)
                                ? RowModel.IsoToEpoch(resetStr)
                                : null;
                            UsageRow r = RowModel.MakeRow("Claude", labels[i], percentObj, resetE, nowE, nowE);
                            if (r.Error.Length == 0) rows.Add(r);
                        }
                    }
                }
            }
            catch
            {
                rows.Clear();
            }

            if (rows.Count == 0 && cmd.IsBundledApp)
            {
                try
                {
                    _paths.EnsureDirectories();
                    File.WriteAllText(_paths.ClaudeAppSignedOutMarker, "");
                }
                catch { }
            }
            return rows;
        }

        private static void ExtractUsageReportLimits(string line, Dictionary<string, object> keep)
        {
            Dictionary<string, object> ev = JsonCodec.TryParse(line) as Dictionary<string, object>;
            Dictionary<string, object> report;
            if (!JsonCodec.TryGetObject(ev, "usage_report", out report)) return;
            Dictionary<string, object> rateLimits;
            if (!JsonCodec.TryGetObject(report, "rate_limits", out rateLimits)) return;
            List<object> limits;
            if (!JsonCodec.TryGetArray(rateLimits, "limits", out limits)) return;

            for (int i = 0; i < limits.Count; i++)
            {
                Dictionary<string, object> limit = limits[i] as Dictionary<string, object>;
                string kind;
                if (!JsonCodec.TryGetString(limit, "kind", out kind)) continue;
                if (kind != "session" && kind != "weekly_all") continue;
                Dictionary<string, object> entry = new Dictionary<string, object>(StringComparer.Ordinal);
                entry["percent"] = JsonCodec.DictValue(limit, "percent");
                entry["resets_at"] = JsonCodec.DictValue(limit, "resets_at");
                keep[kind] = entry;
            }
        }

        public List<UsageRow> CollectStored(double nowE)
        {
            List<UsageRow> snapRows = CollectSnapshot(_paths.ClaudeSnapshotPath, nowE);
            bool usable = snapRows.Count > 0 && snapRows[0].Error.Length == 0 && snapRows[0].Age >= 0;
            if (usable && snapRows[0].Age <= 600.0)
            {
                return snapRows;
            }

            string historyPath = _discovery.FindClaudeHistoryPath();
            List<UsageRow> appRows = CollectAppHistory(historyPath, nowE);
            if (appRows.Count == 0)
            {
                if (snapRows.Count > 0 && snapRows[0].Absent && _discovery.HasClaudeDesktopApp())
                {
                    return Failed("no_data");
                }
                return snapRows;
            }
            if (usable && snapRows[0].Age <= appRows[0].Age)
            {
                return snapRows;
            }
            return appRows;
        }

        public List<UsageRow> CollectSnapshot(string snapshotPath, double nowE)
        {
            bool hasCli = !string.IsNullOrEmpty(_discovery.FindCli("claude"));
            if (!hasCli)
            {
                return new List<UsageRow> { RowModel.AbsentRow("Claude") };
            }

            Dictionary<string, object> limitsObj;
            double captured;
            try
            {
                string raw = AtomicFile.ReadLimitedUtf8(snapshotPath, SnapshotByteLimit);
                if (raw == null)
                {
                    return Failed("no_snapshot");
                }
                Dictionary<string, object> root = JsonCodec.Parse(raw) as Dictionary<string, object>;
                if (root == null) throw new InvalidOperationException("invalid snapshot");
                if (!JsonCodec.TryGetObject(root, "rate_limits", out limitsObj))
                    throw new InvalidOperationException("missing rate_limits");
                if (!JsonCodec.TryGetDouble(root, "captured_at", out captured))
                    throw new InvalidOperationException("missing captured_at");
            }
            catch
            {
                return Failed("unreadable_snapshot");
            }

            List<UsageRow> rows = new List<UsageRow>();
            string[] keys = new[] { "five_hour", "seven_day" };
            string[] labels = new[] { "5h", "7d" };
            for (int i = 0; i < keys.Length; i++)
            {
                Dictionary<string, object> win;
                if (JsonCodec.TryGetObject(limitsObj, keys[i], out win))
                {
                    object usedObj = JsonCodec.DictValue(win, "used_percentage");
                    object resetObj = JsonCodec.DictValue(win, "resets_at");
                    rows.Add(RowModel.MakeRow("Claude", labels[i], usedObj, resetObj, captured, nowE));
                }
            }
            if (rows.Count == 0)
            {
                return Failed("no_data");
            }
            return rows;
        }

        private static List<UsageRow> Failed(string code)
        {
            return new List<UsageRow> { RowModel.ErrorRow("Claude", code, "") };
        }

        public List<UsageRow> CollectAppHistory(string historyPath, double nowE)
        {
            List<UsageRow> rows = new List<UsageRow>();
            if (string.IsNullOrEmpty(historyPath)) return rows;
            try
            {
                string raw = AtomicFile.ReadLimitedUtf8(historyPath, HistoryByteLimit);
                if (raw == null) return rows;
                Dictionary<string, object> root = JsonCodec.Parse(raw) as Dictionary<string, object>;
                List<object> samples;
                if (!JsonCodec.TryGetArray(root, "samples", out samples) || samples.Count == 0) return rows;
                Dictionary<string, object> sample = samples[samples.Count - 1] as Dictionary<string, object>;
                double tMs;
                if (!JsonCodec.TryGetDouble(sample, "t", out tMs)) return rows;
                double captured = tMs / 1000.0;
                double sampleAge = nowE - captured;
                if (sampleAge < 0) return rows;

                Dictionary<string, object> u;
                if (!JsonCodec.TryGetObject(sample, "u", out u)) return rows;

                string[] keys = new[] { "fh", "sd" };
                string[] labels = new[] { "5h", "7d" };
                double[] lens = new[] { 18000.0, 604800.0 };
                for (int i = 0; i < keys.Length; i++)
                {
                    object usedObj = JsonCodec.DictValue(u, keys[i]);
                    if (usedObj != null && sampleAge < lens[i])
                    {
                        UsageRow r = RowModel.MakeRow("Claude", labels[i], usedObj, null, captured, nowE);
                        if (r.Error.Length == 0) rows.Add(r);
                    }
                }
            }
            catch
            {
                return new List<UsageRow>();
            }
            return rows;
        }

        public string FetchPlan(double nowE)
        {
            ResolvedCommand cmd = ResolveActiveCommand(nowE);
            if (cmd == null) return "";
            try
            {
                ProcessResult res = JobObjectProcess.RunCommand(
                    cmd.ExecutablePath,
                    JobObjectProcess.JoinArgs("auth", "status", "--json"),
                    _paths.CacheDir,
                    PlanTimeoutSeconds);
                if (res.ExitCode != 0 || string.IsNullOrEmpty(res.Stdout)) return "";
                Dictionary<string, object> dict = JsonCodec.TryParse(res.Stdout) as Dictionary<string, object>;
                if (dict == null) return "";

                string sub = "";
                string tier = "";
                string tmp;
                if (JsonCodec.TryGetString(dict, "subscriptionType", out tmp)) sub = tmp.ToLowerInvariant();
                if (JsonCodec.TryGetString(dict, "planTier", out tmp)) tier = tmp.ToLowerInvariant();

                string name = sub.Length > 0 ? sub : tier;
                string[] check = new[] { tier, sub };
                for (int i = 0; i < check.Length; i++)
                {
                    Match m = MaxTierRegex.Match(check[i]);
                    if (m.Success)
                    {
                        name = "max " + m.Groups[1].Value + "x";
                        break;
                    }
                    if (sub == "max")
                    {
                        Match sm = MaxSuffixRegex.Match(check[i]);
                        if (sm.Success)
                        {
                            name = "max " + sm.Groups[1].Value + "x";
                            break;
                        }
                    }
                }
                return RowModel.ValidPlan(name);
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// Keeps previously published Claude rows when they are newer than what was just read.
        /// Also carries forward the last 5h row when a snapshot drops five_hour after reset.
        /// </summary>
        public static List<UsageRow> KeepClaudeRows(List<UsageRow> rowList, string cachePath, double nowE)
        {
            if (rowList == null || rowList.Count == 0) return rowList;
            UsageRow first = rowList[0];
            if (first.Agent != "Claude" || first.Absent) return rowList;
            if (first.Error.Length == 0 && first.Label == "5h" && first.Age == 0) return rowList;

            Dictionary<string, object> prevCache = null;
            try
            {
                string raw = AtomicFile.ReadLimitedUtf8(cachePath, RowModel.CacheByteLimit);
                if (raw != null) prevCache = JsonCodec.TryParse(raw) as Dictionary<string, object>;
            }
            catch { }
            if (prevCache == null) return rowList;

            double prevUpdated;
            if (!JsonCodec.TryGetDouble(prevCache, "updated", out prevUpdated)) return rowList;
            List<object> prevRows;
            if (!JsonCodec.TryGetArray(prevCache, "rows", out prevRows)) return rowList;

            List<UsageRow> keptRows = new List<UsageRow>();
            List<UsageRow> keptSession = new List<UsageRow>();
            double keptCapture = -1;

            for (int i = 0; i < prevRows.Count; i++)
            {
                Dictionary<string, object> oldRow = prevRows[i] as Dictionary<string, object>;
                string agent, err;
                if (JsonCodec.TryGetString(oldRow, "agent", out agent) && agent == "Claude" &&
                    (!JsonCodec.TryGetString(oldRow, "error", out err) || err.Length == 0))
                {
                    double? captured = null;
                    double snapshotAge;
                    if (JsonCodec.TryGetDouble(oldRow, "age", out snapshotAge) && snapshotAge >= 0)
                    {
                        captured = prevUpdated - snapshotAge;
                    }
                    string lbl = "";
                    JsonCodec.TryGetString(oldRow, "label", out lbl);
                    object usedObj = JsonCodec.DictValue(oldRow, "used");
                    object resetObj = JsonCodec.DictValue(oldRow, "reset");

                    UsageRow keptRow = RowModel.MakeRow("Claude", lbl, usedObj, resetObj, captured, nowE);
                    if (keptRow.Error.Length == 0)
                    {
                        keptRows.Add(keptRow);
                        if (keptRow.Age >= 0 && captured.HasValue) keptCapture = captured.Value;
                        if (keptRow.Label == "5h" && keptRow.Reset > 0)
                        {
                            keptSession.Clear();
                            keptSession.Add(keptRow);
                        }
                    }
                }
            }

            double newCapture = -1;
            if (first.Error.Length == 0 && first.Age >= 0) newCapture = nowE - first.Age;

            if (keptRows.Count > 0 && keptCapture > newCapture + 1.0)
            {
                for (int i = 0; i < rowList.Count; i++)
                {
                    if (rowList[i].Agent != "Claude") keptRows.Add(rowList[i]);
                }
                return keptRows;
            }

            if (first.Label == "7d" && first.Error.Length == 0 && keptSession.Count > 0)
            {
                List<UsageRow> merged = new List<UsageRow>(keptSession);
                merged.AddRange(rowList);
                return merged;
            }

            return rowList;
        }
    }
}
