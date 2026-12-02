using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using OpenTaskbar.Core;
using OpenTaskbar.Dock;
using OpenTaskbar.Glass;
using OpenTaskbar.Interop;

namespace OpenTaskbar.MissionControl
{
    /// <summary>
    /// macOS Mission Control: every window on this display flies from where it is into a tidy grid
    /// of live thumbnails over a blurred desktop. Click one to go to it; Esc / empty space to leave.
    /// </summary>
    public sealed class MissionControlWindow : Window
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct THUMBPROPS { public uint dwFlags; public Native.RECT rcDestination, rcSource; public byte opacity; public int fVisible, fSourceClientAreaOnly; }
        [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
        [DllImport("dwmapi")] private static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
        [DllImport("dwmapi")] private static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref THUMBPROPS p);
        [DllImport("dwmapi")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out SIZE size);

        private sealed class Tile
        {
            public AppWindow Window;
            public IntPtr Thumb;
            public Rect From, To;          // physical px, relative to the overlay
            public TextBlock Label;
            public Border Halo;
        }

        private readonly WindowTracker _tracker;
        private readonly ScreenRef _screen;
        private readonly List<Tile> _tiles = new();
        private readonly Canvas _canvas = new() { Background = Brushes.Transparent };
        private readonly Spring _t = new Spring(0).Configure(0.42, 0.86);
        private GlassSurface _glass;
        private GlassShape _bg;
        private IntPtr _hwnd, _previous;
        private Native.MONITORINFO _mon;
        private double _dpi = 1;
        private bool _closing;
        private Tile _hover, _chosen;
        public bool IsOpen => IsVisible && !_closing;

