using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;

namespace OpenTaskbar.Services
{
    /// <summary>
    /// Master volume (Core Audio) and display brightness (power-setting notifications),
    /// so the island can show iOS-style HUDs and the mouse wheel can change the volume.
    /// </summary>
    public sealed class VolumeService
    {
        public static VolumeService Instance { get; } = new();
        public float Volume { get; private set; } = -1;
        public bool Muted { get; private set; }
        public int Brightness { get; private set; } = -1;
        public event Action VolumeChanged;
        public event Action BrightnessChanged;
        /// <summary>A fresh reading of the real brightness arrived (quietly: no HUD).</summary>
        public event Action BrightnessUpdated;

        // ---------------------------------------------------------------- Core Audio interop
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            int RegisterControlChangeNotify(IntPtr notify);
            int UnregisterControlChangeNotify(IntPtr notify);
            int GetChannelCount(out uint count);
            int SetMasterVolumeLevel(float level, ref Guid ctx);
            int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
            int GetMasterVolumeLevel(out float level);
            int GetMasterVolumeLevelScalar(out float level);
            int SetChannelVolumeLevel(uint ch, float level, ref Guid ctx);
            int SetChannelVolumeLevelScalar(uint ch, float level, ref Guid ctx);
            int GetChannelVolumeLevel(uint ch, out float level);
            int GetChannelVolumeLevelScalar(uint ch, out float level);
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        private IAudioEndpointVolume _endpoint;
        private DateTime _endpointAt;
        private bool _primed;

        // ---------------------------------------------------------------- brightness
        [DllImport("user32")] private static extern IntPtr RegisterPowerSettingNotification(IntPtr h, ref Guid g, int flags);
        private static Guid VideoBrightness = new("aded5e82-b909-4619-9949-f5d71dac0bcb");
        private HwndSource _powerWnd;
        private bool _brightnessPrimed;

        public void Start()
        {
            _ui = Dispatcher.CurrentDispatcher;
            var t = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (s, e) => PollVolume(), Dispatcher.CurrentDispatcher);
            t.Start();
            try
            {
                _powerWnd = new HwndSource(new HwndSourceParameters("OpenTaskbar.Power") { Width = 0, Height = 0, WindowStyle = 0 });
                _powerWnd.AddHook(PowerHook);
                RegisterPowerSettingNotification(_powerWnd.Handle, ref VideoBrightness, 0);
            }
            catch { }
        }

        private IAudioEndpointVolume Endpoint()
        {
            if (_endpoint != null && DateTime.Now - _endpointAt < TimeSpan.FromSeconds(4)) return _endpoint;
            try
            {
                var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                if (en.GetDefaultAudioEndpoint(0 /*eRender*/, 1 /*eMultimedia*/, out var dev) != 0 || dev == null) return _endpoint = null;
                var iid = typeof(IAudioEndpointVolume).GUID;
                dev.Activate(ref iid, 23 /*CLSCTX_ALL*/, IntPtr.Zero, out object o);
                _endpoint = (IAudioEndpointVolume)o;
                _endpointAt = DateTime.Now;
            }
            catch { _endpoint = null; }
            return _endpoint;
        }

        private void PollVolume()
        {
            var ep = Endpoint();
            if (ep == null) return;
            try
            {
                ep.GetMasterVolumeLevelScalar(out float v);
                ep.GetMute(out bool m);
                if (Math.Abs(v - Volume) > 0.004 || m != Muted)
                {
                    Volume = v; Muted = m;
                    if (_primed) VolumeChanged?.Invoke();
                    _primed = true;
                }
            }
            catch { _endpoint = null; }
        }

        /// <summary>Changes the volume by a delta (used by the mouse wheel over the island).</summary>
        public void Nudge(float delta)
        {
            var ep = Endpoint();
            if (ep == null) return;
            try
            {
                var ctx = Guid.Empty;
                ep.GetMasterVolumeLevelScalar(out float v);
                v = Math.Clamp(v + delta, 0, 1);
                ep.SetMasterVolumeLevelScalar(v, ref ctx);
                if (v > 0) ep.SetMute(false, ref ctx);
                PollVolume();
            }
            catch { }
        }

        public void ToggleMute()
        {
            var ep = Endpoint();
            if (ep == null) return;
            try { var ctx = Guid.Empty; ep.GetMute(out bool m); ep.SetMute(!m, ref ctx); PollVolume(); } catch { }
        }

        // ---------------------------------------------------------------- microphone (default capture device)
        private IAudioEndpointVolume Mic()
        {
            try
            {
                var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                if (en.GetDefaultAudioEndpoint(1 /*eCapture*/, 0 /*eConsole*/, out var dev) != 0 || dev == null) return null;
                var iid = typeof(IAudioEndpointVolume).GUID;
                dev.Activate(ref iid, 23 /*CLSCTX_ALL*/, IntPtr.Zero, out object o);
                return o as IAudioEndpointVolume;
            }
            catch { return null; }
        }

