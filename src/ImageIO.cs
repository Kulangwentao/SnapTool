using System;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace SnapTool
{
    /// <summary>图片落盘、临时文件与剪贴板的公共操作。</summary>
    internal static class ImageIO
    {
        public static string TempFolder
        {
            get
            {
                string dir = Path.Combine(Path.GetTempPath(), "SnapTool");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string DefaultFolder
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "SnapTool截图");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string BuildFileName()
        {
            string name = "截图_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            int i = 1;
            // 同一秒内多次截图时自动加序号，调用方拼接目录后再判断是否存在
            return name + "_" + i;
        }

        public static string MakeUniquePath(string folder)
        {
            string baseName = "截图_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string path = Path.Combine(folder, baseName + ".png");
            int i = 1;
            while (File.Exists(path))
            {
                path = Path.Combine(folder, baseName + "_" + i + ".png");
                i++;
            }
            return path;
        }

        public static void SavePng(BitmapSource image, string path)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                encoder.Save(fs);
            }
        }

        public static string SaveToDefaultFolder(BitmapSource image)
        {
            string path = MakeUniquePath(DefaultFolder);
            SavePng(image, path);
            return path;
        }

        public static string SaveToTemp(BitmapSource image)
        {
            string path = Path.Combine(TempFolder, "截图_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".png");
            SavePng(image, path);
            return path;
        }

        /// <summary>复制到剪贴板（同步版，只给自检用；正常流程走 ClipboardService 的异步写入）。</summary>
        public static bool SetClipboard(BitmapSource image)
        {
            for (int i = 0; i < 5; i++)
            {
                try
                {
                    Clipboard.SetImage(image);
                    return true;
                }
                catch
                {
                    System.Threading.Thread.Sleep(40);
                }
            }
            return false;
        }

        /// <summary>清理上次运行残留的临时图片。</summary>
        public static void CleanupTemp(TimeSpan olderThan)
        {
            try
            {
                foreach (var f in Directory.GetFiles(TempFolder, "*.png"))
                {
                    try
                    {
                        if (DateTime.Now - File.GetLastWriteTime(f) > olderThan) File.Delete(f);
                    }
                    catch { }
                }
            }
            catch { }
        }

        public static void TryDelete(string path)
        {
            try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}