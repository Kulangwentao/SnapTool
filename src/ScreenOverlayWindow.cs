using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapTool
{
    /// <summary>
    /// 覆盖单个显示器的全屏遮罩窗口。每个显示器一层，避免多屏不同缩放比例导致的错位。
    /// </summary>
    internal sealed class ScreenOverlayWindow : Window
    {
        private readonly CaptureController _owner;
        private readonly CaptureController.MonitorEntry _monitor;
        private ScreenLayer _layer;

        public ScreenOverlayWindow(CaptureController owner, CaptureController.MonitorEntry monitor)
        {
            _owner = owner;
            _monitor = monitor;

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            AllowsTransparency = false;
            Background = Brushes.Black;
            Cursor = Cursors.Cross;
            Focusable = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            SnapsToDevicePixels = true;

            double s = monitor.Scale > 0 ? monitor.Scale : 1.0;
            Left = monitor.Rect.Left / s;
            Top = monitor.Rect.Top / s;
            Width = monitor.Rect.Width / s;
            Height = monitor.Rect.Height / s;
        }

        public void ShowOverlay()
        {
            _layer = new ScreenLayer(_owner, _monitor.Rect);
            RenderOptions.SetBitmapScalingMode(_layer, BitmapScalingMode.NearestNeighbor);
            RenderOptions.SetEdgeMode(_layer, EdgeMode.Aliased);
            Content = _layer;

            Show();

            var hwnd = new WindowInteropHelper(this).Handle;
            int ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, ex | Native.WS_EX_TOOLWINDOW);
            // 用物理像素做最终校正，保证正好盖住显示器
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST,
                _monitor.Rect.Left, _monitor.Rect.Top,
                _monitor.Rect.Width, _monitor.Rect.Height,
                Native.SWP_SHOWWINDOW);
        }

        public bool ContainsPoint(int x, int y)
        {
            return x >= _monitor.Rect.Left && x < _monitor.Rect.Right
                && y >= _monitor.Rect.Top && y < _monitor.Rect.Bottom;
        }

        public void InvalidateLayer()
        {
            if (_layer != null) _layer.InvalidateVisual();
        }

        /// <summary>自检用：显示器物理矩形。</summary>
        internal Native.RECT MonitorRectForTest { get { return _monitor.Rect; } }

        /// <summary>自检用：窗口实际物理矩形。</summary>
        internal Native.RECT GetWindowRectForTest()
        {
            Native.RECT r;
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.GetWindowRect(hwnd, out r);
            return r;
        }

        private static System.Windows.Point Phys()
        {
            var p = Native.CursorPos();
            return new System.Windows.Point(p.X, p.Y);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (_owner.IsSelecting) return;
            Focus();
            CaptureMouse();
            _owner.BeginSelection(Phys());
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _owner.UpdateSelection(Phys());
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!_owner.IsSelecting) return;
            ReleaseMouseCapture();
            _owner.UpdateSelection(Phys());
            _owner.EndSelection();
            e.Handled = true;
        }

        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseRightButtonDown(e);
            _owner.Cancel();
            e.Handled = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Key == Key.Escape)
            {
                _owner.Cancel();
                e.Handled = true;
            }
        }
    }

    /// <summary>
    /// 遮罩层绘制：整屏截图 + 压暗 + 选区镂空 + 边框 + 尺寸提示。
    /// </summary>
    internal sealed class ScreenLayer : FrameworkElement
    {
        private static readonly Brush DimBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x66, 0x00, 0x00, 0x00)));
        private static readonly Brush GuideBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush AccentBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x2F, 0xA8, 0xFF)));
        private static readonly Brush LabelBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xD8, 0x1C, 0x1C, 0x20)));

        private readonly CaptureController _owner;
        private readonly Native.RECT _rect;

        public ScreenLayer(CaptureController owner, Native.RECT rect)
        {
            _owner = owner;
            _rect = rect;
            IsHitTestVisible = false;
        }

        private static Brush Freeze(Brush b)
        {
            b.Freeze();
            return b;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double s = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double w = ActualWidth;
            double h = ActualHeight;
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, w, h));

            var frame = _owner.Frame;
            if (frame != null)
            {
                double ix = (_owner.VX - _rect.Left) / s;
                double iy = (_owner.VY - _rect.Top) / s;
                dc.DrawImage(frame, new Rect(ix, iy, _owner.VW / s, _owner.VH / s));
            }

            var sel = _owner.Selection;
            if (!sel.HasValue)
            {
                dc.DrawRectangle(DimBrush, null, new Rect(0, 0, w, h));

                double cx = (_owner.CursorPoint.X - _rect.Left) / s;
                double cy = (_owner.CursorPoint.Y - _rect.Top) / s;
                if (cx >= -2 && cx <= w + 2 && cy >= -2 && cy <= h + 2)
                {
                    var pen = new Pen(GuideBrush, 1);
                    dc.DrawLine(pen, new Point(cx, 0), new Point(cx, h));
                    dc.DrawLine(pen, new Point(0, cy), new Point(w, cy));
                }
                dc.DrawRectangle(null, new Pen(GuideBrush, 1), new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1)));
                return;
            }

            var r = new Rect(
                (sel.Value.X - _rect.Left) / s,
                (sel.Value.Y - _rect.Top) / s,
                sel.Value.Width / s,
                sel.Value.Height / s);

            // 选区之外压暗
            dc.DrawRectangle(DimBrush, null, new Rect(0, 0, w, Math.Max(0, r.Top)));
            dc.DrawRectangle(DimBrush, null, new Rect(0, r.Bottom, w, Math.Max(0, h - r.Bottom)));
            dc.DrawRectangle(DimBrush, null, new Rect(0, r.Top, Math.Max(0, r.Left), r.Height));
            dc.DrawRectangle(DimBrush, null, new Rect(r.Right, r.Top, Math.Max(0, w - r.Right), r.Height));

            dc.DrawRectangle(null, new Pen(Brushes.White, 2), r);
            dc.DrawRectangle(null, new Pen(AccentBrush, 1), r);

            // 四角控制点
            const double hs = 2.5;
            foreach (var c in new[] { r.TopLeft, r.TopRight, r.BottomLeft, r.BottomRight })
                dc.DrawRectangle(Brushes.White, null, new Rect(c.X - hs, c.Y - hs, hs * 2, hs * 2));

            // 尺寸标签
            string text = string.Format("{0} × {1}", (int)Math.Round(sel.Value.Width), (int)Math.Round(sel.Value.Height));
            var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"), 12.5, Brushes.White, dpi.PixelsPerDip);
            double bw = ft.Width + 14;
            double bh = ft.Height + 8;
            double bx = Math.Max(2, Math.Min(r.Left, w - bw - 2));
            double by = r.Top - bh - 6;
            if (by < 2) by = Math.Min(r.Top + 6, h - bh - 2);
            dc.DrawRoundedRectangle(LabelBrush, null, new Rect(bx, by, bw, bh), 3, 3);
            dc.DrawText(ft, new Point(bx + 7, by + 4));
        }
    }
}