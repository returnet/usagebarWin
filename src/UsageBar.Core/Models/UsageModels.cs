using System;
using System.Collections.Generic;
using UsageBar.Core.Json;

namespace UsageBar.Core.Models
{
    public sealed class UsageCache
    {
        public double Updated { get; set; }
        public List<UsageRow> Rows { get; set; }

        public UsageCache()
        {
            Rows = new List<UsageRow>();
        }

        public Dictionary<string, object> ToJsonDict()
        {
            List<object> rowList = new List<object>(Rows.Count);
            for (int i = 0; i < Rows.Count; i++)
            {
                rowList.Add(Rows[i].ToJsonDict());
            }
            Dictionary<string, object> d = new Dictionary<string, object>(StringComparer.Ordinal);
            d["updated"] = Updated;
            d["rows"] = rowList;
            return d;
        }
    }

    public sealed class UsageRow
    {
        public string Group { get; set; }
        public string Agent { get; set; }
        public string Key { get; set; }
        public string Sub { get; set; }
        public string Label { get; set; }
        public double Used { get; set; }
        public double Remaining { get; set; }
        public double Pace { get; set; }
        public string State { get; set; }
        public double Reset { get; set; }
        public bool ResetExpired { get; set; }
        public double Age { get; set; }
        public string Error { get; set; }
        public string ErrorDetail { get; set; }
        public bool Absent { get; set; }

        // Optional header accounting fields (first row of each installed agent only)
        public string Plan { get; set; }
        public double? PeriodStart { get; set; }
        public double? ApiUsd { get; set; }
        public double? SubscriptionUsd { get; set; }
        public bool? LowerBound { get; set; }
        public bool? Calculating { get; set; }

        public UsageRow()
        {
            Group = "";
            Agent = "";
            Key = "";
            Sub = "";
            Label = "";
            Pace = -1;
            State = "ok";
            Age = -1;
            Error = "";
            ErrorDetail = "";
        }

        public UsageRow Clone()
        {
            return (UsageRow)MemberwiseClone();
        }

        public Dictionary<string, object> ToJsonDict()
        {
            Dictionary<string, object> d = new Dictionary<string, object>(StringComparer.Ordinal);
            d["group"] = Group ?? "";
            d["agent"] = Agent ?? "";
            d["key"] = Key ?? "";
            d["sub"] = Sub ?? "";
            d["label"] = Label ?? "";
            d["used"] = Used;
            d["remaining"] = Remaining;
            d["pace"] = Pace;
            d["state"] = State ?? "ok";
            d["reset"] = Reset;
            d["reset_expired"] = ResetExpired;
            d["age"] = Age;
            d["error"] = Error ?? "";
            d["error_detail"] = ErrorDetail ?? "";
            d["absent"] = Absent;

            if (Plan != null) d["plan"] = Plan;
            if (PeriodStart.HasValue) d["period_start"] = PeriodStart.Value;
            if (ApiUsd.HasValue) d["api_usd"] = ApiUsd.Value;
            if (SubscriptionUsd.HasValue) d["subscription_usd"] = SubscriptionUsd.Value;
            if (LowerBound.HasValue) d["lower_bound"] = LowerBound.Value;
            if (Calculating.HasValue) d["calculating"] = Calculating.Value;
            return d;
        }
    }

    public sealed class AppSettings
    {
        public string IconStyle { get; set; }
        public bool IconColor { get; set; }
        public bool PaceDelta { get; set; }
        public bool CostAnalysis { get; set; }
        public string Language { get; set; }
        public int RefreshStep { get; set; }
        public List<string> AgentOrder { get; set; }
        public List<string> HiddenAgents { get; set; }
        public string IconAgent { get; set; }
        public double? ClaudeMonthlyUsd { get; set; }
        public double? CodexMonthlyUsd { get; set; }
        public double? AgyMonthlyUsd { get; set; }

        public AppSettings()
        {
            IconStyle = "vbars";
            IconColor = true;
            PaceDelta = false;
            CostAnalysis = true;
            Language = "auto";
            RefreshStep = 5;
            AgentOrder = new List<string> { "Claude", "Codex", "Agy" };
            HiddenAgents = new List<string>();
        }

