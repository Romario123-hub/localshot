using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("LocalShot")]
[assembly: AssemblyProduct("LocalShot")]
[assembly: AssemblyVersion("2.0.0.0")]
[assembly: AssemblyFileVersion("2.0.0.0")]

namespace LocalShot
{
    static class Program
    {
        public const string RouterTitle = "LocalShot.Router";
        public const string CaptureMessageName = "LocalShot.Capture";

        static Mutex instanceMutex;

        [STAThread]
        static void Main()
        {
            SetProcessDPIAware();
            string[] args = Environment.GetCommandLineArgs();
            // Старый режим вспомогательного процесса для буфера обмена больше не нужен.
            if (args.Length >= 2 && args[1] == "--clipboard")
                return;

            // Уже запущена копия (обычно от администратора из планировщика)? Просим её сделать снимок
            // и выходим — без лишнего окна UAC.
            if (SignalRunningInstance())
                return;

            if (!Admin.IsElevated && Admin.TryRelaunchElevated())
                return;

            bool created;
            instanceMutex = new Mutex(true, @"Local\LocalShot", out created);
            if (!created)
            {
                SignalRunningInstance();
                return;
            }

            try
            {
                // Задача планировщика ставила приоритет «ниже среднего» — под нагрузкой это давало задержки.
                Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.AboveNormal;
            }
            catch
            {
            }

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
            {
                Log.Write("UI exception: " + e.Exception);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
            {
                Log.Write("Fatal: " + e.ExceptionObject);
            };

            try
            {
                Directory.CreateDirectory(ClipboardImage.Folder);
                MachineSettings.ClaimPrintScreen();
            }
            catch (Exception ex)
            {
                Log.Write("Startup settings: " + ex.Message);
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new TrayContext());
            GC.KeepAlive(instanceMutex);
        }

        static bool SignalRunningInstance()
        {
            IntPtr router = FindWindowEx(new IntPtr(-3), IntPtr.Zero, null, RouterTitle);
            if (router == IntPtr.Zero)
                return false;
            uint message = RegisterWindowMessage(CaptureMessageName);
            return message != 0 && PostMessage(router, message, IntPtr.Zero, IntPtr.Zero);
        }

        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern uint RegisterWindowMessage(string name);

        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    }

    // Невидимое окно-адресат: принимает просьбу «сделай снимок» от второй копии программы,
    // в том числе от копии без прав администратора (для этого сообщение пропускается фильтром UIPI).
    sealed class Router : NativeWindow
    {
        readonly uint captureMessage;
        public event Action CaptureRequested;

        public Router()
        {
            captureMessage = Program.RegisterWindowMessage(Program.CaptureMessageName);
            CreateParams cp = new CreateParams();
            cp.Caption = Program.RouterTitle;
            cp.Parent = new IntPtr(-3); // HWND_MESSAGE
            CreateHandle(cp);
            try
            {
                ChangeWindowMessageFilterEx(Handle, captureMessage, 1, IntPtr.Zero);
            }
            catch
            {
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (captureMessage != 0 && m.Msg == (int)captureMessage)
            {
                Action handler = CaptureRequested;
                if (handler != null)
                    handler();
                return;
            }
            base.WndProc(ref m);
        }

        [DllImport("user32.dll")]
        static extern bool ChangeWindowMessageFilterEx(IntPtr hWnd, uint msg, uint action, IntPtr info);
    }

    sealed class TrayContext : ApplicationContext
    {
        readonly NotifyIcon icon;
        readonly KeyboardHook hook;
        readonly Control ui;
        readonly Router router;
        readonly IntPtr iconHandle;
        CaptureOverlay overlay;
        string lastSaved;
        bool running = true;

