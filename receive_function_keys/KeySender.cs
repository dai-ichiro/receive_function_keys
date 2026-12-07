using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace receive_function_keys
{
    public static class KeySender
    {
        // Marker placed in dwExtraInfo so the global hook can recognize (and ignore)
        // keys injected by this application, while still accepting keys injected by
        // other tools such as PowerToys Keyboard Manager.
        public static readonly IntPtr InjectedMarker = new IntPtr(0x52464B53); // "RFKS"

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        private const uint MAPVK_VK_TO_VSC = 0;

        /// <summary>
        /// Returns true while any modifier key (Shift / Ctrl / Alt / Win) is held down.
        /// </summary>
        public static bool AnyModifierPressed()
        {
            int[] vks = { (int)Keys.ShiftKey, (int)Keys.ControlKey, (int)Keys.Menu, (int)Keys.LWin, (int)Keys.RWin };
            foreach (int vk in vks)
            {
                if ((GetAsyncKeyState(vk) & 0x8000) != 0)
                {
                    return true;
                }
            }
            return false;
        }

        private struct INPUT
        {
            public uint type;
            public InputUnion u;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        private const int INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_UNICODE = 0x0004;

        public static void SendText(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            List<INPUT> inputs = new List<INPUT>();
            foreach (char c in text)
            {
                INPUT inputDown = new INPUT
                {
                    type = INPUT_KEYBOARD,
                    u = new InputUnion
                    {
                        ki = new KEYBDINPUT
                        {
                            wVk = 0,
                            wScan = c,
                            dwFlags = KEYEVENTF_UNICODE,
                            time = 0,
                            dwExtraInfo = InjectedMarker
                        }
                    }
                };

                INPUT inputUp = new INPUT
                {
                    type = INPUT_KEYBOARD,
                    u = new InputUnion
                    {
                        ki = new KEYBDINPUT
                        {
                            wVk = 0,
                            wScan = c,
                            dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP,
                            time = 0,
                            dwExtraInfo = InjectedMarker
                        }
                    }
                };

                inputs.Add(inputDown);
                inputs.Add(inputUp);
            }

            if (inputs.Count > 0)
            {
                SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf(typeof(INPUT)));
            }
        }

        public static void SendKey(Keys key, int holdTimeMs = 50)
        {
            // Extract modifiers
            bool shift = (key & Keys.Shift) == Keys.Shift;
            bool ctrl = (key & Keys.Control) == Keys.Control;
            bool alt = (key & Keys.Alt) == Keys.Alt;

            // Extract base key (remove modifiers)
            Keys baseKey = key & ~Keys.Modifiers;

            List<INPUT> inputs = new List<INPUT>();

            // Modifiers Down
            // Use the left-side virtual keys (as a physical keyboard does).
            // Office (e.g. PowerPoint key tips) does not react reliably to the
            // generic VK_MENU / VK_CONTROL / VK_SHIFT without a scan code.
            if (shift) AddKeyInput(inputs, Keys.LShiftKey, false);
            if (ctrl) AddKeyInput(inputs, Keys.LControlKey, false);
            if (alt) AddKeyInput(inputs, Keys.LMenu, false);

            // Base Key Down
            if (baseKey != Keys.None) AddKeyInput(inputs, baseKey, false);

            // Send Down Events
            if (inputs.Count > 0)
            {
                SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf(typeof(INPUT)));
            }

            // Wait
            if (holdTimeMs > 0)
            {
                System.Threading.Thread.Sleep(holdTimeMs);
            }

            inputs.Clear();

            // Base Key Up
            if (baseKey != Keys.None) AddKeyInput(inputs, baseKey, true);

            // Modifiers Up
            if (alt) AddKeyInput(inputs, Keys.LMenu, true);
            if (ctrl) AddKeyInput(inputs, Keys.LControlKey, true);
            if (shift) AddKeyInput(inputs, Keys.LShiftKey, true);

            // Send Up Events
            if (inputs.Count > 0)
            {
                SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf(typeof(INPUT)));
            }
        }

        private static void AddKeyInput(List<INPUT> inputs, Keys k, bool up)
        {
            INPUT input = new INPUT();
            input.type = INPUT_KEYBOARD;
            input.u = new InputUnion();
            input.u.ki = new KEYBDINPUT();
            input.u.ki.wVk = (ushort)k;
            // Fill in the hardware scan code like a real keyboard would
            input.u.ki.wScan = (ushort)MapVirtualKey((uint)k, MAPVK_VK_TO_VSC);
            input.u.ki.dwFlags = up ? KEYEVENTF_KEYUP : 0;
            input.u.ki.dwExtraInfo = InjectedMarker;

            if (IsExtendedKey(k))
            {
                input.u.ki.dwFlags |= KEYEVENTF_EXTENDEDKEY;
            }

            inputs.Add(input);
        }

        private static bool IsExtendedKey(Keys k)
        {
            return k == Keys.Up || k == Keys.Down || k == Keys.Left || k == Keys.Right ||
                   k == Keys.Insert || k == Keys.Delete || k == Keys.Home || k == Keys.End ||
                   k == Keys.Prior || k == Keys.Next ||
                   k == Keys.NumLock || k == Keys.PrintScreen || k == Keys.Divide ||
                   k == Keys.RControlKey || k == Keys.RMenu;
        }
    }
}
