using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace SnapTool
{
    /// <summary>
    /// 全局低级输入钩子：
    /// 1) 拦截 Ctrl + 鼠标右键，弹出功能面板，并吞掉这次右键；
    /// 2) 面板显示期间，报告任意鼠标按下（用于点击外部关闭）和 Esc（用于取消）。
    ///
    /// 钩子跑在一条独立的后台线程上（带自己的消息循环），不占用 UI 线程。
    /// 这一点很关键：低级钩子的回调必须在极短时间内返回（Windows 默认只等约 300ms），
    /// 超时 Windows 会直接把钩子卸掉，而且不会通知你——表现就是"程序还活着，
    /// 但 Ctrl+右键再也不响应"。把钩子挂在 UI 线程上时，截图 / 建窗口 / GC 卡一下就会触发这种静默卸载。
    /// </summary>
    internal sealed class MouseHook : IDisposable
    {
        private static readonly IntPtr Swallow = new IntPtr(1);
        private const int WM_HEALTH = Native.WM_APP + 1;   // 让钩子线程做一次自检

        private readonly Native.LowLevelMouseProc _mouseProc;
        private readonly Native.LowLevelKeyboardProc _keyProc;
        private IntPtr _mouseHook = IntPtr.Zero;
        private IntPtr _keyHook = IntPtr.Zero;
        private bool _swallowRightUp;
        private DateTime _lastFire = DateTime.MinValue;

        private Thread _thread;
        private uint _threadId;
        private volatile bool _enabled = true;
        private long _lastEventTicks;      // 最近一次收到鼠标事件的时刻（Environment.TickCount 基准）
        private bool _disposed;

        /// <summary>Ctrl + 右键按下时触发（已切回 UI 线程）。</summary>
        public event Action CtrlRightClick;

        /// <summary>任意鼠标按键按下，参数为物理屏幕坐标。</summary>
        public event Action<int, int> MouseButtonDown;

        /// <summary>Esc 按下。</summary>
        public event Action EscapePressed;

        public MouseHook()
        {
            _mouseProc = MouseCallback;
            _keyProc = KeyboardCallback;
            _lastEventTicks = Environment.TickCount;
        }

        /// <summary>为 false 时钩子依然安装，但不再响应（截图过程中用）。</summary>
        public bool IsEnabled
        {
            get { return _enabled; }
            set { _enabled = value; }
        }

        // ---------- 安装 / 卸载 ----------

        public void Install()
        {
            if (_disposed || _thread != null) return;

            _thread = new Thread(HookThreadProc)
            {
                IsBackground = true,
                Name = "SnapTool.Hook"
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        private void HookThreadProc()
        {
            _threadId = Native.GetCurrentThreadId();
            _lastEventTicks = Environment.TickCount;
            InstallHooksCore();

            Native.MSG msg;
            while (Native.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == WM_HEALTH)
                {
                    HealthCheck();
                    continue;
                }
                if (msg.message == Native.WM_QUIT) break;

                Native.TranslateMessage(ref msg);
                Native.DispatchMessage(ref msg);
            }

            UninstallHooksCore();
            _threadId = 0;
        }

        private void InstallHooksCore()
        {
            if (_mouseHook == IntPtr.Zero)
            {
                _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, IntPtr.Zero, 0);
                if (_mouseHook == IntPtr.Zero)
                {
                    Log("安装鼠标钩子失败，错误码 " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                }
            }
            if (_keyHook == IntPtr.Zero)
            {
                _keyHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _keyProc, IntPtr.Zero, 0);
                if (_keyHook == IntPtr.Zero)
                {
                    Log("安装键盘钩子失败，错误码 " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                }
            }
        }

        private void UninstallHooksCore()
        {
            if (_mouseHook != IntPtr.Zero)
            {
                Native.UnhookWindowsHookEx(_mouseHook);
                _mouseHook = IntPtr.Zero;
            }
            if (_keyHook != IntPtr.Zero)
            {
                Native.UnhookWindowsHookEx(_keyHook);
                _keyHook = IntPtr.Zero;
            }
        }

        /// <summary>由 UI 线程定时调用：让钩子线程检查一下自己是否还活着。</summary>
        public void Ping()
        {
            if (_threadId != 0)
                Native.PostThreadMessage(_threadId, WM_HEALTH, IntPtr.Zero, IntPtr.Zero);
        }

        /// <summary>
        /// 自检：如果一段时间内一个鼠标事件都没收到（正常使用电脑不可能这样），
        /// 说明钩子被系统悄悄卸掉了，重新装一次。
        /// </summary>
        private void HealthCheck()
        {
            // 句柄丢了（安装失败）也要补装
            if (_mouseHook == IntPtr.Zero || _keyHook == IntPtr.Zero)
            {
                UninstallHooksCore();
                InstallHooksCore();
                Interlocked.Exchange(ref _lastEventTicks, Environment.TickCount);
                return;
            }

            unchecked
            {
                int idle = Environment.TickCount - (int)Interlocked.Read(ref _lastEventTicks);
                if (idle < 0) idle = 0;                      // TickCount 回绕保护
                if (idle < 120000) return;                    // 2 分钟内有事件，视为正常
            }

            Log("钩子长时间无事件，尝试重新安装");
            UninstallHooksCore();
            InstallHooksCore();
            Interlocked.Exchange(ref _lastEventTicks, Environment.TickCount);
        }

        private static void Log(string text)
        {
            try
            {
                string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SnapTool");
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "hook.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + text + "\r\n");
            }
            catch { }
        }

        // ---------- 回调 ----------

        private static void Post(Action action)
        {
            var app = Application.Current;
            if (app == null) return;
            app.Dispatcher.BeginInvoke(DispatcherPriority.Send, action);
        }

        private IntPtr MouseCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0)
                {
                    // 记录"钩子还活着"的心跳，任何鼠标消息都算
                    Interlocked.Exchange(ref _lastEventTicks, Environment.TickCount);

                    int msg = wParam.ToInt32();

                    if (msg == Native.WM_RBUTTONDOWN && _enabled && Native.IsCtrlDown())
                    {
                        // 250ms 内只响应一次，避免按键抖动造成重复弹窗
                        if ((DateTime.UtcNow - _lastFire).TotalMilliseconds > 250)
                        {
                            _lastFire = DateTime.UtcNow;
                            _swallowRightUp = true;
                            var handler = CtrlRightClick;
                            if (handler != null) Post(handler);
                        }
                        return Swallow; // 吞掉，底层程序收不到这次右键
                    }

                    if (msg == Native.WM_RBUTTONUP && _swallowRightUp)
                    {
                        _swallowRightUp = false;
                        return Swallow;
                    }

                    if (msg == Native.WM_LBUTTONDOWN || msg == Native.WM_RBUTTONDOWN)
                    {
                        var handler = MouseButtonDown;
                        if (handler != null)
                        {
                            var info = (Native.MSLLHOOKSTRUCT)System.Runtime.InteropServices.Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                            int x = info.pt.X, y = info.pt.Y;
                            Post(() => handler(x, y));
                        }
                    }
                }
            }
            catch
            {
                // 钩子回调里绝不能抛异常
            }
            return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private IntPtr KeyboardCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0)
                {
                    int msg = wParam.ToInt32();
                    if (msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN)
                    {
                        var info = (Native.KBDLLHOOKSTRUCT)System.Runtime.InteropServices.Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
                        if (info.vkCode == Native.VK_ESCAPE)
                        {
                            var handler = EscapePressed;
                            if (handler != null) Post(handler);
                        }
                    }
                }
            }
            catch { }
            return Native.CallNextHookEx(_keyHook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            uint tid = _threadId;
            if (tid != 0)
                Native.PostThreadMessage(tid, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);

            var t = _thread;
            if (t != null && !t.Join(1000))
            {
                // 线程没退出就强行卸钩子，保证不留悬空句柄
                UninstallHooksCore();
            }
            _thread = null;
        }
    }
}