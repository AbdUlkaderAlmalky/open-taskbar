using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using OpenTaskbar.Core;

namespace OpenTaskbar.HandControl
{
    public enum HandClickMode { Pinch, Dip }
    /// <summary>Precise: moves like a mouse with acceleration (slow hand = fine steps). Direct: the camera view maps onto the screen.</summary>
    public enum HandPointerMode { Precise, Direct }   // Direct = the pointer follows where the hand is in the camera view
    public enum HandState { None, Pointing, Pressing, Dragging, Scrolling, Paused, Warning }

    /// <summary>
    /// Turns hand landmarks into the mouse. Two triggers drive one state machine:
    ///   primary   (thumb + index pinch, or an index dip)  → tap = click, two taps = double click,
    ///             hold = press and drag
    ///   secondary (thumb + middle pinch, or a dip of the raised middle finger) → tap = right click,
    ///             hold + move up / down = scroll
    /// Pinches are measured in 3-D relative to the hand's size, so they don't depend on how the hand is
    /// turned. When a trigger starts, the pointer jumps back to where it was ~120 ms earlier and holds
    /// still, so the hand's own movement while pinching never moves the click; after a click it stays
    /// put a moment so a second tap makes a real double click.
    /// The hand only takes over once the index finger points (a resting hand does nothing); holding a
    /// fist for a moment pauses it until the index finger points again.
    /// </summary>
    internal sealed class HandMouse : IDisposable
    {
        private const double HoldForDrag = 0.32;      // seconds a trigger is held before it becomes drag / scroll
        private const double Extended = 1.3;          // tip/joint distance ratio of a clearly straight finger
        private const double Engage = 0.25;           // seconds of pointing before the hand takes the mouse
        private const double FistToPause = 0.8;       // seconds of fist to pause
        private const double Rewind = 0.12;           // seconds the pointer jumps back when a trigger starts
        private const double PostClickHold = 0.32;    // pointer stays put after a click (double clicks)

        private readonly OneEuro _fx = new(0.9, 0.008), _fy = new(0.9, 0.008);
        // precise mode: landmark smoothing in camera space (fractions of the view) and the pointer it drives
        private readonly OneEuro _hx = new(1.0, 4.0), _hy = new(1.0, 4.0);
        private double _lastHx, _lastHy, _relT = -1, _tx, _ty;
        private bool _hasTarget;
        // calibration from your own hand and camera: hand size (distance from the camera) and tremor
        private double _palmView = -1;                     // palm length as a fraction of the view width (smoothed)
        private double _noise = 0.0012;                    // frame-to-frame tremor of a still hand (view units)
        private double _rawHx = -1, _rawHy = -1, _anchorHx = -1, _anchorHy = -1;
        /// <summary>The hand is at the edge of the camera view or tracked with low confidence.</summary>
        public bool Unsteady { get; private set; }
        private readonly Queue<(double t, double x, double y)> _trail = new();
        private bool _engaged, _primary, _secondary, _dragging, _scrolling, _secondaryArmed;
        private double _primaryAt, _secondaryAt, _pointingSince = -1, _fistSince = -1, _lockUntil = -1;
        private double _indexBase = Extended, _middleBase = Extended;
        private double _lastT = -1, _lockX, _lockY, _scrollY, _scrollAcc;
        private double _cursorX, _cursorY;
        private bool _hasCursor;

        /// <summary>Pointer (screen px), state and how close the next click is (0..1), for the on-screen ring.</summary>
        public event Action<double, double, HandState, double> Moved;

        /// <summary>Clickable targets near the pointer (aiming help); null = none.</summary>
        public TargetFinder Targets { get; init; }
        private double _speedPx;   // pointer speed on screen (px/s), smoothed
        private double _quickFistStart = -1, _lastQuickFist = -1;
        // "follows the hand" mode: the screen it maps onto and the last pointer position
        private bool _hasMap, _hasAbs;
        private double _mapL, _mapT, _mapW, _mapH, _absX, _absY, _absT;

        /// <summary>Diagnostics: report what would be sent instead of moving / clicking the real mouse.</summary>
        public bool DryRun { get; init; }
        public event Action<string> Injected;

