using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTaskbar.Core;
using OpenTaskbar.Services;

namespace OpenTaskbar.Dock
{
    public enum LiveIconKind { None, Calendar, Clock }

    /// <summary>
    /// A dock icon drawn live instead of a bitmap: a calendar page with today's date, or an analog
    /// clock whose hands move. Repaints only when something changes (once a second / at midnight).
    /// </summary>
    public sealed class LiveIcon : FrameworkElement
    {
        public LiveIconKind Kind { get; }
        private static DispatcherTimer _timer;
        private static event Action Second;
        private DateTime _drawnDay;

        public LiveIcon(LiveIconKind kind)
        {
            Kind = kind;
            FlowDirection = FlowDirection.LeftToRight;
            Loaded += (s, e) => { Second -= OnSecond; Second += OnSecond; EnsureTimer(); };
            Unloaded += (s, e) => Second -= OnSecond;
        }

        private static void EnsureTimer()
        {
            if (_timer != null) return;
            _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) =>
            {
                // keep the hands in step with the wall clock (no drift)
                _timer.Interval = TimeSpan.FromMilliseconds(1000 - DateTime.Now.Millisecond + 5);
                Second?.Invoke();
            };
            _timer.Start();
        }

        private void OnSecond()
        {
            if (!IsVisible) return;
            if (Kind == LiveIconKind.Clock || DateTime.Today != _drawnDay) InvalidateVisual();
        }

        /// <summary>Which live icon (if any) stands in for an app's icon.</summary>
        public static LiveIconKind For(DockItem it)
        {
            var k = (it.Key ?? "") + " " + (it.LaunchPath ?? "");
            k = k.ToLowerInvariant();
            if (k.Contains("microsoft.windowsalarms")) return LiveIconKind.Clock;
            if (k.Contains("windowslive.calendar") || k.Contains("microsoft.calendar")) return LiveIconKind.Calendar;
            var n = it.Name ?? "";
            if (n.Equals("Calendar", StringComparison.OrdinalIgnoreCase) || n == "التقويم") return LiveIconKind.Calendar;
            if (n.Equals("Clock", StringComparison.OrdinalIgnoreCase) || n is "الساعة" or "المنبه والساعة") return LiveIconKind.Clock;
            return LiveIconKind.None;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double s = Math.Min(ActualWidth, ActualHeight);
            if (s <= 0) return;
            double ox = (ActualWidth - s) / 2, oy = (ActualHeight - s) / 2;
            // the app-icon "squircle" with a little inset like real icons
            double inset = s * 0.06, size = s - inset * 2, r = size * 0.225;
            var box = new Rect(ox + inset, oy + inset, size, size);
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            if (Kind == LiveIconKind.Calendar) DrawCalendar(dc, box, r, dpi);
            else DrawClock(dc, box, r);
        }

