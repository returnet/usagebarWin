using System;
using System.Collections.Generic;
using System.Globalization;
using UsageBar.Core.Config;
using UsageBar.Core.Json;
using UsageBar.Core.Localization;
using UsageBar.Core.Models;

namespace UsageBar.Core.Logic
{
    public sealed class ValidatedCacheResult
    {
        public List<UsageRow> Rows;
        public List<string> AbsentAgents;
        public double Updated;
    }

    public sealed class PercentChoice
    {
        public int Index; // -1 if none
        public double? Delta;
    }

    public sealed class HeroChoice
    {
        public int Index; // -1 if none
        public string LabelKey;
    }

    public sealed class MultipleDisplayInfo
    {
        public string Text;
        public string ToneKey;
    }

    public static class SummaryLogic
    {
        public static ValidatedCacheResult ValidatedCache(byte[] rawJson)
        {
            if (rawJson == null || rawJson.Length == 0)
                throw new InvalidOperationException("Empty cache");
            if (rawJson.Length > RowModel.CacheByteLimit)
                throw new InvalidOperationException("Usage cache exceeds 1 MiB");

            object parsed = JsonCodec.Parse(rawJson);
            Dictionary<string, object> root = parsed as Dictionary<string, object>;
            if (root == null) throw new InvalidOperationException("Invalid cache root");

            List<object> rowArray;
            if (!JsonCodec.TryGetArray(root, "rows", out rowArray))
                throw new InvalidOperationException("Missing cache rows");

            double updated;
            if (!JsonCodec.TryGetDouble(root, "updated", out updated) ||
                !RowModel.NumberInRange(updated, 0, RowModel.MaxEpoch) || updated == 0)
            {
                throw new InvalidOperationException("Invalid cache update time");
            }

            List<UsageRow> normalized = new List<UsageRow>(rowArray.Count);
            for (int i = 0; i < rowArray.Count; i++)
            {
                Dictionary<string, object> entry = rowArray[i] as Dictionary<string, object>;
                if (entry == null) throw new InvalidOperationException("Invalid cache row");

                UsageRow r = new UsageRow();
                r.Group = RequireString(entry, "group");
                r.Agent = RequireString(entry, "agent");
                r.Key = RequireString(entry, "key");
                r.Sub = RequireString(entry, "sub");
                r.Label = RequireString(entry, "label");
                r.State = RequireString(entry, "state");
                r.Error = OptionalString(entry, "error", "");
                r.ErrorDetail = OptionalString(entry, "error_detail", "");
                r.Absent = OptionalBool(entry, "absent", false);
                r.ResetExpired = OptionalBool(entry, "reset_expired", false);

                r.Used = RequireNumberInRange(entry, "used", -1, 100);
                r.Remaining = RequireNumberInRange(entry, "remaining", -1, 100);
                r.Pace = OptionalNumberInRange(entry, "pace", -1, 100, -1);

                double age = OptionalNumber(entry, "age", -1);
                r.Age = RowModel.NumberInRange(age, 0, updated) ? age : -1;

                double reset = OptionalNumber(entry, "reset", 0);
                if (!RowModel.NumberInRange(reset, 0, RowModel.MaxEpoch) || reset == 0)
                {
                    r.Reset = 0;
                    r.ResetExpired = false;
                    r.Pace = -1;
                }
                else
                {
                    r.Reset = reset;
                }

                string plan;
                if (JsonCodec.TryGetString(entry, "plan", out plan))
                {
                    r.Plan = RowModel.ValidPlan(plan);
                }
                double d;
                if (JsonCodec.TryGetDouble(entry, "period_start", out d)) r.PeriodStart = d;
                if (JsonCodec.TryGetDouble(entry, "api_usd", out d)) r.ApiUsd = d;
                if (JsonCodec.TryGetDouble(entry, "subscription_usd", out d)) r.SubscriptionUsd = d;
                bool b;
                if (JsonCodec.TryGetBool(entry, "lower_bound", out b)) r.LowerBound = b;
                if (JsonCodec.TryGetBool(entry, "calculating", out b)) r.Calculating = b;

                normalized.Add(r);
            }

            List<UsageRow> kept;
            List<string> absent;
            SplitRows(normalized, out kept, out absent);

            ValidatedCacheResult res = new ValidatedCacheResult();
            res.Rows = kept;
            res.AbsentAgents = absent;
            res.Updated = updated;
            return res;
        }

        private static string RequireString(Dictionary<string, object> d, string key)
        {
            string val;
            if (!JsonCodec.TryGetString(d, key, out val))
                throw new InvalidOperationException("Invalid cache row text: " + key);
            return val;
        }

