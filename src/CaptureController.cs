using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapTool
{
    /// <summary>
    /// 一次截图会话：抓取整个虚拟桌面 → 每个显示器铺一层遮罩窗口 → 框选 → 裁剪出结果。
    /// 坐标一律使用「虚拟桌面物理像素」，避免多显示器 / 高 DPI 下的换算误差。
    /// </summary>
    internal sealed class CaptureController
    {
        internal sealed class MonitorEntry
        {
            public IntPtr Handle;
            public Native.RECT Rect;
            public double Scale = 1.0;
        }

        private readonly List<MonitorEntry> _monitors = new List<MonitorEntry>();
        private readonly List<ScreenOverlayWindow> _overlays = new List<ScreenOverlayWindow>();
        private Bitmap _bitmap;
        private bool _closed;

        /// <summary>虚拟桌面左上角（物理像素）</summary>
        public int VX { get; private set; }
        public int VY { get; private set; }
        public int VW { get; private set; }
        public int VH { get; private set; }

        /// <summary>整屏截图（冻结的 BitmapSource）。</summary>
        public BitmapSource Frame { get; private set; }

        public bool IsSelecting { get; private set; }
        public System.Windows.Point StartPoint { get; private set; }
        public System.Windows.Point CurrentPoint { get; private set; }
        public System.Windows.Point CursorPoint { get; set; }

        /// <summary>截图完成，参数为裁剪后的图片，以及选区在屏幕上的物理矩形。</summary>
        public event Action<BitmapSource, System.Windows.Rect> Finished;
        /// <summary>用户取消（右键 / Esc / 选区过小）。</summary>
        public event Action Cancelled;

        public IList<MonitorEntry> Monitors { get { return _monitors; } }

        /// <summary>自检用：遮罩窗口列表。</summary>
        internal IList<ScreenOverlayWindow> OverlaysForTest { get { return _overlays; } }

        /// <summary>枚举所有显示器（不自建会话，供自检使用）。</summary>
        public static List<MonitorEntry> EnumerateMonitors()
        {
            var list = new List<MonitorEntry>();
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref Native.RECT rect, IntPtr data) =>
            {
                list.Add(new MonitorEntry { Handle = hMon, Rect = rect, Scale = Native.GetMonitorScale(hMon) });
                return true;
            }, IntPtr.Zero);
            return list;
        }

        public void Begin()
        {
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, OnMonitor, IntPtr.Zero);
            if (_monitors.Count == 0) throw new InvalidOperationException("未检测到显示器");

            VX = _monitors.Min(m => m.Rect.Left);
            VY = _monitors.Min(m => m.Rect.Top);
            VW = _monitors.Max(m => m.Rect.Right) - VX;
            VH = _monitors.Max(m => m.Rect.Bottom) - VY;

            _bitmap = new Bitmap(VW, VH, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(_bitmap))
            {
                g.CopyFromScreen(VX, VY, 0, 0, new System.Drawing.Size(VW, VH), CopyPixelOperation.SourceCopy);
            }
            Frame = ToBitmapSource(_bitmap);

            foreach (var m in _monitors)
                _overlays.Add(new ScreenOverlayWindow(this, m));

            foreach (var w in _overlays) w.ShowOverlay();

            var cur = Native.CursorPos();
            CursorPoint = new System.Windows.Point(cur.X, cur.Y);
            var active = _overlays.FirstOrDefault(o => o.ContainsPoint(cur.X, cur.Y));
            if (active != null) active.Activate();
        }

        private bool OnMonitor(IntPtr hMon, IntPtr hdc, ref Native.RECT rect, IntPtr data)
        {
            _monitors.Add(new MonitorEntry
            {
                Handle = hMon,
                Rect = rect,
                Scale = Native.GetMonitorScale(hMon)
            });
            return true;
        }

        public void BeginSelection(System.Windows.Point p)
        {
            IsSelecting = true;
            StartPoint = p;
            CurrentPoint = p;
            InvalidateAll();
        }

        public void UpdateSelection(System.Windows.Point p)
        {
            CursorPoint = p;
            if (IsSelecting) CurrentPoint = p;
            InvalidateAll();
        }

        /// <summary>当前选区（虚拟桌面物理像素坐标），未开始框选时返回 null。</summary>
        public Rect? Selection
        {
            get
            {
                if (!IsSelecting) return null;
                double x = Math.Min(StartPoint.X, CurrentPoint.X);
                double y = Math.Min(StartPoint.Y, CurrentPoint.Y);
                double w = Math.Abs(CurrentPoint.X - StartPoint.X);
                double h = Math.Abs(CurrentPoint.Y - StartPoint.Y);
                return new Rect(x, y, w, h);
            }
        }

        public void EndSelection()
        {
            if (!IsSelecting) return;
            var sel = Selection;
            IsSelecting = false;
            if (!sel.HasValue || sel.Value.Width < 4 || sel.Value.Height < 4)
            {
                Cancel();
                return;
            }
            var r = sel.Value;
            var cropped = new CroppedBitmap(Frame, new Int32Rect(
                (int)Math.Round(r.X) - VX,
                (int)Math.Round(r.Y) - VY,
                (int)Math.Round(r.Width),
                (int)Math.Round(r.Height)));
            cropped.Freeze();

            CloseOverlays();
            var cb = Finished;
            if (cb != null) cb(cropped, r);
        }

        public void Cancel()
        {
            if (_closed) return;
            CloseOverlays();
            var cb = Cancelled;
            if (cb != null) cb();
        }

        private void CloseOverlays()
        {
            if (_closed) return;
            _closed = true;
            IsSelecting = false;
            foreach (var w in _overlays)
            {
                try { w.Close(); } catch { }
            }
            _overlays.Clear();
            if (_bitmap != null)
            {
                _bitmap.Dispose();
                _bitmap = null;
            }
        }

        private void InvalidateAll()
        {
            foreach (var w in _overlays) w.InvalidateLayer();
        }

        private static BitmapSource ToBitmapSource(Bitmap bmp)
        {
            var rect = new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            try
            {
                // 注意：BitmapSource.Create 传 Scan0 只是"引用"那块内存，不会拷贝。
                // 一旦 UnlockBits / 原 Bitmap 被回收，引用就会变成空白或乱码，
                // 所以这里必须先复制到托管数组，再拿数组建 BitmapSource。
                int bytes = data.Stride * bmp.Height;
                var buffer = new byte[bytes];
                Marshal.Copy(data.Scan0, buffer, 0, bytes);

                var src = BitmapSource.Create(bmp.Width, bmp.Height, 96, 96, PixelFormats.Bgr32, null,
                    buffer, data.Stride);
                src.Freeze();
                return src;
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }
    }
}