using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace SnapTool
{
    internal static class Program
    {
        private static Mutex _instanceMutex;

        [STAThread]
        private static void Main(string[] args)
        {
            bool selfTest = false;
            bool uiTest = false;
            bool ocrTest = false;
            bool aboutPreview = false;
            foreach (var a in args)
            {
                if (string.Equals(a, "--selftest", StringComparison.OrdinalIgnoreCase)) selfTest = true;
                if (string.Equals(a, "--uitest", StringComparison.OrdinalIgnoreCase)) uiTest = true;
                if (string.Equals(a, "--ocrtest", StringComparison.OrdinalIgnoreCase)) ocrTest = true;
                if (string.Equals(a, "--about", StringComparison.OrdinalIgnoreCase)) aboutPreview = true;
            }

            // 日志要在最前面初始化：之后任何一步出问题（含启动阶段崩溃）都能留下痕迹。
            // 日志默认就写在程序自己所在的目录（不在程序目录不可写时才退回 %LOCALAPPDATA%\SnapTool\logs）。
            Log.Init(ocrTest ? "命令行自检 --ocrtest"
                   : selfTest ? "命令行自检 --selftest"
                   : uiTest ? "界面自检 --uitest"
                   : aboutPreview ? "预览关于窗口 --about"
                   : "正常启动（" + (args.Length == 0 ? "无参数" : string.Join(" ", args)) + "）");

            // --about：只弹「关于」窗口，用于验证版本号显示，不装托盘、不装钩子
            if (aboutPreview)
            {
                var previewApp = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                previewApp.Startup += (s, e) => AboutWindow.ShowAbout();
                previewApp.Run();
                Log.Shutdown("关于窗口预览结束");
                return;
            }

            if (ocrTest)
            {
                try { OcrTest.Run(); }
                catch (Exception ex) { Log.Fatal("--ocrtest 崩溃", ex); }
                Log.Shutdown("自检结束");
                return;
            }

            if (selfTest)
            {
                try { TestHarness.RunHeadless(); }
                catch (Exception ex) { Log.Fatal("--selftest 崩溃", ex); }
                Log.Shutdown("自检结束");
                return;
            }

            if (!uiTest)
            {
                bool created;
                _instanceMutex = new Mutex(true, "SnapTool.SingleInstance", out created);
                if (!created)
                {
                    Log.Info("已有实例在运行，本次启动直接退出（单实例保护）");
                    Log.Shutdown("重复启动");
                    return;
                }
            }

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

            // 所有“没被接住的异常”都往日志里写，这是排查莫名退出的主要线索
            app.DispatcherUnhandledException += (s, e) =>
            {
                Log.Fatal("界面线程未处理异常（已被拦截，程序继续运行）", e.Exception);
                e.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                Log.Fatal("未处理异常（进程即将结束, IsTerminating=" + e.IsTerminating + "）",
                          e.ExceptionObject as Exception);
                Log.Shutdown("未处理异常导致退出");
            };
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                // 后台任务里没 await 的异常，不记录的话完全看不到
                Log.Ex("后台任务异常（未被观察）", e.Exception);
                e.SetObserved();
            };
            AppDomain.CurrentDomain.ProcessExit += (s, e) => Log.Shutdown("进程退出事件");

            if (uiTest)
            {
                app.Startup += (s, e) =>
                {
                    Log.Info("进入界面自检");
                    TestHarness.RunUi();
                };
                app.Exit += (s, e) => Log.Shutdown("界面自检结束");
                app.Run();
                return;
            }

            var shell = new AppShell();
            app.Startup += (s, e) =>
            {
                Log.Info("界面框架已启动，开始初始化托盘与钩子");
                shell.Start();
                Log.Info("初始化完成，等待 Ctrl+右键");
            };
            app.Exit += (s, e) =>
            {
                shell.Dispose();
                Log.Shutdown("主循环结束");
            };
            app.Run();
        }

        /// <summary>兼容旧调用点：把异常写进统一日志。</summary>
        internal static void LogException(Exception ex)
        {
            if (ex == null) return;
            Log.Ex("捕获到异常", ex);
        }
    }
}
