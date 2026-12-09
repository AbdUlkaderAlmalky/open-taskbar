using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Win32;
using Windows.Devices.Radios;
using Windows.Networking.Connectivity;

namespace OpenTaskbar.Services
{
    /// <summary>
    /// System switches for the Control Center: Wi‑Fi / Bluetooth radios (Windows.Devices.Radios),
    /// the connected network's name, and the Windows light / dark mode.
    /// </summary>
    public sealed class QuickControls
    {
        public static QuickControls Instance { get; } = new();

        public bool HasWifi => _wifi != null;
        public bool HasBluetooth => _bt != null;
        public bool WifiOn => _wifi?.State == RadioState.On;
        public bool BluetoothOn => _bt?.State == RadioState.On;
        public string NetworkName { get; private set; } = "";
        public event Action Changed;

        private Radio _wifi, _bt;
        private Dispatcher _ui;
        private bool _started;

        /// <summary>Finds the radios (once) and refreshes the network name; safe to call every time the panel opens.</summary>
        public async Task RefreshAsync()
        {
            _ui ??= Dispatcher.CurrentDispatcher;
            if (!_started)
            {
                _started = true;
                try
                {
                    if (await Radio.RequestAccessAsync() == RadioAccessStatus.Allowed)
                    {
                        var radios = await Radio.GetRadiosAsync();
                        _wifi = radios.FirstOrDefault(r => r.Kind == RadioKind.WiFi);
                        _bt = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
                        if (_wifi != null) _wifi.StateChanged += (s, e) => Raise();
                        if (_bt != null) _bt.StateChanged += (s, e) => Raise();
                    }
                }
                catch { }
                try { NetworkInformation.NetworkStatusChanged += s => Raise(); } catch { }
            }
            Raise();
        }

        // ---------------------------------------------------------------- mobile hotspot
        public bool HotspotOn { get; private set; }

        private static Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager Tether()
        {
            try
            {
                var p = NetworkInformation.GetInternetConnectionProfile();
                if (p == null) return null;
                if (Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager.GetTetheringCapabilityFromConnectionProfile(p)
                    != Windows.Networking.NetworkOperators.TetheringCapability.Enabled) return null;
                return Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager.CreateFromConnectionProfile(p);
            }
            catch { return null; }
        }

        /// <summary>Turns the mobile hotspot on / off; if Windows won't let us, opens its settings page.</summary>
        public async void ToggleHotspot()
        {
            var t = Tether();
            if (t == null) { OpenSettings("ms-settings:network-mobilehotspot"); return; }
            try
            {
                var r = t.TetheringOperationalState == Windows.Networking.NetworkOperators.TetheringOperationalState.On
                    ? await t.StopTetheringAsync() : await t.StartTetheringAsync();
                if (r.Status != Windows.Networking.NetworkOperators.TetheringOperationStatus.Success) OpenSettings("ms-settings:network-mobilehotspot");
            }
            catch { OpenSettings("ms-settings:network-mobilehotspot"); }
            Raise();
        }

        private static void OpenSettings(string uri)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
        }

        private void Raise()
        {
            NetworkName = ReadNetworkName();
            try { HotspotOn = Tether()?.TetheringOperationalState == Windows.Networking.NetworkOperators.TetheringOperationalState.On; } catch { HotspotOn = false; }
            _ui?.BeginInvoke(new Action(() => Changed?.Invoke()));
        }

        private static string ReadNetworkName()
        {
            try
            {
                // the connected Wi‑Fi's profile name is its SSID (reading the SSID itself needs location access);
                // look for it explicitly, the "internet" profile may be a VPN running on top of it
                var wlan = NetworkInformation.GetConnectionProfiles().FirstOrDefault(p =>
                    p.IsWlanConnectionProfile && p.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None);
                return wlan?.ProfileName ?? "";
            }
            catch { return ""; }
        }

        public async void ToggleWifi() => await Toggle(_wifi);
        public async void ToggleBluetooth() => await Toggle(_bt);

        private static async Task Toggle(Radio r)
        {
            if (r == null) return;
            try { await r.SetStateAsync(r.State == RadioState.On ? RadioState.Off : RadioState.On); } catch { }
        }

        // ---------------------------------------------------------------- Windows light / dark mode
        private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        public static bool WindowsDark
        {
            get
            {
                try
                {
                    using var k = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
                    return !(k?.GetValue("AppsUseLightTheme") is int v && v == 1);
                }
                catch { return true; }
            }
        }

        [DllImport("user32", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(IntPtr h, int msg, IntPtr w, string l, int flags, int timeout, out IntPtr result);

        /// <summary>Switches apps and the system (taskbar, Start…) between light and dark, like Settings does.</summary>
        public static void SetWindowsDark(bool dark)
        {
            try
            {
                using var k = Registry.CurrentUser.CreateSubKey(PersonalizeKey);
                k.SetValue("AppsUseLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
                k.SetValue("SystemUsesLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
                // tell running apps (and our own Appearance) to pick it up; a broadcast waits on every window,
                // so it runs off the UI thread
                Task.Run(() => SendMessageTimeout(new IntPtr(0xFFFF) /*HWND_BROADCAST*/, 0x001A /*WM_SETTINGCHANGE*/, IntPtr.Zero, "ImmersiveColorSet", 2 /*SMTO_ABORTIFHUNG*/, 200, out _));
            }
            catch { }
        }
    }
}