        private static HandClickMode Mode => AppSettings.Current.HandClickMode;

        public void Update(HandFrame h, double t)
        {
            if (h == null) { Lost(); return; }
            double dt = _lastT < 0 ? 0 : Math.Min(0.2, t - _lastT);
            _lastT = t;
            double palm = h.Distance3(0, 9);
            if (palm < 8) return;

            // ---------------------------------------------------------------- pointer target
            // pinch: the centre of the palm — the average of the wrist and four knuckles hardly moves while
            // the fingers pinch, and averaging five points cancels much of the tracking jitter;
            // dip: between knuckle and tip
            double px, py;
            if (Mode == HandClickMode.Pinch)
            {
                px = (h.X[0] + h.X[5] + h.X[9] + h.X[13] + h.X[17]) / 5;
                py = (h.Y[0] + h.Y[5] + h.Y[9] + h.Y[13] + h.Y[17]) / 5;
            }
            else { px = h.X[5] + (h.X[8] - h.X[5]) * 0.35; py = h.Y[5] + (h.Y[8] - h.Y[5]) * 0.35; }
            int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
            // weak tracking (low confidence, or the hand at the edge of the view where it gets cut off):
            // hold the pointer instead of letting it jump
            double ex = px / h.Width, ey = py / h.Height;
            Unsteady = h.Score < 0.7 || ex < 0.05 || ex > 0.95 || ey < 0.05 || ey > 0.95;
            // how close the fingers are to a pinch (0 far … 1 touching) — the pointer slows as a click approaches
            double approach = 0;
            if (Mode == HandClickMode.Pinch)
            {
                double near = Math.Min(h.Distance3(4, 8), h.Distance3(4, 12)) / palm;
                approach = Math.Clamp((0.75 - near) / (0.75 - 0.32), 0, 1);
            }
            double sx, sy, handY;   // handY: the hand's own height on screen scale (scrolling uses it in both modes)

            // ---- the hand's place in the camera view, mirrored like a selfie (0..1), steadied for both modes
            double hx = 1 - px / h.Width, hy = py / h.Height;
            // tremor of a still hand, measured continuously: it sets the smoothing and the dead zone
            if (_rawHx >= 0)
            {
                double jump = Math.Sqrt((hx - _rawHx) * (hx - _rawHx) + (hy - _rawHy) * (hy - _rawHy));
                if (jump < 0.01) _noise = _noise * 0.97 + jump * 0.03;   // only "still" frames count
            }
            _rawHx = hx; _rawHy = hy;
            _hx.MinCutoff = _hy.MinCutoff = Math.Clamp(1.4 - _noise * 350, 0.45, 1.4);   // shakier camera → smoother filter
            hx = _hx.Filter(hx, t); hy = _hy.Filter(hy, t);
            // dead zone: tremor smaller than ~2× the measured noise leaves the pointer exactly where it is
            double radius = Math.Clamp(_noise * 2.0, 0.0004, 0.005);
            if (_anchorHx < 0) { _anchorHx = hx; _anchorHy = hy; }
            double off = Math.Sqrt((hx - _anchorHx) * (hx - _anchorHx) + (hy - _anchorHy) * (hy - _anchorHy));
            if (off > radius) { double k = (off - radius) / off; _anchorHx += (hx - _anchorHx) * k; _anchorHy += (hy - _anchorHy) * k; }
            hx = _anchorHx; hy = _anchorHy;
            var target = Magnet ? Targets?.Current : null;
            bool holdStill = (_primary && !_dragging) || _secondary || Unsteady;   // deciding a click / weak tracking

            if (AppSettings.Current.HandPointerMode == HandPointerMode.Precise)
            {
                // like a mouse: the hand's movement (not its position) moves the pointer, with acceleration —
                // slow movements give fine, precise steps, quick ones cross the screen.
                // The same physical movement gives the same pointer movement whether you sit near or far:
                // measure it in "palms" rather than in camera pixels
                double palmView = palm / h.Width;
                _palmView = _palmView < 0 ? palmView : _palmView * 0.92 + palmView * 0.08;
                double scale = Math.Clamp(0.16 / Math.Max(_palmView, 0.02), 0.7, 1.4);   // 0.16 ≈ palm at arm's length; bounded either way
                if (_relT < 0 || !_hasTarget)
                {
                    if (!_hasTarget) { GetCursorPos(out var c); _tx = c.X; _ty = c.Y; _hasTarget = true; }
                }
                else
                {
                    double ddx = (hx - _lastHx) * scale, ddy = (hy - _lastHy) * scale, step = Math.Max(1e-3, t - _relT);
                    double speed = Math.Sqrt(ddx * ddx + ddy * ddy) / step;     // view widths per second
                    // gentle curve: only clearly fast movements accelerate, and not by much
                    double s = Math.Clamp((speed - 0.12) / (1.6 - 0.12), 0, 1);
                    double gain = 0.35 + (1.8 - 0.35) * s * s * (3 - 2 * s);      // smoothstep: 0.35× … 1.8×
                    gain *= Math.Clamp(AppSettings.Current.HandSpeed, 0.3, 2.5);  // your own speed preference
                    double baseGain = GetSystemMetrics(0) / 0.85;              // 1× = 85 % of the view crosses the main screen
                    gain *= 1 - 0.85 * approach;                                // fingers closing in on a click: slow right down
                    // sticky targets: over a button / link the pointer slows down, so it is easy to stay on it
                    if (target is Rect over && Inside(over, _tx, _ty, 2)) gain *= 0.55;
                    if (!holdStill && _engaged)
                    {
                        double ox = _tx, oy = _ty;
                        _tx = Math.Clamp(_tx + ddx * baseGain * gain, vx, vx + vw - 1);
                        _ty = Math.Clamp(_ty + ddy * baseGain * gain * 1.15, vy, vy + vh - 1);   // arms move less up/down
                        double v = Math.Sqrt((_tx - ox) * (_tx - ox) + (_ty - oy) * (_ty - oy)) / step;
                        _speedPx = _speedPx * 0.7 + v * 0.3;
                        // magnet: moving slowly next to a small target pulls the pointer gently onto it
                        if (target is Rect r && !_dragging && _speedPx < 260 && TargetFinder.Distance(r, _tx, _ty) < 14)
                        {
                            var (gx, gy) = AimPoint(r, _tx, _ty);
                            _tx += (gx - _tx) * 0.14; _ty += (gy - _ty) * 0.14;
                        }
                    }
                }
                _lastHx = hx; _lastHy = hy; _relT = t;
                sx = _tx; sy = _ty;
                handY = vy + hy * (vh - 1) / 0.56;
            }
            else
            {
                // follows the hand: its place in the camera view is the pointer's place on the screen —
                // hand at the top right of the view → pointer at the top right of the screen. The middle of
                // the view (where a hand comfortably moves) covers the whole screen the pointer is on.
                if (!_hasMap)
                {
                    GetCursorPos(out var c);
                    var mon = Interop.Native.GetMonitor(Interop.Native.MonitorFromPoint(new Interop.Native.POINT { X = c.X, Y = c.Y }, 2));
                    _mapL = mon.rcMonitor.Left; _mapT = mon.rcMonitor.Top; _mapW = mon.rcMonitor.Width; _mapH = mon.rcMonitor.Height;
                    _hasMap = true;
                }
                double nx = Math.Clamp((hx - 0.12) / 0.76, 0, 1), ny = Math.Clamp((hy - 0.10) / 0.70, 0, 1);
                double ax = _mapL + nx * (_mapW - 1), ay = _mapT + ny * (_mapH - 1);
                handY = ay;
                if (_hasAbs)
                {
                    if (holdStill) { ax = _absX; ay = _absY; }
                    else if (approach > 0) { ax = _absX + (ax - _absX) * (1 - 0.85 * approach); ay = _absY + (ay - _absY) * (1 - 0.85 * approach); }   // click coming: slow down
                    double v = Math.Sqrt((ax - _absX) * (ax - _absX) + (ay - _absY) * (ay - _absY)) / Math.Max(1e-3, t - _absT);
                    _speedPx = _speedPx * 0.7 + v * 0.3;
                }
                // magnet: moving slowly near a button / link pulls the pointer onto it
                if (target is Rect r && !_dragging && !holdStill && _speedPx < 260 && TargetFinder.Distance(r, ax, ay) < 14)
                {
                    var (gx, gy) = AimPoint(r, ax, ay);
                    ax += (gx - ax) * 0.6; ay += (gy - ay) * 0.6;
                }
                _absX = ax; _absY = ay; _absT = t; _hasAbs = true;
                sx = ax; sy = ay;
            }            // ask for the clickable target here while the pointer moves slowly enough for aiming to matter
            Targets?.Query(_hasCursor ? _cursorX : sx, _hasCursor ? _cursorY : sy, Magnet && _engaged && _speedPx < 900);
            _trail.Enqueue((t, sx, sy));
            while (_trail.Count > 0 && t - _trail.Peek().t > 0.5) _trail.Dequeue();

            // ---------------------------------------------------------------- finger measures
            double index = h.Distance(8, 0) / Math.Max(1, h.Distance(6, 0));
            double middle = h.Distance(12, 0) / Math.Max(1, h.Distance(10, 0));
            _indexBase = Math.Max(Extended, Math.Max(index, _indexBase - 0.04 * dt));
            _middleBase = Math.Max(Extended, Math.Max(middle, _middleBase - 0.04 * dt));
            bool pointing = index >= Extended;

            // a fist held for a moment pauses; pointing again resumes
            bool fist = Curled(h, 8, 5) && Curled(h, 12, 9) && Curled(h, 16, 13) && Curled(h, 20, 17);
            if (fist && !_primary && !_secondary) { if (_fistSince < 0) _fistSince = t; } else _fistSince = -1;
            if (_engaged && _fistSince >= 0 && t - _fistSince >= FistToPause) { Release(); _engaged = false; _pointingSince = -1; }

            // two quick fists (close–open, close–open within ~1 s) = pointer back to the middle of the screen
            if (fist) { if (_quickFistStart < 0) _quickFistStart = t; }
            else if (_quickFistStart >= 0)
            {
                double held = t - _quickFistStart;
                _quickFistStart = -1;
                if (held >= 0.05 && held < 0.6)
                {
                    if (_lastQuickFist >= 0 && t - _lastQuickFist < 1.2) { _lastQuickFist = -1; CenterPointer(); }
                    else _lastQuickFist = t;
                }
            }

            if (!_engaged)
            {
                if (pointing) { if (_pointingSince < 0) _pointingSince = t; } else _pointingSince = -1;
                if (_pointingSince >= 0 && t - _pointingSince >= Engage) _engaged = true;
                else { Report(sx, sy, HandState.Paused, 0); return; }
            }

            // ---------------------------------------------------------------- triggers
            double sens = Math.Clamp(AppSettings.Current.HandSensitivity, 0.5, 1.5);
            bool primaryOn, secondaryOn;
            double progress;
            if (Mode == HandClickMode.Pinch)
            {
                double close = 0.30 * (0.85 + 0.15 * sens), open = close + 0.12;
                double pi = h.Distance3(4, 8) / palm, pm = h.Distance3(4, 12) / palm;
                primaryOn = _primary ? pi < open : pi < close && pm > close * 1.4;                // not a whole-hand close
                secondaryOn = _secondary ? pm < open : pm < close && pi > open && pm < pi * 0.6;  // clearly the middle finger
                progress = Math.Clamp((open + 0.25 - Math.Min(pi, pm)) / (open + 0.25 - close), 0, 1);
            }
            else
            {
                double downF = 0.82 + 0.06 * (sens - 1), upF = downF + 0.08;
                primaryOn = _primary ? index < _indexBase * upF : index < _indexBase * downF;
                if (middle >= Math.Max(Extended, _middleBase * upF)) _secondaryArmed = true;
                else if (!_secondary && middle < Extended && middle >= _middleBase * downF) _secondaryArmed = false;
                secondaryOn = _secondary ? middle < _middleBase * upF : _secondaryArmed && middle < _middleBase * downF && index >= _indexBase * upF;
                progress = Math.Clamp((_indexBase - index) / (_indexBase * (1 - downF)), 0, 1);
            }
            if (!AppSettings.Current.HandRightClick) secondaryOn = false;

            // primary: tap = click, hold = drag
            if (Unsteady && !_primary) primaryOn = false;
            if (Unsteady && !_secondary) secondaryOn = false;
            if (!_primary && primaryOn && !_secondary) { _primary = true; _primaryAt = t; FreezeAtRewind(t); }
            else if (_primary && !primaryOn)
            {
                _primary = false;
                if (_dragging) { Button(0x0004 /*LEFTUP*/); _dragging = false; }
                else { Click(0x0002, 0x0004); _lockUntil = t + PostClickHold; }
            }
            if (_primary && !_dragging && t - _primaryAt >= HoldForDrag) { _dragging = true; Button(0x0002 /*LEFTDOWN*/); }

            // secondary: tap = right click, hold + move = scroll
            if (!_secondary && secondaryOn && !_primary) { _secondary = true; _secondaryAt = t; FreezeAtRewind(t); _scrollY = handY; _scrollAcc = 0; }
            else if (_secondary && !secondaryOn)
            {
                _secondary = false;
                if (_scrolling) _scrolling = false;
                else Click(0x0008, 0x0010);   // right down / up
            }
            if (_secondary && !_scrolling && t - _secondaryAt >= HoldForDrag) { _scrolling = true; _scrollY = handY; }
            if (_scrolling)
            {
                // hand up = scroll up; one wheel notch per ~28 px of hand travel (on screen scale)
                _scrollAcc += (_scrollY - handY) / 28.0 * 120;
                _scrollY = handY;
                int notches = (int)(_scrollAcc / 40) * 40;
                if (notches != 0) { Wheel(notches); _scrollAcc -= notches; }
            }

            // ---------------------------------------------------------------- move
            bool deciding = (_primary && !_dragging) || _secondary;
            if (t < _lockUntil && !_primary && Math.Abs(sx - _lockX) + Math.Abs(sy - _lockY) > 30) _lockUntil = -1;   // clearly moving on
            if (!deciding && t >= _lockUntil) MoveTo(sx, sy);
            var state = _dragging ? HandState.Dragging : _scrolling ? HandState.Scrolling : deciding ? HandState.Pressing : Unsteady ? HandState.Warning : HandState.Pointing;
            Report(_hasCursor ? _cursorX : sx, _hasCursor ? _cursorY : sy, state, deciding ? 1 : progress);
        }