        private static string OptionalString(Dictionary<string, object> d, string key, string fallback)
        {
            object raw;
            if (!d.TryGetValue(key, out raw) || raw == null) return fallback;
            string s = raw as string;
            if (s == null) throw new InvalidOperationException("Invalid cache row text: " + key);
            return s;
        }

        private static bool OptionalBool(Dictionary<string, object> d, string key, bool fallback)
        {
            object raw;
            if (!d.TryGetValue(key, out raw) || raw == null) return fallback;
            if (!(raw is bool)) throw new InvalidOperationException("Invalid cache row flag: " + key);
            return (bool)raw;
        }

        private static double RequireNumberInRange(Dictionary<string, object> d, string key, double min, double max)
        {
            double val;
            if (!JsonCodec.TryGetDouble(d, key, out val) || !RowModel.NumberInRange(val, min, max))
                throw new InvalidOperationException("Invalid cache number: " + key);
            return val;
        }

        private static double OptionalNumberInRange(Dictionary<string, object> d, string key, double min, double max, double fallback)
        {
            object raw;
            if (!d.TryGetValue(key, out raw) || raw == null) return fallback;
            double val;
            if (!JsonCodec.IsJsonNumber(raw, out val) || !RowModel.NumberInRange(val, min, max))
                throw new InvalidOperationException("Invalid cache number: " + key);
            return val;
        }

        private static double OptionalNumber(Dictionary<string, object> d, string key, double fallback)
        {
            object raw;
            if (!d.TryGetValue(key, out raw) || raw == null) return fallback;
            double val;
            if (!JsonCodec.IsJsonNumber(raw, out val)) return fallback;
            return val;
        }

        public static void SplitRows(IList<UsageRow> allRows, out List<UsageRow> kept, out List<string> absent)
        {
            kept = new List<UsageRow>();
            absent = new List<string>();
            if (allRows == null) return;
            for (int i = 0; i < allRows.Count; i++)
            {
                UsageRow r = allRows[i];
                if (r.Absent)
                {
                    if (!absent.Contains(r.Agent)) absent.Add(r.Agent);
                }
                else
                {
                    kept.Add(r);
                }
            }
        }

        public static List<string> AgentOrder(AppSettings settings)
        {
            AppSettings norm = SettingsStore.Normalize(settings);
            return norm.AgentOrder;
        }

        public static List<string> ShownAgents(AppSettings settings)
        {
            AppSettings norm = SettingsStore.Normalize(settings);
            List<string> outList = new List<string>();
            for (int i = 0; i < norm.AgentOrder.Count; i++)
            {
                string ag = norm.AgentOrder[i];
                if (!norm.HiddenAgents.Contains(ag))
                {
                    outList.Add(ag);
                }
            }
            return outList;
        }

        public static List<string> PresentAgents(AppSettings settings, IList<string> absentAgents)
        {
            List<string> shown = ShownAgents(settings);
            List<string> outList = new List<string>();
            for (int i = 0; i < shown.Count; i++)
            {
                string ag = shown[i];
                if (absentAgents == null || !absentAgents.Contains(ag))
                {
                    outList.Add(ag);
                }
            }
            return outList;
        }

        public static List<UsageRow> ArrangedRows(IList<UsageRow> allRows, AppSettings settings)
        {
            List<UsageRow> outList = new List<UsageRow>();
            if (allRows == null) return outList;
            List<string> shown = ShownAgents(settings);
            for (int i = 0; i < shown.Count; i++)
            {
                string ag = shown[i];
                for (int j = 0; j < allRows.Count; j++)
                {
                    if (allRows[j].Agent == ag)
                    {
                        outList.Add(allRows[j]);
                    }
                }
            }
            return outList;
        }

        public static string IconAgent(AppSettings settings, IList<string> absentAgents)
        {
            List<string> present = PresentAgents(settings, absentAgents);
            return present.Count > 0 ? present[0] : "";
        }

        public static bool SupportsPaceDelta(string styleName)
        {
            return styleName == "lowest" || styleName == "agent";
        }

        public static bool CountsInSummary(UsageRow r)
        {
            return r != null && r.Remaining >= 0 && r.Key != "agy2";
        }

