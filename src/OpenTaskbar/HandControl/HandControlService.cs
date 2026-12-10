using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTaskbar.Core;
using OpenTaskbar.Interop;

namespace OpenTaskbar.HandControl
{
    /// <summary>
    /// Hand control on / off (Control Center tile, Ctrl+Alt+H). Never starts by itself: the camera
    /// is only used while it is on, and Windows' camera privacy indicator (and the island's green dot)
    /// show it. A small ring follows the pointer so you can see what the hand is doing.
    /// </summary>
    public static class HandControlService
    {
        public static bool On { get; private set; }
        public static event Action Changed;

        private static HandTracker _tracker;
        private static HandMouse _mouse;
        private static TargetFinder _targets;
        private static Stopwatch _clock;
        private static HandIndicator _indicator;
        private static bool _starting, _lightTipShown;

        public static async void Toggle()
        {
            if (On) Stop();
            else await StartAsync();
        }

        public static async Task StartAsync()
        {
            if (On || _starting) return;
            _starting = true;
            var ui = Application.Current.Dispatcher;
            _targets = new TargetFinder();
            _mouse = new HandMouse { Targets = _targets };
            _indicator ??= new HandIndicator();   // (created here, on the UI thread, before any camera frame arrives)
            var ind = _indicator;
            _mouse.Glided += (x, y) => ind?.Follow(x, y);   // glide thread: move the ring along with the pointer
            _clock = Stopwatch.StartNew();
            _indicator ??= new HandIndicator();
            _mouse.Moved += (x, y, s, p) => ui.BeginInvoke(new Action(() => { if (On) _indicator.Show(x, y, s, p); }), DispatcherPriority.Render);
            _tracker = new HandTracker();
            string failure = null;
            _tracker.Failed += reason => failure = reason;
            var mouse = _mouse;
            _tracker.Updated += h => mouse.Update(h, _clock.Elapsed.TotalSeconds);   // camera thread
            Toast("", L.T("hand.starting"), L.T("hand.startingSub"), 3);
            bool ok = await _tracker.StartAsync();
            _starting = false;
            if (!ok)
            {
                Cleanup();
                Fail(failure ?? "camera");
                return;
            }
            On = true;
            Changed?.Invoke();
            // a few seconds in: if the room is too dark the camera drops its frame rate and tracking gets
            // jittery — say so once per session
            var tracker = _tracker;
            var check = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
            check.Tick += (s, e) =>
            {
                check.Stop();
                if (!On || tracker != _tracker || _lightTipShown) return;
                bool dim = tracker.Brightness >= 0 && tracker.Brightness < 70, slow = tracker.FrameRate > 0 && tracker.FrameRate < 20;
                if (!dim && !slow) return;
                _lightTipShown = true;
                Toast("", L.T("hand.dim"), string.Format(L.T("hand.dimSub"), Math.Round(tracker.FrameRate)), 7);
            };
            check.Start();
            Toast("", L.T("hand.on"), L.T("hand.onSub"), 5);
        }

        public static void Stop()
        {
            if (!On) return;
            Cleanup();
            On = false;
            Changed?.Invoke();
            Toast("", L.T("hand.off"), null, 2.2);
        }

        private static void Cleanup()
        {
            try { _tracker?.Dispose(); } catch { }
            _tracker = null;
            _mouse?.Lost();
            _mouse?.Dispose();
            _mouse = null;
            _targets?.Dispose();
            _targets = null;
            _indicator?.Hide();
        }

        private static void Fail(string reason)
        {
            switch (reason)
            {
                case "denied":
                    Toast("", L.T("hand.denied"), L.T("hand.deniedSub"), 7, () => Run("ms-settings:privacy-webcam"));
                    break;
                case "nocamera":
                    Toast("", L.T("hand.noCamera"), null, 5);
                    break;
                case "model":
                    Toast("", L.T("hand.failed"), L.T("hand.modelSub"), 5);
                    break;
                default:
                    Toast("", L.T("hand.failed"), L.T("hand.cameraSub"), 6);
                    break;
            }
        }

