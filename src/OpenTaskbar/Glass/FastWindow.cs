using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using OpenTaskbar.Interop;

namespace OpenTaskbar.Glass
{
    /// <summary>
    /// Helpers for GPU-composited transparent windows.
    ///
    /// WPF "AllowsTransparency" (layered) windows copy their whole surface back from the GPU and
    /// re-upload it on every frame — a full-width dock or a large island at 60 fps costs a lot of CPU
    /// and drops frames. Instead we use a normal window whose frame is extended over the client area
    /// with a transparent clear colour: DWM composites it on the GPU with per-pixel alpha, at no extra
    /// cost per frame. Because transparent pixels of such a window would still catch clicks, a window
    /// region limits the hit-testable (and painted) area to exactly what is visible.
    /// </summary>
    internal static class FastWindow
    {
        [DllImport("gdi32")] private static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
        [DllImport("gdi32")] private static extern int CombineRgn(IntPtr dest, IntPtr a, IntPtr b, int mode);
        [DllImport("gdi32")] private static extern bool DeleteObject(IntPtr h);
        [DllImport("user32")] private static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);

        /// <summary>Call from SourceInitialized of a window created with AllowsTransparency = false.</summary>
        public static void MakeTransparent(IntPtr hwnd)
        {
            HwndSource.FromHwnd(hwnd).CompositionTarget.BackgroundColor = Colors.Transparent;
            var m = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            Native.DwmExtendFrameIntoClientArea(hwnd, ref m);
            int noRound = 1; Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref noRound, 4);
            int noBorder = unchecked((int)0xFFFFFFFE); Native.DwmSetWindowAttribute(hwnd, 34 /*DWMWA_BORDER_COLOR*/, ref noBorder, 4);
            int noBackdrop = 1; Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref noBackdrop, 4);
        }

        private static readonly Dictionary<IntPtr, string> _last = new();

        /// <summary>Call when a window closes (its HWND value may be reused by a new window).</summary>
        public static void Forget(IntPtr hwnd) => _last.Remove(hwnd);

        /// <summary>
        /// Limits the window's clickable/painted area to the given rectangles (physical pixels,
        /// window-relative). Cheap to call every frame: it is a no-op when nothing changed.
        /// </summary>
        public static void SetHitRegion(IntPtr hwnd, IEnumerable<Rect> rects)
        {
            if (hwnd == IntPtr.Zero) return;
            var list = rects.Where(r => !r.IsEmpty && r.Width >= 1 && r.Height >= 1)
                            .Select(r => (l: (int)Math.Floor(r.Left), t: (int)Math.Floor(r.Top), r: (int)Math.Ceiling(r.Right), b: (int)Math.Ceiling(r.Bottom)))
                            .ToList();
            string key = string.Join(";", list.Select(x => $"{x.l},{x.t},{x.r},{x.b}"));
            if (_last.TryGetValue(hwnd, out var prev) && prev == key) return;
            _last[hwnd] = key;
            IntPtr rgn = CreateRectRgn(0, 0, 0, 0);
            foreach (var x in list)
            {
                var part = CreateRectRgn(x.l, x.t, x.r, x.b);
                CombineRgn(rgn, rgn, part, 2 /*RGN_OR*/);
                DeleteObject(part);
            }
            SetWindowRgn(hwnd, rgn, true);   // the system owns the region afterwards
        }
    }
}
