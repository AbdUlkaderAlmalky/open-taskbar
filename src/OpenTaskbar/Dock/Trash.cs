using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace OpenTaskbar.Dock
{
    /// <summary>The Recycle Bin behind the dock's Trash: query, open, recycle dropped files, empty.</summary>
    public static class RecycleBin
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd; public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
            public ushort fFlags; public int fAnyOperationsAborted; public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
        }

        [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBin(string root, ref SHQUERYRBINFO info);
        [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
        [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(IntPtr hwnd, string root, uint flags);

        public static long Count
        {
            get
            {
                var i = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
                return SHQueryRecycleBin(null, ref i) == 0 ? i.i64NumItems : 0;
            }
        }

        public static void Open()
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true }); } catch { }
        }

        /// <summary>
        /// Moves files to the Recycle Bin (recoverable). No "are you sure" (like dropping on the macOS
        /// Trash), but Windows still warns when something is too big to recycle and would be destroyed.
        /// </summary>
        public static bool Recycle(string[] paths)
        {
            var list = paths?.Where(p => !string.IsNullOrWhiteSpace(p) && (System.IO.File.Exists(p) || System.IO.Directory.Exists(p))).ToList();
            if (list == null || list.Count == 0) return false;
            const ushort FOF_ALLOWUNDO = 0x40, FOF_NOCONFIRMATION = 0x10, FOF_WANTNUKEWARNING = 0x4000;
            var op = new SHFILEOPSTRUCT
            {
                wFunc = 3 /*FO_DELETE*/,
                pFrom = string.Join("\0", list) + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING
            };
            return SHFileOperation(ref op) == 0 && op.fAnyOperationsAborted == 0;
        }

        /// <summary>Empties the Recycle Bin — Windows asks for confirmation first (it can't be undone).</summary>
        public static void Empty(IntPtr owner) => SHEmptyRecycleBin(owner, null, 0);
    }

    /// <summary>macOS-style Trash icon: a frosted bin with vertical grooves, holding papers when not empty.</summary>
    public sealed class TrashIcon : FrameworkElement
    {
        private bool _full, _highlight;
        public bool Full { get => _full; set { if (_full == value) return; _full = value; InvalidateVisual(); } }
        /// <summary>Files are being dragged over it.</summary>
        public bool Highlight { get => _highlight; set { if (_highlight == value) return; _highlight = value; InvalidateVisual(); } }

        private static readonly Geometry Body = Geometry.Parse("M 21,25 L 79,25 L 73,89 Q 72.4,95 66,95 L 34,95 Q 27.6,95 27,89 Z");
        private static readonly Geometry Paper1 = Geometry.Parse("M 28,27 L 33,9 L 50,13 L 47,27 Z");
        private static readonly Geometry Paper2 = Geometry.Parse("M 44,27 L 55,5 L 71,12 L 66,27 Z");
        private static readonly Geometry Paper3 = Geometry.Parse("M 36,27 C 38,17 46,15 52,18 C 56,20 58,24 57,27 Z");

        public TrashIcon() { FlowDirection = FlowDirection.LeftToRight; }

        protected override void OnRender(DrawingContext dc)
        {
            double s = Math.Min(ActualWidth, ActualHeight);
            if (s <= 0) return;
            dc.PushTransform(new TranslateTransform((ActualWidth - s) / 2, (ActualHeight - s) / 2));
            dc.PushTransform(new ScaleTransform(s / 100, s / 100));

            if (_full)
            {
                var paper = new LinearGradientBrush(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xE4, 0xE6, 0xEC), 90);
                var edge = new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0x8A, 0x8E, 0x98)), 0.9);
                dc.DrawGeometry(paper, edge, Paper1);
                dc.DrawGeometry(paper, edge, Paper2);
                dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0xF4, 0xF5, 0xF8)), edge, Paper3);
            }

            // frosted body
            byte a = (byte)(_highlight ? 250 : 236);
            var bodyFill = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(a, 0xEE, 0xEF, 0xF3), 0),
                    new GradientStop(Color.FromArgb(a, 0xD6, 0xD8, 0xDF), 0.55),
                    new GradientStop(Color.FromArgb(a, 0xB9, 0xBC, 0xC6), 1)
                }, 90);
            dc.DrawGeometry(bodyFill, new Pen(new SolidColorBrush(Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF)), 1.1), Body);
            // shade just under the rim
            dc.PushClip(Body);
            dc.DrawRectangle(new LinearGradientBrush(Color.FromArgb(0x50, 0x50, 0x55, 0x60), Color.FromArgb(0, 0x50, 0x55, 0x60), 90), null, new Rect(0, 25, 100, 12));
            dc.Pop();
            // vertical grooves of the mesh
            var groove = new Pen(new SolidColorBrush(Color.FromArgb(0x7A, 0x6E, 0x72, 0x80)), 2.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            var shine = new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF)), 1.0) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            for (int i = 0; i < 6; i++)
            {
                double xt = 29 + i * 8.4, xb = 33.5 + i * 6.6;
                dc.DrawLine(groove, new Point(xt, 33), new Point(xb, 87));
                dc.DrawLine(shine, new Point(xt + 2.2, 33), new Point(xb + 2.0, 87));
            }
            // rim
            var rim = new Rect(17, 18, 66, 9.5);
            dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(0xFA, 0xFA, 0xFC), Color.FromRgb(0xC9, 0xCC, 0xD4), 90),
                new Pen(new SolidColorBrush(Color.FromArgb(0x70, 0x6E, 0x72, 0x80)), 0.8), rim, 4.5, 4.5);
            if (_highlight)
                dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0x0A, 0x84, 0xFF)), 2.2), new Rect(12, 2, 76, 96), 18, 18);
            dc.Pop(); dc.Pop();
        }
    }
}
