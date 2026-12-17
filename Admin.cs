using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;

namespace LocalShot
{
    static class Admin
    {
        const uint ProcessQueryLimited = 0x1000;
        const uint TokenDuplicate = 0x0002;
        const uint TokenQuery = 0x0008;
        const uint TokenAssignPrimary = 0x0001;
        const uint TokenAdjustDefault = 0x0080;
        const uint TokenAdjustSession = 0x0100;
        const int SecurityImpersonation = 2;
        const int TokenPrimary = 1;

        public static bool IsElevated
        {
            get
            {
                try
                {
                    using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                    {
                        WindowsPrincipal principal = new WindowsPrincipal(identity);
                        return principal.IsInRole(WindowsBuiltInRole.Administrator);
                    }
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

        public static bool RunMediumClipboard(string imagePath)
        {
            string arguments = "--clipboard \"" + imagePath + "\"";
            if (StartWithShellToken(arguments))
                return true;
            return StartViaShell(arguments, imagePath);
        }

        public static bool RegisterLogonTask()
        {
            string xmlPath = Path.Combine(Path.GetTempPath(), "localshot-task.xml");
            try
            {
                string exe = Application.ExecutablePath;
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
                    "<Hidden>false</Hidden>" +
                    "<RunOnlyIfIdle>false</RunOnlyIfIdle>" +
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
                info.WindowStyle = ProcessWindowStyle.Hidden;
                Process process = Process.Start(info);
                if (process == null)
                    return false;
                process.WaitForExit(8000);
                return process.ExitCode == 0;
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

        static bool StartWithShellToken(string arguments)
        {
            IntPtr process = IntPtr.Zero;
            IntPtr token = IntPtr.Zero;
            IntPtr primary = IntPtr.Zero;
            try
            {
                IntPtr shell = GetShellWindow();
                if (shell == IntPtr.Zero)
                    return false;
                uint pid;
                GetWindowThreadProcessId(shell, out pid);
                if (pid == 0)
                    return false;
                process = OpenProcess(ProcessQueryLimited, false, pid);
                if (process == IntPtr.Zero)
                    return false;
                if (!OpenProcessToken(process, TokenDuplicate | TokenQuery, out token))
                    return false;
                uint access = TokenAssignPrimary | TokenDuplicate | TokenQuery | TokenAdjustDefault | TokenAdjustSession;
                if (!DuplicateTokenEx(token, access, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out primary))
                    return false;

                string exe = Application.ExecutablePath;
                StringBuilder command = new StringBuilder("\"" + exe + "\" " + arguments);
                STARTUPINFO startup = new STARTUPINFO();
                startup.cb = Marshal.SizeOf(typeof(STARTUPINFO));
                PROCESS_INFORMATION info;
                if (!CreateProcessWithTokenW(primary, 0, exe, command, 0, IntPtr.Zero, Path.GetDirectoryName(exe), ref startup, out info))
                    return false;
                try
                {
                    WaitForSingleObject(info.hProcess, 5000);
                    uint code;
                    if (!GetExitCodeProcess(info.hProcess, out code))
                        return false;
                    return code == 0;
                }
                finally
                {
                    CloseHandle(info.hThread);
                    CloseHandle(info.hProcess);
                }
            }
            catch
            {
                return false;
            }
            finally
            {
                if (primary != IntPtr.Zero)
                    CloseHandle(primary);
                if (token != IntPtr.Zero)
                    CloseHandle(token);
                if (process != IntPtr.Zero)
                    CloseHandle(process);
            }
        }

        static bool StartViaShell(string arguments, string imagePath)
        {
            string mark = imagePath + ".ok";
            try
            {
                File.Delete(mark);
            }
            catch
            {
            }
            try
            {
                Type type = Type.GetTypeFromProgID("Shell.Application");
                if (type == null)
                    return false;
                object shell = Activator.CreateInstance(type);
                string exe = Application.ExecutablePath;
                shell.GetType().InvokeMember(
                    "ShellExecute",
                    System.Reflection.BindingFlags.InvokeMethod,
                    null,
                    shell,
                    new object[] { exe, arguments, Path.GetDirectoryName(exe), "", 0 });
            }
            catch
            {
                return false;
            }
            for (int i = 0; i < 40; i++)
            {
                if (File.Exists(mark))
                    return true;
                System.Threading.Thread.Sleep(50);
            }
            return false;
        }

        static string Xml(string value)
        {
            return value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public int dwProcessId;
            public int dwThreadId;
        }

        [DllImport("user32.dll")]
        static extern IntPtr GetShellWindow();

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int level, int type, out IntPtr newToken);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CreateProcessWithTokenW(IntPtr token, int logonFlags, string application, StringBuilder commandLine, int flags, IntPtr environment, string directory, ref STARTUPINFO startup, out PROCESS_INFORMATION processInformation);

        [DllImport("kernel32.dll")]
        static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

        [DllImport("kernel32.dll")]
        static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);
    }
}
