using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using OpenTaskbar.Core;
using OpenTaskbar.Glass;
using OpenTaskbar.Interop;

namespace OpenTaskbar.Dock
{
    /// <summary>
    /// The glass dock. A transparent, non-activating WPF layer draws icons/labels; a GlassSurface
    /// directly beneath renders the live-blur material. Everything moves with springs.
    /// </summary>
    public sealed class DockWindow : Window
    {
        private readonly WindowTracker _tracker;
        private GlassSurface _glass;
        private GlassShape _bg;
        private readonly Canvas _stage = new() { ClipToBounds = false };
        private readonly Rectangle _hit = new() { Fill = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
        private readonly Border _tip;
        private readonly TextBlock _tipText;
        private readonly Spring _tipOpacity = new Spring(0).Configure(0.22, 1);
        private readonly Spring _hover = new Spring(0).Configure(0.3, 1);
        private readonly Spring _hide = new Spring(0);
        private readonly List<DockItem> _items = new();
        private readonly List<string> _runningOrder = new();
        private readonly Dictionary<string, string> _lnkTargets = new(StringComparer.OrdinalIgnoreCase);
        private DockItem _hoverItem, _pressItem, _dragItem;
        private Point _pressPoint;
        private bool _dragRemove;
        private double _mouseX = -1, _mouseY = -1;
        private bool _mouseInside, _wantHidden, _fullscreen, _menuOpen;
        private double _dpi = 1;
        private Native.MONITORINFO _mon;
        private IntPtr _hwnd;
        private bool _appBarRegistered;
        private int _appBarMsg;
        private DateTime _lastInside = DateTime.MinValue;
        private readonly DispatcherTimer _autoHideTimer, _clockTimer;
        private Rect _bgRect;   // DIPs, last frame

        /// <summary>The display this dock lives on, and its companions there.</summary>
        public ScreenRef Screen { get; }
        public Island.IslandWindow Island { get; set; }
        public MenuBar.MenuBarWindow MenuBar { get; set; }
        public bool Active { get; private set; } = true;

        public DockWindow(WindowTracker tracker, ScreenRef screen)
        {
            _tracker = tracker;
            Screen = screen;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = false;   // GPU-composited transparent window (see FastWindow)
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = false;
            Title = "OpenTaskbar Dock";
            AllowDrop = true;
            UseLayoutRounding = false;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

            // macOS dock label: small, dark, softly rounded, hairline edge
            _tipText = new TextBlock { Foreground = new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF)), FontSize = 12, FontFamily = Theme.UiFont, FontWeight = FontWeights.Medium };
            _tip = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xEC, 0x2A, 0x2A, 0x2C)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(0.5),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(9, 3, 9, 4),
                Child = _tipText,
                IsHitTestVisible = false,
                Opacity = 0,
                Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.35, Direction = 270 }
            };
            _stage.Children.Add(_hit);
            Panel.SetZIndex(_tip, 1000);
            _stage.Children.Add(_tip);
            Content = _stage;

            _stage.MouseMove += (s, e) => OnMouse(e.GetPosition(_stage));
            _stage.MouseLeave += (s, e) => { _mouseInside = false; _lastInside = DateTime.Now; _bg?.SetLight(null); Dirty(); };
            _stage.MouseRightButtonUp += (s, e) => { if (!e.Handled) ShowDockMenu(); };
            Drop += OnDrop;
            DragOver += (s, e) =>
            {
                bool files = e.Data.GetDataPresent(DataFormats.FileDrop);
                SetTrashHighlight(files && TrashAt(e.GetPosition(_stage).X) != null);
                e.Effects = files ? DragDropEffects.Link : DragDropEffects.None;
                e.Handled = true;
            };
            DragLeave += (s, e) => SetTrashHighlight(false);

            _autoHideTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(110), DispatcherPriority.Normal, (s, e) => UpdateAutoHide(), Dispatcher);
            _clockTimer = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (s, e) => { UpdateClock(); RefreshTrash(); }, Dispatcher);

            SourceInitialized += OnSourceInitialized;
            _tracker.Changed += SyncItems;
            _tracker.Flash += OnFlash;
            Badges.Start();
            Badges.Changed += () => { if (Active) UpdateBadges(); };
            _tracker.ForegroundChanged += () => { UpdateDots(); UpdateAutoHide(); };
            AppSettings.Changed += OnSettingsChanged;
            Appearance.Changed += () => { if (!Active) return; ApplyMaterial(); Recolor(); };
            TimeTheme.Changed += () => { if (Active) ApplyMaterial(); };
            FrameClock.Tick += OnFrame;
        }

        // ------------------------------------------------------------------ setup / placement
        private void OnSourceInitialized(object sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            FastWindow.MakeTransparent(_hwnd);
            Native.SetToolWindow(_hwnd, noActivate: true);
            var src = HwndSource.FromHwnd(_hwnd);
            src.AddHook(WndProc);
            _appBarMsg = Native.RegisterWindowMessage("OpenTaskbar.AppBar");
        }

        public void Start()
        {
            // the window handle (and so the real DPI) must exist before the first layout
            _hwnd = new WindowInteropHelper(this).EnsureHandle();
            _glass = new GlassSurface();
            _bg = _glass.AddShape();
            new WindowInteropHelper(this).Owner = _glass.Handle;
            ApplyMaterial();
            Place();
            Show();
            _glass.Show();
            PositionGlass();
            ImportTaskbarPinsOnce();
            SyncItems();
            UpdateClock();
            _autoHideTimer.Start();
            _clockTimer.Start();
            UpdateAppBar();
            Dirty();
        }

        private DockSettings S => AppSettings.Current.Dock;

        private double MaxScale => S.Magnification ? Math.Max(1, S.MagnifyScale) : 1.12;

        private void Place()
        {
            _mon = Screen.Info;
            _dpi = Native.GetDpiForWindow(_hwnd) / 96.0;
            if (_dpi <= 0) _dpi = 1;
            var r = _mon.rcMonitor;
            double heightDip = S.IconSize * MaxScale + S.Padding * 2 + S.BottomMargin + 56 + S.IconSize * 0.9;
            int hPx = (int)Math.Ceiling(heightDip * _dpi);
            Left = r.Left / _dpi;
            Top = (r.Bottom - hPx) / _dpi;
            Width = r.Width / _dpi;
            Height = hPx / _dpi;
            _stage.Width = Width; _stage.Height = Height;
            if (_hwnd != IntPtr.Zero)
                Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, r.Left, r.Bottom - hPx, r.Width, hPx, Native.SWP_NOACTIVATE);
            PositionGlass();
        }

        private void PositionGlass()
        {
            if (_glass == null || _hwnd == IntPtr.Zero) return;
            Native.GetWindowRect(_hwnd, out var wr);
            _glass.SetBounds(wr.Left, wr.Top, wr.Width, wr.Height, IntPtr.Zero);
        }

        private void ApplyMaterial()
        {
            if (_bg == null) return;
            var m = GlassSurface.MaterialFrom(S.Glass, 30);
            m.FlatBorder = true;   // macOS dock: an even light hairline all round…
            m.Outline = 0.42;      // …and a thin dark line just outside it
            _bg.SetMaterial(m);
        }

        /// <summary>Shows / hides this dock when its display is connected / disconnected.</summary>
        public void SetActive(bool on)
        {
            Active = on;
            if (on) OnSettingsChanged();
            else { _preview?.BeginClose(); _stack?.BeginClose(); Hide(); _glass?.Hide(); UnregisterAppBar(); }
        }

        /// <summary>Display arrangement changed: move to the screen's new bounds.</summary>
        public void Relocate() { if (Active) { Place(); RefreshAppBar(); Dirty(); } }

        private void OnSettingsChanged()
        {
            if (!Active) return;
            if (!S.Enabled) { Hide(); _glass?.Hide(); UnregisterAppBar(); return; }
            if (!IsVisible) { Show(); _glass?.Show(); }
            Motion.Apply(_hide, 0.9, 0.95);
            foreach (var it in _items) Motion.Apply(it.Appear, 0.9);
            ApplyMaterial();
            Place();
            SyncItems();
            UpdateAppBar();
            Dirty();
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            Dispatcher.BeginInvoke(new Action(() => { Place(); UpdateAppBar(); Dirty(); }));
        }

        // ------------------------------------------------------------------ items
        private void ImportTaskbarPinsOnce()
        {
            if (!S.ImportedPins)
            {
                S.ImportedPins = true;
                try
                {
                    var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
                    if (Directory.Exists(dir))
                        foreach (var f in Directory.GetFiles(dir, "*.lnk").OrderBy(f => f))
                            if (!S.Pinned.Contains(f, StringComparer.OrdinalIgnoreCase)) S.Pinned.Add(f);
                    if (S.Pinned.Count == 0)
                        S.Pinned.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
                }
                catch { }
            }
            if (!S.AddedDownloadsStack)
            {
                // a Downloads stack on the right side of the dock, like macOS
                S.AddedDownloadsStack = true;
                var dl = Services.DownloadsService.DownloadsFolder();
                if (Directory.Exists(dl) && !S.Pinned.Contains(dl, StringComparer.OrdinalIgnoreCase)) S.Pinned.Add(dl);
            }
            AppSettings.SaveNow();
        }

        private string MatchKeyForPin(string pin)
        {
            if (pin.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                if (!_lnkTargets.TryGetValue(pin, out var t))
                {
                    var (target, _) = ShellHelper.ResolveShortcut(pin);
                    t = !string.IsNullOrEmpty(target) && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? target : pin;
                    _lnkTargets[pin] = t;
                }
                return DockItem.Normalize(t);
            }
            return DockItem.Normalize(pin);
        }

        private void SyncItems()
        {
            if (!Active) return;   // display disconnected: re-synced when it comes back
            if (!S.Enabled) return;
            var desired = new List<DockItem>();
            DockItem Get(string key, Func<DockItem> make)
            {
                var existing = _items.FirstOrDefault(i => i.Key == key && !i.Removing);
                if (existing != null) return existing;
                var n = make();
                n.Key = key;
                return n;
            }

            if (S.ShowStartButton) desired.Add(Get("::start", () => new DockItem { Kind = DockItemKind.Start, Name = L.T("start") }));

            var windowsByKey = _tracker.Windows.GroupBy(w => DockItem.Normalize(w.ExePath)).ToDictionary(g => g.Key, g => g.ToList());
            var used = new HashSet<string>();
            var stacks = new List<DockItem>();
            foreach (var pin in S.Pinned)
            {
                string key = MatchKeyForPin(pin);
                if (!used.Add(key)) continue;
                bool isFolder = Directory.Exists(pin);
                var item = Get(key, () => new DockItem
                {
                    Kind = isFolder ? DockItemKind.Stack : DockItemKind.App,
                    LaunchPath = pin,
                    Name = DockItem.FriendlyName(pin),
                    Icon = ShellHelper.GetIcon(pin, 128)
                });
                item.Pinned = true;
                item.LaunchPath = pin;
                if (item.Kind == DockItemKind.Stack) stacks.Add(item); else desired.Add(item);
            }

            if (S.ShowRunningApps)
            {
                foreach (var key in windowsByKey.Keys) if (!_runningOrder.Contains(key)) _runningOrder.Add(key);
                _runningOrder.RemoveAll(k => !windowsByKey.ContainsKey(k));
                var running = _runningOrder.Where(k => !used.Contains(k)).ToList();
                if (running.Count > 0)
                {
                    desired.Add(Get("::sep1", () => new DockItem { Kind = DockItemKind.Separator }));
                    foreach (var key in running)
                    {
                        var w = windowsByKey[key][0];
                        var item = Get(key, () => new DockItem
                        {
                            Kind = DockItemKind.App,
                            LaunchPath = w.ExePath,
                            Name = DockItem.FriendlyName(w.ExePath),
                            Icon = ShellHelper.GetIcon(w.ExePath, 128) ?? ShellHelper.GetWindowIcon(w.Handle)
                        });
                        item.Pinned = false;
                        desired.Add(item);
                    }
                }
            }

            if (S.ShowSettingsButton || S.ShowClock || S.ShowTrash || stacks.Count > 0)
            {
                desired.Add(Get("::sep2", () => new DockItem { Kind = DockItemKind.Separator }));
                desired.AddRange(stacks);
                if (S.ShowSettingsButton) desired.Add(Get("::settings", () => new DockItem { Kind = DockItemKind.Settings, Name = L.T("settings") }));
                if (S.ShowClock) desired.Add(Get("::clock:" + S.ClockStyle, () => new DockItem { Kind = DockItemKind.Clock, Name = DateTime.Now.ToLongDateString() }));
                if (S.ShowTrash) desired.Add(Get("::trash", () => new DockItem { Kind = DockItemKind.Trash, Name = L.T("trash") }));
            }

            // assign windows + launch bounce landing
            foreach (var it in desired.Where(d => d.Kind == DockItemKind.App))
            {
                bool wasRunning = it.Running;
                it.Windows = windowsByKey.TryGetValue(it.Key, out var ws) ? ws : new List<AppWindow>();
                if (!wasRunning && it.Running) it.LandBounce();
                UpdateBadge(it);
            }

            // removed items animate out
            foreach (var old in _items.Where(i => !desired.Contains(i) && !i.Removing))
            {
                old.Removing = true;
                old.Appear.Target = 0;
            }

            // merge: keep removing items at their previous relative position
            var merged = MergeOrder(_items, desired);
            _items.Clear();
            _items.AddRange(merged);

            foreach (var it in _items)
            {
                if (it.View == null) CreateView(it);
                if (!it.Removing) it.Appear.Target = 1;
            }
            UpdateDots();
            Dirty();
        }

        private static List<DockItem> MergeOrder(List<DockItem> old, List<DockItem> desired)
        {
            var result = new List<DockItem>(desired);
            for (int i = 0; i < old.Count; i++)
            {
                var o = old[i];
                if (!o.Removing || desired.Contains(o)) continue;
                // insert after its previous neighbour if that still exists
                int idx = 0;
                for (int j = i - 1; j >= 0; j--)
                {
                    int k = result.IndexOf(old[j]);
                    if (k >= 0) { idx = k + 1; break; }
                }
                result.Insert(Math.Min(idx, result.Count), o);
            }
            return result;
        }

        private void CreateView(DockItem it)
        {
            FrameworkElement content;
            switch (it.Kind)
            {
                case DockItemKind.Start: content = Theme.StartIcon(); break;
                case DockItemKind.Settings: content = Theme.SettingsIcon(); break;
                case DockItemKind.Separator:
                    content = new Rectangle { Fill = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)), Width = 1, RadiusX = 0.5, RadiusY = 0.5 };
                    break;
                case DockItemKind.Trash:
                    content = it.TrashView = new TrashIcon { Full = RecycleBin.Count > 0 };
                    break;
                case DockItemKind.Clock when S.ClockStyle != DockClockStyle.Digital:
                    content = new LiveIcon(S.ClockStyle == DockClockStyle.Calendar ? LiveIconKind.Calendar : LiveIconKind.Clock);
                    break;
                case DockItemKind.Clock:
                    it.ClockTime = new TextBlock { Foreground = Brushes.White, FontFamily = Theme.DisplayFont, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
                    it.ClockDate = new TextBlock { Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)), FontFamily = Theme.UiFont, HorizontalAlignment = HorizontalAlignment.Center };
                    content = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { it.ClockTime, it.ClockDate } };
                    break;
                default:
                    if (it.Kind == DockItemKind.App && LiveIcon.For(it) is var live && live != LiveIconKind.None)
                    {
                        content = new LiveIcon(live);   // calendar shows today's date, clock ticks
                        break;
                    }
                    it.Image = new Image { Source = it.Icon ?? Theme.GenericAppIcon(), Stretch = Stretch.Uniform };
                    RenderOptions.SetBitmapScalingMode(it.Image, BitmapScalingMode.HighQuality);
                    content = it.Image;
                    break;
            }
            var host = new Grid { Background = Brushes.Transparent, Children = { content }, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1) };
            if (it.Kind == DockItemKind.App)
            {
                it.Overlay = new IconOverlay();
                host.Children.Add(it.Overlay);
                UpdateBadge(it);
            }
            it.View = host;
            if (it.Kind != DockItemKind.Separator)
            {
                host.MouseEnter += (s, e) => { _hoverItem = it; EnsurePopupTimer(); Dirty(); };
                host.MouseLeave += (s, e) => { if (_hoverItem == it) _hoverItem = null; Dirty(); };
                host.MouseLeftButtonDown += (s, e) => OnItemDown(it, e);
                host.MouseMove += (s, e) => OnItemMove(it, e);
                host.MouseLeftButtonUp += (s, e) => OnItemUp(it, e);
                host.MouseRightButtonUp += (s, e) => { e.Handled = true; ShowItemMenu(it); };
                // capture stolen (Alt+Tab, Ctrl+Alt+Del, UAC…) mid-press/drag: drop the gesture cleanly
                host.LostMouseCapture += (s, e) =>
                {
                    if (_releasing || (_pressItem != it && _dragItem != it)) return;
                    it.Press.Target = 1; it.DragOffset = 0;
                    _dragRemove = false; _pressItem = null; _dragItem = null;
                    Dirty();
                };
                host.MouseDown += (s, e) => { if (e.ChangedButton == MouseButton.Middle && it.Kind == DockItemKind.App) { Launch(it); e.Handled = true; } };
            }
            _stage.Children.Add(host);
            if (it.Kind == DockItemKind.App)
            {
                it.Dot = new Ellipse { Width = 4, Height = 4, Fill = Brushes.White, IsHitTestVisible = false, Opacity = 0 };
                _stage.Children.Add(it.Dot);
            }
            if (it.Kind == DockItemKind.Clock) UpdateClock();
            Recolor();
        }

        /// <summary>Text / separator / indicator colours for the light or dark appearance.</summary>
        private void Recolor()
        {
            foreach (var it in _items)
            {
                if (it.ClockTime != null) { it.ClockTime.Foreground = Appearance.FgBrush; it.ClockDate.Foreground = new SolidColorBrush(Appearance.Secondary); }
                if (it.Dot != null) it.Dot.Fill = Appearance.FgBrush;
                if (it.Kind == DockItemKind.Separator && it.View is Grid g && g.Children[0] is Rectangle r) r.Fill = Appearance.Overlay(0x55);
            }
        }

        private void UpdateBadge(DockItem it)
        {
            if (it.Overlay == null) return;
            if (!S.ShowBadges || !it.Running) { it.Overlay.Set((null, null), (-1, 0)); return; }
            it.Overlay.Set(Badges.BadgeFor(it.Windows), Badges.ProgressFor(it.Windows));
        }

        private void UpdateBadges()
        {
            foreach (var it in _items) UpdateBadge(it);
            Dirty();
        }

        private void UpdateDots()
        {
            if (!Active) return;
            var fg = Native.GetForegroundWindow();
            foreach (var it in _items.Where(i => i.Kind == DockItemKind.App))
            {
                bool active = it.Windows.Any(w => w.Handle == fg);
                it.DotOpacity.Target = !S.ShowIndicators || !it.Running ? 0 : active ? 1 : 0.78;
                if (it.Dot != null) it.Dot.Tag = active;
            }
            Dirty();
        }

        private void UpdateClock()
        {
            var c = _items.FirstOrDefault(i => i.Kind == DockItemKind.Clock);
            if (c == null) return;
            var now = DateTime.Now;
            var culture = L.Arabic ? new System.Globalization.CultureInfo("ar-SA") { DateTimeFormat = { Calendar = new System.Globalization.GregorianCalendar() } } : System.Globalization.CultureInfo.CurrentCulture;
            c.Name = now.ToString("dddd، d MMMM yyyy", culture);
            if (c.ClockTime == null) { c.Name = now.ToString("h:mm  ·  ", culture) + c.Name; return; }   // live icon: the label carries the time
            c.ClockTime.Text = now.ToString("h:mm", culture);
            c.ClockDate.Text = now.ToString("ddd d MMM", culture);
        }

        // ------------------------------------------------------------------ input
        private void OnMouse(Point p)
        {
            _mouseX = p.X; _mouseY = p.Y;
            _mouseInside = true;
            if (AppSettings.Current.InteractiveGlass && _bgRect.Contains(p))
                _bg?.SetLight(new System.Numerics.Vector2((float)((p.X - _bgRect.X) * _dpi), (float)((p.Y - _bgRect.Y) * _dpi)));
            else _bg?.SetLight(null);
            _lastInside = DateTime.Now;
            Dirty();
        }

        private void OnItemDown(DockItem it, MouseButtonEventArgs e)
        {
            _pressItem = it;
            _pressPoint = e.GetPosition(_stage);
            it.Press.Target = 0.86;
            it.View.CaptureMouse();
            e.Handled = true;
            Dirty();
        }

        private void OnItemMove(DockItem it, MouseEventArgs e)
        {
            if (_pressItem != it || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(_stage);
            OnMouse(p);
            if (_dragItem == null && it.Kind == DockItemKind.App && it.Pinned && (Math.Abs(p.X - _pressPoint.X) > 6 || Math.Abs(p.Y - _pressPoint.Y) > 6))
            {
                _dragItem = it;
                it.Press.Target = 1.08;
            }
            if (_dragItem == it)
            {
                it.DragOffset = p.X - _pressPoint.X;
                _dragRemove = p.Y < _bgRect.Top - S.IconSize * 1.2;
                ReorderWhileDragging(it);
                Dirty();
            }
        }

        private void ReorderWhileDragging(DockItem it)
        {
            int idx = _items.IndexOf(it);
            double center = it.X + it.Width / 2 + it.DragOffset;
            if (idx + 1 < _items.Count)
            {
                var next = _items[idx + 1];
                if (next.Kind == DockItemKind.App && next.Pinned && center > next.X + next.Width / 2)
                {
                    _items[idx] = next; _items[idx + 1] = it;
                    double shift = next.Width + S.Spacing;
                    it.DragOffset -= shift; _pressPoint.X += shift;
                    return;
                }
            }
            if (idx - 1 >= 0)
            {
                var prev = _items[idx - 1];
                if (prev.Kind == DockItemKind.App && prev.Pinned && center < prev.X + prev.Width / 2)
                {
                    _items[idx] = prev; _items[idx - 1] = it;
                    double shift = prev.Width + S.Spacing;
                    it.DragOffset += shift; _pressPoint.X -= shift;
                }
            }
        }

        private void OnItemUp(DockItem it, MouseButtonEventArgs e)
        {
            if (_pressItem != it) return;
            _releasing = true;          // our own release must not be treated as a lost capture
            it.View.ReleaseMouseCapture();
            _releasing = false;
            it.Press.Target = 1;
            _pressItem = null;
            e.Handled = true;
            if (_dragItem == it)
            {
                _dragItem = null;
                it.DragOffset = 0;
                if (_dragRemove)
                {
                    _dragRemove = false;
                    S.Pinned.RemoveAll(p => string.Equals(p, it.LaunchPath, StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    // persist new pinned order
                    var order = _items.Where(i => i.Kind == DockItemKind.App && i.Pinned).Select(i => i.LaunchPath).ToList();
                    S.Pinned = order.Concat(S.Pinned.Where(p => !order.Contains(p, StringComparer.OrdinalIgnoreCase))).ToList();
                }
                AppSettings.Commit();
                Dirty();
                return;
            }
            var pt = e.GetPosition(it.View);
            if (pt.X < -4 || pt.Y < -4 || pt.X > it.View.ActualWidth + 4 || pt.Y > it.View.ActualHeight + 4) return;
            Click(it);
        }

        private void Click(DockItem it)
        {
            switch (it.Kind)
            {
                case DockItemKind.Start:
                    Native.SendKeys(0x5B); // Win
                    return;
                case DockItemKind.Settings:
                    App.OpenSettings();
                    return;
                case DockItemKind.Clock:
                    Island?.ToggleExpanded();
                    return;
                case DockItemKind.Stack:
                    ToggleStack(it);
                    return;
                case DockItemKind.Trash:
                    RecycleBin.Open();
                    return;
            }
            _preview?.BeginClose();
            if (!it.Running) { Launch(it); return; }
            var fg = Native.GetForegroundWindow();
            var wins = it.Windows;
            int current = wins.FindIndex(w => w.Handle == fg);
            if (current >= 0)
            {
                if (wins.Count == 1) WindowTracker.Minimize(wins[0].Handle);
                else WindowTracker.Activate(wins[(current + 1) % wins.Count].Handle);
            }
            else
            {
                // restore all minimized windows of the app like macOS, focus the top-most one
                WindowTracker.Activate(wins[0].Handle);
            }
            Dispatcher.BeginInvoke(new Action(UpdateDots), DispatcherPriority.Background);
        }

        private void Launch(DockItem it)
        {
            if (string.IsNullOrEmpty(it.LaunchPath)) return;
            WindowTracker.Launch(it.LaunchPath, it.Args);
            if (S.BounceOnLaunch && !it.Running) it.StartBounce(4, 0.55);
            // a ring of light spreads through the glass from the icon
            if (AppSettings.Current.InteractiveGlass && _bg != null)
                _bg.Ripple(new System.Numerics.Vector2((float)((it.X + it.Width / 2 - _bgRect.X) * _dpi), (float)(_bgRect.Height / 2 * _dpi)));
        }

        private void OnFlash(IntPtr hwnd)
        {
            if (!Active) return;
            var it = _items.FirstOrDefault(i => i.Windows.Any(w => w.Handle == hwnd));
            if (it != null && it.BounceStart < 0) it.StartBounce(2, 0.75);
        }

        private DockItem TrashAt(double x) => _items.FirstOrDefault(i => i.Kind == DockItemKind.Trash && !i.Removing && x >= i.X - 4 && x <= i.X + i.Width + 4);

        private void SetTrashHighlight(bool on)
        {
            foreach (var t in _items.Where(i => i.TrashView != null)) t.TrashView.Highlight = on;
        }

        private void RefreshTrash()
        {
            bool full = RecycleBin.Count > 0;
            foreach (var t in _items.Where(i => i.TrashView != null)) t.TrashView.Full = full;
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            double x = e.GetPosition(_stage).X;
            SetTrashHighlight(false);
            if (TrashAt(x) != null) { RecycleBin.Recycle(files); RefreshTrash(); e.Handled = true; return; }
            var pinnedItems = _items.Where(i => i.Kind == DockItemKind.App && i.Pinned).ToList();
            int insert = pinnedItems.Count(i => i.X + i.Width / 2 < x);
            foreach (var f in files)
            {
                if (S.Pinned.Contains(f, StringComparer.OrdinalIgnoreCase)) continue;
                S.Pinned.Insert(Math.Min(insert++, S.Pinned.Count), f);
            }
            AppSettings.Commit();
        }

        // ------------------------------------------------------------------ menus
        private void ShowItemMenu(DockItem it)
        {
            var m = Theme.Menu();
            if (it.Kind == DockItemKind.App)
            {
                m.Items.Add(Theme.MenuHeader(it.Name));
                foreach (var w in it.Windows.Take(8))
                {
                    var h = w.Handle;
                    m.Items.Add(Theme.MenuItem(Trim(w.Title, 46), () => WindowTracker.Activate(h), w.Handle == Native.GetForegroundWindow() ? "" : null));
                }
                if (it.Windows.Count > 0) m.Items.Add(new Separator());
                m.Items.Add(Theme.MenuItem(it.Running ? L.T("newWindow") : L.T("open"), () => Launch(it), ""));
                if (it.Pinned)
                    m.Items.Add(Theme.MenuItem(L.T("unpin"), () => { S.Pinned.RemoveAll(p => string.Equals(p, it.LaunchPath, StringComparison.OrdinalIgnoreCase)); AppSettings.Commit(); }, ""));
                else
                    m.Items.Add(Theme.MenuItem(L.T("pin"), () => { S.Pinned.Add(it.LaunchPath); AppSettings.Commit(); }, ""));
                if (File.Exists(it.LaunchPath))
                    m.Items.Add(Theme.MenuItem(L.T("showInFolder"), () => System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + it.LaunchPath + "\""), ""));
                if (it.Running)
                {
                    m.Items.Add(new Separator());
                    m.Items.Add(Theme.MenuItem(it.Windows.Count > 1 ? L.T("closeAll") : L.T("close"), () => { foreach (var w in it.Windows) WindowTracker.Close(w.Handle); }, ""));
                }
            }
            else if (it.Kind == DockItemKind.Trash)
            {
                m.Items.Add(Theme.MenuHeader(L.T("trash")));
                m.Items.Add(Theme.MenuItem(L.T("open"), RecycleBin.Open, ""));
                var empty = Theme.MenuItem(L.T("emptyTrash"), () => { RecycleBin.Empty(_hwnd); RefreshTrash(); }, "");
                empty.IsEnabled = RecycleBin.Count > 0;
                m.Items.Add(empty);
            }
            else if (it.Kind == DockItemKind.Stack)
            {
                m.Items.Add(Theme.MenuHeader(it.Name));
                m.Items.Add(Theme.MenuItem(L.Arabic ? "فتح في المستكشف" : "Open in Explorer", () => WindowTracker.Launch("explorer.exe", "\"" + it.LaunchPath + "\""), ""));
                m.Items.Add(Theme.MenuItem(L.T("unpin"), () => { S.Pinned.RemoveAll(p => string.Equals(p, it.LaunchPath, StringComparison.OrdinalIgnoreCase)); AppSettings.Commit(); }, ""));
            }
            else
            {
                AddDockEntries(m);
            }
            OpenMenu(m);
        }

        // ------------------------------------------------------------------ previews & stacks
        private WindowPreview _preview;
        private StackPopup _stack;
        private DockItem _stackItem, _previewCandidate;
        private DateTime _hoverSince, _previewOutsideSince;
        private DispatcherTimer _popupTimer;

        private bool _releasing;

        // anchor above the (possibly magnified) icon, so the popup never covers the icon under the cursor
        private (double x, double top) AnchorOf(DockItem it) =>
            ((Left + it.X + it.Width / 2) * _dpi, (Top + Math.Min(_bgRect.Top, it.View != null ? Canvas.GetTop(it.View) : _bgRect.Top)) * _dpi);

        private void ToggleStack(DockItem it)
        {
            _preview?.BeginClose();
            if (_stack != null && _stack.IsOpen && _stackItem == it) { _stack.BeginClose(); return; }
            _stack ??= new StackPopup();
            _stackItem = it;
            var (x, top) = AnchorOf(it);
            _stack.Open(it.LaunchPath, x, top);
            EnsurePopupTimer();
        }

        private void EnsurePopupTimer()
        {
            _popupTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(70), DispatcherPriority.Input, (s, e) => UpdatePopups(), Dispatcher);
            _popupTimer.Start();
        }

        [DllImport("user32")] private static extern short GetAsyncKeyState(int vk);

        private void UpdatePopups()
        {
            Native.GetCursorPos(out var c);
            var now = DateTime.Now;
            bool leftDown = (GetAsyncKeyState(0x01) & 0x8000) != 0;

            // ---- window previews: rest on a running app's icon
            var hover = _hoverItem;
            bool canPreview = S.WindowPreviews && hover != null && hover.Kind == DockItemKind.App && hover.Running
                              && _dragItem == null && _pressItem == null && !_menuOpen && !(_stack?.IsOpen ?? false);
            if (canPreview)
            {
                if (hover != _previewCandidate) { _previewCandidate = hover; _hoverSince = now; }
                bool open = _preview?.IsOpen ?? false;
                double wait = open ? 120 : 520;
                if ((now - _hoverSince).TotalMilliseconds >= wait && (!open || _preview.Item != hover))
                {
                    _preview ??= new WindowPreview();
                    var (x, top) = AnchorOf(hover);
                    _preview.Open(hover, x, top);
                    Dirty();   // hide the label under the preview
                }
            }
            else if (hover == null) _previewCandidate = null;

            if (_preview?.IsOpen ?? false)
            {
                var r = _preview.ScreenRect; r.Inflate(8 * _dpi, 14 * _dpi);
                bool over = r.Contains(c.X, c.Y) || (hover != null && hover == _preview.Item);
                if (over) _previewOutsideSince = now;
                else if ((now - _previewOutsideSince).TotalMilliseconds > 280 || hover != null) _preview.BeginClose();
                if (!_preview.IsOpen) Dirty();
            }

            // ---- stacks close when clicking anywhere else
            if (_stack?.IsOpen ?? false)
            {
                var r = _stack.ScreenRect;
                bool overStack = r.Contains(c.X, c.Y) || _hoverItem == _stackItem;
                if (leftDown && !overStack) _stack.BeginClose();
            }

            if (!(_preview?.IsOpen ?? false) && !(_stack?.IsOpen ?? false) && hover == null) _popupTimer.Stop();
        }

        private void ShowDockMenu()
        {
            var m = Theme.Menu();
            AddDockEntries(m);
            OpenMenu(m);
        }

        private void AddDockEntries(ContextMenu m)
        {
            var update = Services.UpdateService.Instance;
            if (update.Available)
            {
                m.Items.Add(Theme.MenuItem(string.Format(L.T("updateMenu"), Services.UpdateService.Format(update.Latest)), update.OpenReleasePage, "\uE896"));
                m.Items.Add(new Separator());
            }
            m.Items.Add(Theme.MenuItem(L.T("dockSettings"), () => App.OpenSettings("dock"), ""));
            m.Items.Add(Theme.MenuItem(L.T("islandSettings"), () => App.OpenSettings("island"), ""));
            m.Items.Add(new Separator());
            m.Items.Add(Theme.MenuItem(L.T("quit"), () => Application.Current.Shutdown(), ""));
        }

        private void OpenMenu(ContextMenu m)
        {
            _menuOpen = true;
            m.Closed += (s, e) => { _menuOpen = false; Dirty(); };
            Dirty();
            m.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            m.IsOpen = true;
        }

        private static string Trim(string s, int n) => string.IsNullOrEmpty(s) ? "" : s.Length <= n ? s : s[..(n - 1)] + "…";

        // ------------------------------------------------------------------ auto-hide
        private bool _topPeek;
        private IntPtr _fsWindow;
        private DateTime _fsCheckedAt;

        /// <summary>
        /// Back on top if an app window ended up above the dock; <paramref name="force"/> raises it anyway
        /// (it is sliding into view over the app in front).
        /// </summary>
        public void KeepOnTop(bool force = false)
        {
            if (!Active || !S.Enabled || !IsVisible || _hwnd == IntPtr.Zero || _glass == null) return;
            if (_wantHidden) return;   // slid away (auto-hide / full screen): nothing to show
            var area = new RectArea((int)(_bgRect.X * _dpi), (int)((_bgRect.Y - 30) * _dpi), (int)(_bgRect.Width * _dpi), (int)((_bgRect.Height + 30) * _dpi));
            if (force || ZOrder.IsCovered(_hwnd, area)) ZOrder.Raise(_glass.Handle, _hwnd);
        }

        private void UpdateAutoHide()
        {
            if (!Active) return;
            Native.GetCursorPos(out var c);

            // full-screen apps (games, videos, browsers in F11) hide the bar and island on this display —
            // independent of whether the dock itself is enabled
            // the full-screen check is comparatively costly: re-evaluate on focus change or twice a second
            var fgNow = Native.GetForegroundWindow();
            if (fgNow != _fsWindow || (DateTime.Now - _fsCheckedAt).TotalMilliseconds > 450)
            {
                _fsWindow = fgNow; _fsCheckedAt = DateTime.Now;
                _fullscreen = AppSettings.Current.HideInFullscreen && IsForegroundFullscreen();
            }
            UpdateTopPeek(c);
            Island?.SetFullscreenHidden(_fullscreen && !_topPeek);
            MenuBar?.SetFullscreenHidden(_fullscreen && !_topPeek);

            if (!S.Enabled) return;
            EnsureWorkArea();
            bool atEdge = c.Y >= _mon.rcMonitor.Bottom - 2 && c.X >= _mon.rcMonitor.Left && c.X < _mon.rcMonitor.Right;
            var bgPx = new Rect(Left * _dpi + _bgRect.X * _dpi, Top * _dpi + _bgRect.Y * _dpi, _bgRect.Width * _dpi, _bgRect.Height * _dpi);
            var zone = bgPx; zone.Inflate(20 * _dpi, 20 * _dpi);
            zone.Height += 40 * _dpi;
            bool nearDock = zone.Contains(c.X, c.Y) && !_wantHidden;
            bool busy = _menuOpen || _dragItem != null || _mouseInside || nearDock || (DateTime.Now - _lastInside).TotalMilliseconds < 350
                        || (_preview?.IsOpen ?? false) || (_stack?.IsOpen ?? false);   // don't slide away under an open preview / stack

            bool hidden;
            switch (S.AutoHide)
            {
                case DockAutoHide.Always:
                    hidden = !(atEdge || busy);
                    break;
                case DockAutoHide.Smart:
                    hidden = (_fullscreen || ForegroundOverlaps(bgPx)) && !(atEdge || busy);
                    break;
                default:
                    hidden = _fullscreen && !atEdge && !busy;
                    break;
            }
            if (hidden != _wantHidden)
            {
                _wantHidden = hidden;
                _hide.Target = hidden ? 1 : 0;
                if (!hidden) KeepOnTop(force: true);   // revealed over the app in front: it must come out on top
                Dirty();
            }
        }

        /// <summary>
        /// macOS behaviour in full screen: pushing the mouse to the top edge reveals the menu bar and
        /// island; they stay while the mouse is on them (or the island is open), then hide again.
        /// </summary>
        private void UpdateTopPeek(Native.POINT c)
        {
            var m = _mon.rcMonitor;
            bool onThisScreen = c.X >= m.Left && c.X < m.Right && c.Y >= m.Top && c.Y < m.Bottom;
            if (!_fullscreen || !onThisScreen) { _topPeek = false; return; }
            double barPx = (AppSettings.Current.MenuBar.Enabled ? AppSettings.Current.MenuBar.Height : 34) * _dpi;
            if (c.Y <= m.Top + 1) _topPeek = true;
            else if (_topPeek)
            {
                bool overBar = c.Y < m.Top + barPx + 12 * _dpi;
                bool overIsland = Island != null && Island.IsExpanded && c.Y < m.Top + 300 * _dpi;
                if (!overBar && !overIsland) _topPeek = false;
            }
        }

        [DllImport("shell32")] private static extern int SHQueryUserNotificationState(out int state);

        private bool IsForegroundFullscreen()
        {
            var fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == _hwnd) return false;
            Native.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == (uint)Environment.ProcessId) return false;
            string cls = Native.GetClass(fg);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
            if (Native.IsIconic(fg)) return false;
            // must be on this display
            var fgMon = Native.GetMonitor(Native.MonitorFromWindow(fg, 2));
            var m = _mon.rcMonitor;
            if (fgMon.rcMonitor.Left != m.Left || fgMon.rcMonitor.Top != m.Top) return false;

            if (Native.GetWindowRect(fg, out var r) && r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom)
            {
                // an ordinary maximized window (with a title bar) can also span the whole screen when no
                // bars reserve space — that one is not full screen
                bool caption = (Native.GetWindowLongPtr(fg, Native.GWL_STYLE).ToInt64() & Native.WS_CAPTION) == Native.WS_CAPTION;
                if (!(Native.IsZoomed(fg) && caption)) return true;
            }
            // Windows' own verdict: D3D full-screen games, presentation mode, full-screen apps
            if (SHQueryUserNotificationState(out int state) == 0 && state is 2 or 3 or 4) return true;
            return false;
        }

        private bool ForegroundOverlaps(Rect bgPx)
        {
            var fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == _hwnd || Native.IsIconic(fg)) return false;
            string cls = Native.GetClass(fg);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
            if (Native.DwmGetWindowAttribute(fg, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out Native.RECT r, Marshal.SizeOf<Native.RECT>()) != 0)
                Native.GetWindowRect(fg, out r);
            var wr = new Rect(r.Left, r.Top, Math.Max(0, r.Width), Math.Max(0, r.Height));
            // when hidden, test against the resting position
            var test = new Rect(bgPx.X, Top * _dpi + (_restBgTop) * _dpi, bgPx.Width, bgPx.Height);
            return wr.IntersectsWith(test);
        }

        private double _restBgTop;

        // ------------------------------------------------------------------ app bar (reserve space)
        private void UpdateAppBar()
        {
            bool want = S.Enabled && S.ReserveSpace && S.AutoHide != DockAutoHide.Always;
            if (!want) { UnregisterAppBar(); return; }
            if (_hwnd == IntPtr.Zero) return;
            var d = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), hWnd = _hwnd, uCallbackMessage = (uint)_appBarMsg };
            if (!_appBarRegistered)
            {
                Native.SHAppBarMessage(0 /*ABM_NEW*/, ref d);
                _appBarRegistered = true;
            }
            int h = (int)Math.Round((S.IconSize + S.Padding * 2 + S.BottomMargin + 2) * _dpi);
            d.uEdge = 3; // ABE_BOTTOM
            d.rc = new Native.RECT { Left = _mon.rcMonitor.Left, Right = _mon.rcMonitor.Right, Top = _mon.rcMonitor.Bottom - h, Bottom = _mon.rcMonitor.Bottom };
            Native.SHAppBarMessage(2 /*ABM_QUERYPOS*/, ref d);
            d.rc.Top = d.rc.Bottom - h;
            Native.SHAppBarMessage(3 /*ABM_SETPOS*/, ref d);
        }

        [System.Runtime.InteropServices.DllImport("user32")]
        private static extern bool SystemParametersInfo(int action, int param, out Native.RECT r, int flags);
        private DateTime _lastWorkAreaCheck;

        /// <summary>Explorer drops our reservation when the taskbar state changes; re-assert it if lost.</summary>
        private void EnsureWorkArea()
        {
            if ((DateTime.Now - _lastWorkAreaCheck).TotalSeconds < 2) return;
            _lastWorkAreaCheck = DateTime.Now;
            bool want = S.Enabled && S.ReserveSpace && S.AutoHide != DockAutoHide.Always;
            if (!want || !Active) return;
            var wa = Screen.Info.rcWork;   // this display's work area (SPI_GETWORKAREA only covers the primary)
            int h = (int)Math.Round((S.IconSize + S.Padding * 2 + S.BottomMargin + 2) * _dpi);
            if (wa.Bottom > _mon.rcMonitor.Bottom - h + 2)
            {
                UnregisterAppBar();
                UpdateAppBar();
            }
        }

        public void RefreshAppBar() { UnregisterAppBar(); UpdateAppBar(); }

        private void UnregisterAppBar()
        {
            if (!_appBarRegistered) return;
            var d = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), hWnd = _hwnd };
            Native.SHAppBarMessage(1 /*ABM_REMOVE*/, ref d);
            _appBarRegistered = false;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == _appBarMsg && _appBarMsg != 0)
            {
                switch (wParam.ToInt32())
                {
                    case 1: // ABN_POSCHANGED
                        Dispatcher.BeginInvoke(new Action(UpdateAppBar));
                        break;
                    case 2: // ABN_FULLSCREENAPP
                        Dispatcher.BeginInvoke(new Action(UpdateAutoHide));
                        break;
                }
            }
            else if (msg == 0x007E /*WM_DISPLAYCHANGE*/ || msg == 0x001A /*WM_SETTINGCHANGE*/)
            {
                Dispatcher.BeginInvoke(new Action(() => { WallpaperTint.Invalidate(); Place(); UpdateAppBar(); ApplyMaterial(); Dirty(); }));
            }
            else if (msg == Native.WM_MOUSEACTIVATE)
            {
                handled = true;
                return new IntPtr(Native.MA_NOACTIVATE);
            }
            return IntPtr.Zero;
        }

        protected override void OnClosed(EventArgs e)
        {
            FastWindow.Forget(_hwnd);
            UnregisterAppBar();
            FrameClock.Tick -= OnFrame;
            _glass?.Dispose();
            base.OnClosed(e);
        }

        // ------------------------------------------------------------------ per-frame layout
        private void OnFrame(double dt)
        {
            if (!IsVisible || _bg == null) return;
            // another surface is animating but nothing changed here: skip the whole layout pass
            if (_idle && !_items.Any(i => i.BounceStart >= 0)) return;
            bool animating = false;
            double S0 = S.IconSize, P = S.Padding, G = S.Spacing;
            double W = _stage.Width, H = _stage.Height;
            double M = MaxScale;

            _hover.Target = _mouseInside && _dragItem == null ? 1 : 0;
            _hover.Step(dt); animating |= !_hover.IsResting;
            Motion.Apply(_hide, 0.85, 0.95);
            _hide.Step(dt); animating |= !_hide.IsResting;

            // base (unmagnified) centres for the fish-eye
            double baseTotal = 0; bool first = true;
            foreach (var it in _items)
            {
                double w = BaseWidth(it, S0, G) * it.Appear.Value;
                if (!first) baseTotal += G * it.Appear.Value;
                baseTotal += w; first = false;
            }
            double bx = W / 2 - baseTotal / 2; first = true;
            foreach (var it in _items)
            {
                double a = it.Appear.Value;
                double w = BaseWidth(it, S0, G) * a;
                if (!first) bx += G * a;
                double centre = bx + w / 2;
                bx += w; first = false;

                double target = 1;
                if (it.Kind is DockItemKind.App or DockItemKind.Start or DockItemKind.Settings or DockItemKind.Stack or DockItemKind.Trash || it.Kind == DockItemKind.Clock && it.ClockTime == null)
                {
                    if (S.Magnification && _mouseX >= 0)
                    {
                        double range = S0 * 3.1;
                        double d = Math.Abs(_mouseX - centre);
                        double f = d < range ? (Math.Cos(Math.PI * d / range) + 1) / 2 : 0;
                        target = 1 + (M - 1) * f * _hover.Value;
                    }
                    else if (!S.Magnification && _hoverItem == it && _dragItem == null) target = 1.1;
                }
                it.Scale.Target = target;
            }

            // real layout
            double total = 0; first = true;
            foreach (var it in _items)
            {
                it.Appear.Step(dt); it.Scale.Step(dt); it.Press.Step(dt); it.DotOpacity.Step(dt);
                animating |= !it.Appear.IsResting || !it.Scale.IsResting || !it.Press.IsResting || !it.DotOpacity.IsResting;
                double a = Math.Max(0, it.Appear.Value);
                it.Size = S0 * it.Scale.Value;
                it.Width = (it.Kind switch
                {
                    DockItemKind.Separator => G + 1,
                    DockItemKind.Clock when it.ClockTime != null => S0 * 1.45,
                    _ => it.Size
                }) * a;
                if (!first) total += G * a;
                total += it.Width; first = false;
            }

            double hideOffset = _hide.Value * (S0 + P * 2 + S.BottomMargin + 24);
            double bgH = S0 + P * 2;
            double bgBottom = H - S.BottomMargin + hideOffset;
            double bgTop = bgBottom - bgH;
            double baseline = bgBottom - P;
            _restBgTop = H - S.BottomMargin - bgH;
            double bgW = total + P * 2;
            double bgX = W / 2 - bgW / 2;
            if (S.FullWidth)
            {
                double side = S.BottomMargin;
                bgX = side; bgW = W - side * 2;
            }
            _bgRect = new Rect(bgX, bgTop, bgW, bgH);

            double x = W / 2 - total / 2; first = true;
            foreach (var it in _items)
            {
                double a = Math.Max(0, it.Appear.Value);
                if (!first) x += G * a;
                it.X = x;
                first = false;
                var v = it.View;
                double bounce = it.BounceValue(out bool bouncing) * S0;
                animating |= bouncing;
                double drag = it == _dragItem ? it.DragOffset : 0;
                double lift = it == _dragItem && _dragRemove ? S0 * 0.9 : 0;
                switch (it.Kind)
                {
                    case DockItemKind.Separator:
                        v.Width = Math.Max(0, it.Width); v.Height = S0 * 0.74;
                        Canvas.SetLeft(v, x); Canvas.SetTop(v, baseline - S0 * 0.87);
                        if (v is Grid g && g.Children[0] is Rectangle r) r.Height = S0 * 0.74;
                        v.Opacity = a;
                        break;
                    case DockItemKind.Clock when it.ClockTime != null:
                        v.Width = Math.Max(0, it.Width); v.Height = S0;
                        Canvas.SetLeft(v, x); Canvas.SetTop(v, baseline - S0);
                        if (it.ClockTime != null) { it.ClockTime.FontSize = S0 * 0.36; it.ClockDate.FontSize = S0 * 0.22; }
                        v.Opacity = a;
                        break;
                    default:
                        double size = it.Size * a;
                        v.Width = Math.Max(0, size); v.Height = Math.Max(0, size);
                        Canvas.SetLeft(v, x + (it.Width - size) / 2 + drag);
                        Canvas.SetTop(v, baseline - size - bounce - lift);
                        var st = (ScaleTransform)v.RenderTransform;
                        st.ScaleX = st.ScaleY = it.Press.Value;
                        v.Opacity = (it.Removing ? a : 1) * (it == _dragItem && _dragRemove ? 0.45 : 1) * (0.72 + 0.28 * Math.Min(1, it.Press.Value / 0.86 * 0.86 + 0.14));
                        Panel.SetZIndex(v, it == _dragItem ? 500 : 10);
                        break;
                }
                if (it.Dot != null)
                {
                    bool active = it.Dot.Tag is true;
                    double dw = 4;   // macOS: every running app gets the same small dot
                    it.Dot.Width = it.Dot.Height = dw;
                    Canvas.SetLeft(it.Dot, x + it.Width / 2 - dw / 2 + drag);
                    Canvas.SetTop(it.Dot, bgBottom - P * 0.5 - dw / 2 + 0.5);
                    it.Dot.Opacity = it.DotOpacity.Value * a;
                }
                x += it.Width;
            }

            // remove items that have finished animating out
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                var it = _items[i];
                if (it.Removing && it.Appear.Value < 0.02)
                {
                    _stage.Children.Remove(it.View);
                    if (it.Dot != null) _stage.Children.Remove(it.Dot);
                    _items.RemoveAt(i);
                    if (_hoverItem == it) _hoverItem = null;
                }
            }

            // hit area: background + magnified overhang
            double overhang = _hover.Value > 0.01 || _mouseInside ? S0 * (M - 1) + 8 : 0;
            Canvas.SetLeft(_hit, bgX); Canvas.SetTop(_hit, bgTop - overhang);
            _hit.Width = Math.Max(0, bgW); _hit.Height = Math.Max(0, bgH + overhang + S.BottomMargin);

            // tooltip
            var tipItem = S.ShowLabels && _dragItem == null && _pressItem == null && !(_preview?.IsOpen ?? false) && !(_stack?.IsOpen ?? false) ? _hoverItem : null;
            _tipOpacity.Target = tipItem != null && !_menuOpen ? 1 : 0;
            _tipOpacity.Step(dt); animating |= !_tipOpacity.IsResting;
            if (tipItem != null)
            {
                if (_tipText.Text != tipItem.Name) _tipText.Text = tipItem.Name ?? "";
                _tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var ds = _tip.DesiredSize;
                double top = tipItem.Kind == DockItemKind.Clock && tipItem.ClockTime != null ? bgTop : baseline - tipItem.Size;
                Canvas.SetLeft(_tip, Math.Clamp(tipItem.X + tipItem.Width / 2 - ds.Width / 2, 4, W - ds.Width - 4));
                Canvas.SetTop(_tip, top - ds.Height - 10);
            }
            _tip.Opacity = _tipOpacity.Value;

            // glass (physical px)
            double radius = S.FullWidth && S.BottomMargin < 1 ? 0 : Math.Min(S.CornerRadius, bgH / 2);
            _bg.SetRect((float)(bgX * _dpi), (float)(bgTop * _dpi), (float)(bgW * _dpi), (float)(bgH * _dpi), (float)(radius * _dpi));
            _bg.Opacity = (float)Math.Clamp(1 - _hide.Value * 0.3, 0, 1);

            // clickable / painted area = exactly what is visible (the rest of the window lets clicks through)
            var regions = new List<Rect> { new Rect(bgX, bgTop - overhang, bgW, bgH + overhang + S.BottomMargin + 2) };
            if (_tip.Opacity > 0.01)
                regions.Add(new Rect(Canvas.GetLeft(_tip) - 14, Canvas.GetTop(_tip) - 14, _tip.DesiredSize.Width + 28, _tip.DesiredSize.Height + 28));
            foreach (var it in _items)
                if ((it.BounceStart >= 0 || it == _dragItem) && it.View != null)
                    regions.Add(new Rect(Canvas.GetLeft(it.View) - 6, Canvas.GetTop(it.View) - 6, it.View.Width + 12, it.View.Height + 12));
            FastWindow.SetHitRegion(_hwnd, regions.Select(r => new Rect(r.X * _dpi, r.Y * _dpi, r.Width * _dpi, r.Height * _dpi)));

            _idle = !animating;
            if (animating) FrameClock.KeepAlive();
        }

        /// <summary>True after a frame in which nothing moved; cleared by any input or state change.</summary>
        private bool _idle;
        private void Dirty() { _idle = false; FrameClock.Wake(); }

        private static double BaseWidth(DockItem it, double s, double g) => it.Kind switch
        {
            DockItemKind.Separator => g + 1,
            DockItemKind.Clock when it.ClockTime != null => s * 1.45,
            _ => s
        };
    }
}
