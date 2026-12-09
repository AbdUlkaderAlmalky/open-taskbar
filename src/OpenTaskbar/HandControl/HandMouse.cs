using System;
using System.Runtime.InteropServices;
using OpenTaskbar.Core;

namespace OpenTaskbar.HandControl
{
    /// <summary>
    /// Turns hand landmarks into the mouse:
    ///  • the index finger moves the pointer (smoothed with a One-Euro filter, mirrored like a selfie);
    ///  • a quick dip of the index finger = left click (two dips in a row = double click);
    ///  • holding the index finger down = press and drag (select, move files…), lifting it releases;
    ///  • with the middle finger raised too, a dip of the middle finger = right click.
    /// The hand only takes over the mouse after the index finger has pointed for a moment, so a hand
    /// resting on the keyboard or mouse in view of the camera does nothing.
    /// While the index finger is going down the pointer holds still, so the click lands where you aimed.
    /// </summary>
    internal sealed class HandMouse
    {
        private const double HoldForDrag = 0.38;     // seconds down before a dip becomes a drag
        private const double Extended = 1.3;         // tip/PIP distance ratio of a clearly pointing finger
        private const double Engage = 0.25;          // seconds of pointing before the hand takes the mouse

        private readonly OneEuro _fx = new(1.1, 0.012), _fy = new(1.1, 0.012);
        private bool _engaged, _indexDown, _middleArmed, _middleDown, _dragging;
        private double _indexDownAt, _pointingSince = -1;
        private double _indexBase = Extended, _middleBase = Extended;   // each finger's own "straight" level
        private double _lastT = -1;
        private double _cursorX, _cursorY;
        private bool _hasCursor;

        /// <summary>Pointer position (screen px) and state, for the on-screen indicator.</summary>
        public event Action<double, double, HandState> Moved;

        /// <summary>Diagnostics: report what would be sent instead of moving / clicking the real mouse.</summary>
        public bool DryRun { get; init; }
        public event Action<string> Injected;

        public void Update(HandFrame h, double t)
        {
            if (h == null) { Lost(); return; }
            double dt = _lastT < 0 ? 0 : Math.Min(0.2, t - _lastT);
            _lastT = t;
            if (h.Distance(0, 9) < 8) return;

            // pointer: between the index knuckle and fingertip — follows the finger, but barely moves
            // when the finger dips to click
            double px = h.X[5] + (h.X[8] - h.X[5]) * 0.35, py = h.Y[5] + (h.Y[8] - h.Y[5]) * 0.35;
            double nx = 1 - px / h.Width, ny = py / h.Height;
            // the comfortable middle of the camera's view covers the whole desktop
            nx = Math.Clamp((nx - 0.2) / 0.6, 0, 1);
            ny = Math.Clamp((ny - 0.14) / 0.56, 0, 1);
            int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
            double sx = _fx.Filter(vx + nx * (vw - 1), t), sy = _fy.Filter(vy + ny * (vh - 1), t);

            // how straight each finger is: fingertip vs middle joint distance from the wrist
            double index = h.Distance(8, 0) / Math.Max(1, h.Distance(6, 0));
            double middle = h.Distance(12, 0) / Math.Max(1, h.Distance(10, 0));
            // learn each finger's straight level (slowly forgets, never below "clearly straight")
            _indexBase = Math.Max(Extended, Math.Max(index, _indexBase - 0.04 * dt));
            _middleBase = Math.Max(Extended, Math.Max(middle, _middleBase - 0.04 * dt));
            double sens = Math.Clamp(AppSettings.Current.HandSensitivity, 0.5, 1.5);
            double downF = 0.82 + 0.06 * (sens - 1), upF = downF + 0.08;

            // the hand only takes over once the index finger points (a hand resting on the mouse or
            // keyboard is ignored)
            bool pointing = index >= Math.Max(Extended, _indexBase * upF);
            if (!_engaged)
            {
                if (pointing) { if (_pointingSince < 0) _pointingSince = t; }
                else _pointingSince = -1;
                if (_pointingSince >= 0 && t - _pointingSince >= Engage) _engaged = true;
                else { Report(sx, sy, HandState.Paused); return; }
            }

            // index: dip = click, hold = drag
            bool indexBent = _indexDown ? index < _indexBase * upF : index < _indexBase * downF;
            if (!_indexDown && indexBent && !_middleDown) { _indexDown = true; _indexDownAt = t; }
            else if (_indexDown && !indexBent)
            {
                _indexDown = false;
                if (_dragging) { Button(0x0004 /*LEFTUP*/); _dragging = false; }
                else Click(0x0002, 0x0004);
            }
            if (_indexDown && !_dragging && t - _indexDownAt >= HoldForDrag)
            {
                _dragging = true;
                Button(0x0002 /*LEFTDOWN*/);
            }

            // middle: only counts once it is raised; a dip and back = right click
            if (middle >= Math.Max(Extended, _middleBase * upF)) _middleArmed = true;
            bool middleBent = middle < _middleBase * (_middleDown ? upF : downF);
            if (_middleArmed && !_middleDown && middleBent && !_indexDown) _middleDown = true;
            else if (_middleDown && !middleBent)
            {
                _middleDown = false;
                Click(0x0008, 0x0010);   // right down / up
            }
            if (!_middleDown && !middleBent && middle < Extended) _middleArmed = false;   // curled away: disarm

            // the pointer holds still while a click is being decided
            if (!(_indexDown && !_dragging) && !_middleDown) MoveTo(sx, sy);
            Report(_hasCursor ? _cursorX : sx, _hasCursor ? _cursorY : sy,
                _dragging ? HandState.Dragging : _indexDown || _middleDown ? HandState.Pressing : HandState.Pointing);
        }

