using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using OpenTaskbar.Core;

namespace OpenTaskbar.Island
{
    /// <summary>Activity-ring style progress arc with a smoothly animated value.</summary>
    public sealed class Ring : FrameworkElement
    {
        private readonly Spring _v = new Spring(0).Configure(0.6, 0.9);
        public double Thickness { get; set; } = 4;
        public Color Color { get; set; } = Theme.ClaudeOrange;
        public Color TrackColor { get; set; } = Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF);
        public string CenterText { get; set; }
        public double CenterFontSize { get; set; } = 12;

        public double Value
        {
            get => _v.Target;
            set { _v.Target = Math.Clamp(value, 0, 1); FrameClock.Wake(); }
        }

        // subscribed only while on screen: a ring built for a banner that never shows must not leak
        public Ring() { FlowDirection = FlowDirection.LeftToRight; Unloaded += (s, e) => FrameClock.Tick -= Tick; Loaded += (s, e) => { FrameClock.Tick -= Tick; FrameClock.Tick += Tick; FrameClock.Wake(); }; }

        private void Tick(double dt)
        {
            if (_v.IsResting && Math.Abs(_drawn - _v.Value) < 0.0005) return;
            _v.Step(dt);
            _drawn = _v.Value;
            InvalidateVisual();
            if (!_v.IsResting) FrameClock.KeepAlive();
        }

        private double _drawn = -1;

