using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using UsageBar.App.UI;
using UsageBar.Core.Config;
using UsageBar.Core.Localization;
using UsageBar.Core.Logic;
using UsageBar.Core.Models;
using UsageBar.Core.SystemUtil;

namespace UsageBar.App.Tray
{
    public sealed class TrayController : IFlyoutActions, IDisposable
    {
        public const string RestartArg = "--restart";
        private const int SPI_GETSCREENSAVERRUNNING = 114;
        private const int WM_POWERBROADCAST = 0x0218;
        private const int PBT_APMPOWERSTATUSCHANGE = 0x000A;
        private const int PBT_POWERSETTINGCHANGE = 0x8013;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SystemParametersInfo(int uiAction, int uiParam, ref bool pvParam, int fWinIni);

        private readonly AppPaths _paths;
        private readonly SettingsStore _settingsStore;
        private readonly string _selfExePath;
        private readonly NotifyIcon _notifyIcon;
        private readonly ContextMenuStrip _contextMenu;
        private readonly FlyoutWindow _flyout;
        private readonly DispatcherTimer _bgTimer;
        private readonly DispatcherTimer _openTimer;

        private AppSettings _settings;
        private List<UsageRow> _allRows = new List<UsageRow>();
        private List<string> _absentAgents = new List<string>();
        private double _updatedEpoch;
        private byte[] _lastCacheBytes;
        private bool _cacheReadFailed;

        private Process _fetchProcess;
        private bool _fetchInFlight;
        private bool _refetchWanted;
        private string _fetchIssue = "";
        private double? _lastFetchStart;
        private double _launchedEpoch;
        private bool _sessionLocked;
        private Icon _currentIcon;
        private Font _menuBoldFont;
        private bool _disposed;

        public TrayController(AppPaths paths, string selfExePath)
        {
            _paths = paths;
            _settingsStore = new SettingsStore(paths);
            _selfExePath = selfExePath;
            _settings = _settingsStore.Load();
            _launchedEpoch = AtomicFile.NowEpoch();

            _flyout = new FlyoutWindow(this);
            _contextMenu = new ContextMenuStrip();
            _contextMenu.Opening += (s, e) =>
            {
                RebuildContextMenu();
                // WinForms presets Cancel while the menu is still empty, which swallowed the first right-click.
                e.Cancel = false;
            };

            _notifyIcon = new NotifyIcon();
            _notifyIcon.ContextMenuStrip = _contextMenu;
            _notifyIcon.Text = "UsageBar";
            _notifyIcon.MouseClick += OnTrayMouseClick;

            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

            _bgTimer = new DispatcherTimer();
            _bgTimer.Interval = TimeSpan.FromSeconds(RowModel.TickSeconds);
            _bgTimer.Tick += (s, e) => Tick(false);
            _bgTimer.Start();

            _openTimer = new DispatcherTimer();
            _openTimer.Interval = TimeSpan.FromSeconds(1);
            _openTimer.Tick += (s, e) => Tick(true);

            _flyout.IsVisibleChanged += (s, e) =>
            {
                if (_flyout.IsVisible)
                {
                    _openTimer.Start();
                    bool fetchChanged = PollFetch();
                    bool cacheChanged = ReloadIfChanged();
                    double scale = RowModel.RefreshScale(_settings.RefreshStep);
                    if (StartScheduledFetch(RowModel.OpenCooldown * scale, false))
                    {
                        fetchChanged = true;
                    }
                    if (cacheChanged || fetchChanged)
                    {
                        RefreshTrayIcon();
                        PushSnapshot();
                    }
                }
                else
                {
                    _openTimer.Stop();
                }
            };

            ReloadIfChanged();
            RefreshTrayIcon();
            _notifyIcon.Visible = true;
            PushSnapshot();

            // Trigger initial background refresh
            double initScale = RowModel.RefreshScale(_settings.RefreshStep);
            StartScheduledFetch(RowModel.RefreshInterval * initScale, IsSuppressed());
        }

