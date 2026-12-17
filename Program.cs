using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LocalShot
{
    static class Program
    {
        static Mutex instanceMutex;

        [STAThread]
        static void Main()
        {
            SetProcessDPIAware();
            string[] args = Environment.GetCommandLineArgs();
            if (args.Length >= 3 && args[1] == "--clipboard")
            {
                Environment.Exit(ClipboardImage.PasteFile(args[2]) ? 0 : 1);
                return;
            }
            if (!Admin.IsElevated && Admin.TryRelaunchElevated())
                return;

            bool created;
            instanceMutex = new Mutex(true, @"Local\LocalShot", out created);
            if (!created)
                return;

            try
            {
                Directory.CreateDirectory(ClipboardImage.Folder);
                MachineSettings.ClaimPrintScreen();
            }
            catch
            {
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new TrayContext());
            GC.KeepAlive(instanceMutex);
        }

        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();
    }

    sealed class TrayContext : ApplicationContext
    {
        readonly NotifyIcon icon;
        readonly KeyboardHook hook;
        readonly Control invokeTarget;
        CaptureOverlay overlay;
        readonly System.Windows.Forms.Timer retry;
        int retryTicks;
        bool running = true;

        public TrayContext()
        {
            invokeTarget = new Control();
            IntPtr handle = invokeTarget.Handle;

            hook = new KeyboardHook();
            hook.PrintScreen += OnPrint;
            hook.EscapePressed += OnEscape;
            hook.EnterPressed += OnEnter;
            hook.UndoPressed += OnUndo;
            hook.CanTakeEscape = delegate { return overlay != null && overlay.Visible; };
            hook.CanTakeEnter = delegate { return overlay != null && overlay.Visible; };
            hook.CanTakeUndo = delegate
            {
                return overlay != null && overlay.Visible && !overlay.IsEditingText;
            };
            hook.Install();

            try
            {
                SystemEvents.SessionSwitch += OnSession;
            }
            catch
            {
            }
            EnableAutostart();

            icon = new NotifyIcon();
            icon.Icon = MakeIcon();
            icon.Text = "LocalShot";
            icon.Visible = true;
            MenuItem shot = new MenuItem("Сделать снимок", delegate { OpenFromHotkey(); });
            MenuItem exit = new MenuItem("Выход", delegate { ExitApp(); });
            string uninstaller = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "Uninstall.exe");
            if (File.Exists(uninstaller))
            {
                MenuItem remove = new MenuItem("Удалить LocalShot", delegate { StartUninstall(uninstaller); });
                icon.ContextMenu = new ContextMenu(new MenuItem[] { shot, remove, exit });
            }
            else
                icon.ContextMenu = new ContextMenu(new MenuItem[] { shot, exit });

            retry = new System.Windows.Forms.Timer();
            retry.Interval = 3000;
            retry.Tick += OnRetry;
            retry.Start();
            GC.KeepAlive(handle);
        }

        void OnPrint()
        {
            if (!running || invokeTarget.IsDisposed)
                return;
            try
            {
                invokeTarget.BeginInvoke((Action)delegate { OpenFromHotkey(); });
            }
            catch
            {
            }
        }

        void OnEscape()
        {
            if (!running || invokeTarget.IsDisposed)
                return;
            try
            {
                invokeTarget.BeginInvoke((Action)delegate
                {
                    if (overlay != null && overlay.Visible)
                        overlay.DoEscape();
                });
            }
            catch
            {
            }
        }

        void OnUndo()
        {
            if (!running || invokeTarget.IsDisposed)
                return;
            try
            {
                invokeTarget.BeginInvoke((Action)delegate
                {
                    if (overlay != null && overlay.Visible)
                        overlay.Undo();
                });
            }
            catch
            {
            }
        }

        static void StartUninstall(string uninstaller)
        {
            try
            {
                ProcessStartInfo info = new ProcessStartInfo();
                info.FileName = uninstaller;
                info.UseShellExecute = true;
                Process.Start(info);
            }
            catch
            {
            }
        }

        void OnEnter()
        {
            if (!running || invokeTarget.IsDisposed)
                return;
            try
            {
                invokeTarget.BeginInvoke((Action)delegate
                {
                    if (overlay != null && overlay.Visible)
                        overlay.DoEnter();
                });
            }
            catch
            {
            }
        }

        void OpenFromHotkey()
        {
            if (!running)
                return;
            try
            {
                if (overlay == null || overlay.IsDisposed)
                    overlay = new CaptureOverlay();
                if (overlay.Visible)
                    return;
                overlay.Open();
            }
            catch
            {
            }
        }

        void OnRetry(object sender, EventArgs e)
        {
            retryTicks++;
            if (!hook.IsInstalled)
                hook.Install();
            else if (retryTicks % 20 == 0 && (overlay == null || !overlay.Visible))
                hook.Reinstall();
        }

        void OnSession(object sender, SessionSwitchEventArgs e)
        {
            if (!running)
                return;
            if (e.Reason != SessionSwitchReason.SessionUnlock &&
                e.Reason != SessionSwitchReason.SessionLogon)
                return;
            try
            {
                invokeTarget.BeginInvoke((Action)delegate
                {
                    if (running)
                        hook.Reinstall();
                });
            }
            catch
            {
            }
        }

        void ExitApp()
        {
            running = false;
            retry.Stop();
            try
            {
                SystemEvents.SessionSwitch -= OnSession;
            }
            catch
            {
            }
            hook.Dispose();
            icon.Visible = false;
            icon.Dispose();
            Application.Exit();
        }

        static void EnableAutostart()
        {
            try
            {
                if (Admin.IsElevated && Admin.RegisterLogonTask())
                {
                    using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                        @"Software\Microsoft\Windows\CurrentVersion\Run", true))
                    {
                        if (key != null)
                            key.DeleteValue("LocalShot", false);
                    }
                    return;
                }

                string quoted = "\"" + Application.ExecutablePath + "\"";
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key == null)
                        return;
                    object current = key.GetValue("LocalShot");
                    if (current as string != quoted)
                        key.SetValue("LocalShot", quoted);
                }
            }
            catch
            {
            }
        }

        static Bitmap iconBitmap;

        static Icon MakeIcon()
        {
            Bitmap bmp = new Bitmap(32, 32);
            iconBitmap = bmp;
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(28, 28, 28));
                using (Brush frame = new SolidBrush(Color.White))
                    g.FillRectangle(frame, 5, 8, 22, 15);
                using (Pen pen = new Pen(Color.FromArgb(255, 59, 48), 2f))
                    g.DrawRectangle(pen, 6, 9, 19, 12);
            }
            return Icon.FromHandle(bmp.GetHicon());
        }
    }
}
