using System;
using System.Diagnostics;
using System.Windows.Interop;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using OpenTaskbar.Core;
using OpenTaskbar.Dock;
using OpenTaskbar.Glass;
using OpenTaskbar.Island;
using OpenTaskbar.Services;
using OpenTaskbar.Settings;

namespace OpenTaskbar
{
    public partial class App : Application
    {
        private static Mutex _mutex;
        private static EventWaitHandle _showSignal;
        /// <summary>One dock + menu bar + island per connected display.</summary>
        public sealed class ScreenSet
        {
            public ScreenRef Screen;
            public DockWindow Dock;
            public MenuBar.MenuBarWindow MenuBar;
            public IslandWindow Island;
            public bool Active = true;
        }
        private static readonly List<ScreenSet> _sets = new();
        private static IEnumerable<ScreenSet> ActiveSets => _sets.Where(s => s.Active);
        private static ScreenSet PrimarySet => ActiveSets.FirstOrDefault(s => s.Screen.Primary) ?? ActiveSets.FirstOrDefault();
        public static DockWindow Dock => PrimarySet?.Dock;
        public static IslandWindow Island => PrimarySet?.Island;
        public static MenuBar.MenuBarWindow MenuBar => PrimarySet?.MenuBar;
        public static IEnumerable<IslandWindow> Islands => ActiveSets.Select(s => s.Island);

        /// <summary>The island that shows banners/HUDs: the one on the display with the mouse.</summary>
        public static IslandWindow ToastTarget => ActiveSets.FirstOrDefault(s => s.Island.HasCursor)?.Island ?? Island;
        private static WindowTracker _sharedTracker;
        private static DispatcherTimer _screenDebounce;
        private static bool _lastAllDisplays;
        private static SettingsWindow _settings;
        private WindowTracker _tracker;
        private bool _primary;

