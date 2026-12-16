using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace ScreenFormat;

/// <summary>
/// Перехватывает системные клавиши раньше Windows: Win+Shift+S и PrtScn.
/// Обычная регистрация хоткея тут не подходит: эти сочетания уже заняты самой Windows,
/// и RegisterHotKey вернёт отказ. Хук видит каждое нажатие и может его «съесть».
/// </summary>
internal sealed class ShortcutHook : IDisposable
{
    private const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
    private const uint LLKHF_INJECTED = 0x10;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const int VK_S = 0x53, VK_SNAPSHOT = 0x2C;
    private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C;

    private readonly Native.LowLevelKeyboardProc _proc;   // ссылка нужна, иначе сборщик мусора удалит делегат и хук упадёт
    private readonly Action _onTriggered;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private IntPtr _hook;
    private bool _swallowingWinShiftS;
    private bool _swallowingPrint;

    /// <summary>Перехватывать Win+Shift+S (вместо ножниц).</summary>
    public bool WinShiftS { get; set; }

    /// <summary>Перехватывать PrtScn (вместо снимка всего экрана или «Ножниц»).</summary>
    public bool PrintScreen { get; set; }

    /// <summary>Нужен ли хук хоть для одного сочетания.</summary>
    public bool Active => WinShiftS || PrintScreen;

    public ShortcutHook(Action onTriggered)
    {
        _onTriggered = onTriggered;
        _proc = Proc;
    }

    public bool Install()
    {
        if (_hook != IntPtr.Zero) return true;
        _hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
        return _hook != IntPtr.Zero;
    }

    public void Uninstall()
    {
        if (_hook == IntPtr.Zero) return;
        Native.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        _swallowingWinShiftS = false;
        _swallowingPrint = false;
    }

    public void Dispose() => Uninstall();

    private static bool Held(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;

    private IntPtr Proc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var key = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            bool injected = (key.flags & LLKHF_INJECTED) != 0;
            int msg = wParam.ToInt32();
            bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
            bool up = msg == WM_KEYUP || msg == WM_SYSKEYUP;

            if (!injected)
            {
                if (PrintScreen && key.vkCode == VK_SNAPSHOT)
                {
                    // PrtScn без Ctrl, Alt и Win: свой выделитель. С модификаторами оставляем системе.
                    if (!Held(VK_CONTROL) && !Held(VK_MENU) && !Held(VK_LWIN) && !Held(VK_RWIN))
                    {
                        if (down)
                        {
                            if (!_swallowingPrint)
                            {
                                _swallowingPrint = true;
                                _dispatcher.BeginInvoke(_onTriggered);
                            }
                            return (IntPtr)1;   // и первое нажатие, и автоповтор не отдаём системе
                        }
                        if (up && _swallowingPrint)
                        {
                            _swallowingPrint = false;
                            return (IntPtr)1;
                        }
                    }
                }

                if (WinShiftS && key.vkCode == VK_S)
                {
                    if (down && _swallowingWinShiftS) return (IntPtr)1;   // автоповтор удерживаемой клавиши

                    if (down && (Held(VK_LWIN) || Held(VK_RWIN)) && Held(VK_SHIFT) && !Held(VK_CONTROL) && !Held(VK_MENU))
                    {
                        _swallowingWinShiftS = true;
                        MaskStartMenu();
                        _dispatcher.BeginInvoke(_onTriggered);   // хук должен отработать мгновенно, всё тяжёлое потом
                        return (IntPtr)1;                        // система сочетание не увидит, ножницы не запустятся
                    }

                    if (up && _swallowingWinShiftS)
                    {
                        _swallowingWinShiftS = false;
                        return (IntPtr)1;
                    }
                }
            }
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    /// <summary>Пустое нажатие «неназначенной» клавиши, пока Win зажата. Без него Windows решила бы, что
    /// Win нажимали отдельно, и при отпускании открыла бы меню «Пуск».</summary>
    private static void MaskStartMenu()
    {
        var inputs = new Native.INPUT[2];
        inputs[0].type = 1;   // INPUT_KEYBOARD
        inputs[0].u.ki = new Native.KEYBDINPUT { wVk = 0xE8 };
        inputs[1].type = 1;
        inputs[1].u.ki = new Native.KEYBDINPUT { wVk = 0xE8, dwFlags = KEYEVENTF_KEYUP };
        Native.SendInput(2, inputs, Marshal.SizeOf<Native.INPUT>());
    }
}