        protected override void OnRender(DrawingContext dc)
        {
            double size = Math.Min(ActualWidth, ActualHeight);
            if (size <= 0) return;
            double r = (size - Thickness) / 2;
            var c = new Point(ActualWidth / 2, ActualHeight / 2);
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(TrackColor), Thickness), c, r, r);
            double v = Math.Clamp(_v.Value, 0, 0.9999);
            if (v > 0.002)
            {
                double a = v * 2 * Math.PI;
                var start = new Point(c.X, c.Y - r);
                var end = new Point(c.X + r * Math.Sin(a), c.Y - r * Math.Cos(a));
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(start, false, false);
                    ctx.ArcTo(end, new Size(r, r), 0, v > 0.5, SweepDirection.Clockwise, true, true);
                }
                g.Freeze();
                var pen = new Pen(new SolidColorBrush(Color), Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawGeometry(null, pen, g);
            }
            if (!string.IsNullOrEmpty(CenterText))
            {
                var ft = new FormattedText(CenterText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(Theme.DisplayFont, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), CenterFontSize, Brushes.White, 1.25);
                dc.DrawText(ft, new Point(c.X - ft.Width / 2, c.Y - ft.Height / 2));
            }
        }
    }

    /// <summary>Rounded capsule meter (iOS style).</summary>
    public sealed class Meter : FrameworkElement
    {
        private readonly Spring _v = new Spring(0).Configure(0.5, 0.95);
        public Color Color { get; set; } = Color.FromRgb(0x0A, 0x84, 0xFF);
        public bool AutoColor { get; set; }
        public double Value { get => _v.Target; set { _v.Target = Math.Clamp(value, 0, 1); FrameClock.Wake(); } }

        public Meter()
        {
            Height = 6;
            Unloaded += (s, e) => FrameClock.Tick -= Tick;
            Loaded += (s, e) => { FrameClock.Tick -= Tick; FrameClock.Tick += Tick; FrameClock.Wake(); };
        }

        private double _drawn = -1;
        private void Tick(double dt)
        {
            if (_v.IsResting && Math.Abs(_drawn - _v.Value) < 0.0005) return;
            _v.Step(dt); _drawn = _v.Value; InvalidateVisual();
            if (!_v.IsResting) FrameClock.KeepAlive();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0) return;
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)), null, new Rect(0, 0, w, h), h / 2, h / 2);
            double fw = Math.Max(h, w * Math.Clamp(_v.Value, 0, 1));
            if (_v.Value > 0.001)
            {
                var col = AutoColor ? Theme.UsageColor(_v.Value) : Color;
                dc.DrawRoundedRectangle(new SolidColorBrush(col), null, new Rect(FlowDirection == FlowDirection.RightToLeft ? 0 : 0, 0, fw, h), h / 2, h / 2);
            }
        }
    }

    /// <summary>Filled sparkline for histories (e.g. CPU).</summary>
    public sealed class Sparkline : FrameworkElement
    {
        public double[] Values { get; set; } = Array.Empty<double>();
        public double Max { get; set; } = 100;
        public Color Color { get; set; } = Color.FromRgb(0x64, 0xD2, 0xFF);

        public Sparkline() { FlowDirection = FlowDirection.LeftToRight; }
        public void Update(double[] v) { Values = v; InvalidateVisual(); }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || Values.Length < 2) return;
            var g = new StreamGeometry();
            var fill = new StreamGeometry();
            double step = w / (Values.Length - 1);
            Point P(int i) => new(i * step, h - Math.Clamp(Values[i] / Max, 0, 1) * (h - 2) - 1);
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(P(0), false, false);
                for (int i = 1; i < Values.Length; i++) ctx.LineTo(P(i), true, true);
            }
            using (var ctx = fill.Open())
            {
                ctx.BeginFigure(new Point(0, h), true, true);
                for (int i = 0; i < Values.Length; i++) ctx.LineTo(P(i), false, true);
                ctx.LineTo(new Point(w, h), false, false);
            }
            var grad = new LinearGradientBrush(Color.FromArgb(0x66, Color.R, Color.G, Color.B), Color.FromArgb(0x00, Color.R, Color.G, Color.B), 90);
            dc.DrawGeometry(grad, null, fill);
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color), 1.6) { LineJoin = PenLineJoin.Round }, g);
        }
    }

    /// <summary>Simple rounded bar chart (7-day usage).</summary>
    public sealed class BarChart : FrameworkElement
    {
        public double[] Values { get; set; } = Array.Empty<double>();
        public string[] Labels { get; set; }
        public Color Color { get; set; } = Theme.ClaudeOrange;
        public int Highlight { get; set; } = -1;

        public BarChart() { FlowDirection = FlowDirection.LeftToRight; }
        public void Update(double[] v, string[] labels) { Values = v; Labels = labels; InvalidateVisual(); }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || Values.Length == 0) return;
            double max = 0; foreach (var v in Values) max = Math.Max(max, v);
            if (max <= 0) max = 1;
            double labelH = Labels != null ? 14 : 0;
            double slot = w / Values.Length, bw = Math.Min(18, slot * 0.56);
            for (int i = 0; i < Values.Length; i++)
            {
                double bh = Math.Max(3, (h - labelH - 2) * Values[i] / max);
                double x = i * slot + (slot - bw) / 2;
                var col = i == Highlight ? Color : Color.FromArgb(0x90, Color.R, Color.G, Color.B);
                dc.DrawRoundedRectangle(new SolidColorBrush(col), null, new Rect(x, h - labelH - bh, bw, bh), Math.Min(4, bw / 2), Math.Min(4, bw / 2));
                if (Labels != null && i < Labels.Length)
                {
                    var ft = new FormattedText(Labels[i], CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        new Typeface(Theme.UiFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 9.5,
                        new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)), 1.25);
                    dc.DrawText(ft, new Point(i * slot + slot / 2 - ft.Width / 2, h - ft.Height));
                }
            }
        }
    }

    /// <summary>Animated "now playing" equalizer bars.</summary>
    public sealed class Equalizer : FrameworkElement
    {
        private double _t;
        private readonly double[] _phase = { 0, 1.7, 3.1, 4.4 };
        private bool _playing;
        public bool Playing
        {
            get => _playing;
            set { _playing = value; if (IsVisible && _timer != null && !_timer.IsEnabled) _timer.Start(); }
        }
        public Color Color { get; set; } = Color.FromRgb(0xFF, 0xFF, 0xFF);
        private readonly Spring _amp = new Spring(0).Configure(0.4, 1);

        // runs on its own 30 fps timer (only while visible) instead of holding the frame clock at 120 fps
        private readonly System.Windows.Threading.DispatcherTimer _timer;

        public Equalizer()
        {
            FlowDirection = FlowDirection.LeftToRight;
            _timer = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(33), System.Windows.Threading.DispatcherPriority.Render, (s, e) => Tick(0.033), Dispatcher) { IsEnabled = false };
            IsVisibleChanged += (s, e) => { if (IsVisible) _timer.Start(); else _timer.Stop(); };
            Unloaded += (s, e) => _timer.Stop();
        }

        private void Tick(double dt)
        {
            if (!IsVisible) { _timer.Stop(); return; }
            _amp.Target = Playing ? 1 : 0.12;
            _amp.Step(dt);
            _t += dt;
            InvalidateVisual();
            if (!Playing && _amp.IsResting) _timer.Stop();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0) return;
            int n = _phase.Length;
            double gap = w * 0.12, bw = (w - gap * (n - 1)) / n;
            var b = new SolidColorBrush(Color);
            for (int i = 0; i < n; i++)
            {
                double s = 0.5 + 0.5 * Math.Sin(_t * (5.2 + i * 1.3) + _phase[i]) * Math.Sin(_t * 2.1 + i);
                double bh = Math.Max(bw, h * (0.18 + 0.82 * Math.Abs(s) * _amp.Value));
                dc.DrawRoundedRectangle(b, null, new Rect(i * (bw + gap), (h - bh) / 2, bw, bh), bw / 2, bw / 2);
            }
        }
    }
}
