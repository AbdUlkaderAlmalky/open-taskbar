using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTaskbar.Core;
using OpenTaskbar.Glass;
using OpenTaskbar.Interop;
using OpenTaskbar.Services;

namespace OpenTaskbar.Island
{
    internal enum IslandMode { Compact, Activity, Toast, Expanded }

    /// <summary>
    /// macOS / iPhone style Dynamic Island: a pill that morphs with springs between a compact
    /// indicator state, live activities, transient banners and a full expanded dashboard.
    /// </summary>
    public sealed partial class IslandWindow : Window
    {
        private sealed class Slot
        {
            public FrameworkElement El;
            public readonly Spring Vis = new Spring(0).Configure(0.32, 1);
            public double W, H;
            public readonly ScaleTransform Scale = new(1, 1);
        }

        private GlassSurface _glass;
        private GlassShape _shape;
        private readonly Canvas _stage = new();
        private readonly Canvas _pill = new() { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), ClipToBounds = false };
        private readonly RectangleGeometry _clip = new();
        private readonly Spring _w, _h, _r, _y;
        private readonly Slot _compact = new(), _activity = new(), _toast = new(), _expanded = new();
        private IslandMode _mode = IslandMode.Compact;
        private bool _hovering, _fullscreenHidden, _userHidden;
        private DateTime _lastWheelPage;
        private Point _shapeOrigin;   // top-left of the glass shape (DIPs, window space)
        private double _dpi = 1;
        private IntPtr _hwnd;
        private readonly DispatcherTimer _collapseTimer, _toastTimer, _hoverTimer, _secondTimer, _dwellTimer;
        // click-through: the idle island ignores clicks until the mouse rests on it
        private bool _interactive = true, _menuOpen;
        private DateTime? _dwellStart;
        private int _winX, _winY;
        private Rect _pillRect;   // DIPs, window-relative

        // compact
        private readonly Grid _compactGrid = new();
        private FrameworkElement _leftInd, _rightInd;
        private Indicator _leftKind = (Indicator)(-1), _rightKind = (Indicator)(-1);
        // activity (media)
        private readonly Image _actArt = new() { Width = 22, Height = 22, Stretch = Stretch.UniformToFill };
        private readonly Equalizer _actEq = new() { Width = 20, Height = 14 };
        // toast
        private readonly ContentControl _toastLeft = new(), _toastRight = new();
        private readonly TextBlock _toastTitle = new(), _toastSub = new();
        // expanded
        private ExpandedPanel _panel;

        private double WinW => Math.Max(AppSettings.Current.Island.ExpandedWidth, 420) + 140;
        private const double WinH = 340;
        private IslandSettings S => AppSettings.Current.Island;

        public ScreenRef Screen { get; }
        public bool Active { get; private set; } = true;

