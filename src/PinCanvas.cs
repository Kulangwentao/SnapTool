using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapTool
{
    internal enum ToolKind
    {
        None,
        Pen,
        Line,
        Rect,
        Arrow
    }

    /// <summary>贴图上的一条标注。坐标一律使用原图像素，缩放时跟着图一起变。</summary>
    internal abstract class DrawShape
    {
        public Brush Stroke { get; set; }
        public double Thickness { get; set; }

        protected Pen CreatePen()
        {
            return new Pen(Stroke, Thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
        }

        public abstract void Render(DrawingContext dc);
    }

    internal sealed class FreehandShape : DrawShape
    {
        public readonly List<Point> Points = new List<Point>();

        public override void Render(DrawingContext dc)
        {
            if (Points.Count == 0) return;
            if (Points.Count == 1)
            {
                dc.DrawEllipse(Stroke, null, Points[0], Thickness / 2, Thickness / 2);
                return;
            }

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(Points[0], false, false);
                ctx.PolyLineTo(Points.GetRange(1, Points.Count - 1), true, true);
            }
            geo.Freeze();
            dc.DrawGeometry(null, CreatePen(), geo);
        }
    }

    internal sealed class LineShape : DrawShape
    {
        public Point A;
        public Point B;

        public override void Render(DrawingContext dc)
        {
            dc.DrawLine(CreatePen(), A, B);
        }
    }

    internal sealed class RectShape : DrawShape
    {
        public Point A;
        public Point B;

        public override void Render(DrawingContext dc)
        {
            var r = new Rect(A, B);
            double half = Thickness / 2;
            r.Inflate(-half, -half);
            if (r.Width <= 0 || r.Height <= 0) return;
            dc.DrawRectangle(null, CreatePen(), r);
        }
    }

    internal sealed class ArrowShape : DrawShape
    {
        public Point A;
        public Point B;

        public override void Render(DrawingContext dc)
        {
            var dir = B - A;
            double len = dir.Length;
            if (len < 1) return;
            dir.Normalize();

            double headLen = Math.Min(Math.Max(12, Thickness * 3.6), len * 0.62);
            var tip = B;
            var back = B - dir * headLen;
            var perp = new Vector(-dir.Y, dir.X) * (headLen * 0.45);

            dc.DrawLine(CreatePen(), A, back);

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(tip, true, true);
                ctx.LineTo(back + perp, true, false);
                ctx.LineTo(back - perp, true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(Stroke, null, geo);
        }
    }

    /// <summary>
    /// 贴图窗口里的画布：先画截图，再按比例叠加标注。
    /// </summary>
    internal sealed class PinCanvas : FrameworkElement
    {
        private static readonly Brush HitTestBrush = CreateHitTestBrush();

        private static Brush CreateHitTestBrush()
        {
            var b = new SolidColorBrush(Colors.Transparent);
            b.Freeze();
            return b;
        }

        public BitmapSource Image { get; set; }
        public List<DrawShape> Shapes { get; } = new List<DrawShape>();
        public DrawShape Preview { get; set; }

        /// <summary>图像像素 → 当前显示像素的比例。</summary>
        public double PixelRatio
        {
            get
            {
                if (Image == null || ActualWidth <= 0) return 1;
                return ActualWidth / Image.PixelWidth;
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;

            dc.DrawRectangle(HitTestBrush, null, new Rect(0, 0, w, h));
            if (Image == null) return;

            dc.DrawImage(Image, new Rect(0, 0, w, h));

            double k = w / Image.PixelWidth;
            if (Shapes.Count == 0 && Preview == null) return;

            dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
            dc.PushTransform(new ScaleTransform(k, k));
            foreach (var s in Shapes) s.Render(dc);
            if (Preview != null) Preview.Render(dc);
            dc.Pop();
            dc.Pop();
        }
    }
}