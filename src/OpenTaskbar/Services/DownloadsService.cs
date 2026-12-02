using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using OpenTaskbar.Core;

namespace OpenTaskbar.Services
{
    /// <summary>
    /// Follows browser downloads in the Downloads folder (Chrome/Edge/Opera ".crdownload",
    /// Firefox ".part") to show live progress in the island and a banner when one completes.
    /// </summary>
    public sealed class DownloadsService
    {
        public static DownloadsService Instance { get; } = new();
        public string Folder { get; private set; }
        public bool Active => Current != null;
        public string Current { get; private set; }     // display name of the active download
        public long Bytes { get; private set; }
        public double Rate { get; private set; }         // bytes / s
        public int Count { get; private set; }
        public event Action Changed;
        public event Action<string> Completed;            // final file path

        private static readonly string[] PartialExt = { ".crdownload", ".part", ".partial", ".download", ".opdownload" };
        private readonly Dictionary<string, (long size, DateTime t)> _seen = new(StringComparer.OrdinalIgnoreCase);

        [DllImport("shell32")] private static extern int SHGetKnownFolderPath(ref Guid id, int flags, IntPtr token, out IntPtr path);

        public static string DownloadsFolder()
        {
            try
            {
                var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
                if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var p) == 0)
                {
                    var s = Marshal.PtrToStringUni(p);
                    Marshal.FreeCoTaskMem(p);
                    return s;
                }
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        public void Start()
        {
            Folder = DownloadsFolder();
            var t = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (s, e) => Poll(), Dispatcher.CurrentDispatcher);
            t.Start();
        }

        private void Poll()
        {
            if (!AppSettings.Current.Island.DownloadsActivity || Folder == null || !Directory.Exists(Folder))
            {
                if (Active) { Current = null; Changed?.Invoke(); }
                return;
            }
            List<FileInfo> partials;
            try
            {
                partials = new DirectoryInfo(Folder).EnumerateFiles()
                    .Where(f => PartialExt.Contains(f.Extension, StringComparer.OrdinalIgnoreCase)).ToList();
            }
            catch { return; }

            var now = DateTime.Now;
            // finished: a partial file we were following has disappeared
            foreach (var gone in _seen.Keys.Where(k => partials.All(p => !p.FullName.Equals(k, StringComparison.OrdinalIgnoreCase))).ToList())
            {
                _seen.Remove(gone);
                var final = FindFinal(gone);
                if (final != null) Completed?.Invoke(final);
            }

            if (partials.Count == 0)
            {
                if (Active) { Current = null; Rate = 0; Changed?.Invoke(); }
                return;
            }
            var main = partials.OrderByDescending(p => p.LastWriteTime).First();
            long size = main.Length;
            double rate = 0;
            if (_seen.TryGetValue(main.FullName, out var prev))
            {
                double secs = (now - prev.t).TotalSeconds;
                if (secs > 0.2) rate = Math.Max(0, (size - prev.size) / secs);
            }
            foreach (var p in partials) _seen[p.FullName] = (p.Length, now);
            Current = DisplayName(main.Name);
            Bytes = size;
            Rate = Rate <= 0 ? rate : Rate * 0.6 + rate * 0.4;
            Count = partials.Count;
            Changed?.Invoke();
        }

        private static string DisplayName(string partial)
        {
            var n = Path.GetFileNameWithoutExtension(partial);
            return n.StartsWith("Unconfirmed", StringComparison.OrdinalIgnoreCase) ? "…" : n;
        }

        private string FindFinal(string partial)
        {
            try
            {
                var expected = Path.Combine(Folder, Path.GetFileNameWithoutExtension(partial));
                if (File.Exists(expected)) return expected;
                // only a browser's temporary "Unconfirmed 1234" name is renamed to something else; any other
                // vanished partial file was a cancelled download — no "complete" banner for it
                if (!Path.GetFileName(partial).StartsWith("Unconfirmed", StringComparison.OrdinalIgnoreCase)) return null;
                return new DirectoryInfo(Folder).EnumerateFiles()
                    .Where(f => !PartialExt.Contains(f.Extension, StringComparer.OrdinalIgnoreCase) && DateTime.Now - f.LastWriteTime < TimeSpan.FromSeconds(15))
                    .OrderByDescending(f => f.LastWriteTime).FirstOrDefault()?.FullName;
            }
            catch { return null; }
        }
    }

    /// <summary>Focus / Pomodoro countdown shown as a live activity.</summary>
    public sealed class FocusTimer
    {
        public static FocusTimer Instance { get; } = new();
        public bool Running { get; private set; }
        public TimeSpan Total { get; private set; }
        public DateTime EndsAt { get; private set; }
        public TimeSpan Remaining => Running ? (EndsAt > DateTime.Now ? EndsAt - DateTime.Now : TimeSpan.Zero) : TimeSpan.Zero;
        public double Fraction => Running && Total.TotalSeconds > 0 ? Remaining.TotalSeconds / Total.TotalSeconds : 0;
        public event Action Changed;
        public event Action Finished;
        private DispatcherTimer _t;

        [DllImport("user32")] private static extern bool MessageBeep(uint type);

        public void Start(int minutes)
        {
            Total = TimeSpan.FromMinutes(minutes);
            EndsAt = DateTime.Now + Total;
            Running = true;
            _t ??= new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (s, e) => Tick(), Dispatcher.CurrentDispatcher);
            _t.Start();
            Changed?.Invoke();
        }

        public void Stop()
        {
            Running = false;
            _t?.Stop();
            Changed?.Invoke();
        }

        private void Tick()
        {
            if (!Running) return;
            if (DateTime.Now >= EndsAt)
            {
                Stop();
                MessageBeep(0x40 /*MB_ICONASTERISK*/);
                Finished?.Invoke();
            }
            else Changed?.Invoke();
        }
    }
}
