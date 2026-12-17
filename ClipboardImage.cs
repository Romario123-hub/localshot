using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace LocalShot
{
    static class ClipboardImage
    {
        public static string Folder
        {
            get
            {
                return @"C:\roman\Roman\Pictures\Screenshots";
            }
        }

        public static bool PasteFile(string path)
        {
            try
            {
                using (Image image = Image.FromFile(path))
                {
                    if (!TryCopyDirect(image))
                        return false;
                }
                File.WriteAllText(path + ".ok", "1");
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool TryCopy(Image image)
        {
            if (Admin.IsElevated)
            {
                string path = Path.Combine(Path.GetTempPath(), "localshot-" + Guid.NewGuid().ToString("N") + ".png");
                try
                {
                    image.Save(path, ImageFormat.Png);
                    if (Admin.RunMediumClipboard(path))
                        return true;
                }
                catch
                {
                }
                finally
                {
                    try
                    {
                        File.Delete(path);
                    }
                    catch
                    {
                    }
                    try
                    {
                        File.Delete(path + ".ok");
                    }
                    catch
                    {
                    }
                }
            }
            return TryCopyDirect(image);
        }

        public static bool TryCopyDirect(Image image)
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    MemoryStream png = new MemoryStream();
                    image.Save(png, ImageFormat.Png);
                    png.Position = 0;
                    DataObject data = new DataObject();
                    data.SetData(DataFormats.Bitmap, true, image);
                    data.SetData("PNG", false, png);
                    Clipboard.SetDataObject(data, true);
                    return true;
                }
                catch
                {
                    Thread.Sleep(40);
                }
            }
            return false;
        }

        public static string SavePng(Image image)
        {
            Directory.CreateDirectory(Folder);
            string name = "screenshot_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".png";
            string path = Path.Combine(Folder, name);
            int suffix = 2;
            while (File.Exists(path))
            {
                name = "screenshot_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + "_" + suffix.ToString() + ".png";
                path = Path.Combine(Folder, name);
                suffix++;
            }
            image.Save(path, ImageFormat.Png);
            return path;
        }
    }
}
