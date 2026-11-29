using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using SnapClip.Native;
using WpfApplication = System.Windows.Application;

namespace SnapClip.Services;

public sealed class HotkeyService : IDisposable
{
    private const int HotkeyIdCapture = 0x1001;
    private const int HotkeyIdClipboardAlt = 0x1002;
    private const uint LLKHF_INJECTED = 0x10;

    private const uint VK_LSHIFT = 0xA0;
    private const uint VK_RSHIFT = 0xA1;
    private const uint VK_LCONTROL = 0xA2;
    private const uint VK_RCONTROL = 0xA3;
    private const uint VK_LMENU = 0xA4;
    private const uint VK_RMENU = 0xA5;

    private HwndSource? _messageWindow;
    private IntPtr _keyboardHook = IntPtr.Zero;
    private Win32.LowLevelKeyboardProc? _hookProc;

    // 钩子内自维护物理修饰键状态，避免 GetAsyncKeyState 异步滞后导致漏拦
    private bool _leftWinDown;
    private bool _rightWinDown;
    private bool _ctrlDown;
    private bool _altDown;
    private bool _shiftDown;
    private bool _swallowNextVUp;
    private bool _interceptWinV = true;

    public event Action? CaptureRequested;
    public event Action? ClipboardRequested;
    public event Action? ClipboardUpdated;

    public bool InterceptWinV
    {
        get => _interceptWinV;
        set
        {
            if (_interceptWinV == value) return;
            _interceptWinV = value;
            if (value) InstallKeyboardHook();
            else UninstallKeyboardHook();
        }
    }

    public void Start()
    {
        var parameters = new HwndSourceParameters("SnapClip_MessageHost")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ParentWindow = new IntPtr(-3) // HWND_MESSAGE
        };
        _messageWindow = new HwndSource(parameters);
        _messageWindow.AddHook(WndProc);

        var hwnd = _messageWindow.Handle;
        Win32.AddClipboardFormatListener(hwnd);

        // Ctrl + Alt + A 截图
        Win32.RegisterHotKey(hwnd, HotkeyIdCapture,
            Win32.MOD_CONTROL | Win32.MOD_ALT | Win32.MOD_NOREPEAT, Win32.VK_A);

        // Alt + V 备用剪贴板热键
        Win32.RegisterHotKey(hwnd, HotkeyIdClipboardAlt,
            Win32.MOD_ALT | Win32.MOD_NOREPEAT, Win32.VK_V);

        if (_interceptWinV)
            InstallKeyboardHook();
    }

    private void InstallKeyboardHook()
    {
        if (_keyboardHook != IntPtr.Zero) return;
        ResetModifierStates();
        _hookProc = HookCallback;
        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        IntPtr hMod = Win32.GetModuleHandle(curModule?.ModuleName);
        _keyboardHook = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, _hookProc, hMod, 0);
        if (_keyboardHook == IntPtr.Zero)
        {
            // 兜底传 IntPtr.Zero
            _keyboardHook = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, _hookProc, IntPtr.Zero, 0);
        }
    }

    private void UninstallKeyboardHook()
    {
        if (_keyboardHook == IntPtr.Zero) return;
        Win32.UnhookWindowsHookEx(_keyboardHook);
        _keyboardHook = IntPtr.Zero;
        ResetModifierStates();
    }

    private void ResetModifierStates()
    {
        _leftWinDown = false;
        _rightWinDown = false;
        _ctrlDown = false;
        _altDown = false;
        _shiftDown = false;
        _swallowNextVUp = false;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _interceptWinV)
        {
            var kb = Marshal.PtrToStructure<Win32.KBDLLHOOKSTRUCT>(lParam);

            // 放行程序注入的虚拟按键（避免 SendInput 重入造成卡死或卸载钩子）
            if ((kb.flags & LLKHF_INJECTED) != 0)
                return Win32.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

            int msg = wParam.ToInt32();
            bool isDown = msg == Win32.WM_KEYDOWN || msg == Win32.WM_SYSKEYDOWN;
            bool isUp = msg == Win32.WM_KEYUP || msg == Win32.WM_SYSKEYUP;

            switch (kb.vkCode)
            {
                case Win32.VK_LWIN:
                    if (isDown) _leftWinDown = true;
                    else if (isUp) _leftWinDown = false;
                    break;
                case Win32.VK_RWIN:
                    if (isDown) _rightWinDown = true;
                    else if (isUp) _rightWinDown = false;
                    break;
                case VK_LCONTROL:
                case VK_RCONTROL:
                    if (isDown) _ctrlDown = true;
                    else if (isUp) _ctrlDown = false;
                    break;
                case VK_LMENU:
                case VK_RMENU:
                    if (isDown) _altDown = true;
                    else if (isUp) _altDown = false;
                    break;
                case VK_LSHIFT:
                case VK_RSHIFT:
                    if (isDown) _shiftDown = true;
                    else if (isUp) _shiftDown = false;
                    break;
            }

            if (kb.vkCode == Win32.VK_V)
            {
                if (isDown)
                {
                    bool winDown = _leftWinDown || _rightWinDown
                                   || Win32.IsKeyDown(Win32.VK_LWIN) || Win32.IsKeyDown(Win32.VK_RWIN);
                    bool otherMod = _ctrlDown || _altDown || _shiftDown;

                    if (winDown && !otherMod)
                    {
                        _swallowNextVUp = true;
                        // 必须异步发送掩码键和弹窗，绝不在 WH_KEYBOARD_LL 回调内同步调 SendInput
                        WpfApplication.Current?.Dispatcher.BeginInvoke(() =>
                        {
                            Win32.SendDummyKeyToSuppressStartMenu();
                            ClipboardRequested?.Invoke();
                        });
                        return (IntPtr)1;
                    }
                }
                else if (isUp && _swallowNextVUp)
                {
                    _swallowNextVUp = false;
                    return (IntPtr)1;
                }
            }
        }
        return Win32.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (id == HotkeyIdCapture)
            {
                CaptureRequested?.Invoke();
                handled = true;
            }
            else if (id == HotkeyIdClipboardAlt)
            {
                ClipboardRequested?.Invoke();
                handled = true;
            }
        }
        else if (msg == Win32.WM_CLIPBOARDUPDATE)
        {
            ClipboardUpdated?.Invoke();
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        UninstallKeyboardHook();
        if (_messageWindow != null)
        {
            var hwnd = _messageWindow.Handle;
            Win32.UnregisterHotKey(hwnd, HotkeyIdCapture);
            Win32.UnregisterHotKey(hwnd, HotkeyIdClipboardAlt);
            Win32.RemoveClipboardFormatListener(hwnd);
            _messageWindow.RemoveHook(WndProc);
            _messageWindow.Dispose();
            _messageWindow = null;
        }
    }
}
