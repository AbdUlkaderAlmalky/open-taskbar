using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenTaskbar.Core;

namespace OpenTaskbar.Dock
{
    public enum DockItemKind { Start, App, Separator, Settings, Clock, Stack, Trash }

    public sealed class DockItem
    {
        public DockItemKind Kind;
        public string Key;          // normalised identity (exe path / AUMID path)
        public string LaunchPath;   // what to start (lnk, exe, shell:AppsFolder\...)
        public string Args;
        public string Name;
        public ImageSource Icon;
        public bool Pinned;
        public List<AppWindow> Windows = new();
        public bool Running => Windows.Count > 0;
        public bool Removing;

        // animation state
        public readonly Spring Appear = Motion.Make(0, 0.9);
        public readonly Spring Scale = new Spring(1).Configure(0.16, 0.95);
        public readonly Spring Press = new Spring(1).Configure(0.18, 0.6);
        public readonly Spring DotOpacity = new Spring(0).Configure(0.3, 1);
        public double BounceStart = -1;
        public int BounceTimes;
        public double BounceHeightFactor = 0.5;
        public double DragOffset;

        // layout output (DIPs)
        public double X, Width, Size;

        // visuals
        public FrameworkElement View;
        public Image Image;
        public Ellipse Dot;
        public TextBlock ClockTime, ClockDate;
        public IconOverlay Overlay;
        public TrashIcon TrashView;

        public static string Normalize(string path) => string.IsNullOrEmpty(path) ? "" : path.Trim().ToLowerInvariant();

        public void StartBounce(int times, double height)
        {
            BounceStart = Environment.TickCount64 / 1000.0;
            BounceTimes = times;
            BounceHeightFactor = height;
            FrameClock.Wake();
        }

        /// <summary>Current vertical bounce in multiples of icon size.</summary>
        public double BounceValue(out bool active)
        {
            active = false;
            if (BounceStart < 0) return 0;
            const double period = 0.62;
            double t = Environment.TickCount64 / 1000.0 - BounceStart;
            if (t >= period * BounceTimes) { BounceStart = -1; return 0; }
            active = true;
            double phase = (t % period) / period;
            // ease-out up, ease-in down (ballistic feel)
            double h = Math.Sin(phase * Math.PI);
            h = Math.Pow(h, 0.85);
            int n = (int)(t / period);
            return h * BounceHeightFactor * Math.Pow(0.82, n);
        }

        /// <summary>Stops bouncing once the current hop lands (called when the app shows a window).</summary>
        public void LandBounce()
        {
            if (BounceStart < 0) return;
            const double period = 0.62;
            double t = Environment.TickCount64 / 1000.0 - BounceStart;
            BounceTimes = Math.Min(BounceTimes, (int)(t / period) + 1);
        }

        public static string FriendlyName(string path)
        {
            if (path.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
            {
                var aumid = path.Substring(17);
                int bang = aumid.IndexOf('!');
                var pkg = bang > 0 ? aumid[..bang] : aumid;
                int us = pkg.IndexOf('_');
                if (us > 0) pkg = pkg[..us];
                int dot = pkg.LastIndexOf('.');
                var n = dot >= 0 ? pkg[(dot + 1)..] : pkg;
                return n.Replace("Windows", "").Trim() is { Length: > 0 } s ? s : n;
            }
            if (Directory.Exists(path))
            {
                // localized shell name ("Downloads" → "التنزيلات")
                var info = new Interop.Native.SHFILEINFO();
                if (Interop.Native.SHGetFileInfo(path, 0, ref info, (uint)System.Runtime.InteropServices.Marshal.SizeOf(info), 0x200 /*SHGFI_DISPLAYNAME*/) != IntPtr.Zero
                    && !string.IsNullOrEmpty(info.szDisplayName)) return info.szDisplayName;
                return System.IO.Path.GetFileName(path.TrimEnd('\\'));
            }
            return Interop.ShellHelper.DisplayName(path);
        }

        public static string FileNameOf(string path)
        {
            try { return System.IO.Path.GetFileName(path); } catch { return path; }
        }
    }
}
