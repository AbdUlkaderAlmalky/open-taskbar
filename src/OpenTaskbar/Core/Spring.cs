using System;
using System.Diagnostics;
using System.Windows.Media;

namespace OpenTaskbar.Core
{
    /// <summary>
    /// Damped harmonic spring (the same model UIKit / SwiftUI springs use), integrated with
    /// a fixed sub-step so motion is frame-rate independent and stable at any refresh rate.
    /// </summary>
    public sealed class Spring
    {
        public double Value, Velocity, Target;
        public double Stiffness = 280, Damping = 26, Mass = 1;
        public double RestThreshold = 0.01;

        public Spring(double v) { Value = Target = v; }

        /// <summary>Configures with Apple-style "response" (period, s) and "dampingFraction".</summary>
        public Spring Configure(double response, double dampingFraction)
        {
            response = Math.Max(0.05, response);
            Stiffness = Math.Pow(2 * Math.PI / response, 2) * Mass;
            Damping = 4 * Math.PI * dampingFraction * Mass / response;
            return this;
        }

        public bool IsResting => Math.Abs(Value - Target) < RestThreshold && Math.Abs(Velocity) < RestThreshold * 10;

        public void Step(double dt)
        {
            const double h = 1.0 / 240.0;
            while (dt > 0)
            {
                double s = Math.Min(h, dt);
                double force = -Stiffness * (Value - Target) - Damping * Velocity;
                Velocity += force / Mass * s;
                Value += Velocity * s;
                dt -= s;
            }
            if (IsResting) { Value = Target; Velocity = 0; }
        }

        public void Snap(double v) { Value = Target = v; Velocity = 0; }
    }

    /// <summary>Frame clock shared by all animated surfaces. Runs only while something is moving.</summary>
    public static class FrameClock
    {
        private static readonly Stopwatch _sw = Stopwatch.StartNew();
        private static double _last;
        private static bool _hooked;
        public static event Action<double> Tick;
        private static int _demand;

        /// <summary>Request frames; the callback returns true while it still needs animation.</summary>
        public static void Wake()
        {
            _demand = 2;
            if (_hooked) return;
            _hooked = true;
            _last = _sw.Elapsed.TotalSeconds;
            CompositionTarget.Rendering += OnRendering;
        }

        public static void KeepAlive() => _demand = 2;

        private static TimeSpan _lastRenderTime;

        private static void OnRendering(object sender, EventArgs e)
        {
            // WPF can raise Rendering more than once per frame — only step once per real frame
            if (e is RenderingEventArgs re)
            {
                if (re.RenderingTime == _lastRenderTime) return;
                _lastRenderTime = re.RenderingTime;
            }
            double now = _sw.Elapsed.TotalSeconds;
            double dt = Math.Clamp(now - _last, 0, 0.05);
            _last = now;
            _demand--;
            if (Perf) Profile(dt); else Tick?.Invoke(dt);
            if (_demand <= 0)
            {
                CompositionTarget.Rendering -= OnRendering;
                _hooked = false;
            }
        }

        // ---------------------------------------------------------------- diagnostics (OPENTASKBAR_PERF=1)
        private static readonly bool Perf = Environment.GetEnvironmentVariable("OPENTASKBAR_PERF") == "1";
        private static readonly System.Collections.Generic.Dictionary<string, (double ms, int keep)> _stats = new();
        private static int _frames;
        private static double _windowStart;

        private static void Profile(double dt)
        {
            if (Tick == null) return;
            foreach (Action<double> h in Tick.GetInvocationList())
            {
                int before = _demand;
                _demand = 0;
                var t0 = _sw.Elapsed.TotalMilliseconds;
                h(dt);
                var ms = _sw.Elapsed.TotalMilliseconds - t0;
                bool kept = _demand > 0;
                _demand = Math.Max(before, _demand);
                string key = h.Method.DeclaringType?.Name + "." + h.Method.Name;
                var s = _stats.TryGetValue(key, out var v) ? v : (0, 0);
                _stats[key] = (s.ms + ms, s.keep + (kept ? 1 : 0));
            }
            _frames++;
            double now = _sw.Elapsed.TotalSeconds;
            if (now - _windowStart >= 5)
            {
                var lines = new System.Text.StringBuilder($"{DateTime.Now:HH:mm:ss} frames/s={_frames / (now - _windowStart):0.0}\n");
                foreach (var kv in _stats) lines.Append($"   {kv.Key}: {kv.Value.ms / _frames:0.000} ms/frame, keepAlive {kv.Value.keep}\n");
                System.IO.File.AppendAllText(System.IO.Path.Combine(AppSettings.Folder, "perf.log"), lines.ToString());
                _stats.Clear(); _frames = 0; _windowStart = now;
            }
        }
    }
}
