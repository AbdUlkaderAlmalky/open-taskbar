using System.Windows.Media;

namespace OpenTaskbar.Core
{
    public static class Motion
    {
        /// <summary>Apple-style (response, dampingFraction) for the selected motion personality.</summary>
        public static (double response, double damping) Params(double responseScale = 1)
        {
            var s = AppSettings.Current;
            var (r, d) = s.Motion switch
            {
                MotionStyle.Smooth => (0.48, 0.92),
                MotionStyle.Snappy => (0.30, 0.86),
                _ => (0.50, 0.70)
            };
            double speed = s.AnimationSpeed <= 0 ? 1 : s.AnimationSpeed;
            return (r * responseScale / speed, d);
        }

        public static Spring Make(double v, double responseScale = 1)
        {
            var (r, d) = Params(responseScale);
            return new Spring(v).Configure(r, d);
        }

        public static void Apply(Spring s, double responseScale = 1, double? damping = null)
        {
            var (r, d) = Params(responseScale);
            s.Configure(r, damping ?? d);
        }

        public static Color ParseColor(string hex, Color fallback)
        {
            try { return (Color)ColorConverter.ConvertFromString(hex); } catch { return fallback; }
        }
    }
}
