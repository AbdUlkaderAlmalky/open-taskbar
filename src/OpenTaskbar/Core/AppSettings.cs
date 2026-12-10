using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenTaskbar.Core
{
    public enum NativeTaskbarMode { Hide, AutoHide, Keep }
    public enum DockAutoHide { Never, Always, Smart }
    public enum IslandStyle { Black, Glass }
    public enum MotionStyle { Smooth, Bouncy, Snappy }
    public enum Indicator { None, Time, Claude, Cpu, Ram, Battery, Network, Date }
    public enum DockClockStyle { Analog, Calendar, Digital }
    public enum MenuBarLogo { Apple, Windows }

    public sealed class GlassSettings
    {
        public bool Blur { get; set; } = true;
        public string Tint { get; set; } = "#1C1C1E";
        public double TintOpacity { get; set; } = 0.28;
        public double Gloss { get; set; } = 0.16;
        public double Border { get; set; } = 0.42;
        public double Shadow { get; set; } = 0.35;
    }

    public sealed class DockSettings
    {
        public bool Enabled { get; set; } = true;
        public double IconSize { get; set; } = 46;
        public bool Magnification { get; set; } = true;
        public double MagnifyScale { get; set; } = 1.55;
        public double Spacing { get; set; } = 8;
        public double Padding { get; set; } = 9;
        public double BottomMargin { get; set; } = 8;
        public double CornerRadius { get; set; } = 22;
        public bool FullWidth { get; set; }
        public DockAutoHide AutoHide { get; set; } = DockAutoHide.Smart;
        public bool ReserveSpace { get; set; } = true;
        public bool ShowRunningApps { get; set; } = true;
        public bool ShowIndicators { get; set; } = true;
        public bool BounceOnLaunch { get; set; } = true;
        public bool ShowLabels { get; set; } = true;
        public bool ShowStartButton { get; set; } = true;
        public bool ShowSettingsButton { get; set; } = true;
        public bool ShowClock { get; set; } = true;
        public DockClockStyle ClockStyle { get; set; } = DockClockStyle.Analog;
        /// <summary>Unread badges and progress bars on app icons.</summary>
        public bool ShowBadges { get; set; } = true;
        public bool ShowTrash { get; set; } = true;
        /// <summary>Look revision the dock geometry / glass was last migrated to (see <see cref="AppSettings.MacDockLook"/>).</summary>
        public int StyleVersion { get; set; }
        public bool ImportedPins { get; set; }
        public bool AddedDownloadsStack { get; set; }
        public bool WindowPreviews { get; set; } = true;
        public List<string> Pinned { get; set; } = new();
        public GlassSettings Glass { get; set; } = new();
    }

    public sealed class IslandSettings
    {
        public bool Enabled { get; set; } = true;
        public IslandStyle Style { get; set; } = IslandStyle.Black;
        public double TopOffset { get; set; } = 8;
        public double CompactWidth { get; set; } = 190;
        public double CompactHeight { get; set; } = 34;
        public double ExpandedWidth { get; set; } = 560;
        public bool ExpandOnHover { get; set; }
        public bool HoverGrow { get; set; } = true;
        public Indicator Left { get; set; } = Indicator.Claude;
        public Indicator Right { get; set; } = Indicator.Time;
        public bool MediaActivity { get; set; } = true;
        public bool ChargingActivity { get; set; } = true;
        public bool ClaudeAlerts { get; set; } = true;
        public double ClaudeAlertPercent { get; set; } = 80;
        public bool AutoCollapse { get; set; } = true;
        /// <summary>Clicks pass through the idle island; resting the mouse on it activates it.</summary>
        public bool ClickThrough { get; set; } = true;
        public bool PrivacyDots { get; set; } = true;
        public bool DownloadsActivity { get; set; } = true;
        public bool VolumeHud { get; set; } = true;
        public bool BrightnessHud { get; set; } = true;
        public bool WheelVolume { get; set; } = true;
        public bool ShelfEnabled { get; set; } = true;
        public double ActivateDelayMs { get; set; } = 180;
        public GlassSettings Glass { get; set; } = new() { TintOpacity = 0.30, Shadow = 0.45 };
    }

    public sealed class MenuBarSettings
    {
        public bool Enabled { get; set; } = true;
        /// <summary>The logo at the start of the bar (opens Start).</summary>
        public MenuBarLogo Logo { get; set; } = MenuBarLogo.Apple;
        public double Height { get; set; } = 32;
        /// <summary>Island sits in the bar as a MacBook-style notch (flat top, rounded bottom).</summary>
        public bool NotchIsland { get; set; } = true;
        public bool ShowAppName { get; set; } = true;
        public bool ShowClaude { get; set; } = true;
        public bool ShowBattery { get; set; } = true;
        public bool ShowNetwork { get; set; } = true;
        public bool ShowVolume { get; set; } = true;
        public bool ShowSearch { get; set; } = true;
        public bool ShowDate { get; set; } = true;
        /// <summary>System-tray (notification area) icons in the bar.</summary>
        public bool ShowTray { get; set; } = true;
        public GlassSettings Glass { get; set; } = new() { TintOpacity = 0.34, Gloss = 0.04, Border = 0.16, Shadow = 0.18 };
    }

    public sealed class ClaudeSettings
    {
        public bool Enabled { get; set; } = true;
        public string DataFolder { get; set; } = "";
        public bool UseLiveLimits { get; set; } = true;
        /// <summary>Show a live activity while Claude Code works and a banner when it finishes.</summary>
        public bool LiveActivity { get; set; } = true;
        /// <summary>Tokens that equal 100% of the weekly limit; 0 = not calibrated yet.</summary>
        public double WeeklyTokenBudget { get; set; } = 0;
        /// <summary>When the plan's weekly limit resets (as shown on claude.ai › Settings › Usage).</summary>
        public DayOfWeek WeeklyResetDay { get; set; } = DayOfWeek.Monday;
        public int WeeklyResetHour { get; set; } = 0;
    }

    public sealed class MonitorSettings
    {
        public List<string> WatchedApps { get; set; } = new() { "chrome", "Code", "claude" };
        public int RefreshSeconds { get; set; } = 2;
    }

    public sealed class AppSettings
    {
        public string Language { get; set; } = "ar";
        public bool StartWithWindows { get; set; }
        /// <summary>Look for a newer release on GitHub and offer the download.</summary>
        public bool CheckForUpdates { get; set; } = true;
        public NativeTaskbarMode NativeTaskbar { get; set; } = NativeTaskbarMode.Hide;
        public bool HideInFullscreen { get; set; } = true;
        /// <summary>Dock, menu bar and island on every connected display (otherwise the main one only).</summary>
        public bool AllDisplays { get; set; } = true;
        public MotionStyle Motion { get; set; } = MotionStyle.Bouncy;
        public double AnimationSpeed { get; set; } = 1.0;
        public string Accent { get; set; } = "#0A84FF";
        /// <summary>Glass tint follows the wallpaper's colour.</summary>
        public bool AdaptiveTint { get; set; }
        /// <summary>Glass colour follows the time of day (warm at sunset, darker at night).</summary>
        public bool TimeTint { get; set; } = true;
        /// <summary>Glass catches a light that follows the cursor, and ripples when an app opens.</summary>
        public bool InteractiveGlass { get; set; } = true;
        /// <summary>Light / dark look for the bar, dock and Spotlight (Auto follows Windows).</summary>
        public ThemeMode Theme { get; set; } = ThemeMode.Auto;
        public bool SpotlightEnabled { get; set; } = true;
        public bool MissionControlEnabled { get; set; } = true;
        /// <summary>Menu-bar status icons open OpenTaskbar's Control Center (otherwise Windows quick settings).</summary>
        public bool ControlCenterEnabled { get; set; } = true;
        /// <summary>Remember copied text / images / files (in memory only) for the island's clipboard page (Ctrl+Alt+V).</summary>
        public bool ClipboardHistory { get; set; } = true;
        /// <summary>Ctrl+Alt+H turns hand control (webcam) on / off. It never starts by itself.</summary>
        public bool HandHotkey { get; set; } = true;
        /// <summary>How small a finger dip counts as a click (0.5 strict … 1.5 sensitive).</summary>
        public double HandSensitivity { get; set; } = 1.0;
        /// <summary>Pinch (thumb + finger, default) or dip (bend the finger) to click.</summary>
        public HandControl.HandClickMode HandClickMode { get; set; } = HandControl.HandClickMode.Pinch;
        /// <summary>Right click (and scrolling) with the middle finger.</summary>
        public bool HandRightClick { get; set; } = true;
        /// <summary>Aiming help: buttons and links are sticky and pull the pointer, near-miss clicks land on them.</summary>
        public bool HandMagnet { get; set; } = true;
        /// <summary>Hand pointer speed multiplier (precise mode).</summary>
        public double HandSpeed { get; set; } = 1.0;
        /// <summary>Precise (mouse-like, with acceleration) or direct (camera view = screen).</summary>
        public HandControl.HandPointerMode HandPointerMode { get; set; } = HandControl.HandPointerMode.Direct;
        /// <summary>One-time settings updates for hand control (1 = pointer follows the hand by default).</summary>
        public int HandVersion { get; set; }
        /// <summary>Files parked on the island's shelf.</summary>
        public List<string> Shelf { get; set; } = new();
        public DockSettings Dock { get; set; } = new();
        public IslandSettings Island { get; set; } = new();
        public MenuBarSettings MenuBar { get; set; } = new();
        public ClaudeSettings Claude { get; set; } = new();
        public MonitorSettings Monitor { get; set; } = new();
        public bool FirstRun { get; set; } = true;

        // ---------------------------------------------------------------- persistence
        /// <summary>Settings folder (OPENTASKBAR_DATA overrides it — used to test a fresh install).</summary>
        public static string Folder =>
            Environment.GetEnvironmentVariable("OPENTASKBAR_DATA") is { Length: > 0 } custom
                ? custom
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenTaskbar");
        private static string FilePath => Path.Combine(Folder, "settings.json");

        private static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() },
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        public static AppSettings Current { get; private set; } = new();
        public static event Action Changed;

        /// <summary>Where the settings came from at startup (shown in Settings › About).</summary>
        public static string LoadedFrom { get; private set; } = "settings.json";

        /// <summary>
        /// The macOS Sonoma / Sequoia dock: 48 px icons, tight spacing, dark frosted glass without
        /// gloss, an even light rim, ~19 px corners, floating just above the screen edge.
        /// </summary>
        public static void MacDockLook(DockSettings d)
        {
            d.IconSize = 48; d.Spacing = 6; d.Padding = 6; d.CornerRadius = 19; d.BottomMargin = 4;
            d.Glass.Blur = true; d.Glass.Tint = "#1E1E20"; d.Glass.TintOpacity = 0.46; d.Glass.Gloss = 0;
            d.Glass.Border = 0.26; d.Glass.Shadow = 0.32;
            d.StyleVersion = 2;
        }

        public static void Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
                else if (TryLoadShippedDefaults())   // fresh install: use the installer's preset look & feel
                    LoadedFrom = "defaults.json";
                else
                    LoadedFrom = "built-in defaults";
            }
            catch (Exception ex)
            {
                // damaged file (e.g. power cut while saving): keep a copy, then fall back to defaults
                App.Log(ex);
                try { File.Copy(FilePath, FilePath + ".corrupt", true); } catch { }
                if (TryLoadShippedDefaults()) { Current.FirstRun = false; LoadedFrom = "defaults.json (settings.json was damaged)"; }
                else Current = new AppSettings();
            }
            // one-time look updates for existing settings
            if (Current.Dock.StyleVersion < 2) MacDockLook(Current.Dock);
            if (Current.HandVersion < 1) { Current.HandPointerMode = HandControl.HandPointerMode.Direct; Current.HandVersion = 1; }
        }

        private static System.Windows.Threading.DispatcherTimer _saveTimer;

        /// <summary>Notifies listeners immediately (live preview) and saves to disk debounced.</summary>
        public static void Commit()
        {
            Changed?.Invoke();
            if (_saveTimer == null)
            {
                _saveTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
                _saveTimer.Tick += (s, e) => { _saveTimer.Stop(); SaveNow(); };
            }
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        public static void SaveNow()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                // atomic: write a temp file, then swap it in, so an interrupted save never truncates settings
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Json));
                File.Move(tmp, FilePath, overwrite: true);
            }
            catch { }
        }

        /// <summary>Serialized copy of the current settings (used by diagnostics to restore them).</summary>
        public static string Snapshot() => JsonSerializer.Serialize(Current, Json);

        /// <summary>Restores settings captured by <see cref="Snapshot"/> in place (existing listeners keep working).</summary>
        public static void Restore(string json)
        {
            var copy = JsonSerializer.Deserialize<AppSettings>(json, Json);
            if (copy == null) return;
            foreach (var p in typeof(AppSettings).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                if (p.CanWrite) p.SetValue(Current, p.GetValue(copy));
        }

        /// <summary>
        /// First run of a fresh install: start from the defaults shipped next to the program
        /// (defaults.json — the configuration the installer was built with), minus anything personal.
        /// </summary>
        private static bool TryLoadShippedDefaults() => (Current = ShippedDefaults() ?? Current) != null && _shippedOk;

        private static bool _shippedOk;

        /// <summary>The installer's defaults.json with personal data removed, or null if there is none.</summary>
        private static AppSettings ShippedDefaults()
        {
            _shippedOk = false;
            try
            {
                var dir = Path.GetDirectoryName(Environment.ProcessPath) ?? "";
                var file = Path.Combine(dir, "defaults.json");
                if (!File.Exists(file)) return null;
                var d = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file), Json);
                if (d == null) return null;
                // personal / machine-specific data never travels with the installer
                d.FirstRun = true;
                d.StartWithWindows = false;
                d.Shelf = new();
                d.Dock.Pinned = new();
                d.Dock.ImportedPins = false;
                d.Dock.AddedDownloadsStack = false;
                d.Claude.WeeklyTokenBudget = 0;
                d.Claude.DataFolder = "";
                d.Claude.WeeklyResetDay = DayOfWeek.Monday;   // each person's plan resets at a different time
                d.Claude.WeeklyResetHour = 0;
                _shippedOk = true;
                return d;
            }
            catch (Exception ex) { App.Log(ex); return null; }
        }

        /// <summary>
        /// Back to the out-of-box look (the installer's defaults, else built-in), keeping what is
        /// personal: language, pinned apps, launch-at-startup, the shelf and the Claude calibration.
        /// </summary>
        public static void Reset()
        {
            var old = Current;
            var fresh = ShippedDefaults() ?? new AppSettings();
            fresh.FirstRun = false;
            fresh.Language = old.Language;
            fresh.StartWithWindows = old.StartWithWindows;
            fresh.Shelf = old.Shelf;
            fresh.Dock.Pinned = old.Dock.Pinned;
            fresh.Dock.ImportedPins = true;
            fresh.Dock.AddedDownloadsStack = old.Dock.AddedDownloadsStack;
            fresh.Claude.WeeklyTokenBudget = old.Claude.WeeklyTokenBudget;
            fresh.Claude.WeeklyResetDay = old.Claude.WeeklyResetDay;
            fresh.Claude.WeeklyResetHour = old.Claude.WeeklyResetHour;
            fresh.Claude.DataFolder = old.Claude.DataFolder;
            Restore(Snapshot(fresh));
            Commit();
        }

        private static string Snapshot(AppSettings s) => JsonSerializer.Serialize(s, Json);
    }
}
