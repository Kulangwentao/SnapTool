using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace SnapTool
{
    /// <summary>
    /// Ctrl + 右键 弹出的功能选择面板。目前只有第一个按钮（截图）可用，
    /// 其余三个为占位，后续版本接入。
    /// </summary>
    internal sealed class FunctionMenuWindow : Window
    {
        private static FunctionMenuWindow _current;

        private readonly Action _onScreenshot;
        private readonly Action _onOcr;
        private DateTime _shownAt = DateTime.UtcNow;
        private bool _closing;

        /// <summary>当前打开的面板，没有则为 null。</summary>
        public static FunctionMenuWindow Current { get { return _current; } }

        public static void ShowAtCursor(Action onScreenshot, Action onOcr)
        {
            if (_current != null)
            {
                FunctionMenuWindow old = _current;
                _current = null;
                try { old.Close(); } catch { }
            }
            var w = new FunctionMenuWindow(onScreenshot, onOcr);
            _current = w;
            w.Show();
        }

        /// <summary>刚弹出的一瞬间不要被自己的鼠标事件关掉。</summary>
        public bool IsFresh { get { return (DateTime.UtcNow - _shownAt).TotalMilliseconds < 260; } }

        /// <summary>面板的物理屏幕矩形。</summary>
        public bool ContainsScreenPoint(int x, int y)
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            Native.RECT r;
            if (handle == IntPtr.Zero || !Native.GetWindowRect(handle, out r)) return false;
            return x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;
        }

        /// <summary>点击外部 / 按 Esc 时关闭。</summary>
        public void Dismiss()
        {
            SafeClose();
        }

        /// <summary>只关一次，避免"关闭中又被触发关闭"导致异常。</summary>
        private void SafeClose()
        {
            if (_closing) return;
            _closing = true;
            try { Close(); } catch { }
        }

        private FunctionMenuWindow(Action onScreenshot, Action onOcr)
        {
            _onScreenshot = onScreenshot;
            _onOcr = onOcr;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;
            FontFamily = new FontFamily("Microsoft YaHei UI");
            Opacity = 0; // 定位完成后再显示，避免在 (0,0) 闪一下

            var tiles = new UniformGrid { Rows = 2, Columns = 2, Margin = new Thickness(4) };
            tiles.Children.Add(CreateTile("截图", "Ctrl + 右键", ToolIcons.Crop, true, OnScreenshotClick));
            tiles.Children.Add(CreateTile("OCR", "框选识别文字", ToolIcons.Text, true, OnOcrClick));
            tiles.Children.Add(CreateTile("功能三", "待开发", ToolIcons.Plus, false, null));
            tiles.Children.Add(CreateTile("功能四", "待开发", ToolIcons.Plus, false, null));

            var box = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(Color.FromArgb(0xF5, 0x1E, 0x1E, 0x22)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Child = tiles,
                Effect = new DropShadowEffect
                {
                    BlurRadius = 18,
                    ShadowDepth = 3,
                    Direction = 270,
                    Opacity = 0.55,
                    Color = Colors.Black
                }
            };

            var root = new Grid { Margin = new Thickness(14) };
            root.Children.Add(box);
            Content = root;

            Loaded += OnLoadedHandler;
            Deactivated += (s, e) => SafeClose();
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Escape) SafeClose();
            };
        }

        private void OnLoadedHandler(object sender, RoutedEventArgs e)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(ApplyPositionAndShow));
        }

        private void ApplyPositionAndShow()
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;

            /// <summary>不夺取前台焦点：面板只吃鼠标，关闭由全局钩子负责。</summary>
            int ex = Native.GetWindowLong(handle, Native.GWL_EXSTYLE);
            Native.SetWindowLong(handle, Native.GWL_EXSTYLE, ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);

            double scale = Native.GetDpiForWindow(handle) / 96.0;
            if (scale <= 0) scale = 1.0;
            int w = (int)Math.Ceiling(ActualWidth * scale);
            int h = (int)Math.Ceiling(ActualHeight * scale);

            var cursor = Native.CursorPos();
            var work = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(cursor.X, cursor.Y)).WorkingArea;

            int x = cursor.X + 6;
            int y = cursor.Y + 6;
            if (x + w > work.Right) x = cursor.X - w - 6;
            if (y + h > work.Bottom) y = cursor.Y - h - 6;
            if (x < work.Left) x = work.Left;
            if (y < work.Top) y = work.Top;

            Native.SetWindowPos(handle, Native.HWND_TOPMOST, x, y, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            Opacity = 1;
        }

        private void OnScreenshotClick()
        {
            SafeClose();
            var cb = _onScreenshot;
            if (cb != null) cb();
        }

        private void OnOcrClick()
        {
            SafeClose();
            var cb = _onOcr;
            if (cb != null) cb();
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            if (ReferenceEquals(_current, this)) _current = null;
            MemoryTrim.Schedule();
        }

        private Border CreateTile(string title, string subtitle, Geometry icon, bool enabled, Action onClick)
        {
            var iconPath = new Path
            {
                Data = icon,
                Stroke = new SolidColorBrush(enabled ? Color.FromRgb(0x7A, 0xC8, 0xFF) : Color.FromRgb(0x88, 0x88, 0x90)),
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = Brushes.Transparent,
                Width = 22,
                Height = 22,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            var text = new TextBlock
            {
                Text = title,
                Foreground = new SolidColorBrush(enabled ? Color.FromRgb(0xF2, 0xF2, 0xF4) : Color.FromRgb(0x99, 0x99, 0xA0)),
                FontSize = 12.5,
                Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            };

            var hint = new TextBlock
            {
                Text = subtitle,
                Foreground = new SolidColorBrush(Color.FromRgb(0x77, 0x77, 0x80)),
                FontSize = 10,
                Margin = new Thickness(0, 2, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            };

            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(iconPath);
            stack.Children.Add(text);
            stack.Children.Add(hint);

            var tile = new Border
            {
                Width = 92,
                Height = 74,
                Margin = new Thickness(3),
                CornerRadius = new CornerRadius(8),
                Background = Brushes.Transparent,
                Child = stack,
                Cursor = enabled ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow,
                Opacity = enabled ? 1.0 : 0.55
            };

            if (enabled)
            {
                tile.MouseEnter += (s, e) => tile.Background = new SolidColorBrush(Color.FromArgb(0x28, 0x7A, 0xC8, 0xFF));
                tile.MouseLeave += (s, e) => tile.Background = Brushes.Transparent;
                tile.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    if (onClick != null) onClick();
                };
            }
            else
            {
                tile.ToolTip = "该功能尚未实现";
            }

            return tile;
        }
    }

    /// <summary>菜单里用到的少量矢量图标（24×24 坐标系）。</summary>
    internal static class ToolIcons
    {
        public static Geometry Crop
        {
            get
            {
                var g = new GeometryGroup();
                // 取景框的四个角
                g.Children.Add(new PathGeometry(new[]
                {
                    MakeFigure(new[] { new Point(2, 7), new Point(2, 2), new Point(7, 2) })
                }));
                g.Children.Add(new PathGeometry(new[]
                {
                    MakeFigure(new[] { new Point(17, 2), new Point(22, 2), new Point(22, 7) })
                }));
                g.Children.Add(new PathGeometry(new[]
                {
                    MakeFigure(new[] { new Point(22, 17), new Point(22, 22), new Point(17, 22) })
                }));
                g.Children.Add(new PathGeometry(new[]
                {
                    MakeFigure(new[] { new Point(7, 22), new Point(2, 22), new Point(2, 17) })
                }));
                return g;
            }
        }

        public static Geometry Plus
        {
            get
            {
                var g = new GeometryGroup();
                g.Children.Add(new PathGeometry(new[] { MakeFigure(new[] { new Point(12, 6), new Point(12, 18) }) }));
                g.Children.Add(new PathGeometry(new[] { MakeFigure(new[] { new Point(6, 12), new Point(18, 12) }) }));
                return g;
            }
        }

        /// <summary>OCR 用的"文字"图标：一个大写 T 加两条横线。</summary>
        public static Geometry Text
        {
            get
            {
                var g = new GeometryGroup();
                g.Children.Add(new PathGeometry(new[]
                {
                    MakeFigure(new[] { new Point(4, 5), new Point(20, 5) })
                }));
                g.Children.Add(new PathGeometry(new[]
                {
                    MakeFigure(new[] { new Point(12, 5), new Point(12, 19) })
                }));
                g.Children.Add(new PathGeometry(new[]
                {
                    MakeFigure(new[] { new Point(4, 19), new Point(13, 19) })
                }));
                g.Children.Add(new PathGeometry(new[]
                {
                    MakeFigure(new[] { new Point(15, 13), new Point(21, 13) })
                }));
                g.Children.Add(new PathGeometry(new[]
                {
                    MakeFigure(new[] { new Point(15, 17), new Point(21, 17) })
                }));
                return g;
            }
        }

        private static PathFigure MakeFigure(Point[] pts)
        {
            var fig = new PathFigure { StartPoint = pts[0], IsClosed = false, IsFilled = false };
            for (int i = 1; i < pts.Length; i++)
                fig.Segments.Add(new LineSegment(pts[i], true));
            return fig;
        }
    }
}