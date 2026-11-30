using SnapClip.Native;

namespace SnapClip.Services;

public static class PasteHelper
{
    public static async Task RestoreFocusAndPasteAsync(IntPtr targetHwnd)
    {
        if (targetHwnd == IntPtr.Zero) return;

        // 等用户松开 Win / Alt / Shift 修饰键，避免与 Ctrl+V 串键
        int waited = 0;
        while (waited < 300 && (Win32.IsKeyDown(Win32.VK_LWIN) || Win32.IsKeyDown(Win32.VK_RWIN) || Win32.IsKeyDown(Win32.VK_MENU)))
        {
            await Task.Delay(20);
            waited += 20;
        }

        Win32.ForceForegroundWindow(targetHwnd);
        // 留出 110ms 让目标应用（如 QQ / 微信 / 终端）的输入焦点就绪
        await Task.Delay(110);
        await Win32.SendCtrlVAsync();
    }
}
