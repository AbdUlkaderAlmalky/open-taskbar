using System;
using System.Runtime.InteropServices;

namespace OpenTaskbar.Core
{
    /// <summary>
    /// Keeps the bars above every other app. Topmost windows can still end up underneath: Windows pushes
    /// them down while a full-screen app runs (and doesn't put them back), and other apps make
    /// themselves topmost too. <see cref="IsCovered"/> notices a real app window above ours;
    /// <see cref="Raise"/> puts ours back on top without activating anything.
    /// </summary>
    internal static class ZOrder
    {
        [DllImport("user32")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
        [DllImport("user32")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }

        private const uint GW_HWNDPREV = 3, GW_OWNER = 4;
        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TRANSPARENT = 0x20;
        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_NOOWNERZORDER = 0x200;
        private static readonly uint OwnPid = (uint)Environment.ProcessId;

        /// <summary>
        /// True if our window lost its topmost flag, or an app window (not a menu, tooltip or other
        /// transient popup — those must stay usable) overlaps it from above.
        /// </summary>
        public static bool IsCovered(IntPtr hwnd, RectArea area = default)
        {
            if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd)) return false;
            if ((GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64() & WS_EX_TOPMOST) == 0) return true;
            if (!GetWindowRect(hwnd, out var me)) return false;
            if (!area.IsEmpty) me = new RECT { L = me.L + area.X, T = me.T + area.Y, R = me.L + area.X + area.W, B = me.T + area.Y + area.H };
            int guard = 0;
            for (IntPtr h = GetWindow(hwnd, GW_HWNDPREV); h != IntPtr.Zero && guard++ < 400; h = GetWindow(h, GW_HWNDPREV))
            {
                if (!IsWindowVisible(h) || IsIconic(h)) continue;
                GetWindowThreadProcessId(h, out uint pid);
                if (pid == OwnPid) continue;
                long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
                // transient UI (menus, tooltips, flyouts, overlays) and owned popups are left alone
                if ((ex & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT)) != 0) continue;
                if (GetWindow(h, GW_OWNER) != IntPtr.Zero) continue;
                if (DwmGetWindowAttribute(h, 14 /*DWMWA_CLOAKED*/, out int cloaked, 4) == 0 && cloaked != 0) continue;
                if (!GetWindowRect(h, out var r)) continue;
                if (r.R - r.L < 8 || r.B - r.T < 8) continue;
                if (r.L < me.R && r.R > me.L && r.T < me.B && r.B > me.T) return true;
            }
            return false;
        }

        /// <summary>
        /// Back to the top of the topmost band. The glass layer owns the content window, so raising it
        /// brings the content along (owned windows always stay above their owner).
        /// </summary>
        public static void Raise(IntPtr glass, IntPtr content)
        {
            const uint f = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE;
            if (glass != IntPtr.Zero) SetWindowPos(glass, HWND_TOPMOST, 0, 0, 0, 0, f);
            if (content != IntPtr.Zero) SetWindowPos(content, HWND_TOPMOST, 0, 0, 0, 0, f);
        }
    }

    /// <summary>The part of a window that is actually painted (physical px, relative to its top-left).</summary>
    internal readonly struct RectArea
    {
        public readonly int X, Y, W, H;
        public RectArea(int x, int y, int w, int h) { X = x; Y = y; W = w; H = h; }
        public bool IsEmpty => W <= 0 || H <= 0;
    }
}
