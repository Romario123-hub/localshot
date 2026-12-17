using System;
using System.Runtime.InteropServices;

namespace LocalShot
{
    sealed class KeyboardHook : IDisposable
    {
        const int WhKeyboardLl = 13;
        const int VkSnapshot = 0x2C;
        const int VkEscape = 0x1B;
        const int VkReturn = 0x0D;
        const int VkControl = 0x11;
        const int VkShift = 0x10;
        const int VkZ = 0x5A;
        const int VkMenu = 0x12;
        const int VkLWin = 0x5B;
        const int VkRWin = 0x5C;
        const int LlkhfUp = 0x80;

        delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        readonly HookProc proc;
        IntPtr hook;
        int lastShotTick;
        bool swallowEscapeUp;
        bool swallowEnterUp;
        bool swallowUndoUp;
        bool disposed;

        public event Action PrintScreen;
        public event Action EscapePressed;
        public event Action EnterPressed;
        public event Action UndoPressed;
        public Func<bool> CanTakeEscape;
        public Func<bool> CanTakeEnter;
        public Func<bool> CanTakeUndo;

        public bool IsInstalled
        {
            get { return hook != IntPtr.Zero; }
        }

        public KeyboardHook()
        {
            proc = Callback;
        }

        public bool Install()
        {
            if (hook != IntPtr.Zero)
                return true;
            IntPtr module = GetModuleHandle("user32.dll");
            hook = SetWindowsHookEx(WhKeyboardLl, proc, module, 0);
            if (hook == IntPtr.Zero)
                hook = SetWindowsHookEx(WhKeyboardLl, proc, IntPtr.Zero, 0);
            return hook != IntPtr.Zero;
        }

        public void Reinstall()
        {
            Uninstall();
            Install();
        }

        public void Uninstall()
        {
            if (hook == IntPtr.Zero)
                return;
            UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            Uninstall();
        }

        IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0 && lParam != IntPtr.Zero)
                {
                    int vk = Marshal.ReadInt32(lParam);
                    int flags = Marshal.ReadInt32(lParam, 8);
                    bool up = (flags & LlkhfUp) != 0;
                    if (vk == VkZ && OnlyControl())
                    {
                        if (!up)
                        {
                            if (Ask(CanTakeUndo))
                            {
                                swallowUndoUp = true;
                                Action handler = UndoPressed;
                                if (handler != null)
                                    handler();
                                return (IntPtr)1;
                            }
                        }
                        else if (swallowUndoUp)
                        {
                            swallowUndoUp = false;
                            return (IntPtr)1;
                        }
                    }
                    if (vk == VkSnapshot && !BlockedModifiers())
                    {
                        if (!up)
                            FirePrint();
                        return (IntPtr)1;
                    }
                    if (vk == VkEscape && !BlockedModifiers())
                    {
                        if (!up)
                        {
                            if (Ask(CanTakeEscape))
                            {
                                swallowEscapeUp = true;
                                Action handler = EscapePressed;
                                if (handler != null)
                                    handler();
                                return (IntPtr)1;
                            }
                        }
                        else if (swallowEscapeUp)
                        {
                            swallowEscapeUp = false;
                            return (IntPtr)1;
                        }
                    }
                    if (vk == VkReturn && !BlockedModifiers())
                    {
                        if (!up)
                        {
                            if (Ask(CanTakeEnter))
                            {
                                swallowEnterUp = true;
                                Action handler = EnterPressed;
                                if (handler != null)
                                    handler();
                                return (IntPtr)1;
                            }
                        }
                        else if (swallowEnterUp)
                        {
                            swallowEnterUp = false;
                            return (IntPtr)1;
                        }
                    }
                }
            }
            catch
            {
            }
            return CallNextHookEx(hook, nCode, wParam, lParam);
        }

        void FirePrint()
        {
            int now = Environment.TickCount;
            if (unchecked(now - lastShotTick) < 350)
                return;
            lastShotTick = now;
            Action handler = PrintScreen;
            if (handler != null)
                handler();
        }

        static bool Ask(Func<bool> predicate)
        {
            if (predicate == null)
                return false;
            try
            {
                return predicate();
            }
            catch
            {
                return false;
            }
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

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int vKey);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        static extern IntPtr GetModuleHandle(string lpModuleName);
    }
}
