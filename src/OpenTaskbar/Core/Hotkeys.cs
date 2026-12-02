using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace OpenTaskbar.Core
{
    /// <summary>System-wide keyboard shortcuts (RegisterHotKey).</summary>
    public static class Hotkeys
    {
        public const uint Alt = 0x1, Ctrl = 0x2, Shift = 0x4, Win = 0x8, NoRepeat = 0x4000;
        [DllImport("user32")] private static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32")] private static extern bool UnregisterHotKey(IntPtr h, int id);

        private static HwndSource _wnd;
        private static readonly Dictionary<int, Action> _actions = new();
        private static int _next = 0x5100;

        /// <summary>Registers a shortcut; returns false if another app already owns it.</summary>
        public static bool Register(uint mods, uint vk, Action action)
        {
            if (_wnd == null)
            {
                _wnd = new HwndSource(new HwndSourceParameters("OpenTaskbar.Hotkeys") { Width = 0, Height = 0, WindowStyle = 0 });
                _wnd.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
                {
                    if (msg == 0x0312 /*WM_HOTKEY*/ && _actions.TryGetValue(w.ToInt32(), out var a)) { handled = true; a(); }
                    return IntPtr.Zero;
                });
            }
            int id = _next++;
            if (!RegisterHotKey(_wnd.Handle, id, mods | NoRepeat, vk)) return false;
            _actions[id] = action;
            return true;
        }

        public static void UnregisterAll()
        {
            if (_wnd == null) return;
            foreach (var id in _actions.Keys) UnregisterHotKey(_wnd.Handle, id);
            _actions.Clear();
        }
    }
}
