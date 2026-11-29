using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using SnapClip.Native;

namespace SnapClip.Services;

public sealed class ScreenSnapshot : IDisposable
{
    public required Bitmap Bitmap { get; init; }
    public required Rectangle VirtualBounds { get; init; }
    public required List<Rectangle> WindowRects { get; init; }

    public void Dispose()
    {
        Bitmap.Dispose();
    }
}

public static class ScreenCaptureService
{
    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "ApplicationFrameWindow"
    };

    public static ScreenSnapshot CaptureVirtualScreen(uint selfPid)
    {
        int left = Win32.GetSystemMetrics(Win32.SM_XVIRTUALSCREEN);
        int top = Win32.GetSystemMetrics(Win32.SM_YVIRTUALSCREEN);
        int width = Win32.GetSystemMetrics(Win32.SM_CXVIRTUALSCREEN);
        int height = Win32.GetSystemMetrics(Win32.SM_CYVIRTUALSCREEN);

        var bounds = new Rectangle(left, top, width, height);
        var windows = EnumerateVisibleWindowRects(bounds, selfPid);

        var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CopyFromScreen(left, top, 0, 0, new Size(width, height), CopyPixelOperation.SourceCopy);
        }

        return new ScreenSnapshot
        {
            Bitmap = bmp,
            VirtualBounds = bounds,
            WindowRects = windows
        };
    }

    private static List<Rectangle> EnumerateVisibleWindowRects(Rectangle virtualBounds, uint selfPid)
    {
        var rects = new List<Rectangle>(32);
        var sb = new StringBuilder(128);

        Win32.EnumWindows((hwnd, _) =>
        {
            if (!Win32.IsWindowVisible(hwnd) || Win32.IsIconic(hwnd))
                return true;

            Win32.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == selfPid) return true;

            if (Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            sb.Clear();
            Win32.GetClassName(hwnd, sb, sb.Capacity);
            var cls = sb.ToString();
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd")
                return true;

            Win32.RECT r;
            if (Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf<Win32.RECT>()) != 0)
            {
                if (!Win32.GetWindowRect(hwnd, out r))
                    return true;
            }

            if (r.Width < 36 || r.Height < 36)
                return true;

            // 裁剪到虚拟桌面内并转为相对于截屏位图左上角的坐标
            int x1 = Math.Max(r.Left, virtualBounds.Left);
            int y1 = Math.Max(r.Top, virtualBounds.Top);
            int x2 = Math.Min(r.Right, virtualBounds.Right);
            int y2 = Math.Min(r.Bottom, virtualBounds.Bottom);

            if (x2 - x1 >= 36 && y2 - y1 >= 36)
            {
                rects.Add(new Rectangle(x1 - virtualBounds.Left, y1 - virtualBounds.Top, x2 - x1, y2 - y1));
            }
            return true;
        }, IntPtr.Zero);

        return rects;
    }
}
