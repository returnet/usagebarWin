using System;
using System.Collections.Generic;
using System.Globalization;
using UsageBar.Core.Logic;
using UsageBar.Core.Models;
using UsageBar.Core.SystemUtil;

namespace UsageBar.Core.Localization
{
    public static class Strings
    {
        private static readonly CultureInfo EnCulture = CultureInfo.GetCultureInfo("en-US");
        private static readonly CultureInfo KoCulture = CultureInfo.GetCultureInfo("ko-KR");

        private static readonly Dictionary<string, string[]> Table = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            { "five_hour", new[] { "5h", "5시간" } },
            { "weekly", new[] { "Weekly", "주간" } },
            { "day_unit", new[] { "d", "일" } },
            { "hour_unit", new[] { "h", "시간" } },
            { "minute_unit", new[] { "m", "분" } },
            { "ago", new[] { "ago", "전" } },
            { "reset_date_format", new[] { "MMM d, HH:mm", "MM/dd HH:mm" } },
            { "reset_year_format", new[] { "MMM d, yyyy, HH:mm", "yyyy/MM/dd HH:mm" } },
            { "update_time_format", new[] { "HH:mm", "HH:mm" } },
            { "reset_unknown", new[] { "Reset time unknown", "리셋 시간 알 수 없음" } },
            { "reset_expired", new[] { "Reset · awaiting update", "리셋됨 · 갱신 대기" } },
            { "age_unknown", new[] { "Snapshot age unknown", "스냅샷 경과 시간 알 수 없음" } },
            { "warn", new[] { "▲ Running low", "▲ 여유 적음" } },
            { "crit", new[] { "▲ Almost out", "▲ 거의 소진" } },
            { "tightest_limit", new[] { "Tightest limit", "가장 빠듯한 한도" } },
            { "selected_agent", new[] { "Top agent", "대표 에이전트" } },
            { "remaining", new[] { "left", "남음" } },
            { "updated", new[] { "Updated", "업데이트" } },
            { "fetching", new[] { "Fetching…", "조회 중…" } },
            { "loading", new[] { "Loading usage…", "사용량을 불러오는 중…" } },
            { "icon", new[] { "Display", "표시 설정" } },
            { "vbars", new[] { "3 bars · vertical", "막대 3개 · 세로" } },
            { "hbars", new[] { "3 bars · horizontal", "막대 3개 · 가로" } },
            { "lowest", new[] { "Lowest %", "최저 %" } },
            { "agent", new[] { "Top agent %", "대표 에이전트 %" } },
            { "color_icon", new[] { "Color icon", "컬러 아이콘" } },
            { "pace_delta", new[] { "Show vs. pace", "페이스 대비 표시" } },
            { "ahead_of_pace", new[] { "%@ ahead of pace", "페이스보다 %@ 여유" } },
            { "behind_pace", new[] { "%@ behind pace", "페이스보다 %@ 초과 사용" } },
            { "on_pace", new[] { "On pace", "페이스와 동일" } },
            { "agent_to_show", new[] { "Agents to show", "표시할 에이전트" } },
            { "cost_analysis", new[] { "Cost analysis", "사용금액 분석" } },
            { "refresh", new[] { "Refresh", "새로 고침" } },
            { "quit", new[] { "Quit UsageBar", "UsageBar 종료" } },
            { "language", new[] { "Language", "언어" } },
            { "language_auto", new[] { "Auto", "자동" } },
            { "language_en", new[] { "English", "English" } },
            { "language_ko", new[] { "한국어", "한국어" } },
            { "timeout", new[] { "Timed out", "시간 초과" } },
            { "no_snapshot", new[] { "No snapshot", "스냅샷 없음" } },
            { "unreadable_snapshot", new[] { "Couldn’t read snapshot", "스냅샷을 읽을 수 없음" } },
            { "no_data", new[] { "No data", "데이터 없음" } },
            { "not_installed", new[] { "Not installed", "설치되지 않음" } },
            { "cli_error", new[] { "agy error", "agy 오류" } },
            { "unparsed", new[] { "Couldn’t parse output", "출력을 해석할 수 없음" } },
            { "read_failed", new[] { "Couldn’t read data", "데이터를 읽을 수 없음" } },
            { "invalid_usage", new[] { "Couldn’t read usage", "사용량을 읽을 수 없음" } },
            { "invalid_reset", new[] { "Couldn’t read reset time", "리셋 시간을 읽을 수 없음" } },
            { "invalid_window", new[] { "Couldn’t read usage window", "사용량 기간을 읽을 수 없음" } },
            { "cost_tip", new[] {
                "Weekly API price estimate / subscription cost. The cost is one week of the plan times the quota used or the time elapsed, whichever is larger, so running below pace lowers x. x is the API estimate divided by that cost. ≥ marks a lower bound. Without a valid weekly reset, amounts cover the last 7 days.",
                "주간 API 요금 추정액 / 구독료입니다. 구독료는 1주 요금에 쿼터 사용률과 시간 경과율 중 큰 값을 곱합니다. 페이스보다 덜 쓰면 x가 낮아집니다. x는 API 추정액이 구독료의 몇 배인지 나타냅니다. ≥는 최솟값입니다. 유효한 주간 리셋 시각이 없으면 최근 7일을 계산합니다."
            } },
            { "calculating", new[] { "Calculating…", "계산 중…" } },
            { "no_supported_cli", new[] { "No supported CLI or app installed", "설치된 지원 CLI나 앱이 없습니다" } },
            { "no_agents_shown", new[] { "No agents switched on in Settings", "설정에서 표시할 에이전트를 켜세요" } },
            { "settings", new[] { "Settings", "설정" } },
            { "refresh_rate", new[] { "Refresh interval", "재조회 간격" } },
            { "rate_values", new[] { "%1s on open · %2s otherwise", "열 때 %1초 · 평소 %2초" } },
            { "rate_tip", new[] {
                "Minimum time between automatic refreshes, when you open the menu and in the background.",
                "자동 재조회 사이의 최소 간격입니다. 메뉴를 열 때와 백그라운드에 각각 적용됩니다."
            } },
            { "signed_out", new[] { "Sign in to the app first", "앱에 로그인하세요" } },
            { "cache_read_failed", new[] { "Couldn’t read usage cache", "사용량 캐시를 읽을 수 없음" } },
            { "cache_stale", new[] { "Usage cache is stale", "사용량 캐시가 오래됨" } },
            { "cache_time_unknown", new[] { "Cache age unknown", "캐시 경과 시간 알 수 없음" } },
            { "fetch_launch_failed", new[] { "Couldn’t start usage refresh", "사용량 조회를 시작할 수 없음" } },
            { "fetch_failed", new[] { "Usage refresh failed", "사용량 조회 실패" } },
            { "fetch_slow", new[] { "Usage refresh is taking longer than expected", "사용량 조회 지연 중" } },
            // Windows additions
            { "start_with_windows", new[] { "Start with Windows", "Windows 시작 시 자동 실행" } },
            { "open_usagebar", new[] { "Open UsageBar", "UsageBar 열기" } },
            { "back", new[] { "Back", "뒤로" } },
            { "drag_hint", new[] { "Hold an agent card for 1.2s to reorder", "에이전트 카드를 1.2초 눌러 순서 변경" } }
        };

