using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using UsageBar.Core.Models;
using UsageBar.Core.SystemUtil;

namespace UsageBar.Core.Logic
{
    public sealed class AccountingPeriodInfo
    {
        public double PeriodStart;
        public double ChargedSeconds;
    }

    public sealed class PlanDetailsInfo
    {
        public string Plan;
        public double SubscriptionUsd;
    }

    public static class RowModel
    {
        public const double WarnFloor = 15.0;
        public const double CritFloor = 5.0;
        public const double MaxEpoch = 253402300799.0; // 9999-12-31 23:59:59 UTC
        public const int CacheByteLimit = 1048576; // 1 MiB
        public const int DefaultStep = 5;
        public const double RefreshInterval = 300.0;
        public const double OpenCooldown = 60.0;
        public const double StaleAfter = 600.0;
        public const double FetchSlowSeconds = 60.0;
        public const double TickSeconds = 10.0;
        public const double RestartAfterSeconds = 604800.0; // 7 days
        public const double WeekSeconds = 604800.0;
        public const double SecondsPerAverageMonth = (365.25 / 12.0) * 86400.0; // 2,629,800

        public static readonly double[] RefreshScales = new[]
        {
            0.5, 0.6, 0.7, 0.8, 0.9, 1.0, 1.25, 1.5, 1.75, 2.0
        };

        public static readonly string[] Agents = new[] { "Claude", "Codex", "Agy" };
        public static readonly string[] IconStyles = new[] { "vbars", "hbars", "lowest", "agent" };
        public static readonly string[] LanguageChoices = new[] { "auto", "en", "ko" };

        private static readonly Regex IsoRegex = new Regex(
            @"^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2})(\.\d+)?(Z|([+-])([01]\d|2[0-3]):?([0-5]\d)?)$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex PlanRegex = new Regex(
            @"^[A-Za-z0-9][A-Za-z0-9 ._()+-]{0,99}$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        public static long RoundAwayFromZero(double value)
        {
            return (long)Math.Round(value, 0, MidpointRounding.AwayFromZero);
        }

        public static bool NumberInRange(double value, double minValue, double maxValue)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return false;
            return value >= minValue && value <= maxValue;
        }

        public static double RefreshScale(int step)
        {
            if (step < 0 || step >= RefreshScales.Length) return RefreshScales[DefaultStep];
            return RefreshScales[step];
        }

        public static double StaleLimit(int step)
        {
            double twoRefreshes = 2.0 * RefreshInterval * RefreshScale(step);
            return twoRefreshes > StaleAfter ? twoRefreshes : StaleAfter;
        }

