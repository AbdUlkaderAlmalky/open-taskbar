using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Interop;
using System.Windows.Threading;
using OpenTaskbar.Interop;

namespace OpenTaskbar.Dock
{
    public sealed class AppWindow
    {
        public IntPtr Handle;
        public string Title;
        public string ExePath;      // grouping key
        public string Aumid;        // for packaged apps
        public uint Pid;
    }

    /// <summary>
    /// Tracks the user-facing top-level windows (same rules as Alt+Tab / the taskbar) using the
    /// shell hook for instant updates plus a slow safety poll.
    /// </summary>
    public sealed class WindowTracker : IDisposable
    {
        public List<AppWindow> Windows { get; private set; } = new();
        public IntPtr Foreground { get; private set; }
        public event Action Changed;
        public event Action<IntPtr> Flash;            // window requests attention
        public event Action ForegroundChanged;

        private readonly HwndSource _hook;
        private readonly int _shellMsg;
        private readonly DispatcherTimer _poll;
        private readonly uint _ownPid = (uint)Environment.ProcessId;
        private readonly Dictionary<uint, string> _pathCache = new();
        private readonly DispatcherTimer _debounce;

        public WindowTracker()
        {
            var p = new HwndSourceParameters("OpenTaskbar.ShellHook") { Width = 0, Height = 0, WindowStyle = 0, ExtendedWindowStyle = Native.WS_EX_TOOLWINDOW };
            _hook = new HwndSource(p);
            _shellMsg = Native.RegisterWindowMessage("SHELLHOOK");
            _hook.AddHook(WndProc);
            Native.RegisterShellHookWindow(_hook.Handle);

            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            _debounce.Tick += (s, e) => { _debounce.Stop(); Refresh(); };
            _poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _poll.Tick += (s, e) => Refresh();
            _poll.Start();
            Refresh();
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == _shellMsg)
            {
                int code = wParam.ToInt32() & 0x7FFF;
                switch (code)
                {
                    case 4: // HSHELL_WINDOWACTIVATED / RUDEAPPACTIVATED
                        Foreground = Native.GetForegroundWindow();
                        ForegroundChanged?.Invoke();
                        ScheduleRefresh();
                        break;
                    case 6 when (wParam.ToInt32() & 0x8000) != 0: // HSHELL_FLASH
                        Flash?.Invoke(lParam);
                        break;
                    default:
                        ScheduleRefresh();
                        break;
                }
            }
            return IntPtr.Zero;
        }

        private void ScheduleRefresh() { _debounce.Stop(); _debounce.Start(); }

        public void Refresh()
        {
            var list = new List<AppWindow>();
            Native.EnumWindows((h, l) =>
            {
                if (IsAppWindow(h, out uint pid))
                {
                    string path = ResolvePath(h, pid, out string aumid);
                    if (path != null) list.Add(new AppWindow { Handle = h, Title = Native.GetText(h), ExePath = path, Aumid = aumid, Pid = pid });
                }
                return true;
            }, IntPtr.Zero);

            // forget processes that no longer have windows: Windows reuses PIDs, and a stale entry
            // would file a new app's windows under the old app's icon
            var livePids = new HashSet<uint>(list.Select(w => w.Pid));
            foreach (var pid in _pathCache.Keys.Where(p => !livePids.Contains(p)).ToList()) _pathCache.Remove(pid);

            var fg = Native.GetForegroundWindow();
            bool changed = fg != Foreground || list.Count != Windows.Count ||
                           list.Where((w, i) => w.Handle != Windows[i].Handle || w.Title != Windows[i].Title).Any();
            Foreground = fg;
            Windows = list;
            if (changed) Changed?.Invoke();
        }

        private bool IsAppWindow(IntPtr h, out uint pid)
        {
            pid = 0;
            if (!Native.IsWindowVisible(h)) return false;
            long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
            bool appWindow = (ex & Native.WS_EX_APPWINDOW) != 0;
            if ((ex & Native.WS_EX_TOOLWINDOW) != 0 && !appWindow) return false;
            if ((ex & Native.WS_EX_NOACTIVATE) != 0 && !appWindow) return false;
            if (Native.GetWindow(h, 4 /*GW_OWNER*/) != IntPtr.Zero && !appWindow) return false;
            if (Native.GetWindowTextLength(h) == 0) return false;
            if (Native.IsCloaked(h)) return false;
            string cls = Native.GetClass(h);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow") return false;
            Native.GetWindowThreadProcessId(h, out pid);
            return pid != _ownPid;
        }

        private string ResolvePath(IntPtr h, uint pid, out string aumid)
        {
            aumid = null;
            if (!_pathCache.TryGetValue(pid, out var path))
            {
                path = Native.GetProcessPath(pid);
                _pathCache[pid] = path;
                if (_pathCache.Count > 500) _pathCache.Clear();
            }
            if (path == null) return null;
            string file = Path.GetFileName(path);
            if (file.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase) || path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
            {
                aumid = ShellHelper.GetAppUserModelId(h);
                if (!string.IsNullOrEmpty(aumid)) return "shell:AppsFolder\\" + aumid;
            }
            return path;
        }

        // ------------------------------------------------------------------ actions
        public static void Activate(IntPtr h)
        {
            if (Native.IsIconic(h)) Native.PostMessage(h, Native.WM_SYSCOMMAND, new IntPtr(Native.SC_RESTORE), IntPtr.Zero);
            // We just received the click, so the foreground request is normally honoured;
            // if the foreground lock still refuses, a synthetic ALT tap lifts it.
            if (!Native.SetForegroundWindow(h) || Native.GetForegroundWindow() != h)
            {
                // borrow the current foreground thread's input state for a moment (no synthetic ALT:
                // that would open the menu bar of whatever app currently has focus)
                var fg = Native.GetForegroundWindow();
                uint fgThread = Native.GetWindowThreadProcessId(fg, out _);
                uint me = Native.GetCurrentThreadId();
                bool attached = fgThread != 0 && fgThread != me && Native.AttachThreadInput(me, fgThread, true);
                Native.BringWindowToTop(h);
                Native.SetForegroundWindow(h);
                if (attached) Native.AttachThreadInput(me, fgThread, false);
            }
            Native.BringWindowToTop(h);
        }

        public static void Minimize(IntPtr h) => Native.PostMessage(h, Native.WM_SYSCOMMAND, new IntPtr(Native.SC_MINIMIZE), IntPtr.Zero);
        public static void Close(IntPtr h) => Native.PostMessage(h, Native.WM_SYSCOMMAND, new IntPtr(Native.SC_CLOSE), IntPtr.Zero);

        public static void Launch(string path, string args = null)
        {
            try
            {
                if (path.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
                    Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
                else
                    Process.Start(new ProcessStartInfo(path, args ?? "") { UseShellExecute = true, WorkingDirectory = SafeDir(path) });
            }
            catch { }
        }

        private static string SafeDir(string path)
        {
            try { return File.Exists(path) ? Path.GetDirectoryName(path) : ""; } catch { return ""; }
        }

        public void Dispose()
        {
            Native.DeregisterShellHookWindow(_hook.Handle);
            _hook.Dispose();
            _poll.Stop();
        }
    }
}
