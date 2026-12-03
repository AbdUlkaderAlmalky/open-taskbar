using System;
using System.Windows.Media;
using System.Windows.Threading;

namespace OpenTaskbar.Core
{
    /// <summary>
    /// Time-of-day glass: the tint drifts with the sun — a soft rose at dawn, neutral by day, warm amber
    /// in the golden hour, violet at dusk and a deeper, darker indigo at night. Sunrise / sunset are
    /// computed for today (latitude ~ the Levant, longitude from the time zone), and the change is
    /// continuous, re-evaluated every minute so it is never noticeable as a jump.
    /// </summary>
    public static class TimeTheme
    {
        public static event Action Changed;
        private static DispatcherTimer _timer;
        private static (Color c, double w, double boost) _last = (Colors.Transparent, -1, 0);

        public static bool Enabled => AppSettings.Current.TimeTint;

        public static void Start()
        {
            if (_timer != null) return;
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
            _timer.Tick += (s, e) => Check();
            _timer.Start();
            AppSettings.Changed += Check;
        }

        private static void Check()
        {
            var now = Current();
            bool moved = Math.Abs(now.w - _last.w) > 0.008 || Math.Abs(now.boost - _last.boost) > 0.004 ||
                         Math.Abs(now.c.R - _last.c.R) + Math.Abs(now.c.G - _last.c.G) + Math.Abs(now.c.B - _last.c.B) > 4;
            if (!moved) return;
            _last = now;
            Changed?.Invoke();
        }

        /// <summary>The time colour, how strongly it tints the glass (0..1) and how much darker the glass gets.</summary>
        public static (Color c, double w, double boost) Current() => Enabled ? At(Now()) : (Colors.Transparent, 0, 0);

        /// <summary>The clock the theme follows (diagnostics: OPENTASKBAR_FAKE_TIME=19:30 previews another hour).</summary>
        private static DateTime Now() =>
            TimeSpan.TryParse(Environment.GetEnvironmentVariable("OPENTASKBAR_FAKE_TIME"), out var fake) ? DateTime.Today + fake : DateTime.Now;

        /// <summary>Applies the time of day to a glass tint / opacity.</summary>
        public static void Apply(ref Color tint, ref double opacity, bool light)
        {
            var (c, w, boost) = Current();
            if (w <= 0.001 && boost <= 0.001) return;
            if (light) { w *= 0.45; boost = 0; }   // frosted light glass: just a hint of colour
            tint = Theme.Lerp(tint, c, w);
            opacity = Math.Clamp(opacity + boost, 0, 0.95);
        }

        // ---------------------------------------------------------------- the day's colour script
        private static readonly Color Night = Color.FromRgb(0x0B, 0x10, 0x30);
        private static readonly Color Dawn = Color.FromRgb(0x5A, 0x34, 0x48);
        private static readonly Color Morning = Color.FromRgb(0x34, 0x40, 0x5A);
        private static readonly Color Golden = Color.FromRgb(0x6E, 0x3E, 0x10);
        private static readonly Color Sunset = Color.FromRgb(0x6E, 0x2A, 0x24);
        private static readonly Color Dusk = Color.FromRgb(0x2E, 0x1E, 0x52);

        public static (Color c, double w, double boost) At(DateTime t)
        {
            var (sr, ss) = SunTimes(t.Date);
            // keyframes in minutes of the day: (minute, colour, weight, darkening)
            var k = new (double m, Color c, double w, double b)[]
            {
                (sr - 70, Night, 0.68, 0.22),
                (sr, Dawn, 0.55, 0.1),
                (sr + 60, Morning, 0.2, 0.03),
                (sr + 120, Morning, 0, 0),
                (ss - 120, Golden, 0, 0),
                (ss - 45, Golden, 0.6, 0.1),
                (ss, Sunset, 0.65, 0.13),
                (ss + 50, Dusk, 0.65, 0.17),
                (ss + 110, Night, 0.68, 0.22),
            };
            double m = t.Hour * 60 + t.Minute + t.Second / 60.0;
            // find the surrounding keyframes, wrapping through midnight (night before the first / after the last)
            int n = k.Length;
            for (int i = 0; i < n; i++)
            {
                var a = k[i];
                (double m, Color c, double w, double b) b = i + 1 < n ? k[i + 1] : (k[0].m + 1440, k[0].c, k[0].w, k[0].b);
                double mm = m < k[0].m ? m + 1440 : m;
                if (mm >= a.m && mm <= b.m)
                {
                    double f = b.m > a.m ? (mm - a.m) / (b.m - a.m) : 0;
                    f = f * f * (3 - 2 * f);   // smoothstep
                    double w = a.w + (b.w - a.w) * f;
                    // blend colours weighted by their strength, so fading out of "day" keeps the hue
                    double wa = Math.Max(a.w, 0.0001) * (1 - f), wb = Math.Max(b.w, 0.0001) * f;
                    var c = Color.FromRgb(
                        (byte)((a.c.R * wa + b.c.R * wb) / (wa + wb)),
                        (byte)((a.c.G * wa + b.c.G * wb) / (wa + wb)),
                        (byte)((a.c.B * wa + b.c.B * wb) / (wa + wb)));
                    return (c, w, a.b + (b.b - a.b) * f);
                }
            }
            return (Night, k[0].w, k[0].b);
        }