        public static int WidestIndex(IList<UsageRow> rows, string agentName)
        {
            int best = -1;
            int bestLen = -1;
            double bestVal = 1000.0;
            if (rows == null) return -1;
            for (int i = 0; i < rows.Count; i++)
            {
                UsageRow r = rows[i];
                if (r.Agent == agentName && CountsInSummary(r))
                {
                    int len = RowModel.WindowMinutes(r.Label);
                    double v = r.Remaining;
                    if (len > bestLen || (len == bestLen && v < bestVal))
                    {
                        best = i;
                        bestLen = len;
                        bestVal = v;
                    }
                }
            }
            return best;
        }

        public static int LowestIndex(IList<UsageRow> rows, IList<string> presentAgents, string agentName)
        {
            if (!string.IsNullOrEmpty(agentName)) return WidestIndex(rows, agentName);
            int best = -1;
            double bestVal = 1000.0;
            if (presentAgents == null) return -1;
            for (int i = 0; i < presentAgents.Count; i++)
            {
                int idx = WidestIndex(rows, presentAgents[i]);
                if (idx >= 0)
                {
                    double v = rows[idx].Remaining;
                    if (v < bestVal)
                    {
                        bestVal = v;
                        best = idx;
                    }
                }
            }
            return best;
        }

        public static PercentChoice LowestDelta(IList<UsageRow> rows, IList<string> presentAgents, string agentName)
        {
            PercentChoice result = new PercentChoice();
            result.Index = -1;
            result.Delta = null;

            List<string> candidates = new List<string>();
            if (!string.IsNullOrEmpty(agentName))
            {
                candidates.Add(agentName);
            }
            else if (presentAgents != null)
            {
                candidates.AddRange(presentAgents);
            }

            int best = -1;
            double bestDelta = 0;
            for (int c = 0; c < candidates.Count; c++)
            {
                string nm = candidates[c];
                int idx = WidestIndex(rows, nm);
                if (idx >= 0)
                {
                    int widestLen = RowModel.WindowMinutes(rows[idx].Label);
                    for (int i = 0; i < rows.Count; i++)
                    {
                        UsageRow r = rows[i];
                        if (r.Agent == nm && CountsInSummary(r) && RowModel.WindowMinutes(r.Label) == widestLen && r.Pace >= 0)
                        {
                            double delta = r.Remaining - r.Pace;
                            if (best < 0 || delta < bestDelta || (delta == bestDelta && r.Remaining < rows[best].Remaining))
                            {
                                best = i;
                                bestDelta = delta;
                            }
                        }
                    }
                }
            }

            if (best >= 0)
            {
                result.Index = best;
                result.Delta = bestDelta;
            }
            return result;
        }

        public static PercentChoice PercentSelection(IList<UsageRow> rows, IList<string> presentAgents, IList<string> absentAgents, AppSettings settings, string styleName, bool showDelta)
        {
            string agentName = styleName == "agent" ? IconAgent(settings, absentAgents) : "";
            if (showDelta)
            {
                PercentChoice deltaChoice = LowestDelta(rows, presentAgents, agentName);
                if (deltaChoice.Index >= 0) return deltaChoice;
            }
            return new PercentChoice { Index = LowestIndex(rows, presentAgents, agentName) };
        }

        public static HeroChoice HeroIndex(IList<UsageRow> rows, IList<string> presentAgents, IList<string> absentAgents, AppSettings settings)
        {
            string styleName = settings.IconStyle;
            bool useDelta = SupportsPaceDelta(styleName) && settings.PaceDelta;
            int index = PercentSelection(rows, presentAgents, absentAgents, settings, styleName, useDelta).Index;
            if (styleName == "agent" && index >= 0)
            {
                return new HeroChoice { Index = index, LabelKey = "selected_agent" };
            }
            if (index < 0) index = LowestIndex(rows, presentAgents, "");
            return new HeroChoice { Index = index, LabelKey = "tightest_limit" };
        }

        public static bool FetchDue(double uptime, double? lastStart, double interval, bool suppressed)
        {
            if (suppressed) return false;
            if (!lastStart.HasValue) return true;
            return (uptime - lastStart.Value) >= interval;
        }

        public static string UsdText(double amount)
        {
            if (!RowModel.NumberInRange(amount, 0, 1e12)) return "\u2013";
            return "$" + amount.ToString("#,##0.00", CultureInfo.InvariantCulture);
        }

