using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace receive_function_keys
{
    public class GlobalKeyboardHook : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const int LLKHF_INJECTED = 0x00000010;

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public int vkCode;
            public int scanCode;
            public int flags;
            public int time;
            public IntPtr dwExtraInfo;
        }

        private LowLevelKeyboardProc _proc;
        private IntPtr _hookID = IntPtr.Zero;

        public event EventHandler<GlobalKeyEventArgs> KeyDown;
        public event EventHandler<GlobalKeyEventArgs> KeyUp;

        /// <summary>
        /// When set, every keyboard event seen by the hook is reported here (diagnostics).
        /// </summary>
        public volatile Action<string> DiagnosticTrace;

        private readonly System.Collections.Generic.HashSet<int> _physicalModifiers =
            new System.Collections.Generic.HashSet<int>();

        /// <summary>
        /// True while any modifier key is physically held down on the keyboard.
        /// </summary>
        public bool AnyPhysicalModifierDown
        {
            get { lock (_physicalModifiers) { return _physicalModifiers.Count > 0; } }
        }

        private static bool IsModifierVk(int vk)
        {
            switch ((Keys)vk)
            {
                case Keys.LShiftKey: case Keys.RShiftKey: case Keys.ShiftKey:
                case Keys.LControlKey: case Keys.RControlKey: case Keys.ControlKey:
                case Keys.LMenu: case Keys.RMenu: case Keys.Menu:
                case Keys.LWin: case Keys.RWin:
                    return true;
                default:
                    return false;
            }
        }

        public GlobalKeyboardHook()
        {
            _proc = HookCallback;
        }

        public void Hook()
        {
            if (_hookID == IntPtr.Zero)
            {
                _hookID = SetHook(_proc);
            }
        }

        public void Unhook()
        {
            if (_hookID != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hookID);
                _hookID = IntPtr.Zero;
            }
        }

        private IntPtr SetHook(LowLevelKeyboardProc proc)
        {
            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule)
            {
                return SetWindowsHookEx(WH_KEYBOARD_LL, proc,
                    GetModuleHandle(curModule.ModuleName), 0);
            }
        }

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                bool isKeyDown = (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN);
                bool isKeyUp = (wParam == (IntPtr)WM_KEYUP || wParam == (IntPtr)WM_SYSKEYUP);

                if (isKeyDown || isKeyUp)
                {
                    KBDLLHOOKSTRUCT hookStruct = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));

                    // Diagnostic trace (only active for a short window around an action)
                    var trace = DiagnosticTrace;
                    if (trace != null)
                    {
                        string src = (hookStruct.flags & LLKHF_INJECTED) == 0 ? "physical"
                            : hookStruct.dwExtraInfo == KeySender.InjectedMarker ? "this-app"
                            : $"injected(extra=0x{hookStruct.dwExtraInfo.ToInt64():X})";
                        trace($"[hook] {(isKeyDown ? "DOWN" : "UP  ")} {(Keys)hookStruct.vkCode} vk=0x{hookStruct.vkCode:X2} scan=0x{hookStruct.scanCode:X2} flags=0x{hookStruct.flags:X2} {src} t={hookStruct.time}");
                    }

                    // Track the physical state of modifier keys. GetAsyncKeyState cannot be
                    // trusted here: PowerToys reports Ctrl as released while a remapped
                    // shortcut (Ctrl+F9 -> F13) is active, even though the finger is still on it.
                    if ((hookStruct.flags & LLKHF_INJECTED) == 0 && IsModifierVk(hookStruct.vkCode))
                    {
                        lock (_physicalModifiers)
                        {
                            if (isKeyDown) _physicalModifiers.Add(hookStruct.vkCode);
                            else _physicalModifiers.Remove(hookStruct.vkCode);
                        }
                    }

                    // Ignore only keys injected by this application (to avoid loops).
                    // Keys injected by other tools (e.g. PowerToys Keyboard Manager
                    // remapping Ctrl+F9 -> F13) must still be processed.
                    if ((hookStruct.flags & LLKHF_INJECTED) != 0 &&
                        hookStruct.dwExtraInfo == KeySender.InjectedMarker)
                    {
                        return CallNextHookEx(_hookID, nCode, wParam, lParam);
                    }

                    Keys key = (Keys)hookStruct.vkCode;
                    var args = new GlobalKeyEventArgs(key);

                    if (isKeyDown)
                    {
                        KeyDown?.Invoke(this, args);
                    }
                    else if (isKeyUp)
                    {
                        KeyUp?.Invoke(this, args);
                    }

                    if (args.Handled)
                    {
                        // Block the key
                        return (IntPtr)1;
                    }
                }
            }
            return CallNextHookEx(_hookID, nCode, wParam, lParam);
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        public void Dispose()
        {
            Unhook();
        }
    }

    public class GlobalKeyEventArgs : EventArgs
    {
        public Keys Key { get; }
        public bool Handled { get; set; } = false;

        public GlobalKeyEventArgs(Keys key)
        {
            this.Key = key;
        }
    }
}
