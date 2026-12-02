using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenTaskbar.Core;
using OpenTaskbar.Glass;
using OpenTaskbar.Interop;

namespace OpenTaskbar.Dock
{
    /// <summary>Live thumbnails of an app's windows (DWM), shown above its dock icon on hover.</summary>
    public sealed class WindowPreview : GlassPopup
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct THUMBPROPS
        {
            public uint dwFlags; public Native.RECT rcDestination, rcSource;
            public byte opacity; public int fVisible, fSourceClientAreaOnly;
        }
        [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
        [DllImport("dwmapi")] private static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
        [DllImport("dwmapi")] private static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref THUMBPROPS p);
        [DllImport("dwmapi")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out SIZE size);

        private sealed class Cell { public AppWindow Window; public IntPtr Thumb; public FrameworkElement Slot; }
        private readonly List<Cell> _cells = new();
        private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(8) };
        public DockItem Item { get; private set; }

        private const double MaxW = 236, MaxH = 148, TitleH = 30;

        public WindowPreview()
        {
            FlowDirection = FlowDirection.LeftToRight;   // DWM thumbnail rects are in physical LTR space
            Radius = 16;
            Body.Children.Add(_row);
            ClosedFully += () => { Clear(); Item = null; };
        }

        public void Open(DockItem item, double anchorX, double anchorTop)
        {
            bool same = Item == item && IsOpen;
            Item = item;
            if (!same) Build(item);
            _row.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var ds = _row.DesiredSize;
            ShowAbove(anchorX, anchorTop, ds.Width + 16, ds.Height + 16);
            if (!same) Dispatcher.BeginInvoke(new Action(() => OnOpenAmount(Body.Opacity)), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void Build(DockItem item)
        {
            Clear();
            if (Hwnd == IntPtr.Zero) new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();
            // only as many cards as fit across the display under the cursor
            Native.GetCursorPos(out var cur);
            var mon = Native.GetMonitor(Native.MonitorFromPoint(cur, 2));
            double workDip = mon.rcWork.Width / Native.ScaleAt(cur.X, cur.Y);
            int fit = Math.Max(1, (int)((workDip - 40) / (MaxW + 20)));
            foreach (var w in item.Windows.Take(Math.Min(5, fit)))
            {
                var cell = new Cell { Window = w };
                double tw = MaxW, th = MaxH;
                bool minimized = Native.IsIconic(w.Handle);
                if (!minimized && DwmRegisterThumbnail(Hwnd, w.Handle, out cell.Thumb) == 0)
                {
                    DwmQueryThumbnailSourceSize(cell.Thumb, out var sz);
                    if (sz.cx > 0 && sz.cy > 0)
                    {
                        double k = Math.Min(MaxW / sz.cx, MaxH / sz.cy);
                        tw = Math.Max(120, sz.cx * k); th = Math.Max(70, sz.cy * k);
                    }
                }
                cell.Slot = new Border { Width = tw, Height = th, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromArgb(0x18, 255, 255, 255)) };
                if (cell.Thumb == IntPtr.Zero)
                    ((Border)cell.Slot).Child = new Image { Source = item.Icon ?? Theme.GenericAppIcon(), Width = 56, Height = 56, Opacity = 0.9 };

                var title = new TextBlock { Text = w.Title, Foreground = Brushes.White, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0), FlowDirection = Theme.DirOf(w.Title) };
                var close = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = Brushes.Transparent, Cursor = Cursors.Hand, Opacity = 0,
                    Child = new TextBlock { Text = "", FontFamily = Theme.Icons, FontSize = 10, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
                var head = new DockPanel { Height = TitleH, LastChildFill = true };
                var icon = new Image { Source = item.Icon, Width = 16, Height = 16 };
                DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
                DockPanel.SetDock(close, System.Windows.Controls.Dock.Right);
                head.Children.Add(icon); head.Children.Add(close); head.Children.Add(title);
                var stack = new StackPanel { Children = { head, cell.Slot } };
                var card = new Border { Padding = new Thickness(8, 2, 8, 8), Margin = new Thickness(2), CornerRadius = new CornerRadius(12), Background = Brushes.Transparent, Child = stack, Cursor = Cursors.Hand, MaxWidth = MaxW + 16 };
                card.MouseEnter += (s, e) => { card.Background = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)); close.Opacity = 1; };
                card.MouseLeave += (s, e) => { card.Background = Brushes.Transparent; close.Opacity = 0; };
                close.MouseEnter += (s, e) => close.Background = new SolidColorBrush(Color.FromRgb(0xE8, 0x3B, 0x30));
                close.MouseLeave += (s, e) => close.Background = Brushes.Transparent;
                var hwnd = w.Handle;
                close.MouseLeftButtonUp += (s, e) => { e.Handled = true; WindowTracker.Close(hwnd); BeginClose(); };
                card.MouseLeftButtonUp += (s, e) => { if (e.Handled) return; WindowTracker.Activate(hwnd); BeginClose(); };
                _row.Children.Add(card);
                _cells.Add(cell);
            }
        }

        protected override void OnOpenAmount(double v)
        {
            foreach (var c in _cells)
            {
                if (c.Thumb == IntPtr.Zero || !c.Slot.IsLoaded) continue;
                try
                {
                    var tl = c.Slot.TranslatePoint(new Point(0, 0), this);
                    var br = c.Slot.TranslatePoint(new Point(c.Slot.ActualWidth, c.Slot.ActualHeight), this);
                    var p = new THUMBPROPS
                    {
                        dwFlags = 0x1 | 0x4 | 0x8 | 0x10,
                        rcDestination = new Native.RECT { Left = (int)(tl.X * Dpi), Top = (int)(tl.Y * Dpi), Right = (int)(br.X * Dpi), Bottom = (int)(br.Y * Dpi) },
                        opacity = (byte)(255 * Math.Clamp(v, 0, 1)),
                        fVisible = v > 0.02 ? 1 : 0,
                        fSourceClientAreaOnly = 0
                    };
                    DwmUpdateThumbnailProperties(c.Thumb, ref p);
                }
                catch { }
            }
        }

        private void Clear()
        {
            foreach (var c in _cells) if (c.Thumb != IntPtr.Zero) DwmUnregisterThumbnail(c.Thumb);
            _cells.Clear();
            _row.Children.Clear();
        }

        protected override void OnClosed(EventArgs e)
        {
            Clear();
            base.OnClosed(e);
        }
    }
}
