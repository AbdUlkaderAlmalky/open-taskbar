using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenTaskbar.Core;
using OpenTaskbar.Glass;
using OpenTaskbar.Interop;

namespace OpenTaskbar.Dock
{
    /// <summary>macOS-style Stack: a docked folder that springs open into a grid of its newest items.</summary>
    public sealed class StackPopup : GlassPopup
    {
        private const int Columns = 4, MaxItems = 12;
        private const double Cell = 92;
        private readonly List<(FrameworkElement el, TranslateTransform t, Spring s, int i)> _anim = new();
        public string Folder { get; private set; }

        public StackPopup()
        {
            Radius = 20;
            FrameClock.Tick += Animate;
        }

        public void Open(string folder, double anchorX, double anchorTop)
        {
            Folder = folder;
            Body.Children.Clear();
            _anim.Clear();
            var root = new StackPanel { Margin = new Thickness(14, 10, 14, 12) };
            var header = new DockPanel { Margin = new Thickness(4, 0, 4, 8) };
            var openAll = new Button { Content = L.Arabic ? "فتح في المستكشف" : "Open in Explorer", Style = (Style)Application.Current.FindResource("PillButton"), Padding = new Thickness(0), FontSize = 12 };
            openAll.Click += (s, e) => { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true }); BeginClose(); };
            DockPanel.SetDock(openAll, System.Windows.Controls.Dock.Right);
            header.Children.Add(openAll);
            header.Children.Add(new TextBlock { Text = DockItem.FriendlyName(folder), FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            root.Children.Add(header);

            var grid = new WrapPanel { Width = Columns * Cell };
            List<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(folder).EnumerateFileSystemInfos()
                    .Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                    .Where(f => !f.Extension.Equals(".crdownload", StringComparison.OrdinalIgnoreCase) && !f.Extension.Equals(".part", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.LastWriteTime).Take(MaxItems).ToList();
            }
            catch { entries = new(); }

            int i = 0;
            foreach (var e in entries)
            {
                var item = MakeItem(e.FullName, e.Name);
                var t = new TranslateTransform(0, 26);
                item.RenderTransform = t;
                item.Opacity = 0;
                grid.Children.Add(item);
                _anim.Add((item, t, new Spring(0).Configure(0.42, 0.74), i++));
            }
            if (entries.Count == 0)
                grid.Children.Add(new TextBlock { Text = L.Arabic ? "المجلد فارغ" : "Folder is empty", Opacity = 0.6, Margin = new Thickness(8, 20, 8, 20) });
            root.Children.Add(grid);
            Body.Children.Add(root);
            root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            ShowAbove(anchorX, anchorTop, root.DesiredSize.Width, root.DesiredSize.Height);
            _openedAt = Environment.TickCount64;
        }

        private long _openedAt;

        private void Animate(double dt)
        {
            if (!IsVisible || _anim.Count == 0) return;
            double since = (Environment.TickCount64 - _openedAt) / 1000.0;
            bool moving = false;
            foreach (var (el, t, s, i) in _anim)
            {
                // staggered fan-in, like macOS stacks
                if (since > 0.035 * i) s.Target = IsOpen ? 1 : 0;
                s.Step(dt);
                el.Opacity = Math.Clamp(s.Value, 0, 1);
                t.Y = (1 - s.Value) * 26;
                moving |= !s.IsResting;
            }
            if (moving) FrameClock.KeepAlive();
        }

        private FrameworkElement MakeItem(string path, string name)
        {
            var img = new Image { Source = ShellHelper.GetIcon(path, 96), Width = 52, Height = 52 };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var label = new TextBlock
            {
                Text = name, FontSize = 11.5, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 34, Margin = new Thickness(2, 4, 2, 0), LineHeight = 15, FlowDirection = Theme.DirOf(name)
            };
            var sp = new StackPanel { Children = { img, label } };
            var b = new Border { Width = Cell - 4, Height = 104, Margin = new Thickness(2), CornerRadius = new CornerRadius(10), Background = Brushes.Transparent, Child = sp, Cursor = Cursors.Hand, ToolTip = name, Padding = new Thickness(0, 6, 0, 0) };
            b.MouseEnter += (s, e) => b.Background = new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255));
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            Point down = default; bool pressed = false;
            b.MouseLeftButtonDown += (s, e) => { down = e.GetPosition(b); pressed = true; b.CaptureMouse(); };
            b.MouseMove += (s, e) =>
            {
                if (!pressed || e.LeftButton != MouseButtonState.Pressed) return;
                var p = e.GetPosition(b);
                if (Math.Abs(p.X - down.X) + Math.Abs(p.Y - down.Y) < 8) return;
                pressed = false;
                b.ReleaseMouseCapture();
                // drag the file out of the stack into any app or folder
                DragDrop.DoDragDrop(b, new DataObject(DataFormats.FileDrop, new[] { path }), DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
            };
            b.MouseLeftButtonUp += (s, e) =>
            {
                b.ReleaseMouseCapture();
                if (!pressed) return;
                pressed = false;
                var up = e.GetPosition(b);
                if (up.X < 0 || up.Y < 0 || up.X > b.ActualWidth || up.Y > b.ActualHeight) return;
                try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
                BeginClose();
            };
            return b;
        }
    }
}
