using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;

namespace LocalShot
{
    // Права администратора нужны, чтобы Print Screen ловился и над окнами, запущенными от администратора
    // (диспетчер задач, установщики): Windows не отдаёт их клавиши обычным процессам.
    static class Admin
    {
        public static bool IsElevated
        {
            get
            {
                try
                {
                    using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                }
                catch
                {
                    return false;
                }
            }
        }

        public static bool TryRelaunchElevated()
        {
            try
            {
                ProcessStartInfo info = new ProcessStartInfo();
                info.FileName = Application.ExecutablePath;
                info.UseShellExecute = true;
                info.Verb = "runas";
                Process.Start(info);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool TaskExists()
        {
            return RunSchtasks("/Query /TN \"LocalShot\"") == 0;
        }

        public static bool RegisterLogonTask(string exe)
        {
            string xmlPath = Path.Combine(Path.GetTempPath(), "localshot-task.xml");
            try
            {
                File.WriteAllText(xmlPath, TaskXml(exe), Encoding.Unicode);
                return RunSchtasks("/Create /TN \"LocalShot\" /XML \"" + xmlPath + "\" /F") == 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                try
                {
                    File.Delete(xmlPath);
                }
                catch
                {
                }
            }
        }

        // Priority 5 — обычный приоритет. Было 7 («ниже среднего»): под нагрузкой программа запаздывала.
        public static string TaskXml(string exe)
        {
            string user = WindowsIdentity.GetCurrent().Name;
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                "<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + Xml(user) + "</UserId></LogonTrigger></Triggers>" +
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
                "<Hidden>false</Hidden>" +
                "<RunOnlyIfIdle>false</RunOnlyIfIdle>" +
                "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>" +
                "<Priority>5</Priority>" +
                "</Settings>" +
                "<Actions Context=\"Author\"><Exec><Command>" + Xml(exe) + "</Command></Exec></Actions>" +
                "</Task>";
        }

        static int RunSchtasks(string arguments)
        {
            try
            {
                ProcessStartInfo info = new ProcessStartInfo();
                info.FileName = "schtasks.exe";
                info.Arguments = arguments;
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.WindowStyle = ProcessWindowStyle.Hidden;
                info.RedirectStandardOutput = true;
                info.RedirectStandardError = true;
                using (Process process = Process.Start(info))
                {
                    if (process == null)
                        return -1;
                    process.StandardOutput.ReadToEnd();
                    process.StandardError.ReadToEnd();
                    if (!process.WaitForExit(15000))
                        return -1;
                    return process.ExitCode;
                }
            }
            catch
            {
                return -1;
            }
        }

        static string Xml(string value)
        {
            return value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }
    }
}
