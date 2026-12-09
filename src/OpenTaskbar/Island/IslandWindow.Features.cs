using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using OpenTaskbar.Core;
using OpenTaskbar.Services;

namespace OpenTaskbar.Island
{
    /// <summary>Live activities, HUDs, privacy indicators and the file shelf.</summary>
    public sealed partial class IslandWindow
    {
        private enum ActKind { None, Media, Download, Claude, Timer }

        private readonly Grid _actHost = new();
        private FrameworkElement _mediaAct;
        private ActKind _actKind = ActKind.None;

        // Claude working
        private Grid _claudeAct;
        private readonly RotateTransform _spin = new();
        private readonly ScaleTransform _pulse = new(1, 1);
        private TextBlock _claudeActLeft, _claudeActRight;
        // focus timer
        private Grid _timerAct;
        private Ring _timerRing;
        private TextBlock _timerText;
        // download
        private Grid _dlAct;
        private TextBlock _dlName, _dlInfo;
        private readonly TranslateTransform _dlArrow = new();

        // toast extras
        private Action _toastAction;
        private readonly ContentControl _toastMiddle = new();
        private readonly StackPanel _toastTexts = new();
        private bool _hudActive;
        private Meter _hudMeter;
        private TextBlock _hudGlyph, _hudValue;