        public static double? IsoToEpoch(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            Match m = IsoRegex.Match(s);
            if (!m.Success) return null;

            int year, month, day, hour, minute, second;
            if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out year) ||
                !int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out month) ||
                !int.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out day) ||
                !int.TryParse(m.Groups[4].Value, NumberStyles.None, CultureInfo.InvariantCulture, out hour) ||
                !int.TryParse(m.Groups[5].Value, NumberStyles.None, CultureInfo.InvariantCulture, out minute) ||
                !int.TryParse(m.Groups[6].Value, NumberStyles.None, CultureInfo.InvariantCulture, out second))
            {
                return null;
            }

            if (year < 1 || month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
                return null;
            if (hour < 0 || hour > 23 || minute < 0 || minute > 59 || second < 0 || second > 59)
                return null;

            double fraction = 0;
            if (m.Groups[7].Success)
            {
                double.TryParse("0" + m.Groups[7].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out fraction);
            }

            double offsetSeconds = 0;
            if (m.Groups[8].Value != "Z")
            {
                int sign = m.Groups[9].Value == "-" ? -1 : 1;
                int oh = int.Parse(m.Groups[10].Value, CultureInfo.InvariantCulture);
                int om = m.Groups[11].Success ? int.Parse(m.Groups[11].Value, CultureInfo.InvariantCulture) : 0;
                offsetSeconds = sign * (oh * 3600 + om * 60);
            }

            DateTime dt = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Utc);
            return AtomicFile.ToEpoch(dt) + fraction - offsetSeconds;
        }

        public static string WindowLabel(object minsObj)
        {
            if (minsObj == null) return "?";
            double d;
            if (!Json.JsonCodec.IsJsonNumber(minsObj, out d)) return null;
            if (d < 1 || d > 2147483647.0) return null;
            if (Math.Floor(d) != d) return null;
            int mins = (int)d;
            if (mins == 300) return "5h";
            if (mins == 10080) return "7d";
            if (mins % 1440 == 0) return (mins / 1440).ToString(CultureInfo.InvariantCulture) + "d";
            if (mins % 60 == 0) return (mins / 60).ToString(CultureInfo.InvariantCulture) + "h";
            return mins.ToString(CultureInfo.InvariantCulture) + "m";
        }

        public static int WindowMinutes(string lbl)
        {
            if (string.IsNullOrEmpty(lbl) || lbl.Length < 2) return 0;
            char unit = lbl[lbl.Length - 1];
            int n;
            if (!int.TryParse(lbl.Substring(0, lbl.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out n))
                return 0;
            if (n <= 0) return 0;
            if (unit == 'd') return n * 1440;
            if (unit == 'h') return n * 60;
            if (unit == 'm') return n;
            return 0;
        }

        public static double PaceRemaining(string lbl, double? resetE, double nowE)
        {
            if (!resetE.HasValue) return -1;
            int mins = WindowMinutes(lbl);
            if (mins <= 0) return -1;
            double dur = mins * 60.0;
            double secsLeft = resetE.Value - nowE;
            if (secsLeft <= 0 || secsLeft > dur + 60.0) return -1;
            double p = 100.0 * secsLeft / dur;
            if (p > 100.0) p = 100.0;
            return p;
        }

        public static void GroupUi(string grp, out string agent, out string key, out string sub)
        {
            if (grp == "Claude") { agent = "Claude"; key = "claude"; sub = ""; return; }
            if (grp == "Codex") { agent = "Codex"; key = "codex"; sub = ""; return; }
            if (grp == "agy Gemini") { agent = "Agy"; key = "agy"; sub = "Gemini"; return; }
            if (grp == "agy Claude/GPT") { agent = "Agy"; key = "agy2"; sub = "Claude / GPT"; return; }
            if (grp == "agy") { agent = "Agy"; key = "agy"; sub = ""; return; }
            agent = grp ?? "";
            key = "agy";
            sub = "";
        }

        public static UsageRow MakeRow(string grp, string lbl, object usedObj, object resetObj, double? captured, double nowE)
        {
            double used;
            if (!Json.JsonCodec.IsJsonNumber(usedObj, out used))
            {
                return ErrorRow(grp, "read_failed", "invalid_usage");
            }

            double? resetE = null;
            if (resetObj != null)
            {
                double parsedReset;
                if (!Json.JsonCodec.IsJsonNumber(resetObj, out parsedReset))
                {
                    return ErrorRow(grp, "read_failed", "invalid_reset");
                }
                if (parsedReset > 0 && parsedReset <= MaxEpoch)
                {
                    resetE = parsedReset;
                }
            }

            return MakeRowNumeric(grp, lbl, used, resetE, captured, nowE);
        }

        public static UsageRow MakeRowNumeric(string grp, string lbl, double used, double? resetE, double? captured, double nowE)
        {
            if (double.IsNaN(used) || double.IsInfinity(used))
            {
                return ErrorRow(grp, "read_failed", "invalid_usage");
            }
            if (resetE.HasValue && (!NumberInRange(resetE.Value, 0, MaxEpoch) || resetE.Value == 0))
            {
                resetE = null;
            }
            used = Math.Max(0, Math.Min(100, used));
            bool resetExpired = resetE.HasValue && resetE.Value <= nowE;
            if (resetExpired) used = 0;
            double rem = 100.0 - used;
            double pc = PaceRemaining(lbl, resetE, nowE);

            UsageRow r = NewRow(grp);
            r.Label = lbl ?? "";
            r.Used = used;
            r.Remaining = rem;
            r.Pace = pc;
            r.State = rem <= CritFloor ? "crit" : (rem <= WarnFloor || (pc >= 0 && rem < pc)) ? "warn" : "ok";
            r.Reset = resetE ?? 0;
            r.ResetExpired = resetExpired;
            if (captured.HasValue && NumberInRange(captured.Value, 0, Math.Min(nowE, MaxEpoch)))
            {
                r.Age = nowE - captured.Value;
            }
            return r;
        }

        public static UsageRow ErrorRow(string grp, string code, string detail)
        {
            UsageRow r = NewRow(grp);
            r.Used = -1;
            r.Remaining = -1;
            r.State = "error";
            r.Error = code ?? "read_failed";
            r.ErrorDetail = detail ?? "";
            return r;
        }

        public static UsageRow AbsentRow(string grp)
        {
            UsageRow r = ErrorRow(grp, "not_installed", "");
            r.Absent = true;
            return r;
        }

        // The UsageRow constructor supplies every other default.
        private static UsageRow NewRow(string grp)
        {
            string agent, key, sub;
            GroupUi(grp, out agent, out key, out sub);
            return new UsageRow { Group = grp, Agent = agent, Key = key, Sub = sub };
        }

        public static string ValidPlan(string planName)
        {
            if (string.IsNullOrEmpty(planName)) return "";
            if (PlanRegex.IsMatch(planName)) return planName;
            return "";
        }

        /// <summary>The agent's weekly quota row. For Agy only the Gemini group counts.</summary>
        public static bool IsWeeklyRow(UsageRow r, string agentName)
        {
            return r.Agent == agentName && r.Label == "7d" && r.State != "error" &&
                (agentName != "Agy" || r.Group == "agy Gemini");
        }

        public static AccountingPeriodInfo AccountingPeriod(IList<UsageRow> rows, string agentName, double nowE)
        {
            if (rows != null)
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    UsageRow r = rows[i];
                    if (IsWeeklyRow(r, agentName) && r.Reset > nowE && r.Reset <= nowE + WeekSeconds)
                    {
                        double startE = r.Reset - WeekSeconds;
                        // Charge the larger of quota used and time elapsed, expressed in seconds of the week.
                        double charged = Math.Max(r.Used * WeekSeconds / 100.0, nowE - startE);
                        return new AccountingPeriodInfo { PeriodStart = startE, ChargedSeconds = charged };
                    }
                }
            }
            return new AccountingPeriodInfo { PeriodStart = nowE - WeekSeconds, ChargedSeconds = WeekSeconds };
        }

        public static PlanDetailsInfo PlanDetails(string agentName, string rawPlanName, double? priceOverride, double chargedSeconds)
        {
            string planName = ValidPlan(rawPlanName);
            string low = planName.ToLowerInvariant();
            double monthly = -1;

            if (agentName == "Claude")
            {
                if (low == "pro") monthly = 20.0;
                else if (low == "max 5x") monthly = 100.0;
                else if (low == "max 20x") monthly = 200.0;
            }
            else if (agentName == "Codex")
            {
                if (low == "plus") monthly = 20.0;
                else if (low == "prolite") monthly = 100.0;
                else if (low == "pro") monthly = 200.0;
            }
            else if (agentName == "Agy")
            {
                if (planName.StartsWith("Google ", StringComparison.OrdinalIgnoreCase) && planName.Length > 7)
                {
                    planName = planName.Substring(7);
                    low = planName.ToLowerInvariant();
                }
                if (low == "ai plus") monthly = 4.99;
                else if (low == "ai pro") monthly = 19.99;
                else if (low == "ai ultra 5x") monthly = 99.99;
                else if (low == "ai ultra 20x") monthly = 199.99;
            }

            if (priceOverride.HasValue && NumberInRange(priceOverride.Value, 0, 1e9))
            {
                monthly = priceOverride.Value;
            }

            double subUsd = -1;
            if (monthly >= 0)
            {
                subUsd = monthly * chargedSeconds / SecondsPerAverageMonth;
            }

            if (agentName == "Codex" && low == "prolite")
            {
                planName = "Pro 100";
            }
            else if (low == "plus" || low == "pro" || low == "max" || low == "max 5x" || low == "max 20x")
            {
                planName = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(low);
            }

            PlanDetailsInfo result = new PlanDetailsInfo();
            result.Plan = planName;
            result.SubscriptionUsd = subUsd;
            return result;
        }
    }
}
