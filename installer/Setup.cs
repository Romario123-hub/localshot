using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LocalShot
{
    static class SetupProgram
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LocalShot");
            try
            {
                foreach (Process process in Process.GetProcessesByName("LocalShot"))
                {
                    try
                    {
                        process.Kill();
                    }
                    catch
                    {
                    }
                }
                System.Threading.Thread.Sleep(500);
                Directory.CreateDirectory(dir);
                string exe = Path.Combine(dir, "LocalShot.exe");
                Extract("Payload.LocalShot.exe", exe);
                Extract("Payload.Uninstall.exe", Path.Combine(dir, "Uninstall.exe"));
                // Иконки с версии 2.0 вшиты в LocalShot.exe.
                try
                {
                    Directory.Delete(Path.Combine(dir, "icons"), true);
                }
                catch
                {
                }

                MachineSettings.ClaimPrintScreen();
                if (Admin.RegisterLogonTask(exe))
                {
                    using (RegistryKey state = Registry.CurrentUser.CreateSubKey(@"Software\LocalShot"))
                        state.SetValue("TaskExe", exe);
                }
                using (RegistryKey run = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (run != null)
                        run.DeleteValue("LocalShot", false);
                }
                using (RegistryKey uninstall = Registry.CurrentUser.CreateSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Uninstall\LocalShot"))
                {
                    string remove = "\"" + Path.Combine(dir, "Uninstall.exe") + "\"";
                    uninstall.SetValue("DisplayName", "LocalShot");
                    uninstall.SetValue("UninstallString", remove);
                    uninstall.SetValue("DisplayIcon", Path.Combine(dir, "LocalShot.exe"));
                    uninstall.SetValue("Publisher", "LocalShot");
                    uninstall.SetValue("DisplayVersion", FileVersionInfo.GetVersionInfo(exe).FileVersion);
                    uninstall.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    uninstall.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
                Process.Start(exe);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "LocalShot", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            MessageBox.Show(
                "LocalShot установлен. Print Screen открывает его поверх «Ножниц», программа запускается от администратора вместе с Windows.",
                "LocalShot",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        static void Extract(string resource, string dest)
        {
            using (Stream input = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
            {
                if (input == null)
                    throw new InvalidOperationException("В установщике нет файла " + resource);
                using (FileStream output = File.Create(dest))
                {
                    byte[] buffer = new byte[81920];
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        output.Write(buffer, 0, read);
                }
            }
        }
    }
}
