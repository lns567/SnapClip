using SnapClip.Native;

namespace SnapClip.Services;

public static class PasteHelper
{
    public static async Task RestoreFocusAndPasteAsync(IntPtr targetHwnd)
    {
        if (targetHwnd == IntPtr.Zero) return;

        // 等用户松开 Win / Alt 键（最多等 260ms），避免组合键串味
        int waited = 0;
        while (waited < 260 && (Win32.IsKeyDown(Win32.VK_LWIN) || Win32.IsKeyDown(Win32.VK_RWIN) || Win32.IsKeyDown(Win32.VK_MENU)))
        {
            await Task.Delay(20);
            waited += 20;
        }

        Win32.SetForegroundWindow(targetHwnd);
        await Task.Delay(70);
        Win32.SendCtrlV();
    }
}
