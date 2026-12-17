using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace LocalShot
{
    enum HookKey
    {
        Print,
        Escape,
        Enter,
        Undo,
        Copy,
        Save
    }

    // Низкоуровневый хук клавиатуры живёт в собственном потоке со своим циклом сообщений.
    // Раньше он сидел в потоке интерфейса: стоило интерфейсу задуматься (копирование, снимок экрана),
    // и тормозила вся клавиатура в системе, а Windows молча снимала хук по таймауту.
    // Здесь колбэк только решает, забрать ли клавишу, и отправляет событие дальше, ничего не ожидая.
    sealed class KeyboardHook : IDisposable
    {
        const int WhKeyboardLl = 13;
        const int VkSnapshot = 0x2C;
        const int VkEscape = 0x1B;
        const int VkReturn = 0x0D;
        const int VkControl = 0x11;
        const int VkShift = 0x10;
        const int VkMenu = 0x12;
        const int VkLWin = 0x5B;
        const int VkRWin = 0x5C;
        const int VkC = 0x43;
        const int VkS = 0x53;
        const int VkZ = 0x5A;
        const int LlkhfUp = 0x80;

        const uint WmQuit = 0x0012;
        const uint WmTimer = 0x0113;
        const uint WmReinstall = 0x8001;

        // Хук переставляется раз в минуту: так он снова оказывается первым в цепочке,
        // даже если Windows его сняла или кто-то встал перед ним.
        const uint ReinstallMs = 60000;

        delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        readonly HookProc proc;
        readonly bool[] taken = new bool[256];
        readonly ManualResetEvent ready = new ManualResetEvent(false);
        Thread thread;
        volatile uint threadId;
        IntPtr hook;
        int lastPrintTick;
        bool disposed;

        // Состояние окна снимка: пишет поток интерфейса, читает поток хука.
        public volatile bool OverlayActive;
        public volatile bool EditingText;

        // Вызывается в потоке хука: обработчик должен только поставить работу в очередь.
        public event Action<HookKey> KeyPressed;

        public KeyboardHook()
        {
            proc = Callback;
        }

        public void Start()
        {
            if (thread != null)
                return;
            thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Name = "LocalShot keyboard hook";
            thread.Priority = ThreadPriority.Highest;
            thread.Start();
            ready.WaitOne(3000);
        }

        public void Reinstall()
        {
            uint id = threadId;
            if (id != 0)
                PostThreadMessage(id, WmReinstall, IntPtr.Zero, IntPtr.Zero);
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            uint id = threadId;
            if (id != 0)
                PostThreadMessage(id, WmQuit, IntPtr.Zero, IntPtr.Zero);
            if (thread != null)
                thread.Join(1500);
        }

        void Run()
        {
            threadId = GetCurrentThreadId();
            MSG msg;
            PeekMessage(out msg, IntPtr.Zero, 0, 0, 0);
            Install();
            ready.Set();
            UIntPtr timer = SetTimer(IntPtr.Zero, UIntPtr.Zero, ReinstallMs, IntPtr.Zero);
            while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == WmTimer || msg.message == WmReinstall)
                {
                    Install();
                    continue;
                }
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
            KillTimer(IntPtr.Zero, timer);
            if (hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(hook);
                hook = IntPtr.Zero;
            }
        }

        // Ставит новый хук и только потом снимает старый, чтобы не было окна без хука.
        void Install()
        {
            IntPtr fresh = SetWindowsHookEx(WhKeyboardLl, proc, GetModuleHandle("user32.dll"), 0);
            if (fresh == IntPtr.Zero)
                fresh = SetWindowsHookEx(WhKeyboardLl, proc, IntPtr.Zero, 0);
            if (fresh == IntPtr.Zero)
            {
                Log.Write("SetWindowsHookEx failed: " + Marshal.GetLastWin32Error());
                return;
            }
            IntPtr old = hook;
            hook = fresh;
            if (old != IntPtr.Zero)
                UnhookWindowsHookEx(old);
        }

        IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && lParam != IntPtr.Zero)
            {
                try
                {
                    if (Handle(lParam))
                        return (IntPtr)1;
                }
                catch
                {
                }
            }
            return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }

        bool Handle(IntPtr lParam)
        {
            int vk = Marshal.ReadInt32(lParam);
            int flags = Marshal.ReadInt32(lParam, 8);
            if (vk < 0 || vk > 255)
                return false;
            bool up = (flags & LlkhfUp) != 0;
            if (up)
            {
                if (!taken[vk])
                    return false;
                taken[vk] = false;
                return true;
            }
            // Автоповтор зажатой клавиши, которую мы уже забрали: глотаем молча.
            if (taken[vk])
                return true;

            HookKey key;
            if (!Match(vk, out key))
                return false;
            taken[vk] = true;
            if (key == HookKey.Print)
            {
                int now = Environment.TickCount;
                if (unchecked(now - lastPrintTick) < 300)
                    return true;
                lastPrintTick = now;
            }
            Action<HookKey> handler = KeyPressed;
            if (handler != null)
                handler(key);
            return true;
        }

        bool Match(int vk, out HookKey key)
        {
            key = HookKey.Print;
            if (vk == VkSnapshot)
            {
                // Alt+PrtSc, Ctrl+PrtSc и Win+PrtSc остаются системе.
                return !BlockedModifiers();
            }
            if (!OverlayActive)
                return false;
            switch (vk)
            {
                case VkEscape:
                    key = HookKey.Escape;
                    return !BlockedModifiers();
                case VkReturn:
                    key = HookKey.Enter;
                    return !BlockedModifiers();
                case VkZ:
                    key = HookKey.Undo;
                    return !EditingText && OnlyControl();
                case VkC:
                    key = HookKey.Copy;
                    return !EditingText && OnlyControl();
                case VkS:
                    key = HookKey.Save;
                    return !EditingText && OnlyControl();
            }
            return false;
        }

        static bool BlockedModifiers()
        {
            return Down(VkControl) || Down(VkMenu) || Down(VkLWin) || Down(VkRWin);
        }

        static bool OnlyControl()
        {
            return Down(VkControl) && !Down(VkShift) && !Down(VkMenu) && !Down(VkLWin) && !Down(VkRWin);
        }

        static bool Down(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int vKey);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("kernel32.dll")]
        static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        static extern int GetMessage(out MSG msg, IntPtr hWnd, uint min, uint max);

        [DllImport("user32.dll")]
        static extern bool PeekMessage(out MSG msg, IntPtr hWnd, uint min, uint max, uint remove);

        [DllImport("user32.dll")]
        static extern bool TranslateMessage(ref MSG msg);

        [DllImport("user32.dll")]
        static extern IntPtr DispatchMessage(ref MSG msg);

        [DllImport("user32.dll")]
        static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr id, uint elapse, IntPtr timerFunc);

        [DllImport("user32.dll")]
        static extern bool KillTimer(IntPtr hWnd, UIntPtr id);
    }
}
