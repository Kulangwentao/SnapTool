using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;

namespace SnapTool
{
    /// <summary>
    /// OCR 自检（--ocrtest）：造一张多行文字图，跑完整识别流程，结果写到
    /// %TEMP%\SnapTool\uitest\ocr.log，不需要人工点界面。
    /// </summary>
    internal static class OcrTest
    {
        public static void Run()
        {
            var log = new StringBuilder();
            string dir = Path.Combine(ImageIO.TempFolder, "uitest");
            Directory.CreateDirectory(dir);

            try
            {
                log.AppendLine("== SnapTool OCR test ==");
                log.AppendLine("time: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                log.AppendLine("models: " + OcrEngine.ModelDir + " ready=" + OcrEngine.IsReady);

                var bmp = new Bitmap(960, 330);
                bmp.SetResolution(96, 96);   // 否则会跟随系统缩放，字被画得过大
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.White);
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var f1 = new Font("Microsoft YaHei", 26))
                    using (var f2 = new Font("Microsoft YaHei", 20))
                    using (var f3 = new Font("Consolas", 18))
                    {
                        g.DrawString("离线文字识别测试 示例标题", f1, Brushes.Black, 16, 14);
                        g.DrawString("这是一个用于校验识别效果的中文句子", f2, Brushes.Black, 16, 78);
                        g.DrawString("SnapTool V2 OCR test 1234567890", f3, Brushes.Black, 16, 134);
                        g.DrawString("论文题目：基于 ONNX 的离线文字识别方案", f2, Brushes.Black, 16, 190);
                        g.DrawString("Email: user@example.com  Tel: 000-0000-0000", f3, Brushes.Black, 16, 246);
                    }
                }
                bmp.Save(Path.Combine(dir, "ocr_input.png"), ImageFormat.Png);
                log.AppendLine("input: " + bmp.Width + "x" + bmp.Height);

                BitmapSource src;
                IntPtr hbmp = bmp.GetHbitmap();
                try
                {
                    src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                        hbmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                }
                finally { DeleteObject(hbmp); }
                bmp.Dispose();

                var sw = Stopwatch.StartNew();
                var outcome = OcrEngine.Recognize(src);
                sw.Stop();

                log.AppendLine("elapsed: engine=" + outcome.ElapsedMs + "ms total=" + sw.ElapsedMilliseconds + "ms");
                log.AppendLine("lines: " + outcome.Lines.Count);
                foreach (var l in outcome.Lines)
                {
                    log.AppendLine(string.Format("  [{0,3},{1,3} {2}x{3}] score={4:F2}  {5}",
                        l.Box.X, l.Box.Y, l.Box.Width, l.Box.Height, l.Score, l.Text));
                }
                log.AppendLine("--- plain text ---");
                log.AppendLine(outcome.BuildText());

                // 第二次调用：会话复用，应该更快
                sw.Restart();
                var again = OcrEngine.Recognize(src);
                sw.Stop();
                log.AppendLine("second run: " + sw.ElapsedMilliseconds + "ms lines=" + again.Lines.Count);

                using (var p = Process.GetCurrentProcess())
                {
                    p.Refresh();
                    log.AppendLine("working set: " + (p.WorkingSet64 / 1024 / 1024) + " MB, private: " + (p.PrivateMemorySize64 / 1024 / 1024) + " MB");
                }

                OcrEngine.TryReleaseIdle(TimeSpan.Zero);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                using (var p = Process.GetCurrentProcess())
                {
                    p.Refresh();
                    log.AppendLine("after release: working set: " + (p.WorkingSet64 / 1024 / 1024) + " MB, private: " + (p.PrivateMemorySize64 / 1024 / 1024) + " MB");
                }

                log.AppendLine("result: OK");
            }
            catch (Exception ex)
            {
                log.AppendLine("result: FAIL");
                log.AppendLine(ex.ToString());
            }

            File.WriteAllText(Path.Combine(dir, "ocr.log"), log.ToString(), Encoding.UTF8);
        }

        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);
    }
}