        // privacy dots
        private readonly Ellipse _camDot = new() { Width = 7, Height = 7, Fill = new SolidColorBrush(Color.FromRgb(0x30, 0xD1, 0x58)), IsHitTestVisible = false, Opacity = 0 };
        private readonly Ellipse _micDot = new() { Width = 7, Height = 7, Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x9F, 0x0A)), IsHitTestVisible = false, Opacity = 0 };
        private readonly Spring _camVis = new Spring(0).Configure(0.3, 1), _micVis = new Spring(0).Configure(0.3, 1);

        private bool _dragOver;
        private double _t;

        // ------------------------------------------------------------------ MacBook notch mode
        /// <summary>The island lives inside the macOS-style menu bar as a notch.</summary>
        private static bool Notch => AppSettings.Current.MenuBar.Enabled && AppSettings.Current.MenuBar.NotchIsland;

        private System.Windows.Shapes.Path _earL, _earR;
        private const double Ear = 9;

        /// <summary>Concave "ears" that fuse the notch into the top edge, like the MacBook display cut-out.</summary>
        private void UpdateEars(double x, double y, double w, double r)
        {
            bool show = Notch && S.Style == IslandStyle.Black;
            if (_earL == null)
            {
                _earL = MakeEar(left: true); _earR = MakeEar(left: false);
                _stage.Children.Add(_earL); _stage.Children.Add(_earR);
            }
            _earL.Visibility = _earR.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) return;
            Canvas.SetLeft(_earL, x - Ear); Canvas.SetTop(_earL, y);
            Canvas.SetLeft(_earR, x + w); Canvas.SetTop(_earR, y);
        }

        private static System.Windows.Shapes.Path MakeEar(bool left)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                if (left)
                {
                    ctx.BeginFigure(new Point(0, 0), true, true);
                    ctx.LineTo(new Point(Ear, 0), false, false);
                    ctx.LineTo(new Point(Ear, Ear), false, false);
                    ctx.ArcTo(new Point(0, 0), new Size(Ear, Ear), 0, false, SweepDirection.Counterclockwise, true, false);
                }
                else
                {
                    ctx.BeginFigure(new Point(Ear, 0), true, true);
                    ctx.LineTo(new Point(0, 0), false, false);
                    ctx.LineTo(new Point(0, Ear), false, false);
                    ctx.ArcTo(new Point(Ear, 0), new Size(Ear, Ear), 0, false, SweepDirection.Clockwise, true, false);
                }
            }
            g.Freeze();
            return new System.Windows.Shapes.Path { Data = g, Fill = Brushes.Black, IsHitTestVisible = false, Width = Ear, Height = Ear };
        }

        /// <summary>Shows / hides this island when its display is connected / disconnected.</summary>
        public void SetActive(bool on)
        {
            Active = on;
            if (on) OnSettingsChanged();
            else { Hide(); _glass?.Hide(); }
        }

        public void Relocate() { if (Active) Place(); }

        public bool IsExpanded => _mode == IslandMode.Expanded;

        /// <summary>True when the mouse is on this island's display.</summary>
        public bool HasCursor
        {
            get { Interop.Native.GetCursorPos(out var c); return Screen.Contains(c.X, c.Y); }
        }

        /// <summary>Re-asserts z-order so the island stays above the menu bar.</summary>
        public void RaiseAbove()
        {
            if (_glass == null || _hwnd == IntPtr.Zero) return;
            Interop.Native.SetWindowPos(_glass.Handle, Interop.Native.HWND_TOPMOST, 0, 0, 0, 0, Interop.Native.SWP_NOACTIVATE | Interop.Native.SWP_NOMOVE | Interop.Native.SWP_NOSIZE);
            Interop.Native.SetWindowPos(_hwnd, Interop.Native.HWND_TOPMOST, 0, 0, 0, 0, Interop.Native.SWP_NOACTIVATE | Interop.Native.SWP_NOMOVE | Interop.Native.SWP_NOSIZE);
        }

        /// <summary>Back on top if an app window ended up above the island (see <see cref="Core.ZOrder"/>).</summary>
        public void KeepOnTop()
        {
            if (!Active || !IsVisible || _fullscreenHidden || _hwnd == IntPtr.Zero || _glass == null) return;
            var area = new Core.RectArea((int)(_pillRect.X * _dpi), (int)(_pillRect.Y * _dpi), (int)(_pillRect.Width * _dpi), (int)(_pillRect.Height * _dpi));
            if (Core.ZOrder.IsCovered(_hwnd, area)) RaiseAbove();
        }

        /// <summary>Opens the expanded island on a given page (0 overview, 1 apps, 2 Claude, 3 shelf).</summary>
        public void ShowPage(int page)
        {
            if (!IsVisible) return;
            if (_mode != IslandMode.Expanded) SetMode(IslandMode.Expanded);
            _panel.ShowPage(page);
        }

        private void InitFeatures()
        {
            _stage.Children.Add(_camDot);
            _stage.Children.Add(_micDot);

            ClaudeActivityService.Instance.Changed += RefreshData;
            ClaudeActivityService.Instance.Completed += OnClaudeCompleted;
            FocusTimer.Instance.Changed += RefreshData;
            FocusTimer.Instance.Finished += OnTimerFinished;
            DownloadsService.Instance.Changed += RefreshData;
            DownloadsService.Instance.Completed += OnDownloadCompleted;
            UpdateService.Instance.Found += OnUpdateFound;
            _panel.CloseRequested += () => { if (_mode == IslandMode.Expanded) SetMode(ResolveIdleMode()); };
            VolumeService.Instance.VolumeChanged += OnVolume;
            VolumeService.Instance.BrightnessChanged += OnBrightness;
            PrivacyService.Instance.Changed += () => Dirty();
            WallpaperTint.Changed += ApplyMaterial;
            TimeTheme.Changed += ApplyMaterial;

            // file shelf: drop files onto the island
            _pill.AllowDrop = true;
            _pill.DragEnter += (s, e) =>
            {
                if (!S.ShelfEnabled || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                _dragOver = true;
                ShowToast(Glyph("", 26, Theme.Accent), L.T("shelfDrop"), L.T("shelfDropSub"), null, 30);
            };
            _pill.DragOver += (s, e) => { e.Effects = ShelfEffect(e); e.Handled = true; };
            _pill.DragLeave += (s, e) =>
            {
                if (!_dragOver) return;
                _dragOver = false;
                Dispatcher.BeginInvoke(new Action(() => { if (!_dragOver && _mode == IslandMode.Toast) SetMode(ResolveIdleMode()); }), System.Windows.Threading.DispatcherPriority.Background);
            };
            _pill.Drop += (s, e) =>
            {
                _dragOver = false;
                e.Effects = ShelfEffect(e);   // tell the source we only linked/copied — never "moved"
                e.Handled = true;
                if (!S.ShelfEnabled || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
                int added = 0;
                foreach (var f in files)
                    if (!AppSettings.Current.Shelf.Contains(f, StringComparer.OrdinalIgnoreCase)) { AppSettings.Current.Shelf.Add(f); added++; }
                AppSettings.Commit();
                _panel.RefreshShelf();
                var icon = new Image { Source = Interop.ShellHelper.GetIcon(files[0], 96), Width = 44, Height = 44 };
                ShowToast(icon, L.T("shelfAdded"), files.Length == 1 ? System.IO.Path.GetFileName(files[0]) : $"{files.Length} {L.T("files")}",
                          Glyph("", 20, Color.FromRgb(0x30, 0xD1, 0x58)), 2.4, () => { SetMode(IslandMode.Expanded); _panel.ShowShelf(); });
            };
        }

        /// <summary>
        /// Accept files with whatever effect the source offers (browsers / Electron apps don't allow
        /// "link"); the shelf only stores the path, so the original file is never moved.
        /// </summary>
        private DragDropEffects ShelfEffect(DragEventArgs e)
        {
            if (!S.ShelfEnabled || !e.Data.GetDataPresent(DataFormats.FileDrop)) return DragDropEffects.None;
            if (e.AllowedEffects.HasFlag(DragDropEffects.Link)) return DragDropEffects.Link;
            if (e.AllowedEffects.HasFlag(DragDropEffects.Copy)) return DragDropEffects.Copy;
            return DragDropEffects.None;
        }

        // ------------------------------------------------------------------ live activities
        private ActKind ResolveActivity()
        {
            if (FocusTimer.Instance.Running) return ActKind.Timer;
            if (AppSettings.Current.Claude.LiveActivity && ClaudeActivityService.Instance.Working) return ActKind.Claude;
            if (S.DownloadsActivity && DownloadsService.Instance.Active) return ActKind.Download;
            var m = MediaService.Instance.Current;
            if (S.MediaActivity && m.HasSession && m.IsPlaying) return ActKind.Media;
            return ActKind.None;
        }

        private double ActivityExtra => _actKind switch
        {
            ActKind.Claude => 176,
            ActKind.Download => 196,
            ActKind.Timer => 92,
            _ => 96
        };

        private void UpdateActivityContent()
        {
            var kind = ResolveActivity();
            if (kind != _actKind)
            {
                _actKind = kind;
                _actHost.Children.Clear();
                var el = kind switch
                {
                    ActKind.Claude => _claudeAct ??= BuildClaudeAct(),
                    ActKind.Timer => _timerAct ??= BuildTimerAct(),
                    ActKind.Download => _dlAct ??= BuildDownloadAct(),
                    _ => _mediaAct
                };
                if (el.Parent is Panel p) p.Children.Remove(el);
                _actHost.Children.Add(el);
                if (_mode == IslandMode.Activity) UpdateTargets();
                Dirty();
            }
            switch (kind)
            {
                case ActKind.Claude:
                    var a = ClaudeActivityService.Instance;
                    var el2 = DateTime.Now - a.Started;
                    string state = a.State == ClaudeWorkState.RunningTool ? L.T("claudeTool") : L.T("claudeThinking");
                    string proj = a.ActiveSessions > 1 ? $"{a.Project} +{a.ActiveSessions - 1}" : a.Project;
                    _claudeActLeft.Text = string.IsNullOrEmpty(proj) ? state : $"{state} · {proj}";
                    _claudeActRight.Text = $"{(int)el2.TotalMinutes}:{el2.Seconds:00}" + (a.Tokens > 0 ? $"  {ClaudeUsageService.FormatTokens(a.Tokens)}" : "");
                    break;
                case ActKind.Timer:
                    var ft = FocusTimer.Instance;
                    var r = ft.Remaining;
                    _timerRing.Value = ft.Fraction;
                    _timerText.Text = $"{(int)r.TotalMinutes}:{r.Seconds:00}";
                    break;
                case ActKind.Download:
                    var d = DownloadsService.Instance;
                    _dlName.Text = d.Count > 1 ? $"{d.Current} (+{d.Count - 1})" : d.Current;
                    _dlInfo.Text = SystemMonitor.FormatBytes(d.Bytes) + (d.Rate > 1024 ? " · " + SystemMonitor.FormatRate(d.Rate) : "");
                    break;
            }
        }

        private Grid ActGrid() => new() { Margin = new Thickness(10, 0, 14, 0), ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };

        private Grid BuildClaudeAct()
        {
            var g = ActGrid();
            var mark = ClaudeMark(18);
            mark.RenderTransformOrigin = new Point(0.5, 0.5);
            mark.RenderTransform = new TransformGroup { Children = { _spin, _pulse } };
            _claudeActLeft = Text("", 12.5, FontWeights.SemiBold, Colors.White, new Thickness(8, 0, 6, 0));
            _claudeActLeft.TextTrimming = TextTrimming.CharacterEllipsis;
            _claudeActRight = Text("", 12.5, FontWeights.SemiBold, Theme.ClaudeOrange);
            _claudeActRight.FlowDirection = FlowDirection.LeftToRight;
            Grid.SetColumn(_claudeActLeft, 1); Grid.SetColumn(_claudeActRight, 2);
            g.Children.Add(mark); g.Children.Add(_claudeActLeft); g.Children.Add(_claudeActRight);
            g.FlowDirection = L.Flow;
            return g;
        }

        private Grid BuildTimerAct()
        {
            var g = ActGrid();
            _timerRing = new Ring { Width = 18, Height = 18, Thickness = 3, Color = Color.FromRgb(0xFF, 0x9F, 0x0A) };
            var label = Text(L.T("focus"), 12.5, FontWeights.SemiBold, Colors.White, new Thickness(8, 0, 6, 0));
            _timerText = Text("", 13, FontWeights.SemiBold, Color.FromRgb(0xFF, 0x9F, 0x0A));
            _timerText.FlowDirection = FlowDirection.LeftToRight;
            Grid.SetColumn(label, 1); Grid.SetColumn(_timerText, 2);
            g.Children.Add(_timerRing); g.Children.Add(label); g.Children.Add(_timerText);
            g.FlowDirection = L.Flow;
            return g;
        }

        private Grid BuildDownloadAct()
        {
            var g = ActGrid();
            var arrow = Glyph("", 15, Theme.Accent);
            arrow.RenderTransform = _dlArrow;
            _dlName = Text("", 12.5, FontWeights.SemiBold, Colors.White, new Thickness(8, 0, 6, 0));
            _dlName.TextTrimming = TextTrimming.CharacterEllipsis;
            _dlInfo = Text("", 12, FontWeights.Normal, Color.FromArgb(0xC0, 255, 255, 255));
            _dlInfo.FlowDirection = FlowDirection.LeftToRight;
            Grid.SetColumn(_dlName, 1); Grid.SetColumn(_dlInfo, 2);
            g.Children.Add(arrow); g.Children.Add(_dlName); g.Children.Add(_dlInfo);
            g.FlowDirection = L.Flow;
            return g;
        }

        /// <summary>Per-frame extras: Claude spinner, download arrow bob, privacy dots. Returns true while animating.</summary>
        private bool FeatureFrame(double dt, double x, double y, double w, double h)
        {
            bool anim = false;
            _t += dt;
            // (the Claude spinner / download arrow run on their own low-rate timer, see Ambient)
            if (_mode == IslandMode.Activity && _actKind is ActKind.Claude or ActKind.Download) StartAmbient();

            // privacy indicators sit just to the right of the island, like iOS
            _camVis.Target = PrivacyService.Instance.CameraInUse ? 1 : 0;
            _micVis.Target = PrivacyService.Instance.MicInUse ? 1 : 0;
            _camVis.Step(dt); _micVis.Step(dt);
            anim |= !_camVis.IsResting || !_micVis.IsResting;
            double cy = y + Math.Min(h, S.CompactHeight + 4) / 2 - 3.5;
            double dx = x + w + 7;
            _camDot.Opacity = Math.Clamp(_camVis.Value, 0, 1);
            Canvas.SetLeft(_camDot, dx); Canvas.SetTop(_camDot, cy);
            if (_camVis.Value > 0.05) dx += 11;
            _micDot.Opacity = Math.Clamp(_micVis.Value, 0, 1);
            Canvas.SetLeft(_micDot, dx); Canvas.SetTop(_micDot, cy);
            return anim;
        }

        // ------------------------------------------------------------------ ambient (continuous) animation
        // Continuous decorations don't need the display's full refresh rate. Driving them from the frame
        // clock would keep the whole render loop at 120 fps for as long as Claude works; a 30 fps timer
        // looks the same for a slow spinner and costs a fraction.
        private System.Windows.Threading.DispatcherTimer _ambient;
        private readonly System.Diagnostics.Stopwatch _ambientClock = System.Diagnostics.Stopwatch.StartNew();

        private void StartAmbient()
        {
            _ambient ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(33), System.Windows.Threading.DispatcherPriority.Render, (s, e) => AmbientTick(), Dispatcher);
            if (!_ambient.IsEnabled) _ambient.Start();
        }

        private void AmbientTick()
        {
            if (!IsVisible || _mode != IslandMode.Activity || _actKind is not (ActKind.Claude or ActKind.Download)) { _ambient.Stop(); return; }
            double t = _ambientClock.Elapsed.TotalSeconds;
            if (_actKind == ActKind.Claude)
            {
                _spin.Angle = t * 90 % 360;
                double p = 1 + 0.08 * Math.Sin(t * 4);
                _pulse.ScaleX = _pulse.ScaleY = p;
            }
            else _dlArrow.Y = Math.Sin(t * 5) * 2;
        }

        // ------------------------------------------------------------------ focus timer
        internal static void AddTimerItems(ContextMenu m)
        {
            if (FocusTimer.Instance.Running)
                m.Items.Add(Theme.MenuItem(L.T("stopTimer"), () => FocusTimer.Instance.Stop(), ""));
            else
            {
                var sub = new MenuItem { Header = L.T("focusTimer"), Icon = new TextBlock { Text = "", FontFamily = Theme.Icons, FontSize = 13 } };
                foreach (var min in new[] { 5, 15, 25, 50 })
                {
                    int mm = min;
                    sub.Items.Add(Theme.MenuItem($"{mm} {L.T("minutes")}", () => FocusTimer.Instance.Start(mm)));
                }
                m.Items.Add(sub);
            }
        }

        private void OnTimerFinished()
        {
            if (_mode == IslandMode.Activity) SetMode(ResolveIdleMode());   // don't collapse an island the user has open
            ShowToast(Glyph("", 26, Color.FromRgb(0xFF, 0x9F, 0x0A)), L.T("timerDone"), $"{(int)FocusTimer.Instance.Total.TotalMinutes} {L.T("minutes")}", Glyph("", 20, Color.FromRgb(0x30, 0xD1, 0x58)), 6);
        }

        // ------------------------------------------------------------------ completions
        private void OnClaudeCompleted(string project, TimeSpan dur, long tokens)
        {
            if (!AppSettings.Current.Claude.LiveActivity) return;
            string time = dur.TotalMinutes >= 1 ? $"{(int)dur.TotalMinutes}{(L.Arabic ? "د" : "m")} {dur.Seconds}{(L.Arabic ? "ث" : "s")}" : $"{dur.Seconds}{(L.Arabic ? "ث" : "s")}";
            string sub = string.Join(" · ", new[] { project, time, tokens > 0 ? ClaudeUsageService.FormatTokens(tokens) + " " + L.T("tokens") : null }.Where(s => !string.IsNullOrEmpty(s)));
            ShowToast(ClaudeMark(30), L.T("claudeDone"), sub, Glyph("", 22, Color.FromRgb(0x30, 0xD1, 0x58)), 6);
        }

        private void OnDownloadCompleted(string path)
        {
            if (!S.DownloadsActivity) return;
            var icon = new Image { Source = Interop.ShellHelper.GetIcon(path, 96), Width = 44, Height = 44 };
            ShowToast(icon, L.T("downloadDone"), System.IO.Path.GetFileName(path), Glyph("", 18, Color.FromArgb(0xC0, 255, 255, 255)), 5,
                () => { try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch { } });
        }

        // ------------------------------------------------------------------ clipboard (opened by shortcut)
        private DispatcherTimer _outsideWatch;
        private bool _outsideWasDown;

        /// <summary>
        /// Opens the clipboard page. Opened from the keyboard the cursor may be anywhere, so it closes on
        /// a click outside the island or Escape rather than on mouse-leave.
        /// </summary>
        public void OpenClipboard()
        {
            if (!IsVisible || _fullscreenHidden) return;
            _toastTimer.Stop();
            if (_mode != IslandMode.Expanded) SetMode(IslandMode.Expanded);
            _panel.ShowClipboard();
            _outsideWasDown = true;
            _outsideWatch ??= new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Input, (s, e) => WatchOutside(), Dispatcher);
            _outsideWatch.Start();
        }

        private void WatchOutside()
        {
            if (_mode != IslandMode.Expanded) { _outsideWatch.Stop(); return; }
            if ((GetAsyncKeyState(0x1B) & 0x8000) != 0) { SetMode(ResolveIdleMode()); return; }
            bool down = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0;
            bool pressed = down && !_outsideWasDown;
            _outsideWasDown = down;
            if (pressed && !CursorOverPill()) SetMode(ResolveIdleMode());
        }
        private void OnUpdateFound()
        {
            var u = UpdateService.Instance;
            var badge = new Border
            {
                Width = 40, Height = 40, CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Theme.Accent),
                Child = Glyph("\uE896", 20, Colors.White)
            };
            ShowToast(badge, L.T("updateAvailable"), string.Format(L.T("updateTap"), UpdateService.Format(u.Latest)),
                      Glyph("\uE8A7", 18, Color.FromArgb(0xC0, 255, 255, 255)), 8, u.OpenReleasePage);
        }

        // ------------------------------------------------------------------ HUDs
        private void OnVolume()
        {
            if (!S.VolumeHud || VolumeService.Instance.Quiet) return;
            var v = VolumeService.Instance;
            string glyph = v.Muted || v.Volume < 0.01 ? "" : v.Volume < 0.34 ? "" : v.Volume < 0.67 ? "" : "";
            ShowHud(glyph, v.Muted ? 0 : v.Volume, v.Muted ? "—" : $"{v.Volume * 100:0}");
        }

        private void OnBrightness()
        {
            if (!S.BrightnessHud || VolumeService.Instance.Quiet) return;
            int b = VolumeService.Instance.Brightness;
            ShowHud("", b / 100.0, b.ToString());
        }

        /// <summary>iOS-style level HUD inside the island; repeated changes update it in place.</summary>
        private void ShowHud(string glyph, double fraction, string value)
        {
            if (!IsVisible || _mode == IslandMode.Expanded || App.ToastTarget != this) return;
            if (_hudActive && _mode == IslandMode.Toast && _toastMiddle.Content == _hudMeter)
            {
                _hudGlyph.Text = glyph;
                _hudMeter.Value = fraction;
                _hudValue.Text = value;
                _toastTimer.Stop(); _toastTimer.Start();
                return;
            }
            _hudGlyph = Glyph(glyph, 20, Colors.White);
            _hudGlyph.Width = 24;
            _hudMeter = new Meter { Height = 7, Width = 190, Color = Colors.White };
            _hudMeter.Value = fraction;
            _hudValue = Text(value, 13, FontWeights.SemiBold, Colors.White);
            _hudValue.Width = 30; _hudValue.TextAlignment = TextAlignment.Right;
            ShowToast(_hudGlyph, null, null, _hudValue, 1.6, null, _hudMeter);
            _hudActive = true;
            _toast.H = 52;
            UpdateTargets();
        }
    }
}