        private static bool Magnet => AppSettings.Current.HandMagnet;

        /// <summary>Puts the pointer in the middle of the screen it is on (and carries on from there).</summary>
        private void CenterPointer()
        {
            Release();
            GetCursorPos(out var c);
            var mon = Interop.Native.GetMonitor(Interop.Native.MonitorFromPoint(new Interop.Native.POINT { X = c.X, Y = c.Y }, 2));
            double cx = mon.rcMonitor.Left + mon.rcMonitor.Width / 2.0, cy = mon.rcMonitor.Top + mon.rcMonitor.Height / 2.0;
            Injected?.Invoke("center");
            MoveTo(cx, cy, snap: true);
            _tx = cx; _ty = cy; _hasTarget = true;
            _trail.Clear();
            _fx.Reset(); _fy.Reset();
            _lockUntil = -1;
        }

        private static bool Inside(Rect r, double x, double y, double margin) =>
            x >= r.Left - margin && x <= r.Right + margin && y >= r.Top - margin && y <= r.Bottom + margin;

        /// <summary>Where to aim on a target: the centre of a small one, else the nearest point a little inside it.</summary>
        private static (double x, double y) AimPoint(Rect r, double x, double y)
        {
            if (r.Width <= 72 && r.Height <= 72) return (r.Left + r.Width / 2, r.Top + r.Height / 2);
            double ix = Math.Min(4, r.Width / 2), iy = Math.Min(4, r.Height / 2);
            return (Math.Clamp(x, r.Left + ix, r.Right - ix), Math.Clamp(y, r.Top + iy, r.Bottom - iy));
        }