        public double? GetMonthlyPriceOverride(string agent)
        {
            if (string.IsNullOrEmpty(agent)) return null;
            string low = agent.ToLowerInvariant();
            if (low == "claude") return ClaudeMonthlyUsd;
            if (low == "codex") return CodexMonthlyUsd;
            if (low == "agy") return AgyMonthlyUsd;
            return null;
        }

        public AppSettings Clone()
        {
            AppSettings copy = new AppSettings();
            copy.IconStyle = IconStyle;
            copy.IconColor = IconColor;
            copy.PaceDelta = PaceDelta;
            copy.CostAnalysis = CostAnalysis;
            copy.Language = Language;
            copy.RefreshStep = RefreshStep;
            copy.AgentOrder = new List<string>(AgentOrder ?? new List<string>());
            copy.HiddenAgents = new List<string>(HiddenAgents ?? new List<string>());
            copy.IconAgent = IconAgent;
            copy.ClaudeMonthlyUsd = ClaudeMonthlyUsd;
            copy.CodexMonthlyUsd = CodexMonthlyUsd;
            copy.AgyMonthlyUsd = AgyMonthlyUsd;
            return copy;
        }

        public Dictionary<string, object> ToJsonDict()
        {
            Dictionary<string, object> d = new Dictionary<string, object>(StringComparer.Ordinal);
            d["iconStyle"] = IconStyle;
            d["iconColor"] = IconColor;
            d["paceDelta"] = PaceDelta;
            d["costAnalysis"] = CostAnalysis;
            d["language"] = Language;
            d["refreshStep"] = (double)RefreshStep;

            d["agentOrder"] = new List<object>(AgentOrder);
            d["hiddenAgents"] = new List<object>(HiddenAgents);

            if (IconAgent != null) d["iconAgent"] = IconAgent;
            if (ClaudeMonthlyUsd.HasValue) d["claudeMonthlyUSD"] = ClaudeMonthlyUsd.Value;
            if (CodexMonthlyUsd.HasValue) d["codexMonthlyUSD"] = CodexMonthlyUsd.Value;
            if (AgyMonthlyUsd.HasValue) d["agyMonthlyUSD"] = AgyMonthlyUsd.Value;
            return d;
        }

        private static List<string> Strings(List<object> items)
        {
            List<string> result = new List<string>();
            for (int i = 0; i < items.Count; i++)
            {
                string item = items[i] as string;
                if (item != null) result.Add(item);
            }
            return result;
        }

        public static AppSettings FromJsonDict(Dictionary<string, object> dict)
        {
            AppSettings s = new AppSettings();
            if (dict == null) return s;

            string str;
            bool b;
            double d;
            List<object> arr;

            if (JsonCodec.TryGetString(dict, "iconStyle", out str)) s.IconStyle = str;
            if (JsonCodec.TryGetBool(dict, "iconColor", out b)) s.IconColor = b;
            if (JsonCodec.TryGetBool(dict, "paceDelta", out b)) s.PaceDelta = b;
            if (JsonCodec.TryGetBool(dict, "costAnalysis", out b)) s.CostAnalysis = b;
            if (JsonCodec.TryGetString(dict, "language", out str)) s.Language = str;
            if (JsonCodec.TryGetDouble(dict, "refreshStep", out d)) s.RefreshStep = (int)Math.Round(d);
            if (JsonCodec.TryGetString(dict, "iconAgent", out str)) s.IconAgent = str;
            if (JsonCodec.TryGetDouble(dict, "claudeMonthlyUSD", out d)) s.ClaudeMonthlyUsd = d;
            if (JsonCodec.TryGetDouble(dict, "codexMonthlyUSD", out d)) s.CodexMonthlyUsd = d;
            if (JsonCodec.TryGetDouble(dict, "agyMonthlyUSD", out d)) s.AgyMonthlyUsd = d;

            if (JsonCodec.TryGetArray(dict, "agentOrder", out arr)) s.AgentOrder = Strings(arr);
            if (JsonCodec.TryGetArray(dict, "hiddenAgents", out arr)) s.HiddenAgents = Strings(arr);
            return s;
        }
    }
}