        public void ShowFlyoutFromSignal()
        {
            if (_disposed) return;
            _flyout.Dispatcher.BeginInvoke(new Action(() =>
            {
                ReloadForDisplay();
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                _flyout.ShowAtTray(false, new Point(wa.Right - 40, wa.Bottom));
            }));
        }

        // A reload consumes the change, so the tray icon has to be redrawn here too.
        private void ReloadForDisplay()
        {
            if (ReloadIfChanged()) RefreshTrayIcon();
            PushSnapshot();
        }

        private void OnTrayMouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (_flyout.IsRecentlyClosed) return;
            ReloadForDisplay();
            _flyout.ToggleAtTray();
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock || e.Reason == SessionSwitchReason.RemoteDisconnect || e.Reason == SessionSwitchReason.ConsoleDisconnect)
            {
                _sessionLocked = true;
            }
            else if (e.Reason == SessionSwitchReason.SessionUnlock || e.Reason == SessionSwitchReason.RemoteConnect || e.Reason == SessionSwitchReason.ConsoleConnect)
            {
                _sessionLocked = false;
            }
        }

        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (_disposed) return;
            _flyout.Dispatcher.BeginInvoke(new Action(() =>
            {
                RefreshTrayIcon();
                if (_flyout.IsVisible) PushSnapshot();
            }));
        }

        private bool IsSuppressed()
        {
            if (_sessionLocked) return true;
            try
            {
                bool running = false;
                if (SystemParametersInfo(SPI_GETSCREENSAVERRUNNING, 0, ref running, 0) && running)
                {
                    return true;
                }
            }
            catch { }
            return false;
        }

        private void Tick(bool whileOpen)
        {
            if (_disposed) return;
            bool fetchChanged = PollFetch();
            bool cacheChanged = ReloadIfChanged();
            double scale = RowModel.RefreshScale(_settings.RefreshStep);
            if (StartScheduledFetch(RowModel.RefreshInterval * scale, IsSuppressed()))
            {
                fetchChanged = true;
            }
            if (cacheChanged || fetchChanged)
            {
                RefreshTrayIcon();
            }
            if (whileOpen && _flyout.IsVisible)
            {
                PushSnapshot();
            }
            if (!whileOpen && RestartDue())
            {
                RestartApp();
            }
        }

        private bool RestartDue()
        {
            if (_launchedEpoch <= 0 || _flyout.IsVisible || _fetchProcess != null) return false;
            return (AtomicFile.NowEpoch() - _launchedEpoch) >= RowModel.RestartAfterSeconds;
        }

        private void RestartApp()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(_selfExePath, RestartArg);
                psi.UseShellExecute = false;
                Process.Start(psi);
                QuitNow();
            }
            catch
            {
                _launchedEpoch = AtomicFile.NowEpoch() - RowModel.RestartAfterSeconds + 3600.0;
            }
        }

        private bool StartScheduledFetch(double interval, bool suppressed)
        {
            if (!SummaryLogic.FetchDue(AtomicFile.MonotonicSeconds(), _lastFetchStart, interval, suppressed))
            {
                return false;
            }
            return StartFetch();
        }

        private bool StartFetch()
        {
            if (_fetchProcess != null) return false;
            _lastFetchStart = AtomicFile.MonotonicSeconds();
            _fetchIssue = "";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = _selfExePath;
                psi.Arguments = "--fetch";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                _fetchProcess = Process.Start(psi);
            }
            catch
            {
                _fetchProcess = null;
            }
            _fetchInFlight = _fetchProcess != null;
            if (!_fetchInFlight) _fetchIssue = "fetch_launch_failed";
            return true;
        }

        private bool PollFetch()
        {
            if (_fetchProcess == null) return false;
            try
            {
                if (_fetchProcess.HasExited)
                {
                    EndFetch(_fetchProcess.ExitCode != 0 ? "fetch_failed" : "");
                    if (_refetchWanted)
                    {
                        _refetchWanted = false;
                        StartFetch();
                    }
                    return true;
                }
            }
            catch
            {
                EndFetch("fetch_failed");
                return true;
            }

            if (_fetchInFlight && _lastFetchStart.HasValue && (AtomicFile.MonotonicSeconds() - _lastFetchStart.Value) >= RowModel.FetchSlowSeconds)
            {
                _fetchInFlight = false;
                _fetchIssue = "fetch_slow";
                return true;
            }
            return false;
        }

        private void EndFetch(string issue)
        {
            try { _fetchProcess.Dispose(); } catch { }
            _fetchProcess = null;
            _fetchInFlight = false;
            _fetchIssue = issue;
        }

        private bool ReloadIfChanged()
        {
            byte[] raw;
            try
            {
                raw = AtomicFile.ReadLimitedBytes(_paths.UsageCachePath, RowModel.CacheByteLimit);
                if (raw == null)
                {
                    bool changed = !_cacheReadFailed && _updatedEpoch > 0;
                    _cacheReadFailed = _updatedEpoch > 0;
                    return changed;
                }
                if (_lastCacheBytes != null && raw.SequenceEqual(_lastCacheBytes))
                {
                    bool wasFailed = _cacheReadFailed;
                    _cacheReadFailed = false;
                    return wasFailed;
                }
                ValidatedCacheResult validated = SummaryLogic.ValidatedCache(raw);
                _allRows = validated.Rows;
                _absentAgents = validated.AbsentAgents;
                _updatedEpoch = validated.Updated;
                _lastCacheBytes = raw;
                _cacheReadFailed = false;
                return true;
            }
            catch
            {
                bool changed = !_cacheReadFailed;
                _cacheReadFailed = true;
                return changed;
            }
        }

        private void RefreshTrayIcon()
        {
            if (_disposed) return;
            List<UsageRow> arranged = SummaryLogic.ArrangedRows(_allRows, _settings);
            List<string> present = SummaryLogic.PresentAgents(_settings, _absentAgents);
            bool dark = ThemeDetector.IsTaskbarDarkTheme();
            string lang = Strings.UiLanguage(_settings.Language);

            int iconSize = TrayIconRenderer.RecommendedIconSize();
            Icon newIcon = TrayIconRenderer.CreateTrayIcon(iconSize, arranged, present, _absentAgents, _settings, dark);
            Icon oldIcon = _currentIcon;
            _currentIcon = newIcon;
            _notifyIcon.Icon = newIcon;
            if (oldIcon != null)
            {
                oldIcon.Dispose();
            }

            string tip = SummaryLogic.TitleTooltip(arranged, present, _absentAgents, _settings, lang);
            if (string.IsNullOrEmpty(tip)) tip = "UsageBar";
            if (tip.Length > 63) tip = tip.Substring(0, 62) + "\u2026";
            _notifyIcon.Text = tip;
        }

        private void PushSnapshot()
        {
            FlyoutWindow.RenderSnapshot snap = new FlyoutWindow.RenderSnapshot();
            snap.AllRows = _allRows;
            snap.AbsentAgents = _absentAgents;
            snap.UpdatedEpoch = _updatedEpoch;
            snap.WallNow = AtomicFile.NowEpoch();
            snap.Settings = _settings;
            snap.Dark = ThemeDetector.IsAppsDarkTheme();
            snap.Language = Strings.UiLanguage(_settings.Language);
            snap.CacheReadFailed = _cacheReadFailed;
            snap.FetchInFlight = _fetchInFlight;
            snap.FetchIssue = _fetchIssue;
            _flyout.UpdateSnapshot(snap);
        }

        private void RebuildContextMenu()
        {
            _contextMenu.Items.Clear();
            string lang = Strings.UiLanguage(_settings.Language);

            ToolStripMenuItem openItem = AddMenuItem("open_usagebar", lang, () => { ReloadForDisplay(); _flyout.ShowAtTray(false); });
            if (_menuBoldFont == null) _menuBoldFont = new Font(openItem.Font, FontStyle.Bold);
            openItem.Font = _menuBoldFont;
            AddMenuItem("refresh", lang, RefreshNow);
            AddMenuItem("settings", lang, () => { ReloadForDisplay(); _flyout.ShowAtTray(true); });
            AddMenuItem("start_with_windows", lang, () => SetStartupEnabled(!StartupManager.IsEnabled())).Checked = StartupManager.IsEnabled();
            _contextMenu.Items.Add(new ToolStripSeparator());
            AddMenuItem("quit", lang, QuitNow);
        }

        private ToolStripMenuItem AddMenuItem(string textKey, string lang, Action onClick)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(Strings.Tr(textKey, lang));
            item.Click += (s, e) => onClick();
            _contextMenu.Items.Add(item);
            return item;
        }

        private void SaveAndApply()
        {
            _settingsStore.Save(_settings);
            RefreshTrayIcon();
            PushSnapshot();
        }

        private void FetchAgain()
        {
            bool wasQueued = _refetchWanted;
            PollFetch();
            if (wasQueued && !_refetchWanted) return;
            if (!StartFetch()) _refetchWanted = true;
        }

        public void RefreshNow()
        {
            PollFetch();
            StartFetch();
            ReloadIfChanged();
            RefreshTrayIcon();
            PushSnapshot();
        }

        public void QuitNow()
        {
            Dispose();
            System.Windows.Application.Current.Shutdown();
        }

        public void SetIconStyle(string style)
        {
            _settings.IconStyle = SettingsStore.PrefChoice(style, RowModel.IconStyles, "vbars");
            SaveAndApply();
        }

        public void ToggleIconColor()
        {
            _settings.IconColor = !_settings.IconColor;
            SaveAndApply();
        }

        public void TogglePaceDelta()
        {
            if (!SummaryLogic.SupportsPaceDelta(_settings.IconStyle)) return;
            _settings.PaceDelta = !_settings.PaceDelta;
            SaveAndApply();
        }

        public void ToggleCostAnalysis()
        {
            bool turnOn = !_settings.CostAnalysis;
            _settings.CostAnalysis = turnOn;
            SaveAndApply();
            if (turnOn) FetchAgain();
        }

        public void SetLanguage(string choice)
        {
            _settings.Language = SettingsStore.PrefChoice(choice, RowModel.LanguageChoices, "auto");
            SaveAndApply();
        }

        public void SetAgentVisible(string agentName, bool visible)
        {
            string canon = SettingsStore.CanonicalAgent(agentName);
            if (canon == null) return;
            _settings.HiddenAgents.RemoveAll(x => string.Equals(x, canon, StringComparison.OrdinalIgnoreCase));
            if (!visible) _settings.HiddenAgents.Add(canon);
            SaveAndApply();
            if (visible) FetchAgain();
        }

        public void SetAgentOrder(List<string> newOrder)
        {
            _settings.AgentOrder = new List<string>(newOrder);
            _settings = SettingsStore.Normalize(_settings);
            SaveAndApply();
        }

        public void SetRefreshStep(int step)
        {
            if (step < 0 || step >= RowModel.RefreshScales.Length) return;
            if (_settings.RefreshStep == step) return;
            _settings.RefreshStep = step;
            _settingsStore.Save(_settings);
        }

        public bool IsStartupEnabled()
        {
            return StartupManager.IsEnabled();
        }

        public void SetStartupEnabled(bool enabled)
        {
            StartupManager.SetEnabled(enabled, _selfExePath);
            if (_flyout.IsVisible) PushSnapshot();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _bgTimer.Stop();
            _openTimer.Stop();
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            if (_currentIcon != null)
            {
                _currentIcon.Dispose();
                _currentIcon = null;
            }
            _contextMenu.Dispose();
            if (_menuBoldFont != null) _menuBoldFont.Dispose();
            if (_flyout.IsVisible) _flyout.Hide();
            _flyout.Close();
            if (_fetchProcess != null)
            {
                try { _fetchProcess.Dispose(); } catch { }
                _fetchProcess = null;
            }
        }
    }
}