        /// <summary>Finger curled into the palm: its tip is no farther from the wrist than its knuckle.</summary>
        private static bool Curled(HandFrame h, int tip, int knuckle) => h.Distance(tip, 0) < h.Distance(knuckle, 0) * 1.05;

        /// <summary>Puts the pointer back where it was just before the trigger started, and holds it there.</summary>
        private void FreezeAtRewind(double t)
        {
            (double t, double x, double y) at = (t, _cursorX, _cursorY);
            foreach (var p in _trail) { if (p.t <= t - Rewind) at = p; else break; }
            // a click that lands just outside a button (a near miss) goes onto it
            if (Magnet && Targets?.Current is Rect r && !Inside(r, at.x, at.y, 0) && TargetFinder.Distance(r, at.x, at.y) <= 10)
            {
                var (gx, gy) = AimPoint(r, at.x, at.y);
                at = (at.t, gx, gy);
            }
            MoveTo(at.x, at.y, snap: true);
            _lockX = _cursorX; _lockY = _cursorY;
            _tx = _cursorX; _ty = _cursorY;   // precise mode carries on from the rewound spot (no jump after the click)
            _absX = _cursorX; _absY = _cursorY;   // follow mode holds exactly there
        }

        private void Report(double x, double y, HandState s, double progress) => Moved?.Invoke(x, y, s, progress);

