using System;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTaskbar.Core;
using OpenTaskbar.Dock;
using OpenTaskbar.Glass;
using OpenTaskbar.Interop;
using OpenTaskbar.Island;
using OpenTaskbar.Services;

namespace OpenTaskbar.MenuBar
{
    /// <summary>
    /// macOS-style menu bar across the top of the screen: Windows logo + active app on one side,
    /// status items and clock on the other, real glass behind, and the screen's work area
    /// starts below it (like a top taskbar). The Dynamic Island sits in its centre as a notch.
    /// </summary>
    public sealed class MenuBarWindow : Window
    {
        private readonly WindowTracker _tracker;
        private GlassSurface _glass;
        private GlassShape _bar;
        private IntPtr _hwnd;
        private double _dpi = 1;
        private Native.MONITORINFO _mon;
        private bool _appBarRegistered;
        private int _appBarMsg;
        private readonly Spring _hide = new Spring(0).Configure(0.35, 1);
        private bool _fullscreen;
        private readonly TranslateTransform _slide = new();

        private readonly Grid _root = new() { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
        private readonly StackPanel _lead = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        private readonly StackPanel _trail = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 0, 10, 0) };
        private TextBlock _appName, _clock, _claudeText, _battGlyph, _battText, _netGlyph, _volGlyph;
        private FrameworkElement _claudeItem, _battItem, _netItem, _volItem, _searchItem, _appItem;
        private IntPtr _appWindow;
        private string _appPath;

        private MenuBarSettings S => AppSettings.Current.MenuBar;
        public double BarHeight => S.Height;

        public ScreenRef Screen { get; }
        public IslandWindow Island { get; set; }
        public bool Active { get; private set; } = true;

