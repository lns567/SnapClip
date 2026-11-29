using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows;
using SnapClip.Models;
using SnapClip.Native;
using SnapClip.Services;
using SnapClip.Views;
using Forms = System.Windows.Forms;
using DrawingPoint = System.Drawing.Point;

namespace SnapClip;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private ClipboardService? _clipboardService;
    private HotkeyService? _hotkeyService;
    private ClipboardWindow? _clipboardWindow;
    private CaptureWindow? _activeCaptureWindow;
    private Forms.NotifyIcon? _trayIcon;
    private Icon? _generatedIcon;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, "SnapClip_SingleInstance_Mutex_v1", out bool isNew);
        if (!isNew)
        {
            Shutdown();
            return;
        }

        _clipboardService = new ClipboardService();
        _clipboardWindow = new ClipboardWindow(_clipboardService);
        _clipboardWindow.RequestCapture += StartScreenCapture;
        _clipboardWindow.RequestPinImage += PinClipItem;
        _clipboardWindow.RequestAnnotateImage += AnnotateClipItem;

        _hotkeyService = new HotkeyService();
        _hotkeyService.CaptureRequested += StartScreenCapture;
        _hotkeyService.ClipboardRequested += ToggleClipboardPopup;
        _hotkeyService.ClipboardUpdated += () => _clipboardService.OnSystemClipboardUpdated();
        _hotkeyService.Start();

        SetupTrayIcon();

        // 启动后释放临时初始化内存，保持极低常驻占用
        _ = Task.Delay(600).ContinueWith(_ => Win32.TrimWorkingSet());
    }

    private void SetupTrayIcon()
    {
        _generatedIcon = CreateTrayIcon();

        var menu = new Forms.ContextMenuStrip();
        menu.Font = new Font("Microsoft YaHei UI", 9.2f);

        var captureItem = new Forms.ToolStripMenuItem("截图  (Ctrl + Alt + A)");
        captureItem.Click += (_, _) => Dispatcher.Invoke(StartScreenCapture);

        var clipItem = new Forms.ToolStripMenuItem("剪贴板历史  (Win + V / Alt + V)");
        clipItem.Click += (_, _) => Dispatcher.Invoke(ToggleClipboardPopup);

        var winVToggle = new Forms.ToolStripMenuItem("接管系统 Win + V")
        {
            CheckOnClick = true,
            Checked = _hotkeyService?.InterceptWinV ?? true
        };
        winVToggle.CheckedChanged += (_, _) =>
        {
            if (_hotkeyService != null)
                _hotkeyService.InterceptWinV = winVToggle.Checked;
        };

        var startupToggle = new Forms.ToolStripMenuItem("开机自动启动")
        {
            CheckOnClick = true,
            Checked = StartupService.IsAutoStartEnabled()
        };
        startupToggle.CheckedChanged += (_, _) => StartupService.SetAutoStart(startupToggle.Checked);

        var openFolderItem = new Forms.ToolStripMenuItem("打开图片缓存目录");
        openFolderItem.Click += (_, _) =>
        {
            if (_clipboardService != null && Directory.Exists(_clipboardService.ImagesDirectory))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = _clipboardService.ImagesDirectory,
                    UseShellExecute = true
                });
            }
        };

        var clearItem = new Forms.ToolStripMenuItem("清空未收藏历史");
        clearItem.Click += (_, _) => Dispatcher.Invoke(() => _clipboardService?.ClearUnpinned());

        var exitItem = new Forms.ToolStripMenuItem("退出 SnapClip");
        exitItem.Click += (_, _) => Dispatcher.Invoke(Shutdown);

        menu.Items.Add(captureItem);
        menu.Items.Add(clipItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(winVToggle);
        menu.Items.Add(startupToggle);
        menu.Items.Add(openFolderItem);
        menu.Items.Add(clearItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = _generatedIcon,
            Text = "SnapClip · Ctrl+Alt+A 截图 · Win+V 剪贴板",
            Visible = true,
            ContextMenuStrip = menu
        };

        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
                Dispatcher.Invoke(ToggleClipboardPopup);
        };

        _trayIcon.ShowBalloonTip(2200, "SnapClip 已就绪", "Ctrl+Alt+A 截图 · Win+V / Alt+V 打开剪贴板", Forms.ToolTipIcon.None);
    }

    private void ToggleClipboardPopup()
    {
        if (_clipboardWindow == null) return;

        if (_clipboardWindow.IsVisible)
        {
            _clipboardWindow.HideAndTrim();
            return;
        }

        // 记录呼出前的活动窗口，方便选择条目后自动粘贴回原位置
        IntPtr prevHwnd = Win32.GetForegroundWindow();
        _clipboardWindow.ShowPopup(prevHwnd);
    }

    private void StartScreenCapture()
    {
        if (_clipboardService == null) return;
        if (_activeCaptureWindow != null && _activeCaptureWindow.IsVisible) return;

        _clipboardWindow?.Hide();

        uint selfPid = (uint)Environment.ProcessId;
        var snapshot = ScreenCaptureService.CaptureVirtualScreen(selfPid);

        var capWin = new CaptureWindow(snapshot, _clipboardService);
        WireCaptureWindowEvents(capWin);
        _activeCaptureWindow = capWin;
        capWin.Show();
    }

    private void AnnotateBitmap(Bitmap bmp)
    {
        if (_clipboardService == null)
        {
            bmp.Dispose();
            return;
        }
        if (_activeCaptureWindow != null && _activeCaptureWindow.IsVisible)
        {
            bmp.Dispose();
            return;
        }

        var capWin = new CaptureWindow(bmp, _clipboardService);
        WireCaptureWindowEvents(capWin);
        _activeCaptureWindow = capWin;
        capWin.Show();
    }

    private void WireCaptureWindowEvents(CaptureWindow capWin)
    {
        capWin.Closed += (_, _) =>
        {
            if (_activeCaptureWindow == capWin)
                _activeCaptureWindow = null;
        };
        capWin.RequestNotifyToast += msg =>
        {
            _trayIcon?.ShowBalloonTip(1500, "SnapClip", msg, Forms.ToolTipIcon.None);
        };
        capWin.RequestPinResult += (bmp, left, top, w, h) =>
        {
            if (_clipboardService == null)
            {
                bmp.Dispose();
                return;
            }
            var pin = new PinWindow(bmp, _clipboardService, left, top, w, h);
            pin.RequestAnnotate += AnnotateBitmap;
            pin.Show();
            bmp.Dispose();
        };
    }

    private void PinClipItem(ClipItem item)
    {
        if (_clipboardService == null || string.IsNullOrEmpty(item.FullImagePath) || !File.Exists(item.FullImagePath))
            return;

        using var fs = new FileStream(item.FullImagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var bmp = new Bitmap(fs);
        var pin = new PinWindow(bmp, _clipboardService);
        pin.RequestAnnotate += AnnotateBitmap;
        pin.Show();
    }

    private void AnnotateClipItem(ClipItem item)
    {
        if (string.IsNullOrEmpty(item.FullImagePath) || !File.Exists(item.FullImagePath))
            return;

        using var fs = new FileStream(item.FullImagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var temp = new Bitmap(fs);
        var clone = (Bitmap)temp.Clone();
        AnnotateBitmap(clone);
    }

    private static Icon CreateTrayIcon()
    {
        using var bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            // 圆角清透主题蓝底
            using var path = new GraphicsPath();
            int r = 8;
            path.AddArc(2, 2, r * 2, r * 2, 180, 90);
            path.AddArc(30 - r * 2, 2, r * 2, r * 2, 270, 90);
            path.AddArc(30 - r * 2, 30 - r * 2, r * 2, r * 2, 0, 90);
            path.AddArc(2, 30 - r * 2, r * 2, r * 2, 90, 90);
            path.CloseFigure();

            // 精密石墨黑机身底色
            using var bg = new LinearGradientBrush(new DrawingPoint(0, 0), new DrawingPoint(32, 32),
                Color.FromArgb(255, 36, 38, 44),
                Color.FromArgb(255, 20, 21, 23));
            g.FillPath(bg, path);

            // 纯白精密光学取景框四角
            using var pen = new Pen(Color.White, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLines(pen, [new DrawingPoint(8, 13), new DrawingPoint(8, 8), new DrawingPoint(13, 8)]);
            g.DrawLines(pen, [new DrawingPoint(19, 8), new DrawingPoint(24, 8), new DrawingPoint(24, 13)]);
            g.DrawLines(pen, [new DrawingPoint(8, 19), new DrawingPoint(8, 24), new DrawingPoint(13, 24)]);
            g.DrawLines(pen, [new DrawingPoint(19, 24), new DrawingPoint(24, 24), new DrawingPoint(24, 19)]);

            // 中央徕卡朱红标志点
            using var dot = new SolidBrush(Color.FromArgb(255, 224, 62, 45));
            g.FillEllipse(dot, 13f, 13f, 6f, 6f);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(hIcon);
            return (Icon)tmp.Clone();
        }
        finally
        {
            Win32.DestroyIcon(hIcon);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _hotkeyService?.Dispose();
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        _generatedIcon?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