        /// <summary>
        /// Sets where the pointer should be. The camera gives ~30 positions a second; a glide thread moves
        /// the real pointer towards the latest one ~120 times a second, so it moves smoothly at 60+ fps.
        /// <paramref name="snap"/> puts it there at once (clicks must land exactly where aimed).
        /// </summary>
        private void MoveTo(double x, double y, bool snap = false)
        {
            // ignore sub-pixel trembling
            if (!snap && _hasCursor && Math.Abs(x - _cursorX) < 0.8 && Math.Abs(y - _cursorY) < 0.8) return;
            _cursorX = x; _cursorY = y; _hasCursor = true;
            if (DryRun) return;
            lock (_glideGate)
            {
                _goalX = x; _goalY = y; _gliding = true;
                if (snap || !_glideHas)
                {
                    _glideX = x; _glideY = y; _glideHas = true;
                    SetCursorPos((int)Math.Round(x), (int)Math.Round(y));
                    try { Glided?.Invoke(x, y); } catch (Exception ex) { App.Log(ex); }
                }
            }
            if (_glide == null)
            {
                _glideRun = true;
                _glide = new Thread(GlideLoop) { IsBackground = true, Name = "OpenTaskbar.PointerGlide", Priority = ThreadPriority.AboveNormal };
                _glide.Start();
            }
        }