        // Cuts digits without rounding so "≥" stays true. Values below 10,000 stay exact.
        public static string CompactFigure(string txt)
        {
            if (string.IsNullOrEmpty(txt)) return "";
            int idx = 0;
            while (idx < txt.Length && (txt[idx] < '0' || txt[idx] > '9')) idx++;
            string prefix = txt.Substring(0, idx);
            if (idx >= txt.Length) return prefix;
            string numPart = txt.Substring(idx);

            System.Text.StringBuilder digits = new System.Text.StringBuilder();
            for (int i = 0; i < numPart.Length; i++)
            {
                char ch = numPart[i];
                if (ch == '.') break;
                if (ch != ',') digits.Append(ch);
            }
            int digitCount = digits.Length;
            if (digitCount < 5) return prefix + numPart;

            int unitIndex = (digitCount - 1) / 3;
            if (unitIndex > 4) return prefix + "999T+";
            int leadCount = digitCount - 3 * unitIndex;
            string dStr = digits.ToString();
            string shortText = dStr.Substring(0, leadCount);
            if (leadCount < 3)
            {
                shortText += "." + dStr.Substring(leadCount, 3 - leadCount);
            }
            string[] units = new[] { "K", "M", "B", "T" };
            return prefix + shortText + units[unitIndex - 1];
        }

        public static double MultipleReset(IList<UsageRow> rows, string agentName, double updatedEpoch, double nowE)
        {
            if (rows == null) return 0;
            for (int i = 0; i < rows.Count; i++)
            {
                UsageRow r = rows[i];
                if (RowModel.IsWeeklyRow(r, agentName))
                {
                    double resetE = r.Reset;
                    if (resetE > nowE && resetE > updatedEpoch && resetE <= updatedEpoch + RowModel.WeekSeconds &&
                        !r.ResetExpired && r.Remaining >= 0 && r.Remaining < 98.0)
                    {
                        return resetE;
                    }
                }
            }
            return 0;
        }

        public static MultipleDisplayInfo MultipleDisplay(UsageRow r)
        {
            MultipleDisplayInfo omitted = new MultipleDisplayInfo();
            omitted.Text = "";
            omitted.ToneKey = "";
            if (r == null) return omitted;
            if (r.Calculating == true) return omitted;
            if (!r.ApiUsd.HasValue || !r.SubscriptionUsd.HasValue) return omitted;

            double apiUsd = r.ApiUsd.Value;
            double subUsd = r.SubscriptionUsd.Value;
            if (!RowModel.NumberInRange(apiUsd, 0, 1e12) || !RowModel.NumberInRange(subUsd, 0, 1e12) || subUsd <= 0)
            {
                return omitted;
            }

            // Decimal division avoids losing a tenth at exact boundaries like 2.3.
            decimal num = decimal.Parse(apiUsd.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
            decimal den = decimal.Parse(subUsd.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
            decimal quotient = num / den;
            decimal truncated = Math.Floor(quotient * 10m) / 10m;

            string text = "x" + truncated.ToString("#,##0.0", CultureInfo.InvariantCulture);
            string toneKey = apiUsd < subUsd ? "critT" : "multipleGreen";
            if (r.LowerBound == true)
            {
                text = "\u2265" + text;
                if (apiUsd < subUsd) toneKey = "secondary";
            }

            MultipleDisplayInfo info = new MultipleDisplayInfo();
            info.Text = text;
            info.ToneKey = toneKey;
            return info;
        }

        public static string BarsTooltip(IList<UsageRow> rows, IList<string> presentAgents, string lang)
        {
            List<string> parts = new List<string>();
            if (presentAgents != null)
            {
                for (int i = 0; i < presentAgents.Count; i++)
                {
                    string nm = presentAgents[i];
                    int idx = LowestIndex(rows, presentAgents, nm);
                    if (idx >= 0)
                    {
                        parts.Add(nm + " " + Strings.PctText(rows[idx].Remaining) + " " + Strings.Tr("remaining", lang));
                    }
                    else
                    {
                        parts.Add(nm + " \u2013");
                    }
                }
            }
            return string.Join(" · ", parts.ToArray());
        }

        public static string TitleTooltip(IList<UsageRow> rows, IList<string> presentAgents, IList<string> absentAgents, AppSettings settings, string lang)
        {
            string styleName = settings.IconStyle;
            if (SupportsPaceDelta(styleName) && settings.PaceDelta)
            {
                PercentChoice sel = PercentSelection(rows, presentAgents, absentAgents, settings, styleName, true);
                if (sel.Index >= 0)
                {
                    UsageRow r = rows[sel.Index];
                    if (sel.Delta.HasValue)
                    {
                        return r.Agent + " " + Strings.DeltaDescription(sel.Delta.Value, lang);
                    }
                    return r.Agent + " " + Strings.PctText(r.Remaining) + " " + Strings.Tr("remaining", lang);
                }
            }
            return BarsTooltip(rows, presentAgents, lang);
        }
    }
}
