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
    /// Glass Control Center that drops down from the menu bar: Wi‑Fi / Bluetooth, dark mode, focus,
    /// display brightness, volume, now playing and a row of quick actions.
    /// </summary>
    public sealed class ControlCenterWindow : GlassPopup
    {
        private const double PanelWidth = 340;
        private static readonly Color CardBg = Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF);
        private static readonly Color OffBg = Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF);
        private static readonly Color Dim = Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF);

        private readonly StackPanel _root = new() { Margin = new Thickness(12) };
        private Border _wifiDot, _btDot, _darkDot, _focusDot;
        private TextBlock _wifiSub, _btSub, _darkSub, _focusSub;
        private FrameworkElement _wifiRow, _btRow, _brightCard, _mediaCard;
        private CcSlider _bright, _volume;
        private Image _art;
        private TextBlock _title, _artist, _playGlyph;
        private readonly DispatcherTimer _watch;
        private Rect _anchor;

        public ControlCenterWindow()
        {
            Radius = 22;
            Title = "OpenTaskbar Control Center";
            Body.Children.Add(_root);
            Build();
            // closes on a click anywhere else (the panel never takes focus, so there is no "deactivated")
            _watch = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Input, (s, e) => Watch(), Dispatcher) { IsEnabled = false };
            ClosedFully += () => { _watch.Stop(); Unhook(); };
        }

        private protected override GlassMaterial Material()
        {
            // always the dark frosted look: the cards and white text must stay readable on any wallpaper
            var m = GlassSurface.MaterialFrom(AppSettings.Current.MenuBar.Glass, 30, followTheme: false);
            m.Tint = Color.FromRgb(0x1C, 0x1C, 0x1E);
            m.TintOpacity = Math.Max(m.TintOpacity, 0.5);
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
            double h = _root.DesiredSize.Height;
            _wasDown = true;
            ShowBelow(anchorPx.X + anchorPx.Width / 2, anchorPx.Bottom, PanelWidth, h);
            _watch.Start();
        }

        [DllImport("user32")] private static extern short GetAsyncKeyState(int vk);
        private bool _wasDown = true;   // the click that opened the panel may still be held

        private void Watch()
        {
            if (!IsOpen) return;
            bool down = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0;
            bool esc = (GetAsyncKeyState(0x1B) & 0x8000) != 0;
            if (esc) { BeginClose(); return; }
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

            // row 1: connectivity card + two tiles
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition());
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            top.ColumnDefinitions.Add(new ColumnDefinition());

            _wifiRow = ToggleRow("", L.T("cc.wifi"), out _wifiDot, out _wifiSub, QuickControls.Instance.ToggleWifi, () => Run("ms-availablenetworks:"));
            _btRow = ToggleRow("", "Bluetooth", out _btDot, out _btSub, QuickControls.Instance.ToggleBluetooth, () => Run("ms-settings:bluetooth"));
            var net = Card(new StackPanel { Children = { _wifiRow, Spacer(10), _btRow } });
            Grid.SetColumn(net, 0);
            top.Children.Add(net);

            var darkTile = Card(ToggleRow("", L.T("cc.dark"), out _darkDot, out _darkSub,
                () => { QuickControls.SetWindowsDark(!QuickControls.WindowsDark); RefreshToggles(); }, null));
            var focusTile = Card(ToggleRow("", L.T("cc.focus"), out _focusDot, out _focusSub,
                () => { if (FocusTimer.Instance.Running) FocusTimer.Instance.Stop(); else FocusTimer.Instance.Start(25); }, null));
            var tiles = new StackPanel { Children = { darkTile, Spacer(10), focusTile } };
            Grid.SetColumn(tiles, 2);
            top.Children.Add(tiles);
            _root.Children.Add(top);
            _root.Children.Add(Spacer(10));

            // display + sound
            _bright = new CcSlider("");
            _bright.ValueChanged += v => { VolumeService.Instance.QuietUntil = DateTime.Now.AddSeconds(1.2); VolumeService.Instance.SetBrightness((int)Math.Round(v * 100)); };
            _brightCard = Card(SliderBlock(L.T("cc.display"), _bright, () => Run("ms-settings:display")));
            _root.Children.Add(_brightCard);
            _root.Children.Add(Spacer(10));

            _volume = new CcSlider("");
            _volume.ValueChanged += v => { VolumeService.Instance.QuietUntil = DateTime.Now.AddSeconds(1.2); VolumeService.Instance.SetVolume((float)v); };
            _volume.GlyphClicked += () => { VolumeService.Instance.QuietUntil = DateTime.Now.AddSeconds(1.2); VolumeService.Instance.ToggleMute(); };
            _root.Children.Add(Card(SliderBlock(L.T("cc.sound"), _volume, () => Run("ms-settings:sound"))));
            _root.Children.Add(Spacer(10));

            // now playing
            _art = new Image { Width = 46, Height = 46, Stretch = Stretch.UniformToFill };
            var artBox = new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(OffBg), Child = _art, ClipToBounds = true };
            artBox.Clip = new RectangleGeometry(new Rect(0, 0, 46, 46), 9, 9);
            _title = Text("", 13, FontWeights.SemiBold, Colors.White); _title.TextTrimming = TextTrimming.CharacterEllipsis;
            _artist = Text("", 12, FontWeights.Normal, Dim); _artist.TextTrimming = TextTrimming.CharacterEllipsis;
            _playGlyph = Glyph("", 18);
            var controls = new StackPanel { Orientation = Orientation.Horizontal, FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center };
            controls.Children.Add(Press(Glyph("", 15), MediaService.Instance.Previous, 30));
            controls.Children.Add(Press(_playGlyph, MediaService.Instance.PlayPause, 34));
            controls.Children.Add(Press(Glyph("", 15), MediaService.Instance.Next, 30));
            var media = new DockPanel();
            DockPanel.SetDock(artBox, System.Windows.Controls.Dock.Left);
            DockPanel.SetDock(controls, System.Windows.Controls.Dock.Right);
            media.Children.Add(artBox);
            media.Children.Add(controls);
            media.Children.Add(new StackPanel { Margin = new Thickness(10, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Children = { _title, _artist } });
            _mediaCard = Card(media);
            _root.Children.Add(_mediaCard);
            _root.Children.Add(Spacer(10));

            // quick actions
            var actions = new UniformGrid4();
            actions.Add(QuickAction("", L.T("cc.screenshot"), () => { BeginClose(); Run("ms-screenclip:"); }));
            actions.Add(QuickAction("", L.T("cc.lock"), () => { BeginClose(); LockWorkStation(); }));
            actions.Add(QuickAction("", L.T("cc.winSettings"), () => { BeginClose(); Run("ms-settings:"); }));
            actions.Add(QuickAction("", "OpenTaskbar", () => { BeginClose(); App.OpenSettings(); }));
            _root.Children.Add(actions.Panel);
        }

        [DllImport("user32")] private static extern bool LockWorkStation();

        private static void Run(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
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
            _wifiRow.Visibility = q.HasWifi ? Visibility.Visible : Visibility.Collapsed;
            _btRow.Visibility = q.HasBluetooth ? Visibility.Visible : Visibility.Collapsed;
            SetDot(_wifiDot, q.WifiOn);
            _wifiSub.Text = !q.WifiOn ? L.T("cc.off") : q.NetworkName.Length > 0 ? q.NetworkName : L.T("cc.notConnected");
            SetDot(_btDot, q.BluetoothOn);
            _btSub.Text = q.BluetoothOn ? L.T("cc.on") : L.T("cc.off");
            bool dark = QuickControls.WindowsDark;
            SetDot(_darkDot, dark);
            _darkSub.Text = dark ? L.T("cc.on") : L.T("cc.off");
            var f = FocusTimer.Instance;
            SetDot(_focusDot, f.Running);
            _focusSub.Text = f.Running ? $"{(int)f.Remaining.TotalMinutes}:{f.Remaining.Seconds:00}" : $"25 {L.T("minutes")}";
        }

        private void RefreshAudio()
        {
            var v = VolumeService.Instance;
            _brightCard.Visibility = v.HasBrightness ? Visibility.Visible : Visibility.Collapsed;
            if (v.HasBrightness && !_bright.Dragging) _bright.Value = v.Brightness / 100.0;
            if (!_volume.Dragging) _volume.Value = v.Muted ? 0 : Math.Max(0, v.Volume);
            _volume.Glyph = v.Muted || v.Volume < 0.01 ? "" : "";
        }

        private void RefreshMedia()
        {
            var m = MediaService.Instance.Current;
            _mediaCard.Visibility = m.HasSession ? Visibility.Visible : Visibility.Collapsed;
            if (!m.HasSession) return;
            _art.Source = m.Art;
            _title.Text = m.Title; _title.FlowDirection = Theme.DirOf(m.Title);
            _artist.Text = m.Artist; _artist.FlowDirection = Theme.DirOf(m.Artist);
            _playGlyph.Text = m.IsPlaying ? "" : "";
        }

        private static void SetDot(Border dot, bool on)
        {
            dot.Background = new SolidColorBrush(on ? Theme.Accent : OffBg);
        }

        // ------------------------------------------------------------------ building blocks
        private static Border Card(UIElement child) => new()
        {
            Background = new SolidColorBrush(CardBg),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(11),
            Child = child
        };

        private static FrameworkElement Spacer(double h) => new Border { Height = h };

        private static TextBlock Text(string s, double size, FontWeight w, Color c) =>
            new() { Text = s, FontSize = size, FontWeight = w, Foreground = new SolidColorBrush(c), FontFamily = Theme.UiFont };

        private static TextBlock Glyph(string g, double size) => new()
        {
            Text = g, FontFamily = Theme.Icons, FontSize = size, Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };

        /// <summary>A round toggle button with a title and status line; the text part can open more options.</summary>
        private FrameworkElement ToggleRow(string glyph, string title, out Border dot, out TextBlock sub, Action toggle, Action more)
        {
            dot = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = new SolidColorBrush(OffBg), Child = Glyph(glyph, 15) };
            var d = dot;
            var press = Press(d, toggle, 34);
            sub = Text("", 11.5, FontWeights.Normal, Dim);
            sub.TextTrimming = TextTrimming.CharacterEllipsis;
            var label = new StackPanel { Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { Text(title, 13, FontWeights.SemiBold, Colors.White), sub } };
            var row = new DockPanel { Background = Brushes.Transparent };
            DockPanel.SetDock(press, System.Windows.Controls.Dock.Left);
            row.Children.Add(press);
            row.Children.Add(label);
            if (more != null)
            {
                label.Cursor = Cursors.Hand;
                label.Background = Brushes.Transparent;
                label.MouseLeftButtonUp += (s, e) => { e.Handled = true; BeginClose(); more(); };
            }
            return row;
        }

        private static FrameworkElement SliderBlock(string title, CcSlider slider, Action more)
        {
            var head = Text(title, 13, FontWeights.SemiBold, Colors.White);
            head.Margin = new Thickness(2, 0, 0, 8);
            head.Cursor = Cursors.Hand;
            head.MouseLeftButtonUp += (s, e) => { e.Handled = true; more(); };
            return new StackPanel { Children = { head, slider } };
        }

        /// <summary>Makes an element a button with a press-shrink effect.</summary>
        private static FrameworkElement Press(FrameworkElement content, Action click, double size)
        {
            var st = new ScaleTransform(1, 1);
            var host = new Border
            {
                Child = content, MinWidth = size, MinHeight = size, Background = Brushes.Transparent, Cursor = Cursors.Hand,
                RenderTransform = st, RenderTransformOrigin = new Point(0.5, 0.5), VerticalAlignment = VerticalAlignment.Center
            };
            host.MouseLeftButtonDown += (s, e) => { e.Handled = true; st.ScaleX = st.ScaleY = 0.9; host.CaptureMouse(); };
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

        private static FrameworkElement QuickAction(string glyph, string label, Action click)
        {
            var circle = new Border { Width = 46, Height = 46, CornerRadius = new CornerRadius(23), Background = new SolidColorBrush(CardBg), Child = Glyph(glyph, 17), HorizontalAlignment = HorizontalAlignment.Center };
            var t = Text(label, 10.5, FontWeights.Normal, Dim);
            t.HorizontalAlignment = HorizontalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; t.Margin = new Thickness(0, 5, 0, 0);
            return Press(new StackPanel { Children = { circle, t } }, click, 46);
        }

        private sealed class UniformGrid4
        {
            public readonly System.Windows.Controls.Primitives.UniformGrid Panel = new() { Columns = 4 };
            public void Add(FrameworkElement e) => Panel.Children.Add(e);
        }
    }

    /// <summary>macOS-style thick slider: a rounded track that fills from the start with the glyph inside.</summary>
    public sealed class CcSlider : FrameworkElement
    {
        private double _value;
        private string _glyph;
        public bool Dragging { get; private set; }
        public event Action<double> ValueChanged;
        public event Action GlyphClicked;
        private Point _downAt;

        public CcSlider(string glyph)
        {
            _glyph = glyph;
            Height = 30;
            FlowDirection = FlowDirection.LeftToRight;
            Cursor = Cursors.Hand;
        }

        public double Value
        {
            get => _value;
            set { _value = Math.Clamp(value, 0, 1); InvalidateVisual(); }
        }

        public string Glyph
        {
            get => _glyph;
            set { if (_glyph == value) return; _glyph = value; InvalidateVisual(); }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            e.Handled = true;
            _downAt = e.GetPosition(this);
            CaptureMouse();
            Dragging = true;
            // a tap on the glyph (e.g. mute) doesn't move the value
            if (_downAt.X > ActualHeight) SetFrom(_downAt.X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (Dragging && IsMouseCaptured) SetFrom(e.GetPosition(this).X);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            e.Handled = true;
            var p = e.GetPosition(this);
            bool tapOnGlyph = _downAt.X <= ActualHeight && Math.Abs(p.X - _downAt.X) < 4;
            ReleaseMouseCapture();
            Dragging = false;
            if (tapOnGlyph) GlyphClicked?.Invoke();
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
            double h = ActualHeight, w = ActualWidth;
            if (w <= h) return;
            Value = (x - h / 2) / (w - h);
            ValueChanged?.Invoke(Value);
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0) return;
            var track = new Rect(0, 0, w, h);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)), null, track, h / 2, h / 2);
            double fw = h + (w - h) * _value;
            dc.DrawRoundedRectangle(Brushes.White, null, new Rect(0, 0, fw, h), h / 2, h / 2);
            var ft = new FormattedText(_glyph, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(Theme.Icons, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 14,
                new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3C)), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(ft, new Point(h / 2 - ft.Width / 2, h / 2 - ft.Height / 2));
        }
    }
}
