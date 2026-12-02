using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using OpenTaskbar.Core;
using OpenTaskbar.Glass;
using OpenTaskbar.Interop;

namespace OpenTaskbar.Spotlight
{
    /// <summary>
    /// macOS-style Spotlight: a glass search bar (Alt+Space) for apps, settings, files,
    /// quick maths, web search and asking Claude.
    /// </summary>
    public sealed class SpotlightWindow : Window
    {
        private sealed class Hit
        {
            public string Title, Sub, Glyph, IconPath;
            public Color GlyphBg;
            public Action Run;
            public double Score;
        }

        private const double W = 680, Row = 54, MaxRows = 8, BoxH = 64;
        private GlassSurface _glass;
        private GlassShape _shape;
        private IntPtr _hwnd;
        private double _dpi = 1;
        private readonly TextBox _box = new();
        private readonly TextBlock _placeholder = new();
        private readonly StackPanel _rows = new();
        private readonly Border _panel = new();
        private readonly ScaleTransform _scale = new(1, 1);
        private readonly Spring _open = new Spring(0).Configure(0.3, 0.82);
        private readonly Spring _h = new Spring(BoxH).Configure(0.32, 0.9);
        private List<Hit> _hits = new();
        private int _sel;
        private bool _closing;
        private int _x, _y, _wPx, _hPx;

        // ---------------------------------------------------------------- data
        private static List<(string name, string path)> _apps = new();
        private static List<(string name, string path)> _files = new();
        private static bool _appsLoading;

        public SpotlightWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = false;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Background = Brushes.Transparent;
            FontFamily = Theme.UiFont;
            Title = "Spotlight";
            Width = W; Height = BoxH + Row * MaxRows + 24;

            var search = new Grid { Height = BoxH, Margin = new Thickness(18, 0, 18, 0) };
            search.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            search.ColumnDefinitions.Add(new ColumnDefinition());
            var glass = new TextBlock { Text = "", FontFamily = Theme.Icons, FontSize = 22, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), Opacity = 0.7 };
            search.Children.Add(glass);
            _box.FontSize = 24; _box.BorderThickness = new Thickness(0); _box.Background = Brushes.Transparent; _box.VerticalAlignment = VerticalAlignment.Center;
            _box.FontFamily = Theme.UiFont; _box.Padding = new Thickness(0);
            _box.TextChanged += (s, e) => Search();
            _placeholder.Text = L.Arabic ? "بحث Spotlight" : "Spotlight Search";
            _placeholder.FontSize = 24; _placeholder.IsHitTestVisible = false; _placeholder.VerticalAlignment = VerticalAlignment.Center; _placeholder.Opacity = 0.45;
            var boxHost = new Grid { Children = { _placeholder, _box } };
            Grid.SetColumn(boxHost, 1);
            search.Children.Add(boxHost);
            _rows.Margin = new Thickness(8, 0, 8, 10);
            var stack = new StackPanel { Children = { search, _rows } };
            _panel.Child = stack;
            _panel.Width = W; _panel.VerticalAlignment = VerticalAlignment.Top;
            _panel.RenderTransform = _scale;
            _panel.RenderTransformOrigin = new Point(0.5, 0);
            var root = new Grid { Background = Brushes.Transparent, Children = { _panel } };
            root.MouseLeftButtonDown += (s, e) => { if (e.OriginalSource == root) Close2(); };
            Content = root;