        protected override void OnStartup(StartupEventArgs e)
        {
            if (e.Args.Length == 3 && e.Args[0] == "--dump-icon")
            {
                // diagnostics: OpenTaskbar --dump-icon <file> <out.png>
                if (Interop.ShellHelper.GetIcon(e.Args[1], 128) is System.Windows.Media.Imaging.BitmapSource bs)
                {
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bs));
                    using var fs = File.Create(e.Args[2]);
                    enc.Save(fs);
                }
                Shutdown();
                return;
            }
            if (e.Args.Length > 1 && e.Args[0] == "--targettest")
            {
                // diagnostics: which clickable target does aiming help find at these screen points?
                AppSettings.Load();
                var sb = new System.Text.StringBuilder();
                foreach (var pt in e.Args.Skip(1))
                {
                    var xy = pt.Split(',');
                    if (xy.Length != 2 || !double.TryParse(xy[0], out double x) || !double.TryParse(xy[1], out double y)) continue;
                    var r = HandControl.TargetFinder.Find(x, y);
                    sb.AppendLine(r is Rect rr ? $"{x},{y} -> target {rr.Left:0},{rr.Top:0} {rr.Width:0}x{rr.Height:0} (distance {HandControl.TargetFinder.Distance(rr, x, y):0})" : $"{x},{y} -> none");
                }
                try { File.WriteAllText(Path.Combine(AppSettings.Folder, "targettest.log"), sb.ToString()); } catch { }
                Shutdown();
                return;
            }            if (e.Args.Length > 0 && e.Args[0] == "--handsim") { AppSettings.Load(); HandControl.HandTest.Simulate(this); return; }
            if (e.Args.Length > 0 && e.Args[0] == "--handtest")
            {
                // diagnostics: run the hand tracker for a few seconds and log timings (no mouse, no images kept)
                AppSettings.Load();
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                _ = HandControl.HandTest.RunAsync(this);
                return;
            }
            if (e.Args.Length == 2 && e.Args[0] == "--set-startup")
            {
                // used by the installer / uninstaller: OpenTaskbar --set-startup on|off
                AppSettings.Load();
                AppSettings.Current.StartWithWindows = e.Args[1] == "on";
                if (e.Args[1] == "on") AppSettings.SaveNow();   // "off" runs at uninstall: don't recreate settings
                ApplyStartup();
                // never leave the Windows taskbar hidden (e.g. uninstalling after a crash)
                if (e.Args[1] == "off" && !Mutex.TryOpenExisting("OpenTaskbar.SingleInstance", out _)) TaskbarController.RecoverFromCrash();
                Shutdown();
                return;
            }
            _mutex = new Mutex(true, "OpenTaskbar.SingleInstance", out bool first);
            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "OpenTaskbar.ShowSettings");
            var quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "OpenTaskbar.Quit");
            bool quit = e.Args.Length > 0 && e.Args[0] == "--quit";
            if (!first || quit)
            {
                if (quit)
                {
                    quitSignal.Set();   // ask the running instance to exit cleanly
                    // nothing was running (e.g. it had been killed): undo what it left behind
                    if (first) { AppSettings.Load(); TaskbarController.RecoverFromCrash(); }
                }
                else
                {
                    // we hold the foreground right (the user just launched us): pass it on so the
                    // running instance's Settings window can come to the front
                    Interop.Native.AllowSetForegroundWindow(-1);
                    _showSignal.Set();   // ask the running instance to open its settings
                }
                Shutdown();
                return;
            }
            _primary = true;
            new Thread(() => { quitSignal.WaitOne(); Current?.Dispatcher.BeginInvoke(new Action(() => Current.Shutdown())); }) { IsBackground = true }.Start();

            DispatcherUnhandledException += (s, ex) => { Log(ex.Exception); ex.Handled = true; };
            AppDomain.CurrentDomain.UnhandledException += (s, ex) => { Log(ex.ExceptionObject as Exception); TaskbarController.Restore(); SystemTray.Stop(); };
            AppDomain.CurrentDomain.ProcessExit += (s, ex) => TaskbarController.Restore();

            base.OnStartup(e);
            _boot = System.Diagnostics.Stopwatch.StartNew();
            AppSettings.Load();
            try { Directory.CreateDirectory(AppSettings.Folder); File.WriteAllText(Path.Combine(AppSettings.Folder, "startup.log"), $"{DateTime.Now:u} settings loaded from: {AppSettings.LoadedFrom}\n"); } catch { }
            // about to hide the taskbar again? then a crash marker is simply kept (no slow restore + re-hide)
            TaskbarController.RecoverFromCrash(reapplying: AppSettings.Current.Dock.Enabled && AppSettings.Current.NativeTaskbar != NativeTaskbarMode.Keep);

            try { _ = CompositionHost.Compositor; }
            catch (Exception ex)
            {
                Log(ex);
                MessageBox.Show("OpenTaskbar requires Windows 10 (1903) or newer with desktop composition.\n\n" + ex.Message, "OpenTaskbar");
                Shutdown();
                return;
            }

            // what the first frame needs; the rest starts once the bars are on screen (see below)
            SystemMonitor.Instance.Start();
            MediaService.Instance.Start();
            VolumeService.Instance.Start();
            TimeTheme.Start();
            BootMark("services");
            SystemTray.Start();
            BootMark("tray");

            _tracker = new WindowTracker();
            BootMark("window tracker");
            _sharedTracker = _tracker;
            Appearance.Refresh();
            _lastAllDisplays = AppSettings.Current.AllDisplays;
            SyncScreens();
            BootMark("screens");
            // the taskbar switch runs in the background; re-reserve our space once Explorer has settled
            TaskbarController.Apply(AppSettings.Current.NativeTaskbar, () =>
            {
                foreach (var s in ActiveSets) { s.Dock.RefreshAppBar(); s.MenuBar.RefreshAppBar(); }
                BootMark("work area");
            });
            Dispatcher.BeginInvoke(new Action(() =>
            {
                BootMark("background services begin");
                ClaudeUsageService.Instance.Start();
                ClaudeActivityService.Instance.Start();
                PrivacyService.Instance.Start();
                DownloadsService.Instance.Start();
                UpdateService.Instance.Start();
                ClipboardService.Instance.Start();
                BootMark("background services");
            }), DispatcherPriority.Background);
            BootMark("windows");
            // the bars stay above every app: re-checked every second and whenever another window comes forward
            var zGuard = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (s, ev) => KeepOnTop(), Dispatcher);
            zGuard.Start();
            var zLater = new DispatcherTimer(TimeSpan.FromMilliseconds(350), DispatcherPriority.Background, (s, ev) => { ((DispatcherTimer)s).Stop(); KeepOnTop(); }, Dispatcher) { IsEnabled = false };
            _tracker.ForegroundChanged += () => { KeepOnTop(); zLater.Stop(); zLater.Start(); };   // apps often raise themselves a moment after activating
            ApplyStartup();

            // follow monitors being connected / disconnected / rearranged
            var displayHook = new HwndSource(new HwndSourceParameters("OpenTaskbar.Displays") { Width = 0, Height = 0, WindowStyle = 0 });
            displayHook.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg == 0x007E /*WM_DISPLAYCHANGE*/) { _screenDebounce.Stop(); _screenDebounce.Start(); }
                if (msg == 0x001A /*WM_SETTINGCHANGE*/) Current.Dispatcher.BeginInvoke(new Action(Appearance.Refresh));   // light / dark switched
                return IntPtr.Zero;
            });
            _screenDebounce = new DispatcherTimer(TimeSpan.FromMilliseconds(1500), DispatcherPriority.Background, (s, ev) => { _screenDebounce.Stop(); SyncScreens(); }, Dispatcher) { IsEnabled = false };

            AppSettings.Changed += () =>
            {
                TaskbarController.Apply(AppSettings.Current.NativeTaskbar);
                ApplyStartup();
                if (_lastAllDisplays != AppSettings.Current.AllDisplays) { _lastAllDisplays = AppSettings.Current.AllDisplays; SyncScreens(); }
                Appearance.Refresh();
                ApplyAccent();
            };
            ApplyAccent();

            // global shortcuts: Spotlight (Alt+Space), Mission Control (Ctrl+Alt+Up) — only claimed while
            // the feature is on, so turning it off gives the key back to Windows / other apps
            ApplyHotkeys();
            AppSettings.Changed += ApplyHotkeys;

            // second-instance launches bring up the settings window
            var t = new Thread(() =>
            {
                while (true)
                {
                    _showSignal.WaitOne();
                    Current?.Dispatcher.BeginInvoke(new Action(() => { foreach (var i in Islands) i.ShowAgain(); OpenSettings(); }));
                }
            }) { IsBackground = true };
            t.Start();

            if (e.Args.Length > 0 && e.Args[0] == "--settings") OpenSettings(e.Args.Length > 1 ? e.Args[1] : null);   // e.g. --settings about
            if (e.Args.Length > 0 && e.Args[0] == "--selftest")
            {
                // diagnostics: exercise every setting once everything is up
                var t2 = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
                t2.Tick += async (s, ev) => { t2.Stop(); await SelfTest.Run(); };
                t2.Start();
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (!_primary) { base.OnExit(e); return; }   // helper instances (--quit, second launch) must not touch state
            TaskbarController.Restore();
            Hotkeys.UnregisterAll();
            SystemTray.Stop();
            AppSettings.SaveNow();
            try { HandControl.HandControlService.Stop(); } catch { }   // release the camera (and any held button)
            foreach (var s in _sets) { try { s.Dock.Close(); s.Island.Close(); s.MenuBar.Close(); } catch { } }
            _tracker?.Dispose();
            base.OnExit(e);
        }

        /// <summary>Creates, moves, hides or revives a screen set for every display.</summary>
        private static System.Diagnostics.Stopwatch _boot;

        private static void KeepOnTop()
        {
            foreach (var s in ActiveSets) { s.MenuBar.KeepOnTop(); s.Island.KeepOnTop(); s.Dock.KeepOnTop(); }
        }

        /// <summary>Startup timeline in startup.log (first launch only), to keep an eye on boot speed.</summary>
        private static void BootMark(string what)
        {
            if (_boot == null || _boot.ElapsedMilliseconds > 30000) return;
            try { File.AppendAllText(Path.Combine(AppSettings.Folder, "startup.log"), $"  {what}: {_boot.ElapsedMilliseconds} ms\n"); } catch { }
        }

        private static T Timed<T>(string what, Func<T> make) { var v = make(); BootMark(what); return v; }

        private static void SyncScreens()
        {
            var screens = Interop.Native.Screens();
            bool all = AppSettings.Current.AllDisplays;
            var wanted = screens.Where(s => all || s.primary).ToList();
            if (wanted.Count == 0 && screens.Count > 0) wanted.Add(screens[0]);
            foreach (var (device, info, primary) in wanted)
            {
                var set = _sets.FirstOrDefault(x => x.Screen.Device == device);
                if (set == null)
                {
                    var sr = new ScreenRef(device, info, primary);
                    set = new ScreenSet
                    {
                        Screen = sr,
                        Dock = Timed("dock ctor", () => new DockWindow(_sharedTracker, sr)),
                        Island = Timed("island ctor", () => new IslandWindow(sr)),
                        MenuBar = Timed("menubar ctor", () => new MenuBar.MenuBarWindow(_sharedTracker, sr))
                    };
                    set.Dock.Island = set.Island; set.Dock.MenuBar = set.MenuBar; set.MenuBar.Island = set.Island;
                    _sets.Add(set);
                    set.Dock.Start(); BootMark("dock start");
                    set.MenuBar.Start(); BootMark("menubar start");
                    set.Island.Start(); BootMark("island start");
                    set.Island.RaiseAbove();
                }
                else
                {
                    if (!set.Active) { set.Active = true; set.Dock.SetActive(true); set.MenuBar.SetActive(true); set.Island.SetActive(true); }
                    set.Dock.Relocate(); set.MenuBar.Relocate(); set.Island.Relocate();
                    set.Island.RaiseAbove();
                }
            }
            foreach (var set in _sets.Where(s => s.Active && !wanted.Any(w => w.device == s.Screen.Device)))
            {
                set.Active = false;
                set.Dock.SetActive(false); set.MenuBar.SetActive(false); set.Island.SetActive(false);
            }
        }

        private static (bool spot, bool mission, bool clip, bool hand)? _hotkeysFor;

        private static void ApplyHotkeys()
        {
            var want = (AppSettings.Current.SpotlightEnabled, AppSettings.Current.MissionControlEnabled, AppSettings.Current.ClipboardHistory, AppSettings.Current.HandHotkey);
            if (_hotkeysFor == want) return;
            _hotkeysFor = want;
            Hotkeys.UnregisterAll();
            if (want.Item1 && !Hotkeys.Register(Hotkeys.Alt, 0x20, OpenSpotlight))
                Log(new Exception("Alt+Space is already used by another app; Spotlight is available from the menu bar search icon."));
            if (want.Item2 && !Hotkeys.Register(Hotkeys.Ctrl | Hotkeys.Alt, 0x26, () => OpenMissionControl(null)))
                Log(new Exception("Ctrl+Alt+Up is already used by another app; Mission Control is available from the menu bar."));
            if (want.Item3 && !Hotkeys.Register(Hotkeys.Ctrl | Hotkeys.Alt, 0x56 /*V*/, () => ToastTarget?.OpenClipboard()))
                Log(new Exception("Ctrl+Alt+V is already used by another app; the clipboard is available in the expanded island."));
            if (want.Item4 && !Hotkeys.Register(Hotkeys.Ctrl | Hotkeys.Alt, 0x48 /*H*/, HandControl.HandControlService.Toggle))
                Log(new Exception("Ctrl+Alt+H is already used by another app; hand control is available in Control Center."));
        }

        /// <summary>The accent colour is used by menus, sliders, highlights… across every window.</summary>
        private static void ApplyAccent() => Current.Resources["AccentBrush"] = new System.Windows.Media.SolidColorBrush(Theme.Accent);

        private static Spotlight.SpotlightWindow _spotlight;
        private static readonly Dictionary<string, MissionControl.MissionControlWindow> _mission = new();
        private static ControlCenter.ControlCenterWindow _controlCenter;

        /// <summary>Opens (or closes) the Control Center under a menu-bar item (screen rectangle, physical px).</summary>
        public static void ToggleControlCenter(Rect anchorPx)
        {
            _controlCenter ??= new ControlCenter.ControlCenterWindow();
            _controlCenter.Toggle(anchorPx);
        }

        public static void OpenSpotlight()
        {
            _spotlight ??= new Spotlight.SpotlightWindow();
            _spotlight.Toggle();
        }

        /// <summary>Mission Control on the given display (or the one with the mouse).</summary>
        public static void OpenMissionControl(ScreenRef screen)
        {
            if (screen == null)
            {
                Interop.Native.GetCursorPos(out var c);
                screen = ActiveSets.FirstOrDefault(s => s.Screen.Contains(c.X, c.Y))?.Screen ?? PrimarySet?.Screen;
            }
            if (screen == null) return;
            if (!_mission.TryGetValue(screen.Device, out var mc)) _mission[screen.Device] = mc = new MissionControl.MissionControlWindow(_sharedTracker, screen);
            mc.Toggle();
        }

        public static void OpenSettings(string section = null)
        {
            if (_settings == null || !_settings.IsLoaded)
            {
                _settings = new SettingsWindow();
                _settings.Closed += (s, e) => _settings = null;
                _settings.Show();
            }
            if (section != null) _settings.Navigate(section);
            if (_settings.WindowState == WindowState.Minimized) _settings.WindowState = WindowState.Normal;
            _settings.Activate();
        }

        public static void ReopenSettings(string section)
        {
            _settings?.Close();
            _settings = null;
            Current.Dispatcher.BeginInvoke(new Action(() => OpenSettings(section)), DispatcherPriority.Background);
        }

        private static string _startupApplied;
        private const string StartupTask = "OpenTaskbar";

        /// <summary>
        /// Launch at sign-in through a Task Scheduler logon task: unlike the Run key (which Explorer
        /// deliberately delays and starts at low priority) it starts right away, at normal priority, on
        /// battery too. Falls back to the Run key if the task can't be created. Runs off the UI thread.
        /// </summary>
        private static void ApplyStartup()
        {
            bool on = AppSettings.Current.StartWithWindows;
            var exe = Environment.ProcessPath;
            string key = on + "|" + exe;
            if (key == _startupApplied) return;
            _startupApplied = key;
            var t = new Thread(() =>
            {
                try
                {
                    bool task = on && CreateStartupTask(exe);
                    if (!on) Schtasks($"/Delete /TN \"{StartupTask}\" /F");
                    using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                    if (k == null) return;
                    if (on && !task) k.SetValue("OpenTaskbar", $"\"{exe}\"");                     // fallback
                    else if (k.GetValue("OpenTaskbar") != null) k.DeleteValue("OpenTaskbar");     // never both (a 2nd launch opens Settings)
                }
                catch (Exception ex) { Log(ex); }
            }) { IsBackground = false };
            t.Start();
            if (Current is not App { _primary: true }) t.Join();   // --set-startup: finish before the helper exits
        }

        private static bool CreateStartupTask(string exe)
        {
            string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            string esc(string s) => System.Security.SecurityElement.Escape(s);
            var xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo><Description>Starts OpenTaskbar when you sign in.</Description></RegistrationInfo>
  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{esc(user)}</UserId></LogonTrigger></Triggers>
  <Principals><Principal id=""Author""><UserId>{esc(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>false</AllowHardTerminate>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>4</Priority>
  </Settings>
  <Actions Context=""Author""><Exec><Command>{esc(exe)}</Command></Exec></Actions>
</Task>";
            var file = Path.Combine(Path.GetTempPath(), "opentaskbar-startup.xml");
            try
            {
                File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
                return Schtasks($"/Create /TN \"{StartupTask}\" /XML \"{file}\" /F") == 0;
            }
            finally { try { File.Delete(file); } catch { } }
        }

        private static int Schtasks(string args)
        {
            try
            {
                using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("schtasks.exe", args)
                {
                    CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
                });
                if (p == null) return -1;
                p.WaitForExit(15000);
                return p.HasExited ? p.ExitCode : -1;
            }
            catch { return -1; }
        }
        public static void Log(Exception ex)
        {
            if (ex == null) return;
            try
            {
                Directory.CreateDirectory(AppSettings.Folder);
                File.AppendAllText(Path.Combine(AppSettings.Folder, "error.log"), $"[{DateTime.Now:u}] {ex}\n\n");
            }
            catch { }
            Debug.WriteLine(ex);
        }
    }
}
