using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTaskbar.Core;
using OpenTaskbar.Glass;
using OpenTaskbar.Interop;
using OpenTaskbar.Services;

namespace OpenTaskbar.ControlCenter
{
    /// <summary>
    /// Control Center in the macOS Tahoe layout: a 4-column grid of glass capsules and round buttons
    /// (connectivity, now playing, quick toggles and launchers), then Display and Sound sliders and
    /// "Edit Controls". Drops down from the menu bar's status icons.
    /// </summary>
    public sealed class ControlCenterWindow : GlassPopup
    {
        private const double Cell = 62, Gap = 10, Pad = 14;
        private static double PanelWidth => Cell * 4 + Gap * 3 + Pad * 2;

        private static readonly Color TileBg = Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF);
        private static readonly Color DotOff = Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF);
        private static readonly Color Dim = Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF);
        private static readonly Color Ink = Color.FromRgb(0x1C, 0x1C, 0x1E);

        private readonly StackPanel _root = new() { Margin = new Thickness(Pad) };
        private ToggleTile _wifi, _bt, _hotspot, _mic, _focus, _hand;
        private RoundButton _dark;
        private FrameworkElement _brightCard;
        private ThinSlider _bright, _volume;
        private TextBlock _volLow, _volHigh;
        private Image _art;
        private Border _artBox;
        private TextBlock _title, _artist;
        private Border _playHost;
        private SolidColorBrush _playBrush;
        private bool? _shownPlaying;
        private readonly DispatcherTimer _watch;
        private Rect _anchor;

        public ControlCenterWindow()
        {
            Radius = 26;
            Title = "OpenTaskbar Control Center";
            Body.Children.Add(_root);
            Build();
            // closes on a click anywhere else (the panel never takes focus, so there is no "deactivated")
            _watch = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Input, (s, e) => Watch(), Dispatcher) { IsEnabled = false };
            ClosedFully += () => { _watch.Stop(); Unhook(); };
        }

        private protected override GlassMaterial Material()
        {
            // dark frosted panel: the tiles and white text must stay readable on any wallpaper
            var m = GlassSurface.MaterialFrom(AppSettings.Current.MenuBar.Glass, 34, followTheme: false);
            m.Tint = Color.FromRgb(0x18, 0x18, 0x1A);
            m.TintOpacity = Math.Max(m.TintOpacity, 0.52);
            m.Gloss = 0;
            m.Border = Math.Max(m.Border, 0.22);
            m.FlatBorder = true;
            m.Outline = 0.4;
            return m;
        }

        // ------------------------------------------------------------------ open / close
        /// <summary>Opens under a menu-bar item (its screen rectangle in physical pixels), or closes if already open.</summary>
        public void Toggle(Rect anchorPx)
        {
            if (IsOpen) { BeginClose(); return; }
            _anchor = anchorPx;
            Hook();
            _ = QuickControls.Instance.RefreshAsync();
            VolumeService.Instance.RefreshBrightness();
            RefreshAll();
            _root.Measure(new Size(PanelWidth, double.PositiveInfinity));
            _wasDown = true;
            ShowBelow(anchorPx.X + anchorPx.Width / 2, anchorPx.Bottom, PanelWidth, _root.DesiredSize.Height);   // (margin included)
            _watch.Start();
        }

        [DllImport("user32")] private static extern short GetAsyncKeyState(int vk);
        private bool _wasDown = true;   // the click that opened the panel may still be held

        private void Watch()
        {
            if (!IsOpen) return;
            bool down = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0;
            if ((GetAsyncKeyState(0x1B) & 0x8000) != 0) { BeginClose(); return; }
            // only a press that *starts* outside closes it (dragging a slider past the edge must not)
            bool pressed = down && !_wasDown;
            _wasDown = down;
            if (!pressed) return;
            Native.GetCursorPos(out var p);
            var pt = new Point(p.X, p.Y);
            if (!ScreenRect.Contains(pt) && !_anchor.Contains(pt)) BeginClose();
        }

        private bool _hooked;
        private void Hook()
        {
            if (_hooked) return;
            _hooked = true;
            QuickControls.Instance.Changed += RefreshAll;
            VolumeService.Instance.VolumeChanged += RefreshAudio;
            VolumeService.Instance.BrightnessUpdated += RefreshAudio;
            MediaService.Instance.Updated += RefreshMedia;
            FocusTimer.Instance.Changed += RefreshToggles;
        }

        private void Unhook()
        {
            if (!_hooked) return;
            _hooked = false;
            QuickControls.Instance.Changed -= RefreshAll;
            VolumeService.Instance.VolumeChanged -= RefreshAudio;
            VolumeService.Instance.BrightnessUpdated -= RefreshAudio;
            MediaService.Instance.Updated -= RefreshMedia;
            FocusTimer.Instance.Changed -= RefreshToggles;
        }

        // ------------------------------------------------------------------ layout
        private void Build()
        {
            _root.FlowDirection = L.Flow;
            var q = QuickControls.Instance;

            var grid = new Grid();
            for (int c = 0; c < 4; c++)
            {
                if (c > 0) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Gap) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Cell) });
            }
            for (int r = 0; r < 7; r++)
            {
                if (r > 0) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Gap) });
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Cell) });
            }
            void Put(FrameworkElement e, int row, int col, int colSpan = 1, int rowSpan = 1)
            {
                Grid.SetRow(e, row * 2); Grid.SetColumn(e, col * 2);
                Grid.SetColumnSpan(e, colSpan * 2 - 1); Grid.SetRowSpan(e, rowSpan * 2 - 1);
                grid.Children.Add(e);
            }

            // connectivity
            _wifi = new ToggleTile("", L.T("cc.wifi"), q.ToggleWifi, () => Run("ms-availablenetworks:"), BeginClose);
            _bt = new ToggleTile("", "Bluetooth", q.ToggleBluetooth, () => Run("ms-settings:bluetooth"), BeginClose);
            _hotspot = new ToggleTile("", L.T("cc.hotspot"), q.ToggleHotspot, () => Run("ms-settings:network-mobilehotspot"), BeginClose);
            Put(_wifi, 0, 0, 2);
            Put(_bt, 1, 0, 2);
            Put(_hotspot, 2, 0, 2);
            Put(BuildNowPlaying(), 0, 2, 2, 2);

            // row 3: Mission Control · cast to a screen
            Put(new RoundButton("", "Mission Control", () => { BeginClose(); App.OpenMissionControl(null); }), 2, 2);
            Put(new RoundButton("", L.T("cc.cast"), () => { BeginClose(); Native.SendKeys(0x5B, 0x4B); }), 2, 3);

            // row 4: dark mode · screenshot · focus
            _dark = new RoundButton("contrast", L.T("cc.dark"), () => { QuickControls.SetWindowsDark(!QuickControls.WindowsDark); RefreshToggles(); });
            Put(_dark, 3, 0);
            Put(new RoundButton("", L.T("cc.screenshot"), () => { BeginClose(); Run("ms-screenclip:"); }), 3, 1);
            _focus = new ToggleTile("", L.T("cc.focus"), () => { if (FocusTimer.Instance.Running) FocusTimer.Instance.Stop(); else FocusTimer.Instance.Start(25); }, null, BeginClose, compact: true);
            Put(_focus, 3, 2, 2);

            // row 5: microphone · lock · clipboard
            _mic = new ToggleTile("", L.T("cc.mic"), () => { VolumeService.Instance.ToggleMic(); RefreshToggles(); }, () => Run("ms-settings:sound"), BeginClose);
            Put(_mic, 4, 0, 2);
            Put(new RoundButton("", L.T("cc.lock"), () => { BeginClose(); LockWorkStation(); }), 4, 2);
            Put(new RoundButton("", L.T("clipboard"), () => { BeginClose(); App.ToastTarget?.OpenClipboard(); }), 4, 3);

            // row 6: clock · settings · calculator
            Put(new RoundButton("", L.T("cc.clock"), () => { BeginClose(); Run("ms-clock:"); }), 5, 0);
            Put(new RoundButton("", L.T("cc.winSettings"), () => { BeginClose(); Run("ms-settings:"); }), 5, 1);
            Put(new ToggleTile("", L.T("cc.calculator"), () => { BeginClose(); Run("calculator:"); }, null, BeginClose, compact: true, launcher: true), 5, 2, 2);
            // row 7: hand control · Spotlight · night light
            _hand = new ToggleTile("\uE8B8", L.T("cc.hand"), () => { BeginClose(); HandControl.HandControlService.Toggle(); }, null, BeginClose);
            Put(_hand, 6, 0, 2);
            Put(new RoundButton("\uE721", "Spotlight", () => { BeginClose(); App.OpenSpotlight(); }), 6, 2);
            Put(new RoundButton("\uE793", L.T("cc.nightLight"), () => { BeginClose(); Run("ms-settings:nightlight"); }), 6, 3);
            _root.Children.Add(grid);
            _root.Children.Add(Spacer(Gap));

            // Display
            _bright = new ThinSlider();
            _bright.ValueChanged += v => { VolumeService.Instance.QuietUntil = DateTime.Now.AddSeconds(1.2); VolumeService.Instance.SetBrightness((int)Math.Round(v * 100)); };
            _brightCard = SliderCard(L.T("cc.display"), Glyph("", 12, Colors.White), _bright, Glyph("", 17, Colors.White), null, () => Run("ms-settings:display"));
            _root.Children.Add(_brightCard);
            _root.Children.Add(Spacer(Gap));

            // Sound (+ output device, like AirPlay)
            _volume = new ThinSlider();
            _volume.ValueChanged += v => { VolumeService.Instance.QuietUntil = DateTime.Now.AddSeconds(1.2); VolumeService.Instance.SetVolume((float)v); };
            _volLow = Glyph("", 14, Colors.White);
            _volLow.Cursor = Cursors.Hand;
            _volLow.MouseLeftButtonUp += (s, e) => { e.Handled = true; VolumeService.Instance.QuietUntil = DateTime.Now.AddSeconds(1.2); VolumeService.Instance.ToggleMute(); };
            _volHigh = Glyph("", 16, Colors.White);
            var output = Press(new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Background = new SolidColorBrush(DotOff), Child = Icon("airplay", 17, new SolidColorBrush(Colors.White)) },
                () => { BeginClose(); Native.SendKeys(0x5B, 0x11, 0x56); }, 32);   // Win+Ctrl+V: sound output picker
            output.ToolTip = L.T("cc.output");
            _root.Children.Add(SliderCard(L.T("cc.sound"), _volLow, _volume, _volHigh, output, () => Run("ms-settings:sound")));
            _root.Children.Add(Spacer(14));

            // Edit Controls
            var edit = new Border
            {
                CornerRadius = new CornerRadius(13), Padding = new Thickness(14, 4, 14, 5), Background = new SolidColorBrush(TileBg),
                BorderBrush = RimBrush(), BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Center,
                Child = Text(L.T("cc.edit"), 12, FontWeights.Medium, Dim)
            };
            _root.Children.Add(Press(edit, () => { BeginClose(); App.OpenSettings("general"); }, 0));
        }

        [DllImport("user32")] private static extern bool LockWorkStation();

        private static void Run(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
        }

        private FrameworkElement BuildNowPlaying()
        {
            _art = new Image { Stretch = Stretch.UniformToFill };
            _artBox = new Border
            {
                Width = 42, Height = 42, CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
                Child = _art, HorizontalAlignment = HorizontalAlignment.Left, ClipToBounds = true
            };
            _artBox.Clip = new RectangleGeometry(new Rect(0, 0, 42, 42), 9, 9);
            _title = Text(L.T("cc.notPlaying"), 13.5, FontWeights.SemiBold, Colors.White);
            _title.TextTrimming = TextTrimming.CharacterEllipsis;
            _artist = Text("", 11.5, FontWeights.Normal, Dim);
            _artist.TextTrimming = TextTrimming.CharacterEllipsis;
            _playBrush = new SolidColorBrush(Colors.White);
            _playHost = new Border { Child = Icon("play", 22, _playBrush) };
            var controls = new Grid { FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Bottom };
            controls.ColumnDefinitions.Add(new ColumnDefinition()); controls.ColumnDefinitions.Add(new ColumnDefinition()); controls.ColumnDefinitions.Add(new ColumnDefinition());
            var prev = Press(Icon("prev", 19, new SolidColorBrush(Dim)), MediaService.Instance.Previous, 30);
            var play = Press(_playHost, MediaService.Instance.PlayPause, 34);
            var next = Press(Icon("next", 19, new SolidColorBrush(Dim)), MediaService.Instance.Next, 30);
            Grid.SetColumn(play, 1); Grid.SetColumn(next, 2);
            controls.Children.Add(prev); controls.Children.Add(play); controls.Children.Add(next);
            var body = new DockPanel { LastChildFill = false };
            DockPanel.SetDock(_artBox, System.Windows.Controls.Dock.Top);
            var texts = new StackPanel { Margin = new Thickness(0, 10, 0, 0), Children = { _title, _artist } };
            DockPanel.SetDock(texts, System.Windows.Controls.Dock.Top);
            DockPanel.SetDock(controls, System.Windows.Controls.Dock.Bottom);
            body.Children.Add(_artBox); body.Children.Add(texts); body.Children.Add(controls);
            return Tile(body, 28, new Thickness(14, 14, 10, 8));
        }

        private FrameworkElement SliderCard(string title, FrameworkElement low, ThinSlider slider, FrameworkElement high, FrameworkElement extra, Action more)
        {
            var head = Text(title, 13.5, FontWeights.SemiBold, Colors.White);
            head.Margin = new Thickness(2, 0, 0, 10);
            head.Cursor = Cursors.Hand;
            head.MouseLeftButtonUp += (s, e) => { e.Handled = true; BeginClose(); more(); };
            var row = new DockPanel { FlowDirection = FlowDirection.LeftToRight };
            low.VerticalAlignment = VerticalAlignment.Center; high.VerticalAlignment = VerticalAlignment.Center;
            low.Margin = new Thickness(0, 0, 10, 0); high.Margin = new Thickness(10, 0, extra != null ? 10 : 0, 0);
            DockPanel.SetDock(low, System.Windows.Controls.Dock.Left);
            row.Children.Add(low);
            if (extra != null) { DockPanel.SetDock(extra, System.Windows.Controls.Dock.Right); row.Children.Add(extra); }
            DockPanel.SetDock(high, System.Windows.Controls.Dock.Right);
            row.Children.Add(high);
            row.Children.Add(slider);
            return Tile(new StackPanel { Children = { head, row } }, 24, new Thickness(16, 12, 14, 14));
        }

        // ------------------------------------------------------------------ state
        private void RefreshAll()
        {
            RefreshToggles();
            RefreshAudio();
            RefreshMedia();
        }

        private void RefreshToggles()
        {
            var q = QuickControls.Instance;
            _wifi.Set(q.WifiOn, !q.HasWifi ? L.T("cc.unavailable") : !q.WifiOn ? L.T("cc.off") : q.NetworkName.Length > 0 ? q.NetworkName : L.T("cc.notConnected"));
            _bt.Set(q.BluetoothOn, !q.HasBluetooth ? L.T("cc.unavailable") : q.BluetoothOn ? L.T("cc.on") : L.T("cc.off"));
            _hotspot.Set(q.HotspotOn, q.HotspotOn ? L.T("cc.on") : L.T("cc.off"));
            bool micOn = VolumeService.Instance.HasMic && !VolumeService.Instance.MicMuted;
            _mic.Set(micOn, !VolumeService.Instance.HasMic ? L.T("cc.unavailable") : micOn ? L.T("cc.on") : L.T("cc.muted"));
            _dark.Set(QuickControls.WindowsDark);
            _hand.Set(HandControl.HandControlService.On, HandControl.HandControlService.On ? L.T("cc.on") + " · Ctrl+Alt+H" : "Ctrl+Alt+H");
            var f = FocusTimer.Instance;
            _focus.Set(f.Running, f.Running ? $"{(int)f.Remaining.TotalMinutes}:{f.Remaining.Seconds:00}" : null);
        }

        private void RefreshAudio()
        {
            var v = VolumeService.Instance;
            _brightCard.Visibility = v.HasBrightness ? Visibility.Visible : Visibility.Collapsed;
            if (v.HasBrightness && !_bright.Dragging) _bright.Value = v.Brightness / 100.0;
            if (!_volume.Dragging) _volume.Value = v.Muted ? 0 : Math.Max(0, v.Volume);
            _volLow.Text = v.Muted || v.Volume < 0.01 ? "" : "";
        }

        private void RefreshMedia()
        {
            var m = MediaService.Instance.Current;
            _art.Source = m.HasSession ? m.Art : null;
            _title.Text = m.HasSession ? m.Title : L.T("cc.notPlaying");
            _title.FlowDirection = Theme.DirOf(_title.Text);
            _artist.Text = m.HasSession ? m.Artist : "";
            _artist.FlowDirection = Theme.DirOf(_artist.Text);
            bool playing = m.HasSession && m.IsPlaying;
            if (_shownPlaying != playing) { _shownPlaying = playing; _playHost.Child = Icon(playing ? "pause" : "play", 22, _playBrush); }
            _playBrush.Color = m.HasSession ? Colors.White : Dim;
        }

        // ------------------------------------------------------------------ vector icons (20×20 artboard)
        private static readonly System.Collections.Generic.Dictionary<string, (string fill, string stroke)> Shapes = new()
        {
            ["play"] = ("M 5.5,3 L 17,10 L 5.5,17 Z", null),
            ["pause"] = ("M 5,3 H 8.6 V 17 H 5 Z M 11.4,3 H 15 V 17 H 11.4 Z", null),
            ["prev"] = ("M 10,4.5 L 2,10 L 10,15.5 Z M 18,4.5 L 10,10 L 18,15.5 Z", null),
            ["next"] = ("M 2,4.5 L 10,10 L 2,15.5 Z M 10,4.5 L 18,10 L 10,15.5 Z", null),
            ["contrast"] = ("M 10,3 A 7,7 0 0 0 10,17 Z", "M 10,3 A 7,7 0 1 1 9.99,3 Z"),
            ["airplay"] = ("M 10,11.2 L 14.4,17.5 H 5.6 Z", "M 4.2,13.6 A 7,7 0 1 1 15.8,13.6 M 6.9,11.6 A 3.9,3.9 0 1 1 13.1,11.6"),
        };

        /// <summary>A crisp vector icon; its colour follows <paramref name="brush"/> (mutate it to recolour).</summary>
        private static FrameworkElement Icon(string kind, double size, SolidColorBrush brush)
        {
            var (fill, stroke) = Shapes[kind];
            var canvas = new Canvas { Width = 20, Height = 20 };
            if (fill != null) canvas.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(fill), Fill = brush });
            if (stroke != null) canvas.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(stroke), Stroke = brush, StrokeThickness = 1.7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            return new Viewbox { Width = size, Height = size, Child = canvas, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }

        // ------------------------------------------------------------------ building blocks
        /// <summary>The glass rim of a tile: light at the top fading down, like light on a lens edge.</summary>
        private static Brush RimBrush() => new LinearGradientBrush(Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF), 90);

        private static Border Tile(UIElement child, double radius, Thickness padding) => new()
        {
            Background = new SolidColorBrush(TileBg),
            BorderBrush = RimBrush(),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(radius),
            Padding = padding,
            Child = child
        };

        private static FrameworkElement Spacer(double h) => new Border { Height = h };

        private static TextBlock Text(string s, double size, FontWeight w, Color c) =>
            new() { Text = s, FontSize = size, FontWeight = w, Foreground = new SolidColorBrush(c), FontFamily = Theme.UiFont };

        private static TextBlock Glyph(string g, double size, Color c) => new()
        {
            Text = g, FontFamily = Theme.Icons, FontSize = size, Foreground = new SolidColorBrush(c),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };

        /// <summary>Makes an element a button with a press-shrink effect.</summary>
        private static FrameworkElement Press(FrameworkElement content, Action click, double size)
        {
            var st = new ScaleTransform(1, 1);
            var host = new Border
            {
                Child = content, MinWidth = size, MinHeight = size, Background = Brushes.Transparent, Cursor = Cursors.Hand,
                RenderTransform = st, RenderTransformOrigin = new Point(0.5, 0.5), VerticalAlignment = VerticalAlignment.Center
            };
            host.MouseLeftButtonDown += (s, e) => { e.Handled = true; st.ScaleX = st.ScaleY = 0.92; host.CaptureMouse(); };
            host.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                st.ScaleX = st.ScaleY = 1;
                bool inside = host.IsMouseCaptured && new Rect(0, 0, host.ActualWidth, host.ActualHeight).Contains(e.GetPosition(host));
                host.ReleaseMouseCapture();
                if (inside) click();
            };
            host.LostMouseCapture += (s, e) => st.ScaleX = st.ScaleY = 1;
            return host;
        }

        /// <summary>
        /// A capsule with a round toggle and a title / status (Wi‑Fi, Bluetooth…). On = white circle with an
        /// accent glyph; off = translucent circle. The circle toggles; the text side opens more options.
        /// </summary>
        private sealed class ToggleTile : Border
        {
            private readonly Border _dot;
            private readonly TextBlock _glyph, _sub;
            private readonly bool _launcher;

            public ToggleTile(string glyph, string title, Action toggle, Action more, Action close, bool compact = false, bool launcher = false)
            {
                _launcher = launcher;
                CornerRadius = new CornerRadius(Cell / 2);
                Background = new SolidColorBrush(TileBg);
                BorderBrush = RimBrush();
                BorderThickness = new Thickness(1);
                Padding = new Thickness(9, 0, 10, 0);
                _glyph = Glyph(glyph, 16, Colors.White);
                _dot = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(19), Background = new SolidColorBrush(DotOff), Child = _glyph };
                var dotBtn = Press(_dot, toggle, 38);
                var name = Text(title, 13, FontWeights.SemiBold, Colors.White);
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                _sub = Text("", 11.5, FontWeights.Normal, Dim);
                _sub.TextTrimming = TextTrimming.CharacterEllipsis;
                var label = new StackPanel { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, Children = { name, _sub } };
                if (compact) _sub.Visibility = Visibility.Collapsed;
                var row = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(dotBtn, System.Windows.Controls.Dock.Left);
                row.Children.Add(dotBtn);
                row.Children.Add(label);
                Child = row;
                label.Cursor = Cursors.Hand;
                label.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    if (more != null) { close(); more(); }
                    else toggle();
                };
                if (launcher) Set(false, null);
            }

            public void Set(bool on, string status)
            {
                _dot.Background = on ? Brushes.White : new SolidColorBrush(DotOff);
                _glyph.Foreground = on ? new SolidColorBrush(Theme.Accent) : Brushes.White;
                if (status == null) { _sub.Visibility = Visibility.Collapsed; return; }
                _sub.Visibility = Visibility.Visible;
                _sub.Text = status;
                _sub.FlowDirection = Theme.DirOf(status);
            }
        }

        /// <summary>A round glass button (one grid cell); when "on" it turns white with a dark glyph.</summary>
        private sealed class RoundButton : Border
        {
            private readonly Border _face;
            private readonly TextBlock _glyph;
            private readonly SolidColorBrush _ink;

            public RoundButton(string glyph, string tip, Action click)
            {
                _ink = new SolidColorBrush(Colors.White);
                // a named vector shape, or a Segoe icon code point
                FrameworkElement icon = Shapes.ContainsKey(glyph) ? Icon(glyph, 22, _ink) : (_glyph = Glyph(glyph, 19, Colors.White));
                if (_glyph != null) _glyph.Foreground = _ink;
                _face = new Border
                {
                    Width = Cell, Height = Cell, CornerRadius = new CornerRadius(Cell / 2), Background = new SolidColorBrush(TileBg),
                    BorderBrush = RimBrush(), BorderThickness = new Thickness(1), Child = icon
                };
                Child = Press(_face, click, Cell);
                ToolTip = tip;
            }

            public void Set(bool on)
            {
                _face.Background = on ? Brushes.White : new SolidColorBrush(TileBg);
                _ink.Color = on ? Ink : Colors.White;
            }
        }
    }

    /// <summary>macOS Tahoe slider: a slim rounded track that fills white from the start.</summary>
    public sealed class ThinSlider : FrameworkElement
    {
        private double _value;
        public bool Dragging { get; private set; }
        public event Action<double> ValueChanged;
        private const double Track = 6;

        public ThinSlider()
        {
            Height = 22;
            FlowDirection = FlowDirection.LeftToRight;
            Cursor = Cursors.Hand;
            Focusable = false;
        }

        public double Value
        {
            get => _value;
            set { _value = Math.Clamp(value, 0, 1); InvalidateVisual(); }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            e.Handled = true;
            CaptureMouse();
            Dragging = true;
            SetFrom(e.GetPosition(this).X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (Dragging && IsMouseCaptured) SetFrom(e.GetPosition(this).X);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            e.Handled = true;
            ReleaseMouseCapture();
            Dragging = false;
        }

        protected override void OnLostMouseCapture(MouseEventArgs e) => Dragging = false;

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            e.Handled = true;
            Value += e.Delta > 0 ? 0.05 : -0.05;
            ValueChanged?.Invoke(Value);
        }

        private void SetFrom(double x)
        {
            double w = ActualWidth;
            if (w <= 0) return;
            Value = x / w;
            ValueChanged?.Invoke(Value);
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0) return;
            double y = (h - Track) / 2;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));   // whole height is clickable
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF)), null, new Rect(0, y, w, Track), Track / 2, Track / 2);
            double fw = Math.Max(Track, w * _value);
            if (_value > 0.001) dc.DrawRoundedRectangle(Brushes.White, null, new Rect(0, y, fw, Track), Track / 2, Track / 2);
        }
    }
}