        public MenuBarWindow(WindowTracker tracker, ScreenRef screen)
        {
            _tracker = tracker;
            Screen = screen;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = false;   // GPU-composited transparent window (see FastWindow)
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = false;
            Title = "OpenTaskbar Menu Bar";
            FontFamily = Theme.UiFont;
            Foreground = Brushes.White;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            _root.RenderTransform = _slide;
            _root.Children.Add(_lead);
            _root.Children.Add(_trail);
            Content = _root;
            _root.MouseMove += (s, e) =>
            {
                if (!AppSettings.Current.InteractiveGlass || _bar == null) return;
                var p = e.GetPosition(this);
                _bar.SetLight(new System.Numerics.Vector2((float)(p.X * _dpi), (float)(p.Y * _dpi)), 0.7f);
            };
            _root.MouseLeave += (s, e) => _bar?.SetLight(null);
            Build();

            SourceInitialized += (s, e) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                FastWindow.MakeTransparent(_hwnd);
                Native.SetToolWindow(_hwnd, noActivate: true);
                HwndSource.FromHwnd(_hwnd).AddHook(WndProc);
                _appBarMsg = Native.RegisterWindowMessage("OpenTaskbar.MenuBar.AppBar");
            };
            _tracker.ForegroundChanged += UpdateApp;
            _tracker.Changed += UpdateApp;
            AppSettings.Changed += OnSettingsChanged;
            Appearance.Changed += () => { if (Active) { Build(); ApplyMaterial(); } };
            TimeTheme.Changed += () => { if (Active) ApplyMaterial(); };
            SystemMonitor.Instance.Updated += UpdateStatus;
            ClaudeUsageService.Instance.Updated += UpdateStatus;
            VolumeService.Instance.VolumeChanged += UpdateStatus;
            FrameClock.Tick += OnFrame;
            new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (s, e) => { UpdateClock(); EnsureWorkArea(); KeepIslandOnTop(); }, Dispatcher).Start();
        }

        // ------------------------------------------------------------------ building
        private void Build()
        {
            _lead.Children.Clear(); _trail.Children.Clear();
            _root.FlowDirection = L.Flow;
            Foreground = Appearance.FgBrush;

            // the "Apple menu" logo (or the Windows logo)
            FrameworkElement logo;
            if (S.Logo == MenuBarLogo.Apple) logo = Theme.AppleLogo(Appearance.FgBrush, 16);
            else
            {
                var win = new Grid { Width = 13, Height = 13 };
                for (int i = 0; i < 4; i++)
                    win.Children.Add(new System.Windows.Shapes.Rectangle
                    {
                        Width = 6, Height = 6, Fill = Appearance.FgBrush, RadiusX = 0.8, RadiusY = 0.8,
                        HorizontalAlignment = i % 2 == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                        VerticalAlignment = i < 2 ? VerticalAlignment.Top : VerticalAlignment.Bottom
                    });
                logo = win;
            }
            _lead.Children.Add(Item(logo, () => Native.SendKeys(0x5B), L.T("start")));

            _appName = new TextBlock { FontSize = 13.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
            _appItem = Item(_appName, ShowAppMenu);
            _lead.Children.Add(_appItem);

            // status side (order as on macOS: … battery, wifi, search, control, clock)
            _claudeText = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0), FlowDirection = FlowDirection.LeftToRight };
            _claudeItem = Item(new StackPanel { Orientation = Orientation.Horizontal, Children = { IslandWindow.ClaudeMarkWhite(13), _claudeText } }, () => Island?.ShowPage(2), L.T("claude"));
            _volGlyph = Glyph("");
            _volItem = ControlItem(_volGlyph, L.T("volumeHud"));
            _volItem.MouseWheel += (s, e) => { VolumeService.Instance.Nudge(e.Delta > 0 ? 0.04f : -0.04f); e.Handled = true; };
            _battGlyph = Glyph("");
            _battText = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0), FlowDirection = FlowDirection.LeftToRight };
            _battItem = ControlItem(new StackPanel { Orientation = Orientation.Horizontal, FlowDirection = FlowDirection.LeftToRight, Children = { _battText, new Border { Width = 4 }, _battGlyph } }, L.T("battery"));
            _netGlyph = Glyph("");
            _netItem = ControlItem(_netGlyph, L.T("net"));
            _searchItem = Item(Glyph("\uE721"), () => { if (AppSettings.Current.SpotlightEnabled) App.OpenSpotlight(); else Native.SendKeys(0x5B, 0x53); }, AppSettings.Current.SpotlightEnabled ? "Spotlight (Alt+Space)" : (L.Arabic ? "بحث" : "Search"));
            var mission = Item(Glyph("\uE8A9"), () => App.OpenMissionControl(Screen), "Mission Control (Ctrl+Alt+↑)");
            if (!AppSettings.Current.MissionControlEnabled) mission.Visibility = Visibility.Collapsed;
            var control = ControlItem(Glyph(""), L.T("controlCenter"));
            _clock = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var clockItem = Item(_clock, () => Native.SendKeys(0x5B, 0x4E), L.Arabic ? "الإشعارات والتقويم" : "Notifications & calendar");

            _trail.Children.Add(_trayHost);
            foreach (var el in new[] { _claudeItem, _battItem, _netItem, _volItem, mission, _searchItem, control, clockItem }) _trail.Children.Add(el);
            RefreshTray();
            UpdateApp(); UpdateStatus(); UpdateClock();
        }

        // ------------------------------------------------------------------ system tray icons
        private readonly StackPanel _trayHost = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
        private bool _trayExpanded;
        private bool _trayHooked;
        private const int TrayVisible = 6;   // icons shown before the overflow chevron

        [DllImport("user32")] private static extern uint GetDoubleClickTime();

        /// <summary>Rebuilds the tray icon strip (live: icons and tooltips are bound to the tray data).</summary>
        private void RefreshTray()
        {
            _trayHost.Children.Clear();
            var icons = SystemTray.Icons;
            if (!S.ShowTray || icons == null) { _trayHost.Visibility = Visibility.Collapsed; return; }
            if (!_trayHooked)
            {
                _trayHooked = true;
                icons.CollectionChanged += (s, e) => Dispatcher.BeginInvoke(new Action(RefreshTray), DispatcherPriority.Background);
            }
            var list = icons.Where(i => !i.IsHidden && !IsBuiltInSystemIcon(i)).ToList();
            _trayHost.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            int shown = _trayExpanded ? list.Count : Math.Min(TrayVisible, list.Count);
            if (list.Count > TrayVisible)
            {
                // macOS-style overflow: a chevron reveals the rest inline
                var chevron = Glyph(_trayExpanded ? "\uE76B" : "\uE76C");
                chevron.FontSize = 11;
                if (L.Arabic) chevron.Text = _trayExpanded ? "\uE76C" : "\uE76B";
                _trayHost.Children.Add(Item(chevron, () => { _trayExpanded = !_trayExpanded; RefreshTray(); },
                    L.Arabic ? $"{list.Count - TrayVisible} أيقونات أخرى" : $"{list.Count - TrayVisible} more icons"));
            }
            foreach (var icon in list.Skip(list.Count - shown)) _trayHost.Children.Add(TrayItem(icon));
        }

        /// <summary>Windows' own volume / network / power icons — the bar already shows those.</summary>
        private static bool IsBuiltInSystemIcon(ManagedShell.WindowsTray.NotifyIcon i)
        {
            var g = i.GUID.ToString().ToLowerInvariant();
            return g is "7820ae73-23e3-4229-82c1-e41cb67d5b9c" or "7820ae74-23e3-4229-82c1-e41cb67d5b9c" or "7820ae75-23e3-4229-82c1-e41cb67d5b9c";
        }

        private Border TrayItem(ManagedShell.WindowsTray.NotifyIcon icon)
        {
            var img = new Image { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            img.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding("Icon") { Source = icon });
            var b = new Border { Child = img, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(0, 3, 0, 3), CornerRadius = new CornerRadius(5), Background = Brushes.Transparent };
            b.SetBinding(ToolTipProperty, new System.Windows.Data.Binding("Title") { Source = icon });
            uint Mouse() => ManagedShell.Common.Helpers.MouseHelper.GetCursorPositionParam();
            void Place()
            {
                // apps position their menus from the icon's screen rectangle
                try
                {
                    var tl = b.PointToScreen(new Point(0, 0));
                    var br = b.PointToScreen(new Point(b.ActualWidth, b.ActualHeight));
                    icon.Placement = new ManagedShell.Interop.NativeMethods.Rect { Left = (int)tl.X, Top = (int)tl.Y, Right = (int)br.X, Bottom = (int)br.Y };
                }
                catch { }
            }
            b.MouseEnter += (s, e) => { b.Background = Appearance.Overlay(0x22); Place(); icon.IconMouseEnter(Mouse()); };
            b.MouseLeave += (s, e) => { b.Background = Brushes.Transparent; icon.IconMouseLeave(Mouse()); };
            b.MouseMove += (s, e) => icon.IconMouseMove(Mouse());
            b.MouseDown += (s, e) =>
            {
                e.Handled = true;
                b.Background = Appearance.Overlay(0x3A);
                b.CaptureMouse();
                icon.IconMouseDown(e.ChangedButton, Mouse(), (int)GetDoubleClickTime());
            };
            b.MouseUp += (s, e) =>
            {
                e.Handled = true;
                b.ReleaseMouseCapture();
                b.Background = Appearance.Overlay(0x22);
                Place();
                // the app shows its window / menu right after this: let it take the foreground
                Native.AllowSetForegroundWindow(-1);
                icon.IconMouseUp(e.ChangedButton, Mouse(), (int)GetDoubleClickTime());
            };
            return b;
        }

        private static TextBlock Glyph(string g) => new() { Text = g, FontFamily = Theme.Icons, FontSize = 15, VerticalAlignment = VerticalAlignment.Center };

        /// <summary>A menu-bar item with the macOS rounded highlight on hover / press.</summary>
        private Border Item(UIElement content, Action click, string tip = null)
        {
            var b = new Border
            {
                Child = content, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(1, 3, 1, 3),
                CornerRadius = new CornerRadius(5), Background = Brushes.Transparent, ToolTip = tip
            };
            b.MouseEnter += (s, e) => b.Background = Appearance.Overlay(0x22);
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonDown += (s, e) => { b.Background = Appearance.Overlay(0x3A); e.Handled = true; };
            b.MouseLeftButtonUp += (s, e) => { b.Background = Appearance.Overlay(0x22); e.Handled = true; click?.Invoke(); };
            return b;
        }

        /// <summary>A status item that opens the Control Center under itself (or Windows quick settings when that is off).</summary>
        private Border ControlItem(UIElement content, string tip)
        {
            Border b = null;
            b = Item(content, () => OpenControlCenter(b), tip);
            return b;
        }

        private static void OpenControlCenter(FrameworkElement item)
        {
            if (!AppSettings.Current.ControlCenterEnabled) { Native.SendKeys(0x5B, 0x41); return; }   // Win+A
            try
            {
                var tl = item.PointToScreen(new Point(0, 0));
                var br = item.PointToScreen(new Point(item.ActualWidth, item.ActualHeight));
                App.ToggleControlCenter(new Rect(Math.Min(tl.X, br.X), tl.Y, Math.Abs(br.X - tl.X), br.Y - tl.Y));
            }
            catch { }
        }

        // ------------------------------------------------------------------ data
        private void UpdateApp()
        {
            var fg = Native.GetForegroundWindow();
            Native.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == (uint)Environment.ProcessId) return;              // keep the last real app
            string cls = fg == IntPtr.Zero ? "" : Native.GetClass(fg);
            string name;
            if (fg == IntPtr.Zero || cls is "Progman" or "WorkerW" or "Shell_TrayWnd")
            {
                name = L.Arabic ? "مستكشف الملفات" : "File Explorer";
                _appWindow = IntPtr.Zero; _appPath = null;
            }
            else
            {
                var w = _tracker.Windows.FirstOrDefault(x => x.Handle == fg);
                _appPath = w?.ExePath ?? Native.GetProcessPath(pid);
                _appWindow = fg;
                name = _appPath != null ? DockItem.FriendlyName(_appPath) : Native.GetText(fg);
            }
            _appName.Text = name;
            _appName.FlowDirection = Theme.DirOf(name);
        }

        private void UpdateStatus()
        {
            var sys = SystemMonitor.Instance.Snapshot;
            var c = ClaudeUsageService.Instance.Snapshot;
            _claudeItem.Visibility = S.ShowClaude && (c.HasData || c.LiveAvailable) ? Visibility.Visible : Visibility.Collapsed;
            _claudeText.Text = c.HasWeekly ? $"{c.WeeklyFraction * 100:0}%" : ClaudeUsageService.FormatTokens(c.WeekTokens);

            _battItem.Visibility = S.ShowBattery && sys.Battery >= 0 ? Visibility.Visible : Visibility.Collapsed;
            _battGlyph.Text = IslandWindow.BatteryGlyph(sys);
            _battGlyph.Foreground = sys.Charging ? new SolidColorBrush(Color.FromRgb(0x30, 0xD1, 0x58)) : sys.Battery is >= 0 and <= 20 ? new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)) : Appearance.FgBrush;
            _battText.Text = sys.Battery >= 0 ? sys.Battery + "%" : "";

            _netItem.Visibility = S.ShowNetwork ? Visibility.Visible : Visibility.Collapsed;
            if ((DateTime.Now - _netCheckedAt).TotalSeconds > 10) { _netCheckedAt = DateTime.Now; _netGlyph.Text = NetworkGlyph(); }   // enumerating adapters is slow
            var v = VolumeService.Instance;
            _volItem.Visibility = S.ShowVolume ? Visibility.Visible : Visibility.Collapsed;
            _volGlyph.Text = v.Muted || v.Volume < 0.01 ? "" : v.Volume < 0.34 ? "" : v.Volume < 0.67 ? "" : "";
            _searchItem.Visibility = S.ShowSearch ? Visibility.Visible : Visibility.Collapsed;
            _appItem.Visibility = S.ShowAppName ? Visibility.Visible : Visibility.Collapsed;
        }

        private DateTime _netCheckedAt;

        private static string NetworkGlyph()
        {
            try
            {
                var up = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel).ToList();
                if (up.Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)) return "";
                if (up.Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Ethernet)) return "";
                return "";
            }
            catch { return ""; }
        }

        private void UpdateClock()
        {
            var now = DateTime.Now;
            var culture = IslandWindow.Culture;
            _clock.Text = S.ShowDate ? now.ToString(L.Arabic ? "dddd d MMMM   h:mm" : "ddd d MMM   h:mm", culture) : now.ToString("h:mm", culture);
        }

        private void ShowAppMenu()
        {
            var m = Theme.Menu();
            m.Items.Add(Theme.MenuHeader(_appName.Text));
            var h = _appWindow;
            if (h != IntPtr.Zero && Native.IsWindow(h))
            {
                m.Items.Add(Theme.MenuItem(L.Arabic ? "تصغير" : "Minimize", () => WindowTracker.Minimize(h), ""));
                bool max = Native.IsZoomed(h);
                m.Items.Add(Theme.MenuItem(max ? (L.Arabic ? "استعادة الحجم" : "Restore") : (L.Arabic ? "تكبير" : "Zoom"),
                    () => Native.PostMessage(h, Native.WM_SYSCOMMAND, new IntPtr(max ? Native.SC_RESTORE : 0xF030 /*SC_MAXIMIZE*/), IntPtr.Zero), max ? "" : ""));
                m.Items.Add(Theme.MenuItem(L.Arabic ? "إغلاق النافذة" : "Close Window", () => WindowTracker.Close(h), ""));
                if (_appPath != null)
                {
                    var same = _tracker.Windows.Where(w => string.Equals(w.ExePath, _appPath, StringComparison.OrdinalIgnoreCase)).ToList();
                    m.Items.Add(new Separator());
                    if (File.Exists(_appPath))
                        m.Items.Add(Theme.MenuItem(L.Arabic ? "نافذة جديدة" : "New Window", () => WindowTracker.Launch(_appPath), ""));
                    m.Items.Add(Theme.MenuItem((L.Arabic ? "إنهاء " : "Quit ") + _appName.Text, () => { foreach (var w in same) WindowTracker.Close(w.Handle); }, ""));
                }
            }
            else m.Items.Add(Theme.MenuItem(L.Arabic ? "فتح المستكشف" : "Open File Explorer", () => WindowTracker.Launch("explorer.exe"), ""));
            m.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            m.PlacementTarget = _appItem;
            m.IsOpen = true;
        }

        // ------------------------------------------------------------------ placement / glass
        public void Start()
        {
            _glass = new GlassSurface();
            _bar = _glass.AddShape();
            new WindowInteropHelper(this).Owner = _glass.Handle;
            Show();
            Place();
            _glass.Show();
            ApplyMaterial();
            UpdateAppBar();
            FrameClock.Wake();
            if (!S.Enabled) { Hide(); _glass.Hide(); }
        }

        private void Place()
        {
            _mon = Screen.Info;
            _dpi = _hwnd != IntPtr.Zero ? Native.GetDpiForWindow(_hwnd) / 96.0 : 1;
            if (_dpi <= 0) _dpi = 1;
            var r = _mon.rcMonitor;
            int hPx = (int)Math.Round(S.Height * _dpi);
            Left = r.Left / _dpi; Top = r.Top / _dpi; Width = r.Width / _dpi; Height = hPx / _dpi;
            if (_hwnd != IntPtr.Zero) Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, r.Left, r.Top, r.Width, hPx, Native.SWP_NOACTIVATE);
            // extra room below for the soft shadow
            _glass?.SetBounds(r.Left, r.Top, r.Width, hPx + (int)(24 * _dpi), IntPtr.Zero);
            _trail.Margin = new Thickness(8, 0, 10, 0);
            _placedAt = double.NaN;     // re-apply the glass geometry on the next frame
            Island?.RaiseAbove();   // the notch must stay above the bar
            FrameClock.Wake();
        }

        private void ApplyMaterial()
        {
            _bar?.SetMaterial(GlassSurface.MaterialFrom(S.Glass, 18));
            _placedAt = double.NaN;
            FrameClock.Wake();
        }

        public void SetActive(bool on)
        {
            Active = on;
            if (on) OnSettingsChanged();
            else { Hide(); _glass?.Hide(); UnregisterAppBar(); }
        }

        public void Relocate() { if (Active && S.Enabled) { Place(); RefreshAppBar(); } }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            Dispatcher.BeginInvoke(new Action(() => { if (Active) { Place(); UpdateAppBar(); } }));
        }

        private void OnSettingsChanged()
        {
            if (!Active) return;
            if (!S.Enabled)
            {
                Hide(); _glass?.Hide(); UnregisterAppBar();
                return;
            }
            if (!IsVisible) { Show(); _glass?.Show(); }
            Build();
            Place();
            ApplyMaterial();
            UpdateAppBar();
            Island?.RaiseAbove();
        }

        public void SetFullscreenHidden(bool hidden)
        {
            if (_fullscreen == hidden) return;
            _fullscreen = hidden;
            _hide.Target = hidden ? 1 : 0;
            FrameClock.Wake();
        }

        private double _placedAt = double.NaN;

        /// <summary>
        /// Clickable area of the bar: nothing while it is hidden (full-screen apps get the whole screen),
        /// and never the notch area in the middle — that belongs to the island (clicks and file drops).
        /// </summary>
        private void UpdateHitRegion()
        {
            if (_hwnd == IntPtr.Zero) return;
            double w = _mon.rcMonitor.Width, h = S.Height * _dpi;
            if (w <= 0 || h <= 0) return;   // not placed yet
            if (_hide.Value > 0.5) { FastWindow.SetHitRegion(_hwnd, Array.Empty<Rect>()); return; }
            if (!S.NotchIsland || Island == null)
            {
                FastWindow.SetHitRegion(_hwnd, new[] { new Rect(0, 0, w, h) });
                return;
            }
            double band = Math.Min(w, (AppSettings.Current.Island.CompactWidth + 240) * _dpi);
            double l = Math.Max(0, (w - band) / 2);
            FastWindow.SetHitRegion(_hwnd, new[] { new Rect(0, 0, l, h), new Rect(l + band, 0, w - l - band, h) });
        }

        private void OnFrame(double dt)
        {
            if (_bar == null || !IsVisible) return;
            if (_hide.IsResting && _placedAt == _hide.Value) return;   // nothing moving: don't touch anything
            _placedAt = _hide.IsResting ? _hide.Value : double.NaN;
            _hide.Step(dt);
            double off = -_hide.Value * (S.Height + 30);
            _slide.Y = off;
            _bar.SetRect(0, (float)(off * _dpi), (float)(_mon.rcMonitor.Width), (float)(S.Height * _dpi), 0);
            _bar.Opacity = (float)(1 - _hide.Value);
            UpdateHitRegion();
            if (!_hide.IsResting) FrameClock.KeepAlive();
        }

        // ------------------------------------------------------------------ work area (top app bar)
        private void UpdateAppBar()
        {
            if (!S.Enabled || _hwnd == IntPtr.Zero) { UnregisterAppBar(); return; }
            var d = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), hWnd = _hwnd, uCallbackMessage = (uint)_appBarMsg };
            if (!_appBarRegistered) { Native.SHAppBarMessage(0 /*ABM_NEW*/, ref d); _appBarRegistered = true; }
            int h = (int)Math.Round(S.Height * _dpi);
            d.uEdge = 1; // ABE_TOP
            d.rc = new Native.RECT { Left = _mon.rcMonitor.Left, Right = _mon.rcMonitor.Right, Top = _mon.rcMonitor.Top, Bottom = _mon.rcMonitor.Top + h };
            Native.SHAppBarMessage(2 /*ABM_QUERYPOS*/, ref d);
            d.rc.Bottom = d.rc.Top + h;
            Native.SHAppBarMessage(3 /*ABM_SETPOS*/, ref d);
        }

        public void RefreshAppBar() { UnregisterAppBar(); UpdateAppBar(); }

        private void UnregisterAppBar()
        {
            if (!_appBarRegistered) return;
            var d = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), hWnd = _hwnd };
            Native.SHAppBarMessage(1 /*ABM_REMOVE*/, ref d);
            _appBarRegistered = false;
        }

        [DllImport("user32")] private static extern bool SystemParametersInfo(int action, int param, out Native.RECT r, int flags);

        private void EnsureWorkArea()
        {
            if (!S.Enabled || !Active) return;
            var wa = Screen.Info.rcWork;
            int h = (int)Math.Round(S.Height * _dpi);
            if (wa.Top < _mon.rcMonitor.Top + h - 2) RefreshAppBar();
        }

        [DllImport("user32")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);

        /// <summary>Back on top if an app window ended up above the bar (the island then goes above the bar).</summary>
        public void KeepOnTop()
        {
            if (!Active || !S.Enabled || !IsVisible || _fullscreen || _hwnd == IntPtr.Zero || _glass == null) return;
            if (!ZOrder.IsCovered(_hwnd)) return;
            ZOrder.Raise(_glass.Handle, _hwnd);
            Island?.RaiseAbove();
        }

        /// <summary>If anything re-ordered the topmost band so the bar covers the island, fix it.</summary>
        private void KeepIslandOnTop()
        {
            if (Island == null || !Active || _hwnd == IntPtr.Zero) return;
            var island = new WindowInteropHelper(Island).Handle;
            // walk upwards from the bar: the island must be found above it
            for (IntPtr h = GetWindow(_hwnd, 3 /*GW_HWNDPREV*/); h != IntPtr.Zero; h = GetWindow(h, 3))
                if (h == island) return;
            Island.RaiseAbove();
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == _appBarMsg && _appBarMsg != 0 && wParam.ToInt32() == 1) Dispatcher.BeginInvoke(new Action(UpdateAppBar));
            else if (msg == 0x007E || msg == 0x001A) Dispatcher.BeginInvoke(new Action(() => { Place(); UpdateAppBar(); ApplyMaterial(); }));
            else if (msg == Native.WM_MOUSEACTIVATE) { handled = true; return new IntPtr(Native.MA_NOACTIVATE); }
            return IntPtr.Zero;
        }

        protected override void OnClosed(EventArgs e)
        {
            FastWindow.Forget(_hwnd);
            UnregisterAppBar();
            FrameClock.Tick -= OnFrame;
            _glass?.Dispose();
            base.OnClosed(e);
        }
    }
}
