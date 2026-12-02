using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using OpenTaskbar.Interop;

namespace OpenTaskbar.Core
{
    /// <summary>
    /// Hides / auto-hides the native Windows taskbar while the glass dock is active and always
    /// restores it on exit — including after a crash (a marker file is checked at next start).
    /// </summary>
    public static class TaskbarController
    {
        private const uint ABM_GETSTATE = 4, ABM_SETSTATE = 10;
        private const int ABS_AUTOHIDE = 1, ABS_ALWAYSONTOP = 2;
        private static string MarkerFile => Path.Combine(AppSettings.Folder, "taskbar.state");
        private static NativeTaskbarMode _applied = NativeTaskbarMode.Keep;
        private static DispatcherTimer _enforce;

        /// <summary>
        /// Explorer's own taskbar. Our tray host also registers a "Shell_TrayWnd" window, so pick
        /// the one that does not belong to this process.
        /// </summary>
        private static IntPtr Primary
        {
            get
            {
                uint self = (uint)Environment.ProcessId;
                IntPtr h = IntPtr.Zero;
                while ((h = Native.FindWindowEx(IntPtr.Zero, h, "Shell_TrayWnd", null)) != IntPtr.Zero)
                {
                    Native.GetWindowThreadProcessId(h, out uint pid);
                    if (pid != self) return h;
                }
                return IntPtr.Zero;
            }
        }

        private static IEnumerable<IntPtr> AllTaskbars()
        {
            var p = Primary;
            if (p != IntPtr.Zero) yield return p;
            IntPtr h = IntPtr.Zero;
            while ((h = Native.FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) yield return h;
        }

        private static int GetState()
        {
            var d = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), hWnd = Primary };
            return Native.SHAppBarMessage(ABM_GETSTATE, ref d).ToInt32();
        }

        private static void SetState(int state)
        {
            var d = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), hWnd = Primary, lParam = new IntPtr(state) };
            Native.SHAppBarMessage(ABM_SETSTATE, ref d);
        }

        /// <summary>Called at startup: undo anything a previous crashed instance left behind.</summary>
        public static void RecoverFromCrash()
        {
            try
            {
                if (!File.Exists(MarkerFile)) return;
                int original = int.Parse(File.ReadAllText(MarkerFile).Trim());
                SetState(original);
                foreach (var t in AllTaskbars()) Native.ShowWindow(t, Native.SW_SHOWNA);
                File.Delete(MarkerFile);
            }
            catch { }
        }

        public static void Apply(NativeTaskbarMode mode)
        {
            if (!AppSettings.Current.Dock.Enabled) mode = NativeTaskbarMode.Keep;
            if (mode == _applied) { if (mode == NativeTaskbarMode.Hide) HideAll(); return; }
            Restore();
            if (mode == NativeTaskbarMode.Keep) return;
            try
            {
                Directory.CreateDirectory(AppSettings.Folder);
                File.WriteAllText(MarkerFile, GetState().ToString());
            }
            catch { }
            SetState(ABS_AUTOHIDE);
            if (mode == NativeTaskbarMode.Hide)
            {
                HideAll();
                _enforce ??= new DispatcherTimer(TimeSpan.FromMilliseconds(700), DispatcherPriority.Background, (s, e) => HideAll(), Dispatcher.CurrentDispatcher);
                _enforce.Start();
            }
            _applied = mode;
        }

        private static void HideAll()
        {
            foreach (var t in AllTaskbars())
                if (Native.IsWindowVisible(t)) Native.ShowWindow(t, Native.SW_HIDE);
        }

        public static void Restore()
        {
            _enforce?.Stop();
            if (_applied == NativeTaskbarMode.Keep && !File.Exists(MarkerFile)) return;
            try
            {
                int original = ABS_ALWAYSONTOP;
                if (File.Exists(MarkerFile)) int.TryParse(File.ReadAllText(MarkerFile).Trim(), out original);
                SetState(original);
                foreach (var t in AllTaskbars()) Native.ShowWindow(t, Native.SW_SHOWNA);
                File.Delete(MarkerFile);
            }
            catch { }
            _applied = NativeTaskbarMode.Keep;
        }
    }
}
