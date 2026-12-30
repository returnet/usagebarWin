# UsageBar for Windows development

[User guide](../README.md) · [한국어 사용 안내](../README.ko.md)

## Project layout

| Path | Role |
| --- | --- |
| `src/UsageBar.App/Program.cs` | Entry point, single instance, command line modes |
| `src/UsageBar.App/Tray/` | `NotifyIcon`, scheduler, context menu (`TrayController`), GDI+ icon drawing (`TrayIconRenderer`), theme detection |
| `src/UsageBar.App/UI/` | WPF flyout and settings (`FlyoutWindow`), colors, PNG previews |
| `src/UsageBar.Core/Collectors/` | Claude, Codex and Agy adapters and cache publication |
| `src/UsageBar.Core/Accounting/` | Token log scanning, pricing, protobuf and `winsqlite3` readers |
| `src/UsageBar.Core/` | `Config`, `Json`, `Localization`, `Logic`, `Models`, `System` (atomic files, job-object processes, tool discovery) |
| `build.ps1`, `build.cmd` | Compile, install, create the shortcut and launch |
| `docs/images/` | Screenshots used in the READMEs, made from synthetic data |

## Build and preview

```powershell
.\build.ps1 -NoInstall
.\build\UsageBar.exe --preview "$env:TEMP\usagebar-preview"
```

The compiler is `%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`, so the code must stay within **C# 5**: no `?.`, `$"..."`, `nameof` or expression-bodied members. References are .NET Framework 4.8 assemblies only. There is no project file and no NuGet. A test suite is not part of this repository.

| Mode | Effect |
| --- | --- |
| (none) | Run the tray app. A second launch asks the first to open its flyout. |
| `--fetch` | Collect once and write the cache. Exit code 0 also when another fetch holds the lock. |
| `--status` | Print the detected CLIs and apps, then the cache. |
| `--preview <dir> [usage.json]` | Write four flyout images and an icon sheet. |

`--fetch` and `--status` accept `--cache-dir` and `--home-dir`. The preview uses synthetic data unless you pass a cache file. Its `icons.png` sheet draws the percentage styles as inline labels, not as the framed tray icon. Review images made from real data before sharing them.

The GUI executable returns immediately from a console. Use `Start-Process -Wait`, or pipe the output (`| Out-String`) to wait for it.

## Collector, cache and UI

The tray app runs itself with `--fetch` in a child process. The collector takes a named mutex, samples the time once, starts the three live reads together, adds plan and cost data, and atomically writes `%LOCALAPPDATA%\UsageBar\cache\usage.json`. The UI reads at most 1 MiB, compares the bytes to detect changes, and validates a changed cache before using it. If the cache is unreadable it keeps the last good data and says so.

The scheduler ticks every 10 seconds, or every second while the flyout is open. At the normal setting a fetch is due 300 seconds after the last attempt, and opening the flyout requests one after 60 seconds. `refreshStep` (0 to 9, normal 5) scales both by 0.5 to 2. Data counts as stale after 600 seconds or two scaled intervals, whichever is longer. Scheduled fetches pause while the session is locked or disconnected or the screen saver runs. After seven days the app restarts itself with `--restart`, which waits for the old instance to release the single-instance mutex.

### Sources

- **Claude**: `claude -p /usage --safe-mode --no-session-persistence --verbose --output-format stream-json`, reading `usage_report.rate_limits.limits` kinds `session` (5h) and `weekly_all` (7d), with a 10 second timeout. On failure: a status line snapshot at most 10 minutes old, otherwise the newer of the snapshot and the last sample in the desktop app's `plan-usage-history.json`. The snapshot is read only when the CLI is installed. Previously published rows are kept if they are newer. A bundled desktop CLI that fails is skipped for 15 minutes.
- **Codex**: `account/rateLimits/read` over `codex app-server` JSON-RPC (20 seconds). If it yields no quota window, the newest `token_count` event in the last 2,000,000 bytes of the five most recently modified rollout logs.
- **Agy**: `agy usage`, or `agy -p /usage` (60 seconds), parsing tab-separated rows. Without a CLI, the Antigravity app's `language_server` is started with a random CSRF token, queried on 127.0.0.1 (`RetrieveUserQuotaSummary`, `GetUserStatus`) within 25 seconds, and stopped.