            PreviewKeyDown += OnKey;
            Deactivated += (s, e) => Close2();
            SourceInitialized += (s, e) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                HwndSource.FromHwnd(_hwnd).CompositionTarget.BackgroundColor = Colors.Transparent;
                var m = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                Native.DwmExtendFrameIntoClientArea(_hwnd, ref m);
                int noRound = 1; Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref noRound, 4);
                int noBorder = unchecked((int)0xFFFFFFFE); Native.DwmSetWindowAttribute(_hwnd, 34, ref noBorder, 4);
                Native.SetToolWindow(_hwnd, noActivate: false);
            };
            FrameClock.Tick += OnFrame;
        }

        // ---------------------------------------------------------------- open / close
        public void Toggle()
        {
            if (IsVisible && !_closing) { Close2(); return; }
            Open();
        }

        public void Open()
        {
            _closing = false;
            EnsureAppsLoaded();
            RefreshFiles();
            ApplyTheme();
            Native.GetCursorPos(out var c);
            var mon = Native.GetMonitor(Native.MonitorFromPoint(c, 2));
            if (_glass == null)
            {
                _glass = new GlassSurface();
                _shape = _glass.AddShape();
                new WindowInteropHelper(this).Owner = _glass.Handle;
            }
            Show();
            _dpi = Native.ScaleAt(c.X, c.Y);   // the target display's scale, not the one the window starts on
            _wPx = (int)(W * _dpi); _hPx = (int)((BoxH + Row * MaxRows + 24) * _dpi);
            _x = mon.rcWork.Left + (mon.rcWork.Width - _wPx) / 2;
            _y = mon.rcMonitor.Top + (int)(mon.rcMonitor.Height * 0.2);
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, _x, _y, _wPx, _hPx, Native.SWP_SHOWWINDOW);
            int pad = (int)(40 * _dpi);
            _glass.SetBounds(_x - pad, _y - pad, _wPx + pad * 2, _hPx + pad * 2, IntPtr.Zero);
            _shape.SetMaterial(GlassSurface.MaterialFrom(AppSettings.Current.Dock.Glass, 40));
            _glass.Show();
            Native.SetForegroundWindow(_hwnd);
            Activate();
            _box.Text = "";
            _box.Focus();
            Keyboard.Focus(_box);
            _open.Snap(0); _open.Target = 1;
            _h.Snap(BoxH);
            Search();
            FrameClock.Wake();
        }

        private void Close2()
        {
            if (!IsVisible || _closing) return;
            _closing = true;
            _open.Target = 0;
            FrameClock.Wake();
        }

        private void ApplyTheme()
        {
            var fg = Appearance.FgBrush;
            Foreground = fg; _box.Foreground = fg; _box.CaretBrush = fg; _placeholder.Foreground = fg;
            _box.SelectionBrush = new SolidColorBrush(Theme.Accent);
            FlowDirection = L.Flow;
            _placeholder.Text = L.Arabic ? "بحث Spotlight" : "Spotlight Search";
        }

        private void OnFrame(double dt)
        {
            if (!IsVisible || _shape == null) return;
            _open.Step(dt); _h.Step(dt);
            double v = Math.Clamp(_open.Value, 0, 1.1);
            double sc = 0.94 + 0.06 * v;
            _scale.ScaleX = _scale.ScaleY = sc;
            _panel.Opacity = Math.Clamp(v, 0, 1);
            double pad = 40 * _dpi;
            double w = W * _dpi * sc, h = _h.Value * _dpi * sc;
            _shape.SetRect((float)(pad + (W * _dpi - w) / 2), (float)pad, (float)w, (float)h, (float)(18 * _dpi * sc));
            _shape.Opacity = (float)Math.Clamp(v, 0, 1);
            if (!_open.IsResting || !_h.IsResting) FrameClock.KeepAlive();
            else if (_closing) { Hide(); _glass.Hide(); _closing = false; }
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Escape: Close2(); e.Handled = true; break;
                case Key.Down: if (_hits.Count > 0) { _sel = (_sel + 1) % _hits.Count; RenderRows(); } e.Handled = true; break;
                case Key.Up: if (_hits.Count > 0) { _sel = (_sel - 1 + _hits.Count) % _hits.Count; RenderRows(); } e.Handled = true; break;
                case Key.Enter: Run(_sel); e.Handled = true; break;
            }
        }

        private void Run(int i)
        {
            if (i < 0 || i >= _hits.Count) return;
            var h = _hits[i];
            Close2();
            try { h.Run(); } catch (Exception ex) { App.Log(ex); }
        }

        // ---------------------------------------------------------------- search
        private void Search()
        {
            string q = _box.Text.Trim();
            _placeholder.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var hits = new List<Hit>();
            if (q.Length > 0)
            {
                // quick maths
                if (TryCalc(q, out var result))
                    hits.Add(new Hit { Title = "= " + result, Sub = L.Arabic ? "حاسبة · Enter للنسخ" : "Calculator · Enter to copy", Glyph = "", GlyphBg = Color.FromRgb(0xFF, 0x9F, 0x0A), Score = 1000, Run = () => Clipboard.SetText(result) });

                foreach (var (name, path) in _apps)
                {
                    double s = Score(name, q);
                    if (s > 0) hits.Add(new Hit { Title = name, Sub = L.Arabic ? "تطبيق" : "Application", IconPath = "shell:AppsFolder\\" + path, Score = s + 15, Run = () => Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + path) { UseShellExecute = true }) });
                }
                foreach (var (ar, en, uri) in SettingsPages)
                {
                    double s = Math.Max(Score(ar, q), Score(en, q));
                    if (s > 0) hits.Add(new Hit { Title = L.Arabic ? ar : en, Sub = L.Arabic ? "إعدادات ويندوز" : "Windows Settings", Glyph = "", GlyphBg = Color.FromRgb(0x8E, 0x8E, 0x93), Score = s + 5, Run = () => { if (uri.StartsWith("opentaskbar:")) App.OpenSettings(); else Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } });
                }
                foreach (var (name, path) in _files)
                {
                    double s = Score(name, q);
                    if (s > 0) hits.Add(new Hit { Title = name, Sub = Path.GetDirectoryName(path), IconPath = path, Score = s, Run = () => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }) });
                }
                hits = hits.OrderByDescending(h => h.Score).GroupBy(h => h.Title + "|" + h.Sub).Select(g => g.First()).Take((int)MaxRows - 2).ToList();

                string enc = Uri.EscapeDataString(q);
                hits.Add(new Hit { Title = (L.Arabic ? "اسأل Claude: " : "Ask Claude: ") + q, Sub = "claude.ai", Glyph = "claude", GlyphBg = Theme.ClaudeOrange, Run = () => Process.Start(new ProcessStartInfo("https://claude.ai/new?q=" + enc) { UseShellExecute = true }) });
                hits.Add(new Hit { Title = (L.Arabic ? "ابحث في الويب: " : "Search the web: ") + q, Sub = L.Arabic ? "المتصفح الافتراضي" : "Default browser", Glyph = "", GlyphBg = Color.FromRgb(0x0A, 0x84, 0xFF), Run = () => Process.Start(new ProcessStartInfo("https://www.bing.com/search?q=" + enc) { UseShellExecute = true }) });
            }
            _hits = hits;
            _sel = 0;
            RenderRows();
        }

        /// <summary>Prefix / word-start / contains / subsequence scoring (Latin and Arabic).</summary>
        private static double Score(string name, string q)
        {
            if (string.IsNullOrEmpty(name)) return 0;
            var n = name.ToLowerInvariant();
            var s = q.ToLowerInvariant();
            if (n == s) return 100;
            if (n.StartsWith(s)) return 80 - Math.Min(20, n.Length - s.Length) * 0.3;
            if (n.Split(' ', '-', '_', '.').Any(w => w.StartsWith(s))) return 60;
            if (n.Contains(s)) return 40;
            // initials / subsequence ("vsc" → Visual Studio Code)
            int j = 0;
            foreach (var ch in n) if (j < s.Length && ch == s[j]) j++;
            return j == s.Length && s.Length >= 2 ? 18 : 0;
        }

        private static bool TryCalc(string q, out string result)
        {
            result = null;
            var expr = q.Replace("×", "*").Replace("÷", "/").Replace(",", "").Replace("^", "**");
            if (!Regex.IsMatch(expr, @"^[\d\s+\-*/().%]+$") || !Regex.IsMatch(expr, @"\d\s*[+\-*/%]\s*[\d(]")) return false;
            try
            {
                if (expr.Contains("**")) return false;
                var v = new DataTable().Compute(expr, null);
                double d = Convert.ToDouble(v);
                if (double.IsNaN(d) || double.IsInfinity(d)) return false;
                result = Math.Round(d, 10).ToString("G12", System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
            catch { return false; }
        }

        private void RenderRows()
        {
            _rows.Children.Clear();
            for (int i = 0; i < _hits.Count; i++)
            {
                var h = _hits[i];
                bool sel = i == _sel;
                var fg = sel ? Brushes.White : Appearance.FgBrush;
                FrameworkElement icon;
                if (h.IconPath != null)
                    icon = new Image { Source = ShellHelper.GetIcon(h.IconPath, 64), Width = 30, Height = 30 };
                else
                {
                    var b = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(7), Background = new SolidColorBrush(h.GlyphBg) };
                    b.Child = h.Glyph == "claude"
                        ? Island.IslandWindow.ClaudeMarkWhite(18)
                        : new TextBlock { Text = h.Glyph, FontFamily = Theme.Icons, FontSize = 15, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    if (b.Child is FrameworkElement fe) { fe.HorizontalAlignment = HorizontalAlignment.Center; fe.VerticalAlignment = VerticalAlignment.Center; }
                    icon = b;
                }
                var title = new TextBlock { Text = h.Title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = fg, TextTrimming = TextTrimming.CharacterEllipsis, FlowDirection = Theme.DirOf(h.Title) == L.Flow ? L.Flow : Theme.DirOf(h.Title), TextAlignment = Theme.DirOf(h.Title) != L.Flow && L.Arabic ? TextAlignment.Right : TextAlignment.Left };
                var sub = new TextBlock { Text = h.Sub, FontSize = 12, Foreground = sel ? new SolidColorBrush(Color.FromArgb(0xD0, 255, 255, 255)) : new SolidColorBrush(Appearance.Secondary), TextTrimming = TextTrimming.CharacterEllipsis };
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0), Children = { title, sub } };
                var hint = new TextBlock { Text = "↵", FontSize = 15, Foreground = fg, VerticalAlignment = VerticalAlignment.Center, Opacity = sel ? 0.9 : 0 };
                var g = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
                Grid.SetColumn(text, 1); Grid.SetColumn(hint, 2);
                g.Children.Add(icon); g.Children.Add(text); g.Children.Add(hint);
                int idx = i;
                var row = new Border
                {
                    Height = Row - 4, Margin = new Thickness(0, 2, 0, 2), Padding = new Thickness(10, 0, 12, 0), CornerRadius = new CornerRadius(10),
                    Background = sel ? new SolidColorBrush(Theme.Accent) : Brushes.Transparent, Child = g, Cursor = Cursors.Hand
                };
                row.MouseEnter += (s, e) => { if (_sel != idx) { _sel = idx; RenderRows(); } };
                row.MouseLeftButtonUp += (s, e) => Run(idx);
                _rows.Children.Add(row);
            }
            _h.Target = BoxH + (_hits.Count > 0 ? _hits.Count * Row + 12 : 0);
            FrameClock.Wake();
        }

        // ---------------------------------------------------------------- sources
        private static readonly (string ar, string en, string uri)[] SettingsPages =
        {
            ("الشاشة", "Display", "ms-settings:display"), ("الصوت", "Sound", "ms-settings:sound"),
            ("الواي فاي", "Wi-Fi", "ms-settings:network-wifi"), ("البلوتوث", "Bluetooth", "ms-settings:bluetooth"),
            ("الخلفية", "Background / Wallpaper", "ms-settings:personalization-background"), ("الألوان والوضع الداكن", "Colors / Dark mode", "ms-settings:colors"),
            ("التطبيقات المثبتة", "Installed apps", "ms-settings:appsfeatures"), ("تحديث ويندوز", "Windows Update", "ms-settings:windowsupdate"),
            ("البطارية والطاقة", "Battery / Power", "ms-settings:powersleep"), ("الإشعارات", "Notifications", "ms-settings:notifications"),
            ("التخزين", "Storage", "ms-settings:storagesense"), ("الطابعات", "Printers", "ms-settings:printers"),
            ("الماوس", "Mouse", "ms-settings:mousetouchpad"), ("لوحة المفاتيح واللغة", "Keyboard / Language", "ms-settings:regionlanguage"),
            ("الخصوصية والكاميرا", "Privacy / Camera", "ms-settings:privacy-webcam"), ("حول هذا الجهاز", "About this PC", "ms-settings:about"),
            ("إعدادات OpenTaskbar", "OpenTaskbar settings", "opentaskbar:settings"),
        };

        private static void EnsureAppsLoaded()
        {
            if (_appsLoading || (_apps.Count > 0 && DateTime.Now - _appsAt < TimeSpan.FromMinutes(10))) return;
            _appsLoading = true;
            var t = new Thread(() =>
            {
                var list = new List<(string, string)>();
                try
                {
                    // every app Windows knows about — desktop and Store apps alike
                    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                    dynamic folder = shell.NameSpace("shell:AppsFolder");
                    foreach (dynamic item in folder.Items())
                    {
                        string name = item.Name, path = item.Path;
                        if (string.IsNullOrWhiteSpace(name) || IsJunk(name)) continue;
                        list.Add((name, path));
                    }
                }
                catch (Exception ex) { App.Log(ex); }
                _apps = list;
                _appsAt = DateTime.Now;
                _appsLoading = false;
            }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
        private static DateTime _appsAt;

        /// <summary>Start-menu clutter that is not an app (uninstallers, readmes, web links…).</summary>
        private static bool IsJunk(string name)
        {
            var n = name.ToLowerInvariant();
            string[] junk = { "uninstall", "إلغاء تثبيت", "readme", "read me", "release notes", "revision history", "visit ", "website", "documentation", "license", "reset preferences", "what's new", "changelog", "manual" };
            return junk.Any(j => n.Contains(j));
        }

        private static void RefreshFiles()
        {
            Task.Run(() =>
            {
                var list = new List<(string, string)>();
                try
                {
                    var recent = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
                    foreach (var f in new DirectoryInfo(recent).EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTime).Take(150))
                        list.Add((Path.GetFileNameWithoutExtension(f.Name), f.FullName));
                }
                catch { }
                foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Desktop), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Services.DownloadsService.DownloadsFolder() })
                {
                    try
                    {
                        foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos().Where(x => (x.Attributes & FileAttributes.Hidden) == 0).OrderByDescending(x => x.LastWriteTime).Take(250))
                            list.Add((e.Name, e.FullName));
                    }
                    catch { }
                }
                _files = list;
            });
        }

        protected override void OnClosed(EventArgs e)
        {
            FrameClock.Tick -= OnFrame;
            _glass?.Dispose();
            base.OnClosed(e);
        }
    }
}
