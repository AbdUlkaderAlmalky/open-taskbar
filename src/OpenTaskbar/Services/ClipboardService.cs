using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTaskbar.Core;

namespace OpenTaskbar.Services
{
    public sealed class ClipEntry
    {
        public string Text;
        public BitmapSource Image;
        public string[] Files;
        public DateTime At = DateTime.Now;
        public bool Pinned;

        public string Key => Image != null ? "img:" + Image.GetHashCode() : Files != null ? "files:" + string.Join("|", Files) : "text:" + Text;
    }

    /// <summary>
    /// Clipboard history for the island: remembers what was copied (text, images, files) in memory only,
    /// skips content that password managers mark as private, and pastes an entry back into the app in front.
    /// </summary>
    public sealed class ClipboardService
    {
        public static ClipboardService Instance { get; } = new();
        public const int MaxItems = 30;
        private const int MaxImages = 8;

        public List<ClipEntry> Items { get; } = new();
        public event Action Changed;

        [DllImport("user32", SetLastError = true)] private static extern bool AddClipboardFormatListener(IntPtr h);
        [DllImport("user32")] private static extern uint GetClipboardSequenceNumber();

        private HwndSource _wnd;
        private DispatcherTimer _debounce;
        private uint _ownSequence;

        public void Start()
        {
            _wnd = new HwndSource(new HwndSourceParameters("OpenTaskbar.Clipboard") { Width = 0, Height = 0, WindowStyle = 0 });
            _wnd.AddHook(Hook);
            AddClipboardFormatListener(_wnd.Handle);
            // the source app may still hold the clipboard open right after the notification
            _debounce = new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Background, (s, e) => { _debounce.Stop(); Capture(); }, Dispatcher.CurrentDispatcher) { IsEnabled = false };
        }

        private IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x031D /*WM_CLIPBOARDUPDATE*/ && AppSettings.Current.ClipboardHistory) { _debounce.Stop(); _debounce.Start(); }
            return IntPtr.Zero;
        }

        private void Capture()
        {
            if (GetClipboardSequenceNumber() == _ownSequence) return;   // our own paste
            ClipEntry e = null;
            for (int attempt = 0; attempt < 3 && e == null; attempt++)
            {
                try { e = Read(); break; }
                catch (COMException) { System.Threading.Thread.Sleep(40); }   // clipboard busy
                catch { return; }
            }
            if (e == null) return;
            Add(e);
        }

        private static ClipEntry Read()
        {
            var data = Clipboard.GetDataObject();
            if (data == null || IsPrivate(data)) return null;
            if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                return new ClipEntry { Files = files };
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is BitmapSource img)
            {
                img.Freeze();
                return new ClipEntry { Image = img };
            }
            if (Clipboard.ContainsText())
            {
                var t = Clipboard.GetText();
                if (string.IsNullOrWhiteSpace(t)) return null;
                if (t.Length > 200_000) t = t[..200_000];
                return new ClipEntry { Text = t };
            }
            return null;
        }

        /// <summary>Password managers and some apps mark secrets so clipboard history leaves them out.</summary>
        private static bool IsPrivate(IDataObject d)
        {
            try
            {
                if (d.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing")) return true;
                if (d.GetDataPresent("Clipboard Viewer Ignore")) return true;
                foreach (var f in new[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
                    if (d.GetDataPresent(f) && d.GetData(f) is MemoryStream ms && ms.Length >= 4)
                    {
                        var b = ms.ToArray();
                        if (BitConverter.ToInt32(b, 0) == 0 && f == "CanIncludeInClipboardHistory") return true;
                    }
            }
            catch { }
            return false;
        }

        private void Add(ClipEntry e)
        {
            var same = Items.FirstOrDefault(x => x.Image == null && e.Image == null && x.Key == e.Key);
            if (same != null) { Items.Remove(same); e.Pinned = same.Pinned; }
            Items.Insert(0, e);
            // trim: images first (they are heavy), then the oldest unpinned entries
            foreach (var old in Items.Where(x => x.Image != null).Skip(MaxImages).ToList()) Items.Remove(old);
            while (Items.Count > MaxItems)
            {
                var victim = Items.LastOrDefault(x => !x.Pinned);
                if (victim == null) break;
                Items.Remove(victim);
            }
            Changed?.Invoke();
        }

        public void Remove(ClipEntry e) { Items.Remove(e); Changed?.Invoke(); }

        public void Clear() { Items.RemoveAll(x => !x.Pinned); Changed?.Invoke(); }

        public void TogglePin(ClipEntry e) { e.Pinned = !e.Pinned; Changed?.Invoke(); }

        /// <summary>Puts the entry back on the clipboard and pastes it into the window in front.</summary>
        public void Paste(ClipEntry e)
        {
            if (!Put(e)) return;
            Items.Remove(e); Items.Insert(0, e);
            Changed?.Invoke();
            // give the island a moment to collapse, then Ctrl+V into the app that still has the focus
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
            t.Tick += (s, a) => { t.Stop(); Interop.Native.SendKeys(0x11 /*Ctrl*/, 0x56 /*V*/); };
            t.Start();
        }

        /// <summary>Copies the entry to the clipboard without pasting.</summary>
        public bool Put(ClipEntry e)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    if (e.Files != null)
                    {
                        var sc = new StringCollection();
                        sc.AddRange(e.Files);
                        Clipboard.SetFileDropList(sc);
                    }
                    else if (e.Image != null) Clipboard.SetImage(e.Image);
                    else Clipboard.SetText(e.Text);
                    _ownSequence = GetClipboardSequenceNumber();
                    return true;
                }
                catch (COMException) { System.Threading.Thread.Sleep(40); }
                catch { return false; }
            }
            return false;
        }
    }
}
