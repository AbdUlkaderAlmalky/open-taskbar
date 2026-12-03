using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenTaskbar.Core;
using OpenTaskbar.Services;
using static OpenTaskbar.Island.IslandWindow;

namespace OpenTaskbar.Island
{
    /// <summary>The island's expanded dashboard: overview, per-app usage and Claude details pages.</summary>
    internal sealed class ExpandedPanel : Grid
    {
        public const double PanelHeight = 248;
        private const int Pages = 5;
        private readonly Canvas _viewport = new() { ClipToBounds = true };
        private readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal };
        private readonly TranslateTransform _slide = new();
        private readonly Spring _page = new Spring(0).Configure(0.42, 0.86);
        private int _pageIndex;
        private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 9) };

        // overview
        private TextBlock _time, _date, _battText, _battGlyph, _net;
        private Ring _claudeRing;
        private TextBlock _claudeTitle, _claudeSub, _claudeReset, _claudeToday;
        private Meter _weekMeter;
        private TextBlock _weekText;
        private Meter _cpuMeter, _ramMeter;
        private TextBlock _cpuText, _ramText, _netText;
        private Sparkline _cpuSpark;
        private Image _mediaArt;
        private TextBlock _mediaTitle, _mediaArtist, _playGlyph;
        private Meter _mediaProgress;
        private FrameworkElement _mediaBody, _mediaEmpty;
        // apps
        private StackPanel _appsList, _watchedList;
        // claude page
        private Ring _bigRing;
        private TextBlock _bigTitle, _bigSub, _inTok, _outTok, _cacheTok, _burn, _msgs, _modelLine;
        private BarChart _week;
        private Meter _weekMeter2; private TextBlock _weekText2;

        private static readonly Color Dim = Color.FromArgb(0x9A, 0xFF, 0xFF, 0xFF);
        private static readonly Color CardBg = Color.FromArgb(0x17, 0xFF, 0xFF, 0xFF);

        public ExpandedPanel()
        {
            _strip.RenderTransform = _slide;
            _viewport.Children.Add(_strip);
            Children.Add(_viewport);
            Children.Add(_dots);
            FrameClock.Tick += Tick;
            ClipboardService.Instance.Changed += () => { if (IsVisible) RefreshClipboard(); };
            IsVisibleChanged += (s, e) => { if (IsVisible) RefreshClipboard(); };
            Rebuild();
        }

        public void Rebuild()
        {
            FlowDirection = L.Flow;
            _strip.Children.Clear();
            _strip.Children.Add(BuildOverview());
            _strip.Children.Add(BuildApps());
            _strip.Children.Add(BuildClaude());
            _strip.Children.Add(BuildShelf());
            _strip.Children.Add(BuildClipboard());
            _dots.Children.Clear();
            for (int i = 0; i < Pages; i++)
            {
                int idx = i;
                var d = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(3, 0, 3, 0), Background = Brushes.White, Cursor = Cursors.Hand };
                d.MouseLeftButtonUp += (s, e) => { e.Handled = true; GoTo(idx); };
                _dots.Children.Add(d);
            }
            UpdateDots();
            Refresh();
        }

        public void Scroll(int dir) => GoTo(Math.Clamp(_pageIndex + dir, 0, Pages - 1));

        private void GoTo(int i)
        {
            _pageIndex = i;
            _page.Target = i;
            UpdateDots();
            Refresh();
            FrameClock.Wake();
        }

        private void UpdateDots()
        {
            for (int i = 0; i < _dots.Children.Count; i++)
            {
                var d = (Border)_dots.Children[i];
                d.Opacity = i == _pageIndex ? 0.95 : 0.3;
                d.Width = i == _pageIndex ? 16 : 6;
            }
        }

        private void Tick(double dt)
        {
            if (!IsVisible) return;
            double w = AppSettings.Current.Island.ExpandedWidth;
            foreach (FrameworkElement p in _strip.Children)
            {
                // each page occupies exactly one viewport width including its margin
                p.Width = Math.Max(0, w - p.Margin.Left - p.Margin.Right);
                p.Height = Math.Max(0, PanelHeight - 22 - p.Margin.Top - p.Margin.Bottom);
            }
            _viewport.Width = w; _viewport.Height = PanelHeight - 22;
            _page.Step(dt);
            _slide.X = -_page.Value * w;
            if (!_page.IsResting) FrameClock.KeepAlive();
        }

        // ------------------------------------------------------------------ builders
        private static Border Card(UIElement child, Thickness margin) => new()
        {
            Background = new SolidColorBrush(CardBg),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = margin,
            Child = child
        };

        private static TextBlock T(string s, double size, FontWeight w, Color c) => Text(s, size, w, c);

        private FrameworkElement BuildOverview()
        {
            var root = new Grid { Margin = new Thickness(18, 14, 18, 4) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition());

            // header: clock + status
            var header = new Grid { Margin = new Thickness(4, 0, 4, 10) };
            _time = T("", 26, FontWeights.SemiBold, Colors.White);
            _date = T("", 12, FontWeights.Normal, Dim);
            _date.Margin = new Thickness(10, 6, 0, 0);
            var left = new StackPanel { Orientation = Orientation.Horizontal, Children = { _time, _date } };
            _battGlyph = Glyph("", 16, Colors.White);
            _battText = T("", 12.5, FontWeights.SemiBold, Colors.White); _battText.Margin = new Thickness(5, 0, 12, 0);
            _net = T("", 11.5, FontWeights.Normal, Dim); _net.FlowDirection = FlowDirection.LeftToRight;
            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Children = { _net, new Border { Width = 12 }, _battGlyph, _battText } };
            var settingsBtn = Glyph("", 15, Dim);
            settingsBtn.Cursor = Cursors.Hand; settingsBtn.Margin = new Thickness(2, 0, 0, 0);
            settingsBtn.MouseLeftButtonUp += (s, e) => { e.Handled = true; App.OpenSettings("island"); };
            var timerBtn = Glyph("\uE916", 15, Dim);
            timerBtn.Cursor = Cursors.Hand; timerBtn.Margin = new Thickness(10, 0, 0, 0);
            timerBtn.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                var m = Theme.Menu();
                IslandWindow.AddTimerItems(m);
                m.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
                m.IsOpen = true;
            };
            right.Children.Add(timerBtn);
            right.Children.Add(settingsBtn);
            header.Children.Add(left); header.Children.Add(right);
            root.Children.Add(header);

            var cards = new Grid();
            Grid.SetRow(cards, 1);
            cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star) });
            cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.95, GridUnitType.Star) });
            cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });

            // Claude card
            _claudeRing = new Ring { Width = 54, Height = 54, Thickness = 6, CenterFontSize = 13 };
            _claudeTitle = T("Claude", 13.5, FontWeights.SemiBold, Colors.White);
            _claudeSub = T("", 11, FontWeights.Normal, Dim);
            _claudeReset = T("", 11, FontWeights.Normal, Dim);
            _claudeToday = T("", 11, FontWeights.Normal, Dim);
            _weekMeter = new Meter { Height = 5, AutoColor = true, Margin = new Thickness(0, 6, 0, 2) };
            _weekText = T("", 10.5, FontWeights.Normal, Dim);
            var cTop = new StackPanel { Orientation = Orientation.Horizontal };
            cTop.Children.Add(_claudeRing);
            var cInfo = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { ClaudeMark(13), new Border { Width = 5 }, _claudeTitle } };
            cInfo.Children.Add(titleRow); cInfo.Children.Add(_claudeSub); cInfo.Children.Add(_claudeReset);
            cTop.Children.Add(cInfo);
            var cBody = new StackPanel { Children = { cTop, _weekMeter, _weekText, _claudeToday } };
            var claudeCard = Card(cBody, new Thickness(0, 0, 6, 0));
            claudeCard.Cursor = Cursors.Hand;
            claudeCard.MouseLeftButtonUp += (s, e) => { e.Handled = true; GoTo(2); };
            cards.Children.Add(claudeCard);

            // System card
            _cpuText = T("", 11.5, FontWeights.SemiBold, Colors.White);
            _ramText = T("", 11.5, FontWeights.SemiBold, Colors.White);
            _netText = T("", 10.5, FontWeights.Normal, Dim); _netText.FlowDirection = FlowDirection.LeftToRight; _netText.HorizontalAlignment = HorizontalAlignment.Left;
            _cpuMeter = new Meter { Height = 5, Color = Color.FromRgb(0x64, 0xD2, 0xFF), Margin = new Thickness(0, 3, 0, 7) };
            _ramMeter = new Meter { Height = 5, Color = Color.FromRgb(0xBF, 0x5A, 0xF2), Margin = new Thickness(0, 3, 0, 7) };
            _cpuSpark = new Sparkline { Height = 22, Margin = new Thickness(0, 0, 0, 4) };
            var sys = new StackPanel { Children = { Row(L.T("cpu"), _cpuText), _cpuMeter, Row(L.T("ram"), _ramText), _ramMeter, _cpuSpark, _netText } };
            var sysCard = Card(sys, new Thickness(6, 0, 6, 0));
            sysCard.Cursor = Cursors.Hand;
            sysCard.MouseLeftButtonUp += (s, e) => { e.Handled = true; GoTo(1); };
            Grid.SetColumn(sysCard, 1);
            cards.Children.Add(sysCard);

            // Media card
            _mediaArt = new Image { Stretch = Stretch.UniformToFill };
            var art = new Border { Width = 52, Height = 52, CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)), Child = _mediaArt };
            art.Clip = new RectangleGeometry(new Rect(0, 0, 52, 52), 12, 12);
            _mediaTitle = T("", 12.5, FontWeights.SemiBold, Colors.White); _mediaTitle.TextTrimming = TextTrimming.CharacterEllipsis;
            _mediaArtist = T("", 11, FontWeights.Normal, Dim); _mediaArtist.TextTrimming = TextTrimming.CharacterEllipsis;
            var mt = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { _mediaTitle, _mediaArtist } };
            var top = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(art, System.Windows.Controls.Dock.Left);
            top.Children.Add(art); top.Children.Add(mt);
            _mediaProgress = new Meter { Height = 4, Color = Colors.White, Margin = new Thickness(0, 10, 0, 6) };
            _playGlyph = Glyph("", 20, Colors.White);
            var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
            controls.Children.Add(MediaButton("", 15, () => MediaService.Instance.Previous()));
            controls.Children.Add(MediaButton(null, 20, () => MediaService.Instance.PlayPause(), _playGlyph));
            controls.Children.Add(MediaButton("", 15, () => MediaService.Instance.Next()));
            var mb = new StackPanel { Children = { top, _mediaProgress, controls } };
            _mediaBody = mb;
            var empty = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var note = Glyph("", 26, Dim); note.HorizontalAlignment = HorizontalAlignment.Center;
            var nt = T(L.T("notPlaying"), 11.5, FontWeights.Normal, Dim); nt.HorizontalAlignment = HorizontalAlignment.Center; nt.Margin = new Thickness(0, 6, 0, 0);
            empty.Children.Add(note); empty.Children.Add(nt);
            _mediaEmpty = empty;
            var mediaCard = Card(new Grid { Children = { mb, empty } }, new Thickness(6, 0, 0, 0));
            Grid.SetColumn(mediaCard, 2);
            cards.Children.Add(mediaCard);

            root.Children.Add(cards);
            return root;
        }

        private static FrameworkElement Row(string label, TextBlock value)
        {
            var g = new Grid();
            g.Children.Add(Text(label, 11, FontWeights.Normal, Dim));
            value.HorizontalAlignment = HorizontalAlignment.Right;
            g.Children.Add(value);
            return g;
        }

        private static FrameworkElement MediaButton(string glyph, double size, Action click, TextBlock existing = null)
        {
            var tb = existing ?? Glyph(glyph, size, Colors.White);
            var b = new Border { Width = 38, Height = 30, Background = Brushes.Transparent, CornerRadius = new CornerRadius(15), Child = tb, Cursor = Cursors.Hand };
            tb.HorizontalAlignment = HorizontalAlignment.Center;
            var st = new ScaleTransform(1, 1, 19, 15);
            b.RenderTransform = st;
            b.MouseEnter += (s, e) => b.Background = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255));
            b.MouseLeave += (s, e) => { b.Background = Brushes.Transparent; st.ScaleX = st.ScaleY = 1; };
            b.MouseLeftButtonDown += (s, e) => { e.Handled = true; st.ScaleX = st.ScaleY = 0.88; };
            b.MouseLeftButtonUp += (s, e) => { e.Handled = true; st.ScaleX = st.ScaleY = 1; click(); };
            return b;
        }

        private FrameworkElement BuildApps()
        {
            var root = new Grid { Margin = new Thickness(18, 14, 18, 4) };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
            root.ColumnDefinitions.Add(new ColumnDefinition());
            _appsList = new StackPanel();
            var l = new StackPanel { Children = { T(L.T("topApps"), 13, FontWeights.SemiBold, Colors.White), new Border { Height = 6 }, _appsList } };
            root.Children.Add(Card(l, new Thickness(0, 0, 6, 0)));
            _watchedList = new StackPanel();
            var r = new StackPanel { Children = { T(L.T("monitor"), 13, FontWeights.SemiBold, Colors.White), new Border { Height = 6 }, _watchedList } };
            var rc = Card(r, new Thickness(6, 0, 0, 0));
            Grid.SetColumn(rc, 1);
            root.Children.Add(rc);
            return root;
        }

        private FrameworkElement BuildClaude()
        {
            var root = new Grid { Margin = new Thickness(18, 14, 18, 4) };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            root.ColumnDefinitions.Add(new ColumnDefinition());
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });

            _bigRing = new Ring { Width = 96, Height = 96, Thickness = 9, CenterFontSize = 20 };
            _bigTitle = T(L.T("weekly"), 12.5, FontWeights.SemiBold, Colors.White);
            _bigSub = T("", 11, FontWeights.Normal, Dim);
            _bigTitle.HorizontalAlignment = _bigSub.HorizontalAlignment = HorizontalAlignment.Center;
            var ringCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _bigRing, new Border { Height = 8 }, _bigTitle, _bigSub } };
            root.Children.Add(Card(ringCol, new Thickness(0, 0, 6, 0)));

            _inTok = T("", 12, FontWeights.SemiBold, Colors.White);
            _outTok = T("", 12, FontWeights.SemiBold, Colors.White);
            _cacheTok = T("", 12, FontWeights.SemiBold, Colors.White);
            _burn = T("", 12, FontWeights.SemiBold, Colors.White);
            _msgs = T("", 12, FontWeights.SemiBold, Colors.White);
            _modelLine = T("", 10.5, FontWeights.Normal, Dim); _modelLine.TextTrimming = TextTrimming.CharacterEllipsis;
            _weekMeter2 = new Meter { Height = 5, AutoColor = true, Margin = new Thickness(0, 3, 0, 6) };
            _weekText2 = T("", 12, FontWeights.SemiBold, Colors.White);
            var stats = new StackPanel
            {
                Children =
                {
                    T(L.T("today"), 13, FontWeights.SemiBold, Colors.White), new Border { Height = 4 },
                    Row(L.Arabic ? "إدخال" : "Input", _inTok), Row(L.Arabic ? "إخراج" : "Output", _outTok),
                    Row(L.Arabic ? "ذاكرة مؤقتة" : "Cache read", _cacheTok), Row(L.T("burn"), _burn), Row(L.Arabic ? "رسائل" : "Messages", _msgs),
                    Row(L.T("weekly"), _weekText2), _weekMeter2, _modelLine
                }
            };
            var sc = Card(stats, new Thickness(6, 0, 6, 0));
            Grid.SetColumn(sc, 1);
            root.Children.Add(sc);

            _week = new BarChart { Height = 150, Margin = new Thickness(0, 6, 0, 0) };
            var wk = new StackPanel { Children = { T(L.T("last7"), 13, FontWeights.SemiBold, Colors.White), _week } };
            var wc = Card(wk, new Thickness(6, 0, 0, 0));
            Grid.SetColumn(wc, 2);
            root.Children.Add(wc);
            return root;
        }

        // ------------------------------------------------------------------ shelf
        private WrapPanel _shelfItems;
        private TextBlock _shelfEmpty;

        private FrameworkElement BuildShelf()
        {
            var root = new Grid { Margin = new Thickness(18, 14, 18, 4) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition());
            var head = new DockPanel { Margin = new Thickness(4, 0, 4, 8) };
            var clear = T(L.T("clearAll"), 12, FontWeights.Normal, Dim);
            clear.Cursor = Cursors.Hand;
            clear.MouseLeftButtonUp += (s, e) => { e.Handled = true; AppSettings.Current.Shelf.Clear(); AppSettings.Commit(); RefreshShelf(); };
            DockPanel.SetDock(clear, System.Windows.Controls.Dock.Right);
            head.Children.Add(clear);
            head.Children.Add(T(L.T("shelf"), 15, FontWeights.SemiBold, Colors.White));
            root.Children.Add(head);
            _shelfItems = new WrapPanel();
            _shelfEmpty = T(L.T("shelfEmpty"), 12.5, FontWeights.Normal, Dim);
            _shelfEmpty.TextWrapping = TextWrapping.Wrap; _shelfEmpty.TextAlignment = TextAlignment.Center;
            _shelfEmpty.HorizontalAlignment = HorizontalAlignment.Center; _shelfEmpty.Margin = new Thickness(30, 40, 30, 0);
            var body = new Grid { Children = { new ScrollViewer { Content = _shelfItems, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, _shelfEmpty } };
            Grid.SetRow(body, 1);
            root.Children.Add(body);
            RefreshShelf();
            return root;
        }

        public void ShowShelf() => GoTo(3);
        public void ShowClipboard() => GoTo(4);
        /// <summary>The panel wants the island to collapse (e.g. before pasting into the app in front).</summary>
        public event Action CloseRequested;

        // ------------------------------------------------------------------ clipboard page
        private StackPanel _clipList;
        private TextBlock _clipEmpty;

        private FrameworkElement BuildClipboard()
        {
            var root = new Grid { Margin = new Thickness(18, 14, 18, 4) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition());
            var head = new DockPanel { Margin = new Thickness(4, 0, 4, 8) };
            var clear = T(L.T("clearAll"), 12, FontWeights.Normal, Dim);
            clear.Cursor = Cursors.Hand;
            clear.MouseLeftButtonUp += (s, e) => { e.Handled = true; ClipboardService.Instance.Clear(); };
            DockPanel.SetDock(clear, System.Windows.Controls.Dock.Right);
            head.Children.Add(clear);
            head.Children.Add(T(L.T("clipboard"), 15, FontWeights.SemiBold, Colors.White));
            root.Children.Add(head);
            _clipList = new StackPanel();
            // (the wheel flips the island's pages; a long list scrolls with its scrollbar)
            var scroller = new ScrollViewer { Content = _clipList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            _clipEmpty = T(AppSettings.Current.ClipboardHistory ? L.T("clipEmpty") : L.T("clipOff"), 12.5, FontWeights.Normal, Dim);
            _clipEmpty.TextWrapping = TextWrapping.Wrap; _clipEmpty.TextAlignment = TextAlignment.Center;
            _clipEmpty.HorizontalAlignment = HorizontalAlignment.Center; _clipEmpty.Margin = new Thickness(30, 40, 30, 0);
            var body = new Grid { Children = { scroller, _clipEmpty } };
            Grid.SetRow(body, 1);
            root.Children.Add(body);
            RefreshClipboard();
            return root;
        }

        private void RefreshClipboard()
        {
            if (_clipList == null) return;
            _clipList.Children.Clear();
            var items = ClipboardService.Instance.Items;
            foreach (var c in items.Where(x => x.Pinned).Concat(items.Where(x => !x.Pinned))) _clipList.Children.Add(ClipRow(c));
            _clipEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private FrameworkElement ClipRow(ClipEntry c)
        {
            FrameworkElement lead;
            string text;
            if (c.Image != null)
            {
                lead = new Border { CornerRadius = new CornerRadius(5), ClipToBounds = true, Child = new Image { Source = c.Image, Height = 34, MaxWidth = 60, Stretch = Stretch.Uniform } };
                text = $"{L.T("clipImage")}  {c.Image.PixelWidth}×{c.Image.PixelHeight}";
            }
            else if (c.Files != null)
            {
                lead = new Image { Source = Interop.ShellHelper.GetIcon(c.Files[0], 48), Width = 26, Height = 26 };
                text = c.Files.Length == 1 ? System.IO.Path.GetFileName(c.Files[0]) : $"{c.Files.Length} {L.T("files")}";
            }
            else
            {
                lead = Glyph("", 14, Dim);
                text = System.Text.RegularExpressions.Regex.Replace(c.Text.Trim(), @"\s+", " ");
                if (text.Length > 160) text = text[..160];
            }
            var leadBox = new Border { Width = 60, Child = lead, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            if (c.Image == null) { leadBox.Width = 30; lead.HorizontalAlignment = HorizontalAlignment.Center; }

            var title = T(text, 12.5, FontWeights.Normal, Colors.White);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            title.FlowDirection = Theme.DirOf(text);
            title.TextAlignment = title.FlowDirection == L.Flow ? TextAlignment.Left : TextAlignment.Right;
            title.VerticalAlignment = VerticalAlignment.Center;

            var pin = Glyph(c.Pinned ? "" : "", 12, c.Pinned ? Theme.Accent : Dim);
            var pinBox = new Border { Width = 26, Height = 26, Background = Brushes.Transparent, Child = pin, Cursor = Cursors.Hand, Opacity = c.Pinned ? 1 : 0 };
            pinBox.MouseLeftButtonDown += (s, e) => e.Handled = true;
            pinBox.MouseLeftButtonUp += (s, e) => { e.Handled = true; ClipboardService.Instance.TogglePin(c); };
            var time = T(Ago(c.At), 10.5, FontWeights.Normal, Dim);
            time.VerticalAlignment = VerticalAlignment.Center; time.Margin = new Thickness(6, 0, 2, 0);

            var row = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(leadBox, System.Windows.Controls.Dock.Left);
            DockPanel.SetDock(pinBox, System.Windows.Controls.Dock.Right);
            DockPanel.SetDock(time, System.Windows.Controls.Dock.Right);
            row.Children.Add(leadBox);
            row.Children.Add(pinBox);
            row.Children.Add(time);
            row.Children.Add(title);
            var cell = new Border { Child = row, Padding = new Thickness(8, 5, 4, 5), Margin = new Thickness(0, 0, 0, 2), CornerRadius = new CornerRadius(10), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = c.Text != null && c.Text.Length > 160 ? c.Text[..Math.Min(c.Text.Length, 600)] : null };
            cell.MouseEnter += (s, e) => { cell.Background = new SolidColorBrush(Color.FromArgb(0x1E, 255, 255, 255)); pinBox.Opacity = 1; };
            cell.MouseLeave += (s, e) => { cell.Background = Brushes.Transparent; pinBox.Opacity = c.Pinned ? 1 : 0; };
            cell.MouseLeftButtonDown += (s, e) => e.Handled = true;
            cell.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                CloseRequested?.Invoke();
                ClipboardService.Instance.Paste(c);
            };
            return cell;
        }

        private static string Ago(DateTime t)
        {
            var d = DateTime.Now - t;
            if (d.TotalSeconds < 60) return L.Arabic ? "الآن" : "now";
            if (d.TotalMinutes < 60) return L.Arabic ? $"{(int)d.TotalMinutes} د" : $"{(int)d.TotalMinutes}m";
            if (d.TotalHours < 24) return L.Arabic ? $"{(int)d.TotalHours} س" : $"{(int)d.TotalHours}h";
            return t.ToString("d MMM", IslandWindow.Culture);
        }
        public void ShowPage(int page) => GoTo(Math.Clamp(page, 0, Pages - 1));

        public void RefreshShelf()
        {
            if (_shelfItems == null) return;
            _shelfItems.Children.Clear();
            var list = AppSettings.Current.Shelf;
            list.RemoveAll(p => !File.Exists(p) && !Directory.Exists(p));
            foreach (var path in list.ToList()) _shelfItems.Children.Add(ShelfItem(path));
            _shelfEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private FrameworkElement ShelfItem(string path)
        {
            var img = new Image { Source = Interop.ShellHelper.GetIcon(path, 96), Width = 44, Height = 44 };
            var name = T(System.IO.Path.GetFileName(path), 11, FontWeights.Normal, Colors.White);
            name.TextTrimming = TextTrimming.CharacterEllipsis; name.MaxWidth = 76; name.FlowDirection = Theme.DirOf(name.Text); name.HorizontalAlignment = HorizontalAlignment.Center;
            var remove = new Border
            {
                Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x40, 0x40, 0x44)),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Opacity = 0, Cursor = Cursors.Hand,
                Child = new TextBlock { Text = "", FontFamily = Theme.Icons, FontSize = 8, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            var cell = new Grid { Width = 84, Height = 84, Margin = new Thickness(2), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = path };
            cell.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { img, name } });
            cell.Children.Add(remove);
            cell.MouseEnter += (s, e) => { remove.Opacity = 1; cell.Background = new SolidColorBrush(Color.FromArgb(0x1E, 255, 255, 255)); };
            cell.MouseLeave += (s, e) => { remove.Opacity = 0; cell.Background = Brushes.Transparent; };
            // the ✕ acts on press and stops the event, so the cell never captures the mouse for it
            // (otherwise the release would go to the captured cell and open the file instead)
            remove.MouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                AppSettings.Current.Shelf.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
                AppSettings.Commit();
                RefreshShelf();
            };
            remove.MouseLeftButtonUp += (s, e) => e.Handled = true;
            Point down = default; bool pressed = false;
            cell.MouseLeftButtonDown += (s, e) => { down = e.GetPosition(cell); pressed = true; cell.CaptureMouse(); e.Handled = true; };
            cell.MouseMove += (s, e) =>
            {
                if (!pressed || e.LeftButton != MouseButtonState.Pressed) return;
                var p = e.GetPosition(cell);
                if (Math.Abs(p.X - down.X) + Math.Abs(p.Y - down.Y) < 8) return;
                pressed = false;
                cell.ReleaseMouseCapture();
                var result = DragDrop.DoDragDrop(cell, new DataObject(DataFormats.FileDrop, new[] { path }), DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
                // a file moved elsewhere leaves the shelf automatically
                if (result == DragDropEffects.Move || !File.Exists(path) && !Directory.Exists(path)) { AppSettings.Current.Shelf.Remove(path); AppSettings.Commit(); RefreshShelf(); }
            };
            cell.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                cell.ReleaseMouseCapture();
                if (!pressed) return;
                pressed = false;
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
            };
            return cell;
        }

        // ------------------------------------------------------------------ data
        public void Refresh()
        {
            if (_time == null) return;
            var now = DateTime.Now;
            var culture = Culture;
            _time.Text = now.ToString("h:mm");
            _date.Text = now.ToString("dddd، d MMMM", culture).Replace("،", L.Arabic ? "،" : ",");

            var sys = SystemMonitor.Instance.Snapshot;
            _battGlyph.Text = BatteryGlyph(sys);
            _battGlyph.Foreground = new SolidColorBrush(sys.Charging ? Color.FromRgb(0x30, 0xD1, 0x58) : Colors.White);
            _battText.Text = sys.Battery >= 0 ? sys.Battery + "%" : "";
            _net.Text = $"↓ {SystemMonitor.FormatRate(sys.NetDown)}   ↑ {SystemMonitor.FormatRate(sys.NetUp)}";

            _cpuText.Text = $"{sys.Cpu:0}%";
            _cpuMeter.Value = sys.Cpu / 100;
            _ramText.Text = $"{sys.Ram:0}%";
            _ramMeter.Value = sys.Ram / 100;
            _cpuSpark.Update(sys.CpuHistory);
            _netText.Text = $"{SystemMonitor.FormatBytes(sys.RamUsed)} / {SystemMonitor.FormatBytes(sys.RamTotal)}";

            var c = ClaudeUsageService.Instance.Snapshot;
            double f = c.HasWeekly ? c.WeeklyFraction : 0;
            string pct = c.HasWeekly ? $"{f * 100:0}%" : "—";
            string reset = c.WeeklyReset.HasValue ? $"{L.T("resetsIn")} {Countdown(c.WeeklyReset.Value)}" : "";
            var ringColor = Theme.UsageColor(f) == Theme.UsageColor(0) ? Theme.ClaudeOrange : Theme.UsageColor(f);
            _claudeRing.Value = f;
            _claudeRing.Color = ringColor;
            _claudeRing.CenterText = pct;
            _claudeRing.InvalidateVisual();
            _claudeSub.Text = !c.HasData && !c.LiveAvailable ? L.T("noClaude") : c.HasWeekly ? L.T("weekly") : L.T("needCalib");
            _claudeReset.Text = reset;
            _weekMeter.Visibility = Visibility.Collapsed;
            _weekText.Text = $"{ClaudeUsageService.FormatTokens(c.WeekTokens)} {L.T("weekTokens")}";
            _claudeToday.Text = $"{L.T("today")}: {ClaudeUsageService.FormatTokens(c.TodayTokens)} {L.T("tokens")}";

            var m = MediaService.Instance.Current;
            _mediaBody.Visibility = m.HasSession ? Visibility.Visible : Visibility.Collapsed;
            _mediaEmpty.Visibility = m.HasSession ? Visibility.Collapsed : Visibility.Visible;
            if (m.HasSession)
            {
                _mediaArt.Source = m.Art;
                _mediaTitle.Text = m.Title;
                _mediaArtist.Text = m.Artist;
                _playGlyph.Text = m.IsPlaying ? "" : "";
                _mediaProgress.Value = m.Duration.TotalSeconds > 0 ? m.LivePosition.TotalSeconds / m.Duration.TotalSeconds : 0;
                _mediaProgress.Color = ArtColor(m.Art);
            }

            // apps page
            if (_pageIndex == 1) RefreshApps(sys);

            // claude page
            _bigRing.Value = f;
            _bigRing.Color = ringColor;
            _bigRing.CenterText = pct;
            _bigRing.InvalidateVisual();
            _bigSub.Text = c.HasWeekly ? reset : L.T("needCalib");
            _inTok.Text = ClaudeUsageService.FormatTokens(c.TodayInput + c.TodayCacheWrite);
            _outTok.Text = ClaudeUsageService.FormatTokens(c.TodayOutput);
            _cacheTok.Text = ClaudeUsageService.FormatTokens(c.TodayCacheRead);
            _burn.Text = c.BurnPerMinute > 0 ? ClaudeUsageService.FormatTokens(c.BurnPerMinute) + L.T("perMin") : "—";
            _msgs.Text = c.TodayMessages.ToString();
            _weekText2.Text = ClaudeUsageService.FormatTokens(c.WeekTokens);
            _weekMeter2.Visibility = c.HasWeekly ? Visibility.Visible : Visibility.Collapsed;
            _weekMeter2.Value = f;
            _modelLine.Text = string.Join("  ·  ", c.TodayByModel.OrderByDescending(kv => kv.Value).Take(3).Select(kv => $"{kv.Key} {ClaudeUsageService.FormatTokens(kv.Value)}"));
            var labels = Enumerable.Range(0, 7).Select(i => culture.DateTimeFormat.GetShortestDayName(now.Date.AddDays(i - 6).DayOfWeek)).ToArray();
            _week.Highlight = 6;
            _week.Update(c.Last7Days.Select(v => (double)v).ToArray(), labels);
        }

        private void RefreshApps(SystemSnapshot sys)
        {
            _appsList.Children.Clear();
            foreach (var a in sys.TopApps.Take(5)) _appsList.Children.Add(AppRow(a, true));
            if (sys.TopApps.Count == 0) _appsList.Children.Add(Text("…", 12, FontWeights.Normal, Dim));
            _watchedList.Children.Clear();
            foreach (var a in sys.Watched.Take(5)) _watchedList.Children.Add(AppRow(a, false));
        }

        private static FrameworkElement AppRow(AppUsage a, bool showBar)
        {
            var g = new Grid { Margin = new Thickness(0, 2, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            var name = Text(a.Name + (a.Count > 1 ? $" ({a.Count})" : ""), 11.5, FontWeights.Normal, Colors.White);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var cpu = Text($"{a.Cpu:0.0}%", 11.5, FontWeights.SemiBold, a.Cpu > 25 ? Color.FromRgb(0xFF, 0x9F, 0x0A) : Color.FromRgb(0x64, 0xD2, 0xFF));
            cpu.HorizontalAlignment = HorizontalAlignment.Right;
            var mem = Text(a.Memory > 0 ? SystemMonitor.FormatBytes(a.Memory) : "—", 11, FontWeights.Normal, Dim);
            mem.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(cpu, 1); Grid.SetColumn(mem, 2);
            g.Children.Add(name); g.Children.Add(cpu); g.Children.Add(mem);
            if (!showBar) return g;
            var meter = new Meter { Height = 3, Color = Color.FromArgb(0xB0, 0x64, 0xD2, 0xFF), Margin = new Thickness(0, 1, 0, 0) };
            meter.Value = Math.Min(1, a.Cpu / 50);
            return new StackPanel { Children = { g, meter } };
        }
    }
}
