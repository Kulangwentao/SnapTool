using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Media.Imaging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace SnapTool
{
    /// <summary>一行识别结果。</summary>
    internal sealed class OcrLine
    {
        public string Text;
        public Rectangle Box;      // 原图中的像素矩形
        public float Score;
    }

    /// <summary>一次 OCR 的完整结果。</summary>
    internal sealed class OcrOutcome
    {
        public readonly List<OcrLine> Lines = new List<OcrLine>();
        public int ImageWidth;
        public int ImageHeight;
        public long ElapsedMs;

        /// <summary>按行拼成纯文本（保持原有分行）。</summary>
        public string BuildText()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < Lines.Count; i++)
            {
                if (i > 0) sb.Append("\r\n");
                sb.Append(Lines[i].Text);
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// PaddleOCR（PP-OCRv4 mobile）的纯 C# 实现：
    /// 用 ONNX Runtime 跑检测模型（DB）与识别模型（CTC），不依赖 Python、不联网。
    ///
    /// 资源策略：
    /// - 两个会话第一次用到时才加载，之后复用；
    /// - 超过 90 秒没人用就释放会话、把内存还给系统（由 AppShell 的心跳定时器调用 TryReleaseIdle）；
    /// - 线程数限制在 CPU 一半（最多 4），避免抢满机器。
    /// </summary>
    internal static class OcrEngine
    {
        // ---- 检测参数（与 PaddleOCR 默认值一致） ----
        private const int DetLimitSide = 960;      // 最长边超过它就等比缩小
        private const float DetThresh = 0.3f;      // 概率图二值化阈值
        private const float BoxThresh = 0.5f;      // 文本框平均置信度门槛
        private const float UnclipRatio = 1.6f;    // 文本框外扩比例
        private const int MaxBoxes = 800;

        // ---- 识别参数 ----
        private const int RecHeight = 48;          // 识别模型固定高 48
        private const int RecBatchSize = 6;        // 每次送 6 行
        private const int RecMaxWidth = 1280;      // 单行最宽，超过就压缩

        private static readonly object Sync = new object();
        private static InferenceSession _det;
        private static InferenceSession _rec;
        private static string[] _chars;
        private static string _detInputName = "x";
        private static string _recInputName = "x";
        private static DateTime _lastUse = DateTime.MinValue;

        /// <summary>模型目录。</summary>
        public static string ModelDir
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "models"); }
        }

        /// <summary>模型文件是否齐全。</summary>
        public static bool IsReady
        {
            get
            {
                string d = ModelDir;
                return File.Exists(Path.Combine(d, "det.onnx"))
                    && File.Exists(Path.Combine(d, "rec.onnx"))
                    && File.Exists(Path.Combine(d, "ppocr_keys_v1.txt"));
            }
        }

        /// <summary>识别一张位图。</summary>
        public static OcrOutcome Recognize(BitmapSource image)
        {
            if (image == null) throw new ArgumentNullException("image");
            if (!IsReady) throw new FileNotFoundException("缺少 OCR 模型文件，请确认 models 目录与 SnapTool.exe 在一起。");

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var outcome = new OcrOutcome { ImageWidth = image.PixelWidth, ImageHeight = image.PixelHeight };

            using (var bmp = ToBitmap(image))
            {
                lock (Sync)
                {
                    EnsureLoaded();
                    var boxes = Detect(bmp);
                    if (boxes.Count > 0) RecognizeBoxes(bmp, boxes, outcome);
                    _lastUse = DateTime.UtcNow;
                }
            }

            sw.Stop();
            outcome.ElapsedMs = sw.ElapsedMilliseconds;
            return outcome;
        }

        /// <summary>空闲太久就把会话释放掉，把内存还给系统。</summary>
        public static void TryReleaseIdle(TimeSpan idle)
        {
            lock (Sync)
            {
                if (_det == null && _rec == null) return;
                if (DateTime.UtcNow - _lastUse < idle) return;
                try { if (_det != null) _det.Dispose(); } catch { }
                try { if (_rec != null) _rec.Dispose(); } catch { }
                _det = null;
                _rec = null;
                _chars = null;
                MemoryTrim.Schedule(800);
            }
        }

        // ---------- 会话 ----------

        private static void EnsureLoaded()
        {
            if (_det != null && _rec != null && _chars != null) return;

            string dir = ModelDir;
            var options = new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                IntraOpNumThreads = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2)),
                InterOpNumThreads = 1
            };

            _det = new InferenceSession(Path.Combine(dir, "det.onnx"), options);
            _rec = new InferenceSession(Path.Combine(dir, "rec.onnx"), options);

            foreach (var name in _det.InputMetadata.Keys) { _detInputName = name; break; }
            foreach (var name in _rec.InputMetadata.Keys) { _recInputName = name; break; }

            _chars = File.ReadAllLines(Path.Combine(dir, "ppocr_keys_v1.txt"), Encoding.UTF8);
            _lastUse = DateTime.UtcNow;
        }

        // ---------- 图像工具 ----------

        /// <summary>BitmapSource → Bitmap（32 位 ARGB，不依赖编码器，速度快）。</summary>
        public static Bitmap ToBitmap(BitmapSource src)
        {
            var converted = src.Format == System.Windows.Media.PixelFormats.Bgra32
                ? src
                : new FormatConvertedBitmap(src, System.Windows.Media.PixelFormats.Bgra32, null, 0);

            int w = converted.PixelWidth, h = converted.PixelHeight;
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                converted.CopyPixels(new System.Windows.Int32Rect(0, 0, w, h), data.Scan0, data.Stride * h, data.Stride);
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            return bmp;
        }

        /// <summary>高质量缩放（结果统一 24bpp，方便按行读像素）。</summary>
        private static Bitmap Resize(Bitmap src, Rectangle srcRect, int w, int h)
        {
            var dst = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(dst))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, w, h), srcRect, GraphicsUnit.Pixel);
            }
            return dst;
        }

        // ---------- 检测 ----------

        /// <summary>DB 文本检测，返回原图坐标系下的候选框。</summary>
        private static List<Rectangle> Detect(Bitmap bmp)
        {
            int sw = bmp.Width, sh = bmp.Height;

            // 1) 等比缩放，尺寸对齐到 32 的倍数
            double ratio = 1.0;
            int maxSide = Math.Max(sw, sh);
            if (maxSide > DetLimitSide) ratio = (double)DetLimitSide / maxSide;
            int rw = Math.Max(32, (int)(Math.Ceiling(sw * ratio / 32.0) * 32));
            int rh = Math.Max(32, (int)(Math.Ceiling(sh * ratio / 32.0) * 32));

            // 2) 组装输入张量 [1,3,rh,rw]，RGB 归一化
            var input = new float[3 * rh * rw];
            using (var small = Resize(bmp, new Rectangle(0, 0, sw, sh), rw, rh))
            {
                var data = small.LockBits(new Rectangle(0, 0, rw, rh), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                try
                {
                    int stride = data.Stride;
                    var row = new byte[Math.Abs(stride)];
                    int plane = rh * rw;
                    for (int y = 0; y < rh; y++)
                    {
                        System.Runtime.InteropServices.Marshal.Copy(
                            IntPtr.Add(data.Scan0, y * stride), row, 0, row.Length);
                        int b0 = y * rw;
                        for (int x = 0; x < rw; x++)
                        {
                            int p = x * 3;
                            int i = b0 + x;
                            input[i] = (row[p + 2] / 255f - 0.485f) / 0.229f;          // R
                            input[plane + i] = (row[p + 1] / 255f - 0.456f) / 0.224f;  // G
                            input[2 * plane + i] = (row[p] / 255f - 0.406f) / 0.225f;  // B
                        }
                    }
                }
                finally
                {
                    small.UnlockBits(data);
                }
            }

            float[] prob;
            int pw, ph;
            var tensor = new DenseTensor<float>(new Memory<float>(input),
                new ReadOnlySpan<int>(new[] { 1, 3, rh, rw }), false);
            using (var results = _det.Run(new[] { NamedOnnxValue.CreateFromTensor(_detInputName, tensor) }))
            {
                var o = results[0].AsTensor<float>();
                var dims = o.Dimensions;
                ph = dims[2];
                pw = dims[3];
                float[] buf = ((DenseTensor<float>)o).Buffer.ToArray();
                prob = buf;   // [1,1,ph,pw] 直接当二维用
            }

            // 3) 二值化 + 连通域
            var mask = new byte[pw * ph];
            for (int i = 0; i < mask.Length; i++) mask[i] = prob[i] > DetThresh ? (byte)1 : (byte)0;

            var boxes = new List<Rectangle>();
            var scores = new List<float>();
            var visited = new byte[pw * ph];
            var stack = new Stack<int>();

            for (int start = 0; start < mask.Length; start++)
            {
                if (mask[start] == 0 || visited[start] != 0) continue;

                visited[start] = 1;
                stack.Clear();
                stack.Push(start);

                int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;

                while (stack.Count > 0)
                {
                    int idx = stack.Pop();
                    int y = idx / pw, x = idx - y * pw;
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;

                    int x0 = Math.Max(0, x - 1), x1 = Math.Min(pw - 1, x + 1);
                    int y0 = Math.Max(0, y - 1), y1 = Math.Min(ph - 1, y + 1);
                    for (int ny = y0; ny <= y1; ny++)
                    {
                        int rowBase = ny * pw;
                        for (int nx = x0; nx <= x1; nx++)
                        {
                            int n = rowBase + nx;
                            if (mask[n] == 0 || visited[n] != 0) continue;
                            visited[n] = 1;
                            stack.Push(n);
                        }
                    }
                }

                int bw = maxX - minX + 1, bh = maxY - minY + 1;
                if (bw < 4 || bh < 8) continue;               // 噪点
                if (boxes.Count >= MaxBoxes) break;

                // 置信度 = 框内概率均值
                double sum = 0;
                for (int y = minY; y <= maxY; y++)
                {
                    int baseIdx = y * pw;
                    for (int x = minX; x <= maxX; x++) sum += prob[baseIdx + x];
                }
                float score = (float)(sum / (bw * bh));
                if (score < BoxThresh) continue;

                boxes.Add(new Rectangle(minX, minY, bw, bh));
                scores.Add(score);
            }

            // 4) 坐标换回原图 + 外扩
            var result = new List<Rectangle>(boxes.Count);
            double kx = (double)sw / pw, ky = (double)sh / ph;
            for (int i = 0; i < boxes.Count; i++)
            {
                var b = boxes[i];
                double d = (b.Width * b.Height) * UnclipRatio / (2.0 * (b.Width + b.Height));
                double x = b.X * kx - d * kx;
                double y = b.Y * ky - d * ky;
                double w = b.Width * kx + 2 * d * kx;
                double h = b.Height * ky + 2 * d * ky;

                int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
                int iw = (int)Math.Ceiling(w), ih = (int)Math.Ceiling(h);
                if (ix < 0) { iw += ix; ix = 0; }
                if (iy < 0) { ih += iy; iy = 0; }
                if (ix + iw > sw) iw = sw - ix;
                if (iy + ih > sh) ih = sh - iy;
                if (iw < 4 || ih < 6) continue;

                result.Add(new Rectangle(ix, iy, iw, ih));
            }

            // 5) 自上而下、自左而右排序
            result.Sort((a, b) =>
            {
                int d = a.Y.CompareTo(b.Y);
                if (Math.Abs(a.Y - b.Y) > Math.Min(a.Height, b.Height) / 2) return d;
                return a.X.CompareTo(b.X);
            });
            return result;
        }

        // ---------- 识别 ----------

        private static void RecognizeBoxes(Bitmap bmp, List<Rectangle> boxes, OcrOutcome outcome)
        {
            var items = new List<Bitmap>(boxes.Count);
            var widths = new List<int>(boxes.Count);
            try
            {
                // 逐行裁剪并缩放到高 48
                foreach (var box in boxes)
                {
                    int tw = (int)Math.Round(box.Width * (double)RecHeight / box.Height);
                    if (tw < 16) tw = 16;
                    if (tw > RecMaxWidth) tw = RecMaxWidth;
                    items.Add(Resize(bmp, box, tw, RecHeight));
                    widths.Add(tw);
                    if (Environment.GetEnvironmentVariable("SNAPTOOL_OCR_DUMP") == "1")
                    {
                        // 调试：导出每行的裁剪图，便于比对识别结果
                        try
                        {
                            string d = Path.Combine(ImageIO.TempFolder, "uitest", "crops");
                            Directory.CreateDirectory(d);
                            items[items.Count - 1].Save(Path.Combine(d, string.Format("{0:D2}_{1}.png", items.Count, tw)));
                        }
                        catch { }
                    }
                }

                int i = 0;
                while (i < items.Count)
                {
                    int count = Math.Min(RecBatchSize, items.Count - i);
                    int maxW = 0;
                    for (int k = 0; k < count; k++) maxW = Math.Max(maxW, widths[i + k]);
                    maxW = (maxW + 3) / 4 * 4;

                    var input = new float[count * 3 * RecHeight * maxW];
                    int plane = RecHeight * maxW;
                    for (int k = 0; k < count; k++)
                    {
                        FillRecInput(items[i + k], input, k * 3 * plane, plane, maxW);
                    }

                    var tensor = new DenseTensor<float>(new Memory<float>(input),
                        new ReadOnlySpan<int>(new[] { count, 3, RecHeight, maxW }), false);

                    string[] texts;
                    float[] scores;
                    using (var results = _rec.Run(new[] { NamedOnnxValue.CreateFromTensor(_recInputName, tensor) }))
                    {
                        var o = results[0].AsTensor<float>();
                        var dims = o.Dimensions;
                        int T = dims[1], C = dims[2];
                        float[] buf = ((DenseTensor<float>)o).Buffer.ToArray();
                        texts = new string[count];
                        scores = new float[count];
                        for (int k = 0; k < count; k++)
                            texts[k] = Decode(buf, k * T * C, T, C, out scores[k]);
                    }

                    for (int k = 0; k < count; k++)
                    {
                        if (string.IsNullOrEmpty(texts[k])) continue;
                        outcome.Lines.Add(new OcrLine
                        {
                            Text = texts[k],
                            Box = boxes[i + k],
                            Score = scores[k]
                        });
                    }

                    i += count;
                }

                MergeLines(outcome);
            }
            finally
            {
                foreach (var b in items) b.Dispose();
            }
        }

        /// <summary>
        /// 把一行裁剪图按 (x/255-0.5)/0.5 归一化后填进批张量的指定位置，右侧补 0。
        /// 通道顺序 BGR→RGB 由像素格式决定，这里按 R/G/B 三个平面分别写入。
        /// </summary>
        private static void FillRecInput(Bitmap line, float[] dst, int offset, int plane, int maxW)
        {
            int w = Math.Min(line.Width, maxW), h = line.Height;
            var data = line.LockBits(new Rectangle(0, 0, line.Width, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                int stride = data.Stride;
                var row = new byte[Math.Abs(stride)];
                for (int y = 0; y < h; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(data.Scan0, y * stride), row, 0, row.Length);
                    for (int x = 0; x < w; x++)
                    {
                        int p = x * 3;
                        dst[offset + 0 * plane + y * maxW + x] = (row[p + 2] / 255f - 0.5f) / 0.5f;  // R
                        dst[offset + 1 * plane + y * maxW + x] = (row[p + 1] / 255f - 0.5f) / 0.5f;  // G
                        dst[offset + 2 * plane + y * maxW + x] = (row[p] / 255f - 0.5f) / 0.5f;      // B
                    }
                }
            }
            finally
            {
                line.UnlockBits(data);
            }
        }

        /// <summary>
        /// CTC 贪心解码：取每个时间步概率最大的类别，去掉 blank 与连续重复。
        /// 输出层类别数为字典长度 + 2（blank + 空格），所以索引 0 是 blank，最后一个位置是空格。
        /// </summary>
        private static string Decode(float[] buf, int off, int T, int C, out float score)
        {
            var sb = new StringBuilder();
            int prev = 0;
            double sum = 0;
            int n = 0;

            for (int t = 0; t < T; t++)
            {
                int baseIdx = off + t * C;
                int best = 0;
                float bestValue = buf[baseIdx];
                for (int c = 1; c < C; c++)
                {
                    float v = buf[baseIdx + c];
                    if (v > bestValue) { bestValue = v; best = c; }
                }

                if (best != 0 && best != prev)
                {
                    // 索引 0 是 blank；1..N 是字典；最后一个位置是空格
                    if (best <= _chars.Length) sb.Append(_chars[best - 1]);
                    else sb.Append(' ');
                    sum += bestValue;
                    n++;
                }
                prev = best;
            }

            score = n > 0 ? (float)(sum / n) : 0f;
            return sb.ToString();
        }

        // ---------- 行合并 ----------

        /// <summary>判断字符是否属于中日韩文字（含全角标点），用于行合并时决定要不要补空格。</summary>
        private static bool IsCjk(char c)
        {
            return (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3000 && c <= 0x303F)
                || (c >= 0xFF00 && c <= 0xFFEF) || (c >= 0x3400 && c <= 0x4DBF);
        }


        /// <summary>
        /// 把零散的文本框按"同一行为一组"拼起来：
        /// 竖直方向中心接近的算同一行，行内按 x 排序，间隔大的补空格。
        /// </summary>
        private static void MergeLines(OcrOutcome outcome)
        {
            if (outcome.Lines.Count < 2) return;

            var list = new List<OcrLine>(outcome.Lines);
            list.Sort((a, b) => a.Box.Y.CompareTo(b.Box.Y));

            var rows = new List<List<OcrLine>>();
            foreach (var line in list)
            {
                double cy = line.Box.Y + line.Box.Height / 2.0;
                List<OcrLine> target = null;
                foreach (var row in rows)
                {
                    var first = row[0];
                    double rowCy = 0;
                    int hMax = 0;
                    foreach (var r in row) { rowCy += r.Box.Y + r.Box.Height / 2.0; hMax = Math.Max(hMax, r.Box.Height); }
                    rowCy /= row.Count;
                    double tol = Math.Max(6, Math.Min(hMax, first.Box.Height) * 0.5);
                    if (Math.Abs(cy - rowCy) <= tol) { target = row; break; }
                }
                if (target == null) { target = new List<OcrLine>(); rows.Add(target); }
                target.Add(line);
            }

            outcome.Lines.Clear();
            foreach (var row in rows)
            {
                row.Sort((a, b) => a.Box.X.CompareTo(b.Box.X));
                var sb = new StringBuilder();
                Rectangle union = row[0].Box;
                float scoreSum = 0;
                int textCount = 0;

                for (int i = 0; i < row.Count; i++)
                {
                    var cur = row[i];
                    if (i > 0)
                    {
                        var prev = row[i - 1];
                        int gap = cur.Box.X - (prev.Box.X + prev.Box.Width);
                        int h = Math.Max(prev.Box.Height, cur.Box.Height);
                        string pt = prev.Text, ct = cur.Text;
                        bool needSpace = gap > Math.Max(6, h * 0.45);
                        if (needSpace && pt.Length > 0 && ct.Length > 0 && IsCjk(pt[pt.Length - 1]) && IsCjk(ct[0]))
                            needSpace = false;   // 中文之间不留空格
                        if (needSpace) sb.Append(' ');
                    }
                    sb.Append(cur.Text);
                    union = Rectangle.Union(union, cur.Box);
                    scoreSum += cur.Score;
                    textCount++;
                }

                outcome.Lines.Add(new OcrLine
                {
                    Text = sb.ToString(),
                    Box = union,
                    Score = textCount > 0 ? scoreSum / textCount : 0f
                });
            }
        }
    }
}