        public bool HasMic => Mic() != null;

        public bool MicMuted
        {
            get { try { var m = Mic(); if (m == null) return true; m.GetMute(out bool muted); return muted; } catch { return true; } }
        }

        public void ToggleMic()
        {
            try { var m = Mic(); if (m == null) return; var ctx = Guid.Empty; m.GetMute(out bool muted); m.SetMute(!muted, ref ctx); } catch { }
        }

        /// <summary>
        /// While a slider in the Control Center is being dragged the island shouldn't also pop up its HUD.
        /// </summary>
        public DateTime QuietUntil { get; set; }
        public bool Quiet => DateTime.Now < QuietUntil;

        /// <summary>Sets the master volume (0..1); unmutes when raised above zero.</summary>
        public void SetVolume(float level)
        {
            var ep = Endpoint();
            if (ep == null) return;
            try
            {
                var ctx = Guid.Empty;
                level = Math.Clamp(level, 0, 1);
                ep.SetMasterVolumeLevelScalar(level, ref ctx);
                if (level > 0) ep.SetMute(false, ref ctx);
                PollVolume();
            }
            catch { }
        }

        // ---------------------------------------------------------------- brightness (WMI)
        // The power plan's "display brightness" value doesn't always match the panel (adaptive brightness,
        // OEM drivers), so the real level is read and set through WMI, off the UI thread.
        private readonly object _bLock = new();
        private int _pendingBrightness = -1;
        private bool _applying;
        private Dispatcher _ui;

        /// <summary>True when the display reports a brightness level that can be changed.</summary>
        public bool HasBrightness => Brightness >= 0;

        /// <summary>Sets the built-in display's brightness (0..100); rapid calls (a dragged slider) are coalesced.</summary>
        public void SetBrightness(int percent)
        {
            percent = Math.Clamp(percent, 0, 100);
            Brightness = percent;
            lock (_bLock)
            {
                _pendingBrightness = percent;
                if (_applying) return;
                _applying = true;
            }
            Task.Run(() =>
            {
                while (true)
                {
                    int v;
                    lock (_bLock)
                    {
                        if (_pendingBrightness < 0) { _applying = false; return; }
                        v = _pendingBrightness;
                        _pendingBrightness = -1;
                    }
                    WmiSetBrightness(v);
                }
            });
        }

        /// <summary>Re-reads the panel's real brightness (raises <see cref="BrightnessChanged"/> if it moved).</summary>
        public void RefreshBrightness(bool announce = false)
        {
            Task.Run(() =>
            {
                int v = WmiGetBrightness();
                if (v < 0) return;
                _ui?.BeginInvoke(new Action(() =>
                {
                    bool changed = v != Brightness;
                    Brightness = v;
                    if (changed && announce) BrightnessChanged?.Invoke();
                    BrightnessUpdated?.Invoke();
                }));
            });
        }

        private static dynamic WmiService() =>
            ((dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator"))).ConnectServer(".", @"root\wmi");

        private static int WmiGetBrightness()
        {
            try
            {
                var set = WmiService().ExecQuery("SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE");
                if ((int)set.Count == 0) return -1;
                return Convert.ToInt32(set.ItemIndex(0).Properties_.Item("CurrentBrightness").Value);
            }
            catch { return -1; }
        }

        private static void WmiSetBrightness(int v)
        {
            try
            {
                var set = WmiService().ExecQuery("SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE");
                int n = set.Count;
                for (int i = 0; i < n; i++)
                {
                    var o = set.ItemIndex(i);
                    var args = o.Methods_.Item("WmiSetBrightness").InParameters.SpawnInstance_();
                    args.Properties_.Item("Timeout").Value = 1;
                    args.Properties_.Item("Brightness").Value = (byte)v;
                    o.ExecMethod_("WmiSetBrightness", args);
                }
            }
            catch { }
        }
        [StructLayout(LayoutKind.Sequential)] private struct POWERBROADCAST_SETTING { public Guid PowerSetting; public int DataLength; public int Data; }

        private IntPtr PowerHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x0218 /*WM_POWERBROADCAST*/ && wParam.ToInt32() == 0x8013 /*PBT_POWERSETTINGCHANGE*/)
            {
                var s = Marshal.PtrToStructure<POWERBROADCAST_SETTING>(lParam);
                if (s.PowerSetting == VideoBrightness && s.DataLength >= 4)
                {
                    if (Brightness < 0) Brightness = s.Data;          // until WMI answers
                    RefreshBrightness(announce: _brightnessPrimed);    // the HUD shows the panel's real level
                    _brightnessPrimed = true;
                }
            }
            return IntPtr.Zero;
        }
    }
}