        public TrayContext()
        {
            ui = new Control();
            ui.CreateControl();
            GC.KeepAlive(ui.Handle);

            router = new Router();
            router.CaptureRequested += delegate { OpenDelayed(150); };

            hook = new KeyboardHook();
            hook.KeyPressed += OnHookKey;
            hook.Start();

            try
            {
                SystemEvents.SessionSwitch += OnSession;
                SystemEvents.PowerModeChanged += OnPower;
            }
            catch
            {
            }

            icon = new NotifyIcon();
            Bitmap picture = MakeIconBitmap();
            iconHandle = picture.GetHicon();
            picture.Dispose();
            icon.Icon = Icon.FromHandle(iconHandle);
            icon.Text = "LocalShot — Print Screen";
            icon.MouseDoubleClick += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                    OpenDelayed(200);
            };
            icon.BalloonTipClicked += delegate { ShowSaved(); };

            MenuItem shot = new MenuItem("Сделать снимок\tPrint Screen", delegate { OpenDelayed(250); });
            shot.DefaultItem = true;
            MenuItem folder = new MenuItem("Открыть папку со снимками", delegate { OpenFolder(); });
            MenuItem log = new MenuItem("Журнал ошибок", delegate { OpenLog(); });
            MenuItem exit = new MenuItem("Выход", delegate { ExitApp(); });
            string uninstaller = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "Uninstall.exe");
            if (File.Exists(uninstaller))
            {
                MenuItem remove = new MenuItem("Удалить LocalShot", delegate { Run(uninstaller, null); });
                icon.ContextMenu = new ContextMenu(new MenuItem[] { shot, folder, new MenuItem("-"), log, remove, exit });
            }
            else
                icon.ContextMenu = new ContextMenu(new MenuItem[] { shot, folder, new MenuItem("-"), log, exit });
            icon.Visible = true;

            ThreadPool.QueueUserWorkItem(delegate { Autostart.Ensure(); });
            Log.Write("Started v" + Assembly.GetExecutingAssembly().GetName().Version +
                (Admin.IsElevated ? " (admin)" : " (user)"));
        }

        CaptureOverlay Overlay
        {
            get
            {
                if (overlay == null || overlay.IsDisposed)
                {
                    overlay = new CaptureOverlay();
                    overlay.VisibleChanged += delegate { hook.OverlayActive = overlay.Visible; };
                    overlay.EditingChanged += delegate { hook.EditingText = overlay.IsEditingText; };
                    overlay.Saved += OnSaved;
                    overlay.Failed += delegate(string message)
                    {
                        icon.ShowBalloonTip(4000, "LocalShot", message, ToolTipIcon.Error);
                    };
                }
                return overlay;
            }
        }

        // Поток хука: только ставим работу в очередь интерфейса и сразу возвращаемся.
        void OnHookKey(HookKey key)
        {
            if (!running)
                return;
            try
            {
                ui.BeginInvoke((Action)delegate { HandleKey(key); });
            }
            catch
            {
            }
        }

        void HandleKey(HookKey key)
        {
            if (!running)
                return;
            if (key == HookKey.Print)
            {
                OpenCapture();
                return;
            }
            if (overlay != null && overlay.Visible)
                overlay.HandleKey(key);
        }

        void OpenCapture()
        {
            if (!running)
                return;
            try
            {
                CaptureOverlay current = Overlay;
                if (!current.Visible)
                    current.Open();
            }
            catch (Exception ex)
            {
                Log.Write("Open: " + ex);
            }
        }

        // Из меню и по двойному щелчку — с паузой, чтобы меню успело исчезнуть с экрана.
        void OpenDelayed(int ms)
        {
            System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
            timer.Interval = ms;
            timer.Tick += delegate
            {
                timer.Stop();
                timer.Dispose();
                OpenCapture();
            };
            timer.Start();
        }

        void OnSaved(string path)
        {
            lastSaved = path;
            icon.ShowBalloonTip(3000, "Снимок сохранён", Path.GetFileName(path) + "\nНажмите, чтобы открыть папку", ToolTipIcon.Info);
        }

