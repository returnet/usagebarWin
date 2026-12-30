using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using UsageBar.Core.Config;
using UsageBar.Core.Localization;
using UsageBar.Core.Logic;
using UsageBar.Core.Models;

namespace UsageBar.App.UI
{
    public interface IFlyoutActions
    {
        void RefreshNow();
        void QuitNow();
        void SetIconStyle(string style);
        void ToggleIconColor();
        void TogglePaceDelta();
        void ToggleCostAnalysis();
        void SetLanguage(string choice);
        void SetAgentVisible(string agentName, bool visible);
        void SetAgentOrder(List<string> newOrder);
        void SetRefreshStep(int step);
        bool IsStartupEnabled();
        void SetStartupEnabled(bool enabled);
    }

    public sealed class FlyoutWindow : Window
    {
        public const double CardWidth = 342.0;
        public const double PadX = 16.0;
        public const double RowInnerPad = 9.0; // ROW_X (25) - PadX (16)
        private const double DragHoldSeconds = 1.2;

        private static readonly FontFamily UiFont = new FontFamily("Segoe UI, Malgun Gothic, sans-serif");

        public sealed class RenderSnapshot
        {
            public List<UsageRow> AllRows = new List<UsageRow>();
            public List<string> AbsentAgents = new List<string>();
            public double UpdatedEpoch;
            public double WallNow;
            public AppSettings Settings = new AppSettings();
            public bool Dark;
            public string Language = "en";
            public bool CacheReadFailed;
            public bool FetchInFlight;
            public string FetchIssue = "";
        }

        private sealed class HeaderEntry
        {
            public string Plan;
            public string[] FullFigures; // api, slash, sub, ratio
            public string[] Figures;
            public string RatioTone;
            public double NameWidth;
            public double BadgeWidth;
        }

        private readonly IFlyoutActions _actions;
        private RenderSnapshot _snapshot = new RenderSnapshot();
        private bool _settingsPage;
        private DateTime _lastClosedUtc = DateTime.MinValue;
        private System.Drawing.Point _anchorScreenPx;
        private bool _hasAnchor;
        private double _anchoredLeftDip;
        private string _lastRenderSignature = "";

        // Drag-to-reorder state. Each panel in _panelsHost carries its agent name in Tag.
        private StackPanel _panelsHost;
        private DispatcherTimer _dragHoldTimer;
        private string _pressedAgent = "";
        private string _draggedAgent = "";
        private Point _pressScreenStart;
        private Point _dragGrabOffset;
        private Window _dragGhost;
        private FrameworkElement _draggedElement;

        public bool IsRecentlyClosed
        {
            get { return (DateTime.UtcNow - _lastClosedUtc).TotalMilliseconds < 250; }
        }

        public FlyoutWindow(IFlyoutActions actions)
        {
            _actions = actions;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            FontFamily = UiFont;

            Deactivated += (s, e) =>
            {
                if (_draggedAgent.Length > 0) EndDrag(false);
                if (IsVisible) HideFlyout();
            };

            KeyDown += (s, e) =>
            {
                bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
                if (e.Key == Key.Escape)
                {
                    if (_settingsPage) ShowPage(false);
                    else HideFlyout();
                }
                else if (e.Key == Key.F5 || (e.Key == Key.R && ctrl)) _actions.RefreshNow();
                else if (e.Key == Key.Q && ctrl) _actions.QuitNow();
                else return;
                e.Handled = true;
            };

            PreviewMouseMove += OnDragMouseMove;
            PreviewMouseLeftButtonUp += OnDragMouseUp;

            _dragHoldTimer = new DispatcherTimer();
            _dragHoldTimer.Interval = TimeSpan.FromSeconds(DragHoldSeconds);
            _dragHoldTimer.Tick += (s, e) =>
            {
                _dragHoldTimer.Stop();
                if (!string.IsNullOrEmpty(_pressedAgent) && _draggedAgent.Length == 0)
                {
                    BeginDrag(_pressedAgent);
                }
            };
        }

        public double GetCurrentLeft()
        {
            return Left;
        }

        public void UpdateSnapshot(RenderSnapshot snapshot)
        {
            _snapshot = snapshot ?? new RenderSnapshot();
            if (_draggedAgent.Length > 0) return; // avoid interrupting active drag
            if (!IsVisible)
            {
                _lastRenderSignature = "";
                return;
            }
            string sig = BuildRenderSignature(_snapshot, _settingsPage);
            if (sig == _lastRenderSignature) return;
            _lastRenderSignature = sig;
            Render();
            RepositionLater(false);
        }

        public void ShowAtTray(bool openSettings, System.Drawing.Point? anchorOverride = null)
        {
            _anchorScreenPx = anchorOverride ?? System.Windows.Forms.Cursor.Position;
            _hasAnchor = true;
            _settingsPage = openSettings;
            _lastRenderSignature = BuildRenderSignature(_snapshot, _settingsPage);
            Render();
            PositionAtAnchor(true);
            Show();
            Activate();
            Focus();
            RepositionLater(true);
        }

        public void ToggleAtTray()
        {
            if (IsVisible) HideFlyout();
            else ShowAtTray(false);
        }

        private void HideFlyout()
        {
            _lastClosedUtc = DateTime.UtcNow;
            Hide();
        }

        private void ShowPage(bool settingsPage)
        {
            _settingsPage = settingsPage;
            _lastRenderSignature = "";
            Render();
            RepositionLater(false);
        }

