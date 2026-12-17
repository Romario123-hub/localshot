using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace LocalShot
{
    // Картинка кладётся в буфер прямо из этого процесса через Win32: CF_DIB (его понимают все программы,
    // Windows сама достраивает CF_BITMAP и CF_DIBV5) плюс формат "PNG" для браузеров, Telegram и Discord.
    // Данные отдаются сразу, без отложенной отрисовки, поэтому вставка работает и в программах
    // без прав администратора. Прежний обходной путь (запуск своей же копии от обычного пользователя
    // и ожидание её до 5 секунд) на свежих сборках Windows падал и подвешивал интерфейс.
    static class ClipboardImage
    {
        const uint CfDib = 8;
        const uint GmemMoveable = 0x0002;

        public static string Folder
        {
            get
            {
                string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                if (string.IsNullOrEmpty(pictures))
                    pictures = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures");
                return Path.Combine(pictures, "Screenshots");
            }
        }

        public static bool SetImage(Bitmap image, IntPtr owner)
        {
            byte[] dib = BuildDib(image);
            byte[] png;
            using (MemoryStream stream = new MemoryStream())
            {
                image.Save(stream, ImageFormat.Png);
                png = stream.ToArray();
            }
            uint pngFormat = RegisterClipboardFormat("PNG");

            bool opened = false;
            for (int attempt = 0; attempt < 20 && !opened; attempt++)
            {
                opened = OpenClipboard(owner);
                if (!opened)
                    Thread.Sleep(25);
            }
            if (!opened)
            {
                Log.Write("OpenClipboard failed: " + Marshal.GetLastWin32Error());
                return false;
            }
            try
            {
                if (!EmptyClipboard())
                    return false;
                bool ok = Put(CfDib, dib);
                if (pngFormat != 0)
                    Put(pngFormat, png);
                return ok;
            }
            finally
            {
                CloseClipboard();
            }
        }

        static bool Put(uint format, byte[] data)
        {
            IntPtr memory = GlobalAlloc(GmemMoveable, (UIntPtr)(ulong)data.Length);
            if (memory == IntPtr.Zero)
                return false;
            IntPtr target = GlobalLock(memory);
            if (target == IntPtr.Zero)
            {
                GlobalFree(memory);
                return false;
            }
            try
            {
                Marshal.Copy(data, 0, target, data.Length);
            }
            finally
            {
                GlobalUnlock(memory);
            }
            if (SetClipboardData(format, memory) == IntPtr.Zero)
            {
                Log.Write("SetClipboardData(" + format + ") failed: " + Marshal.GetLastWin32Error());
                GlobalFree(memory);
                return false;
            }
            return true;
        }

        // BITMAPINFOHEADER + 24-битные строки снизу вверх, каждая выровнена на 4 байта.
        static byte[] BuildDib(Bitmap image)
        {
            int width = image.Width;
            int height = image.Height;
            int stride = (width * 3 + 3) & ~3;
            int header = 40;
            byte[] buffer = new byte[header + stride * height];
            WriteInt(buffer, 0, header);
            WriteInt(buffer, 4, width);
            WriteInt(buffer, 8, height);
            buffer[12] = 1;
            buffer[14] = 24;
            WriteInt(buffer, 20, stride * height);

            Rectangle all = new Rectangle(0, 0, width, height);
            BitmapData data = image.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                long scan = data.Scan0.ToInt64();
                for (int y = 0; y < height; y++)
                {
                    IntPtr row = new IntPtr(scan + (long)y * data.Stride);
                    Marshal.Copy(row, buffer, header + (height - 1 - y) * stride, width * 3);
                }
            }
            finally
            {
                image.UnlockBits(data);
            }
            return buffer;
        }

        static void WriteInt(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
            buffer[offset + 2] = (byte)(value >> 16);
            buffer[offset + 3] = (byte)(value >> 24);
        }

        public static string SavePng(Image image)
        {
            string folder = Folder;
            Directory.CreateDirectory(folder);
            string stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            string path = Path.Combine(folder, "screenshot_" + stamp + ".png");
            int suffix = 2;
            while (File.Exists(path))
            {
                path = Path.Combine(folder, "screenshot_" + stamp + "_" + suffix + ".png");
                suffix++;
            }
            image.Save(path, ImageFormat.Png);
            return path;
        }

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool OpenClipboard(IntPtr owner);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool CloseClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool EmptyClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SetClipboardData(uint format, IntPtr memory);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint RegisterClipboardFormat(string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

        [DllImport("kernel32.dll")]
        static extern IntPtr GlobalLock(IntPtr memory);

        [DllImport("kernel32.dll")]
        static extern bool GlobalUnlock(IntPtr memory);

        [DllImport("kernel32.dll")]
        static extern IntPtr GlobalFree(IntPtr memory);
    }

    static class Log
    {
        static readonly object gate = new object();

        public static string Path
        {
            get
            {
                string dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalShot");
                return System.IO.Path.Combine(dir, "localshot.log");
            }
        }

        public static void Write(string message)
        {
            try
            {
                lock (gate)
                {
                    string path = Path;
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                    FileInfo info = new FileInfo(path);
                    if (info.Exists && info.Length > 512 * 1024)
                        File.Delete(path);
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "  " + message + Environment.NewLine);
                }
            }
            catch
            {
            }
        }
    }
}
