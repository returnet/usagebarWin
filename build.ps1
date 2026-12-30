param(
    [string]$InstallDir = "",
    [switch]$NoInstall,
    [switch]$NoLaunch,
    [switch]$AutoStart
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$fwDir = Join-Path $env:SystemRoot "Microsoft.NET\Framework64\v4.0.30319"
$csc = Join-Path $fwDir "csc.exe"
if (-not (Test-Path $csc)) {
    throw "Windows built-in C# compiler not found: $csc"
}

$buildDir = Join-Path $repoRoot "build"
New-Item -ItemType Directory -Force -Path $buildDir | Out-Null
$outExe = Join-Path $buildDir "UsageBar.exe"

$sources = @()
$sources += Get-ChildItem -Path (Join-Path $repoRoot "src\UsageBar.Core") -Recurse -Filter "*.cs" | Sort-Object FullName | Select-Object -ExpandProperty FullName
$sources += Get-ChildItem -Path (Join-Path $repoRoot "src\UsageBar.App") -Recurse -Filter "*.cs" | Sort-Object FullName | Select-Object -ExpandProperty FullName

$refs = @(
    (Join-Path $fwDir "mscorlib.dll"),
    (Join-Path $fwDir "System.dll"),
    (Join-Path $fwDir "System.Core.dll"),
    (Join-Path $fwDir "System.Drawing.dll"),
    (Join-Path $fwDir "System.Windows.Forms.dll"),
    (Join-Path $fwDir "System.Net.Http.dll"),
    (Join-Path $fwDir "System.Xaml.dll"),
    (Join-Path $fwDir "WPF\WindowsBase.dll"),
    (Join-Path $fwDir "WPF\PresentationCore.dll"),
    (Join-Path $fwDir "WPF\PresentationFramework.dll")
)

$iconPath = Join-Path $repoRoot "assets\UsageBar.ico"
$manifestPath = Join-Path $repoRoot "src\UsageBar.App\app.manifest"

$cscArgs = @(
    "/nologo",
    "/target:winexe",
    "/platform:anycpu",
    "/optimize+",
    "/nostdlib+",
    "/codepage:65001",
    "/utf8output",
    "/win32icon:$iconPath",
    "/win32manifest:$manifestPath",
    "/out:$outExe"
)
foreach ($r in $refs) { $cscArgs += "/r:$r" }
foreach ($s in $sources) { $cscArgs += $s }

Write-Host "Building $outExe with built-in .NET Framework 4.8 csc.exe..."
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "csc.exe build failed with exit code $LASTEXITCODE"
}

$exeInfo = Get-Item $outExe
Write-Host ("Built successfully: {0} ({1:N0} bytes)" -f $exeInfo.FullName, $exeInfo.Length)

if ($NoInstall) {
    exit 0
}

if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    $InstallDir = Join-Path $env:LOCALAPPDATA "UsageBar"
}
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
$installedExe = Join-Path $InstallDir "UsageBar.exe"

# Gracefully stop any running copy at the install path before replacing it.
$running = Get-Process -Name "UsageBar" -ErrorAction SilentlyContinue | Where-Object {
    try { $_.Path -and ([System.IO.Path]::GetFullPath($_.Path) -ieq [System.IO.Path]::GetFullPath($installedExe)) }
    catch { $false }
}
if ($running) {
    Write-Host "Stopping existing UsageBar process..."
    foreach ($p in $running) {
        try { $p.CloseMainWindow() | Out-Null } catch {}
    }
    Start-Sleep -Milliseconds 600
    foreach ($p in $running) {
        if (-not $p.HasExited) {
            try { $p.Kill(); $p.WaitForExit(3000) | Out-Null } catch {}
        }
    }
}

$tmpDest = "$installedExe.new"
Copy-Item -Force -Path $outExe -Destination $tmpDest
Move-Item -Force -Path $tmpDest -Destination $installedExe
Write-Host "Installed: $installedExe"

# Create Start Menu shortcut (best-effort)
try {
    $programsDir = [Environment]::GetFolderPath("Programs")
    if ($programsDir -and (Test-Path $programsDir)) {
        $shortcutPath = Join-Path $programsDir "UsageBar.lnk"
        $wsh = New-Object -ComObject WScript.Shell
        $sc = $wsh.CreateShortcut($shortcutPath)
        $sc.TargetPath = $installedExe
        $sc.WorkingDirectory = $InstallDir
        $sc.IconLocation = "$installedExe,0"
        $sc.Description = "UsageBar - Claude, Codex, Agy quota tray monitor"
        $sc.Save()
        Write-Host "Shortcut created: $shortcutPath"
    }
} catch {
    Write-Warning "Could not create Start Menu shortcut: $($_.Exception.Message)"
}

if ($AutoStart) {
    try {
        $runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
        Set-ItemProperty -Path $runKey -Name "UsageBar" -Value ('"' + $installedExe + '"')
        Write-Host "Registered Windows startup entry: HKCU\...\Run\UsageBar"
    } catch {
        Write-Warning "Could not register startup entry: $($_.Exception.Message)"
    }
}

if (-not $NoLaunch) {
    Start-Process -FilePath $installedExe -WorkingDirectory $InstallDir
    Write-Host "Launched: $installedExe"
}
