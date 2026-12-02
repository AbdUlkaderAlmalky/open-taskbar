using System.Linq;
using OpenTaskbar.Interop;

namespace OpenTaskbar.Core
{
    /// <summary>
    /// Identifies one display by its device name (stable across resolution / arrangement changes)
    /// and resolves its current bounds on demand.
    /// </summary>
    public sealed class ScreenRef
    {
        public string Device { get; }
        public bool Primary { get; private set; }
        private Native.MONITORINFO _info;

        internal ScreenRef(string device, Native.MONITORINFO info, bool primary)
        {
            Device = device; _info = info; Primary = primary;
        }

        /// <summary>Current monitor info (refreshed); falls back to the last known one if it vanished.</summary>
        internal Native.MONITORINFO Info
        {
            get
            {
                var s = Native.Screens().FirstOrDefault(x => x.device == Device);
                if (s.device != null) { _info = s.info; Primary = s.primary; }
                return _info;
            }
        }

        public bool Contains(int x, int y)
        {
            var r = _info.rcMonitor;
            return x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;
        }
    }
}