        public static string LanguageFor(string choice, string systemCultureName)
        {
            if (string.Equals(choice, "ko", StringComparison.OrdinalIgnoreCase)) return "ko";
            if (string.Equals(choice, "en", StringComparison.OrdinalIgnoreCase)) return "en";
            if (!string.IsNullOrEmpty(systemCultureName))
            {
                if (systemCultureName.Equals("ko", StringComparison.OrdinalIgnoreCase) ||
                    systemCultureName.StartsWith("ko-", StringComparison.OrdinalIgnoreCase) ||
                    systemCultureName.StartsWith("ko_", StringComparison.OrdinalIgnoreCase))
                {
                    return "ko";
                }
            }
            return "en";
        }

        public static string UiLanguage(string choice)
        {
            return LanguageFor(choice, CultureInfo.CurrentUICulture.Name);
        }

        public static string Tr(string key, string lang)
        {
            string[] pair;
            if (!Table.TryGetValue(key, out pair)) return key;
            return lang == "ko" ? pair[1] : pair[0];
        }

        public static string FmtDate(double epoch, string formatKey, string lang)
        {
            if (!RowModel.NumberInRange(epoch, 0, RowModel.MaxEpoch)) return "";
            try
            {
                DateTime utc = AtomicFile.UnixEpoch.AddSeconds(epoch);
                DateTime local = utc.ToLocalTime();
                CultureInfo culture = lang == "ko" ? KoCulture : EnCulture;
                string fmt = Tr(formatKey, lang);
                return local.ToString(fmt, culture);
            }
            catch
            {
                return "";
            }
        }

        public static string DurationText(double secs, string lang)
        {
            if (secs < 0) secs = 0;
            long whole = (long)Math.Floor(secs);
            if (whole >= 86400)
            {
                long days = whole / 86400;
                long hrs = (whole % 86400) / 3600;
                return days.ToString(CultureInfo.InvariantCulture) + Tr("day_unit", lang) + " " +
                       hrs.ToString(CultureInfo.InvariantCulture) + Tr("hour_unit", lang);
            }
            long totalMin = whole / 60;
            long hh = totalMin / 60;
            long mm = totalMin % 60;
            if (hh > 0)
            {
                return hh.ToString(CultureInfo.InvariantCulture) + Tr("hour_unit", lang) + " " +
                       mm.ToString("00", CultureInfo.InvariantCulture) + Tr("minute_unit", lang);
            }
            return mm.ToString(CultureInfo.InvariantCulture) + Tr("minute_unit", lang);
        }

