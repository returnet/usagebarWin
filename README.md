[English](README.md) · [한국어](README.ko.md)

# UsageBar for Windows

UsageBar is a Windows system tray app that shows the percentage of quota remaining for Claude, Codex, and Agy. It is written in C# and built with the compiler that ships with Windows. It is a Windows port of [returnet/usagebar](https://github.com/returnet/usagebar) for macOS.

UsageBar is an unofficial project. It is not affiliated with or endorsed by Anthropic, OpenAI or Google.

![UsageBar flyout in English, dark appearance](docs/images/menu-dark-en.png)
![UsageBar flyout in Korean, light appearance](docs/images/menu-light-ko.png)

The screenshots use made-up figures.

## Install with an AI agent

Give your coding agent this repository's address and ask it to install UsageBar:

```text
Install https://github.com/returnet/usagebarWin on this PC.
```

### Instructions for the agent

Run these in PowerShell. No administrator rights, SDK or package manager are needed.

1. **Check the compiler.** This must print `True`:

   ```powershell
   Test-Path "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
   ```

2. **Get the source** into a folder outside Documents and Desktop. With git:

   ```powershell
   git clone https://github.com/returnet/usagebarWin.git "$env:USERPROFILE\usagebarWin"
   cd "$env:USERPROFILE\usagebarWin"
   ```

   Without git:

   ```powershell
   $zip = "$env:TEMP\usagebarWin.zip"
   Invoke-WebRequest https://github.com/returnet/usagebarWin/archive/refs/heads/main.zip -OutFile $zip -UseBasicParsing
   Expand-Archive $zip "$env:USERPROFILE" -Force
   cd "$env:USERPROFILE\usagebarWin-main"
   ```

