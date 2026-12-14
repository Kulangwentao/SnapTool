// SnapTool 安装程序
// 编译：csc /target:winexe /codepage:65001 /win32icon:assets\SnapTool.ico
//            /resource:installer\payload.zip,payload.zip installer\Setup.cs
// 说明：
//   1. 安装包本体就是一个 exe，要装的文件（exe、models、lib、README、卸载程序）全部打包成
//      payload.zip 塞进资源里，运行时解压，所以不需要额外的打包工具。
//   2. 只写 HKCU（当前用户），不碰系统目录，因此默认不需要管理员权限。
//   3. 支持静默安装：SnapToolSetup.exe /S /D=D:\Tools\SnapTool
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SnapToolSetup
{
    internal static class Program
    {
        internal const string AppName = "SnapTool";
        internal const string AppVersion = "2.1.2";
        internal const string Publisher = "Kulangwentao";
        internal const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        internal const string RunValueName = "SnapTool";
        internal const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SnapTool";

        /// <summary>默认装到当前用户的 AppData，避免 Program Files 的权限问题。</summary>
        internal static string DefaultDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    @"Programs\SnapTool");
            }
        }

        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string dir = DefaultDir;
            bool silent = false;
            foreach (string a in args)
            {
                string s = a.Trim();
                if (s.StartsWith("/D=", StringComparison.OrdinalIgnoreCase))
                    dir = s.Substring(3).Trim('"');
                else if (s.Equals("/S", StringComparison.OrdinalIgnoreCase))
                    silent = true;
            }

            if (silent)
            {
                try
                {
                    Installer.Install(dir, true, true, false, null);
                    Environment.Exit(0);
                }
                catch (Exception ex)
                {
                    File.AppendAllText(Path.Combine(Path.GetTempPath(), "SnapTool-setup.log"),
                        DateTime.Now + " 静默安装失败: " + ex + Environment.NewLine);
                    Environment.Exit(1);
                }
            }

            Application.Run(new SetupForm(dir));
        }
    }

    /// <summary>安装界面。</summary>
    internal sealed class SetupForm : Form
    {
        private readonly TextBox _dirBox;
        private readonly CheckBox _desktop;
        private readonly CheckBox _autoStart;
        private readonly CheckBox _launch;
        private readonly ProgressBar _bar;
        private readonly Label _status;
        private readonly Button _install;
        private readonly Button _cancel;
        private volatile bool _running;

        internal SetupForm(string defaultDir)
        {
            Text = Program.AppName + " " + Program.AppVersion + " 安装";
            Font = new Font("Microsoft YaHei UI", 9F);
            ClientSize = new Size(580, 404);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;

            var title = new Label
            {
                Text = "安装 " + Program.AppName + " " + Program.AppVersion,
                Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold),
                Location = new Point(22, 18),
                Size = new Size(540, 32)
            };

            var sub = new Label
            {
                Text = "Ctrl + 鼠标右键截图贴图，框选识别文字；离线 OCR，全程不联网。",
                ForeColor = Color.FromArgb(90, 90, 90),
                Location = new Point(24, 54),
                Size = new Size(540, 22)
            };

            var group = new GroupBox
            {
                Text = "安装位置",
                Location = new Point(22, 88),
                Size = new Size(536, 92)
            };

            _dirBox = new TextBox
            {
                Text = defaultDir,
                Location = new Point(16, 30),
                Size = new Size(424, 24),
                Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right
            };

            var browse = new Button
            {
                Text = "浏览…",
                Location = new Point(448, 29),
                Size = new Size(72, 26)
            };
            browse.Click += OnBrowse;

            var tip = new Label
            {
                Text = "建议装在当前用户目录下（默认路径即是），这样不需要管理员权限。",
                ForeColor = Color.FromArgb(120, 120, 120),
                Location = new Point(16, 60),
                Size = new Size(500, 20)
            };
            group.Controls.AddRange(new Control[] { _dirBox, browse, tip });

            _desktop = new CheckBox
            {
                Text = "在桌面创建快捷方式",
                Checked = true,
                Location = new Point(26, 194),
                Size = new Size(300, 24)
            };

            _autoStart = new CheckBox
            {
                Text = "开机自动启动（登录后自动在托盘运行）",
                Checked = true,
                Location = new Point(26, 222),
                Size = new Size(400, 24)
            };

            _launch = new CheckBox
            {
                Text = "安装完成后立即运行 " + Program.AppName,
                Checked = true,
                Location = new Point(26, 250),
                Size = new Size(400, 24)
            };

            _status = new Label
            {
                Text = "准备就绪，点击“安装”开始。",
                ForeColor = Color.FromArgb(80, 80, 80),
                Location = new Point(24, 286),
                Size = new Size(532, 20)
            };

            _bar = new ProgressBar
            {
                Location = new Point(26, 310),
                Size = new Size(528, 12),
                Style = ProgressBarStyle.Continuous
            };

            _install = new Button
            {
                Text = "安装",
                Location = new Point(376, 340),
                Size = new Size(84, 30)
            };
            _install.Click += OnInstall;

            _cancel = new Button
            {
                Text = "取消",
                Location = new Point(470, 340),
                Size = new Size(84, 30),
                DialogResult = DialogResult.Cancel
            };

            Controls.AddRange(new Control[]
            {
                title, sub, group, _desktop, _autoStart, _launch, _status, _bar, _install, _cancel
            });
            CancelButton = _cancel;
            AcceptButton = _install;
        }

        private void OnBrowse(object sender, EventArgs e)
        {
            using (var dlg = new FolderBrowserDialog())
            {
                dlg.Description = "选择 " + Program.AppName + " 的安装位置";
                dlg.SelectedPath = _dirBox.Text;
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    // 用户在某个目录下选，习惯上再挂一层程序名，避免直接铺满所选目录
                    string picked = dlg.SelectedPath;
                    if (!string.Equals(Path.GetFileName(picked.TrimEnd('\\')), Program.AppName,
                            StringComparison.OrdinalIgnoreCase))
                        picked = Path.Combine(picked, Program.AppName);
                    _dirBox.Text = picked;
                }
            }
        }

        private void OnInstall(object sender, EventArgs e)
        {
            if (_running) return;

            string dir = (_dirBox.Text ?? string.Empty).Trim().Trim('"');
            if (dir.Length == 0)
            {
                MessageBox.Show(this, "请填写安装位置。", Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            try
            {
                dir = Path.GetFullPath(dir);
            }
            catch
            {
                MessageBox.Show(this, "安装位置不是合法路径。", Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            // 不允许直接装到盘符根目录或系统盘 Windows 目录里
            if (dir.Length <= 3 || dir.TrimEnd('\\').Equals(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, "请选择更具体的目录，例如 D:\\Tools\\SnapTool。", Program.AppName,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _running = true;
            _install.Enabled = false;
            _cancel.Enabled = false;
            _dirBox.Enabled = false;

            bool desktop = _desktop.Checked, autoStart = _autoStart.Checked, launch = _launch.Checked;
            Exception error = null;

            var worker = new Thread(() =>
            {
                try
                {
                    Installer.Install(dir, desktop, autoStart, launch, Report);
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            });
            worker.IsBackground = true;
            worker.Start();

            // 轮询等待，避免跨线程直接操作控件
            var timer = new System.Windows.Forms.Timer { Interval = 120 };
            timer.Tick += (s2, e2) =>
            {
                if (worker.IsAlive) return;
                timer.Stop();
                timer.Dispose();
                _running = false;

                if (error != null)
                {
                    _install.Enabled = true;
                    _cancel.Enabled = true;
                    _dirBox.Enabled = true;
                    _bar.Value = 0;
                    _status.Text = "安装失败。";
                    MessageBox.Show(this,
                        "安装过程中出错：\r\n\r\n" + error.Message +
                        "\r\n\r\n如果提示没有权限，请换一个目录，或用管理员身份运行本安装程序。",
                        Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }

                _bar.Value = 100;
                _status.Text = "安装完成。";
                MessageBox.Show(this,
                    Program.AppName + " 已安装到：\r\n" + dir +
                    "\r\n\r\n按 Ctrl + 鼠标右键即可使用。",
                    Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                Close();
            };
            timer.Start();
        }

        /// <summary>后台线程回报进度，切回 UI 线程刷新控件。</summary>
        private void Report(int percent, string text)
        {
            if (IsDisposed) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed) return;
                    _bar.Value = Math.Max(0, Math.Min(100, percent));
                    _status.Text = text;
                }));
            }
            catch { }
        }
    }

    /// <summary>真正的安装动作，界面和静默模式共用。</summary>
    internal static class Installer
    {
        internal static void Install(string dir, bool desktopShortcut, bool autoStart, bool launch, Action<int, string> report)
        {
            Action<int, string> say = report ?? ((p, t) => { });

            dir = Path.GetFullPath(dir).TrimEnd('\\');
            say(2, "检查安装位置…");

            // 1. 目录与写权限
            try
            {
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            }
            catch (Exception ex)
            {
                throw new IOException("无法创建目录 " + dir + "：" + ex.Message);
            }
            string probe = Path.Combine(dir, ".snaptool-write-test");
            try
            {
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
            }
            catch
            {
                throw new IOException("目录 " + dir + " 没有写入权限，请换一个目录（例如 D:\\Tools\\SnapTool），或以管理员身份运行安装程序。");
            }

            // 2. 关掉正在运行的 SnapTool（否则 exe 被占用，覆盖会失败）
            say(4, "关闭正在运行的 SnapTool…");
            KillRunning();

            // 3. 解压内置的 payload.zip
            say(8, "正在解压程序文件…");
            Stream payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip");
            if (payload == null) throw new InvalidOperationException("安装包损坏：找不到内置的程序文件。");

            long totalBytes = 0, doneBytes = 0;
            using (payload)
            using (var zip = new ZipArchive(payload, ZipArchiveMode.Read))
            {
                foreach (ZipArchiveEntry e in zip.Entries) totalBytes += e.Length;

                foreach (ZipArchiveEntry e in zip.Entries)
                {
                    string rel = e.FullName.Replace('/', Path.DirectorySeparatorChar);
                    string target = Path.Combine(dir, rel);
                    if (e.FullName.EndsWith("/"))
                    {
                        Directory.CreateDirectory(target);
                        continue;
                    }
                    string parent = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    e.ExtractToFile(target, true);
                    doneBytes += e.Length;
                    int pct = totalBytes > 0 ? (int)(8 + doneBytes * 72 / totalBytes) : 50;
                    say(pct, "正在解压 " + Path.GetFileName(target));
                }
            }

            string exePath = Path.Combine(dir, Program.AppName + ".exe");
            if (!File.Exists(exePath)) throw new InvalidOperationException("解压后没有找到 " + Program.AppName + ".exe。");

            // 4. 快捷方式
            say(84, "创建快捷方式…");
            string startMenu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                Program.AppName, Program.AppName + ".lnk");
            CreateShortcut(startMenu, exePath, dir);

            string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Program.AppName + ".lnk");
            if (desktopShortcut) CreateShortcut(desktopLnk, exePath, dir);
            else DeleteFile(desktopLnk);

            // 5. 开机自动启动（写 HKCU，和 SnapTool 托盘菜单里那一项是同一个值）
            say(90, "写入开机启动项…");
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Program.RunKeyPath))
            {
                if (key != null)
                {
                    if (autoStart) key.SetValue(Program.RunValueName, "\"" + exePath + "\"");
                    else key.DeleteValue(Program.RunValueName, false);
                }
            }

            // 6. 注册卸载信息，让“应用和功能”里能看到 SnapTool
            say(94, "注册卸载信息…");
            long sizeKb = 0;
            try
            {
                foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                    sizeKb += new FileInfo(f).Length / 1024;
            }
            catch { }

            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Program.UninstallKeyPath))
            {
                if (key != null)
                {
                    key.SetValue("DisplayName", Program.AppName);
                    key.SetValue("DisplayVersion", Program.AppVersion);
                    key.SetValue("Publisher", Program.Publisher);
                    key.SetValue("DisplayIcon", exePath);
                    key.SetValue("InstallLocation", dir);
                    key.SetValue("UninstallString", "\"" + Path.Combine(dir, "Uninstall.exe") + "\"");
                    key.SetValue("QuietUninstallString", "\"" + Path.Combine(dir, "Uninstall.exe") + "\" /S");
                    key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, sizeKb), RegistryValueKind.DWord);
                }
            }

            // 7. 启动
            say(100, "安装完成。");
            if (launch)
            {
                try { Process.Start(new ProcessStartInfo(exePath) { WorkingDirectory = dir }); }
                catch { }
            }
        }

        /// <summary>用 WScript.Shell 建 .lnk，避免自己拼 ShellLink 二进制格式。</summary>
        private static void CreateShortcut(string lnkPath, string targetExe, string workingDir)
        {
            string parent = Path.GetDirectoryName(lnkPath);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) throw new InvalidOperationException("系统缺少 WScript.Shell，无法创建快捷方式。");
            object shell = Activator.CreateInstance(shellType);
            try
            {
                object shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell,
                    new object[] { lnkPath });
                Type t = shortcut.GetType();
                t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { targetExe });
                t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { workingDir });
                t.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { targetExe + ",0" });
                t.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut,
                    new object[] { "SnapTool —— Ctrl+右键 截图 / OCR" });
                t.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
            }
            finally
            {
                if (shell != null && System.Runtime.InteropServices.Marshal.IsComObject(shell))
                    System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
            }
        }

        private static void DeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        /// <summary>关掉 SnapTool 进程，等它真正退出。</summary>
        internal static void KillRunning()
        {
            foreach (Process p in Process.GetProcessesByName(Program.AppName))
            {
                try
                {
                    p.Kill();
                    p.WaitForExit(3000);
                }
                catch { }
            }
            Thread.Sleep(300);
        }
    }
}
