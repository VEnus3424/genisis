using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Clipador
{
    // Global hotkey through a low-level keyboard hook. Unlike RegisterHotKey it does not steal the key:
    // the game still receives it (same behaviour as Medal/ShadowPlay).
    class GlobalHotkey : IDisposable
    {
        delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc fn, IntPtr hMod, uint threadId);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

        const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;

        readonly LowLevelKeyboardProc proc; // keep the delegate alive
        IntPtr hook;
        int key;
        bool ctrl, alt, shift, win;
        bool isDown;

        public event Action Pressed;
        public string Text { get; private set; }

        public GlobalHotkey(string spec)
        {
            Parse(spec);
            proc = Callback;
            using (Process cur = Process.GetCurrentProcess())
                hook = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(cur.MainModule.ModuleName), 0);
        }

        void Parse(string spec)
        {
            key = (int)Keys.F8;
            foreach (string raw in spec.Split('+'))
            {
                string t = raw.Trim().ToLowerInvariant();
                if (t == "ctrl" || t == "control") ctrl = true;
                else if (t == "alt") alt = true;
                else if (t == "shift") shift = true;
                else if (t == "win") win = true;
                else if (t.Length > 0)
                {
                    Keys k;
                    if (t.Length == 1 && char.IsDigit(t[0])) t = "D" + t;
                    if (Enum.TryParse(t, true, out k)) key = (int)k;
                }
            }
            Text = (ctrl ? "Ctrl+" : "") + (alt ? "Alt+" : "") + (shift ? "Shift+" : "") + (win ? "Win+" : "") + ((Keys)key).ToString();
        }

        static bool Held(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

        IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                int vk = Marshal.ReadInt32(lParam);
                if (vk == key)
                {
                    if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                    {
                        if (!isDown)
                        {
                            isDown = true;
                            bool ok = Held(0x11) == ctrl && Held(0x12) == alt && Held(0x10) == shift && (Held(0x5B) || Held(0x5C)) == win;
                            Action h = Pressed;
                            if (ok && h != null) h();
                        }
                    }
                    else if (msg == WM_KEYUP || msg == WM_SYSKEYUP) isDown = false;
                }
            }
            return CallNextHookEx(hook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
        }
    }
}