        /// <summary>Phase name for the settings page.</summary>
        public static string PhaseName(DateTime t)
        {
            var (sr, ss) = SunTimes(t.Date);
            double m = t.Hour * 60 + t.Minute;
            string key = m < sr - 40 || m > ss + 90 ? "tt.night"
                : m < sr + 60 ? "tt.dawn"
                : m < ss - 75 ? "tt.day"
                : m < ss + 15 ? "tt.golden"
                : "tt.dusk";
            return L.T(key);
        }

        /// <summary>
        /// Rough location from the Windows time zone (a capital in that zone): enough for sun times within
        /// minutes, without asking for location access. Unknown zones use the zone's meridian.
        /// </summary>
        private static (double lat, double lng) Place()
        {
            switch (TimeZoneInfo.Local.Id)
            {
                case "Syria Standard Time": return (33.5, 36.3);
                case "Middle East Standard Time": return (33.9, 35.5);     // Beirut
                case "Jordan Standard Time": return (31.95, 35.9);
                case "West Bank Standard Time": case "Israel Standard Time": return (31.8, 35.2);
                case "Arabic Standard Time": return (33.3, 44.4);          // Baghdad
                case "Arab Standard Time": return (24.7, 46.7);            // Riyadh
                case "Arabian Standard Time": return (25.2, 55.3);         // Dubai
                case "Egypt Standard Time": return (30.0, 31.2);
                case "Turkey Standard Time": return (41.0, 29.0);
                case "Libya Standard Time": return (32.9, 13.2);
                case "Morocco Standard Time": return (34.0, -6.8);
                case "W. Central Africa Standard Time": return (36.8, 3.0); // Algiers / Tunis
                case "Iran Standard Time": return (35.7, 51.4);
                case "GMT Standard Time": return (51.5, -0.1);
                case "W. Europe Standard Time": return (52.5, 13.4);
                case "Romance Standard Time": return (48.9, 2.35);
                case "Central Europe Standard Time": return (47.5, 19.0);
                case "Eastern Standard Time": return (40.7, -74.0);
                case "Pacific Standard Time": return (34.0, -118.2);
            }
            return (33.5, TimeZoneInfo.Local.BaseUtcOffset.TotalHours * 15);
        }

        /// <summary>Today's sunrise and sunset in local minutes (NOAA approximation).</summary>
        public static (double sunrise, double sunset) SunTimes(DateTime date)
        {
            var (lat, lng) = Place();
            double tz = TimeZoneInfo.Local.GetUtcOffset(date).TotalHours;
            int doy = date.DayOfYear;
            double g = 2 * Math.PI / 365 * (doy - 1);
            double eqt = 229.18 * (0.000075 + 0.001868 * Math.Cos(g) - 0.032077 * Math.Sin(g) - 0.014615 * Math.Cos(2 * g) - 0.040849 * Math.Sin(2 * g));
            double decl = 0.006918 - 0.399912 * Math.Cos(g) + 0.070257 * Math.Sin(g) - 0.006758 * Math.Cos(2 * g) + 0.000907 * Math.Sin(2 * g) - 0.002697 * Math.Cos(3 * g) + 0.00148 * Math.Sin(3 * g);
            double latR = lat * Math.PI / 180;
            double cosH = (Math.Cos(90.833 * Math.PI / 180) - Math.Sin(latR) * Math.Sin(decl)) / (Math.Cos(latR) * Math.Cos(decl));
            double ha = Math.Acos(Math.Clamp(cosH, -1, 1)) * 180 / Math.PI;
            double noon = 720 - 4 * lng - eqt + tz * 60;
            return (noon - 4 * ha, noon + 4 * ha);
        }
    }
}