        private static void Run(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
        }

        private static void Toast(string glyph, string title, string sub, double seconds, Action click = null)
        {
            var icon = new TextBlock { Text = glyph, FontFamily = Theme.Icons, FontSize = 22, Foreground = new SolidColorBrush(Theme.Accent), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            App.ToastTarget?.ShowToast(icon, title, sub, null, seconds, click);
        }
    }

    /// <summary>
    /// A small click-through ring at the pointer: hollow while pointing, filling while a click is
    /// being made, accent-coloured while dragging, grey when paused (fist).
    /// </summary>
    internal sealed class HandIndicator : Window
    {
        private const double Size = 34;
        private readonly System.Windows.Shapes.Ellipse _ring, _dot;
        private IntPtr _hwnd;
        private HandState _state = HandState.None;

        public HandIndicator()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            Width = Height = Size;
            Title = "OpenTaskbar Hand";
            _ring = new System.Windows.Shapes.Ellipse { Width = 28, Height = 28, StrokeThickness = 2.4, Stroke = Brushes.White, Fill = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)) };
            _dot = new System.Windows.Shapes.Ellipse { Width = 0, Height = 0, Fill = new SolidColorBrush(Theme.Accent) };
            _ring.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 6, ShadowDepth = 0, Opacity = 0.6 };
            Content = new Grid { Children = { _ring, _dot } };
            SourceInitialized += (s, e) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                Native.SetToolWindow(_hwnd, noActivate: true);
                long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64() | Native.WS_EX_TRANSPARENT;
                Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));   // clicks pass straight through
            };
        }

        private volatile int _sizePx = 34;

        /// <summary>Moves the ring from any thread without waiting for the UI (asynchronous window move).</summary>
        public void Follow(double x, double y)
        {
            var h = _hwnd;
            if (h == IntPtr.Zero || _state == HandState.None) return;
            int sz = _sizePx;
            Native.SetWindowPos(h, Native.HWND_TOPMOST, (int)Math.Round(x) - sz / 2, (int)Math.Round(y) - sz / 2, sz, sz, Native.SWP_NOACTIVATE | 0x4000 /*SWP_ASYNCWINDOWPOS*/);
        }

        public void Show(double x, double y, HandState state, double progress)
        {
            if (state == HandState.None) { Hide(); return; }
            if (!IsVisible) Show();
            if (state != _state)
            {
                _state = state;
                var accent = Theme.Accent;
                _ring.Stroke = state switch
                {
                    HandState.Paused => new SolidColorBrush(Color.FromArgb(0xA0, 0x9A, 0x9A, 0xA0)),
                    HandState.Warning => new SolidColorBrush(Color.FromRgb(0xFF, 0x9F, 0x0A)),   // edge of the view / weak tracking
                    HandState.Dragging or HandState.Scrolling => new SolidColorBrush(accent),
                    _ => Brushes.White
                };
                _dot.Fill = state == HandState.Scrolling ? Brushes.White : new SolidColorBrush(accent);
            }
            // the dot grows as the fingers close in on a click, so you see it coming
            double d = state switch
            {
                HandState.Paused or HandState.Warning => 0,
                HandState.Pressing => 16,
                HandState.Dragging => 20,
                HandState.Scrolling => 10,
                _ => progress < 0.15 ? 0 : 4 + 10 * progress
            };
            if (Math.Abs(_dot.Width - d) > 0.5) _dot.Width = _dot.Height = d;
            int px = (int)Math.Round(x), py = (int)Math.Round(y);
            double dpi = Native.ScaleAt(px, py);
            int sz = (int)Math.Round(Size * dpi);
            _sizePx = sz;
            if (state is HandState.Pointing or HandState.Dragging or HandState.Warning) return;   // position comes from Follow (60+ fps)
            if (_hwnd != IntPtr.Zero)
                Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, px - sz / 2, py - sz / 2, sz, sz, Native.SWP_NOACTIVATE);
        }
    }
}