### Cache schema

Top level: `updated` (Unix epoch seconds at the start of collection) and `rows`.

| Row field | Meaning |
| --- | --- |
| `group` | `Claude`, `Codex`, `agy`, `agy Gemini` or `agy Claude/GPT` |
| `agent` | `Claude`, `Codex` or `Agy` |
| `key` | Palette key: `claude`, `codex`, `agy`, `agy2`. The summary and icons skip `agy2`. |
| `sub` | `Gemini` or `Claude / GPT` for Agy model groups |
| `label` | `5h`, `7d`, `2d`, `90m`, or `?` for an unknown duration |
| `used`, `remaining` | 0–100, or `-1` on errors |
| `pace` | Expected remaining percentage at even use, or `-1` |
| `state` | `ok`, `warn` (≤15% or below pace), `crit` (≤5%) or `error` |
| `reset`, `reset_expired` | Reset time, 0 if unknown, and whether it had passed |
| `age` | Snapshot age at collection, `-1` if unknown |
| `error`, `error_detail` | See below |
| `absent` | Neither CLI nor desktop app is installed |

The first row of each agent may also carry `plan`, `period_start`, `api_usd`, `subscription_usd` (negative means unavailable), `lower_bound` and `calculating`.

### Error codes

| `error` | When |
| --- | --- |
| `not_installed` | No CLI or desktop app |
| `no_snapshot`, `unreadable_snapshot` | Claude snapshot missing or invalid |
| `signed_out` | The Antigravity server has no login |
| `no_data` | No supported quota window |
| `timeout` | Agy exceeded its deadline |
| `cli_error` | Agy failed; `error_detail` is the exit status |
| `unparsed` | No recognizable Agy rows |
| `read_failed` | Other failure. `error_detail` may be `invalid_usage`, `invalid_reset`, `invalid_window` or `quota_disabled`. |

Each source fails on its own, so one error leaves the other agents' rows intact.

## Plan and cost accounting

The period starts 604,800 seconds before the weekly reset (the Gemini one for Agy), or covers the trailing seven days. The subscription charge is the monthly price times `max(weekly used share, elapsed time)` divided by 2,629,800 seconds. `claudeMonthlyUSD`, `codexMonthlyUSD` and `agyMonthlyUSD` in `settings.json` override the built-in prices.

Rates are in `Accounting/PricingTable.cs`, in USD per million tokens as of 2026-12-25. Logs:

- Claude: `%USERPROFILE%\.claude\projects\**\*.jsonl`
- Codex: `%USERPROFILE%\.codex\sessions\yyyy\mm\dd\rollout-*.jsonl`
- Agy: `*.db` under `%USERPROFILE%\.gemini\antigravity-cli\conversations` and `...\antigravity\conversations`, read with `winsqlite3.dll`

Each agent gets 8 seconds of scanning. Unfinished scans resume from a checksummed state file (`Claude-tokens-v1`, `Codex-tokens-v2`, `Agy-tokens-v1`). Bump the version when stored token semantics change. JSONL files are assumed to be append-only and are rescanned when replaced or truncated. Events are deduplicated across files. No new scan starts 40 seconds into a collection.

The Agy plan name comes from a probe at most once a day: `agy --settings <temp file>` in a pseudo console, in an empty folder, without input. The temporary status line runs `UsageBar.exe --extract-plan`, which writes only a validated `plan_tier`.

## Processes and safety limits

Child processes run in a job object that kills the tree when closed. Standard output over 1 MiB ends a command with status 65, and a timeout reports 143.

## Localization

`Localization/Strings.cs` maps each key to English and Korean. Add both and read them with `Strings.Tr(key, lang)`. Keep labels, states and error codes in the cache language-neutral.

## Windows pitfalls

- A `ContextMenuStrip` that is empty at `Opening` arrives with `e.Cancel` set. Reset it after filling the menu, or the first right-click shows nothing.
- A second window shown while dragging must set `ShowActivated = false`, or the flyout deactivates and closes.
- **Controlled folder access** can block the freshly built exe from writing under Documents. Send preview output elsewhere.