        private void Report(double x, double y, HandState s) => Moved?.Invoke(x, y, s);

        private void MoveTo(double x, double y)
        {
            _cursorX = x; _cursorY = y; _hasCursor = true;
            if (!DryRun) SetCursorPos((int)Math.Round(x), (int)Math.Round(y));
        }

        /// <summary>Hand left the camera: never leave a button held down.</summary>
        public void Lost()
        {
            if (_dragging) Button(0x0004);
            _dragging = _indexDown = _middleDown = _middleArmed = _engaged = false;
            _pointingSince = -1;
            _lastT = -1;
            _indexBase = _middleBase = Extended;
            _fx.Reset(); _fy.Reset();
            Moved?.Invoke(_cursorX, _cursorY, HandState.None);
        }

        // ------------------------------------------------------------------ input injection
        [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)] private struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public MOUSEINPUT mi; }
        [DllImport("user32")] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("user32")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32")] private static extern int GetSystemMetrics(int i);

        private void Button(uint flag)
        {
            Injected?.Invoke(flag switch { 0x2 => "left-down", 0x4 => "left-up", _ => flag.ToString("x") });
            if (DryRun) return;
            var i = new[] { new INPUT { type = 0, mi = new MOUSEINPUT { dwFlags = flag } } };
            SendInput(1, i, Marshal.SizeOf<INPUT>());
        }

        private void Click(uint downFlag, uint upFlag)
        {
            Injected?.Invoke(downFlag == 0x8 ? "right-click" : "left-click");
            if (DryRun) return;
            var i = new[] { new INPUT { type = 0, mi = new MOUSEINPUT { dwFlags = downFlag } }, new INPUT { type = 0, mi = new MOUSEINPUT { dwFlags = upFlag } } };
            SendInput(2, i, Marshal.SizeOf<INPUT>());
        }
    }
    public enum HandState { None, Pointing, Pressing, Dragging, Paused }

    /// <summary>One-Euro filter: steady when the hand is still, responsive when it moves fast.</summary>
    internal sealed class OneEuro
    {
        private readonly double _minCutoff, _beta;
        private double _x, _dx, _t = -1;

        public OneEuro(double minCutoff, double beta) { _minCutoff = minCutoff; _beta = beta; }

        public void Reset() => _t = -1;

        public double Filter(double x, double t)
        {
            if (_t < 0) { _t = t; _x = x; _dx = 0; return x; }
            double dt = Math.Max(1e-3, t - _t);
            _t = t;
            double dx = (x - _x) / dt;
            _dx += Alpha(1.0, dt) * (dx - _dx);
            double cutoff = _minCutoff + _beta * Math.Abs(_dx);
            _x += Alpha(cutoff, dt) * (x - _x);
            return _x;
        }

        private static double Alpha(double cutoff, double dt)
        {
            double tau = 1.0 / (2 * Math.PI * cutoff);
            return 1.0 / (1.0 + tau / dt);
        }
    }
}