        void ShowSaved()
        {
            if (!string.IsNullOrEmpty(lastSaved) && File.Exists(lastSaved))
                Run("explorer.exe", "/select,\"" + lastSaved + "\"");
            else
                OpenFolder();
        }

        static void OpenFolder()
        {
            try
            {
                Directory.CreateDirectory(ClipboardImage.Folder);
            }
            catch
            {
            }
            Run("explorer.exe", "\"" + ClipboardImage.Folder + "\"");
        }

        static void OpenLog()
        {
            if (!File.Exists(Log.Path))
                Log.Write("Журнал пуст");
            Run("notepad.exe", "\"" + Log.Path + "\"");
        }

        static void Run(string file, string arguments)
        {
            try
            {
                ProcessStartInfo info = new ProcessStartInfo();
                info.FileName = file;
                if (arguments != null)
                    info.Arguments = arguments;
                info.UseShellExecute = true;
                Process.Start(info);
            }
            catch (Exception ex)
            {
                Log.Write("Run " + file + ": " + ex.Message);
            }
        }

        void OnSession(object sender, SessionSwitchEventArgs e)
        {
            if (running && (e.Reason == SessionSwitchReason.SessionUnlock ||
                e.Reason == SessionSwitchReason.SessionLogon ||
                e.Reason == SessionSwitchReason.ConsoleConnect ||
                e.Reason == SessionSwitchReason.RemoteConnect))
                hook.Reinstall();
        }

        void OnPower(object sender, PowerModeChangedEventArgs e)
        {
            if (running && e.Mode == PowerModes.Resume)
                hook.Reinstall();
        }

        void ExitApp()
        {
            running = false;
            try
            {
                SystemEvents.SessionSwitch -= OnSession;
                SystemEvents.PowerModeChanged -= OnPower;
            }
            catch
            {
            }
            hook.Dispose();
            icon.Visible = false;
            icon.Dispose();
            DestroyIcon(iconHandle);
            if (overlay != null)
                overlay.Dispose();
            router.DestroyHandle();
            ExitThread();
        }

        static Bitmap MakeIconBitmap()
        {
            Bitmap bmp = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(28, 28, 28));
                using (Brush frame = new SolidBrush(Color.White))
                    g.FillRectangle(frame, 5, 8, 22, 15);
                using (Pen pen = new Pen(Color.FromArgb(255, 59, 48), 2f))
                    g.DrawRectangle(pen, 6, 9, 19, 12);
            }
            return bmp;
        }

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr handle);
    }

    static class Autostart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string StateKey = @"Software\LocalShot";

        // В фоне и только когда надо: раньше задача планировщика пересоздавалась при каждом запуске
        // (до 8 секунд ожидания schtasks в потоке интерфейса).
        public static void Ensure()
        {
            try
            {
                string exe = Application.ExecutablePath;
                if (Admin.IsElevated)
                {
                    string registered = null;
                    using (RegistryKey state = Registry.CurrentUser.OpenSubKey(StateKey, false))
                    {
                        if (state != null)
                            registered = state.GetValue("TaskExe") as string;
                    }
                    bool ok = string.Equals(registered, exe, StringComparison.OrdinalIgnoreCase) && Admin.TaskExists();
                    if (!ok)
                    {
                        ok = Admin.RegisterLogonTask(exe);
                        if (ok)
                        {
                            using (RegistryKey state = Registry.CurrentUser.CreateSubKey(StateKey))
                                state.SetValue("TaskExe", exe);
                        }
                        Log.Write("Logon task " + (ok ? "registered" : "NOT registered"));
                    }
                    if (ok)
                    {
                        using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKey, true))
                        {
                            if (run != null)
                                run.DeleteValue("LocalShot", false);
                        }
                        return;
                    }
                }
                string quoted = "\"" + exe + "\"";
                using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (run != null && (run.GetValue("LocalShot") as string) != quoted)
                        run.SetValue("LocalShot", quoted);
                }
            }
            catch (Exception ex)
            {
                Log.Write("Autostart: " + ex.Message);
            }
        }
    }
}
