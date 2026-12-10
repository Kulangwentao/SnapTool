using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Collections.Generic;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

internal static class Smoke
{
    private static void Dump(string tag, InferenceSession s)
    {
        foreach (var kv in s.InputMetadata)
            Console.WriteLine("{0} input  {1} : [{2}]", tag, kv.Key, string.Join(",", kv.Value.Dimensions));
        foreach (var kv in s.OutputMetadata)
            Console.WriteLine("{0} output {1} : [{2}]", tag, kv.Key, string.Join(",", kv.Value.Dimensions));
    }

    public static void Main(string[] args)
    {
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        string models = System.IO.Path.Combine(dir, "models");
        var det = new InferenceSession(System.IO.Path.Combine(models, "det.onnx"));
        var rec = new InferenceSession(System.IO.Path.Combine(models, "rec.onnx"));
        Dump("det", det);
        Dump("rec", rec);

        var bmp = new Bitmap(520, 140);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.White);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            using (var f1 = new Font("Microsoft YaHei", 22))
                g.DrawString("测试文字识别 SnapTool", f1, Brushes.Black, 12, 12);
            using (var f2 = new Font("Microsoft YaHei", 18))
                g.DrawString("第二行：OCR 2026 版本", f2, Brushes.Black, 12, 62);
        }
        bmp.Save(System.IO.Path.Combine(dir, "smoke_input.png"), ImageFormat.Png);

        int W = 512, H = 160;
        var buf = new float[3 * H * W];
        for (int y = 0; y < H; y++)
        {
            int sy = Math.Min(bmp.Height - 1, y * bmp.Height / H);
            for (int x = 0; x < W; x++)
            {
                int sx = Math.Min(bmp.Width - 1, x * bmp.Width / W);
                var c = bmp.GetPixel(sx, sy);
                int i = y * W + x;
                buf[i] = (c.R / 255f - 0.485f) / 0.229f;
                buf[H * W + i] = (c.G / 255f - 0.456f) / 0.224f;
                buf[2 * H * W + i] = (c.B / 255f - 0.406f) / 0.225f;
            }
        }
        var t = new DenseTensor<float>(new Memory<float>(buf), new ReadOnlySpan<int>(new[] { 1, 3, H, W }), false);
        var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(det.InputMetadata.Keys.GetEnumerator().Current ?? "x", t) };
        inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor("x", t) };

        var sw = System.Diagnostics.Stopwatch.StartNew();
        using (var outs = det.Run(inputs))
        {
            var o = outs[0].AsTensor<float>();
            Console.WriteLine("det out dims: " + string.Join(",", o.Dimensions.ToArray()));
            var span = ((DenseTensor<float>)o).Buffer.Span;
            float max = float.MinValue, min = float.MaxValue, sum = 0;
            for (int i = 0; i < span.Length; i++) { if (span[i] > max) max = span[i]; if (span[i] < min) min = span[i]; sum += span[i]; }
            Console.WriteLine("det prob min={0:F3} max={1:F3} avg={2:F4} len={3}", min, max, sum / span.Length, span.Length);
        }
        Console.WriteLine("det 耗时 " + sw.ElapsedMilliseconds + " ms");

        // 识别：把整张图直接送进 rec，看能否吐出文字
        int RW = 320, RH = 48;
        var rbuf = new float[3 * RH * RW];
        for (int y = 0; y < RH; y++)
        {
            int sy = Math.Min(bmp.Height - 1, y * bmp.Height / RH);
            for (int x = 0; x < RW; x++)
            {
                int sx = Math.Min(bmp.Width - 1, x * bmp.Width / RW);
                var c = bmp.GetPixel(sx, sy);
                int i = y * RW + x;
                rbuf[i] = (c.R / 255f - 0.5f) / 0.5f;
                rbuf[RH * RW + i] = (c.G / 255f - 0.5f) / 0.5f;
                rbuf[2 * RH * RW + i] = (c.B / 255f - 0.5f) / 0.5f;
            }
        }
        var rt = new DenseTensor<float>(new Memory<float>(rbuf), new ReadOnlySpan<int>(new[] { 1, 3, RH, RW }), false);
        sw.Restart();
        using (var outs = rec.Run(new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor("x", rt) }))
        {
            var o = outs[0].AsTensor<float>();
            Console.WriteLine("rec out dims: " + string.Join(",", o.Dimensions.ToArray()));
            var span = ((DenseTensor<float>)o).Buffer.Span;
            int T = o.Dimensions[1], C = o.Dimensions[2];
            Console.WriteLine("T=" + T + " C=" + C);
            var sb = new System.Text.StringBuilder();
            int prev = -1;
            for (int ti = 0; ti < T; ti++)
            {
                int best = 0; float bv = -1;
                for (int ci = 0; ci < C; ci++) { float v = span[ti * C + ci]; if (v > bv) { bv = v; best = ci; } }
                if (best != 0 && best != prev) sb.Append('#' + best.ToString());
                prev = best;
            }
            Console.WriteLine("rec 索引序列: " + sb.ToString());
        }
        Console.WriteLine("rec 耗时 " + sw.ElapsedMilliseconds + " ms");
        det.Dispose(); rec.Dispose();
        Console.WriteLine("SMOKE OK");
    }
}
