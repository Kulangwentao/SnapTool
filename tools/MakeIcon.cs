// 生成 SnapTool 图标：按矢量参数在每种尺寸下重新绘制（而不是缩放大图），
// 这样 16×16 也不会糊。输出 assets\SnapTool.ico（多尺寸）与预览图。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

internal static class MakeIcon
{
    // 圆角底板 + 白色取景框四角 + 中心圆环与圆点
    private static Bitmap Draw(int s)
    {
        var bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            // 小尺寸下线条要更粗、留白更少，否则看不清
            bool tiny = s <= 24;   // 极小的：线条最粗、中心只留一个点
            bool simple = s <= 48;  // 中等尺寸：中心只留点，不画圆环
            float pad = s * (tiny ? 0.0f : 0.02f);         // 底板几乎占满画布
            float r = s * 0.22f;                            // 圆角半径
            var plate = new RectangleF(pad, pad, s - pad * 2, s - pad * 2);

            using (var path = RoundRect(plate, r))
            {
                // 竖向渐变：上亮下暗
                using (var lg = new LinearGradientBrush(
                    new RectangleF(plate.X, plate.Y, plate.Width, plate.Height),
                    Color.FromArgb(0xFF, 0x3A, 0x86, 0xFF),
                    Color.FromArgb(0xFF, 0x17, 0x45, 0xC8),
                    LinearGradientMode.Vertical))
                {
                    g.FillPath(lg, path);
                }
                // 极细外描边，深色背景下也能看出边界
                if (s >= 32)
                {
                    using (var pen = new Pen(Color.FromArgb(0x55, 0x0B, 0x27, 0x70), Math.Max(1f, s * 0.008f)))
                        g.DrawPath(pen, path);
                }
            }

            // ---- 取景框四角 ----
            float stroke = s * (tiny ? 0.13f : (simple ? 0.095f : 0.082f));
            float arm = s * (tiny ? 0.24f : (simple ? 0.22f : 0.20f));
            float inset = s * (tiny ? 0.20f : (simple ? 0.225f : 0.245f));
            float left = inset, top = inset, right = s - inset, bottom = s - inset;

            using (var pen = new Pen(Color.White, stroke))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                // 左上
                g.DrawLine(pen, left, top + arm, left, top);
                g.DrawLine(pen, left, top, left + arm, top);
                // 右上
                g.DrawLine(pen, right - arm, top, right, top);
                g.DrawLine(pen, right, top, right, top + arm);
                // 左下
                g.DrawLine(pen, left, bottom - arm, left, bottom);
                g.DrawLine(pen, left, bottom, left + arm, bottom);
                // 右下
                g.DrawLine(pen, right - arm, bottom, right, bottom);
                g.DrawLine(pen, right, bottom, right, bottom - arm);
            }

            // ---- 中心圆环 + 圆点 ----
            // 16/24 像素下圆环会糊成一团，小图标只留一个实心点
            float cx = s / 2f, cy = s / 2f;
            if (simple)
            {
                float dotOnly = s * (tiny ? 0.105f : 0.095f);
                using (var br = new SolidBrush(Color.White))
                    g.FillEllipse(br, cx - dotOnly, cy - dotOnly, dotOnly * 2, dotOnly * 2);
            }
            else
            {
                float ringR = s * 0.10f;
                using (var pen = new Pen(Color.White, s * 0.05f))
                    g.DrawEllipse(pen, cx - ringR, cy - ringR, ringR * 2, ringR * 2);

                float dotR = s * 0.052f;
                using (var br = new SolidBrush(Color.White))
                    g.FillEllipse(br, cx - dotR, cy - dotR, dotR * 2, dotR * 2);
            }
        }
        return bmp;
    }

    private static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        float d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>把位图写成 ICO 里用的 32 位 DIB（BITMAPINFOHEADER + BGRA 像素 + AND 掩码）。</summary>
    private static byte[] ToDib(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        using (var ms = new MemoryStream())
        using (var bw = new BinaryWriter(ms))
        {
            bw.Write(40);              // biSize
            bw.Write(w);               // biWidth
            bw.Write(h * 2);           // biHeight（XOR + AND 两段）
            bw.Write((short)1);        // biPlanes
            bw.Write((short)32);       // biBitCount
            bw.Write(0);               // biCompression
            bw.Write(w * h * 4);       // biSizeImage
            bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);

            // 像素：自下而上，BGRA
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new byte[data.Stride];
                for (int y = h - 1; y >= 0; y--)
                {
                    System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                    bw.Write(row, 0, w * 4);
                }
            }
            finally { bmp.UnlockBits(data); }

            // AND 掩码：全 0（透明度交给 alpha 通道），按 4 字节对齐
            int maskStride = ((w + 31) / 32) * 4;
            bw.Write(new byte[maskStride * h]);
            bw.Flush();
            return ms.ToArray();
        }
    }

    /// <summary>大尺寸用 PNG 压缩存进 ICO，否则 256×256 的 DIB 会白占 260 KB。</summary>
        private static byte[] ToPng(Bitmap bmp)
        {
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        private static void Main(string[] args)
    {
        string dir = args.Length > 0 ? args[0] : ".";
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 };

        var images = new List<byte[]>();
        foreach (int s in sizes)
        {
            using (var bmp = Draw(s))
            {
                images.Add(s >= 128 ? ToPng(bmp) : ToDib(bmp));
                if (s == 16 || s == 32 || s == 48 || s == 256)
                    bmp.Save(Path.Combine(dir, "preview_" + s + ".png"), ImageFormat.Png);
            }
        }

        string ico = Path.Combine(dir, "SnapTool.ico");
        using (var fs = new FileStream(ico, FileMode.Create))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write((short)0); bw.Write((short)1); bw.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                int s = sizes[i];
                bw.Write((byte)(s >= 256 ? 0 : s));
                bw.Write((byte)(s >= 256 ? 0 : s));
                bw.Write((byte)0); bw.Write((byte)0);
                bw.Write((short)1); bw.Write((short)32);
                bw.Write(images[i].Length);
                bw.Write(offset);
                offset += images[i].Length;
            }
            foreach (var img in images) bw.Write(img);
        }
        Console.WriteLine("ICO 生成完成: " + ico);
    }
}