        // Runs after layout, when the new content has its real size.
        private void RepositionLater(bool computeHorizontal)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { if (IsVisible) PositionAtAnchor(computeHorizontal); }));
        }

        private string BuildRenderSignature(RenderSnapshot snap, bool settingsPage)
        {
            AppSettings set = snap.Settings ?? new AppSettings();
            System.Text.StringBuilder sb = new System.Text.StringBuilder(256);
            sb.Append(snap.Dark ? 'D' : 'L').Append('|');
            sb.Append(snap.Language ?? "").Append('|');
            sb.Append(settingsPage ? 'S' : 'M').Append('|');
            sb.Append(set.IconStyle ?? "").Append('|');
            sb.Append(set.IconColor ? '1' : '0').Append('|');
            sb.Append(set.PaceDelta ? '1' : '0').Append('|');
            sb.Append(set.CostAnalysis ? '1' : '0').Append('|');
            sb.Append(set.Language ?? "").Append('|');
            if (set.AgentOrder != null) sb.Append(string.Join(",", set.AgentOrder.ToArray()));
            sb.Append('|');
            if (set.HiddenAgents != null) sb.Append(string.Join(",", set.HiddenAgents.ToArray()));
            sb.Append('|');
            if (snap.AbsentAgents != null) sb.Append(string.Join(",", snap.AbsentAgents.ToArray()));
            sb.Append('|');

            // The settings page draws no usage data. Leaving it (and RefreshStep, which the
            // slider shows itself) out keeps a timer tick from rebuilding a slider mid-drag.
            if (settingsPage)
            {
                sb.Append(_actions != null && _actions.IsStartupEnabled() ? '1' : '0');
                return sb.ToString();
            }

            sb.Append(snap.UpdatedEpoch.ToString("R", CultureInfo.InvariantCulture)).Append('|');
            sb.Append(snap.CacheReadFailed ? '1' : '0').Append('|');
            sb.Append(snap.FetchInFlight ? '1' : '0').Append('|');
            sb.Append(snap.FetchIssue ?? "").Append('|');
            sb.Append(set.RefreshStep.ToString(CultureInfo.InvariantCulture)).Append('|');

            double staleLimit = RowModel.StaleLimit(set.RefreshStep);
            if (snap.UpdatedEpoch > 0)
            {
                bool stale = RowModel.NumberInRange(snap.WallNow, snap.UpdatedEpoch, RowModel.MaxEpoch)
                    ? (snap.WallNow - snap.UpdatedEpoch > staleLimit)
                    : true;
                sb.Append(stale ? "STALE|" : "FRESH|");
            }
            List<UsageRow> arranged = SummaryLogic.ArrangedRows(snap.AllRows, set);
            for (int i = 0; i < arranged.Count; i++)
            {
                UsageRow r = arranged[i];
                sb.Append(r.Agent).Append(':').Append(r.Key).Append(':').Append(r.Label).Append(':');
                sb.Append(r.Remaining.ToString("R", CultureInfo.InvariantCulture)).Append(':');
                sb.Append(r.Pace.ToString("R", CultureInfo.InvariantCulture)).Append(':');
                sb.Append(r.State).Append(':');
                sb.Append(r.Error).Append(':').Append(r.ErrorDetail).Append(':');
                sb.Append(r.Plan ?? "").Append(':');
                sb.Append(r.ApiUsd.HasValue ? r.ApiUsd.Value.ToString("R", CultureInfo.InvariantCulture) : "").Append(':');
                sb.Append(r.SubscriptionUsd.HasValue ? r.SubscriptionUsd.Value.ToString("R", CultureInfo.InvariantCulture) : "").Append(':');
                sb.Append(r.LowerBound == true ? '1' : '0').Append(':');
                sb.Append(r.Calculating == true ? '1' : '0').Append(':');
                sb.Append(Strings.ResetText(r, snap.WallNow, snap.Language)).Append(':');
                sb.Append(Strings.AgeText(r, snap.UpdatedEpoch, snap.WallNow, staleLimit, snap.Language)).Append(';');
            }
            return sb.ToString();
        }

        private void PositionAtAnchor(bool computeHorizontal)
        {
            UpdateLayout();
            double w = ActualWidth > 0 ? ActualWidth : CardWidth + 20;
            double h = ActualHeight > 0 ? ActualHeight : 320;

            System.Drawing.Point anchor = _anchorScreenPx;
            if (!_hasAnchor)
            {
                System.Drawing.Rectangle pwa = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
                anchor = new System.Drawing.Point(pwa.Right - 40, pwa.Bottom);
            }
            System.Windows.Forms.Screen screen = System.Windows.Forms.Screen.FromPoint(anchor);
            System.Drawing.Rectangle wa = screen.WorkingArea;

            double dpiX, dpiY;
            GetDeviceScale(out dpiX, out dpiY);

            double waLeft = wa.Left / dpiX;
            double waTop = wa.Top / dpiY;
            double waRight = wa.Right / dpiX;
            double waBottom = wa.Bottom / dpiY;
            double anchorDipX = anchor.X / dpiX;
            double anchorDipY = anchor.Y / dpiY;
            double margin = 6.0;

            if (computeHorizontal || !_hasAnchor)
            {
                double left = anchorDipX - w / 2.0;
                if (left + w > waRight - margin) left = waRight - w - margin;
                if (left < waLeft + margin) left = waLeft + margin;
                _anchoredLeftDip = Math.Round(left);
            }
            else
            {
                if (_anchoredLeftDip + w > waRight - margin) _anchoredLeftDip = Math.Round(waRight - w - margin);
                if (_anchoredLeftDip < waLeft + margin) _anchoredLeftDip = Math.Round(waLeft + margin);
            }

            double top;
            // Taskbar at bottom (most common) vs top
            if (anchorDipY >= waBottom - 8 || waTop <= 4)
            {
                top = waBottom - h - margin;
                if (top < waTop + margin) top = waTop + margin;
            }
            else
            {
                top = waTop + margin;
                if (top + h > waBottom - margin) top = waBottom - h - margin;
            }

            Left = _anchoredLeftDip;
            Top = Math.Round(top);
        }

        private void GetDeviceScale(out double x, out double y)
        {
            PresentationSource src = PresentationSource.FromVisual(this);
            if (src != null && src.CompositionTarget != null)
            {
                x = src.CompositionTarget.TransformToDevice.M11;
                y = src.CompositionTarget.TransformToDevice.M22;
                return;
            }
            using (System.Drawing.Graphics g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero))
            {
                x = g.DpiX / 96.0;
                y = g.DpiY / 96.0;
            }
        }

        private void Render()
        {
            _panelsHost = null;
            FrameworkElement card = _settingsPage
                ? BuildSettingsCard(_snapshot)
                : BuildMenuCardInternal(_snapshot, _actions, false, this);

            Border shadowHost = new Border();
            shadowHost.Padding = new Thickness(10);
            shadowHost.Background = Brushes.Transparent;
            card.Effect = new DropShadowEffect
            {
                BlurRadius = 18,
                ShadowDepth = 4,
                Direction = 270,
                Opacity = _snapshot.Dark ? 0.45 : 0.18,
                Color = Colors.Black
            };
            shadowHost.Child = card;
            Content = shadowHost;
        }

        private void AttachDragHandlers(FrameworkElement el, string agentName)
        {
            el.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (_draggedAgent.Length > 0) return;
                _pressedAgent = agentName;
                _pressScreenStart = PointToScreen(e.GetPosition(this));
                _dragHoldTimer.Stop();
                _dragHoldTimer.Start();
            };
        }

        // Move and release are watched on the window: a panel leaves the tree while it is being
        // reordered, so it cannot be trusted to keep receiving them.
        private void OnDragMouseMove(object sender, MouseEventArgs e)
        {
            if (_draggedAgent.Length > 0)
            {
                UpdateDrag(e.GetPosition(this));
                return;
            }
            if (_pressedAgent.Length == 0) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                CancelPress();
                return;
            }
            Point cur = PointToScreen(e.GetPosition(this));
            if (Math.Abs(cur.Y - _pressScreenStart.Y) > 12 || Math.Abs(cur.X - _pressScreenStart.X) > 12)
            {
                CancelPress();
            }
        }

        private void OnDragMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_draggedAgent.Length > 0)
            {
                EndDrag(true);
                e.Handled = true;
            }
            else
            {
                CancelPress();
            }
        }

        private void CancelPress()
        {
            _pressedAgent = "";
            _dragHoldTimer.Stop();
        }

        private int PanelIndex(string agentName)
        {
            if (_panelsHost == null) return -1;
            for (int i = 0; i < _panelsHost.Children.Count; i++)
            {
                if ((string)((FrameworkElement)_panelsHost.Children[i]).Tag == agentName) return i;
            }
            return -1;
        }

        private void BeginDrag(string agentName)
        {
            int index = PanelIndex(agentName);
            if (index < 0) return;
            FrameworkElement element = (FrameworkElement)_panelsHost.Children[index];

            _draggedAgent = agentName;
            _draggedElement = element;

            Point mouseInWindow = Mouse.GetPosition(this);
            Point elemOrigin = element.TranslatePoint(new Point(0, 0), this);
            _dragGrabOffset = new Point(mouseInWindow.X - elemOrigin.X, mouseInWindow.Y - elemOrigin.Y);

            double pw = element.ActualWidth;
            double ph = element.ActualHeight;
            System.Windows.Media.Imaging.RenderTargetBitmap rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                Math.Max(1, (int)Math.Ceiling(pw)), Math.Max(1, (int)Math.Ceiling(ph)), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(element);

            Border ghostBorder = new Border();
            ghostBorder.CornerRadius = new CornerRadius(8);
            ghostBorder.Background = Palette.Brush("dragbg", _snapshot.Dark);
            ghostBorder.BorderBrush = Palette.Brush("separator", _snapshot.Dark);
            ghostBorder.BorderThickness = new Thickness(1);
            ghostBorder.Child = new Image { Source = rtb, Width = pw, Height = ph };

            _dragGhost = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                Topmost = true,
                IsHitTestVisible = false,
                ShowActivated = false, // taking focus would deactivate the flyout and cancel the drag
                Opacity = 0.85,
                SizeToContent = SizeToContent.WidthAndHeight,
                Content = ghostBorder
            };
            MoveGhost(mouseInWindow);
            _dragGhost.Show();

            element.Opacity = 0.25;
            Mouse.Capture(this, CaptureMode.SubTree);
        }

        private void MoveGhost(Point mouseInWindow)
        {
            Point screenPos = PointToScreen(mouseInWindow);
            double dpiX, dpiY;
            GetDeviceScale(out dpiX, out dpiY);
            _dragGhost.Left = screenPos.X / dpiX - _dragGrabOffset.X;
            _dragGhost.Top = screenPos.Y / dpiY - _dragGrabOffset.Y;
        }

        private void UpdateDrag(Point mouseInWindow)
        {
            if (_dragGhost == null || _panelsHost == null) return;
            MoveGhost(mouseInWindow);

            int myIdx = PanelIndex(_draggedAgent);
            if (myIdx < 0) return;

            // Swap with a neighbor once the pointer crosses its middle.
            foreach (int dir in new[] { -1, 1 })
            {
                int j = myIdx + dir;
                if (j < 0 || j >= _panelsHost.Children.Count) continue;
                FrameworkElement neighbor = (FrameworkElement)_panelsHost.Children[j];
                double midY = neighbor.TranslatePoint(new Point(0, 0), this).Y + neighbor.ActualHeight / 2.0;
                if (dir == -1 ? mouseInWindow.Y < midY : mouseInWindow.Y > midY)
                {
                    UIElement moved = _panelsHost.Children[myIdx];
                    _panelsHost.Children.RemoveAt(myIdx);
                    _panelsHost.Children.Insert(j, moved);
                    return;
                }
            }
        }

        private void EndDrag(bool save)
        {
            if (_draggedElement != null)
            {
                _draggedElement.Opacity = 1.0;
                try { Mouse.Capture(null); } catch { }
                _draggedElement = null;
            }
            if (_dragGhost != null)
            {
                try { _dragGhost.Close(); } catch { }
                _dragGhost = null;
            }

            string dragged = _draggedAgent;
            _draggedAgent = "";
            _pressedAgent = "";

            if (save && !string.IsNullOrEmpty(dragged) && _panelsHost != null)
            {
                List<string> newVisible = new List<string>();
                foreach (FrameworkElement panel in _panelsHost.Children) newVisible.Add((string)panel.Tag);

                // Hidden agents keep their slots; visible ones are refilled in the new order.
                List<string> newOrder = SummaryLogic.AgentOrder(_snapshot.Settings);
                int n = 0;
                for (int i = 0; i < newOrder.Count; i++)
                {
                    if (newVisible.Contains(newOrder[i])) newOrder[i] = newVisible[n++];
                }
                _actions.SetAgentOrder(newOrder);
            }
            Render();
        }

        private FrameworkElement BuildSettingsCard(RenderSnapshot snap)
        {
            bool dk = snap.Dark;
            string lang = snap.Language;
            AppSettings set = snap.Settings;

            Border card = CreateCardContainer(dk);
            StackPanel root = new StackPanel();
            root.Margin = new Thickness(0, 8, 0, 8);
            card.Child = root;

            // Header with Back button
            Grid hdr = new Grid();
            hdr.Margin = new Thickness(PadX, 2, PadX, 8);
            TextBlock backBtn = Label("\u2190 " + Strings.Tr("back", lang), 12.5, "agy", dk, FontWeights.SemiBold);
            backBtn.Cursor = Cursors.Hand;
            backBtn.VerticalAlignment = VerticalAlignment.Center;
            backBtn.MouseLeftButtonUp += (s, e) => ShowPage(false);
            hdr.Children.Add(backBtn);

            TextBlock title = Label(Strings.Tr("settings", lang), 13.5, "label", dk, FontWeights.SemiBold);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            hdr.Children.Add(title);
            root.Children.Add(hdr);

            root.Children.Add(MakeSeparator(dk, 0, 4));

            // Display style section
            root.Children.Add(MakeSectionHeading(Strings.Tr("icon", lang), dk));
            string[] styles = RowModel.IconStyles;
            for (int i = 0; i < styles.Length; i++)
            {
                string st = styles[i];
                bool selected = set.IconStyle == st;
                root.Children.Add(MakeCheckRow(Strings.Tr(st, lang), selected, true, dk, () =>
                {
                    _actions.SetIconStyle(st);
                }));
            }

            root.Children.Add(MakeCheckRow(Strings.Tr("color_icon", lang), set.IconColor, true, dk, () =>
            {
                _actions.ToggleIconColor();
            }));

            bool paceEnabled = SummaryLogic.SupportsPaceDelta(set.IconStyle);
            root.Children.Add(MakeCheckRow(Strings.Tr("pace_delta", lang), set.PaceDelta, paceEnabled, dk, () =>
            {
                if (paceEnabled) _actions.TogglePaceDelta();
            }));

            root.Children.Add(MakeSeparator(dk, 6, 4));

            // Agents to show
            root.Children.Add(MakeSectionHeading(Strings.Tr("agent_to_show", lang), dk));
            List<string> order = SummaryLogic.AgentOrder(set);
            for (int i = 0; i < order.Count; i++)
            {
                string ag = order[i];
                bool absent = snap.AbsentAgents != null && snap.AbsentAgents.Contains(ag);
                bool shown = !absent && !set.HiddenAgents.Contains(ag);
                root.Children.Add(MakeCheckRow(ag, shown, !absent, dk, () =>
                {
                    if (!absent) _actions.SetAgentVisible(ag, !shown);
                }));
            }

            root.Children.Add(MakeSeparator(dk, 6, 4));

            // Cost analysis
            root.Children.Add(MakeCheckRow(Strings.Tr("cost_analysis", lang), set.CostAnalysis, true, dk, () =>
            {
                _actions.ToggleCostAnalysis();
            }));

            // Start with Windows
            bool startOn = _actions.IsStartupEnabled();
            root.Children.Add(MakeCheckRow(Strings.Tr("start_with_windows", lang), startOn, true, dk, () =>
            {
                _actions.SetStartupEnabled(!startOn);
            }));

            root.Children.Add(MakeSeparator(dk, 6, 4));

            // Language
            root.Children.Add(MakeSectionHeading(Strings.Tr("language", lang), dk));
            StackPanel langRow = new StackPanel();
            langRow.Orientation = Orientation.Horizontal;
            langRow.Margin = new Thickness(PadX, 2, PadX, 4);
            string[] choices = RowModel.LanguageChoices;
            for (int i = 0; i < choices.Length; i++)
            {
                string ch = choices[i];
                bool active = set.Language == ch;
                Border pill = new Border();
                pill.CornerRadius = new CornerRadius(5);
                pill.Padding = new Thickness(9, 4, 9, 4);
                pill.Margin = new Thickness(0, 0, 6, 0);
                pill.Background = active ? Palette.Brush("agy", dk) : Palette.Brush("panel", dk);
                pill.Cursor = Cursors.Hand;
                string pillText = Strings.Tr("language_" + ch, lang);
                TextBlock pt = Label(pillText, 11.5, "label", dk, active ? FontWeights.SemiBold : FontWeights.Normal);
                if (active) pt.Foreground = Brushes.White;
                pill.Child = pt;
                pill.MouseLeftButtonUp += (s, e) => { _actions.SetLanguage(ch); };
                langRow.Children.Add(pill);
            }
            root.Children.Add(langRow);

            root.Children.Add(MakeSeparator(dk, 6, 4));

            // Refresh interval slider (10 steps: 0..9, default 5)
            StackPanel ratePanel = new StackPanel();
            ratePanel.Margin = new Thickness(PadX, 2, PadX, 4);
            ratePanel.ToolTip = Strings.Tr("rate_tip", lang);

            Grid rateHdr = new Grid();
            rateHdr.Children.Add(Label(Strings.Tr("refresh_rate", lang), 12, "label", dk));

            TextBlock rateVal = Label(Strings.RateText(RowModel.RefreshScale(set.RefreshStep), lang), 11, "secondary", dk);
            rateVal.HorizontalAlignment = HorizontalAlignment.Right;
            rateHdr.Children.Add(rateVal);
            ratePanel.Children.Add(rateHdr);

            Grid sliderRow = new Grid();
            sliderRow.Margin = new Thickness(0, 4, 0, 0);
            sliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            sliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });

            TextBlock minLbl = Label("\u00BD\u00D7", 10.5, "secondary", dk);
            minLbl.VerticalAlignment = VerticalAlignment.Center;
            TextBlock maxLbl = Label("2\u00D7", 10.5, "secondary", dk);
            maxLbl.VerticalAlignment = VerticalAlignment.Center;
            maxLbl.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(minLbl, 0);
            Grid.SetColumn(maxLbl, 2);
            sliderRow.Children.Add(minLbl);
            sliderRow.Children.Add(maxLbl);

            StackPanel sliderMid = new StackPanel();
            Slider slider = new Slider();
            slider.Minimum = 0;
            slider.Maximum = RowModel.RefreshScales.Length - 1;
            slider.Value = set.RefreshStep;
            slider.TickFrequency = 1;
            slider.IsSnapToTickEnabled = true;
            slider.TickPlacement = TickPlacement.None;
            slider.ValueChanged += (s, e) =>
            {
                int step = (int)Math.Round(slider.Value);
                rateVal.Text = Strings.RateText(RowModel.RefreshScale(step), lang);
                _actions.SetRefreshStep(step);
            };
            sliderMid.Children.Add(slider);

            // Highlighted tick marks below slider (default step stands out taller)
            Grid ticks = new Grid();
            ticks.Margin = new Thickness(7, 1, 7, 0);
            ticks.Height = 9;
            for (int i = 0; i < RowModel.RefreshScales.Length; i++)
            {
                ticks.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Border tick = new Border();
                tick.Width = 2;
                tick.Height = i == RowModel.DefaultStep ? 8 : 5;
                tick.CornerRadius = new CornerRadius(1);
                tick.VerticalAlignment = VerticalAlignment.Top;
                tick.HorizontalAlignment = i == 0 ? HorizontalAlignment.Left
                    : (i == RowModel.RefreshScales.Length - 1 ? HorizontalAlignment.Right : HorizontalAlignment.Center);
                tick.Background = i == RowModel.DefaultStep ? Palette.Brush("label", dk) : Palette.Brush("secondary", dk);
                Grid.SetColumn(tick, i);
                ticks.Children.Add(tick);
            }
            sliderMid.Children.Add(ticks);

            Grid.SetColumn(sliderMid, 1);
            sliderRow.Children.Add(sliderMid);
            ratePanel.Children.Add(sliderRow);
            root.Children.Add(ratePanel);

            // Hint
            TextBlock hint = Label(Strings.Tr("drag_hint", lang), 10.5, "secondary", dk);
            hint.Margin = new Thickness(PadX, 8, PadX, 2);
            root.Children.Add(hint);

            return card;
        }

        private static TextBlock Label(string text, double size, string tone, bool dk, FontWeight? weight = null)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = size,
                FontWeight = weight ?? FontWeights.Normal,
                Foreground = Palette.Brush(tone, dk)
            };
        }

        private static FrameworkElement MakeSectionHeading(string text, bool dk)
        {
            TextBlock tb = Label(text, 11, "secondary", dk, FontWeights.SemiBold);
            tb.Margin = new Thickness(PadX, 4, PadX, 3);
            return tb;
        }

        private static FrameworkElement MakeCheckRow(string label, bool isChecked, bool enabled, bool dk, Action onClick)
        {
            Border row = new Border();
            row.Background = Brushes.Transparent;
            row.CornerRadius = new CornerRadius(5);
            row.Margin = new Thickness(8, 0, 8, 0);
            row.Padding = new Thickness(8, 5, 8, 5);
            row.Cursor = enabled ? Cursors.Hand : Cursors.Arrow;

            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            string tone = enabled ? "label" : "secondary";
            g.Children.Add(Label(isChecked ? "\u2713" : "", 12, tone, dk, FontWeights.Bold));

            TextBlock tb = Label(label, 12.5, tone, dk);
            Grid.SetColumn(tb, 1);
            g.Children.Add(tb);

            row.Child = g;
            if (enabled)
            {
                row.MouseEnter += (s, e) => { row.Background = Palette.Brush("hover", dk); };
                row.MouseLeave += (s, e) => { row.Background = Brushes.Transparent; };
                row.MouseLeftButtonUp += (s, e) => { if (onClick != null) onClick(); };
            }
            return row;
        }

        public static FrameworkElement BuildMenuCard(RenderSnapshot snap, IFlyoutActions actions, bool isPreview)
        {
            return BuildMenuCardInternal(snap, actions, isPreview, null);
        }

        // host is null for previews; otherwise it gets page navigation and drag-to-reorder.
        private static FrameworkElement BuildMenuCardInternal(RenderSnapshot snap, IFlyoutActions actions, bool isPreview, FlyoutWindow host)
        {
            bool dk = snap.Dark;
            string lang = snap.Language;
            AppSettings settings = snap.Settings ?? new AppSettings();
            double staleLimit = RowModel.StaleLimit(settings.RefreshStep);

            List<UsageRow> arranged = SummaryLogic.ArrangedRows(snap.AllRows, settings);
            List<string> present = SummaryLogic.PresentAgents(settings, snap.AbsentAgents);
            List<string> shown = SummaryLogic.ShownAgents(settings);

            Border card = CreateCardContainer(dk);
            StackPanel root = new StackPanel();
            root.Margin = new Thickness(0, 8, 0, 8);
            card.Child = root;

            if (arranged.Count == 0)
            {
                string emptyKey = "loading";
                if (snap.UpdatedEpoch > 0)
                {
                    if (shown.Count == 0) emptyKey = "no_agents_shown";
                    else if (present.Count == 0) emptyKey = "no_supported_cli";
                    else if (snap.FetchInFlight) emptyKey = "fetching";
                    else emptyKey = "no_data";
                }
                TextBlock emptyTb = Label(Strings.Tr(emptyKey, lang), 13, "secondary", dk);
                emptyTb.Margin = new Thickness(PadX, 8, PadX, 8);
                root.Children.Add(emptyTb);
            }
            else
            {
                // Hero section
                HeroChoice hero = SummaryLogic.HeroIndex(arranged, present, snap.AbsentAgents, settings);
                if (hero.Index >= 0)
                {
                    root.Children.Add(BuildHeroView(arranged[hero.Index], hero.LabelKey, snap.WallNow, dk, lang));
                    root.Children.Add(MakeSeparator(dk, 6, 8));
                }

                // Compute unified header column layout
                List<HeaderEntry> headers = ComputeHeaderEntries(arranged, settings, snap.UpdatedEpoch, snap.WallNow, lang);
                double[] colWidths;
                double fontSize;
                double blockW;
                bool secondLine;
                LayoutHeaders(headers, out colWidths, out fontSize, out blockW, out secondLine);

                StackPanel panelsHost = new StackPanel();
                if (host != null) host._panelsHost = panelsHost;

                int headerIdx = 0;
                int i = 0;
                while (i < arranged.Count)
                {
                    string ag = arranged[i].Agent;
                    List<UsageRow> groupRows = new List<UsageRow>();
                    while (i < arranged.Count && arranged[i].Agent == ag)
                    {
                        groupRows.Add(arranged[i]);
                        i++;
                    }

                    HeaderEntry hdr = headers[headerIdx++];
                    Border panel = BuildAgentPanel(groupRows, hdr, colWidths, fontSize, blockW, secondLine, snap.UpdatedEpoch, snap.WallNow, staleLimit, dk, lang);
                    panel.Tag = ag;
                    if (host != null) host.AttachDragHandlers(panel, ag);
                    panelsHost.Children.Add(panel);
                }

                root.Children.Add(panelsHost);
            }

            root.Children.Add(MakeSeparator(dk, 4, 4));

            // Footer status line
            List<string> footerParts = new List<string>();
            if (snap.UpdatedEpoch > 0)
            {
                footerParts.Add(Strings.Tr("updated", lang) + " " + Strings.FmtDate(snap.UpdatedEpoch, "update_time_format", lang));
            }
            if (snap.CacheReadFailed)
            {
                footerParts.Add(Strings.Tr("cache_read_failed", lang));
            }
            else if (snap.UpdatedEpoch > 0)
            {
                if (!RowModel.NumberInRange(snap.WallNow, snap.UpdatedEpoch, RowModel.MaxEpoch))
                {
                    footerParts.Add(Strings.Tr("cache_time_unknown", lang));
                }
                else if (snap.WallNow - snap.UpdatedEpoch > staleLimit)
                {
                    footerParts.Add(Strings.Tr("cache_stale", lang));
                }
            }
            if (snap.FetchInFlight) footerParts.Add(Strings.Tr("fetching", lang));
            if (!string.IsNullOrEmpty(snap.FetchIssue)) footerParts.Add(Strings.Tr(snap.FetchIssue, lang));

            if (footerParts.Count > 0)
            {
                TextBlock footer = Label(string.Join(" \u00B7 ", footerParts.ToArray()), 12, "label", dk, FontWeights.SemiBold);
                footer.Margin = new Thickness(PadX, 3, PadX, 4);
                footer.TextTrimming = TextTrimming.CharacterEllipsis;
                root.Children.Add(footer);
            }

            // Action items: Refresh, Settings, Quit
            root.Children.Add(MakeActionRow(Strings.Tr("refresh", lang), isPreview, dk, () => { if (actions != null) actions.RefreshNow(); }));
            root.Children.Add(MakeActionRow(Strings.Tr("settings", lang), isPreview, dk, () => { if (host != null) host.ShowPage(true); }));
            root.Children.Add(MakeActionRow(Strings.Tr("quit", lang), isPreview, dk, () => { if (actions != null) actions.QuitNow(); }));

            return card;
        }

        private static Border CreateCardContainer(bool dk)
        {
            Border card = new Border();
            card.Width = CardWidth;
            card.CornerRadius = new CornerRadius(10);
            card.Background = Palette.Brush("bg", dk);
            card.BorderBrush = Palette.Brush("border", dk);
            card.BorderThickness = new Thickness(1);
            return card;
        }

        private static FrameworkElement BuildHeroView(UsageRow r, string labelKey, double wallNow, bool dk, string lang)
        {
            StackPanel hero = new StackPanel();
            hero.Margin = new Thickness(PadX, 6, PadX, 2);

            // Top row: label + warning pill
            Grid topRow = new Grid();
            topRow.Children.Add(Label(Strings.Tr(labelKey, lang), 11, "secondary", dk));

            if (r.State == "warn" || r.State == "crit")
            {
                TextBlock pill = Label(Strings.Tr(r.State, lang), 11, "label", dk, FontWeights.SemiBold);
                pill.Foreground = Palette.StateTextBrush(r.State, dk);
                pill.HorizontalAlignment = HorizontalAlignment.Right;
                topRow.Children.Add(pill);
            }
            hero.Children.Add(topRow);

            // Middle row: big %, delta + "left", right-aligned agent·window + reset
            Grid mid = new Grid();
            mid.Margin = new Thickness(0, 1, 0, 8);
            mid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TextBlock bigPct = new TextBlock();
            bigPct.Text = Strings.PctText(r.Remaining);
            bigPct.FontSize = 36;
            bigPct.FontWeight = FontWeights.Bold;
            bigPct.Foreground = Palette.StateTextBrush(r.State, dk);
            bigPct.VerticalAlignment = VerticalAlignment.Bottom;
            bigPct.LineHeight = 38;
            bigPct.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            Typography.SetNumeralAlignment(bigPct, FontNumeralAlignment.Tabular);
            Grid.SetColumn(bigPct, 0);
            mid.Children.Add(bigPct);

            StackPanel beside = new StackPanel();
            beside.VerticalAlignment = VerticalAlignment.Bottom;
            beside.Margin = new Thickness(6, 0, 8, 3);
            if (r.Pace >= 0)
            {
                double delta = r.Remaining - r.Pace;
                string deltaTone = RowModel.RoundAwayFromZero(delta) < 0 ? "warnT" : "secondary";
                TextBlock deltaTb = Label(Strings.DeltaText(delta), 11, deltaTone, dk, FontWeights.SemiBold);
                Typography.SetNumeralAlignment(deltaTb, FontNumeralAlignment.Tabular);
                beside.Children.Add(deltaTb);
            }
            beside.Children.Add(Label(Strings.Tr("remaining", lang), 12.5, "secondary", dk, FontWeights.Medium));
            Grid.SetColumn(beside, 1);
            mid.Children.Add(beside);

            StackPanel right = new StackPanel();
            right.HorizontalAlignment = HorizontalAlignment.Right;
            right.VerticalAlignment = VerticalAlignment.Bottom;
            right.Margin = new Thickness(0, 0, 0, 3);

            StackPanel whoRow = new StackPanel();
            whoRow.Orientation = Orientation.Horizontal;
            whoRow.HorizontalAlignment = HorizontalAlignment.Right;
            string whoText = r.Agent + (string.IsNullOrEmpty(r.Sub) ? "" : " " + r.Sub) + " \u00B7 " + Strings.WindowText(r.Label, lang);
            TextBlock whoTb = Label(whoText, 12.5, "label", dk, FontWeights.SemiBold);
            whoTb.VerticalAlignment = VerticalAlignment.Center;
            whoRow.Children.Add(whoTb);

            Ellipse dot = new Ellipse();
            dot.Width = 8;
            dot.Height = 8;
            dot.Fill = Palette.Brush(r.Key, dk);
            dot.Margin = new Thickness(6, 1, 0, 0);
            dot.VerticalAlignment = VerticalAlignment.Center;
            whoRow.Children.Add(dot);
            right.Children.Add(whoRow);

            TextBlock resetTb = Label(Strings.ResetText(r, wallNow, lang), 11, "secondary", dk);
            resetTb.HorizontalAlignment = HorizontalAlignment.Right;
            resetTb.Margin = new Thickness(0, 2, 0, 0);
            Typography.SetNumeralAlignment(resetTb, FontNumeralAlignment.Tabular);
            right.Children.Add(resetTb);

            Grid.SetColumn(right, 2);
            mid.Children.Add(right);
            hero.Children.Add(mid);

            hero.Children.Add(BuildProgressBar(CardWidth - 2 * PadX, 10, r.Remaining, r.Pace, r.Key, r.State, dk));
            return hero;
        }

        private static List<HeaderEntry> ComputeHeaderEntries(List<UsageRow> arranged, AppSettings settings, double updatedEpoch, double wallNow, string lang)
        {
            List<HeaderEntry> entries = new List<HeaderEntry>();
            string lastAgent = "";
            for (int i = 0; i < arranged.Count; i++)
            {
                UsageRow r = arranged[i];
                if (r.Agent == lastAgent) continue;
                lastAgent = r.Agent;

                string apiText = "", slashText = "", subText = "", ratioText = "", ratioTone = "";
                if (settings.CostAnalysis)
                {
                    if (r.Calculating == true)
                    {
                        subText = Strings.Tr("calculating", lang);
                    }
                    else if (r.ApiUsd.HasValue || r.SubscriptionUsd.HasValue)
                    {
                        apiText = r.ApiUsd.HasValue ? SummaryLogic.UsdText(r.ApiUsd.Value) : "\u2013";
                        if (r.LowerBound == true && apiText != "\u2013") apiText = "\u2265" + apiText;
                        slashText = "/";
                        subText = r.SubscriptionUsd.HasValue ? SummaryLogic.UsdText(r.SubscriptionUsd.Value) : "\u2013";
                    }
                }

                if (slashText.Length > 0)
                {
                    double expires = SummaryLogic.MultipleReset(arranged, r.Agent, updatedEpoch, wallNow);
                    if (expires > 0)
                    {
                        MultipleDisplayInfo mult = SummaryLogic.MultipleDisplay(r);
                        ratioText = mult.Text;
                        ratioTone = mult.ToneKey;
                    }
                }

                string plan = RowModel.ValidPlan(r.Plan);
                double nameW = MeasureTextWidth(r.Agent, 13, FontWeights.SemiBold);
                double badgeW = plan.Length > 0 ? MeasureTextWidth(plan, 10.5, FontWeights.Medium) + 12 : 0;

                HeaderEntry e = new HeaderEntry();
                e.Plan = plan;
                e.FullFigures = new[] { apiText, slashText, subText, ratioText };
                e.Figures = e.FullFigures;
                e.RatioTone = ratioTone;
                e.NameWidth = nameW;
                e.BadgeWidth = badgeW;
                entries.Add(e);
            }
            return entries;
        }

        private static void LayoutHeaders(List<HeaderEntry> headers, out double[] widths, out double fontSize, out double blockW, out bool secondLine)
        {
            widths = new double[4];
            fontSize = 12;
            blockW = 0;
            secondLine = false;

            double innerW = CardWidth - 2 * (PadX + RowInnerPad);
            double availBeside = innerW;
            for (int i = 0; i < headers.Count; i++)
            {
                double room = innerW - (14 + headers[i].NameWidth + (headers[i].BadgeWidth > 0 ? 6 + headers[i].BadgeWidth : 0)) - 6;
                if (room < availBeside) availBeside = room;
            }

            List<string[]> fullList = new List<string[]>();
            List<string[]> shortList = new List<string[]>();
            for (int i = 0; i < headers.Count; i++)
            {
                string[] f = headers[i].FullFigures;
                fullList.Add(f);
                shortList.Add(f[1].Length > 0
                    ? new[] { SummaryLogic.CompactFigure(f[0]), f[1], SummaryLogic.CompactFigure(f[2]), SummaryLogic.CompactFigure(f[3]) }
                    : f);
            }

            double[] sizes = new[] { 12.0, 11.0, 10.5, 10.0 };
            // Best fit on its own line, used only if nothing fits beside the names.
            List<string[]> second = null;
            double[] secondWidths = null;
            double secondSize = 10.0;
            double secondBlockW = 0;

            foreach (List<string[]> candidate in new[] { fullList, shortList })
            {
                foreach (double sz in sizes)
                {
                    double[] w = new double[4];
                    double pendingW = 0;
                    foreach (string[] parts in candidate)
                    {
                        if (parts[1].Length == 0)
                        {
                            pendingW = Math.Max(pendingW, MeasureTextWidth(parts[2], sz, FontWeights.Medium));
                            continue;
                        }
                        for (int p = 0; p < 4; p++)
                        {
                            if (parts[p].Length == 0) continue;
                            double pad = p == 1 ? 6.0 : (p == 3 ? 5.0 : 0.0);
                            w[p] = Math.Max(w[p], MeasureTextWidth(parts[p], sz, p == 3 ? FontWeights.SemiBold : FontWeights.Medium) + pad);
                        }
                    }
                    double totalW = Math.Max(pendingW, w[0] + w[1] + w[2]) + w[3];

                    if (totalW == 0 || totalW <= availBeside)
                    {
                        widths = w;
                        fontSize = sz;
                        blockW = totalW;
                        for (int h = 0; h < headers.Count; h++) headers[h].Figures = candidate[h];
                        return;
                    }
                    if (second == null && totalW <= innerW)
                    {
                        second = candidate;
                        secondWidths = w;
                        secondSize = sz;
                        secondBlockW = totalW;
                    }
                }
            }

            secondLine = true;
            if (second != null)
            {
                widths = secondWidths;
                fontSize = secondSize;
                blockW = secondBlockW;
            }
            else
            {
                second = shortList;
            }
            for (int h = 0; h < headers.Count; h++) headers[h].Figures = second[h];
        }

        private static Border BuildAgentPanel(
            List<UsageRow> rows,
            HeaderEntry hdr,
            double[] colWidths,
            double fontSize,
            double blockW,
            bool secondLine,
            double updatedEpoch,
            double wallNow,
            double staleLimit,
            bool dk,
            string lang)
        {
            Border panel = new Border();
            panel.CornerRadius = new CornerRadius(8);
            panel.Background = Palette.Brush("panel", dk);
            panel.Margin = new Thickness(PadX, 0, PadX, 10);
            panel.Padding = new Thickness(RowInnerPad, 7, RowInnerPad, 8);

            StackPanel stack = new StackPanel();
            panel.Child = stack;

            double innerW = CardWidth - 2 * (PadX + RowInnerPad);
            UsageRow first = rows[0];
            string[] parts = hdr.Figures;
            bool hasCosts = parts[2].Length > 0;
            string ageLabel = Strings.AgeText(first, updatedEpoch, wallNow, staleLimit, lang);
            bool separateAge = hasCosts || hdr.BadgeWidth > 0;

            // Header line 1: dot + agent + plan badge + (optional cost columns OR inline age)
            Grid hdrLine = new Grid();
            StackPanel leftGroup = new StackPanel();
            leftGroup.Orientation = Orientation.Horizontal;
            leftGroup.VerticalAlignment = VerticalAlignment.Center;

            Ellipse dot = new Ellipse();
            dot.Width = 8;
            dot.Height = 8;
            dot.Fill = Palette.Brush(first.Key, dk);
            dot.Margin = new Thickness(0, 1, 6, 0);
            dot.VerticalAlignment = VerticalAlignment.Center;
            leftGroup.Children.Add(dot);

            TextBlock nameTb = Label(first.Agent, 13, "label", dk, FontWeights.SemiBold);
            nameTb.VerticalAlignment = VerticalAlignment.Center;
            leftGroup.Children.Add(nameTb);

            if (!string.IsNullOrEmpty(hdr.Plan))
            {
                Border badge = new Border();
                badge.CornerRadius = new CornerRadius(4);
                badge.BorderBrush = Palette.Brush("secondary", dk);
                badge.BorderThickness = new Thickness(0.9);
                badge.Padding = new Thickness(5, 1, 5, 1);
                badge.Margin = new Thickness(6, 0, 0, 0);
                badge.VerticalAlignment = VerticalAlignment.Center;
                badge.ToolTip = hdr.Plan;

                TextBlock planTb = Label(hdr.Plan, 10.5, "label", dk, FontWeights.Medium);
                planTb.MaxWidth = Math.Max(40, innerW - hdr.NameWidth - 28);
                planTb.TextTrimming = TextTrimming.CharacterEllipsis;
                badge.Child = planTb;
                leftGroup.Children.Add(badge);
            }
            hdrLine.Children.Add(leftGroup);

            FrameworkElement figuresEl = null;
            if (hasCosts)
            {
                figuresEl = BuildCostColumns(hdr, colWidths, fontSize, dk, lang);
                figuresEl.HorizontalAlignment = HorizontalAlignment.Right;
                figuresEl.VerticalAlignment = VerticalAlignment.Center;
                if (!secondLine) hdrLine.Children.Add(figuresEl);
            }
            else if (!separateAge && ageLabel.Length > 0)
            {
                TextBlock inlineAge = AgeLabel(ageLabel, dk);
                inlineAge.VerticalAlignment = VerticalAlignment.Center;
                hdrLine.Children.Add(inlineAge);
            }

            stack.Children.Add(hdrLine);

            if (hasCosts && secondLine && figuresEl != null)
            {
                figuresEl.Margin = new Thickness(0, 3, 0, 0);
                stack.Children.Add(figuresEl);
            }

            if (separateAge && ageLabel.Length > 0)
            {
                TextBlock ageTb = AgeLabel(ageLabel, dk);
                ageTb.Margin = new Thickness(0, 2, 0, 0);
                stack.Children.Add(ageTb);
            }

            // Rows
            string lastSub = "";
            for (int i = 0; i < rows.Count; i++)
            {
                UsageRow r = rows[i];
                if (!string.IsNullOrEmpty(r.Sub) && r.Sub != lastSub)
                {
                    TextBlock subTb = Label(r.Sub, 11, "secondary", dk, FontWeights.Medium);
                    subTb.Margin = new Thickness(0, 6, 0, 2);
                    stack.Children.Add(subTb);
                    lastSub = r.Sub;
                }

                if (r.State == "error" && r.ErrorDetail == "quota_disabled")
                {
                    stack.Children.Add(BuildQuotaRow(innerW, 0, "\u25B2 " + Strings.ErrorText(r, lang), r.Label, -1, r.Key, "crit", true, dk, lang));
                }
                else if (r.State == "error")
                {
                    string errTxt = Strings.ErrorText(r, lang);
                    string lbl = Strings.WindowText(r.Label, lang);
                    if (lbl.Length > 0) errTxt = lbl + " \u00B7 " + errTxt;
                    TextBlock errTb = Label("\u25B2 " + errTxt, 12, "warnT", dk);
                    errTb.Margin = new Thickness(0, 6, 0, 2);
                    errTb.TextTrimming = TextTrimming.CharacterEllipsis;
                    stack.Children.Add(errTb);
                }
                else
                {
                    string resetTxt = Strings.ResetText(r, wallNow, lang);
                    stack.Children.Add(BuildQuotaRow(innerW, r.Remaining, resetTxt, r.Label, r.Pace, r.Key, r.State, false, dk, lang));
                }
            }

            return panel;
        }

        private static TextBlock AgeLabel(string age, bool dk)
        {
            TextBlock tb = Label("\u25F7 " + age, 10.5, "secondary", dk);
            tb.HorizontalAlignment = HorizontalAlignment.Right;
            Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
            return tb;
        }

        private static FrameworkElement BuildCostColumns(HeaderEntry hdr, double[] colWidths, double fontSize, bool dk, string lang)
        {
            string[] parts = hdr.Figures;
            string[] full = hdr.FullFigures;
            string tip = full[1].Length > 0 ? (full[0] + " / " + full[2]) : full[2];
            if (full[3].Length > 0) tip += " " + full[3];
            tip += "\n" + Strings.Tr("cost_tip", lang);

            if (parts[1].Length == 0)
            {
                TextBlock calc = Label(parts[2], fontSize, "label", dk, FontWeights.Medium);
                calc.ToolTip = tip;
                calc.HorizontalAlignment = HorizontalAlignment.Right;
                return calc;
            }

            Grid g = new Grid();
            g.ToolTip = tip;
            for (int i = 0; i < 4; i++)
            {
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(colWidths[i]) });
                if (parts[i].Length == 0) continue;
                TextBlock tb = Label(parts[i], fontSize, i == 3 ? hdr.RatioTone : "label", dk, i == 3 ? FontWeights.SemiBold : FontWeights.Medium);
                tb.HorizontalAlignment = i == 1 ? HorizontalAlignment.Center : HorizontalAlignment.Right;
                Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
                Grid.SetColumn(tb, i);
                g.Children.Add(tb);
            }
            return g;
        }

        private static FrameworkElement BuildQuotaRow(
            double innerW,
            double remaining,
            string rightText,
            string winLabel,
            double pace,
            string key,
            string state,
            bool rightIsError,
            bool dk,
            string lang)
        {
            Grid row = new Grid();
            row.Margin = new Thickness(0, 6, 0, 1);
            double gutterW = 46;
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gutterW) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TextBlock pctTb = Label(Strings.PctText(remaining), 15, "label", dk, FontWeights.SemiBold);
            pctTb.Foreground = Palette.StateTextBrush(state, dk);
            pctTb.HorizontalAlignment = HorizontalAlignment.Right;
            pctTb.VerticalAlignment = VerticalAlignment.Center;
            pctTb.Margin = new Thickness(0, 0, 8, 0);
            Typography.SetNumeralAlignment(pctTb, FontNumeralAlignment.Tabular);
            Grid.SetColumn(pctTb, 0);
            row.Children.Add(pctTb);

            StackPanel right = new StackPanel();
            Grid meta = new Grid();
            meta.Margin = new Thickness(0, 0, 0, 4);
            meta.Children.Add(Label(Strings.WindowText(winLabel, lang), 12, "label", dk));

            TextBlock rtTb = Label(rightText, 11, rightIsError ? "warnT" : "secondary", dk);
            rtTb.HorizontalAlignment = HorizontalAlignment.Right;
            Typography.SetNumeralAlignment(rtTb, FontNumeralAlignment.Tabular);
            meta.Children.Add(rtTb);
            right.Children.Add(meta);

            right.Children.Add(BuildProgressBar(Math.Max(20, innerW - gutterW), 6, remaining, pace, key, state, dk));
            Grid.SetColumn(right, 1);
            row.Children.Add(right);
            return row;
        }

        private static FrameworkElement BuildProgressBar(double width, double height, double remaining, double pace, string hueKey, string state, bool dk)
        {
            Canvas canvas = new Canvas();
            canvas.Width = width;
            canvas.Height = height + 4;
            canvas.HorizontalAlignment = HorizontalAlignment.Left;

            double barTop = 2;
            double radius = height / 2.0;

            Border track = new Border();
            track.Width = width;
            track.Height = height;
            track.CornerRadius = new CornerRadius(radius);
            track.Background = Palette.Brush("track", dk);
            Canvas.SetLeft(track, 0);
            Canvas.SetTop(track, barTop);
            canvas.Children.Add(track);

            if (remaining > 0)
            {
                double fw = width * Math.Min(100.0, remaining) / 100.0;
                if (fw < height) fw = height;
                Border fill = new Border();
                fill.Width = fw;
                fill.Height = height;
                fill.CornerRadius = new CornerRadius(radius);
                fill.Background = Palette.Brush(hueKey, dk);
                Canvas.SetLeft(fill, 0);
                Canvas.SetTop(fill, barTop);
                canvas.Children.Add(fill);
            }

            if (pace >= 0)
            {
                double tx = width * Math.Min(100.0, pace) / 100.0 - 1;
                if (tx > width - 2) tx = width - 2;
                if (tx < 0) tx = 0;
                Border tick = new Border();
                tick.Width = 2;
                tick.Height = height + 4;
                tick.CornerRadius = new CornerRadius(1);
                tick.Background = (state == "warn" || state == "crit") ? Palette.Brush("warn", dk) : Palette.Brush("tick", dk);
                Canvas.SetLeft(tick, tx);
                Canvas.SetTop(tick, 0);
                canvas.Children.Add(tick);
            }

            return canvas;
        }

        private static FrameworkElement MakeSeparator(bool dk, double topMargin, double bottomMargin)
        {
            Border sep = new Border();
            sep.Height = 1;
            sep.Background = Palette.Brush("separator", dk);
            sep.Margin = new Thickness(0, topMargin, 0, bottomMargin);
            return sep;
        }

        private static FrameworkElement MakeActionRow(string label, bool isPreview, bool dk, Action onClick)
        {
            Border row = new Border();
            row.Background = Brushes.Transparent;
            row.CornerRadius = new CornerRadius(5);
            row.Margin = new Thickness(8, 0, 8, 0);
            row.Padding = new Thickness(8, 4, 8, 4);
            row.Cursor = isPreview ? Cursors.Arrow : Cursors.Hand;

            row.Child = Label(label, 12.5, "label", dk, FontWeights.Medium);

            if (!isPreview)
            {
                row.MouseEnter += (s, e) => { row.Background = Palette.Brush("hover", dk); };
                row.MouseLeave += (s, e) => { row.Background = Brushes.Transparent; };
                row.MouseLeftButtonUp += (s, e) => { if (onClick != null) onClick(); };
            }
            return row;
        }

        private static double MeasureTextWidth(string text, double fontSize, FontWeight weight)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            FormattedText ft = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(UiFont, FontStyles.Normal, weight, FontStretches.Normal),
                fontSize,
                Brushes.Black,
                1.0);
            return Math.Ceiling(ft.WidthIncludingTrailingWhitespace);
        }
    }
}
