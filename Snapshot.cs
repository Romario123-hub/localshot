using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace LocalShot
{
    // Снимок экрана в памяти GDI: обычный и затемнённый. Окно выделения рисуется из них через BitBlt,
    // без копий в GDI+. Bitmap для инструментов («Пиксели») и итоговой картинки создаётся только по запросу.
    sealed class Snapshot : IDisposable
    {
        const int SrcCopy = 0x00CC0020;
        const int CaptureBlt = 0x40000000;
        const int Blackness = 0x00000042;

        public readonly Size Size;
        IntPtr srcDc;
        IntPtr dimDc;
        IntPtr srcBmp;
        IntPtr dimBmp;
        IntPtr oldSrc;
        IntPtr oldDim;
        Bitmap bitmap;

        Snapshot(Size size)
        {
            Size = size;
        }

        public IntPtr SourceDc
        {
            get { return srcDc; }
        }

        public IntPtr DimmedDc
        {
            get { return dimDc; }
        }

        public Bitmap Bitmap
        {
            get
            {
                if (bitmap == null && srcBmp != IntPtr.Zero)
                {
                    // GDI+ не берёт HBITMAP, выбранный в DC: на время копирования выбираем старый.
                    SelectObject(srcDc, oldSrc);
                    try
                    {
                        bitmap = Image.FromHbitmap(srcBmp);
                    }
                    finally
                    {
                        SelectObject(srcDc, srcBmp);
                    }
                }
                return bitmap;
            }
        }

        public static Snapshot Capture(Rectangle screen, byte dimAlpha)
        {
            if (screen.Width < 2 || screen.Height < 2)
                return null;
            int w = screen.Width;
            int h = screen.Height;
            IntPtr screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero)
                return null;
            Snapshot shot = new Snapshot(screen.Size);
            bool ok = false;
            try
            {
                shot.srcDc = CreateCompatibleDC(screenDc);
                shot.srcBmp = CreateCompatibleBitmap(screenDc, w, h);
                shot.dimDc = CreateCompatibleDC(screenDc);
                shot.dimBmp = CreateCompatibleBitmap(screenDc, w, h);
                if (shot.srcDc == IntPtr.Zero || shot.srcBmp == IntPtr.Zero ||
                    shot.dimDc == IntPtr.Zero || shot.dimBmp == IntPtr.Zero)
                    return null;
                shot.oldSrc = SelectObject(shot.srcDc, shot.srcBmp);
                shot.oldDim = SelectObject(shot.dimDc, shot.dimBmp);

                // CAPTUREBLT: в снимок попадают и полупрозрачные (layered) окна — подсказки, меню, оверлеи.
                if (!BitBlt(shot.srcDc, 0, 0, w, h, screenDc, screen.X, screen.Y, SrcCopy | CaptureBlt))
                {
                    Log.Write("BitBlt(screen) failed: " + Marshal.GetLastWin32Error());
                    return null;
                }
                BitBlt(shot.dimDc, 0, 0, w, h, shot.srcDc, 0, 0, SrcCopy);
                Darken(shot.dimDc, screenDc, w, h, dimAlpha);
                ok = true;
                return shot;
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
                if (!ok)
                    shot.Dispose();
            }
        }

        static void Darken(IntPtr target, IntPtr screenDc, int w, int h, byte alpha)
        {
            IntPtr dotDc = CreateCompatibleDC(screenDc);
            IntPtr dotBmp = CreateCompatibleBitmap(screenDc, 1, 1);
            IntPtr old = SelectObject(dotDc, dotBmp);
            bool done = false;
            try
            {
                PatBlt(dotDc, 0, 0, 1, 1, Blackness);
                BLENDFUNCTION blend = new BLENDFUNCTION();
                blend.SourceConstantAlpha = alpha;
                done = AlphaBlend(target, 0, 0, w, h, dotDc, 0, 0, 1, 1, blend);
            }
            finally
            {
                SelectObject(dotDc, old);
                DeleteObject(dotBmp);
                DeleteDC(dotDc);
            }
            if (done)
                return;
            using (Graphics g = Graphics.FromHdc(target))
            using (Brush shade = new SolidBrush(Color.FromArgb(alpha, 0, 0, 0)))
                g.FillRectangle(shade, 0, 0, w, h);
        }

        public void Dispose()
        {
            if (bitmap != null)
            {
                bitmap.Dispose();
                bitmap = null;
            }
            if (srcDc != IntPtr.Zero)
            {
                if (oldSrc != IntPtr.Zero)
                    SelectObject(srcDc, oldSrc);
                DeleteDC(srcDc);
                srcDc = IntPtr.Zero;
            }
            if (dimDc != IntPtr.Zero)
            {
                if (oldDim != IntPtr.Zero)
                    SelectObject(dimDc, oldDim);
                DeleteDC(dimDc);
                dimDc = IntPtr.Zero;
            }
            if (srcBmp != IntPtr.Zero)
            {
                DeleteObject(srcBmp);
                srcBmp = IntPtr.Zero;
            }
            if (dimBmp != IntPtr.Zero)
            {
                DeleteObject(dimBmp);
                dimBmp = IntPtr.Zero;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll")]
        static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);

        [DllImport("gdi32.dll")]
        static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

        [DllImport("gdi32.dll")]
        static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr obj);

        [DllImport("gdi32.dll", SetLastError = true)]
        static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr src, int srcX, int srcY, int rop);

        [DllImport("gdi32.dll")]
        static extern bool PatBlt(IntPtr hdc, int x, int y, int width, int height, int rop);

        [DllImport("msimg32.dll")]
        static extern bool AlphaBlend(IntPtr dest, int x, int y, int width, int height,
            IntPtr src, int srcX, int srcY, int srcWidth, int srcHeight, BLENDFUNCTION blend);
    }
}