        private void DrawCalendar(DrawingContext dc, Rect box, double r, double dpi)
        {
            var now = DateTime.Now;
            _drawnDay = now.Date;
            var bg = new LinearGradientBrush(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xEC, 0xEC, 0xF0), 90);
            dc.DrawRoundedRectangle(bg, new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)), 0.6), box, r, r);
            var culture = L.Arabic ? new CultureInfo("ar-SA") { DateTimeFormat = { Calendar = new GregorianCalendar() } } : CultureInfo.CurrentCulture;
            var day = now.ToString("ddd", culture).ToUpper(culture);
            var tf = new Typeface(Theme.UiFont, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            var head = new FormattedText(day, culture, L.Flow, tf, box.Height * 0.17, new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x30)), dpi);
            dc.DrawText(head, new Point(box.X + box.Width / 2 - head.Width / 2, box.Y + box.Height * 0.1));
            var num = new FormattedText(now.Day.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(Theme.DisplayFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), box.Height * 0.5, new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1E)), dpi);
            dc.DrawText(num, new Point(box.X + box.Width / 2 - num.Width / 2, box.Y + box.Height * 0.62 - num.Height / 2));
        }

        private static void DrawClock(DrawingContext dc, Rect box, double r)
        {
            var now = DateTime.Now;
            dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(0x3A, 0x3A, 0x3C), Color.FromRgb(0x1C, 0x1C, 0x1E), 90), null, box, r, r);
            var c = new Point(box.X + box.Width / 2, box.Y + box.Height / 2);
            double R = box.Width * 0.4;
            dc.DrawEllipse(new RadialGradientBrush(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xEE, 0xEE, 0xF2)), null, c, R, R);
            var tick = new Pen(new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1E)), Math.Max(0.8, R * 0.06)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            var minorTick = new Pen(new SolidColorBrush(Color.FromArgb(0x80, 0x1C, 0x1C, 0x1E)), Math.Max(0.5, R * 0.03));
            for (int i = 0; i < 12; i++)
            {
                double a = i * Math.PI / 6;
                bool major = i % 3 == 0;
                double r1 = R * (major ? 0.76 : 0.82), r2 = R * 0.9;
                dc.DrawLine(major ? tick : minorTick, P(c, a, r1), P(c, a, r2));
            }
            double sec = now.Second, min = now.Minute + sec / 60, hr = (now.Hour % 12) + min / 60;
            var hand = new Pen(new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1E)), Math.Max(1, R * 0.09)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            var minHand = new Pen(hand.Brush, Math.Max(0.8, R * 0.065)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(hand, P(c, hr * Math.PI / 6, -R * 0.08), P(c, hr * Math.PI / 6, R * 0.5));
            dc.DrawLine(minHand, P(c, min * Math.PI / 30, -R * 0.1), P(c, min * Math.PI / 30, R * 0.74));
            var orange = new SolidColorBrush(Color.FromRgb(0xFF, 0x95, 0x00));
            dc.DrawLine(new Pen(orange, Math.Max(0.5, R * 0.03)) { EndLineCap = PenLineCap.Round }, P(c, sec * Math.PI / 30, -R * 0.16), P(c, sec * Math.PI / 30, R * 0.8));
            dc.DrawEllipse(orange, null, c, R * 0.06, R * 0.06);
        }

        /// <summary>Point at an angle measured clockwise from 12 o'clock.</summary>
        private static Point P(Point c, double angle, double len) => new(c.X + Math.Sin(angle) * len, c.Y - Math.Cos(angle) * len);
    }

    /// <summary>
    /// Unread badges and progress for running apps. Badges come from the app's taskbar overlay icon
    /// (what Telegram, Discord, Outlook… show on the Windows taskbar) or a count in the window title
    /// ("(3) WhatsApp"); progress comes from the taskbar progress bar apps report (downloads, copies).
    /// </summary>
    public static class Badges
    {
        public static event Action Changed;
        private static DispatcherTimer _debounce;
        private static bool _started;
        private static readonly Regex TitleCount = new(@"^\((\d{1,4})\)\s|\b(?:Inbox|البريد الوارد)\s*\((\d{1,4})\)", RegexOptions.Compiled);

        public static void Start()
        {
            if (_started) return;
            var ws = SystemTray.TaskWindows;
            if (ws == null) return;
            _started = true;
            _debounce = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background, (s, e) => { _debounce.Stop(); Changed?.Invoke(); }, Application.Current.Dispatcher) { IsEnabled = false };
            ws.CollectionChanged += (s, e) =>
            {
                if (e.NewItems != null) foreach (INotifyPropertyChanged w in e.NewItems) w.PropertyChanged += OnProp;
                Raise();
            };
            foreach (INotifyPropertyChanged w in ws) w.PropertyChanged += OnProp;
        }

        private static void OnProp(object s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is "OverlayIcon" or "ProgressValue" or "ProgressState" or "Title") Raise();
        }

        private static void Raise() => Application.Current?.Dispatcher.BeginInvoke(new Action(() => { _debounce.Stop(); _debounce.Start(); }));

        /// <summary>Badge for a group of windows: a count, an overlay image, or nothing.</summary>
        public static (string count, ImageSource overlay) BadgeFor(IEnumerable<AppWindow> windows)
        {
            int total = 0;
            ImageSource overlay = null;
            var tasks = SystemTray.TaskWindows;
            foreach (var w in windows)
            {
                var m = TitleCount.Match(w.Title ?? "");
                if (m.Success && int.TryParse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value, out int n)) total += n;
                if (overlay == null && tasks != null)
                {
                    try { overlay = tasks.FirstOrDefault(t => t.Handle == w.Handle)?.OverlayIcon; } catch { }
                }
            }
            if (total > 0) return (total > 999 ? "999+" : total.ToString(CultureInfo.InvariantCulture), null);
            return (null, overlay);
        }

        /// <summary>Taskbar progress of a group of windows: -1 none, 0..1 value; state 1 = indeterminate, 4 = error, 8 = paused.</summary>
        public static (double value, int state) ProgressFor(IEnumerable<AppWindow> windows)
        {
            var tasks = SystemTray.TaskWindows;
            if (tasks == null) return (-1, 0);
            foreach (var w in windows)
            {
                try
                {
                    var t = tasks.FirstOrDefault(x => x.Handle == w.Handle);
                    if (t == null) continue;
                    int state = Convert.ToInt32(t.ProgressState);
                    if (state == 0) continue;
                    return (Math.Clamp(t.ProgressValue / 100.0, 0, 1), state);
                }
                catch { }
            }
            return (-1, 0);
        }
    }

    /// <summary>Badge + progress bar layered over a dock icon (scales with it).</summary>
    public sealed class IconOverlay : Viewbox
    {
        private readonly Grid _box = new() { Width = 100, Height = 100 };
        private readonly Border _badge;
        private readonly TextBlock _count;
        private readonly Image _overlayImg;
        private readonly Border _track, _fill;

        public IconOverlay()
        {
            Stretch = Stretch.Fill;
            IsHitTestVisible = false;
            FlowDirection = FlowDirection.LeftToRight;
            Child = _box;
            _count = new TextBlock { Foreground = Brushes.White, FontFamily = Theme.DisplayFont, FontWeight = FontWeights.Bold, FontSize = 19, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -1, 0, 0) };
            _badge = new Border
            {
                MinWidth = 34, Height = 34, CornerRadius = new CornerRadius(17), Padding = new Thickness(7, 0, 7, 0),
                Background = new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x30)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)), BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -4, -6, 0),
                Child = _count, Visibility = Visibility.Collapsed
            };
            _badge.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Opacity = 0.35 };
            _overlayImg = new Image { Width = 40, Height = 40, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -4, -6, 0), Visibility = Visibility.Collapsed };
            RenderOptions.SetBitmapScalingMode(_overlayImg, BitmapScalingMode.HighQuality);
            _fill = new Border { CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, Background = Theme.AccentBrush };
            _track = new Border
            {
                Height = 9, CornerRadius = new CornerRadius(4.5), Margin = new Thickness(14, 0, 14, 6), VerticalAlignment = VerticalAlignment.Bottom,
                Background = new SolidColorBrush(Color.FromArgb(0xA0, 0x1C, 0x1C, 0x1E)), Padding = new Thickness(1.5),
                Child = _fill, Visibility = Visibility.Collapsed
            };
            _box.Children.Add(_track);
            _box.Children.Add(_overlayImg);
            _box.Children.Add(_badge);
        }

        public void Set((string count, ImageSource overlay) badge, (double value, int state) progress)
        {
            _badge.Visibility = badge.count != null ? Visibility.Visible : Visibility.Collapsed;
            _count.Text = badge.count ?? "";
            _overlayImg.Source = badge.count == null ? badge.overlay : null;
            _overlayImg.Visibility = _overlayImg.Source != null ? Visibility.Visible : Visibility.Collapsed;

            bool show = progress.value >= 0;
            _track.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) return;
            _fill.Background = progress.state switch
            {
                4 => new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)),   // error
                8 => new SolidColorBrush(Color.FromRgb(0xFF, 0xCC, 0x00)),   // paused
                _ => Theme.AccentBrush
            };
            double inner = 100 - 28 - 3;
            _fill.Width = progress.state == 1 ? inner : Math.Max(7, inner * progress.value);   // indeterminate: full
            _fill.Opacity = progress.state == 1 ? 0.6 : 1;
        }

        public bool Empty => _badge.Visibility != Visibility.Visible && _overlayImg.Visibility != Visibility.Visible && _track.Visibility != Visibility.Visible;
    }
}
