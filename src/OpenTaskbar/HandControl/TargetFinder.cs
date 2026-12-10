using System;
using System.Threading;
using System.Windows;
using System.Windows.Automation;

namespace OpenTaskbar.HandControl
{
    /// <summary>
    /// Finds the clickable thing (button, link, menu item, tab, list item…) under or right next to the
    /// pointer through UI Automation, so hand control can make targets "sticky" and pull the pointer
    /// onto them (a target-aware cursor, like the bubble cursor). UI Automation calls go to other
    /// processes and can be slow, so they run on their own thread ~15 times a second; the latest
    /// answer is read without waiting.
    /// </summary>
    internal sealed class TargetFinder : IDisposable
    {
        private const double Probe = 16;          // px around the pointer searched for a near miss
        private static readonly int OwnPid = Environment.ProcessId;

        private readonly Thread _thread;
        private volatile bool _run = true;
        private double _qx, _qy;
        private volatile bool _active;
        private readonly object _gate = new();
        private Rect? _current;

        /// <summary>Screen rectangle (physical px) of the target under / nearest the pointer, or null.</summary>
        public Rect? Current { get { lock (_gate) return _current; } }

        public TargetFinder()
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "OpenTaskbar.TargetFinder", Priority = ThreadPriority.BelowNormal };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }

        /// <summary>Where the pointer is now; <paramref name="active"/> = moving slowly enough that aiming help matters.</summary>
        public void Query(double x, double y, bool active)
        {
            lock (_gate) { _qx = x; _qy = y; }
            _active = active;
        }

        private void Loop()
        {
            while (_run)
            {
                try
                {
                if (!_active) { Set(null); Thread.Sleep(80); continue; }
                double x, y;
                lock (_gate) { x = _qx; y = _qy; }
                Rect? found = null;
                try { found = Find(x, y); } catch { }
                Set(found);
                Thread.Sleep(66);
                }
                catch (Exception ex) { App.Log(ex); Thread.Sleep(200); }   // never let this thread take the app down
            }
        }

        private void Set(Rect? r) { lock (_gate) _current = r; }

        /// <summary>Target under the pointer; otherwise the nearest one a few pixels away (near misses).</summary>
        public static Rect? Find(double x, double y)
        {
            var r = TargetAt(x, y);
            if (r != null) return r;
            Rect? best = null; double bestD = double.MaxValue;
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4;
                var c = TargetAt(x + Math.Cos(a) * Probe, y + Math.Sin(a) * Probe);
                if (c is not Rect rc) continue;
                double d = Distance(rc, x, y);
                if (d < bestD) { bestD = d; best = rc; }
            }
            return best;
        }

        private static Rect? TargetAt(double x, double y)
        {
            AutomationElement e;
            try { e = AutomationElement.FromPoint(new Point(x, y)); } catch { return null; }
            // the hit is often a text / image inside the button: look at a few parents
            var walker = TreeWalker.ControlViewWalker;
            for (int depth = 0; e != null && depth < 4; depth++)
            {
                try
                {
                    var info = e.Current;
                    if (info.ProcessId == OwnPid) return null;        // our own bars / ring
                    if (Clickable(info.ControlType) && info.IsEnabled && !info.IsOffscreen)
                    {
                        var b = info.BoundingRectangle;
                        // a whole panel or list is not "a target" — only things the size of a control
                        if (b.IsEmpty || b.Width < 4 || b.Height < 4 || b.Width > 520 || b.Height > 160) return null;
                        return b;
                    }
                    e = walker.GetParent(e);
                }
                catch { return null; }
            }
            return null;
        }

        private static bool Clickable(ControlType t) =>
            t == ControlType.Button || t == ControlType.Hyperlink || t == ControlType.MenuItem || t == ControlType.TabItem ||
            t == ControlType.ListItem || t == ControlType.TreeItem || t == ControlType.CheckBox || t == ControlType.RadioButton ||
            t == ControlType.SplitButton || t == ControlType.ComboBox || t == ControlType.DataItem;

        /// <summary>Distance from a point to a rectangle (0 inside).</summary>
        public static double Distance(Rect r, double x, double y)
        {
            double dx = Math.Max(Math.Max(r.Left - x, 0), x - r.Right);
            double dy = Math.Max(Math.Max(r.Top - y, 0), y - r.Bottom);
            return Math.Sqrt(dx * dx + dy * dy);
        }

        public void Dispose() { _run = false; }
    }
}