3. **Build, install and launch.** Add `-AutoStart` only if the user wants UsageBar to start with Windows. Ask if they have not said.

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
   ```

4. **Verify.** The first command must list a process under `%LOCALAPPDATA%\UsageBar`. The others collect once and print the detected tools and the result.

   ```powershell
   Get-Process UsageBar | Select-Object Id, Path
   $exe = "$env:LOCALAPPDATA\UsageBar\UsageBar.exe"
   Start-Process -Wait $exe -ArgumentList "--fetch"
   & $exe --status | Out-String
   ```

   If the process is gone after your shell command ends, ask the user to start **UsageBar** from the Start menu.

5. **Report to the user.**
   - The tray icon may be hidden in the taskbar overflow (**^**). They can drag it onto the taskbar.
   - For each line of `--status` that says `cli=(none), app=(none)`, that agent is not installed. Install it only if the user wants it (see [Requirements](#requirements)).
   - Signing in is interactive and is the user's job: `claude` (then `/login`), `codex login`, or `agy`.

The install is complete when step 4 shows the running process. A row with an `error` in the `--status` output means that one source could not be read. See [Troubleshooting](#troubleshooting).

## Requirements

- Windows 10 version 1903 or later, or Windows 11, 64-bit, with .NET Framework 4.8 (included in Windows).
- For each agent you want to monitor, install and sign in to its CLI or its desktop app (Claude, ChatGPT/Codex or Antigravity). UsageBar looks for a desktop app only when that agent has no CLI. An agent with neither is hidden.

```powershell
winget install Anthropic.ClaudeCode
winget install OpenAI.Codex
winget install Google.AntigravityCLI
```

UsageBar searches the WinGet links and package folders, `%USERPROFILE%\.local\bin`, `%APPDATA%\npm` and your PATH.

## Build, install and run

```powershell
git clone https://github.com/returnet/usagebarWin.git
cd usagebarWin
.\build.cmd
```

`build.cmd` runs `build.ps1`, which:

1. Compiles `build\UsageBar.exe` with Windows' built-in `csc.exe`.
2. Stops a running copy at the install path and replaces it at `%LOCALAPPDATA%\UsageBar\UsageBar.exe`.
3. Creates a Start menu shortcut.
4. Starts UsageBar in the system tray.

| Option | Effect |
| --- | --- |
| `-NoInstall` | Build only, to `build\UsageBar.exe` |
| `-NoLaunch` | Install without starting |
| `-InstallDir "C:\Tools\UsageBar"` | Install to another folder |
| `-AutoStart` | Also start UsageBar with Windows (`HKCU\...\Run\UsageBar`) |

**Start with Windows** can also be switched in the app. **Update** by pulling the source and running `.\build.cmd` again.

### Uninstall

Quit UsageBar from its tray menu, then:

```powershell
Remove-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name UsageBar -ErrorAction SilentlyContinue
Remove-Item -Recurse -Force "$env:LOCALAPPDATA\UsageBar"
Remove-Item -Force "$([Environment]::GetFolderPath('Programs'))\UsageBar.lnk"
```

## Use the tray app

- **Left-click** the icon to open or close the flyout.
- **Right-click** it for Open, Refresh, Settings, Start with Windows and Quit.
- **Hold an agent card for 1.2 seconds** and drag it up or down to reorder agents.
- In the flyout, `Esc` goes back or closes, `F5` or `Ctrl+R` refreshes, and `Ctrl+Q` quits.

![The icon styles in color and monochrome](docs/images/icons.png)

From left to right: vertical bars, horizontal bars, **Lowest %**, **Top agent %**, and the two percentage styles with **Show vs. pace**.

**Settings** holds the options:

- **Display**: three vertical or horizontal bars, **Lowest %**, or **Top agent %**. Each bar shows the lowest remaining percentage for an agent. The percentage styles draw the number inside a frame in the agent or warning color.
- **Color icon**: color or monochrome.
- **Show vs. pace** (percentage styles): the difference between actual and expected remaining quota in percentage points. **+12** is 12 points ahead of pace, **−8** is 8 behind.
- **Agents to show**: unchecked agents are neither shown nor queried.
- **Cost analysis**: on by default.
- **Language**: Automatic, English or 한국어.
- **Refresh interval**: ten notches from 0.5 to 2 times the normal 60 seconds (on opening) and 300 seconds (otherwise).

### Read the flyout

**100%** means the quota window is unused. The bar fills to the remaining percentage. The pace tick marks what would remain if you used the quota evenly through the window. **Running low** means at most 15% remains or less than the pace tick. **Almost out** means 5% or less.

The top summary and the icons consider only the longest window of each agent, for example the weekly one when there are 5-hour and weekly windows. For Agy they use the Gemini quota only.

Background refresh pauses while the session is locked or disconnected, or the screen saver runs. UsageBar restarts itself after seven days of running.

### Plan and cost

**Claude [Pro] $86.40 / $2.07 x41.7** means the recorded tokens would cost about $86.40 at standard API rates and $2.07 of the subscription is charged against them. That charge is one week of the plan times the weekly quota used or the time elapsed, whichever is larger. Both amounts cover the current weekly window. If the weekly reset is unknown, they cover the last seven days and the multiple is hidden. The multiple is also hidden while at least 98% of the weekly quota remains.

These are estimates from logs on this PC. They exclude other devices, taxes and discounts. **≥** marks a lower bound, **–** means unknown, and **Calculating…** means the scan continues on the next refresh.

| Agent | Default monthly prices |
| --- | --- |
| Claude | Pro $20 · Max 5x $100 · Max 20x $200 |
| Codex | Plus $20 · Pro 100 $100 · Pro $200 |
| Agy | Google AI Plus $4.99 · Pro $19.99 · Ultra 5x $99.99 · Ultra 20x $199.99 |

To override a price, quit UsageBar, add the keys to `%LOCALAPPDATA%\UsageBar\settings.json`, and start it again:

```json
{ "claudeMonthlyUSD": 20, "codexMonthlyUSD": 100, "agyMonthlyUSD": 19.99 }
```

Add them to the existing object if the file already has settings.

## Data sources

- **Claude**: `claude -p /usage`, a local command that sends no prompt. If it fails, UsageBar uses the newest of its last good result, the optional status line snapshot and the usage history saved by the Claude desktop app.
- **Codex**: `account/rateLimits/read` from `codex app-server`, falling back to the recent session logs in `%USERPROFILE%\.codex\sessions`.
- **Agy**: `agy usage` (or `agy -p /usage`). With only the Antigravity app, UsageBar starts the app's language server briefly and asks it over localhost.

### Optional: Claude status line snapshot

Save as `%USERPROFILE%\.claude\usagebar-statusline.ps1`:

```powershell
$raw = [Console]::In.ReadToEnd()
if (-not $raw) { exit 0 }
$obj = $raw | ConvertFrom-Json
if (-not $obj.rate_limits) { exit 0 }
$limits = @{}
if ($obj.rate_limits.five_hour) { $limits.five_hour = $obj.rate_limits.five_hour }
if ($obj.rate_limits.seven_day) { $limits.seven_day = $obj.rate_limits.seven_day }
if ($limits.Count -eq 0) { exit 0 }
$dir = Join-Path $env:USERPROFILE ".cache\claude-usage"
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$payload = @{ captured_at = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds(); rate_limits = $limits }
$tmp = Join-Path $dir "rate_limits.tmp"
$payload | ConvertTo-Json -Depth 5 -Compress | Set-Content -Encoding UTF8 -Path $tmp
Move-Item -Force -Path $tmp -Destination (Join-Path $dir "rate_limits.json")
```

Then merge this into `%USERPROFILE%\.claude\settings.json`. If you already have a status line, call the writer from your existing command instead.

```json
{
  "statusLine": {
    "type": "command",
    "command": "powershell -NoProfile -ExecutionPolicy Bypass -File \"%USERPROFILE%\\.claude\\usagebar-statusline.ps1\""
  }
}
```

## Privacy

UsageBar makes no requests to the internet itself. The CLIs and app components it runs manage their own sign-in and network traffic. UsageBar never opens their credential files.

It reads the Claude snapshot and desktop app history, and estimates cost from local Claude project logs, Codex session logs and Agy conversation databases. To learn the Agy plan name, at most once a day it starts `agy` in an empty temporary folder without typing anything and reads only the plan name from its status line.

Settings are in `%LOCALAPPDATA%\UsageBar\settings.json` and data in `%LOCALAPPDATA%\UsageBar\cache`. The scan cache holds file paths, timestamps, hashes and token counts, not conversation text.

## Troubleshooting

| Message or symptom | What to check |
| --- | --- |
| No tray icon | Look in the taskbar overflow (**^**). Start **UsageBar** from the Start menu. |
| An agent is missing | Neither its CLI nor its desktop app was found. Run `UsageBar.exe --status`. |
| **No snapshot** | `claude -p /usage` returned no quota and there is no snapshot file. Check that you are signed in. |
| **Sign in to the app first** | Sign in to the Antigravity app. |
| **No data** | The source returned no quota windows. Use the agent once, then refresh. |
| **Timed out** / **agy error (n)** | Run `agy -p /usage` in a terminal. |
| **Couldn’t read data** | Check that the CLI runs and its files are readable. |
| **Reset · awaiting update** | The window has reset. The figure updates on the next successful refresh. |
| `--preview` crashes | Windows **Controlled folder access** blocks new programs from writing to Documents and similar folders. Choose another output folder. |

See the [developer guide](docs/DEVELOPMENT.md) for the cache schema and internals.

## License

[MIT](LICENSE)
