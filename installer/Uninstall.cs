using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LocalShot
{
    static class UninstallProgram
    {
        [STAThread]
        static void Main()
        {
            string dir = Path.GetDirectoryName(Application.ExecutablePath);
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
                System.Threading.Thread.Sleep(400);
                RunHidden("schtasks.exe", "/Delete /TN \"LocalShot\" /F");
                using (RegistryKey run = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (run != null)
                        run.DeleteValue("LocalShot", false);
                }
                MachineSettings.RestorePrintScreen();
                using (RegistryKey uninstall = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Uninstall", true))
                {
                    if (uninstall != null)
                        uninstall.DeleteSubKeyTree("LocalShot", false);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "LocalShot", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            string script = Path.Combine(Path.GetTempPath(), "localshot-remove.cmd");
            File.WriteAllText(script,
                "@echo off\r\n" +
                "ping 127.0.0.1 -n 3 > nul\r\n" +
                "rmdir /s /q \"" + dir + "\"\r\n" +
                "del \"%~f0\"\r\n");
            ProcessStartInfo info = new ProcessStartInfo();
            info.FileName = script;
            info.WindowStyle = ProcessWindowStyle.Hidden;
            info.CreateNoWindow = true;
            info.UseShellExecute = false;
            Process.Start(info);
            MessageBox.Show(
                "LocalShot удалён. Print Screen снова работает как до установки.",
                "LocalShot",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        static void RunHidden(string file, string args)
        {
            ProcessStartInfo info = new ProcessStartInfo();
            info.FileName = file;
            info.Arguments = args;
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.WindowStyle = ProcessWindowStyle.Hidden;
            Process process = Process.Start(info);
            if (process != null)
                process.WaitForExit(8000);
        }
    }
}