        public IslandWindow(ScreenRef screen)
        {
            Screen = screen;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = false;   // GPU-composited transparent window (see FastWindow)
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = false;
            Title = "OpenTaskbar Island";
            FontFamily = Theme.UiFont;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

            _w = Motion.Make(S.CompactWidth);
            _h = Motion.Make(S.CompactHeight);
            _r = Motion.Make(S.CompactHeight / 2);
            _y = Motion.Make(-80);

            _pill.Clip = _clip;
            _stage.Children.Add(_pill);
            Content = _stage;

            BuildCompact();
            BuildActivity();
            BuildToast();
            _panel = new ExpandedPanel();
            _expanded.El = _panel;
            foreach (var s in new[] { _compact, _activity, _toast, _expanded })
            {
                s.El.RenderTransform = s.Scale;
                s.El.Opacity = 0;
                s.El.IsHitTestVisible = false;
                _pill.Children.Add(s.El);
            }

            _pill.MouseEnter += (s, e) => { _hovering = true; _collapseTimer.Stop(); if (S.ExpandOnHover && _mode != IslandMode.Expanded) _hoverTimer.Start(); Dirty(); UpdateTargets(); };
            _pill.MouseMove += (s, e) =>
            {
                if (!AppSettings.Current.InteractiveGlass || _shape == null) return;
                var p = e.GetPosition(this);
                _shape.SetLight(new System.Numerics.Vector2((float)((p.X - _shapeOrigin.X) * _dpi), (float)((p.Y - _shapeOrigin.Y) * _dpi)), S.Style == IslandStyle.Black ? 0.55f : 1f);
            };
            _pill.MouseLeave += (s, e) => { _shape?.SetLight(null); _hovering = false; _hoverTimer.Stop(); if (_mode == IslandMode.Expanded && S.AutoCollapse) _collapseTimer.Start(); UpdateTargets(); };
            _pill.MouseLeftButtonUp += (s, e) => { if (e.Handled) return; if (_mode == IslandMode.Toast && _toastAction != null) { var a = _toastAction; _toastAction = null; SetMode(ResolveIdleMode()); a(); return; } ToggleExpanded(); };
            _pill.MouseRightButtonUp += (s, e) => { e.Handled = true; ShowMenu(); };
            // the wheel flips the expanded island's pages from anywhere on it (Preview: the lists inside
            // would otherwise take it for their own scrolling); one page per notch, touchpads included
            _pill.PreviewMouseWheel += (s, e) =>
            {
                if (_mode == IslandMode.Expanded)
                {
                    e.Handled = true;
                    if ((DateTime.Now - _lastWheelPage).TotalMilliseconds < 280) return;
                    _lastWheelPage = DateTime.Now;
                    _panel.Scroll(e.Delta < 0 ? 1 : -1);
                }
                else if (S.WheelVolume) { e.Handled = true; VolumeService.Instance.Nudge(e.Delta > 0 ? 0.04f : -0.04f); }
            };

            // collapse only if the cursor really left: reshaping the window while it expands can fire a
            // spurious MouseLeave, and a cursor that stays still never re-raises MouseEnter
            _collapseTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(650), DispatcherPriority.Normal, (s, e) =>
            {
                _collapseTimer.Stop();
                if (CursorOverPill()) { _hovering = true; return; }
                if (!_hovering) SetMode(ResolveIdleMode());
            }, Dispatcher) { IsEnabled = false };
            _toastTimer = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Normal, (s, e) => { _toastTimer.Stop(); if (_mode == IslandMode.Toast) SetMode(ResolveIdleMode()); }, Dispatcher) { IsEnabled = false };
            _hoverTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(260), DispatcherPriority.Normal, (s, e) => { _hoverTimer.Stop(); if (_hovering) SetMode(IslandMode.Expanded); }, Dispatcher) { IsEnabled = false };
            _secondTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (s, e) => RefreshData(), Dispatcher);
            _dwellTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Input, (s, e) => UpdateClickThrough(), Dispatcher) { IsEnabled = false };   // (unused: the island is always interactive)

            SourceInitialized += (s, e) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                FastWindow.MakeTransparent(_hwnd);
                Native.SetToolWindow(_hwnd, noActivate: true);
                HwndSource.FromHwnd(_hwnd).AddHook(WndProc);
            };

            FrameClock.Tick += OnFrame;
            AppSettings.Changed += OnSettingsChanged;
            InitFeatures();
            MediaService.Instance.Updated += RefreshData;
            MediaService.Instance.TrackChanged += OnTrackChanged;
            SystemMonitor.Instance.Updated += RefreshData;
            SystemMonitor.Instance.PowerChanged += OnPowerChanged;
            ClaudeUsageService.Instance.Updated += OnClaudeUpdated;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_MOUSEACTIVATE) { handled = true; return new IntPtr(Native.MA_NOACTIVATE); }
            if (msg == 0x007E) Dispatcher.BeginInvoke(new Action(Place));
            return IntPtr.Zero;
        }

        public void Start()
        {
            _glass = new GlassSurface();
            _shape = _glass.AddShape();
            new WindowInteropHelper(this).Owner = _glass.Handle;
            ApplyMaterial();
            Show();
            Place();
            _glass.Show();
            _secondTimer.Start();
            // (no hover polling needed: the island is always interactive within its hit region)
            RefreshData();
            _y.Target = 0; // drop in from the top
            SetMode(ResolveIdleMode());
            if (AppSettings.Current.FirstRun)
            {
                Dispatcher.BeginInvoke(new Action(() => ShowToast(Glyph("", 22, Theme.Accent), L.T("welcomeTitle"), L.T("welcomeBody"), null, 6)), DispatcherPriority.Background);
                AppSettings.Current.FirstRun = false;
                AppSettings.SaveNow();
            }
            if (!S.Enabled) { Hide(); _glass.Hide(); }
        }

        private void Place()
        {
            var mon = Screen.Info;
            _dpi = _hwnd != IntPtr.Zero ? Native.GetDpiForWindow(_hwnd) / 96.0 : 1;
            if (_dpi <= 0) _dpi = 1;
            int wPx = (int)Math.Ceiling(WinW * _dpi), hPx = (int)Math.Ceiling(WinH * _dpi);
            int x = mon.rcMonitor.Left + (mon.rcMonitor.Width - wPx) / 2, y = mon.rcMonitor.Top;
            _winX = x; _winY = y;
            Left = x / _dpi; Top = y / _dpi; Width = wPx / _dpi; Height = hPx / _dpi;
            _stage.Width = Width; _stage.Height = Height;
            if (_hwnd != IntPtr.Zero) Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, wPx, hPx, Native.SWP_NOACTIVATE);
            _glass?.SetBounds(x, y, wPx, hPx, IntPtr.Zero);
            Dirty();
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            Dispatcher.BeginInvoke(new Action(Place));
        }

        private void ApplyMaterial()
        {
            if (_shape == null) return;
            if (S.Style == IslandStyle.Black)
                _shape.SetMaterial(new GlassMaterial { Blur = false, Tint = Colors.Black, TintOpacity = 1, Gloss = 0, Border = 0.07, Shadow = S.Glass.Shadow, ShadowRadius = 26 });
            else _shape.SetMaterial(GlassSurface.MaterialFrom(S.Glass, 26, followTheme: false));
        }

        private void OnSettingsChanged()
        {
            if (!Active) return;
            if (!S.Enabled || _userHidden) { if (_mode == IslandMode.Expanded) SetMode(IslandMode.Compact); Hide(); _glass?.Hide(); return; }
            if (!IsVisible) { Show(); _glass?.Show(); }
            foreach (var sp in new[] { _w, _h, _r, _y }) Motion.Apply(sp);
            ApplyMaterial();
            Place();
            _panel.Rebuild();
            RebuildIndicators(force: true);
            RefreshData();
            UpdateTargets();
        }

        [System.Runtime.InteropServices.DllImport("user32")] private static extern short GetAsyncKeyState(int vk);

        private void SetInteractive(bool on)
        {
            if (_interactive == on || _hwnd == IntPtr.Zero) return;
            _interactive = on;
            long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
            ex = on ? ex & ~Native.WS_EX_TRANSPARENT : ex | Native.WS_EX_TRANSPARENT;
            Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));
        }

        /// <summary>
        /// While idle the island is click-through, so quick clicks reach the window behind it
        /// (tabs, title bars). Resting the cursor on it for a moment makes it interactive.
        /// </summary>
        private void UpdateClickThrough()
        {
            if (!IsVisible) return;
            // GPU-composited windows cannot be click-through; the hit region already limits clicks to the
            // island itself, so it is always interactive (instant hover)
            SetInteractive(true); _dwellStart = null; return;
#pragma warning disable CS0162
            // in the menu bar nothing sits behind the notch, so it is always interactive (instant hover)
            if (Notch || !S.ClickThrough || _mode == IslandMode.Expanded || _menuOpen)
            {
                SetInteractive(true);
                _dwellStart = null;
                return;
            }
            Native.GetCursorPos(out var c);
            var r = new Rect(_winX + _pillRect.X * _dpi, _winY + _pillRect.Y * _dpi, _pillRect.Width * _dpi, _pillRect.Height * _dpi);
            r.Inflate(3 * _dpi, 3 * _dpi);
            bool inside = r.Contains(c.X, c.Y);
            bool buttonDown = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0;
            if (inside)
            {
                if (_interactive) return;
                // (a held button is fine: dragging a file onto the island must activate it for the drop)
                _dwellStart ??= DateTime.Now;
                if (!_hovering) { _hovering = true; UpdateTargets(); }   // instant visual feedback, clicks still pass through
                if ((DateTime.Now - _dwellStart.Value).TotalMilliseconds >= S.ActivateDelayMs)
                {
                    SetInteractive(true);
                    _hovering = true;
                    if (S.ExpandOnHover) _hoverTimer.Start();
                    UpdateTargets();
                }
            }
            else
            {
                _dwellStart = null;
                if (_interactive) SetInteractive(false);
                if (_hovering) { _hovering = false; _hoverTimer.Stop(); UpdateTargets(); }
            }
        }

        public void SetFullscreenHidden(bool hidden)
        {
            if (_fullscreenHidden == hidden) return;
            _fullscreenHidden = hidden;
            UpdateTargets();
        }

        // ------------------------------------------------------------------ modes
        private IslandMode ResolveIdleMode()
        {
            return ResolveActivity() != ActKind.None ? IslandMode.Activity : IslandMode.Compact;
        }

        private void SetMode(IslandMode mode)
        {
            if (mode != IslandMode.Expanded) _collapseTimer.Stop();
            _mode = mode;
            // per-app sampling while ANY island (any display) is open
            SystemMonitor.Instance.DetailedSampling = App.Islands.Any(i => i.IsExpanded);
            if (mode == IslandMode.Expanded) { _panel.Refresh(); SystemMonitor.Instance.Sample(); }
            UpdateTargets();
        }

        public void ToggleExpanded()
        {
            if (!IsVisible) return;
            _toastTimer.Stop();
            bool open = _mode != IslandMode.Expanded;
            SetMode(open ? IslandMode.Expanded : ResolveIdleMode());
            if (open) _panel.ShowPage(0);   // a click always opens on the overview
        }

        private void UpdateTargets()
        {
            double cw = S.CompactWidth, ch = Notch ? AppSettings.Current.MenuBar.Height : S.CompactHeight;
            double cr = Notch ? Math.Min(11, ch / 2) : ch / 2;   // MacBook notch: small bottom radius
            (double w, double h, double r) t = _mode switch
            {
                IslandMode.Expanded => (S.ExpandedWidth, ExpandedPanel.PanelHeight + (Notch ? 6 : 0), Notch ? 26 : 34),
                IslandMode.Toast => (_toast.W, _toast.H, 30),
                IslandMode.Activity => (cw + ActivityExtra, Notch ? ch : ch + 2, Notch ? cr : (ch + 2) / 2),
                _ => (cw, ch, cr)
            };
            if (_hovering && S.HoverGrow && _mode is IslandMode.Compact or IslandMode.Activity)
                t = Notch ? (t.w + 16, t.h + 3, t.r) : (t.w + 14, t.h + 4, (t.h + 4) / 2);
            _w.Target = t.w; _h.Target = t.h; _r.Target = t.r;
            _y.Target = _fullscreenHidden ? -(t.h + (Notch ? 0 : S.TopOffset) + 30) : 0;

            _compact.Vis.Target = _mode == IslandMode.Compact ? 1 : 0;
            _activity.Vis.Target = _mode == IslandMode.Activity ? 1 : 0;
            _toast.Vis.Target = _mode == IslandMode.Toast ? 1 : 0;
            _expanded.Vis.Target = _mode == IslandMode.Expanded ? 1 : 0;
            Dirty();
        }

        // ------------------------------------------------------------------ frame
        private void OnFrame(double dt)
        {
            if (_shape == null || !IsVisible) return;
            if (_islandIdle) return;   // another surface is animating; nothing changed here
            bool anim = false;
            foreach (var sp in new[] { _w, _h, _r, _y }) { sp.Step(dt); anim |= !sp.IsResting; }

            double w = Math.Max(10, _w.Value), h = Math.Max(10, _h.Value);
            double r = Math.Min(_r.Value, Math.Min(w, h) / 2);
            double x = (_stage.Width - w) / 2, y = (Notch ? 0 : S.TopOffset) + _y.Value;
            // notch: the shape extends above the screen edge so its top is flat and fused to the bar
            double ext = Notch ? r + 2 : 0;
            Canvas.SetLeft(_pill, x); Canvas.SetTop(_pill, y);
            _pillRect = new Rect(x, y, w, h);
            _pill.Width = w; _pill.Height = h;
            _clip.Rect = new Rect(0, -ext, w, h + ext);
            _clip.RadiusX = _clip.RadiusY = r;

            foreach (var s in new[] { _compact, _activity, _toast, _expanded })
            {
                s.Vis.Step(dt);
                anim |= !s.Vis.IsResting;
                double v = Math.Clamp(s.Vis.Value, 0, 1);
                var el = s.El;
                el.Opacity = v * v;
                bool on = v > 0.01;
                if (el.Visibility == Visibility.Visible != on) el.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                el.IsHitTestVisible = s.Vis.Target > 0.5;
                if (!on) continue;
                double sw = s.W > 0 ? s.W : w, sh = s.H > 0 ? s.H : h;
                if (s == _expanded) { sw = S.ExpandedWidth; sh = ExpandedPanel.PanelHeight; }
                var mg = el.Margin; // WPF adds Margin outside Width/Height
                el.Width = Math.Max(0, sw - mg.Left - mg.Right);
                el.Height = Math.Max(0, sh - mg.Top - mg.Bottom);
                // content grows from the island's centre with a slight scale + blur, like iOS
                double sc = 0.86 + 0.14 * v;
                s.Scale.ScaleX = sc; s.Scale.ScaleY = sc;
                s.Scale.CenterX = sw / 2 - mg.Left; s.Scale.CenterY = -mg.Top;
                Canvas.SetLeft(el, (w - sw) / 2);
                Canvas.SetTop(el, s == _compact || s == _activity ? (h - sh) / 2 : (Notch && s == _expanded ? 4 : 0));
                // (content morphs with scale + fade only — a per-frame blur filter is too costly)
            }

            _shape.SetRect((float)(x * _dpi), (float)((y - ext) * _dpi), (float)(w * _dpi), (float)((h + ext) * _dpi), (float)(r * _dpi));
            _shapeOrigin = new Point(x, y - ext);
            UpdateEars(x, y, w, r);
            _shape.Opacity = (float)Math.Clamp(1 + _y.Value / 40, 0, 1);
            anim |= FeatureFrame(dt, x, y, w, h);

            // only the island itself (+ ears and privacy dots) is clickable / painted
            var hit = new Rect(x, Math.Max(0, y), w, Math.Max(1, h + Math.Min(0, y)));
            if (y + h <= 1) FastWindow.SetHitRegion(_hwnd, Array.Empty<Rect>());   // slid away (full screen): no click area at all
            else FastWindow.SetHitRegion(_hwnd, new[]
            {
                Px(hit),
                Px(new Rect(x - Ear - 1, y, w + Ear * 2 + 2, Ear + 1)),
                Px(new Rect(x + w, y, 34, Math.Min(h, S.CompactHeight + 8)))
            });

            _islandIdle = !anim;
            if (anim) FrameClock.KeepAlive();
        }

        private bool CursorOverPill()
        {
            Native.GetCursorPos(out var c);
            var r = new Rect(_winX + _pillRect.X * _dpi, _winY + _pillRect.Y * _dpi, _pillRect.Width * _dpi, _pillRect.Height * _dpi);
            r.Inflate(2 * _dpi, 2 * _dpi);
            return r.Contains(c.X, c.Y);
        }

        private Rect Px(Rect r) => new(r.X * _dpi, r.Y * _dpi, r.Width * _dpi, r.Height * _dpi);

        /// <summary>Set after a frame in which nothing moved; any state change clears it.</summary>
        private bool _islandIdle;
        private void Dirty() { _islandIdle = false; FrameClock.Wake(); }

        // ------------------------------------------------------------------ builders
        private void BuildCompact()
        {
            _compactGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _compactGrid.ColumnDefinitions.Add(new ColumnDefinition());
            _compactGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _compactGrid.Margin = new Thickness(12, 0, 12, 0);
            _compact.El = _compactGrid;
            RebuildIndicators(force: true);
        }

        private void RebuildIndicators(bool force = false)
        {
            if (!force && _leftKind == S.Left && _rightKind == S.Right) return;
            _leftKind = S.Left; _rightKind = S.Right;
            _compactGrid.Children.Clear();
            _leftInd = MakeIndicator(S.Left);
            _rightInd = MakeIndicator(S.Right);
            if (_leftInd != null) { Grid.SetColumn(_leftInd, 0); _compactGrid.Children.Add(_leftInd); }
            if (_rightInd != null) { Grid.SetColumn(_rightInd, 2); _compactGrid.Children.Add(_rightInd); }
            _compact.W = S.CompactWidth; _compact.H = S.CompactHeight;
        }

        private FrameworkElement MakeIndicator(Indicator kind)
        {
            if (kind == Indicator.None) return null;
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Tag = kind };
            if (kind == Indicator.Claude)
            {
                sp.Children.Add(new Ring { Width = 16, Height = 16, Thickness = 2.6, Margin = new Thickness(0, 0, 6, 0) });
                sp.Children.Add(Text("", 12.5, FontWeights.SemiBold, Theme.ClaudeOrange));
            }
            else if (kind == Indicator.Battery)
            {
                sp.Children.Add(Glyph("", 15, Colors.White));
                sp.Children.Add(Text("", 12.5, FontWeights.SemiBold, Colors.White, new Thickness(5, 0, 0, 0)));
            }
            else sp.Children.Add(Text("", 13, FontWeights.SemiBold, Colors.White));
            return sp;
        }

        private void UpdateIndicator(FrameworkElement el)
        {
            if (el is not StackPanel sp || sp.Tag is not Indicator kind) return;
            var sys = SystemMonitor.Instance.Snapshot;
            var cl = ClaudeUsageService.Instance.Snapshot;
            var last = sp.Children[^1] as TextBlock;
            switch (kind)
            {
                case Indicator.Time: last.Text = DateTime.Now.ToString("h:mm"); break;
                case Indicator.Date: last.Text = DateTime.Now.ToString("ddd d", Culture); break;
                case Indicator.Cpu: last.Text = $"CPU {sys.Cpu:0}%"; break;
                case Indicator.Ram: last.Text = $"RAM {sys.Ram:0}%"; break;
                case Indicator.Network: last.Text = "↓ " + SystemMonitor.FormatRate(sys.NetDown); break;
                case Indicator.Battery:
                    last.Text = sys.Battery >= 0 ? sys.Battery + "%" : "AC";
                    if (sp.Children[0] is TextBlock g) { g.Text = BatteryGlyph(sys); g.Foreground = new SolidColorBrush(sys.Charging ? Color.FromRgb(0x30, 0xD1, 0x58) : sys.Battery is >= 0 and <= 20 ? Color.FromRgb(0xFF, 0x45, 0x3A) : Colors.White); }
                    break;
                case Indicator.Claude:
                    double f = cl.WeeklyFraction;
                    var ring = (Ring)sp.Children[0];
                    ring.Value = cl.HasWeekly ? f : 0;
                    ring.Color = f >= 0.85 ? Color.FromRgb(0xFF, 0x45, 0x3A) : Theme.ClaudeOrange;
                    // weekly % once known; until calibrated show this week's tokens instead of a made-up %
                    last.Text = cl.HasWeekly ? $"{f * 100:0}%" : cl.HasData ? ClaudeUsageService.FormatTokens(cl.WeekTokens) : "—";
                    break;
            }
        }

        public static string BatteryGlyph(SystemSnapshot s)
        {
            if (s.Battery < 0) return "";
            if (s.Charging) return "";
            int idx = Math.Clamp(s.Battery / 10, 0, 10);
            return ((char)(0xEBA0 + idx)).ToString();
        }

        private void BuildActivity()
        {
            var g = new Grid { Margin = new Thickness(7, 0, 14, 0) };
            var art = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(7), ClipToBounds = true, Child = _actArt, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)) };
            art.Clip = new RectangleGeometry(new Rect(0, 0, 24, 24), 7, 7);
            _actEq.HorizontalAlignment = HorizontalAlignment.Right; _actEq.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(art);
            g.Children.Add(_actEq);
            _mediaAct = g;
            _activity.El = _actHost;
            _actHost.Children.Add(g);
        }

        private void BuildToast()
        {
            var g = new Grid { Margin = new Thickness(16, 12, 18, 12) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _toastTitle.Foreground = Brushes.White; _toastTitle.FontSize = 14.5; _toastTitle.FontWeight = FontWeights.SemiBold; _toastTitle.TextTrimming = TextTrimming.CharacterEllipsis;
            _toastSub.Foreground = new SolidColorBrush(Color.FromArgb(0xA8, 255, 255, 255)); _toastSub.FontSize = 12.5; _toastSub.TextTrimming = TextTrimming.CharacterEllipsis; _toastSub.TextWrapping = TextWrapping.Wrap; _toastSub.MaxHeight = 36;
            var texts = _toastTexts;
            texts.VerticalAlignment = VerticalAlignment.Center; texts.Margin = new Thickness(12, 0, 12, 0);
            texts.Children.Add(_toastTitle); texts.Children.Add(_toastSub);
            _toastMiddle.VerticalAlignment = VerticalAlignment.Center; _toastMiddle.Margin = new Thickness(12, 0, 12, 0);
            Grid.SetColumn(_toastMiddle, 1); g.Children.Add(_toastMiddle);
            _toastLeft.VerticalAlignment = VerticalAlignment.Center;
            _toastRight.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(_toastLeft, 0); Grid.SetColumn(texts, 1); Grid.SetColumn(_toastRight, 2);
            g.Children.Add(_toastLeft); g.Children.Add(texts); g.Children.Add(_toastRight);
            g.FlowDirection = L.Flow;
            _toast.El = g;
            _toast.W = 380; _toast.H = 76;
        }

        public void ShowToast(FrameworkElement left, string title, string sub, FrameworkElement right, double seconds = 3.2, Action onClick = null, FrameworkElement middle = null)
        {
            if (!IsVisible || _mode == IslandMode.Expanded) return;
            // banners / HUDs appear once: on the display the user is looking at (where the cursor is)
            if (!_dragOver && App.ToastTarget != this) return;
            _toastAction = onClick;
            _hudActive = false;
            _toastMiddle.Content = middle;
            _toastTexts.Visibility = middle == null ? Visibility.Visible : Visibility.Collapsed;
            _toastLeft.Content = left;
            _toastRight.Content = right;
            _toastTitle.Text = title ?? "";
            _toastSub.Text = sub ?? "";
            // file names / titles keep their own reading direction, aligned to the UI side
            foreach (var tb in new[] { _toastTitle, _toastSub })
            {
                var dir = Theme.DirOf(tb.Text);
                bool mixed = dir != L.Flow;
                tb.FlowDirection = mixed ? dir : L.Flow;
                // align to the UI's start side whatever the text's own direction
                tb.TextAlignment = tb.FlowDirection == L.Flow ? TextAlignment.Left : TextAlignment.Right;
            }
            ((Grid)_toast.El).FlowDirection = L.Flow;
            _toast.W = Math.Clamp(MeasureToastWidth(), 300, Math.Max(320, S.ExpandedWidth - 60));
            var toastGrid = (Grid)_toast.El;
            toastGrid.Measure(new Size(_toast.W, double.PositiveInfinity));
            _toast.H = Math.Max(72, toastGrid.DesiredSize.Height);
            _toastTimer.Interval = TimeSpan.FromSeconds(seconds);
            _toastTimer.Stop(); _toastTimer.Start();
            SetMode(IslandMode.Toast);
            // a banner arrives with a soft ring of light through the glass
            if (AppSettings.Current.InteractiveGlass && middle == null && _shape != null)
                _shape.Ripple(new System.Numerics.Vector2((float)(_pillRect.Width / 2 * _dpi), (float)(_pillRect.Height / 2 * _dpi)));
        }

        private double MeasureToastWidth()
        {
            var el = (Grid)_toast.El;
            el.Width = double.NaN; el.Height = double.NaN;
            _toastTitle.MaxWidth = 380; _toastSub.MaxWidth = 380;
            el.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return el.DesiredSize.Width + 8;
        }

        // ------------------------------------------------------------------ events
        private void OnTrackChanged()
        {
            var m = MediaService.Instance.Current;
            if (!S.MediaActivity || !m.HasSession || !m.IsPlaying) return;
            var art = new Border { Width = 50, Height = 50, CornerRadius = new CornerRadius(12), ClipToBounds = true, Background = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)) };
            art.Clip = new RectangleGeometry(new Rect(0, 0, 50, 50), 12, 12);
            if (m.Art != null) art.Child = new Image { Source = m.Art, Stretch = Stretch.UniformToFill };
            else art.Child = Glyph("", 22, Colors.White);
            var eq = new Equalizer { Width = 22, Height = 18, Playing = true, Color = ArtColor(m.Art) };
            ShowToast(art, m.Title, m.Artist, eq, 3.4);
        }

        private void OnPowerChanged(bool plugged)
        {
            if (!S.ChargingActivity) return;
            var s = SystemMonitor.Instance.Snapshot;
            var green = Color.FromRgb(0x30, 0xD1, 0x58);
            var left = Glyph(plugged ? "" : BatteryGlyph(s), 30, plugged ? green : Colors.White);
            var right = Text(s.Battery >= 0 ? s.Battery + "%" : "", 22, FontWeights.SemiBold, plugged ? green : Colors.White);
            ShowToast(left, plugged ? L.T("charging") : L.T("onBattery"), DateTime.Now.ToString("h:mm"), right, 3);
        }

        private double _lastClaudeFraction = -1;
        private void OnClaudeUpdated()
        {
            if (App.ToastTarget != this) { RefreshData(); _lastClaudeFraction = ClaudeUsageService.Instance.Snapshot.HasWeekly ? ClaudeUsageService.Instance.Snapshot.WeeklyFraction : -1; return; }
            RefreshData();
            var c = ClaudeUsageService.Instance.Snapshot;
            if (!c.HasWeekly) { _lastClaudeFraction = -1; return; }
            double f = c.WeeklyFraction;
            double th = S.ClaudeAlertPercent / 100.0;
            if (S.ClaudeAlerts && _lastClaudeFraction >= 0 && _lastClaudeFraction < th && f >= th)
            {
                var ring = new Ring { Width = 40, Height = 40, Thickness = 5, Color = Theme.UsageColor(f), CenterText = $"{f * 100:0}", CenterFontSize = 12 };
                ring.Value = f;
                string sub = c.WeeklyReset.HasValue ? $"{L.T("resetsIn")} {Countdown(c.WeeklyReset.Value)}" : L.T("weekly");
                ShowToast(ring, L.T("claudeNear"), sub, ClaudeMark(22), 5);
            }
            _lastClaudeFraction = f;
        }

        private void RefreshData()
        {
            RebuildIndicators();
            UpdateIndicator(_leftInd);
            UpdateIndicator(_rightInd);
            var m = MediaService.Instance.Current;
            if (_actArt.Source != m.Art) { _actArt.Source = m.Art; _actEq.Color = ArtColor(m.Art); }
            _actEq.Playing = m.IsPlaying;
            UpdateActivityContent();
            if (_mode is IslandMode.Compact or IslandMode.Activity)
            {
                var idle = ResolveIdleMode();
                if (idle != _mode) SetMode(idle);
            }
            if (_mode == IslandMode.Expanded) _panel.Refresh();
        }

        private void ShowMenu()
        {
            var m = Theme.Menu();
            if (Services.UpdateService.Instance.Available)
            {
                m.Items.Add(Theme.MenuItem(string.Format(L.T("updateMenu"), Services.UpdateService.Format(Services.UpdateService.Instance.Latest)), Services.UpdateService.Instance.OpenReleasePage, "\uE896"));
                m.Items.Add(new Separator());
            }
            AddTimerItems(m);
            m.Items.Add(new Separator());
            m.Items.Add(Theme.MenuItem(L.T("islandSettings"), () => App.OpenSettings("island"), ""));
            m.Items.Add(Theme.MenuItem(L.T("hideIsland"), () => { _userHidden = true; if (_mode == IslandMode.Expanded) SetMode(IslandMode.Compact); Hide(); _glass?.Hide(); }, ""));
            m.Items.Add(new Separator());
            m.Items.Add(Theme.MenuItem(L.T("quit"), () => Application.Current.Shutdown(), ""));
            m.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            _menuOpen = true;
            m.Closed += (s, e) => _menuOpen = false;
            m.IsOpen = true;
        }

        public void ShowAgain()
        {
            _userHidden = false;
            OnSettingsChanged();
        }

        protected override void OnClosed(EventArgs e)
        {
            FastWindow.Forget(_hwnd);
            FrameClock.Tick -= OnFrame;
            _glass?.Dispose();
            base.OnClosed(e);
        }

        // ------------------------------------------------------------------ helpers
        internal static System.Globalization.CultureInfo Culture
        {
            get
            {
                if (!L.Arabic) return System.Globalization.CultureInfo.CurrentCulture;
                var c = new System.Globalization.CultureInfo("ar-SA");
                c.DateTimeFormat.Calendar = new System.Globalization.GregorianCalendar();
                return c;
            }
        }

        internal static TextBlock Text(string s, double size, FontWeight weight, Color color, Thickness? margin = null) => new()
        {
            Text = s, FontSize = size, FontWeight = weight, Foreground = new SolidColorBrush(color),
            VerticalAlignment = VerticalAlignment.Center, Margin = margin ?? new Thickness(0), FontFamily = Theme.DisplayFont
        };

        internal static TextBlock Glyph(string g, double size, Color color) => new()
        {
            Text = g, FontFamily = Theme.Icons, FontSize = size, Foreground = new SolidColorBrush(color), VerticalAlignment = VerticalAlignment.Center
        };

        /// <summary>Claude's sunburst mark drawn as vector rays.</summary>
        internal static FrameworkElement ClaudeMarkWhite(double size) => ClaudeMark(size, Colors.White);

        internal static FrameworkElement ClaudeMark(double size, Color? color = null)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                for (int i = 0; i < 12; i++)
                {
                    double a = i * Math.PI / 6 + (i % 2) * 0.12;
                    double len = i % 3 == 0 ? 48 : 40;
                    ctx.BeginFigure(new Point(50 + Math.Cos(a) * 9, 50 + Math.Sin(a) * 9), false, false);
                    ctx.LineTo(new Point(50 + Math.Cos(a) * len, 50 + Math.Sin(a) * len), true, false);
                }
            }
            g.Freeze();
            var path = new System.Windows.Shapes.Path
            {
                Data = g, Stroke = new SolidColorBrush(color ?? Theme.ClaudeOrange), StrokeThickness = 9,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Width = 100, Height = 100
            };
            return new Viewbox { Width = size, Height = size, Child = new Canvas { Width = 100, Height = 100, Children = { path } } };
        }

        internal static string Countdown(DateTime t)
        {
            var d = t - DateTime.Now;
            if (d < TimeSpan.Zero) d = TimeSpan.Zero;
            if (d.TotalDays >= 1) return L.Arabic ? $"{(int)d.TotalDays}ي {d.Hours}س" : $"{(int)d.TotalDays}d {d.Hours}h";
            if (d.TotalHours >= 1) return L.Arabic ? $"{(int)d.TotalHours}س {d.Minutes}د" : $"{(int)d.TotalHours}h {d.Minutes}m";
            return L.Arabic ? $"{d.Minutes}د" : $"{d.Minutes}m";
        }

        // only the current artwork is remembered (keeping every track's bitmap would leak)
        private static ImageSource _artColorKey;
        private static Color _artColorValue;

        /// <summary>Vibrant average colour of the album art (used to tint the equalizer, like iOS).</summary>
        internal static Color ArtColor(ImageSource art)
        {
            if (art is not BitmapSource bmp) return Colors.White;
            if (ReferenceEquals(art, _artColorKey)) return _artColorValue;
            try
            {
                var small = new TransformedBitmap(new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0), new ScaleTransform(16.0 / bmp.PixelWidth, 16.0 / bmp.PixelHeight));
                int w = small.PixelWidth, h = small.PixelHeight;
                var px = new byte[w * h * 4];
                small.CopyPixels(px, w * 4, 0);
                double r = 0, g = 0, b = 0, wsum = 0;
                for (int i = 0; i < px.Length; i += 4)
                {
                    double pr = px[i + 2], pg = px[i + 1], pb = px[i];
                    double max = Math.Max(pr, Math.Max(pg, pb)), min = Math.Min(pr, Math.Min(pg, pb));
                    double sat = max <= 0 ? 0 : (max - min) / max;
                    double wt = 0.05 + sat * sat * (max / 255.0);
                    r += pr * wt; g += pg * wt; b += pb * wt; wsum += wt;
                }
                var col = Color.FromRgb((byte)(r / wsum), (byte)(g / wsum), (byte)(b / wsum));
                // lift brightness so it reads on black
                double lum = (0.299 * col.R + 0.587 * col.G + 0.114 * col.B) / 255;
                if (lum < 0.55) col = Theme.Lerp(col, Colors.White, (0.55 - lum) * 1.2);
                _artColorKey = art; _artColorValue = col;
                return col;
            }
            catch { return Colors.White; }
        }
    }
}
