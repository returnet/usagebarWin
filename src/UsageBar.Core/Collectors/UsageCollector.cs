using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UsageBar.Core.Accounting;
using UsageBar.Core.Config;
using UsageBar.Core.Json;
using UsageBar.Core.Logic;
using UsageBar.Core.Models;
using UsageBar.Core.SystemUtil;

namespace UsageBar.Core.Collectors
{
    public sealed class UsageCollector
    {
        private readonly AppPaths _paths;
        private readonly IToolDiscovery _discovery;
        private readonly SettingsStore _settingsStore;
        private readonly string _selfExePath;

        public UsageCollector(AppPaths paths, IToolDiscovery discovery, string selfExePath)
        {
            _paths = paths;
            _discovery = discovery;
            _settingsStore = new SettingsStore(paths);
            _selfExePath = selfExePath;
        }

        public string Run()
        {
            _paths.EnsureDirectories();
            string lockName = @"Local\UsageBar.FetchLock." + AtomicFile.ToSafeSha256Hex(_paths.CacheDir.ToLowerInvariant()).Substring(0, 16);
            bool acquired = false;
            Mutex mutex = new Mutex(false, lockName);
            try
            {
                try
                {
                    acquired = mutex.WaitOne(0, false);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }
                if (!acquired) return "busy";

                AgyPlanProbe.ClearOldProbes(_paths.CacheDir);
                AppSettings settings = _settingsStore.Load();
                double nowE = AtomicFile.NowEpoch();

                List<UsageRow> rows = CollectRows(settings, nowE);
                try
                {
                    rows = ClaudeCollector.KeepClaudeRows(rows, _paths.UsageCachePath, nowE);
                }
                catch { }
                try
                {
                    AddCosts(rows, settings, nowE);
                }
                catch { }

                PublishRows(rows, nowE);
                return "ok";
            }
            finally
            {
                if (acquired)
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }
                mutex.Dispose();
            }
        }

        public List<UsageRow> CollectRows(AppSettings settings, double nowE)
        {
            HashSet<string> hidden = new HashSet<string>(settings.HiddenAgents ?? new List<string>(), StringComparer.OrdinalIgnoreCase);

            ClaudeCollector claude = new ClaudeCollector(_paths, _discovery);
            CodexCollector codex = new CodexCollector(_paths, _discovery);
            AgyCollector agy = new AgyCollector(_paths, _discovery);

            Task<List<UsageRow>> claudeLiveTask = null;
            Task<Dictionary<string, object>> codexLiveTask = null;
            Task<ProcessResult> agyCliTask = null;

            if (!hidden.Contains("Claude"))
            {
                ResolvedCommand claudeCmd = claude.ResolveActiveCommand(nowE);
                if (claudeCmd != null)
                {
                    claudeLiveTask = Task.Factory.StartNew(() => claude.CollectLive(claudeCmd, nowE));
                }
            }
            if (!hidden.Contains("Codex"))
            {
                ResolvedCommand codexCmd = _discovery.ResolveCommand("codex");
                if (codexCmd != null)
                {
                    codexLiveTask = Task.Factory.StartNew(() => codex.CollectLiveLimits(codexCmd));
                }
            }
            if (!hidden.Contains("Agy"))
            {
                string agyCli = _discovery.FindCli("agy");
                if (!string.IsNullOrEmpty(agyCli))
                {
                    agyCliTask = Task.Factory.StartNew(() => agy.RunCliUsage(agyCli));
                }
            }

            List<UsageRow> allRows = new List<UsageRow>();

            if (!hidden.Contains("Claude"))
            {
                try
                {
                    List<UsageRow> live = claudeLiveTask != null ? claudeLiveTask.GetAwaiter().GetResult() : new List<UsageRow>();
                    allRows.AddRange(live.Count > 0 ? live : claude.CollectStored(nowE));
                }
                catch
                {
                    allRows.Add(RowModel.ErrorRow("Claude", "read_failed", ""));
                }
            }

            if (!hidden.Contains("Codex"))
            {
                try
                {
                    Dictionary<string, object> lims = codexLiveTask != null ? codexLiveTask.GetAwaiter().GetResult() : null;
                    allRows.AddRange(codex.Collect(nowE, lims));
                }
                catch
                {
                    allRows.Add(RowModel.ErrorRow("Codex", "read_failed", ""));
                }
            }

            if (!hidden.Contains("Agy"))
            {
                try
                {
                    ProcessResult agyRes = agyCliTask != null ? agyCliTask.GetAwaiter().GetResult() : null;
                    allRows.AddRange(agy.Collect(nowE, agyRes));
                }
                catch
                {
                    allRows.Add(RowModel.ErrorRow("agy", "read_failed", ""));
                }
            }

            return allRows;
        }

