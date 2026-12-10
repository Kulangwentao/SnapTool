using System;
using System.Threading;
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
            foreach (var a in args)
            {
                if (string.Equals(a, "--selftest", StringComparison.OrdinalIgnoreCase)) selfTest = true;
                if (string.Equals(a, "--uitest", StringComparison.OrdinalIgnoreCase)) uiTest = true;
                if (string.Equals(a, "--ocrtest", StringComparison.OrdinalIgnoreCase)) ocrTest = true;
            }

            if (ocrTest)
            {
                OcrTest.Run();
                return;
            }

            if (selfTest)
            {
                TestHarness.RunHeadless();
                return;
            }

            if (!uiTest)
            {
                bool created;
                _instanceMutex = new Mutex(true, "SnapTool.SingleInstance", out created);
                if (!created) return; // 已经在运行
            }

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                Log(e.Exception);
                e.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log(e.ExceptionObject as Exception);

            if (uiTest)
            {
                app.Startup += (s, e) => TestHarness.RunUi();
                app.Run();
                return;
            }

            var shell = new AppShell();
            app.Startup += (s, e) => shell.Start();
            app.Exit += (s, e) => shell.Dispose();
            app.Run();
        }

        internal static void Log(Exception ex)
        {
            if (ex == null) return;
            try
            {
                var dir = ImageIO.TempFolder;
                var path = System.IO.Path.Combine(dir, "error.log");
                System.IO.File.AppendAllText(path,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + ex + Environment.NewLine + Environment.NewLine);
            }
            catch { }
        }
    }
}