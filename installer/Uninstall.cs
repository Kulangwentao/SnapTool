// SnapTool 卸载程序
// 编译：csc /target:winexe /codepage:65001 /win32icon:assets\SnapTool.ico installer\Uninstall.cs
// 说明：
//   1. 安装时由安装程序一起放进安装目录，卸载信息指向它，所以“应用和功能”里能正常卸载。
//   2. 只删自己装进去的东西：程序文件、快捷方式、开机启动项、卸载登记。
//      用户自己截的图（图片\SnapTool截图）不会被删。
//   3. 支持静默卸载：Uninstall.exe /S
//   4. 卸载程序自己也在安装目录里，没法删自己，所以删不掉目录时会复制一份到临时目录，
//      由临时副本把整个目录删干净，自身残留登记为重启后删除。
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SnapToolUninstall
{
    internal static class Program
    {
        private const string AppName = "SnapTool";
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "SnapTool";
        private const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SnapTool";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileExW(string existing, string newName, int flags);

        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool silent = false;
            string dir = null;
            foreach (string a in args)
            {
                string s = a.Trim();
                if (s.Equals("/S", StringComparison.OrdinalIgnoreCase)) silent = true;
                else if (s.StartsWith("/FROM=", StringComparison.OrdinalIgnoreCase)) dir = s.Substring(6).Trim('"');
            }
            if (string.IsNullOrEmpty(dir)) dir = Path.GetDirectoryName(Application.ExecutablePath);

            // 临时副本模式：只负责把目录删干净，不再弹窗、不再重复清注册表
            if (dir != null && args.Length > 0 && Array.Exists(args, x => x.StartsWith("/FROM=", StringComparison.OrdinalIgnoreCase)))
            {
                CleanupDirectory(dir, silent ? null : (Action<string>)(m => { }));
                DeleteSelfLater();
                return;
            }

            if (!silent)
            {
                DialogResult r = MessageBox.Show(
                    "确定要卸载 " + AppName + " 吗？\r\n\r\n" +
                    "程序目录：" + dir + "\r\n" +
                    "已保存的截图不会被删除。",
                    "卸载 " + AppName,
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                if (r != DialogResult.OK) return;
            }

            string error = DoUninstall(dir, silent);
            if (!silent)
            {
                if (error == null)
                    MessageBox.Show("已卸载 " + AppName + "。", AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                else
                    MessageBox.Show("卸载时遇到问题：\r\n\r\n" + error +
                        "\r\n\r\n可以手动删除目录：" + dir, AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>执行卸载，返回 null 表示顺利，否则返回错误描述。</summary>
        private static string DoUninstall(string dir, bool silent)
        {
            // 1. 结束进程
            foreach (Process p in Process.GetProcessesByName(AppName))
            {
                try { p.Kill(); p.WaitForExit(3000); } catch { }
            }
            Thread.Sleep(300);

            // 2. 快捷方式
            TryDelete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"));
            string smFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName);
            TryDelete(Path.Combine(smFolder, AppName + ".lnk"));
            try { if (Directory.Exists(smFolder)) Directory.Delete(smFolder, true); } catch { }

            // 3. 开机启动项与卸载登记
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                    if (key != null) key.DeleteValue(RunValueName, false);
            }
            catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKeyPath, false); } catch { }

            // 4. 先尽力删（除自己以外的文件），删不掉目录就交给临时副本
            CleanupDirectory(dir, null);

            if (!Directory.Exists(dir)) return null;

            // 目录还在：多半是自己这个 exe 还在里面，复制一份到临时目录继续
            try
            {
                string tempCopy = Path.Combine(Path.GetTempPath(),
                    "SnapTool-uninstall-" + Guid.NewGuid().ToString("N") + ".exe");
                File.Copy(Application.ExecutablePath, tempCopy, true);
                Process.Start(new ProcessStartInfo(tempCopy)
                {
                    Arguments = "/S /FROM=\"" + dir + "\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                return null;
            }
            catch (Exception ex)
            {
                DeleteOnReboot(dir);
                return ex.Message;
            }
        }

        /// <summary>删除目录内所有内容（跳过正在运行的这个 exe）。</summary>
        private static void CleanupDirectory(string dir, Action<string> log)
        {
            string self = Application.ExecutablePath;
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    if (string.Equals(file, self, StringComparison.OrdinalIgnoreCase)) continue;
                    for (int i = 0; i < 3; i++)   // 偶发占用，重试几次
                    {
                        try { File.Delete(file); break; }
                        catch { Thread.Sleep(150); }
                    }
                }
                foreach (string sub in Directory.GetDirectories(dir, "*", SearchOption.AllDirectories))
                {
                    try { Directory.Delete(sub, true); } catch { }
                }
                // 目录为空时顺手删掉（自己还在里面就删不掉，会走临时副本）
                try { Directory.Delete(dir, false); } catch { }
            }
            catch { }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        /// <summary>把当前 exe 登记为重启后删除（正在运行的 exe 无法立即删）。</summary>
        private static void DeleteSelfLater()
        {
            try
            {
                string self = Application.ExecutablePath;
                // 若是临时副本，重启后删它；若是安装目录里的原件，目录已被删则无需处理
                if (self.IndexOf(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase) >= 0)
                    MoveFileExW(self, null, 0x4 /*DELAY_UNTIL_REBOOT*/);
            }
            catch { }
        }

        private static void DeleteOnReboot(string dir)
        {
            try { MoveFileExW(dir, null, 0x4 /*DELAY_UNTIL_REBOOT*/); } catch { }
        }
    }
}