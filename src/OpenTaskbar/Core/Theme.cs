using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace OpenTaskbar.Core
{
    public static class Theme
    {
        /// <summary>Cairo (embedded, OFL) for all UI text; Segoe UI only as a glyph fallback.</summary>
        public static readonly FontFamily UiFont = new(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Cairo, Segoe UI");
        public static readonly FontFamily DisplayFont = UiFont;
        public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

        public static Color Accent => Motion.ParseColor(AppSettings.Current.Accent, Color.FromRgb(10, 132, 255));
        public static SolidColorBrush AccentBrush => Frozen(new SolidColorBrush(Accent));

        public static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

        public static SolidColorBrush Brush(byte a, byte r, byte g, byte b) => Frozen(new SolidColorBrush(Color.FromArgb(a, r, g, b)));

        /// <summary>Rounded "app icon" tile with a gradient and a vector glyph (used for Start / Settings).</summary>
        private static FrameworkElement Tile(Color top, Color bottom, UIElement glyph)
        {
            var tile = new Border
            {
                Width = 100, Height = 100,
                CornerRadius = new CornerRadius(23),
                Background = new LinearGradientBrush(top, bottom, 90),
                BorderBrush = new LinearGradientBrush(Color.FromArgb(0x70, 255, 255, 255), Color.FromArgb(0x10, 255, 255, 255), 90),
                BorderThickness = new Thickness(1.2),
                Child = glyph
            };
            // inner top sheen
            var g = new Grid { Width = 100, Height = 100 };
            g.Children.Add(tile);
            g.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(23),
                Background = new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0x38, 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 0.5)
                }, 90),
                IsHitTestVisible = false
            });
            return new Viewbox { Child = g, Stretch = Stretch.Uniform };
        }

        private static Geometry _apple;

        /// <summary>The apple silhouette for the menu bar (vector, any size).</summary>
        public static Geometry AppleGeometry()
        {
            if (_apple != null) return _apple;
            var body = Geometry.Parse("M 50,33 C 57,33 63,27 74,27 C 84,27 92,33 97,41 C 104,52 103,71 95,86 C 89,98 81,109 71,109 C 63,109 60,105 50,105 C 40,105 37,109 29,109 C 19,109 11,98 5,86 C -3,70 -2,51 7,40 C 13,32 21,27 30,27 C 39,27 44,33 50,33 Z");
            var bite = new EllipseGeometry(new Point(107, 53), 19, 19);
            var g = new GeometryGroup();
            g.Children.Add(new CombinedGeometry(GeometryCombineMode.Exclude, body, bite));
            g.Children.Add(Geometry.Parse("M 51,24 C 50,12 58,3 70,1 C 71,13 63,22 51,24 Z"));
            g.Freeze();
            return _apple = g;
        }

        public static FrameworkElement AppleLogo(Brush fill, double height) => new Viewbox
        {
            Height = height,
            Stretch = Stretch.Uniform,
            Child = new System.Windows.Shapes.Path { Data = AppleGeometry(), Fill = fill },
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, -1, 0, 1)   // optical centring: the leaf makes it look low
        };

        public static FrameworkElement StartIcon()
        {
            var logo = new Grid { Width = 46, Height = 46, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var b = Brushes.White;
            for (int i = 0; i < 4; i++)
            {
                var r = new Rectangle { Width = 21.5, Height = 21.5, Fill = b, RadiusX = 2.5, RadiusY = 2.5, HorizontalAlignment = i % 2 == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right, VerticalAlignment = i < 2 ? VerticalAlignment.Top : VerticalAlignment.Bottom };
                logo.Children.Add(r);
            }
            return Tile(Color.FromRgb(0x4C, 0xA8, 0xFF), Color.FromRgb(0x0A, 0x5B, 0xD6), logo);
        }

        public static FrameworkElement SettingsIcon()
        {
            var glyph = new TextBlock { Text = "", FontFamily = Icons, FontSize = 54, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            return Tile(Color.FromRgb(0x9A, 0x9E, 0xA8), Color.FromRgb(0x4E, 0x52, 0x5C), glyph);
        }

        private static ImageSource _generic;
        public static ImageSource GenericAppIcon()
        {
            if (_generic != null) return _generic;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(0x6E, 0x72, 0x7C), Color.FromRgb(0x3A, 0x3D, 0x45), 90), null, new Rect(4, 4, 120, 120), 28, 28);
                dc.DrawRoundedRectangle(null, new Pen(Brushes.White, 6), new Rect(34, 38, 60, 48), 8, 8);
            }
            var bmp = new RenderTargetBitmap(128, 128, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            bmp.Freeze();
            return _generic = bmp;
        }

        // ----------------------------------------------------------------- menus
        public static ContextMenu Menu()
        {
            var m = new ContextMenu { FlowDirection = L.Flow };
            return m;
        }

        public static MenuItem MenuHeader(string text) => new MenuItem
        {
            Header = text,
            IsEnabled = false,
            FontWeight = FontWeights.SemiBold,
            Tag = "header"
        };

        public static MenuItem MenuItem(string text, Action click, string glyph = null)
        {
            var mi = new MenuItem { Header = text };
            if (glyph != null) mi.Icon = new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 13 };
            mi.Click += (s, e) => click();
            return mi;
        }

        /// <summary>Reading direction of a piece of text (file names, window titles) regardless of UI language.</summary>
        public static FlowDirection DirOf(string s)
        {
            if (!string.IsNullOrEmpty(s))
                foreach (var ch in s)
                    if (ch >= '֐' && ch <= 'ࣿ') return FlowDirection.RightToLeft;
            return FlowDirection.LeftToRight;
        }

        public static Color Lerp(Color a, Color b, double t)
        {
            t = Math.Clamp(t, 0, 1);
            return Color.FromArgb((byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        }

        /// <summary>Green → amber → red usage colour, like iOS battery/usage meters.</summary>
        public static Color UsageColor(double fraction)
        {
            if (fraction < 0.6) return Color.FromRgb(0x30, 0xD1, 0x58);
            if (fraction < 0.85) return Color.FromRgb(0xFF, 0x9F, 0x0A);
            return Color.FromRgb(0xFF, 0x45, 0x3A);
        }

        public static readonly Color ClaudeOrange = Color.FromRgb(0xD9, 0x77, 0x57);
    }
}
