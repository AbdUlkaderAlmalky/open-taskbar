using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using OpenTaskbar.Core;
using OpenTaskbar.Interop;
using OpenTaskbar.Services;

namespace OpenTaskbar.Settings
{
    /// <summary>System-Settings style window with a translucent acrylic backdrop; every change applies live.</summary>
    public sealed class SettingsWindow : Window
    {
        private readonly StackPanel _nav = new() { Margin = new Thickness(10, 0, 10, 10) };
        private readonly ContentControl _page = new();
        private readonly TextBlock _pageTitle = new() { FontSize = 24, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(28, 18, 28, 8), FontFamily = Theme.DisplayFont };
        private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(28, 4, 24, 28) };
        private readonly Dictionary<string, RadioButton> _navButtons = new();
        private string _current = "general";

        private static AppSettings A => AppSettings.Current;

        public SettingsWindow()
        {
            Title = "OpenTaskbar — " + L.T("settings");
            Width = 880; Height = 640; MinWidth = 720; MinHeight = 460;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Brushes.Transparent;
            FontFamily = Theme.UiFont;
            Foreground = Brushes.White;
            FlowDirection = L.Flow;
            UseLayoutRounding = true;
            Resources["AccentBrush"] = new SolidColorBrush(Theme.Accent);
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                GlassFrameThickness = new Thickness(-1),
                CaptionHeight = 44,
                ResizeBorderThickness = new Thickness(6),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = true   // let DWM handle its own min / max / close buttons
            });
            SourceInitialized += (s, e) => ApplyBackdrop();
            Build();
            Navigate("general");
            AppSettings.Changed += OnSettingsChanged;
            Closed += (s, e) => AppSettings.Changed -= OnSettingsChanged;
        }

        private void OnSettingsChanged() => Resources["AccentBrush"] = new SolidColorBrush(Theme.Accent);

        private void ApplyBackdrop()
        {
            var h = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(h).CompositionTarget.BackgroundColor = Colors.Transparent;
            int dark = 1; Native.DwmSetWindowAttribute(h, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4);
            int round = 2; Native.DwmSetWindowAttribute(h, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
            int backdrop = 3; // DWMSBT_TRANSIENTWINDOW (acrylic)
            if (Native.DwmSetWindowAttribute(h, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, 4) != 0)
                Background = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x22)); // pre-22H2 fallback
            var m = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            Native.DwmExtendFrameIntoClientArea(h, ref m);
        }

        // ------------------------------------------------------------------ shell
        private void Build()
        {
            var root = new Grid();
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(236) });
            root.ColumnDefinitions.Add(new ColumnDefinition());

            // sidebar
            var side = new Grid { Background = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)) };
            side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            side.RowDefinitions.Add(new RowDefinition());
            var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20, 18, 16, 18) };
            var logo = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(8), Background = new LinearGradientBrush(Color.FromRgb(0x4C, 0xA8, 0xFF), Color.FromRgb(0x6E, 0x3B, 0xF0), 45) };
            logo.Child = new Border { Width = 18, Height = 6, CornerRadius = new CornerRadius(3), Background = Brushes.Black, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0) };
            brand.Children.Add(logo);
            brand.Children.Add(new TextBlock { Text = "OpenTaskbar", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), FontFamily = Theme.DisplayFont });
            WindowChrome.SetIsHitTestVisibleInChrome(brand, false);
            side.Children.Add(brand);
            AddNav("general", "", L.T("general"));
            AddNav("dock", "", L.T("dock"));
            AddNav("menubar", "\uE90C", L.T("menubar"));
            AddNav("island", "", L.T("island"));
            AddNav("claude", "", L.T("claude"));
            AddNav("monitor", "", L.T("monitor"));
            AddNav("about", "", L.T("about"));
            Grid.SetRow(_nav, 1);
            side.Children.Add(_nav);
            root.Children.Add(side);

            // content
            var content = new Grid();
            Grid.SetColumn(content, 1);
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition());
            var header = new Grid();
            header.Children.Add(_pageTitle);
            // caption buttons are the native ones DWM draws on the extended frame (keeps Snap Layouts)
            _pageTitle.Margin = new Thickness(28, 40, 28, 8);
            content.Children.Add(header);
            _scroll.Content = _page;
            Grid.SetRow(_scroll, 1);
            content.Children.Add(_scroll);
            root.Children.Add(content);
            Content = root;
        }

        private void AddNav(string key, string glyph, string text)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var ic = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(7), Background = NavColor(key), Margin = new Thickness(0, 0, 10, 0) };
            ic.Child = key == "claude"
                ? Island.IslandWindow.ClaudeMarkWhite(15)
                : new TextBlock { Text = glyph, FontFamily = Theme.Icons, FontSize = 13.5, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(ic);
            sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            var rb = new RadioButton { Content = sp, GroupName = "nav", Style = (Style)FindResource("NavItem") };
            rb.Checked += (s, e) => { if (_current != key) Navigate(key); };
            _navButtons[key] = rb;
            _nav.Children.Add(rb);
        }

        private static Brush NavColor(string key) => key switch
        {
            "general" => new LinearGradientBrush(Color.FromRgb(0x9A, 0x9E, 0xA8), Color.FromRgb(0x5E, 0x62, 0x6C), 90),
            "dock" => new LinearGradientBrush(Color.FromRgb(0x4C, 0xA8, 0xFF), Color.FromRgb(0x0A, 0x5B, 0xD6), 90),
            "island" => new LinearGradientBrush(Color.FromRgb(0x3A, 0x3A, 0x3C), Color.FromRgb(0x0A, 0x0A, 0x0A), 90),
            "menubar" => new LinearGradientBrush(Color.FromRgb(0x8E, 0x8E, 0x93), Color.FromRgb(0x48, 0x48, 0x4A), 90),
            "claude" => new LinearGradientBrush(Color.FromRgb(0xE8, 0x8E, 0x6E), Color.FromRgb(0xC2, 0x5E, 0x3E), 90),
            "monitor" => new LinearGradientBrush(Color.FromRgb(0x5E, 0xE0, 0x7A), Color.FromRgb(0x1E, 0xA0, 0x46), 90),
            _ => new LinearGradientBrush(Color.FromRgb(0xB4, 0x7C, 0xFF), Color.FromRgb(0x7A, 0x3C, 0xE0), 90),
        };

        public void Navigate(string key)
        {
            if (!_navButtons.ContainsKey(key)) key = "general";
            _current = key;
            _navButtons[key].IsChecked = true;
            _pageTitle.Text = key switch
            {
                "general" => L.T("general"), "dock" => L.T("dock"), "island" => L.T("island"), "menubar" => L.T("menubar"),
                "claude" => L.T("claude"), "monitor" => L.T("monitor"), _ => L.T("about")
            };
            FrameworkElement page = key switch
            {
                "dock" => DockPage(),
                "island" => IslandPage(),
                "menubar" => MenuBarPage(),
                "claude" => ClaudePage(),
                "monitor" => MonitorPage(),
                "about" => AboutPage(),
                _ => GeneralPage()
            };
            _scroll.ScrollToTop();
            // iOS-like page transition: fade + slight rise
            page.Opacity = 0;
            var tt = new TranslateTransform(0, 14);
            page.RenderTransform = tt;
            _page.Content = page;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            page.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(360)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 } });
        }

        // ------------------------------------------------------------------ pages
        private FrameworkElement GeneralPage()
        {
            var p = new StackPanel();
            p.Children.Add(Group(null,
                Segment(L.T("language"), new[] { ("ar", "العربية"), ("en", "English") }, () => A.Language, v => { A.Language = v; AppSettings.Commit(); App.ReopenSettings("general"); }),
                Toggle(L.T("startup"), () => A.StartWithWindows, v => A.StartWithWindows = v),
                Segment(L.T("nativeTaskbar"), Enum<NativeTaskbarMode>("tb"), () => A.NativeTaskbar, v => A.NativeTaskbar = v),
                Toggle(L.T("hideFullscreen"), () => A.HideInFullscreen, v => A.HideInFullscreen = v),
                Toggle(L.T("allDisplays"), () => A.AllDisplays, v => A.AllDisplays = v),
                Toggle(L.T("spotlight"), () => A.SpotlightEnabled, v => A.SpotlightEnabled = v),
                Toggle(L.T("missionControl"), () => A.MissionControlEnabled, v => A.MissionControlEnabled = v),
                Toggle(L.T("controlCenterOn"), () => A.ControlCenterEnabled, v => A.ControlCenterEnabled = v),
                Toggle(L.T("clipboardHistory"), () => A.ClipboardHistory, v => A.ClipboardHistory = v),
                Toggle(L.T("handHotkey"), () => A.HandHotkey, v => A.HandHotkey = v),
                Segment(L.T("handMode"), Enum<HandControl.HandClickMode>("hm"), () => A.HandClickMode, v => A.HandClickMode = v),
                Segment(L.T("handPointer"), Enum<HandControl.HandPointerMode>("hp"), () => A.HandPointerMode, v => A.HandPointerMode = v),
                Toggle(L.T("handRightClick"), () => A.HandRightClick, v => A.HandRightClick = v),
                Toggle(L.T("handMagnet"), () => A.HandMagnet, v => A.HandMagnet = v),
                Slider(L.T("handSpeed"), 0.3, 2.5, () => A.HandSpeed, v => A.HandSpeed = Math.Round(v, 2), v => $"{v * 100:0}%"),
                Slider(L.T("handSensitivity"), 0.5, 1.5, () => A.HandSensitivity, v => A.HandSensitivity = Math.Round(v, 2), v => $"{v * 100:0}%")));
            p.Children.Add(Note(L.T("handHelp")));
            p.Children.Add(Group(null,
                Segment(L.T("theme"), Enum<ThemeMode>("th"), () => A.Theme, v => A.Theme = v),
                Segment(L.T("motion"), Enum<MotionStyle>("m"), () => A.Motion, v => A.Motion = v),
                Slider(L.T("animSpeed"), 0.5, 2, () => A.AnimationSpeed, v => A.AnimationSpeed = v, v => $"{v:0.0}×"),
                Toggle(L.T("adaptiveTint"), () => A.AdaptiveTint, v => A.AdaptiveTint = v),
                Toggle(TimeTintLabel(), () => A.TimeTint, v => A.TimeTint = v),
                Toggle(L.T("interactiveGlass"), () => A.InteractiveGlass, v => A.InteractiveGlass = v),
                Swatches(L.T("accent"), new[] { "#0A84FF", "#5E5CE6", "#BF5AF2", "#FF375F", "#FF9F0A", "#30D158", "#64D2FF", "#D97757" }, () => A.Accent, v => A.Accent = v)));
            var reset = new Button { Content = L.T("reset"), Style = (Style)FindResource("PillButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
            reset.Click += (s, e) => { AppSettings.Reset(); Navigate("general"); };
            p.Children.Add(reset);
            return p;
        }

        private FrameworkElement DockPage()
        {
            var d = A.Dock;
            var p = new StackPanel();
            p.Children.Add(Group(null,
                Toggle(L.T("enableDock"), () => d.Enabled, v => d.Enabled = v),
                Slider(L.T("iconSize"), 28, 80, () => d.IconSize, v => d.IconSize = Math.Round(v), v => $"{v:0} px"),
                Toggle(L.T("magnify"), () => d.Magnification, v => d.Magnification = v),
                Slider(L.T("magnifyScale"), 1.1, 2.2, () => d.MagnifyScale, v => d.MagnifyScale = v, v => $"{v:0.00}×"),
                Toggle(L.T("bounce"), () => d.BounceOnLaunch, v => d.BounceOnLaunch = v),
                Toggle(L.T("previews"), () => d.WindowPreviews, v => d.WindowPreviews = v),
                Toggle(L.T("labels"), () => d.ShowLabels, v => d.ShowLabels = v)));
            p.Children.Add(Group(null,
                Slider(L.T("spacing"), 0, 22, () => d.Spacing, v => d.Spacing = Math.Round(v), v => $"{v:0}"),
                Slider(L.T("padding"), 4, 20, () => d.Padding, v => d.Padding = Math.Round(v), v => $"{v:0}"),
                Slider(L.T("bottomMargin"), 0, 40, () => d.BottomMargin, v => d.BottomMargin = Math.Round(v), v => $"{v:0}"),
                Slider(L.T("radius"), 0, 40, () => d.CornerRadius, v => d.CornerRadius = Math.Round(v), v => $"{v:0}"),
                Toggle(L.T("fullWidth"), () => d.FullWidth, v => d.FullWidth = v)));
            p.Children.Add(Group(null,
                Segment(L.T("autoHide"), Enum<DockAutoHide>("ah"), () => d.AutoHide, v => d.AutoHide = v),
                Toggle(L.T("reserve"), () => d.ReserveSpace, v => d.ReserveSpace = v),
                Toggle(L.T("showRunning"), () => d.ShowRunningApps, v => d.ShowRunningApps = v),
                Toggle(L.T("indicators"), () => d.ShowIndicators, v => d.ShowIndicators = v),
                Toggle(L.T("startBtn"), () => d.ShowStartButton, v => d.ShowStartButton = v),
                Toggle(L.T("settingsBtn"), () => d.ShowSettingsButton, v => d.ShowSettingsButton = v),
                Toggle(L.T("clock"), () => d.ShowClock, v => d.ShowClock = v),
                Segment(L.T("clockStyle"), Enum<DockClockStyle>("cs"), () => d.ClockStyle, v => d.ClockStyle = v),
                Toggle(L.T("showBadges"), () => d.ShowBadges, v => d.ShowBadges = v),
                Toggle(L.T("trash"), () => d.ShowTrash, v => d.ShowTrash = v)));
            p.Children.Add(GlassGroup(d.Glass));
            var mac = new Button { Content = L.T("macLook"), Style = (Style)FindResource("PillButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 16) };
            mac.Click += (s, e) => { AppSettings.MacDockLook(d); AppSettings.Commit(); Navigate("dock"); };
            p.Children.Add(mac);
            p.Children.Add(Note(L.T("dropHint")));
            p.Children.Add(Note(L.T("stacksHint")));
            return p;
        }

        private FrameworkElement MenuBarPage()
        {
            var m = A.MenuBar;
            var p = new StackPanel();
            p.Children.Add(Group(null,
                Toggle(L.T("enableMenubar"), () => m.Enabled, v => m.Enabled = v),
                Toggle(L.T("notchIsland"), () => m.NotchIsland, v => m.NotchIsland = v),
                Segment(L.T("menuLogo"), Enum<MenuBarLogo>("lg"), () => m.Logo, v => m.Logo = v),
                Slider(L.T("menubarHeight"), 26, 44, () => m.Height, v => m.Height = Math.Round(v), v => $"{v:0}")));
            p.Children.Add(Group(null,
                Toggle(L.T("mbApp"), () => m.ShowAppName, v => m.ShowAppName = v),
                Toggle(L.T("mbTray"), () => m.ShowTray, v => m.ShowTray = v),
                Toggle(L.T("mbClaude"), () => m.ShowClaude, v => m.ShowClaude = v),
                Toggle(L.T("mbBattery"), () => m.ShowBattery, v => m.ShowBattery = v),
                Toggle(L.T("mbNetwork"), () => m.ShowNetwork, v => m.ShowNetwork = v),
                Toggle(L.T("mbVolume"), () => m.ShowVolume, v => m.ShowVolume = v),
                Toggle(L.T("mbSearch"), () => m.ShowSearch, v => m.ShowSearch = v),
                Toggle(L.T("mbDate"), () => m.ShowDate, v => m.ShowDate = v)));
            p.Children.Add(GlassGroup(m.Glass));
            return p;
        }

        private FrameworkElement IslandPage()
        {
            var s = A.Island;
            var p = new StackPanel();
            var indicators = Enum<Indicator>("i");
            p.Children.Add(Group(null,
                Toggle(L.T("enableIsland"), () => s.Enabled, v => { s.Enabled = v; if (v) foreach (var i in App.Islands) i.ShowAgain(); }),
                Segment(L.T("style"), Enum<IslandStyle>("st"), () => s.Style, v => s.Style = v),
                Toggle(L.T("expandHover"), () => s.ExpandOnHover, v => s.ExpandOnHover = v),
                Toggle(L.T("hoverGrow"), () => s.HoverGrow, v => s.HoverGrow = v),
                Toggle(L.T("autoCollapse"), () => s.AutoCollapse, v => s.AutoCollapse = v)));
            p.Children.Add(Group(null,
                Slider(L.T("topOffset"), 0, 40, () => s.TopOffset, v => s.TopOffset = Math.Round(v), v => $"{v:0}"),
                Slider(L.T("compactWidth"), 120, 340, () => s.CompactWidth, v => s.CompactWidth = Math.Round(v), v => $"{v:0}"),
                Slider(L.T("compactHeight"), 26, 46, () => s.CompactHeight, v => s.CompactHeight = Math.Round(v), v => $"{v:0}"),
                Slider(L.T("expandedWidth"), 460, 760, () => s.ExpandedWidth, v => s.ExpandedWidth = Math.Round(v), v => $"{v:0}")));
            p.Children.Add(Group(null,
                Chips(L.T("leftInd"), indicators, () => s.Left, v => s.Left = v),
                Chips(L.T("rightInd"), indicators, () => s.Right, v => s.Right = v)));
            p.Children.Add(Group(null,
                Toggle(L.T("mediaAct"), () => s.MediaActivity, v => s.MediaActivity = v),
                Toggle(L.T("chargeAct"), () => s.ChargingActivity, v => s.ChargingActivity = v),
                Toggle(L.T("claudeAlerts"), () => s.ClaudeAlerts, v => s.ClaudeAlerts = v),
                Slider(L.T("claudeAlertAt"), 50, 100, () => s.ClaudeAlertPercent, v => s.ClaudeAlertPercent = Math.Round(v), v => $"{v:0}%")));
            p.Children.Add(Group(L.T("features"),
                Toggle(L.T("privacyDots"), () => s.PrivacyDots, v => s.PrivacyDots = v),
                Toggle(L.T("shelfEnabled"), () => s.ShelfEnabled, v => s.ShelfEnabled = v),
                Toggle(L.T("downloadsAct"), () => s.DownloadsActivity, v => s.DownloadsActivity = v),
                Toggle(L.T("volumeHud"), () => s.VolumeHud, v => s.VolumeHud = v),
                Toggle(L.T("brightnessHud"), () => s.BrightnessHud, v => s.BrightnessHud = v),
                Toggle(L.T("wheelVolume"), () => s.WheelVolume, v => s.WheelVolume = v),
                Toggle(L.T("liveActivity"), () => A.Claude.LiveActivity, v => A.Claude.LiveActivity = v)));
            p.Children.Add(GlassGroup(s.Glass, island: true));
            return p;
        }

        private FrameworkElement ClaudePage()
        {
            var c = A.Claude;
            var p = new StackPanel();
            p.Children.Add(ClaudeStatusCard());
            var culture = Island.IslandWindow.Culture;
            var days = new[] { DayOfWeek.Saturday, DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }
                .Select(d => (d, culture.DateTimeFormat.GetDayName(d)));
            void Recalc() { AppSettings.Commit(); ClaudeUsageService.Instance.Refresh(); }
            p.Children.Add(Group(null,
                Chips(L.T("resetDay"), days, () => c.WeeklyResetDay, v => { c.WeeklyResetDay = v; Recalc(); }),
                Slider(L.T("resetHour"), 0, 23, () => c.WeeklyResetHour, v => { c.WeeklyResetHour = (int)Math.Round(v); ClaudeUsageService.Instance.Refresh(); }, v => DateTime.Today.AddHours(Math.Round(v)).ToString("h tt", culture)),
                CalibrateRow()));
            p.Children.Add(Group(null,
                Toggle(L.T("enableClaude"), () => c.Enabled, v => { c.Enabled = v; ClaudeUsageService.Instance.Refresh(); }),
                Toggle(L.T("liveLimits"), () => c.UseLiveLimits, v => { c.UseLiveLimits = v; ClaudeUsageService.Instance.Refresh(); }),
                TextRow(L.T("claudeFolder"), () => c.DataFolder, v => c.DataFolder = v, ClaudeUsageService.CandidateFolders().Skip(string.IsNullOrWhiteSpace(c.DataFolder) ? 0 : 1).FirstOrDefault()),
                TextRow(L.T("weekBudget"), () => c.WeeklyTokenBudget > 0 ? c.WeeklyTokenBudget.ToString("0") : "0", v => c.WeeklyTokenBudget = double.TryParse(v, out var d) ? Math.Max(0, d) : 0)));
            p.Children.Add(Note(L.T("claudeInfo")));
            return p;
        }

        private FrameworkElement CalibrateRow()
        {
            var box = new TextBox { Width = 70, Style = (Style)FindResource("GlassText"), FlowDirection = FlowDirection.LeftToRight, ToolTip = "%" };
            var status = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 255, 255, 255)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
            var btn = new Button { Content = L.T("calibrateBtn"), Style = (Style)FindResource("PillButton") };
            void Go()
            {
                bool ok = double.TryParse(box.Text.Trim().TrimEnd('%'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var pct)
                          && ClaudeUsageService.Instance.Calibrate(pct);
                status.Text = ok ? L.T("calibrated") : L.T("calibrateFail");
                if (ok) Dispatcher.BeginInvoke(new Action(() => Navigate("claude")), System.Windows.Threading.DispatcherPriority.Background);
            }
            btn.Click += (s, e) => Go();
            box.KeyDown += (s, e) => { if (e.Key == Key.Enter) Go(); };
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Children = { status, box, new Border { Width = 8 }, btn } };
            var g = Row(L.T("calibrate"), sp, 56);
            return g;
        }

        private FrameworkElement ClaudeStatusCard()
        {
            var snap = ClaudeUsageService.Instance.Snapshot;
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            double f = snap.HasWeekly ? snap.WeeklyFraction : 0;
            var ring = new Island.Ring { Width = 78, Height = 78, Thickness = 8, CenterFontSize = 17, Color = Theme.ClaudeOrange, CenterText = snap.HasWeekly ? $"{f * 100:0}%" : "—" };
            ring.Value = f;
            g.Children.Add(ring);
            var info = new StackPanel { Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = L.T("weekly") + (snap.LiveAvailable && snap.SevenDayUtil >= 0 ? " · Live" : snap.HasWeekly ? "" : " — " + L.T("needCalib")), FontSize = 15, FontWeight = FontWeights.SemiBold });
            if (snap.WeeklyReset.HasValue) info.Children.Add(Dim($"{L.T("resetsIn")} {Island.IslandWindow.Countdown(snap.WeeklyReset.Value)}"));
            info.Children.Add(Dim($"{ClaudeUsageService.FormatTokens(snap.WeekTokens)} {L.T("weekTokens")}"));
            info.Children.Add(Dim($"{L.T("today")}: {ClaudeUsageService.FormatTokens(snap.TodayTokens)} {L.T("tokens")} · {snap.TodayMessages} {L.T("messages")}"));
            if (!snap.HasData) info.Children.Add(Dim(L.T("noClaude")));
            Grid.SetColumn(info, 1);
            g.Children.Add(info);
            return Card(g, new Thickness(18));
        }

        private FrameworkElement MonitorPage()
        {
            var m = A.Monitor;
            var p = new StackPanel();
            p.Children.Add(Group(null,
                TextRow(L.T("watched"), () => string.Join(", ", m.WatchedApps), v => m.WatchedApps = v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList()),
                Slider(L.T("refresh"), 1, 10, () => m.RefreshSeconds, v => m.RefreshSeconds = (int)Math.Round(v), v => $"{v:0}s")));
            var s = SystemMonitor.Instance.Snapshot;
            p.Children.Add(Group(L.T("system"),
                InfoRow(L.T("cpu"), $"{s.Cpu:0}%"),
                InfoRow(L.T("ram"), $"{SystemMonitor.FormatBytes(s.RamUsed)} / {SystemMonitor.FormatBytes(s.RamTotal)}"),
                InfoRow(L.T("net"), $"↓ {SystemMonitor.FormatRate(s.NetDown)}  ↑ {SystemMonitor.FormatRate(s.NetUp)}"),
                InfoRow(L.T("battery"), s.Battery >= 0 ? $"{s.Battery}%" + (s.Charging ? " ⚡" : "") : "AC")));
            return p;
        }

        /// <summary>"Glass follows the time of day · Golden hour (sunrise 6:21 – sunset 17:02)".</summary>
        private static string TimeTintLabel()
        {
            var (sr, ss) = TimeTheme.SunTimes(DateTime.Today);
            string Hm(double m) => DateTime.Today.AddMinutes(m).ToString("h:mm", IslandWindowCulture());
            return $"{L.T("timeTint")}  ·  {TimeTheme.PhaseName(DateTime.Now)}  ({L.T("tt.sunrise")} {Hm(sr)} – {L.T("tt.sunset")} {Hm(ss)})";
        }

        private static System.Globalization.CultureInfo IslandWindowCulture() => Island.IslandWindow.Culture;

        private FrameworkElement AboutPage()
        {
            var p = new StackPanel();
            var hero = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 20) };
            var pill = new Border { Width = 160, Height = 40, CornerRadius = new CornerRadius(20), Background = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Center, BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)), BorderThickness = new Thickness(1) };
            hero.Children.Add(pill);
            hero.Children.Add(new TextBlock { Text = "OpenTaskbar " + (System.Reflection.Assembly.GetExecutingAssembly().GetName().Version is { } ver ? $"{ver.Major}.{ver.Minor}.{ver.Build}" : ""), FontSize = 22, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 4), FontFamily = Theme.DisplayFont });
            var t = Dim(L.T("aboutText"));
            t.TextAlignment = TextAlignment.Center; t.MaxWidth = 480;
            hero.Children.Add(t);
            p.Children.Add(hero);
            p.Children.Add(UpdatesGroup());
            var open = new Button { Content = L.T("openDataFolder"), Style = (Style)FindResource("PillButton"), HorizontalAlignment = HorizontalAlignment.Center };
            open.Click += (s, e) => { System.IO.Directory.CreateDirectory(AppSettings.Folder); Process.Start("explorer.exe", AppSettings.Folder); };
            p.Children.Add(open);
            return p;
        }

        /// <summary>Update status with check / download buttons; follows <see cref="UpdateService"/> live.</summary>
        private FrameworkElement UpdatesGroup()
        {
            var u = UpdateService.Instance;
            var status = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var check = new Button { Content = L.T("updateCheck"), Style = (Style)FindResource("PillButton") };
            var download = new Button { Content = L.T("updateDownload"), Style = (Style)FindResource("PillButton"), Margin = new Thickness(8, 0, 0, 0) };
            var notes = new Button { Content = L.T("updateNotes"), Style = (Style)FindResource("PillButton"), Margin = new Thickness(8, 0, 0, 0) };
            check.Click += async (s, e) => await u.CheckAsync(announce: false);
            download.Click += (s, e) => u.OpenDownload();
            notes.Click += (s, e) => u.OpenReleasePage();

            void Refresh()
            {
                status.Text = u.Checking ? L.T("updateChecking")
                    : u.Available ? string.Format(L.T("updateNew"), UpdateService.Format(u.Latest))
                    : u.Failed ? L.T("updateFailed")
                    : u.Latest != null ? L.T("updateLatest") : "";
                status.Foreground = new SolidColorBrush(u.Available ? Theme.Accent : Color.FromArgb(0xB0, 255, 255, 255));
                status.Visibility = status.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                check.IsEnabled = !u.Checking;
                check.Visibility = u.Available ? Visibility.Collapsed : Visibility.Visible;
                download.Visibility = notes.Visibility = u.Available ? Visibility.Visible : Visibility.Collapsed;
            }
            Action onChanged = () => Dispatcher.BeginInvoke(new Action(Refresh));
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { check, download, notes } };
            var row = new DockPanel { Margin = new Thickness(16, 12, 16, 12) };
            DockPanel.SetDock(buttons, System.Windows.Controls.Dock.Right);
            row.Children.Add(buttons);
            row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = "OpenTaskbar " + UpdateService.Format(UpdateService.Current), FontSize = 13 }, status } });
            row.Loaded += (s, e) => { u.Changed -= onChanged; u.Changed += onChanged; Refresh(); };
            row.Unloaded += (s, e) => u.Changed -= onChanged;
            Refresh();
            return Group(L.T("updates"), row, Toggle(L.T("updateAuto"), () => AppSettings.Current.CheckForUpdates, v => AppSettings.Current.CheckForUpdates = v));
        }

        private FrameworkElement GlassGroup(GlassSettings g, bool island = false)
        {
            return Group(L.T("appearance") + (island ? $" ({L.T("st.Glass")})" : ""),
                Toggle(L.T("blur"), () => g.Blur, v => g.Blur = v),
                Swatches(L.T("tint"), new[] { "#1C1C1E", "#000000", "#2C2C2E", "#F2F2F7", "#0A2A4A", "#2A1440", "#3A1A10", "#0F3020" }, () => g.Tint, v => g.Tint = v),
                Slider(L.T("tintOpacity"), 0, 0.9, () => g.TintOpacity, v => g.TintOpacity = v, v => $"{v * 100:0}%"),
                Slider(L.T("gloss"), 0, 0.5, () => g.Gloss, v => g.Gloss = v, v => $"{v * 100:0}%"),
                Slider(L.T("border"), 0, 1, () => g.Border, v => g.Border = v, v => $"{v * 100:0}%"),
                Slider(L.T("shadow"), 0, 0.8, () => g.Shadow, v => g.Shadow = v, v => $"{v * 100:0}%"));
        }

        // ------------------------------------------------------------------ building blocks
        private static Border Card(UIElement child, Thickness padding) => new()
        {
            Background = new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = padding,
            Margin = new Thickness(0, 0, 0, 16),
            Child = child
        };

        private static FrameworkElement Group(string title, params FrameworkElement[] rows)
        {
            var sp = new StackPanel();
            for (int i = 0; i < rows.Length; i++)
            {
                if (i > 0) sp.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(16, 0, 16, 0) });
                sp.Children.Add(rows[i]);
            }
            var card = Card(sp, new Thickness(0, 2, 0, 2));
            if (title == null) return card;
            var outer = new StackPanel();
            outer.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 255, 255, 255)), Margin = new Thickness(6, 4, 0, 8) });
            outer.Children.Add(card);
            return outer;
        }

        private static TextBlock Dim(string s) => new() { Text = s, FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromArgb(0x99, 255, 255, 255)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };

        private static FrameworkElement Note(string s)
        {
            var t = Dim(s);
            t.Margin = new Thickness(8, 0, 8, 16);
            return t;
        }

        private static Grid Row(string label, FrameworkElement control, double minHeight = 48)
        {
            var g = new Grid { MinHeight = minHeight, Margin = new Thickness(16, 4, 16, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = label, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 16, 0) });
            control.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(control, 1);
            g.Children.Add(control);
            return g;
        }

        private FrameworkElement Toggle(string label, Func<bool> get, Action<bool> set)
        {
            var cb = new CheckBox { IsChecked = get(), Style = (Style)FindResource("Switch") };
            cb.Checked += (s, e) => { set(true); AppSettings.Commit(); };
            cb.Unchecked += (s, e) => { set(false); AppSettings.Commit(); };
            return Row(label, cb);
        }

        private FrameworkElement Slider(string label, double min, double max, Func<double> get, Action<double> set, Func<double, string> fmt)
        {
            var val = new TextBlock { Width = 58, FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 255, 255, 255)), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
            var sl = new System.Windows.Controls.Slider { Minimum = min, Maximum = max, Value = Math.Clamp(get(), min, max), Width = 220, Style = (Style)FindResource("GlassSlider") };
            val.Text = fmt(sl.Value);
            sl.ValueChanged += (s, e) => { set(e.NewValue); val.Text = fmt(e.NewValue); AppSettings.Commit(); };
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Children = { sl, val } };
            return Row(label, sp);
        }

        private FrameworkElement Segment<T>(string label, IEnumerable<(T value, string text)> options, Func<T> get, Action<T> set)
        {
            var host = new Border { CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(Color.FromArgb(0x1E, 255, 255, 255)), Padding = new Thickness(1) };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            string group = Guid.NewGuid().ToString();
            foreach (var (value, text) in options)
            {
                var rb = new RadioButton { Content = text, GroupName = group, Style = (Style)FindResource("Segment"), IsChecked = Equals(get(), value) };
                var v = value;
                rb.Checked += (s, e) => { if (!Equals(get(), v)) { set(v); AppSettings.Commit(); } };
                sp.Children.Add(rb);
            }
            host.Child = sp;
            return Row(label, host);
        }

        private FrameworkElement Chips<T>(string label, IEnumerable<(T value, string text)> options, Func<T> get, Action<T> set)
        {
            var wrap = new WrapPanel { Margin = new Thickness(16, 0, 16, 10) };
            string group = Guid.NewGuid().ToString();
            foreach (var (value, text) in options)
            {
                var rb = new RadioButton { Content = text, GroupName = group, Style = (Style)FindResource("Segment"), IsChecked = Equals(get(), value) };
                var v = value;
                rb.Checked += (s, e) => { set(v); AppSettings.Commit(); };
                wrap.Children.Add(new Border { CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)), Margin = new Thickness(0, 0, 6, 6), Child = rb });
            }
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = label, FontSize = 13.5, Margin = new Thickness(16, 12, 16, 8) });
            sp.Children.Add(wrap);
            return sp;
        }

        private FrameworkElement Swatches(string label, string[] colors, Func<string> get, Action<string> set)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, FlowDirection = FlowDirection.LeftToRight };
            string group = Guid.NewGuid().ToString();
            foreach (var c in colors)
            {
                var rb = new RadioButton
                {
                    GroupName = group, Style = (Style)FindResource("Swatch"),
                    Background = new SolidColorBrush(Motion.ParseColor(c, Colors.Gray)),
                    IsChecked = string.Equals(get(), c, StringComparison.OrdinalIgnoreCase), ToolTip = c
                };
                var cc = c;
                rb.Checked += (s, e) => { set(cc); AppSettings.Commit(); };
                sp.Children.Add(rb);
            }
            return Row(label, sp, 52);
        }

        private FrameworkElement TextRow(string label, Func<string> get, Action<string> set, string placeholder = null)
        {
            var tb = new TextBox { Text = get(), Width = 300, Style = (Style)FindResource("GlassText"), FlowDirection = FlowDirection.LeftToRight };
            if (string.IsNullOrEmpty(tb.Text) && placeholder != null) tb.ToolTip = placeholder;
            tb.LostKeyboardFocus += (s, e) => { set(tb.Text.Trim()); AppSettings.Commit(); ClaudeUsageService.Instance.Refresh(); };
            tb.KeyDown += (s, e) => { if (e.Key == Key.Enter) { set(tb.Text.Trim()); AppSettings.Commit(); ClaudeUsageService.Instance.Refresh(); } };
            return Row(label, tb);
        }

        private static FrameworkElement InfoRow(string label, string value)
        {
            var t = new TextBlock { Text = value, FontSize = 13, Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 255, 255, 255)), FlowDirection = FlowDirection.LeftToRight };
            return Row(label, t, 40);
        }

        private static IEnumerable<(T, string)> Enum<T>(string prefix) where T : struct, System.Enum =>
            System.Enum.GetValues<T>().Select(v => (v, L.T(prefix + "." + v)));
    }
}
