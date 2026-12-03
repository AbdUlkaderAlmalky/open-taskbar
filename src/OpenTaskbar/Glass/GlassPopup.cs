using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using OpenTaskbar.Core;
using OpenTaskbar.Interop;

namespace OpenTaskbar.Glass
{
    /// <summary>
    /// A floating glass panel that springs open from an anchor point (above a dock icon).
    /// Unlike the dock/island it is a regular (non-layered) window with a transparent extended
    /// frame — required for live DWM window thumbnails — and the blur comes from a GlassSurface below.
    /// </summary>
    public class GlassPopup : Window
    {
        protected const double GlassPad = 44;          // room around the panel for the shadow
        protected readonly Grid Body = new();
        private readonly ScaleTransform _scale = new(1, 1);
        private readonly Spring _open = new Spring(0).Configure(0.36, 0.78);
        private GlassSurface _glass;
        private GlassShape _shape;
        protected double Dpi = 1;
        protected IntPtr Hwnd;
        private int _x, _y, _wPx, _hPx;
        private bool _shown;
        public double Radius { get; set; } = 18;
        public bool IsOpen => _shown && _open.Target > 0.5;
        public event Action ClosedFully;

        public GlassPopup()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = false;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Background = Brushes.Transparent;
            FontFamily = Theme.UiFont;
            Foreground = Brushes.White;
            FlowDirection = L.Flow;
            Body.RenderTransform = _scale;
            Content = Body;
            SourceInitialized += (s, e) =>
            {
                Hwnd = new WindowInteropHelper(this).Handle;
                var src = HwndSource.FromHwnd(Hwnd);
                src.CompositionTarget.BackgroundColor = Colors.Transparent;
                src.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
                {
                    if (msg == Native.WM_MOUSEACTIVATE) { handled = true; return new IntPtr(Native.MA_NOACTIVATE); }
                    return IntPtr.Zero;
                });
                var m = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                Native.DwmExtendFrameIntoClientArea(Hwnd, ref m);
                int noRound = 1; Native.DwmSetWindowAttribute(Hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref noRound, 4);
                int noBorder = unchecked((int)0xFFFFFFFE); Native.DwmSetWindowAttribute(Hwnd, 34 /*DWMWA_BORDER_COLOR*/, ref noBorder, 4);
                Native.SetToolWindow(Hwnd, noActivate: true);
            };
            FrameClock.Tick += OnTick;
        }

        /// <summary>Opens the panel (content size in DIPs) above a screen point (physical px).</summary>
        public void ShowAbove(double anchorX, double anchorTop, double width, double height) => Open(anchorX, anchorTop, width, height, below: false);

        /// <summary>Opens the panel (content size in DIPs) below a screen point (physical px), e.g. under the menu bar.</summary>
        public void ShowBelow(double anchorX, double anchorBottom, double width, double height) => Open(anchorX, anchorBottom, width, height, below: true);

        /// <summary>Glass look of the panel; defaults to the dock's.</summary>
        private protected virtual GlassMaterial Material() => GlassSurface.MaterialFrom(AppSettings.Current.Dock.Glass, 30, followTheme: false);

        private void Open(double anchorX, double anchorY, double width, double height, bool below)
        {
            double anchorTop = anchorY;
            var mon = Native.GetMonitor(Native.MonitorFromPoint(new Native.POINT { X = (int)anchorX, Y = (int)anchorTop }, 2));
            if (_glass == null)
            {
                _glass = new GlassSurface();
                _shape = _glass.AddShape();
                new WindowInteropHelper(this).Owner = _glass.Handle;
            }
            if (!_shown)
            {
                Width = width; Height = height;
                Show();
            }
            Dpi = Native.ScaleAt((int)anchorX, below ? (int)anchorY + 2 : (int)anchorTop - 2);
            _wPx = (int)Math.Ceiling(width * Dpi); _hPx = (int)Math.Ceiling(height * Dpi);
            // keep it on screen (if it is wider than the work area, align to the left edge — Math.Clamp would throw)
            double minX = mon.rcWork.Left + 8 * Dpi, maxX = mon.rcWork.Right - _wPx - 8 * Dpi;
            _x = (int)(maxX < minX ? minX : Math.Clamp(anchorX - _wPx / 2.0, minX, maxX));
            _y = below ? (int)(anchorY + 8 * Dpi) : (int)(anchorTop - _hPx - 10 * Dpi);
            Width = _wPx / Dpi; Height = _hPx / Dpi;
            Native.SetWindowPos(Hwnd, Native.HWND_TOPMOST, _x, _y, _wPx, _hPx, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            int pad = (int)(GlassPad * Dpi);
            _glass.SetBounds(_x - pad, _y - pad, _wPx + pad * 2, _hPx + pad * 2, IntPtr.Zero);
            _shape.SetMaterial(Material());
            _glass.Show();
            // anchor the scale at the point the panel grows from
            _scale.CenterX = Math.Clamp(anchorX - _x, 0, _wPx) / Dpi;
            _scale.CenterY = below ? 0 : height;
            if (!_shown) _open.Snap(0);
            _shown = true;
            _open.Target = 1;
            FrameClock.Wake();
        }

        public void BeginClose()
        {
            if (!_shown) return;
            _open.Target = 0;
            FrameClock.Wake();
        }

        /// <summary>Per-frame hook for subclasses (e.g. DWM thumbnails); value = open amount 0..1.</summary>
        protected virtual void OnOpenAmount(double v) { }

        private void OnTick(double dt)
        {
            if (!_shown) return;
            _open.Step(dt);
            double v = Math.Clamp(_open.Value, 0, 1.2);
            double sc = 0.82 + 0.18 * v;
            _scale.ScaleX = _scale.ScaleY = sc;
            Body.Opacity = Math.Clamp(v, 0, 1);
            // glass follows the same transform (in the surface's own pixel space)
            double pad = GlassPad * Dpi;
            double cx = _scale.CenterX * Dpi, cy = _scale.CenterY * Dpi;
            double gx = cx + (0 - cx) * sc, gy = cy + (0 - cy) * sc;
            _shape.SetRect((float)(pad + gx), (float)(pad + gy), (float)(_wPx * sc), (float)(_hPx * sc), (float)(Radius * Dpi * sc));
            _shape.Opacity = (float)Math.Clamp(v, 0, 1);
            OnOpenAmount(Math.Clamp(v, 0, 1));
            if (!_open.IsResting) FrameClock.KeepAlive();
            else if (_open.Target == 0)
            {
                _shown = false;
                Hide();
                _glass.Hide();
                ClosedFully?.Invoke();
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            FrameClock.Tick -= OnTick;
            _glass?.Dispose();
            base.OnClosed(e);
        }

        /// <summary>Screen rectangle of the panel in physical pixels.</summary>
        public Rect ScreenRect => new(_x, _y, _wPx, _hPx);
    }
}
