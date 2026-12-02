using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Threading;
using Microsoft.Win32;
using OpenTaskbar.Core;

namespace OpenTaskbar.Services
{
    /// <summary>
    /// iPhone-style privacy indicators: which apps are using the camera or microphone right now,
    /// read from Windows' capability access store (the same data behind the system privacy icon).
    /// </summary>
    public sealed class PrivacyService
    {
        public static PrivacyService Instance { get; } = new();
        public List<string> CameraApps { get; private set; } = new();
        public List<string> MicApps { get; private set; } = new();
        public bool CameraInUse => CameraApps.Count > 0;
        public bool MicInUse => MicApps.Count > 0;
        public event Action Changed;

        private const string Root = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";

        public void Start()
        {
            var t = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (s, e) => Poll(), Dispatcher.CurrentDispatcher);
            t.Start();
            Poll();
        }

        private void Poll()
        {
            if (!AppSettings.Current.Island.PrivacyDots)
            {
                if (CameraApps.Count + MicApps.Count > 0) { CameraApps = new(); MicApps = new(); Changed?.Invoke(); }
                return;
            }
            var cam = InUse("webcam");
            var mic = InUse("microphone");
            if (!cam.SequenceEqual(CameraApps) || !mic.SequenceEqual(MicApps))
            {
                CameraApps = cam; MicApps = mic;
                Changed?.Invoke();
            }
        }

        private static List<string> InUse(string capability)
        {
            var result = new List<string>();
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(Root + capability);
                if (k == null) return result;
                foreach (var name in k.GetSubKeyNames())
                {
                    if (name == "NonPackaged")
                    {
                        using var np = k.OpenSubKey(name);
                        if (np == null) continue;
                        foreach (var app in np.GetSubKeyNames())
                            using (var ak = np.OpenSubKey(app))
                                if (Active(ak)) result.Add(Pretty(app.Replace('#', '\\')));
                    }
                    else
                    {
                        using var ak = k.OpenSubKey(name);
                        if (Active(ak)) result.Add(PrettyPackage(name));
                    }
                }
            }
            catch { }
            return result.Distinct().OrderBy(x => x).ToList();
        }

        private static bool Active(RegistryKey k)
        {
            if (k == null) return false;
            long start = k.GetValue("LastUsedTimeStart") is long s ? s : 0;
            long stop = k.GetValue("LastUsedTimeStop") is long e ? e : -1;
            return start > 0 && stop == 0;
        }

        private static string Pretty(string exe)
        {
            try
            {
                var vi = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe);
                if (!string.IsNullOrWhiteSpace(vi.FileDescription)) return vi.FileDescription.Trim();
            }
            catch { }
            return Path.GetFileNameWithoutExtension(exe);
        }

        private static string PrettyPackage(string pkg)
        {
            int us = pkg.IndexOf('_');
            if (us > 0) pkg = pkg[..us];
            int dot = pkg.LastIndexOf('.');
            return dot >= 0 ? pkg[(dot + 1)..] : pkg;
        }
    }
}
