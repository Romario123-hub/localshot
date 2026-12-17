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
        static readonly string[] Icons = new string[]
        {
            "pen.png", "arrow.png", "line.png", "rect.png", "text.png",
            "step.png", "pixel.png", "copy.png", "save.png", "cancel.png"
        };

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
                Directory.CreateDirectory(Path.Combine(dir, "icons"));
                Extract("Payload.LocalShot.exe", Path.Combine(dir, "LocalShot.exe"));
                Extract("Payload.Uninstall.exe", Path.Combine(dir, "Uninstall.exe"));
                for (int i = 0; i < Icons.Length; i++)
                    Extract("Payload." + Icons[i], Path.Combine(dir, "icons", Icons[i]));

                MachineSettings.ClaimPrintScreen();
                RegisterTask(Path.Combine(dir, "LocalShot.exe"));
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
                    uninstall.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    uninstall.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
                Process.Start(Path.Combine(dir, "LocalShot.exe"));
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

        static void RegisterTask(string exe)
        {
            string xmlPath = Path.Combine(Path.GetTempPath(), "localshot-task.xml");
            string user = WindowsIdentity.GetCurrent().Name;
            string xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                "<Triggers><LogonTrigger><Enabled>true</Enabled></LogonTrigger></Triggers>" +
                "<Principals><Principal id=\"Author\">" +
                "<UserId>" + Xml(user) + "</UserId>" +
                "<LogonType>InteractiveToken</LogonType>" +
                "<RunLevel>HighestAvailable</RunLevel>" +
                "</Principal></Principals>" +
                "<Settings>" +
                "<MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>" +
                "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
                "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
                "<AllowHardTerminate>true</AllowHardTerminate>" +
                "<StartWhenAvailable>true</StartWhenAvailable>" +
                "<AllowStartOnDemand>true</AllowStartOnDemand>" +
                "<Enabled>true</Enabled>" +
                "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>" +
                "<Priority>7</Priority>" +
                "</Settings>" +
                "<Actions Context=\"Author\"><Exec><Command>" + Xml(exe) + "</Command></Exec></Actions>" +
                "</Task>";
            File.WriteAllText(xmlPath, xml, Encoding.Unicode);
            ProcessStartInfo info = new ProcessStartInfo();
            info.FileName = "schtasks.exe";
            info.Arguments = "/Create /TN \"LocalShot\" /XML \"" + xmlPath + "\" /F";
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            Process process = Process.Start(info);
            if (process != null)
                process.WaitForExit(8000);
            try
            {
                File.Delete(xmlPath);
            }
            catch
            {
            }
        }

        static string Xml(string value)
        {
            return value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }
    }
}
