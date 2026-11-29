using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapClip.Native;
using SnapClip.Services;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;

namespace SnapClip.Views;

public partial class PinWindow : Window
{
    private readonly ClipboardService _clipboardService;
    private Bitmap? _sourceBitmap;
    private readonly double _baseDipWidth;
    private readonly double _baseDipHeight;
    private double _zoom = 1.0;
    private readonly DispatcherTimer _hudTimer;

    public event Action<Bitmap>? RequestAnnotate;

    public PinWindow(Bitmap sourceBitmap, ClipboardService clipboardService, double? initialLeft = null, double? initialTop = null, double? initialWidth = null, double? initialHeight = null)
    {
        InitializeComponent();
        _clipboardService = clipboardService;
        _sourceBitmap = (Bitmap)sourceBitmap.Clone();

        var bmpSource = ToBitmapImage(_sourceBitmap);
        PinImage.Source = bmpSource;

        _baseDipWidth = initialWidth ?? Math.Min(_sourceBitmap.Width, 960);
        _baseDipHeight = initialHeight ?? (_baseDipWidth * _sourceBitmap.Height / Math.Max(1, _sourceBitmap.Width));

        Width = Math.Max(48, _baseDipWidth);
        Height = Math.Max(48, _baseDipHeight);

        if (initialLeft.HasValue && initialTop.HasValue)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = initialLeft.Value;
            Top = initialTop.Value;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        _hudTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(950) };
        _hudTimer.Tick += (_, _) =>
        {
            HudBadge.Visibility = Visibility.Collapsed;
            _hudTimer.Stop();
        };

        Closed += (_, _) =>
        {
            PinImage.Source = null;
            _sourceBitmap?.Dispose();
            _sourceBitmap = null;
            _ = Task.Delay(250).ContinueWith(_ => Win32.TrimWorkingSet());
        };
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        Win32.ApplyWin11RoundedCorners(hwnd);
    }

    private void ShowHud(string text)
    {
        HudBadgeText.Text = text;
        HudBadge.Visibility = Visibility.Visible;
        _hudTimer.Stop();
        _hudTimer.Start();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1 && e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void Window_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            Close();
    }

    private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            double delta = e.Delta > 0 ? 0.08 : -0.08;
            Opacity = Math.Clamp(Opacity + delta, 0.28, 1.0);
            ShowHud($"不透明度 {(int)Math.Round(Opacity * 100)}%");
            return;
        }

        double factor = e.Delta > 0 ? 1.1 : 1.0 / 1.1;
        double newZoom = Math.Clamp(_zoom * factor, 0.2, 4.0);
        if (Math.Abs(newZoom - _zoom) < 0.001) return;

        double centerX = Left + Width * 0.5;
        double centerY = Top + Height * 0.5;

        _zoom = newZoom;
        Width = Math.Max(36, _baseDipWidth * _zoom);
        Height = Math.Max(36, _baseDipHeight * _zoom);
        Left = centerX - Width * 0.5;
        Top = centerY - Height * 0.5;

        ShowHud($"{(int)Math.Round(_zoom * 100)}%");
    }

    private void Window_KeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
        }
        else if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            CopyImage();
        }
        else if (e.Key == Key.S && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            SaveImage();
        }
    }

    private void Window_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        HoverBorder.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE0, 0x3E, 0x2D));
        HoverBorder.BorderThickness = new Thickness(1.5);
    }

    private void Window_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        HoverBorder.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xDC, 0xDF, 0xE4));
        HoverBorder.BorderThickness = new Thickness(1);
    }

    private void CopyImage()
    {
        if (_sourceBitmap == null) return;
        _clipboardService.AddCapturedImageAndCopy(_sourceBitmap);
        ShowHud("已复制");
    }

    private void SaveImage()
    {
        if (_sourceBitmap == null) return;
        var dlg = new SaveFileDialog
        {
            Title = "保存贴图",
            Filter = "PNG 图片 (*.png)|*.png|JPEG 图片 (*.jpg)|*.jpg",
            FileName = $"SnapClip_{DateTime.Now:yyyyMMdd_HHmmss}.png"
        };
        if (dlg.ShowDialog() == true)
        {
            var fmt = dlg.FileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                ? ImageFormat.Jpeg
                : ImageFormat.Png;
            _sourceBitmap.Save(dlg.FileName, fmt);
            ShowHud("已保存");
        }
    }

    private void CopyMenu_Click(object sender, RoutedEventArgs e) => CopyImage();
    private void SaveMenu_Click(object sender, RoutedEventArgs e) => SaveImage();

    private void AnnotateMenu_Click(object sender, RoutedEventArgs e)
    {
        if (_sourceBitmap == null) return;
        var clone = (Bitmap)_sourceBitmap.Clone();
        Close();
        RequestAnnotate?.Invoke(clone);
    }

    private void ResetSizeMenu_Click(object sender, RoutedEventArgs e)
    {
        double cx = Left + Width * 0.5;
        double cy = Top + Height * 0.5;
        _zoom = 1.0;
        Width = _baseDipWidth;
        Height = _baseDipHeight;
        Left = cx - Width * 0.5;
        Top = cy - Height * 0.5;
        Opacity = 1.0;
        ShowHud("100%");
    }

    private void TopmostMenu_Click(object sender, RoutedEventArgs e)
    {
        Topmost = TopmostMenu.IsChecked;
    }

    private void CloseMenu_Click(object sender, RoutedEventArgs e) => Close();

    private static BitmapImage ToBitmapImage(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        ms.Position = 0;
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = ms;
        img.EndInit();
        img.Freeze();
        return img;
    }
}
