using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SnapTool
{
    /// <summary>
    /// 自检模式：不依赖鼠标操作，把截图、裁剪、贴图、标注、导出、剪贴板这几条链路各跑一遍，
    /// 结果写到 %TEMP%\SnapTool\uitest\ 下，方便验证。
    /// </summary>
    internal static class TestHarness
    {
        private static string OutDir
        {
            get
            {
                string dir = Path.Combine(ImageIO.TempFolder, "uitest");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        private static void Report(StringBuilder sb, string line)
        {
            sb.AppendLine(line);
            Console.WriteLine(line);
        }

        // ---------- 无界面自检 ----------

        public static void RunHeadless()
        {
            var sb = new StringBuilder();
            try
            {
                Report(sb, "== SnapTool self test ==");
                Report(sb, "time: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));

                var monitors = CaptureController.EnumerateMonitors();
                foreach (var m in monitors)
                {
                    Report(sb, string.Format("monitor rect=({0},{1})-({2},{3}) scale={4:0.##}",
                        m.Rect.Left, m.Rect.Top, m.Rect.Right, m.Rect.Bottom, m.Scale));
                }

                int vx = int.MaxValue, vy = int.MaxValue, vw = 0, vh = 0;
                foreach (var m in monitors)
                {
                    vx = Math.Min(vx, m.Rect.Left);
                    vy = Math.Min(vy, m.Rect.Top);
                    vw = Math.Max(vw, m.Rect.Right);
                    vh = Math.Max(vh, m.Rect.Bottom);
                }
                vw -= vx; vh -= vy;
                Report(sb, string.Format("virtual=({0},{1}) {2}x{3}", vx, vy, vw, vh));

                using (var bmp = new System.Drawing.Bitmap(vw, vh, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
                {
                    using (var g = System.Drawing.Graphics.FromImage(bmp))
                        g.CopyFromScreen(vx, vy, 0, 0, new System.Drawing.Size(vw, vh), System.Drawing.CopyPixelOperation.SourceCopy);

                    string full = Path.Combine(OutDir, "screen.png");
                    bmp.Save(full, System.Drawing.Imaging.ImageFormat.Png);
                    Report(sb, "screen saved: " + full + " (" + bmp.Width + "x" + bmp.Height + ")");

                    int cw = Math.Min(480, vw), ch = Math.Min(320, vh);
                    using (var crop = bmp.Clone(new System.Drawing.Rectangle((vw - cw) / 2, (vh - ch) / 2, cw, ch),
                        System.Drawing.Imaging.PixelFormat.Format32bppRgb))
                    {
                        string cropPath = Path.Combine(OutDir, "crop.png");
                        crop.Save(cropPath, System.Drawing.Imaging.ImageFormat.Png);
                        Report(sb, "crop saved: " + cropPath);
                    }
                }

                Report(sb, "result: OK");
            }
            catch (Exception ex)
            {
                Report(sb, "result: FAIL " + ex);
            }
            finally
            {
                File.WriteAllText(Path.Combine(OutDir, "selftest.log"), sb.ToString(), Encoding.UTF8);
            }
        }

        // ---------- 界面自检 ----------

        public static void RunUi()
        {
            var sb = new StringBuilder();
            try
            {
                Report(sb, "== SnapTool UI test ==");
                Report(sb, "time: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));

                // 1) 抓一小块真实屏幕作为贴图素材
                BitmapSource sample = GrabScreenRegion(600, 400);
                Report(sb, string.Format("sample image: {0}x{1}", sample.PixelWidth, sample.PixelHeight));

                // 2) 贴图窗口
                var pin = new PinWindow(sample);
                pin.Show();
                pin.Activate();
                DrainDispatcher();

                // 3) 加几条标注，覆盖四种工具
                var red = new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x30)); red.Freeze();
                var blue = new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF)); blue.Freeze();
                var green = new SolidColorBrush(Color.FromRgb(0x34, 0xC7, 0x59)); green.Freeze();
                var yellow = new SolidColorBrush(Color.FromRgb(0xFF, 0xCC, 0x00)); yellow.Freeze();

                var free = new FreehandShape { Stroke = red, Thickness = 4 };
                for (int i = 0; i < 60; i++)
                    free.Points.Add(new Point(40 + i * 3, 60 + Math.Sin(i / 6.0) * 28));
                pin.AddShapeForTest(free);

                pin.AddShapeForTest(new LineShape { Stroke = blue, Thickness = 3.5, A = new Point(40, 200), B = new Point(300, 320) });
                pin.AddShapeForTest(new RectShape { Stroke = green, Thickness = 3.5, A = new Point(340, 60), B = new Point(540, 200) });
                pin.AddShapeForTest(new ArrowShape { Stroke = yellow, Thickness = 6, A = new Point(80, 360), B = new Point(500, 250) });

                DrainDispatcher();

                // 4) 导出合成图
                var annotated = pin.RenderAnnotated();
                string export = Path.Combine(OutDir, "pin_annotated.png");
                ImageIO.SavePng(annotated, export);
                Report(sb, string.Format("annotated exported: {0} ({1}x{2})", export, annotated.PixelWidth, annotated.PixelHeight));

                // 5) 剪贴板（走异步写入，再回读校验）
                ClipboardService.SetImage(annotated);
                BitmapSource fromClip = null;
                var clipSw = System.Diagnostics.Stopwatch.StartNew();
                while (clipSw.ElapsedMilliseconds < 3000)
                {
                    try { fromClip = Clipboard.GetImage(); } catch { }
                    if (fromClip != null) break;
                    System.Threading.Thread.Sleep(50);
                    DrainDispatcher();
                }
                bool clip = fromClip != null && fromClip.PixelWidth == annotated.PixelWidth
                            && fromClip.PixelHeight == annotated.PixelHeight;
                Report(sb, "clipboard: " + (clip ? "OK" : "FAIL")
                    + (fromClip == null ? "（回读为空）" : "（回读 " + fromClip.PixelWidth + "x" + fromClip.PixelHeight
                       + "，" + clipSw.ElapsedMilliseconds + " ms）"));

                // 6) 缩放 + 移动的几何一致性
                double w1 = pin.Width, h1 = pin.Height;
                double left1 = pin.Left, top1 = pin.Top;
                Report(sb, string.Format("pin initial: {0:0.##}x{1:0.##} at ({2:0.##},{3:0.##}), actual={4:0.##}x{5:0.##}",
                    w1, h1, left1, top1, pin.ActualWidth, pin.ActualHeight));

                pin.Width = w1 * 1.5;
                pin.Height = h1 * 1.5;
                pin.Left = left1 + 20;
                pin.Top = top1 + 20;
                Report(sb, string.Format("after direct resize: {0:0.##}x{1:0.##} at ({2:0.##},{3:0.##})",
                    pin.Width, pin.Height, pin.Left, pin.Top));
                DrainDispatcher();
                Report(sb, string.Format("after layout: {0:0.##}x{1:0.##} actual={2:0.##}x{3:0.##}",
                    pin.Width, pin.Height, pin.ActualWidth, pin.ActualHeight));

                // 还原尺寸后用缩放接口再测一次
                pin.Width = w1;
                pin.Height = h1;
                DrainDispatcher();
                double zoomCenterX = pin.Left + 10, zoomCenterY = pin.Top + 10;
                pin.ApplyZoomAt(2.0, new Point(zoomCenterX, zoomCenterY));
                Report(sb, string.Format("after zoom 2.0: {0:0.##}x{1:0.##} at ({2:0.##},{3:0.##}) expected width={4:0.##}",
                    pin.Width, pin.Height, pin.Left, pin.Top, (w1 - 30) * 2 + 30));
                DrainDispatcher();
                Report(sb, string.Format("after zoom layout: {0:0.##}x{1:0.##} actual={2:0.##}x{3:0.##}",
                    pin.Width, pin.Height, pin.ActualWidth, pin.ActualHeight));

                pin.Close();
                DrainDispatcher();

                // 7) 遮罩窗口的物理像素定位是否与显示器一致
                var cap = new CaptureController();
                cap.Begin();
                DrainDispatcher();
                foreach (var ov in cap.OverlaysForTest)
                {
                    var wr = ov.GetWindowRectForTest();
                    var mr = ov.MonitorRectForTest;
                    bool match = wr.Left == mr.Left && wr.Top == mr.Top && wr.Width == mr.Width && wr.Height == mr.Height;
                    Report(sb, string.Format("overlay win=({0},{1}) {2}x{3} monitor=({4},{5}) {6}x{7} match={8}",
                        wr.Left, wr.Top, wr.Width, wr.Height, mr.Left, mr.Top, mr.Width, mr.Height, match ? "YES" : "NO"));
                }
                cap.Cancel();
                DrainDispatcher();

                Report(sb, "result: OK");
            }
            catch (Exception ex)
            {
                Report(sb, "result: FAIL " + ex);
                Program.LogException(ex);
            }
            finally
            {
                File.WriteAllText(Path.Combine(OutDir, "uitest.log"), sb.ToString(), Encoding.UTF8);
                Application.Current.Shutdown();
            }
        }

        private static BitmapSource GrabScreenRegion(int w, int h)
        {
            var screen = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
            int x = screen.X + (screen.Width - w) / 2;
            int y = screen.Y + (screen.Height - h) / 2;
            using (var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
            {
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                    g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h), System.Drawing.CopyPixelOperation.SourceCopy);
                var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h),
                    System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                try
                {
                    var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, data.Scan0, data.Stride * h, data.Stride);
                    src.Freeze();
                    return src;
                }
                finally { bmp.UnlockBits(data); }
            }
        }

        private static void DrainDispatcher()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            System.Threading.Thread.Sleep(60);
        }
    }
}