        public static string WindowText(string lbl, string lang)
        {
            if (lbl == "5h") return Tr("five_hour", lang);
            if (lbl == "7d") return Tr("weekly", lang);
            return lbl ?? "";
        }

        public static string PctText(double value)
        {
            long rounded = RowModel.RoundAwayFromZero(value);
            return rounded.ToString(CultureInfo.InvariantCulture) + "%";
        }

        public static string DeltaText(double deltaValue)
        {
            long rounded = RowModel.RoundAwayFromZero(deltaValue);
            if (rounded > 0) return "+" + rounded.ToString(CultureInfo.InvariantCulture) + "%p";
            if (rounded < 0) return "\u2212" + (-rounded).ToString(CultureInfo.InvariantCulture) + "%p";
            return "0%p";
        }

        public static string DeltaDescription(double deltaValue, string lang)
        {
            long rounded = RowModel.RoundAwayFromZero(deltaValue);
            if (rounded == 0) return Tr("on_pace", lang);
            string key = rounded < 0 ? "behind_pace" : "ahead_of_pace";
            long mag = rounded < 0 ? -rounded : rounded;
            return Tr(key, lang).Replace("%@", mag.ToString(CultureInfo.InvariantCulture) + "%p");
        }

        public static string ResetText(UsageRow row, double wallNow, string lang)
        {
            if (row == null) return Tr("reset_unknown", lang);
            double resetE = row.Reset;
            if (!RowModel.NumberInRange(resetE, 0, RowModel.MaxEpoch) || resetE == 0)
            {
                return Tr("reset_unknown", lang);
            }
            if (!RowModel.NumberInRange(wallNow, 0, RowModel.MaxEpoch))
            {
                return Tr("reset_unknown", lang);
            }
            double secsLeft = resetE - wallNow;
            if (row.ResetExpired || secsLeft <= 0) return Tr("reset_expired", lang);
            if (secsLeft < 86400) return "\u21BB " + DurationText(secsLeft, lang);
            string formatKey = secsLeft >= 31536000 ? "reset_year_format" : "reset_date_format";
            string dateLabel = FmtDate(resetE, formatKey, lang);
            if (string.IsNullOrEmpty(dateLabel)) return Tr("reset_unknown", lang);
            return "\u21BB " + dateLabel;
        }

        public static string AgeText(UsageRow row, double updatedEpoch, double wallNow, double staleLimit, string lang)
        {
            if (row == null || row.State == "error") return "";
            if (!RowModel.NumberInRange(row.Age, 0, RowModel.MaxEpoch)) return Tr("age_unknown", lang);
            if (!RowModel.NumberInRange(wallNow, updatedEpoch, RowModel.MaxEpoch)) return Tr("age_unknown", lang);
            double cacheElapsed = updatedEpoch == 0 ? 0 : (wallNow - updatedEpoch);
            double snapshotAge = row.Age + cacheElapsed;
            if (snapshotAge <= staleLimit) return "";
            return DurationText(snapshotAge, lang) + " " + Tr("ago", lang);
        }

        public static string ErrorText(UsageRow row, string lang)
        {
            if (row == null) return Tr("read_failed", lang);
            string code = row.Error ?? "";
            string detail = row.ErrorDetail ?? "";
            if (code == "cli_error" && detail.Length > 0)
            {
                return Tr("cli_error", lang) + " (" + detail + ")";
            }
            if (detail == "quota_disabled")
            {
                return Tr("invalid_usage", lang);
            }
            if (code == "read_failed" && (detail == "invalid_usage" || detail == "invalid_reset" || detail == "invalid_window"))
            {
                return Tr(detail, lang);
            }
            if (Table.ContainsKey(code))
            {
                return Tr(code, lang);
            }
            return Tr("read_failed", lang);
        }

        public static string RateText(double scale, string lang)
        {
            long openSec = RowModel.RoundAwayFromZero(RowModel.OpenCooldown * scale);
            long bgSec = RowModel.RoundAwayFromZero(RowModel.RefreshInterval * scale);
            return Tr("rate_values", lang)
                .Replace("%1", openSec.ToString(CultureInfo.InvariantCulture))
                .Replace("%2", bgSec.ToString(CultureInfo.InvariantCulture));
        }
    }
}