        /// <summary>Where the real pointer is drawn (fires ~120×/s while it glides) — the ring follows this.</summary>
        public event Action<double, double> Glided;

        private readonly object _glideGate = new();
        private Thread _glide;
        private volatile bool _glideRun;
        private bool _gliding, _glideHas;
        private double _goalX, _goalY, _glideX, _glideY;

        [DllImport("winmm")] private static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm")] private static extern uint timeEndPeriod(uint ms);

        private void GlideLoop()
        {
            timeBeginPeriod(1);   // 1 ms sleeps, for an even ~120 Hz
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                double last = 0;
                int lastX = int.MinValue, lastY = int.MinValue;
                while (_glideRun)
                {
                    Thread.Sleep(7);
                    double now = clock.Elapsed.TotalSeconds, dt = Math.Min(0.05, now - last);
                    last = now;
                    double x, y;
                    lock (_glideGate)
                    {
                        if (!_gliding || !_glideHas) continue;
                        // critically damped approach: ~30 ms time constant (one camera frame), no overshoot
                        double k = 1 - Math.Exp(-dt / 0.03);
                        _glideX += (_goalX - _glideX) * k;
                        _glideY += (_goalY - _glideY) * k;
                        x = _glideX; y = _glideY;
                    }
                    int ix = (int)Math.Round(x), iy = (int)Math.Round(y);
                    if (ix == lastX && iy == lastY) continue;
                    lastX = ix; lastY = iy;
                    SetCursorPos(ix, iy);
                    try { Glided?.Invoke(x, y); } catch (Exception ex) { App.Log(ex); }
                }
            }
            catch (Exception ex) { App.Log(ex); }   // never let this thread take the app down
            finally { timeEndPeriod(1); }
        }

