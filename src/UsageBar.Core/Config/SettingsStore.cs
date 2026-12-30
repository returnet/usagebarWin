using System;
using System.Collections.Generic;
using UsageBar.Core.Json;
using UsageBar.Core.Logic;
using UsageBar.Core.Models;
using UsageBar.Core.SystemUtil;

namespace UsageBar.Core.Config
{
    public sealed class SettingsStore
    {
        private readonly AppPaths _paths;

        public SettingsStore(AppPaths paths)
        {
            _paths = paths;
        }

        public AppSettings Load()
        {
            try
            {
                byte[] bytes = AtomicFile.ReadLimitedBytes(_paths.SettingsPath, 262144);
                if (bytes != null && bytes.Length > 0)
                {
                    // FromJsonDict falls back to defaults when the root is not an object.
                    return Normalize(AppSettings.FromJsonDict(JsonCodec.Parse(bytes) as Dictionary<string, object>));
                }
            }
            catch { }
            return Normalize(new AppSettings());
        }

        public void Save(AppSettings settings)
        {
            AppSettings normalized = Normalize(settings);
            _paths.EnsureDirectories();
            byte[] json = JsonCodec.EncodeUtf8(normalized.ToJsonDict(), true);
            AtomicFile.WriteAllBytesAtomic(_paths.SettingsPath, json);
        }

        public static AppSettings Normalize(AppSettings s)
        {
            AppSettings result = (s ?? new AppSettings()).Clone();
            result.IconStyle = PrefChoice(result.IconStyle, RowModel.IconStyles, "vbars");
            result.Language = PrefChoice(result.Language, RowModel.LanguageChoices, "auto");

            if (result.RefreshStep < 0 || result.RefreshStep >= RowModel.RefreshScales.Length)
            {
                result.RefreshStep = RowModel.DefaultStep;
            }

            if (result.IconAgent != null)
            {
                result.IconAgent = CanonicalAgent(result.IconAgent);
            }

            List<string> order = CanonicalAgents(result.AgentOrder);
            if (order.Count == 0 && result.IconAgent != null)
            {
                order.Add(result.IconAgent);
            }
            for (int i = 0; i < RowModel.Agents.Length; i++)
            {
                if (!order.Contains(RowModel.Agents[i])) order.Add(RowModel.Agents[i]);
            }
            result.AgentOrder = order;
            result.HiddenAgents = CanonicalAgents(result.HiddenAgents);

            result.ClaudeMonthlyUsd = SanitizePrice(result.ClaudeMonthlyUsd);
            result.CodexMonthlyUsd = SanitizePrice(result.CodexMonthlyUsd);
            result.AgyMonthlyUsd = SanitizePrice(result.AgyMonthlyUsd);

            return result;
        }

        // Known agent names in first-seen order, without duplicates.
        private static List<string> CanonicalAgents(List<string> raw)
        {
            List<string> result = new List<string>();
            if (raw == null) return result;
            for (int i = 0; i < raw.Count; i++)
            {
                string canonical = CanonicalAgent(raw[i]);
                if (canonical != null && !result.Contains(canonical)) result.Add(canonical);
            }
            return result;
        }

        public static string PrefChoice(string value, string[] allowed, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            string trimmed = value.Trim();
            for (int i = 0; i < allowed.Length; i++)
            {
                if (string.Equals(trimmed, allowed[i], StringComparison.OrdinalIgnoreCase))
                {
                    return allowed[i];
                }
            }
            return fallback;
        }

        public static string CanonicalAgent(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string trimmed = raw.Trim();
            for (int i = 0; i < RowModel.Agents.Length; i++)
            {
                if (string.Equals(trimmed, RowModel.Agents[i], StringComparison.OrdinalIgnoreCase))
                {
                    return RowModel.Agents[i];
                }
            }
            return null;
        }

        private static double? SanitizePrice(double? price)
        {
            if (!price.HasValue || double.IsNaN(price.Value) || double.IsInfinity(price.Value) || price.Value < 0)
            {
                return null;
            }
            return price.Value;
        }
    }
}
