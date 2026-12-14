using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapTool
{
    /// <summary>
    /// 写图片到剪贴板。
    ///
    /// 为什么不用 <c>System.Windows.Clipboard.SetImage</c>：
    /// WPF 那套走 OLE，写大图时会要求"剪贴板所有者"线程响应 WM_RENDERFORMAT 消息。
    /// 我们的写入线程不跑消息循环，OLE 就死等到超时——实测一次能卡 5 秒以上，
    /// 期间剪贴板被锁住，别的程序也读不到，最后还可能直接失败（CLIPBRD_E_CANT_OPEN）。
    ///
    /// 这里改成直接调 Win32：把图像拼成 CF_DIB（24 位，兼容性最好）+ PNG（带透明通道，现代软件优先用），
    /// 一次 OpenClipboard / EmptyClipboard / SetClipboardData 就结束，通常几毫秒，
    /// 不需要消息泵，也不会再锁死别人。写入仍放在独立后台线程，界面一秒都不等。
    /// </summary>
    internal static class ClipboardService
    {
        // ---------------- 队列：只写最新一张 ----------------

        private static readonly object Sync = new object();
        private static readonly ManualResetEventSlim Signal = new ManualResetEventSlim(false);
        private static Thread _thread;
        private static BitmapSource _pending;
        private static int _seq;
        private static volatile bool _stopping;

        /// <summary>把图片放进剪贴板（立即返回，真正写入在后台线程）。</summary>
        public static void SetImage(BitmapSource image)
        {
            if (image == null) return;
            try { if (image.CanFreeze && !image.IsFrozen) image.Freeze(); }
            catch { }

            lock (Sync)
            {
                _pending = image;
                _seq++;
                EnsureThread();
            }
            Signal.Set();
        }

        /// <summary>退出前最多等一会儿，避免"复制完立刻退出"丢图。</summary>
        public static void Flush(int timeoutMs)
        {
            try
            {
                var t = _thread;
                if (t == null) return;
                lock (Sync) { _stopping = true; }
                Signal.Set();
                t.Join(timeoutMs);
            }
            catch { }
        }

        private static void EnsureThread()
        {
            if (_thread != null) return;
            _thread = new Thread(Worker) { IsBackground = true, Name = "SnapTool.Clipboard" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        private static void Worker()
        {
            while (true)
            {
                Signal.Wait();
                Signal.Reset();

                BitmapSource img;
                int seq;
                lock (Sync)
                {
                    img = _pending;
                    _pending = null;
                    seq = _seq;
                }
                if (img != null) Write(img, seq);
                if (_stopping) return;
            }
        }

        private static void Write(BitmapSource image, int seq)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int attempt = 0;
            while (true)
            {
                attempt++;
                try
                {
                    WriteCore(image);
                    long ms = sw.ElapsedMilliseconds;
                    if (ms > 1000) Log.Warn("写剪贴板很慢：" + ms + " ms（第 " + attempt + " 次尝试成功）");
                    else Log.Debug("写剪贴板完成：" + ms + " ms");
                    return;
                }
                catch (Exception ex)
                {
                    long elapsed = sw.ElapsedMilliseconds;
                    if (seq != Volatile.Read(ref _seq))
                    {
                        Log.Debug("写剪贴板放弃：已被更新的图片取代（" + elapsed + " ms）");
                        return;
                    }
                    if (attempt >= 10 || elapsed > 5000)
                    {
                        Log.Warn("写剪贴板失败：" + attempt + " 次尝试共 " + elapsed + " ms。" + ex.Message);
                        return;
                    }
                    Thread.Sleep(60 + attempt * 40);   // 60~460ms 退避
                }
            }
        }

        // ---------------- Win32 剪贴板 ----------------

        private const uint CF_DIB = 8;
        private const uint GMEM_MOVEABLE = 0x0002;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool OpenClipboard(IntPtr hWndNewOwner);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool EmptyClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint RegisterClipboardFormat(string lpszFormat);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalLock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalUnlock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalFree(IntPtr hMem);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage,
            out IntPtr ppvBits, IntPtr hSection, uint offset);

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public int biSize;
            public int biWidth;
            public int biHeight;
            public short biPlanes;
            public short biBitCount;
            public int biCompression;
            public int biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public int biClrUsed;
            public int biClrImportant;
            public int clr0;      // BITMAPINFO 后面紧跟调色板，24 位不用，留 4 字节占位
        }

        private const uint CF_BITMAP = 2;

        /// <summary>把图像写成 CF_DIB + CF_BITMAP + PNG（一次开合剪贴板）。</summary>
        private static void WriteCore(BitmapSource source)
        {
            byte[] dib = BuildDib(source, out int w, out int h, out int stride);
            byte[] png = BuildPng(source);

            // 剪贴板可能被别人短暂占用，这里短暂重试打开
            if (!OpenClipboard(IntPtr.Zero))
            {
                int err = Marshal.GetLastWin32Error();
                for (int i = 0; i < 8 && !OpenClipboard(IntPtr.Zero); i++)
                {
                    err = Marshal.GetLastWin32Error();
                    Thread.Sleep(30);
                }
                if (err != 0) throw new InvalidOperationException("打开剪贴板失败，错误码 " + err);
            }

            var owned = new List<IntPtr>();     // 失败时负责释放的 HGLOBAL
            var ownedBitmaps = new List<IntPtr>();
            try
            {
                EmptyClipboard();

                // 1) CF_DIB：老软件（画图、Office 旧版、聊天工具）都认
                PutBlock(CF_DIB, dib, owned);

                // 2) CF_BITMAP：少数只认 HBITMAP 的程序（含 WPF 的 Clipboard.GetImage）需要它
                IntPtr hbm = CreateBitmapHandle(dib, w, h, stride);
                if (hbm != IntPtr.Zero)
                {
                    ownedBitmaps.Add(hbm);
                    if (SetClipboardData(CF_BITMAP, hbm) == IntPtr.Zero)
                        throw new InvalidOperationException("SetClipboardData(CF_BITMAP) 失败，错误码 " + Marshal.GetLastWin32Error());
                }

                // 3) 注册的 PNG：Word/Chrome/微信新版优先拿它，能带透明通道
                uint pngFmt = RegisterClipboardFormat("PNG");
                if (pngFmt != 0) PutBlock(pngFmt, png, owned);

                owned.Clear();          // 交接给系统后不能再释放
                ownedBitmaps.Clear();
            }
            finally
            {
                foreach (var g in owned)
                {
                    try { GlobalFree(g); } catch { }
                }
                foreach (var bmp in ownedBitmaps)
                {
                    try { DeleteObject(bmp); } catch { }
                }
                CloseClipboard();
            }
        }

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern bool DeleteObject(IntPtr hObject);

        /// <summary>用 DIB 的像素造一个 HBITMAP（CreateDIBSection，DIB 段由系统管理）。</summary>
        private static IntPtr CreateBitmapHandle(byte[] dib, int w, int h, int stride)
        {
            var bi = new BITMAPINFO
            {
                biSize = 40,
                biWidth = w,
                biHeight = h,          // 正数 = 自下而上
                biPlanes = 1,
                biBitCount = 24,
                biCompression = 0,
                biSizeImage = stride * h,
                biXPelsPerMeter = 3780,
                biYPelsPerMeter = 3780
            };
            IntPtr bits;
            IntPtr hbm = CreateDIBSection(IntPtr.Zero, ref bi, 0, out bits, IntPtr.Zero, 0);
            if (hbm == IntPtr.Zero || bits == IntPtr.Zero) return IntPtr.Zero;
            Marshal.Copy(dib, 40, bits, stride * h);   // 前 40 字节是信息头
            return hbm;
        }

        private static void PutBlock(uint format, byte[] data, List<IntPtr> owned)
        {
            IntPtr h = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)data.Length);
            if (h == IntPtr.Zero) throw new InvalidOperationException("GlobalAlloc 失败");
            owned.Add(h);

            IntPtr p = GlobalLock(h);
            if (p == IntPtr.Zero) throw new InvalidOperationException("GlobalLock 失败");
            try { Marshal.Copy(data, 0, p, data.Length); }
            finally { GlobalUnlock(h); }

            if (SetClipboardData(format, h) == IntPtr.Zero)
                throw new InvalidOperationException("SetClipboardData 失败，错误码 " + Marshal.GetLastWin32Error());
        }

        /// <summary>
        /// 组装 24 位、自下而上的 DIB（BITMAPINFOHEADER + 像素）。
        /// 24 位是最保险的格式，32 位 DIB 很多老软件会把 alpha 当 0 而显示成黑块。
        /// </summary>
        private static byte[] BuildDib(BitmapSource source, out int width, out int height, out int dstStride)
        {
            BitmapSource src = source;
            if (src.Format != PixelFormats.Bgr24)
                src = new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0);

            int w = src.PixelWidth;
            int h = src.PixelHeight;
            width = w;
            height = h;
            int srcStride = (w * 3 + 3) & ~3;          // WPF 返回的步长也按 4 字节对齐
            var pixels = new byte[srcStride * h];
            src.CopyPixels(pixels, srcStride, 0);

            int ds = ((w * 3 + 3) / 4) * 4;
            dstStride = ds;
            const int headerSize = 40;                  // sizeof(BITMAPINFOHEADER)
            var buf = new byte[headerSize + ds * h];

            // BITMAPINFOHEADER
            BitConverter.GetBytes(40).CopyTo(buf, 0);                       // biSize
            BitConverter.GetBytes(w).CopyTo(buf, 4);                        // biWidth
            BitConverter.GetBytes(h).CopyTo(buf, 8);                        // biHeight（正数=自下而上）
            BitConverter.GetBytes((short)1).CopyTo(buf, 12);                // biPlanes
            BitConverter.GetBytes((short)24).CopyTo(buf, 14);               // biBitCount
            BitConverter.GetBytes(0).CopyTo(buf, 16);                       // biCompression = BI_RGB
            BitConverter.GetBytes(dstStride * h).CopyTo(buf, 20);           // biSizeImage
            int dpi = (int)Math.Round(source.DpiX <= 0 ? 96 : source.DpiX);
            int ppm = (int)Math.Round(dpi / 0.0254);                        // 像素/米
            BitConverter.GetBytes(ppm).CopyTo(buf, 24);                     // biXPelsPerMeter
            BitConverter.GetBytes(ppm).CopyTo(buf, 28);                     // biYPelsPerMeter
            BitConverter.GetBytes(0).CopyTo(buf, 32);                       // biClrUsed
            BitConverter.GetBytes(0).CopyTo(buf, 36);                       // biClrImportant

            // DIB 是自下而上存的，WPF 是自上而下，逐行倒着拷
            for (int y = 0; y < h; y++)
            {
                int srcOff = y * srcStride;
                int dstOff = headerSize + (h - 1 - y) * dstStride;
                Buffer.BlockCopy(pixels, srcOff, buf, dstOff, w * 3);
            }
            return buf;
        }

        private static byte[] BuildPng(BitmapSource source)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(source));
            using (var ms = new MemoryStream())
            {
                enc.Save(ms);
                return ms.ToArray();
            }
        }
    }
}