        public MissionControlWindow(WindowTracker tracker, ScreenRef screen)
        {
            _tracker = tracker; _screen = screen;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = false;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Background = Brushes.Transparent;
            FontFamily = Theme.UiFont;
            Title = "Mission Control";
            Content = _canvas;
            _canvas.MouseMove += (s, e) => UpdateHover(e.GetPosition(_canvas));
            _canvas.MouseLeftButtonUp += (s, e) => { UpdateHover(e.GetPosition(_canvas)); Leave(_hover); };
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { Leave(null); e.Handled = true; } };
            Deactivated += (s, e) => { if (!_closing) Leave(null); };
            SourceInitialized += (s, e) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                HwndSource.FromHwnd(_hwnd).CompositionTarget.BackgroundColor = Colors.Transparent;
                var m = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                Native.DwmExtendFrameIntoClientArea(_hwnd, ref m);
                int noRound = 1; Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref noRound, 4);
                int noBorder = unchecked((int)0xFFFFFFFE); Native.DwmSetWindowAttribute(_hwnd, 34, ref noBorder, 4);
                Native.SetToolWindow(_hwnd, noActivate: false);
            };
            FrameClock.Tick += OnFrame;
        }

        public void Toggle()
        {
            if (IsOpen) Leave(null); else Open();
        }

        public void Open()
        {
            _previous = Native.GetForegroundWindow();
            _mon = _screen.Info;
            var r = _mon.rcMonitor;
            if (_glass == null)
            {
                _glass = new GlassSurface();
                _bg = _glass.AddShape();
                new WindowInteropHelper(this).Owner = _glass.Handle;
            }
            Show();
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, r.Left, r.Top, r.Width, r.Height, Native.SWP_SHOWWINDOW);
            _dpi = Native.ScaleAt(r.Left + r.Width / 2, r.Top + r.Height / 2);
            _glass.SetBounds(r.Left, r.Top, r.Width, r.Height, IntPtr.Zero);
            _bg.SetMaterial(new GlassMaterial
            {
                Blur = true,
                Tint = Appearance.Light ? Color.FromRgb(0xE8, 0xE8, 0xEC) : Color.FromRgb(0x10, 0x10, 0x14),
                TintOpacity = Appearance.Light ? 0.35 : 0.42, Gloss = 0, Border = 0, Shadow = 0, ShadowRadius = 0
            });
            _bg.SetRect(0, 0, r.Width, r.Height, 0);
            _glass.Show();
            BuildTiles();
            Native.SetForegroundWindow(_hwnd);
            Activate();
            _closing = false; _chosen = null; _hover = null;
            _t.Snap(0); _t.Target = 1;
            FrameClock.Wake();
        }

        private void BuildTiles()
        {
            Clear();
            var r = _mon.rcMonitor;
            var wins = _tracker.Windows.Where(w => !Native.IsIconic(w.Handle) && OnThisScreen(w.Handle)).Take(24).ToList();
            foreach (var w in wins)
            {
                if (DwmRegisterThumbnail(_hwnd, w.Handle, out var thumb) != 0) continue;
                if (Native.DwmGetWindowAttribute(w.Handle, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out Native.RECT wr, Marshal.SizeOf<Native.RECT>()) != 0) Native.GetWindowRect(w.Handle, out wr);
                var tile = new Tile { Window = w, Thumb = thumb, From = new Rect(wr.Left - r.Left, wr.Top - r.Top, Math.Max(1, wr.Width), Math.Max(1, wr.Height)) };
                tile.Label = new TextBlock
                {
                    Text = w.Title, Foreground = Appearance.FgBrush, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
                    TextAlignment = TextAlignment.Center, Opacity = 0, FlowDirection = Theme.DirOf(w.Title),
                    Effect = Appearance.Light ? null : new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 8, ShadowDepth = 0, Opacity = 0.6 }
                };
                tile.Halo = new Border { BorderBrush = new SolidColorBrush(Theme.Accent), BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(10), Opacity = 0, IsHitTestVisible = false };
                _canvas.Children.Add(tile.Halo);
                _canvas.Children.Add(tile.Label);
                _tiles.Add(tile);
            }
            if (_tiles.Count == 0)
            {
                _canvas.Children.Add(new TextBlock
                {
                    Text = L.Arabic ? "لا توجد نوافذ مفتوحة على هذه الشاشة" : "No open windows on this display",
                    Foreground = Appearance.FgBrush, FontSize = 20, Opacity = 0.8
                });
                Canvas.SetLeft(_canvas.Children[^1], r.Width / _dpi / 2 - 160);
                Canvas.SetTop(_canvas.Children[^1], r.Height / _dpi / 2 - 20);
            }
            Layout();
        }

        /// <summary>Opening on a display with a different scale: WPF resizes the window to the "suggested"
        /// rect — put it back over the whole display and re-layout the grid.</summary>
        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            if (!IsVisible) return;
            var r = _mon.rcMonitor;
            _dpi = newDpi.DpiScaleX;
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, r.Left, r.Top, r.Width, r.Height, Native.SWP_NOACTIVATE);
            Layout();
            FrameClock.Wake();
        }

        private bool OnThisScreen(IntPtr h)
        {
            var m = Native.GetMonitor(Native.MonitorFromWindow(h, 2));
            return m.rcMonitor.Left == _mon.rcMonitor.Left && m.rcMonitor.Top == _mon.rcMonitor.Top;
        }

        /// <summary>Grid that keeps each window's aspect ratio and uses the space well.</summary>
        private void Layout()
        {
            int n = _tiles.Count;
            if (n == 0) return;
            var r = _mon.rcMonitor;
            double margin = 70 * _dpi, top = 70 * _dpi, label = 30 * _dpi, gap = 36 * _dpi;
            double aw = r.Width - margin * 2, ah = r.Height - top - margin;
            double screenAspect = aw / ah;
            int cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(n * screenAspect / 1.5)));
            cols = Math.Min(cols, n);
            int rows = (int)Math.Ceiling(n / (double)cols);
            double cw = (aw - gap * (cols - 1)) / cols, ch = (ah - gap * (rows - 1)) / rows - label;
            for (int i = 0; i < n; i++)
            {
                var t = _tiles[i];
                int row = i / cols, col = i % cols;
                int inRow = row == rows - 1 ? n - row * cols : cols;
                double rowW = inRow * cw + (inRow - 1) * gap;
                double x0 = margin + (aw - rowW) / 2 + col * (cw + gap);
                double y0 = top + row * (ch + label + gap);
                double k = Math.Min(cw / t.From.Width, ch / t.From.Height);
                k = Math.Min(k, 1);   // never upscale
                double w = t.From.Width * k, h = t.From.Height * k;
                t.To = new Rect(x0 + (cw - w) / 2, y0 + (ch - h) / 2, w, h);
            }
        }

        private void OnFrame(double dt)
        {
            if (!IsVisible) return;
            _t.Step(dt);
            double v = Math.Clamp(_t.Value, 0, 1.05);
            double fade = Math.Clamp(_t.Value, 0, 1);
            _bg.Opacity = (float)fade;
            foreach (var tile in _tiles)
            {
                // the chosen window grows back to its real place last, like macOS
                double tv = tile == _chosen && _closing ? Math.Clamp(v * 0.9, 0, 1) : v;
                var rc = Lerp(tile.From, tile.To, tv);
                if (tile == _hover && !_closing) rc.Inflate(rc.Width * 0.02, rc.Height * 0.02);
                var p = new THUMBPROPS
                {
                    dwFlags = 0x1 | 0x4 | 0x8 | 0x10,
                    rcDestination = new Native.RECT { Left = (int)rc.Left, Top = (int)rc.Top, Right = (int)rc.Right, Bottom = (int)rc.Bottom },
                    opacity = 255, fVisible = 1, fSourceClientAreaOnly = 0
                };
                DwmUpdateThumbnailProperties(tile.Thumb, ref p);
                tile.Label.Opacity = fade * fade;
                tile.Label.Width = Math.Max(40, tile.To.Width / _dpi);
                Canvas.SetLeft(tile.Label, tile.To.Left / _dpi);
                Canvas.SetTop(tile.Label, tile.To.Bottom / _dpi + 8);
                tile.Halo.Opacity = tile == _hover && !_closing ? fade : 0;
                Canvas.SetLeft(tile.Halo, rc.Left / _dpi - 5); Canvas.SetTop(tile.Halo, rc.Top / _dpi - 5);
                tile.Halo.Width = rc.Width / _dpi + 10; tile.Halo.Height = rc.Height / _dpi + 10;
            }
            if (!_t.IsResting) FrameClock.KeepAlive();
            else if (_closing) Finish();
        }

        private static Rect Lerp(Rect a, Rect b, double t) =>
            new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, Math.Max(1, a.Width + (b.Width - a.Width) * t), Math.Max(1, a.Height + (b.Height - a.Height) * t));

        private void UpdateHover(Point p)
        {
            var px = new Point(p.X * _dpi, p.Y * _dpi);
            var hit = _tiles.LastOrDefault(t => { var r = t.To; r.Inflate(6, 6); return r.Contains(px); });
            if (hit != _hover) { _hover = hit; FrameClock.Wake(); }
        }

        private void Leave(Tile chosen)
        {
            if (_closing || !IsVisible) return;
            _closing = true;
            _chosen = chosen;
            // bring the chosen window forward now, so it is in front when the thumbnails land
            var target = chosen?.Window.Handle ?? _previous;
            if (target != IntPtr.Zero && Native.IsWindow(target)) WindowTracker.Activate(target);
            _t.Target = 0;
            FrameClock.Wake();
        }

        private void Finish()
        {
            _closing = false;
            Hide();
            _glass.Hide();
            Clear();
        }

        private void Clear()
        {
            foreach (var t in _tiles) DwmUnregisterThumbnail(t.Thumb);
            _tiles.Clear();
            _canvas.Children.Clear();
        }

        protected override void OnClosed(EventArgs e)
        {
            Clear();
            FrameClock.Tick -= OnFrame;
            _glass?.Dispose();
            base.OnClosed(e);
        }
    }
}
