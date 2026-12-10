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

        public void Start()
        {
            try { ImageIO.CleanupTemp(TimeSpan.FromHours(6)); } catch { }

            CreateTray();
            _hook = new MouseHook();
            _hook.CtrlRightClick += OnCtrlRightClick;
            _hook.MouseButtonDown += OnGlobalMouseButtonDown;
            _hook.EscapePressed += OnGlobalEscape;
            _hook.Install();

            StartWatchdog();
        }

        /// <summary>
        /// 定时给钩子线程发心跳：万一是被系统静默卸掉的，
        /// 钩子线程会自己重新装回来（见 MouseHook.HealthCheck）。
        /// </summary>
        private void StartWatchdog()
        {
            _watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            _watchdog.Tick += (s, e) =>
            {
                var hook = _hook;
                if (hook != null)
                {
                    try { hook.Ping(); } catch { }
                }

                // OCR 模型用完 90 秒没人再识别就释放，别一直占着内存
                try { OcrEngine.TryReleaseIdle(TimeSpan.FromSeconds(90)); } catch { }
            };
            _watchdog.Start();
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
                try { StartupManager.SetEnabled(autoStart.Checked); }
                catch (Exception ex) { WinForms.MessageBox.Show("设置开机启动失败：" + ex.Message); }
            };
            menu.Items.Add(autoStart);

            menu.Items.Add("打开截图目录", null, (s, e) =>
            {
                try { Process.Start("explorer.exe", ImageIO.DefaultFolder); } catch { }
            });

            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("退出", null, (s, e) => Shutdown());

            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (s, e) => StartCapture(false);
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
            if (_busy) return;
            FunctionMenuWindow.ShowAtCursor(() => StartCapture(false), () => StartCapture(true));
        }

        /// <summary>开始框选。forOcr 为 true 时识别完成走文字窗口，否则走贴图。</summary>
        private void StartCapture(bool forOcr)
        {
            if (_busy) return;
            _busy = true;
            _captureForOcr = forOcr;
            if (_hook != null) _hook.IsEnabled = false;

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

            if (_captureForOcr)
            {
                _captureForOcr = false;
                StartOcr(image);
                return;
            }

            var pin = new PinWindow(image, screenRect);
            pin.Closed += (s, e) => MemoryTrim.Schedule();
            pin.Show();
            pin.Activate();
        }

        /// <summary>
        /// OCR：先把窗口弹出来显示"正在识别"，识别在后台线程做，
        /// 完了再回主线程填文字，避免界面卡住。
        /// </summary>
        private void StartOcr(System.Windows.Media.Imaging.BitmapSource image)
        {
            var win = OcrResultWindow.GetOrCreate();
            win.SetPending("正在识别…");
            win.Show();
            win.BringToFront();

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
                    Program.Log(ex);
                }

                var dispatcher = Application.Current.Dispatcher;
                dispatcher.BeginInvoke(new Action(() =>
                {
                    var w = OcrResultWindow.GetOrCreate();
                    if (outcome != null) w.SetResult(outcome);
                    else w.SetError("识别失败：" + (error ?? "未知错误"));
                    w.BringToFront();
                    MemoryTrim.Schedule();
                }));
            });
        }

        private void OnCaptureCancelled()
        {
            _busy = false;
            _captureForOcr = false;
            if (_hook != null) _hook.IsEnabled = true;
            _capture = null;
            MemoryTrim.Schedule();
        }

        private void Shutdown()
        {
            Dispose();
            Application.Current.Shutdown();
        }

        public void Dispose()
        {
            if (_hook != null)
            {
                _hook.Dispose();
                _hook = null;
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
    /// 空闲时回收一次内存。WPF 加载后工作集会涨到 100MB 以上，
    /// 关窗后主动 GC + 清空工作集，可以把常驻占用压回几十兆。
    /// </summary>
    internal static class MemoryTrim
    {
        private static DispatcherTimer _timer;

        [System.Runtime.InteropServices.DllImport("psapi.dll")]
        private static extern bool EmptyWorkingSet(IntPtr hProcess);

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
            try
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                using (var p = Process.GetCurrentProcess())
                    EmptyWorkingSet(p.Handle);
            }
            catch { }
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