        /// <summary>The real pointer goes exactly to the current aim before a button event.</summary>
        private void SnapNow()
        {
            if (DryRun || !_hasCursor) return;
            lock (_glideGate)
            {
                _glideX = _goalX = _cursorX; _glideY = _goalY = _cursorY; _glideHas = true;
                SetCursorPos((int)Math.Round(_cursorX), (int)Math.Round(_cursorY));
            }
        }

        public void Dispose()
        {
            _glideRun = false;
            lock (_glideGate) _gliding = false;
        }

        private void Release()
        {
            if (_dragging) Button(0x0004);
            _dragging = _scrolling = _primary = _secondary = _secondaryArmed = false;
            _lockUntil = -1;
        }

        /// <summary>Hand left the camera: never leave a button held down.</summary>
        public void Lost()
        {
            Release();
            lock (_glideGate) { _gliding = false; _glideHas = false; }
            _engaged = false;
            _pointingSince = _fistSince = _quickFistStart = _lastQuickFist = -1;
            _lastT = -1;
            _indexBase = _middleBase = Extended;
            _fx.Reset(); _fy.Reset(); _hx.Reset(); _hy.Reset();
            _relT = -1; _hasTarget = false;   // re-start from wherever the pointer is next time
            _rawHx = _rawHy = _anchorHx = _anchorHy = -1; _palmView = -1;
            _hasMap = _hasAbs = false;
            _trail.Clear();
            Moved?.Invoke(_cursorX, _cursorY, HandState.None, 0);
        }

        // ------------------------------------------------------------------ input injection
        [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)] private struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public MOUSEINPUT mi; }
        [DllImport("user32")] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("user32")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32")] private static extern int GetSystemMetrics(int i);
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [DllImport("user32")] private static extern bool GetCursorPos(out POINT p);

        private void Send(params MOUSEINPUT[] events)
        {
            if (DryRun) return;
            var inputs = new INPUT[events.Length];
            for (int i = 0; i < events.Length; i++) inputs[i] = new INPUT { type = 0, mi = events[i] };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        }

        private void Button(uint flag)
        {
            SnapNow();
            Injected?.Invoke(flag switch { 0x2 => "left-down", 0x4 => "left-up", _ => flag.ToString("x") });
            Send(new MOUSEINPUT { dwFlags = flag });
        }

        private void Click(uint downFlag, uint upFlag)
        {
            SnapNow();
            Injected?.Invoke(downFlag == 0x8 ? "right-click" : "left-click");
            Send(new MOUSEINPUT { dwFlags = downFlag }, new MOUSEINPUT { dwFlags = upFlag });
        }

        private void Wheel(int delta)
        {
            Injected?.Invoke($"scroll {delta}");
            Send(new MOUSEINPUT { dwFlags = 0x0800 /*WHEEL*/, mouseData = unchecked((uint)delta) });
        }
    }

    /// <summary>One-Euro filter: steady when the hand is still, responsive when it moves fast.</summary>
    internal sealed class OneEuro
    {
        private readonly double _beta;
        private double _x, _dx, _t = -1;
        public double MinCutoff { get; set; }

        public OneEuro(double minCutoff, double beta) { MinCutoff = minCutoff; _beta = beta; }

        public void Reset() => _t = -1;

        public double Filter(double x, double t)
        {
            if (_t < 0) { _t = t; _x = x; _dx = 0; return x; }
            double dt = Math.Max(1e-3, t - _t);
            _t = t;
            double dx = (x - _x) / dt;
            _dx += Alpha(1.0, dt) * (dx - _dx);
            double cutoff = MinCutoff + _beta * Math.Abs(_dx);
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
