using System;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenTaskbar.Interop
{
    internal static class Native
    {
        public const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
        public const int WS_POPUP = unchecked((int)0x80000000), WS_VISIBLE = 0x10000000, WS_CAPTION = 0x00C00000, WS_CHILD = 0x40000000;
        public const int WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000,
                         WS_EX_NOACTIVATE = 0x08000000, WS_EX_NOREDIRECTIONBITMAP = 0x00200000, WS_EX_APPWINDOW = 0x40000;
        public const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4, SW_SHOW = 5, SW_RESTORE = 9, SW_SHOWNA = 8;
        public const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40, SWP_NOOWNERZORDER = 0x200;
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public const int WM_SYSCOMMAND = 0x112, WM_CLOSE = 0x10, WM_GETICON = 0x7F, WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
        public const int SC_MINIMIZE = 0xF020, SC_RESTORE = 0xF120, SC_CLOSE = 0xF060;
        public const uint LWA_ALPHA = 2;
        public const int DWMWA_CLOAKED = 14, DWMWA_USE_HOSTBACKDROPBRUSH = 17, DWMWA_USE_IMMERSIVE_DARK_MODE = 20,
                         DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWA_SYSTEMBACKDROP_TYPE = 38, DWMWA_EXTENDED_FRAME_BOUNDS = 9;

        public delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WNDCLASSEX
        {
            public int cbSize; public uint style; public WndProc lpfnWndProc; public int cbClsExtra, cbWndExtra;
            public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string lpszMenuName, lpszClassName; public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; public int Width => Right - Left; public int Height => Bottom - Top; }
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct MARGINS { public int Left, Right, Top, Bottom; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

        [StructLayout(LayoutKind.Sequential)]
        public struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage, uEdge; public RECT rc; public IntPtr lParam; }

        [StructLayout(LayoutKind.Sequential)]
        public struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }

        [StructLayout(LayoutKind.Sequential)] public struct FILETIME { public uint Low, High; public ulong Value => ((ulong)High << 32) | Low; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHFILEINFO { public IntPtr hIcon; public int iIcon; public uint dwAttributes; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName; }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT { public int type; public KEYBDINPUT ki; public long pad; }
        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

        [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] public static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
        [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateWindowEx(int exStyle, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32")] public static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32")] public static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        [DllImport("user32")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32")] public static extern bool IsZoomed(IntPtr h);
        [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
        [DllImport("user32", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
        [DllImport("user32", EntryPoint = "GetClassLongPtrW")] public static extern IntPtr GetClassLongPtr(IntPtr h, int i);
        [DllImport("user32")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
        [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32")] public static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32")] public static extern bool BringWindowToTop(IntPtr h);
        [DllImport("user32")] public static extern void SwitchToThisWindow(IntPtr h, bool altTab);
        [DllImport("user32")] public static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32")] public static extern IntPtr GetShellWindow();
        [DllImport("user32")] public static extern IntPtr GetDesktopWindow();
        [DllImport("user32")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32")] public static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32")] public static extern IntPtr SendMessageTimeout(IntPtr h, int msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string name);
        [DllImport("user32", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
        [DllImport("user32")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32")] public static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32")] public static extern IntPtr MonitorFromPoint(POINT p, uint flags);
        [DllImport("user32", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
        [DllImport("user32")] public static extern bool RegisterShellHookWindow(IntPtr h);
        [DllImport("user32")] public static extern bool DeregisterShellHookWindow(IntPtr h);
        [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int RegisterWindowMessage(string s);
        [DllImport("user32")] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("user32")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32")] public static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [DllImport("kernel32")] public static extern uint GetCurrentThreadId();

        [DllImport("shell32")] public static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
        [DllImport("shell32", CharSet = CharSet.Unicode)] public static extern IntPtr SHGetFileInfo(string path, uint attr, ref SHFILEINFO info, uint size, uint flags);

        [DllImport("dwmapi")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
        [DllImport("dwmapi")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
        [DllImport("dwmapi")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT value, int size);
        [DllImport("dwmapi")] public static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS m);

        [DllImport("kernel32")] public static extern IntPtr GetModuleHandle(IntPtr name);
        [DllImport("kernel32")] public static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);
        [DllImport("kernel32")] public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
        [DllImport("kernel32")] public static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);
        [DllImport("kernel32")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);

        [StructLayout(LayoutKind.Sequential)] public struct DispatcherQueueOptions { public int dwSize, threadType, apartmentType; }
        [DllImport("CoreMessaging")] public static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr controller);

        public static string GetText(IntPtr h)
        {
            int n = GetWindowTextLength(h);
            if (n <= 0) return string.Empty;
            var sb = new StringBuilder(n + 1);
            GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string GetClass(IntPtr h)
        {
            var sb = new StringBuilder(256);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string GetProcessPath(uint pid)
        {
            IntPtr hp = OpenProcess(0x1000 /*QUERY_LIMITED_INFORMATION*/, false, pid);
            if (hp == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024); int size = sb.Capacity;
                return QueryFullProcessImageName(hp, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { CloseHandle(hp); }
        }

        public static bool IsCloaked(IntPtr h) => DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int c, 4) == 0 && c != 0;

        public static MONITORINFO GetMonitor(IntPtr monitor)
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfo(monitor, ref mi);
            return mi;
        }

        [DllImport("shcore")] private static extern int GetDpiForMonitor(IntPtr mon, int type, out uint x, out uint y);

        /// <summary>Scale factor of the display containing a point (1.0 = 96 DPI) — valid before a window moves there.</summary>
        public static double ScaleAt(int x, int y)
        {
            try
            {
                var m = MonitorFromPoint(new POINT { X = x, Y = y }, 2);
                if (GetDpiForMonitor(m, 0, out uint dx, out _) == 0 && dx > 0) return dx / 96.0;
            }
            catch { }
            return 1;
        }

        public static MONITORINFO PrimaryMonitor() => GetMonitor(MonitorFromPoint(new POINT(), 1 /*PRIMARY*/));

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct MONITORINFOEX
        {
            public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
        }
        private delegate bool MonitorEnumProc(IntPtr mon, IntPtr hdc, ref RECT rc, IntPtr data);
        [DllImport("user32")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc cb, IntPtr data);
        [DllImport("user32", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfoEx(IntPtr mon, ref MONITORINFOEX mi);

        /// <summary>All connected displays: device name (stable id), bounds/work area, primary flag.</summary>
        public static System.Collections.Generic.List<(string device, MONITORINFO info, bool primary)> Screens()
        {
            var list = new System.Collections.Generic.List<(string, MONITORINFO, bool)>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr hdc, ref RECT rc, IntPtr d) =>
            {
                var ex = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfoEx(m, ref ex))
                    list.Add((ex.szDevice, new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>(), rcMonitor = ex.rcMonitor, rcWork = ex.rcWork, dwFlags = ex.dwFlags }, (ex.dwFlags & 1) != 0));
                return true;
            }, IntPtr.Zero);
            return list;
        }

        public static void SetToolWindow(IntPtr h, bool noActivate, bool clickThrough = false)
        {
            long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
            ex |= WS_EX_TOOLWINDOW;
            ex &= ~WS_EX_APPWINDOW;
            if (noActivate) ex |= WS_EX_NOACTIVATE;
            if (clickThrough) ex |= WS_EX_TRANSPARENT | WS_EX_LAYERED;
            SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(ex));
        }

        public static void SendKeys(params ushort[] vks)
        {
            var inputs = new INPUT[vks.Length * 2];
            for (int i = 0; i < vks.Length; i++) inputs[i] = new INPUT { type = 1, ki = new KEYBDINPUT { wVk = vks[i] } };
            for (int i = 0; i < vks.Length; i++) inputs[vks.Length + i] = new INPUT { type = 1, ki = new KEYBDINPUT { wVk = vks[vks.Length - 1 - i], dwFlags = 2 } };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        }
    }
}
