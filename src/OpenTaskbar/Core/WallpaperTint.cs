using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenTaskbar.Core
{
    /// <summary>
    /// Derives a glass tint from the desktop wallpaper's dominant colour, so the dock and island
    /// feel part of the desktop (like macOS's "wallpaper tinting").
    /// </summary>
    public static class WallpaperTint
    {
        [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool SystemParametersInfo(int action, int param, StringBuilder sb, int flags);
        private static Color? _cached;
        private static string _cachedPath;
        public static event Action Changed;

        public static Color? Current
        {
            get
            {
                var path = WallpaperPath();
                if (path == _cachedPath) return _cached;
                _cachedPath = path;
                _cached = Compute(path);
                return _cached;
            }
        }

        /// <summary>Call when Windows reports a settings change (wallpaper may have changed).</summary>
        public static void Invalidate()
        {
            var old = _cached;
            _cachedPath = null;
            if (Current != old) Changed?.Invoke();
        }

        private static string WallpaperPath()
        {
            var sb = new StringBuilder(520);
            return SystemParametersInfo(0x73 /*SPI_GETDESKWALLPAPER*/, sb.Capacity, sb, 0) ? sb.ToString() : null;
        }

        private static Color? Compute(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 48;
                bmp.UriSource = new Uri(path);
                bmp.EndInit();
                var conv = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
                int w = conv.PixelWidth, h = conv.PixelHeight;
                var px = new byte[w * h * 4];
                conv.CopyPixels(px, w * 4, 0);
                double r = 0, g = 0, b = 0, sum = 0;
                for (int i = 0; i < px.Length; i += 4)
                {
                    double pr = px[i + 2], pg = px[i + 1], pb = px[i];
                    double max = Math.Max(pr, Math.Max(pg, pb)), min = Math.Min(pr, Math.Min(pg, pb));
                    double sat = max <= 0 ? 0 : (max - min) / max;
                    double wt = 0.15 + sat * 1.5;
                    r += pr * wt; g += pg * wt; b += pb * wt; sum += wt;
                }
                var c = Color.FromRgb((byte)(r / sum), (byte)(g / sum), (byte)(b / sum));
                // keep the hue, push to a deep tone so white content stays readable
                double lum = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
                double k = lum > 0 ? Math.Min(1, 0.22 / lum) : 1;
                return Color.FromRgb((byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k));
            }
            catch { return null; }
        }
    }
}
