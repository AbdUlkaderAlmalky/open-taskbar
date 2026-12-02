using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenTaskbar.Interop
{
    internal static class ShellHelper
    {
        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm); }

        [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }

        [DllImport("shell32", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object item);

        [DllImport("gdi32")] private static extern bool DeleteObject(IntPtr h);

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr fd, int flags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short hotkey);
            void SetHotkey(short hotkey);
            void GetShowCmd(out int cmd);
            void SetShowCmd(int cmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int cch, out int icon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int icon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, int reserved);
            void Resolve(IntPtr hwnd, int flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPersistFile
        {
            void GetClassID(out Guid id);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string file, int mode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string file, bool remember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
            void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class ShellLink { }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            void GetCount(out uint c);
            void GetAt(uint i, out PROPERTYKEY key);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
            void SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
            void Commit();
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)] private struct PROPERTYKEY { public Guid fmtid; public uint pid; }
        [StructLayout(LayoutKind.Explicit)] private struct PROPVARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr p; [FieldOffset(16)] public IntPtr p2; }

        [DllImport("shell32")] private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object store);
        [DllImport("ole32")] private static extern int PropVariantClear(ref PROPVARIANT pv);

        private static readonly ConcurrentDictionary<string, ImageSource> IconCache = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>High-resolution icon for a file, shortcut, folder or "shell:AppsFolder\AUMID".</summary>
        public static ImageSource GetIcon(string path, int px = 128)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string key = path + "|" + px;
            if (IconCache.TryGetValue(key, out var cached)) return cached;
            ImageSource img = null;
            // shortcut pointing at a custom .ico that no longer exists → Explorer shows a blank page; use the target instead
            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && BrokenIconTarget(path) is string target)
            {
                img = GetIcon(target, px);
                if (img != null) IconCache[key] = img;
                return img;
            }
            // Programs: read the icon resource directly — Explorer draws low-res icons inside a frame at large sizes.
            if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                img = ExtractRawIcon(path, px);
                if (img != null) { IconCache[key] = img; return img; }
            }
            try
            {
                Guid iid = typeof(IShellItemImageFactory).GUID;
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out object o) == 0 && o is IShellItemImageFactory f)
                {
                    // SIIGBF_ICONONLY(4) | SIIGBF_BIGGERSIZEOK(1)
                    if (f.GetImage(new SIZE { cx = px, cy = px }, 0x4 | 0x1, out IntPtr hbmp) == 0 && hbmp != IntPtr.Zero)
                    {
                        try { img = HBitmapToSource(hbmp); }
                        finally { DeleteObject(hbmp); }
                    }
                    Marshal.ReleaseComObject(o);
                }
            }
            catch { }
            // Apps without large icons come back drawn inside Explorer's grey "jumbo" frame;
            // use the native small icon instead (scaled up cleanly by WPF).
            if (px > 48 && img is BitmapSource bs && IsJumboFramed(bs)) img = ExtractRawIcon(path, px) ?? img;
            if (img != null) IconCache[key] = img;
            return img;
        }

        private static string BrokenIconTarget(string lnk)
        {
            try
            {
                var link = (IShellLinkW)new ShellLink();
                ((IPersistFile)link).Load(lnk, 0);
                var icon = new StringBuilder(1024);
                link.GetIconLocation(icon, icon.Capacity, out _);
                var target = new StringBuilder(1024);
                link.GetPath(target, target.Capacity, IntPtr.Zero, 0);
                Marshal.ReleaseComObject(link);
                string ic = Environment.ExpandEnvironmentVariables(icon.ToString());
                return ic.Length > 0 && !File.Exists(ic) && File.Exists(target.ToString()) ? target.ToString() : null;
            }
            catch { return null; }
        }

        [DllImport("user32", CharSet = CharSet.Unicode)]
        private static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, uint[] ids, uint n, uint flags);

        /// <summary>Reads the best icon resource straight from the file (no Explorer frame), scaled to px.</summary>
        private static ImageSource ExtractRawIcon(string path, int px)
        {
            try
            {
                string file = path; int index = 0;
                if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    var link = (IShellLinkW)new ShellLink();
                    ((IPersistFile)link).Load(path, 0);
                    var sb = new StringBuilder(1024);
                    link.GetIconLocation(sb, sb.Capacity, out index);
                    file = Environment.ExpandEnvironmentVariables(sb.ToString());
                    if (string.IsNullOrEmpty(file) || !File.Exists(file))
                    {
                        sb.Clear();
                        link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                        file = sb.ToString(); index = 0;
                    }
                    Marshal.ReleaseComObject(link);
                }
                if (string.IsNullOrEmpty(file) || !File.Exists(file)) return null;
                var icons = new IntPtr[1]; var ids = new uint[1];
                if (PrivateExtractIcons(file, index, px, px, icons, ids, 1, 0) == 0 || icons[0] == IntPtr.Zero) return null;
                try
                {
                    var src = Imaging.CreateBitmapSourceFromHIcon(icons[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    src.Freeze();
                    return src;
                }
                finally { Native.DestroyIcon(icons[0]); }
            }
            catch { return null; }
        }

        private static bool IsJumboFramed(BitmapSource b)
        {
            try
            {
                int w = b.PixelWidth, h = b.PixelHeight;
                if (w < 64) return false;
                var px = new byte[w * h * 4];
                new FormatConvertedBitmap(b, PixelFormats.Pbgra32, null, 0).CopyPixels(px, w * 4, 0);
                int minX = w, minY = h, maxX = -1, maxY = -1;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        if (px[(y * w + x) * 4 + 3] > 16) { minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y); }
                if (maxX < 0 || maxX - minX < w / 3) return false;
                bool EdgeOpaqueGrey(int x0, int y0, int dx, int dy, int n)
                {
                    int ok = 0;
                    for (int i = 0; i < n; i++)
                    {
                        int o = ((y0 + dy * i) * w + x0 + dx * i) * 4;
                        byte bl = px[o], g = px[o + 1], r = px[o + 2], a = px[o + 3];
                        int sat = Math.Max(r, Math.Max(g, bl)) - Math.Min(r, Math.Min(g, bl));
                        if (a > 200 && sat < 24) ok++;
                    }
                    return ok >= n * 0.97;
                }
                int bw = maxX - minX + 1, bh = maxY - minY + 1;
                return EdgeOpaqueGrey(minX, minY, 1, 0, bw) && EdgeOpaqueGrey(minX, maxY, 1, 0, bw) &&
                       EdgeOpaqueGrey(minX, minY, 0, 1, bh) && EdgeOpaqueGrey(maxX, minY, 0, 1, bh);
            }
            catch { return false; }
        }

        [StructLayout(LayoutKind.Sequential)] private struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }
        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER { public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount; public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant; }
        [StructLayout(LayoutKind.Sequential)]
        private struct DIBSECTION { public BITMAP dsBm; public BITMAPINFOHEADER dsBmih; public uint bf0, bf1, bf2; public IntPtr dshSection; public uint dsOffset; }
        [DllImport("gdi32")] private static extern int GetObject(IntPtr h, int size, ref DIBSECTION ds);

        /// <summary>Converts a 32bpp shell DIB section (premultiplied alpha) to a frozen WPF bitmap.</summary>
        private static BitmapSource HBitmapToSource(IntPtr hbmp)
        {
            var ds = new DIBSECTION();
            if (GetObject(hbmp, Marshal.SizeOf<DIBSECTION>(), ref ds) == 0 || ds.dsBm.bmBits == IntPtr.Zero || ds.dsBm.bmBitsPixel != 32)
            {
                var fallback = Imaging.CreateBitmapSourceFromHBitmap(hbmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                fallback.Freeze();
                return fallback;
            }
            int w = ds.dsBm.bmWidth, h = Math.Abs(ds.dsBm.bmHeight), stride = ds.dsBm.bmWidthBytes;
            bool bottomUp = ds.dsBmih.biHeight > 0;
            var buf = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                int srcRow = bottomUp ? h - 1 - y : y;
                Marshal.Copy(ds.dsBm.bmBits + srcRow * stride, buf, y * w * 4, w * 4);
            }
            bool anyAlpha = false;
            for (int i = 3; i < buf.Length; i += 4) if (buf[i] != 0) { anyAlpha = true; break; }
            if (!anyAlpha) for (int i = 3; i < buf.Length; i += 4) buf[i] = 255;
            var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, buf, w * 4);
            src.Freeze();
            return src;
        }

        public static ImageSource GetWindowIcon(IntPtr hwnd)
        {
            try
            {
                Native.SendMessageTimeout(hwnd, Native.WM_GETICON, new IntPtr(1) /*ICON_BIG*/, IntPtr.Zero, 2, 100, out IntPtr h);
                if (h == IntPtr.Zero) Native.SendMessageTimeout(hwnd, Native.WM_GETICON, new IntPtr(2), IntPtr.Zero, 2, 100, out h);
                if (h == IntPtr.Zero) h = Native.GetClassLongPtr(hwnd, -14 /*GCLP_HICON*/);
                if (h == IntPtr.Zero) return null;
                var src = Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            catch { return null; }
        }

        public static (string target, string args) ResolveShortcut(string lnk)
        {
            try
            {
                var link = (IShellLinkW)new ShellLink();
                ((IPersistFile)link).Load(lnk, 0);
                var sb = new StringBuilder(1024);
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                var a = new StringBuilder(2048);
                link.GetArguments(a, a.Capacity);
                Marshal.ReleaseComObject(link);
                return (sb.ToString(), a.ToString());
            }
            catch { return (null, null); }
        }

        public static string GetAppUserModelId(IntPtr hwnd)
        {
            try
            {
                Guid iid = typeof(IPropertyStore).GUID;
                if (SHGetPropertyStoreForWindow(hwnd, ref iid, out object o) != 0) return null;
                var store = (IPropertyStore)o;
                var key = new PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
                string result = null;
                if (store.GetValue(ref key, out var pv) == 0)
                {
                    if (pv.vt == 31 /*VT_LPWSTR*/) result = Marshal.PtrToStringUni(pv.p);
                    PropVariantClear(ref pv);
                }
                Marshal.ReleaseComObject(store);
                return result;
            }
            catch { return null; }
        }

        public static string DisplayName(string path)
        {
            try
            {
                if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return path;
                if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return Path.GetFileNameWithoutExtension(path);
                var vi = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(vi.FileDescription)) return vi.FileDescription.Trim();
            }
            catch { }
            return Path.GetFileNameWithoutExtension(path);
        }
    }
}