        private void AddCosts(List<UsageRow> rows, AppSettings settings, double nowE)
        {
            bool analysisOn = settings.CostAnalysis;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            ClaudeCollector claude = new ClaudeCollector(_paths, _discovery);

            for (int i = 0; i < rows.Count; i++)
            {
                UsageRow r = rows[i];
                if (r.Absent || !seen.Add(r.Agent)) continue;

                try
                {
                    AccountingPeriodInfo period = RowModel.AccountingPeriod(rows, r.Agent, nowE);
                    string planName = RowModel.ValidPlan(r.Plan);
                    double? priceOverride = settings.GetMonthlyPriceOverride(r.Agent);
                    double apiUsd = -1;
                    bool lowerBound = false;
                    bool calculating = false;

                    double elapsed = AtomicFile.NowEpoch() - nowE;
                    if (r.Agent == "Agy" && planName.Length == 0 && !string.IsNullOrEmpty(_discovery.FindCli("agy")))
                    {
                        planName = AgyPlanProbe.GetPlan(_paths, _discovery, _selfExePath, nowE, elapsed < 29.0);
                    }

                    elapsed = AtomicFile.NowEpoch() - nowE;
                    if (elapsed < 40.0)
                    {
                        if (r.Agent == "Claude")
                        {
                            string fetchedPlan = claude.FetchPlan(nowE);
                            if (fetchedPlan.Length > 0) planName = fetchedPlan;
                        }
                        if (analysisOn)
                        {
                            try
                            {
                                ScanResult scan = UsageScanner.Scan(r.Agent, _paths.HomeDir, _paths.TokenStatePath(r.Agent), period.PeriodStart, nowE, 8.0);
                                if (r.Agent == "Codex" && planName.Length == 0 && !string.IsNullOrEmpty(scan.LogPlan))
                                {
                                    planName = RowModel.ValidPlan(scan.LogPlan);
                                }
                                apiUsd = scan.ApiUsd;
                                lowerBound = scan.LowerBound;
                                calculating = scan.Calculating;
                            }
                            catch { }
                        }
                    }
                    else
                    {
                        calculating = true;
                    }

                    PlanDetailsInfo details = RowModel.PlanDetails(r.Agent, planName, priceOverride, period.ChargedSeconds);
                    r.Plan = details.Plan;
                    if (analysisOn)
                    {
                        r.PeriodStart = period.PeriodStart;
                        r.ApiUsd = apiUsd;
                        r.SubscriptionUsd = details.SubscriptionUsd;
                        r.LowerBound = lowerBound;
                        r.Calculating = calculating;
                    }
                }
                catch { }
            }
        }

        public void PublishRows(List<UsageRow> rows, double nowE)
        {
            UsageCache cache = new UsageCache();
            cache.Updated = nowE;
            cache.Rows = rows ?? new List<UsageRow>();
            byte[] json = JsonCodec.EncodeUtf8(cache.ToJsonDict(), true);
            AtomicFile.WriteAllBytesAtomic(_paths.UsageCachePath, json);
        }
    }
}
