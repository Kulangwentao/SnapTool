using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace SnapTool
{
    /// <summary>
    /// 常驻后台的壳：托盘图标 + 全局钩子 + 各项功能的分发。
    /// </summary>
    internal sealed class AppShell : IDisposable
    {
        private WinForms.NotifyIcon _tray;
        private MouseHook _hook;
        private CaptureController _capture;
        private bool _busy;
        private bool _captureForOcr;   // 本次框选是给 OCR 用的
        private IntPtr _iconHandle = IntPtr.Zero;
        private DispatcherTimer _watchdog;
        private volatile bool _disposed;

        public void Start()
        {
            try { ImageIO.CleanupTemp(TimeSpan.FromHours(6)); } catch { }

            CreateTray();
            Log.Info("托盘图标已创建");

            _hook = new MouseHook();
            _hook.CtrlRightClick += OnCtrlRightClick;
            _hook.MouseButtonDown += OnGlobalMouseButtonDown;
            _hook.EscapePressed += OnGlobalEscape;
            _hook.Install();
            Log.Info("全局钩子已安装");

            Log.Info("开机自启: " + (StartupManager.IsEnabled ? "已开启" : "未开启"));

            StartWatchdog();
            Log.Info("看门狗已启动（20 秒心跳 + 后台 5 秒探活）");
        }

        /// <summary>
        /// 定时给钩子线程发心跳：万一是被系统静默卸掉的，
        /// 钩子线程会自己重新装回来（见 MouseHook.HealthCheck）。
        ///
        /// 顺便干两件排查用的活：
        /// 1) 用 DispatcherTimer 的“实际间隔”测 UI 线程有没有被卡住——卡住时回调会被推迟，偏差就是卡顿时长；
        /// 2) 后台线程每 5 秒戳一次 UI 线程，超过 3 秒没响应就记一条日志，用来抓死锁。
        /// </summary>
        private void StartWatchdog()
        {
            var expected = DateTime.UtcNow.AddSeconds(20);

            _watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            _watchdog.Tick += (s, e) =>
            {
                // ① UI 线程卡顿检测：正常情况偏差只有几十毫秒
                var now = DateTime.UtcNow;
                double driftMs = (now - expected).TotalMilliseconds;
                if (driftMs > 1200)
                    Log.Warn(string.Format("UI 线程被卡住约 {0:F0} ms（看门狗心跳延迟）", driftMs));
                expected = now.AddSeconds(20);

                var hook = _hook;
                if (hook != null)
                {
                    try { hook.Ping(); } catch (Exception ex) { Log.Ex("钩子心跳失败", ex); }
                }

                // OCR 模型用完 90 秒没人再识别就释放，别一直占着内存
                try { OcrEngine.TryReleaseIdle(TimeSpan.FromSeconds(90)); } catch { }

                Log.Debug("看门狗心跳");
            };
            _watchdog.Start();

            StartUiProbe();
        }

        /// <summary>后台线程探测 UI 线程是否还有响应，专门抓“界面卡死不回来”的情况。</summary>
        private void StartUiProbe()
        {
            var worker = new Thread(() =>
            {
                bool reported = false;
                while (!_disposed)
                {
                    try
                    {
                        Thread.Sleep(5000);
                        if (_disposed) break;

                        var app = Application.Current;
                        if (app == null) break;

                        var sw = Stopwatch.StartNew();
                        var op = app.Dispatcher.InvokeAsync(new Action(() => { }));
                        // 注意：DispatcherOperation.Wait 返回的是状态枚举，不是 bool
                        var status = op.Wait(TimeSpan.FromSeconds(3));
                        bool ok = status == DispatcherOperationStatus.Completed;
                        sw.Stop();

                        if (!ok)
                        {
                            if (!reported)
                            {
                                Log.Warn("UI 线程超过 3 秒无响应（可能死锁），已持续探测中");
                                reported = true;
                            }
                        }
                        else
                        {
                            if (reported) Log.Info("UI 线程已恢复响应");
                            reported = false;
                            if (sw.ElapsedMilliseconds > 800)
                                Log.Warn("UI 线程响应缓慢: " + sw.ElapsedMilliseconds + " ms");
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Debug("UI 探测线程异常: " + ex.Message);
                        try { Thread.Sleep(5000); } catch { }
                    }
                }
            });
            worker.IsBackground = true;
            worker.Name = "SnapTool.UiProbe";
            worker.Start();
        }

        // 面板不抢焦点，所以由全局钩子负责“点外面 / 按 Esc”关闭
        private void OnGlobalMouseButtonDown(int x, int y)
        {
            var menu = FunctionMenuWindow.Current;
            if (menu == null || menu.IsFresh) return;
            if (!menu.ContainsScreenPoint(x, y)) menu.Dismiss();
        }

        private void OnGlobalEscape()
        {
            var menu = FunctionMenuWindow.Current;
            if (menu != null && !menu.IsFresh) menu.Dismiss();
        }

        // ---------- 托盘 ----------

        private void CreateTray()
        {
            _tray = new WinForms.NotifyIcon
            {
                Icon = BuildIcon(),
                Text = "SnapTool —— Ctrl + 鼠标右键 打开功能菜单",
                Visible = true
            };

            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("截图", null, (s, e) => StartCapture(false));
            menu.Items.Add("OCR 识别文字", null, (s, e) => StartCapture(true));
            menu.Items.Add(new WinForms.ToolStripSeparator());

            var autoStart = new WinForms.ToolStripMenuItem("开机自动启动")
            {
                CheckOnClick = true,
                Checked = StartupManager.IsEnabled
            };
            autoStart.CheckedChanged += (s, e) =>
            {
                try
                {
                    StartupManager.SetEnabled(autoStart.Checked);
                    Log.Info("开机自启已" + (autoStart.Checked ? "开启" : "关闭"));
                }
                catch (Exception ex)
                {
                    Log.Ex("设置开机启动失败", ex);
                    WinForms.MessageBox.Show("设置开机启动失败：" + ex.Message);
                }
            };
            menu.Items.Add(autoStart);

            menu.Items.Add("打开截图目录", null, (s, e) =>
            {
                try { Process.Start("explorer.exe", ImageIO.DefaultFolder); }
                catch (Exception ex) { Log.Ex("打开截图目录失败", ex); }
            });

            // 排查卡顿/自动退出时，用户只要点这里就能把日志目录打开，方便打包发出来
            menu.Items.Add("查看运行日志", null, (s, e) => OpenLogFolder());

            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("关于 SnapTool（v" + AppInfo.Version + "）", null, (s, e) => ShowAbout());
            menu.Items.Add("退出", null, (s, e) => Shutdown());

            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (s, e) => StartCapture(false);
        }

        /// <summary>打开日志目录，方便用户取出日志发来分析。</summary>
        private void OpenLogFolder()
        {
            try
            {
                Log.Info("用户从托盘打开了日志目录");
                // 先选中今天的日志文件，用户一眼就能找到
                string file = Log.CurrentFile;
                if (!string.IsNullOrEmpty(file) && System.IO.File.Exists(file))
                    Process.Start("explorer.exe", "/select,\"" + file + "\"");
                else
                    Process.Start("explorer.exe", Log.Dir);
            }
            catch (Exception ex)
            {
                Log.Ex("打开日志目录失败", ex);
            }
        }

        /// <summary>弹出「关于」窗口，显示版本号等信息（单实例，重复点只激活已有窗口）。</summary>
        private void ShowAbout()
        {
            try
            {
                Log.Info("用户从托盘打开了关于窗口（v" + AppInfo.Version + "）");
                AboutWindow.ShowAbout();
            }
            catch (Exception ex)
            {
                Log.Ex("打开关于窗口失败", ex);
            }
        }

        /// <summary>
        /// 托盘图标直接取 exe 里嵌入的那个（assets\SnapTool.ico），保证托盘、任务栏、资源管理器一致。
        /// 万一取不到（比如 exe 被移动/权限异常），退回画一个兜底图标。
        /// </summary>
        private Drawing.Icon BuildIcon()
        {
            try
            {
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                var ico = Drawing.Icon.ExtractAssociatedIcon(exe);
                if (ico != null) return ico;
            }
            catch { }

            using (var bmp = new Drawing.Bitmap(32, 32))
            using (var g = Drawing.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Drawing.Color.Transparent);
                using (var bg = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 30, 30, 34)))
                    g.FillEllipse(bg, 1, 1, 30, 30);

                using (var pen = new Drawing.Pen(Drawing.Color.FromArgb(255, 47, 168, 255), 2.2f))
                {
                    g.DrawLines(pen, new[] { new Drawing.Point(8, 13), new Drawing.Point(8, 8), new Drawing.Point(13, 8) });
                    g.DrawLines(pen, new[] { new Drawing.Point(19, 8), new Drawing.Point(24, 8), new Drawing.Point(24, 13) });
                    g.DrawLines(pen, new[] { new Drawing.Point(24, 19), new Drawing.Point(24, 24), new Drawing.Point(19, 24) });
                    g.DrawLines(pen, new[] { new Drawing.Point(13, 24), new Drawing.Point(8, 24), new Drawing.Point(8, 19) });
                }

                _iconHandle = bmp.GetHicon();
                return Drawing.Icon.FromHandle(_iconHandle);
            }
        }

        // ---------- 触发 ----------

        private void OnCtrlRightClick()
        {
            if (_busy)
            {
                Log.Debug("Ctrl+右键：正在处理上一次操作，忽略");
                return;
            }
            Log.Debug("Ctrl+右键：弹出功能菜单");
            FunctionMenuWindow.ShowAtCursor(() => StartCapture(false), () => StartCapture(true));
        }

        /// <summary>开始框选。forOcr 为 true 时识别完成走文字窗口，否则走贴图。</summary>
        private void StartCapture(bool forOcr)
        {
            if (_busy) return;
            _busy = true;
            _captureForOcr = forOcr;
            if (_hook != null) _hook.IsEnabled = false;

            Log.Info((forOcr ? "开始 OCR 框选" : "开始截图框选"));

            // 等菜单窗口真正从屏幕上消失，再抓屏，否则会把菜单自己也截进去
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                _capture = new CaptureController();
                _capture.Finished += OnCaptured;
                _capture.Cancelled += OnCaptureCancelled;
                try
                {
                    _capture.Begin();
                }
                catch (Exception ex)
                {
                    Log.Ex("启动抓屏失败", ex);
                    OnCaptureCancelled();
                    MessageBox.Show("截图失败：" + ex.Message, "SnapTool");
                }
            };
            timer.Start();
        }

        private void OnCaptured(System.Windows.Media.Imaging.BitmapSource image, System.Windows.Rect screenRect)
        {
            _busy = false;
            if (_hook != null) _hook.IsEnabled = true;
            _capture = null;

            Log.Info(string.Format("框选完成: 图像 {0}x{1}，屏幕位置 {2:F0},{3:F0}",
                image.PixelWidth, image.PixelHeight, screenRect.X, screenRect.Y));

            if (_captureForOcr)
            {
                _captureForOcr = false;
                StartOcr(image);
                return;
            }

            try
            {
                var sw = Stopwatch.StartNew();
                var pin = new PinWindow(image, screenRect);
                long ctorMs = sw.ElapsedMilliseconds;

                sw.Restart();
                pin.Closed += (s, e) => MemoryTrim.Schedule();
                pin.Show();
                long showMs = sw.ElapsedMilliseconds;

                sw.Restart();
                pin.Activate();
                long actMs = sw.ElapsedMilliseconds;

                Log.Info(string.Format("贴图窗口已打开（构造 {0} ms / Show {1} ms / Activate {2} ms）",
                    ctorMs, showMs, actMs));
            }
            catch (Exception ex)
            {
                Log.Fatal("打开贴图窗口失败", ex);
            }
        }

        /// <summary>
        /// OCR：先把窗口弹出来显示"正在识别"，识别在后台线程做，
        /// 完了再回主线程填文字，避免界面卡住。
        /// </summary>
        private void StartOcr(System.Windows.Media.Imaging.BitmapSource image)
        {
            try
            {
                var win = OcrResultWindow.GetOrCreate();
                win.SetPending("正在识别…");
                win.Show();
                win.BringToFront();
            }
            catch (Exception ex)
            {
                Log.Fatal("打开 OCR 结果窗口失败", ex);
                return;
            }

            Log.Info("OCR 开始（后台线程）");
            var watch = Stopwatch.StartNew();

            System.Threading.Tasks.Task.Run(() =>
            {
                OcrOutcome outcome = null;
                string error = null;
                try
                {
                    outcome = OcrEngine.Recognize(image);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    Log.Ex("OCR 识别失败（耗时 " + watch.ElapsedMilliseconds + " ms）", ex);
                }

                long elapsed = watch.ElapsedMilliseconds;
                if (outcome != null)
                    Log.Info(string.Format("OCR 完成: {0} 行，耗时 {1} ms（引擎内 {2} ms）",
                        outcome.Lines.Count, elapsed, outcome.ElapsedMs));

                var dispatcher = Application.Current.Dispatcher;
                if (dispatcher == null) return;
                dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        var w = OcrResultWindow.GetOrCreate();
                        if (outcome != null) w.SetResult(outcome);
                        else w.SetError("识别失败：" + (error ?? "未知错误"));
                        w.BringToFront();
                        MemoryTrim.Schedule();
                    }
                    catch (Exception ex)
                    {
                        Log.Fatal("回填 OCR 结果失败", ex);
                    }
                }));
            });
        }

        private void OnCaptureCancelled()
        {
            Log.Info("框选已取消");
            _busy = false;
            _captureForOcr = false;
            if (_hook != null) _hook.IsEnabled = true;
            _capture = null;
            MemoryTrim.Schedule();
        }

        private void Shutdown()
        {
            Log.Info("用户从托盘菜单选择退出");
            Dispose();
            Application.Current.Shutdown();
        }

        public void Dispose()
        {
            _disposed = true;
            // 退出前给异步剪贴板一点时间，避免"复制完立刻退出"丢图
            try { ClipboardService.Flush(1500); } catch { }
            if (_hook != null)
            {
                _hook.Dispose();
                _hook = null;
                Log.Info("全局钩子已卸载");
            }
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
                _tray = null;
            }
            if (_iconHandle != IntPtr.Zero)
            {
                DestroyIcon(_iconHandle);
                _iconHandle = IntPtr.Zero;
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);
    }

    /// <summary>
    /// 空闲时回收一次内存。
    ///
    /// 注意：这里**不再调用 EmptyWorkingSet**。之前那一版会把工作集强行压到 1 MB，
    /// 表面上"内存很小"，但用户下一次拖动贴图 / 打开窗口时，上百万个页面要重新从
    /// 页面文件读回来，界面就会卡 2~3 秒——正是"截图后拖动很卡"的直接原因。
    /// 现在只做 GC，且放到后台线程，不占 UI 线程。
    /// </summary>
    internal static class MemoryTrim
    {
        private static DispatcherTimer _timer;

        /// <summary>延迟若干秒再回收，避免用户连续操作时反复触发。</summary>
        public static void Schedule(int delayMs = 2500)
        {
            if (_timer != null) _timer.Stop();
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(delayMs) };
            _timer.Tick += (s, e) =>
            {
                _timer.Stop();
                Trim();
            };
            _timer.Start();
        }

        private static void Trim()
        {
            // GC 放到后台线程：UI 线程上一秒都不停
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    Log.Resource("内存回收后");
                }
                catch (Exception ex)
                {
                    Log.Debug("内存回收失败: " + ex.Message);
                }
            });
        }
    }

    /// <summary>HKCU 下的开机自启项。</summary>
    internal static class StartupManager
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "SnapTool";

        public static bool IsEnabled
        {
            get
            {
                try
                {
                    using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
                    {
                        return key != null && key.GetValue(ValueName) != null;
                    }
                }
                catch { return false; }
            }
        }

        public static void SetEnabled(bool enabled)
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (key == null) return;
                if (enabled)
                {
                    string exe = System.Reflection.Assembly.GetEntryAssembly().Location;
                    key.SetValue(ValueName, "\"" + exe + "\"");
                }
                else
                {
                    key.DeleteValue(ValueName, false);
                }
            }
        }
    }
}