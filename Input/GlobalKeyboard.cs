using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;

namespace DazzlePad.Input
{
    /// <summary>
    /// Глобальный хук клавиатуры (WH_KEYBOARD_LL): ловит нажатия, даже когда окно свёрнуто или открыта игра.
    /// Нажатия не перехватываются — игра/Discord их тоже получают (кроме режима записи сочетания).
    /// </summary>
    public sealed class GlobalKeyboard : IDisposable
    {
        const int WH_KEYBOARD_LL = 13;
        const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;

        [StructLayout(LayoutKind.Sequential)]
        struct KBDLLHOOKSTRUCT
        {
            public uint vkCode, scanCode, flags, time;
            public IntPtr dwExtraInfo;
        }

        delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SetWindowsHookEx(int idHook, HookProc fn, IntPtr hMod, uint threadId);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);

        readonly HookProc _proc;   // держим ссылку, иначе GC соберёт делегат
        IntPtr _hook = IntPtr.Zero;
        readonly bool[] _down = new bool[256];
        readonly Dispatcher _dispatcher;

        Action<Hotkey?>? _capture;  // режим записи сочетания: null = отмена/очистка
        Action? _captureCancel;

        /// <summary>Нажатие не-модификатора вместе с текущими модификаторами (без автоповтора). Вызывается в UI-потоке.</summary>
        public event Action<Hotkey>? Pressed;

        public bool IsRunning => _hook != IntPtr.Zero;
        public bool IsCapturing => _capture != null;

        public GlobalKeyboard()
        {
            _proc = HookCallback;
            _dispatcher = Dispatcher.CurrentDispatcher;
        }

        public bool Start()
        {
            if (_hook != IntPtr.Zero) return true;
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
            return _hook != IntPtr.Zero;
        }

        public void Dispose()
        {
            if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }

        /// <summary>Записать следующее сочетание. Esc — отмена, Backspace/Delete — очистить.</summary>
        public void BeginCapture(Action<Hotkey?> onDone, Action onCancel)
        {
            _captureCancel?.Invoke();
            _capture = onDone;
            _captureCancel = onCancel;
        }

        public void CancelCapture()
        {
            var c = _captureCancel;
            _capture = null;
            _captureCancel = null;
            c?.Invoke();
        }

        static bool IsModifier(int vk) => vk is 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C;

        static ModifierKeys CurrentMods()
        {
            var m = ModifierKeys.None;
            if ((GetAsyncKeyState(0x11) & 0x8000) != 0) m |= ModifierKeys.Control;
            if ((GetAsyncKeyState(0x10) & 0x8000) != 0) m |= ModifierKeys.Shift;
            if ((GetAsyncKeyState(0x12) & 0x8000) != 0) m |= ModifierKeys.Alt;
            if ((GetAsyncKeyState(0x5B) & 0x8000) != 0 || (GetAsyncKeyState(0x5C) & 0x8000) != 0) m |= ModifierKeys.Windows;
            return m;
        }

        IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try
                {
                    var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    int msg = (int)wParam;
                    int vk = (int)(k.vkCode & 0xFF);
                    bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                    bool up = msg == WM_KEYUP || msg == WM_SYSKEYUP;

                    if (!IsModifier(vk))
                    {
                        if (up) _down[vk] = false;
                        else if (down && !_down[vk])   // первое нажатие, не автоповтор
                        {
                            _down[vk] = true;
                            var hk = new Hotkey(CurrentMods(), KeyInterop.KeyFromVirtualKey(vk));

                            if (_capture != null)
                            {
                                var cb = _capture;
                                var cancel = _captureCancel;
                                _capture = null;
                                _captureCancel = null;
                                if (hk.Mods == ModifierKeys.None && hk.Key == Key.Escape)
                                    _dispatcher.BeginInvoke(new Action(() => cancel?.Invoke()));
                                else if (hk.Mods == ModifierKeys.None && (hk.Key == Key.Back || hk.Key == Key.Delete))
                                    _dispatcher.BeginInvoke(new Action(() => cb(null)));
                                else
                                    _dispatcher.BeginInvoke(new Action(() => cb(hk)));
                                return (IntPtr)1;   // не пропускаем записываемое нажатие дальше
                            }

                            var handler = Pressed;
                            if (handler != null)
                                _dispatcher.BeginInvoke(new Action(() => handler(hk)));
                        }
                    }
                }
                catch { /* хук должен быть максимально живучим */ }
            }
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }
    }
}
