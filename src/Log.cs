using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace SnapTool
{
    /// <summary>日志级别。数值越大越严重。</summary>
    internal enum LogLevel
    {
        Debug = 0,
        Info = 1,
        Warn = 2,
        Error = 3,
        Fatal = 4
    }

    /// <summary>
    /// 统一日志。设计目标只有一个：出问题（卡住 / 莫名退出）以后，
    /// 用户能把日志发过来，看得出“最后在干什么、卡在哪一步”。
    ///
    /// 特点：
    /// 1. 同步落盘。条目少，同步写最简单，也最不怕崩溃丢日志。
    /// 2. 每条都带「运行时长」和「线程号」，看时间轴就知道是哪个线程卡了。
    /// 3. 按天分文件 + 单文件 4 MB 上限 + 只保留最近 2 天，不会无限涨。
    /// 4. 启动时写一段环境信息（系统版本、位数、屏幕、DPI、开机自启、运行库是否齐全）。
    /// 5. 启动时检查「上次是否异常退出」，并扫一遍 Windows 事件日志里 SnapTool 的崩溃记录。
    /// 6. 任何写日志的异常都被吞掉，绝不能让日志本身把程序搞挂。
    /// </summary>
    internal static class Log
    {
        private const long MaxFileBytes = 4L * 1024 * 1024;   // 单个日志文件上限 4 MB
        private const int KeepDays = 2;                        // 只保留最近 2 天（今天 + 昨天）
        private const int MaxExceptionChars = 8000;             // 单条异常堆栈截断长度

        private static readonly object FileLock = new object();
        private static readonly Stopwatch Uptime = Stopwatch.StartNew();
        private static readonly DateTime StartTime = DateTime.Now;

        private static string _dir;
        private static FileStream _stream;
        private static string _path;
        private static long _size;
        private static DateTime _fileDay;
        private static int _seq;                                // 同一天内的第几个文件（超过 4MB 时 +1）
        private static bool _inited;
        private static bool _shutdown;                          // 已经写过退出记录，避免重复

        /// <summary>调试级日志开关：设环境变量 SNAPTOOL_LOG_DEBUG=1 才会写 Debug 条目。</summary>
        public static readonly bool DebugEnabled =
            string.Equals(Environment.GetEnvironmentVariable("SNAPTOOL_LOG_DEBUG"), "1", StringComparison.Ordinal);

        /// <summary>
        /// 日志目录：程序所在目录下的 logs 子目录（便携版放 U 盘、绿色使用都方便，
        /// 用户一眼就能找到，也不至于把 exe 目录塞满日志文件）。
        /// 只有程序目录不可写时——例如被装到 Program Files 又没有管理员权限——
        /// 才退回到 %LOCALAPPDATA%\SnapTool\logs，并在日志里注明。
        /// </summary>
        public static string Dir
        {
            get
            {
                if (_dir != null) return _dir;

                string exeDir = null;
                try { exeDir = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName); } catch { }
                if (string.IsNullOrEmpty(exeDir))
                {
                    try { exeDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'); } catch { }
                }

                if (!string.IsNullOrEmpty(exeDir))
                {
                    string sub = Path.Combine(exeDir, "logs");
                    try { Directory.CreateDirectory(sub); } catch { }
                    if (IsWritable(sub))
                    {
                        _dir = sub;
                        _fallback = false;
                        return _dir;
                    }
                }

                string baseDir;
                try
                {
                    baseDir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SnapTool");
                }
                catch
                {
                    baseDir = Path.Combine(Path.GetTempPath(), "SnapTool");
                }
                _dir = Path.Combine(baseDir, "logs");
                _fallback = true;
                try { Directory.CreateDirectory(_dir); } catch { }
                return _dir;
            }
        }

        private static bool _fallback;

        /// <summary>日志是不是被迫放到了用户目录（程序目录不可写时为 true）。</summary>
        public static bool IsFallbackDir { get { var d = Dir; return _fallback; } }

        /// <summary>试着往目录里写个临时文件，判断能不能落日志。</summary>
        private static bool IsWritable(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, ".snaptool-write-test");
                using (var fs = new FileStream(probe, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
                {
                    fs.WriteByte(0);
                }
                return true;
            }
            catch { return false; }
        }

        /// <summary>当前正在写的日志文件完整路径（可能为 null，表示还没写过）。</summary>
        public static string CurrentFile
        {
            get { lock (FileLock) { return _path; } }
        }

        // ---------- 对外接口 ----------

        /// <summary>初始化。写环境信息 + 检查上次是否异常退出。参数只是方便调用方传上下文，实际显示的是真实版本。</summary>
        public static void Init(string reason)
        {
            if (_inited) return;
            _inited = true;

            try { Cleanup(); } catch { }
            try { DetectPreviousCrash(); } catch { }

            // 先留下“我正在运行”的记号，正常退出时删掉；下次启动还在就说明这次是异常结束
            WriteRunningFlag();

            Info("=============== SnapTool 启动 ===============");
            Info("启动方式: " + (reason ?? "未知"));
            if (IsFallbackDir)
                Warn("程序目录不可写，日志改存到: " + Dir);
            WriteEnvironment();
            Info("日志文件: " + CurrentFile);
        }

        public static void Debug(string msg)
        {
            if (DebugEnabled) Write(LogLevel.Debug, msg, null);
        }

        public static void Info(string msg)
        {
            Write(LogLevel.Info, msg, null);
        }

        public static void Warn(string msg)
        {
            Write(LogLevel.Warn, msg, null);
        }

        public static void Error(string msg)
        {
            Write(LogLevel.Error, msg, null);
        }

        /// <summary>记录异常。context 写清楚“正在做什么”，方便对照日志时间轴。</summary>
        public static void Ex(string context, Exception ex)
        {
            Write(LogLevel.Error, context, ex);
        }

        /// <summary>致命错误（即将退出），会连同最近的日志一起落盘。</summary>
        public static void Fatal(string context, Exception ex)
        {
            Write(LogLevel.Fatal, context, ex);
            Flush();
        }

        /// <summary>进程退出时调用，写一条收尾记录（重复调用只写一次）。</summary>
        public static void Shutdown(string reason)
        {
            try
            {
                if (_shutdown) { Flush(); return; }
                _shutdown = true;
                Info("程序退出: " + (reason ?? "未说明") +
                     "，本次运行 " + FmtDuration(Uptime.Elapsed));
                CleanExitMark();
                lock (FileLock) { CloseStream(); }
            }
            catch { }
        }

        public static void Flush()
        {
            lock (FileLock)
            {
                try { if (_stream != null) _stream.Flush(true); } catch { }
            }
        }

        /// <summary>把内存 / 句柄等运行数据记一行，用于观察长期运行的资源泄漏。</summary>
        public static void Resource(string tag)
        {
            try
            {
                using (var p = Process.GetCurrentProcess())
                {
                    p.Refresh();
                    Info(string.Format("{0} 资源: 工作集={1} MB 私有={2} MB 句柄={3} 线程={4}",
                        tag,
                        p.WorkingSet64 / 1024 / 1024,
                        p.PrivateMemorySize64 / 1024 / 1024,
                        p.HandleCount,
                        p.Threads.Count));
                }
            }
            catch { }
        }

        // ---------- 核心写盘 ----------

        private static void Write(LogLevel level, string msg, Exception ex)
        {
            try
            {
                string line = Format(level, msg);
                if (ex != null)
                {
                    string detail = ex.ToString();
                    if (detail.Length > MaxExceptionChars)
                        detail = detail.Substring(0, MaxExceptionChars) + "\r\n...（堆栈过长已截断）";
                    line += Environment.NewLine + Indent(detail);
                }

                lock (FileLock)
                {
                    EnsureStream();
                    if (_stream == null) return;
                    byte[] bytes = Encoding.UTF8.GetBytes(line + Environment.NewLine);
                    _stream.Write(bytes, 0, bytes.Length);
                    _stream.Flush();
                    _size += bytes.Length;

                    // 超过上限就换成 -2、-3 后缀的新文件，避免单文件太大不好发
                    if (_size >= MaxFileBytes)
                    {
                        CloseStream();
                        _seq++;
                        OpenStream();
                    }
                }
            }
            catch
            {
                // 日志失败一律忽略：绝不能因为写日志把主流程搞崩
            }
        }

        private static string Format(LogLevel level, string msg)
        {
            string tag;
            switch (level)
            {
                case LogLevel.Debug: tag = "D"; break;
                case LogLevel.Info: tag = "I"; break;
                case LogLevel.Warn: tag = "W"; break;
                case LogLevel.Error: tag = "E"; break;
                default: tag = "F"; break;
            }
            // 时间 | 级别 | 运行时长 | 线程号 | 内容
            return string.Format("{0:yyyy-MM-dd HH:mm:ss.fff} [{1}] +{2,-9} T{3,-3} {4}",
                DateTime.Now, tag, FmtDuration(Uptime.Elapsed), Thread.CurrentThread.ManagedThreadId, msg);
        }

        private static string Indent(string text)
        {
            var sb = new StringBuilder();
            foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
                sb.Append("        ").AppendLine(raw);
            return sb.ToString().TrimEnd();
        }

        private static string FmtDuration(TimeSpan t)
        {
            if (t.TotalHours >= 1) return string.Format("{0}h{1:00}m{2:00}s", (int)t.TotalHours, t.Minutes, t.Seconds);
            if (t.TotalMinutes >= 1) return string.Format("{0}m{1:00}s", (int)t.TotalMinutes, t.Seconds);
            return string.Format("{0:F1}s", t.TotalSeconds);
        }

        private static void EnsureStream()
        {
            if (_stream != null && _fileDay == DateTime.Today) return;
            CloseStream();
            _seq = 0;
            OpenStream();
            // 跨天时顺手清一次旧日志（程序常驻好几天也能自动瘦身）
            if (_stream != null) { try { Cleanup(); } catch { } }
        }

        private static void OpenStream()
        {
            try
            {
                _fileDay = DateTime.Today;
                string name = _seq == 0
                    ? string.Format("SnapTool-{0:yyyyMMdd}.log", _fileDay)
                    : string.Format("SnapTool-{0:yyyyMMdd}-{1}.log", _fileDay, _seq + 1);
                _path = Path.Combine(Dir, name);

                var fs = new FileStream(_path, FileMode.Append, FileAccess.Write,
                                        FileShare.ReadWrite | FileShare.Delete);
                _size = fs.Length;
                _stream = fs;
            }
            catch
            {
                _stream = null;
                _path = null;
            }
        }

        private static void CloseStream()
        {
            try
            {
                if (_stream != null)
                {
                    _stream.Flush(true);
                    _stream.Dispose();
                }
            }
            catch { }
            _stream = null;
        }

        // ---------- 环境信息 ----------

        private static void WriteEnvironment()
        {
            try
            {
                var asm = System.Reflection.Assembly.GetEntryAssembly();
                string exePath = asm != null ? asm.Location : null;
                if (string.IsNullOrEmpty(exePath))
                {
                    try { exePath = Process.GetCurrentProcess().MainModule.FileName; } catch { }
                }

                Info("版本: " + (asm != null ? asm.GetName().Version.ToString() : "?") +
                     "，文件版本: " + FileVersionOf(exePath));
                Info("程序路径: " + exePath);
                Info("进程: PID=" + Process.GetCurrentProcess().Id +
                     "，位数=" + (Environment.Is64BitProcess ? "64" : "32") +
                     "，系统位数=" + (Environment.Is64BitOperatingSystem ? "64" : "32"));
                Info("系统: " + Environment.OSVersion.VersionString +
                     "，CLR=" + Environment.Version +
                     "，用户=" + Environment.UserName);
                Info("区域/语言: " + Thread.CurrentThread.CurrentUICulture.Name +
                     "，系统运行时长=" + FmtDuration(TimeSpan.FromMilliseconds(Environment.TickCount & 0x7FFFFFFF)));

                // OCR 相关文件在不在一目了然，省得再问“是不是只拷了 exe”
                var files = new List<string>();
                foreach (string f in new[] { "Microsoft.ML.OnnxRuntime.dll", "onnxruntime.dll",
                                             "vcruntime140.dll", "msvcp140.dll" })
                {
                    string p = exePath != null ? Path.Combine(Path.GetDirectoryName(exePath) ?? "", f) : f;
                    files.Add(f + (File.Exists(p) ? "=有" : "=缺"));
                }
                Info("运行库: " + string.Join(" ", files.ToArray()) +
                     "，模型目录" + (OcrEngine.IsReady ? "完整" : "不完整"));

                Resource("启动");
            }
            catch (Exception ex)
            {
                Warn("写环境信息失败: " + ex.Message);
            }
        }

        private static string FileVersionOf(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "?";
                return FileVersionInfo.GetVersionInfo(path).FileVersion;
            }
            catch { return "?"; }
        }

        // ---------- 上次是否异常退出 ----------

        private static string FlagPath
        {
            get { return Path.Combine(Dir, "running.flag"); }
        }

        private static void WriteRunningFlag()
        {
            try
            {
                File.WriteAllText(FlagPath,
                    Process.GetCurrentProcess().Id + "|" + StartTime.ToString("yyyy-MM-dd HH:mm:ss"));
            }
            catch { }
        }

        /// <summary>
        /// 启动时如果发现上一次留下的 running.flag，说明上次没有走正常退出流程
        /// （崩溃、被任务管理器结束、断电等），记一条醒目的警告。
        /// </summary>
        private static void DetectPreviousCrash()
        {
            try
            {
                if (!File.Exists(FlagPath)) return;
                string text = File.ReadAllText(FlagPath).Trim();
                Warn("检测到上次运行没有正常退出（进程号/启动时间: " + text + "），可能是崩溃或被强制结束");
                ScanEventLog();
                File.Delete(FlagPath);
            }
            catch { }
        }

        private static void CleanExitMark()
        {
            try { if (File.Exists(FlagPath)) File.Delete(FlagPath); } catch { }
        }

        /// <summary>把 Windows 事件日志里 SnapTool 崩溃/挂起记录抄进日志，这是"莫名退出"最直接的证据。</summary>
        private static void ScanEventLog()
        {
            try
            {
                string query = "*[System[(Provider[@Name='Application Error' or @Name='Application Hang' or @Name='.NET Runtime']) " +
                               "and TimeCreated[timediff(@SystemTime) <= 604800000]]]";   // 最近 7 天
                var reader = new System.Diagnostics.Eventing.Reader.EventLogReader(
                    new System.Diagnostics.Eventing.Reader.EventLogQuery("Application",
                        System.Diagnostics.Eventing.Reader.PathType.LogName, query));
                int found = 0;
                for (int i = 0; i < 200; i++)
                {
                    var rec = reader.ReadEvent();
                    if (rec == null) break;
                    string msg = rec.FormatDescription() ?? "";
                    if (msg.IndexOf("SnapTool", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        found++;
                        Info("事件日志[" + rec.TimeCreated + " " + rec.ProviderName + "]: " +
                             msg.Replace("\r\n", " ").Substring(0, Math.Min(400, msg.Length)));
                    }
                    rec.Dispose();
                    if (found >= 3) break;
                }
                if (found == 0) Info("事件日志: 最近 7 天没有 SnapTool 的崩溃/挂起记录");
            }
            catch (Exception ex)
            {
                Warn("读取事件日志失败（不影响使用）: " + ex.Message);
            }
        }

        // ---------- 清理旧文件 ----------

        private static void Cleanup()
        {
            try
            {
                // 只保留今天和昨天两天的日志，再往前的直接删掉
                DateTime limit = DateTime.Today.AddDays(-(KeepDays - 1));
                foreach (string f in Directory.GetFiles(Dir, "SnapTool-*.log"))
                {
                    try { if (File.GetLastWriteTime(f) < limit) File.Delete(f); } catch { }
                }
            }
            catch { }
        }
    }
}
