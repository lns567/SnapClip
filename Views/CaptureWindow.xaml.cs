using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SnapClip.Native;
using SnapClip.Services;
using DrawingColor = System.Drawing.Color;
using DrawingPointF = System.Drawing.PointF;
using DrawingRect = System.Drawing.Rectangle;
using MediaBrush = System.Windows.Media.Brush;
using MediaColor = System.Windows.Media.Color;
using MediaPen = System.Windows.Media.Pen;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using WpfButton = System.Windows.Controls.Button;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;
using WpfRectangle = System.Windows.Shapes.Rectangle;

namespace SnapClip.Views;

public enum AnnotationTool
{
    None,
    Rect,
    Ellipse,
    Arrow,
    Pen,
    Mosaic,
    Step,
    Text
}

internal sealed class MosaicCell
{
    public int CellX { get; init; }
    public int CellY { get; init; }
    public int BlockSizePx { get; init; }
    public DrawingColor Color { get; init; }
}

internal sealed class AnnotationItem
{
    public AnnotationTool Tool { get; init; }
    public MediaColor Color { get; init; }
    public double Thickness { get; init; }
    public WpfPoint Start { get; set; }
    public WpfPoint End { get; set; }
    public List<WpfPoint> Points { get; } = [];
    public List<MosaicCell> MosaicCells { get; } = [];
    public HashSet<(int, int)> MosaicVisited { get; } = [];
    public int StepNumber { get; init; }
    public string Text { get; set; } = string.Empty;
    public UIElement? PreviewElement { get; set; }
}

public partial class CaptureWindow : Window
{
    private readonly ScreenSnapshot? _snapshot;
    private readonly Bitmap _sourceBitmap;
    private readonly bool _isStandaloneImageMode;
    private readonly ClipboardService _clipboardService;

    private double _dpiScaleX = 1.0;
    private double _dpiScaleY = 1.0;

    // 独立标注模式下，底图在窗口中的显示区域
    private WpfRect _imageDisplayRect;

    private bool _hasSelection;
    private WpfRect _selection;
    private WpfRect? _hoveredWindowDipRect;

    // 交互状态
    private enum DragMode { None, Creating, Moving, Resizing, Drawing }
    private DragMode _dragMode = DragMode.None;
    private string _resizeHandle = string.Empty;
    private WpfPoint _dragStart;
    private WpfRect _dragStartRect;
    private DateTime _lastClickTime = DateTime.MinValue;

    // 放大镜
    private WriteableBitmap? _magBitmap;
    private string _currentHexColor = "#FFFFFF";

    // 标注状态（默认徕卡朱红）
    private AnnotationTool _activeTool = AnnotationTool.None;
    private MediaColor _activeColor = MediaColor.FromRgb(0xE0, 0x3E, 0x2D);
    private double _activeThickness = 4.5;
    private readonly List<AnnotationItem> _annotations = [];
    private AnnotationItem? _currentAnnotation;
    private WpfPoint _pendingTextPos;

    private readonly Dictionary<string, Border> _handles = [];

    public event Action<Bitmap, double, double, double, double>? RequestPinResult;
    public event Action<string>? RequestNotifyToast;

    // 模式 1：全屏截图
    public CaptureWindow(ScreenSnapshot snapshot, ClipboardService clipboardService)
    {
        InitializeComponent();
        _snapshot = snapshot;
        _sourceBitmap = snapshot.Bitmap;
        _clipboardService = clipboardService;
        _isStandaloneImageMode = false;

        BackdropImage.Source = CreateBitmapSourceFromDrawingBitmap(_sourceBitmap);
        InitHandles();
        InitMagnifier();
    }

    // 模式 2：对已有图片进行二次标注
    public CaptureWindow(Bitmap existingImage, ClipboardService clipboardService)
    {
        InitializeComponent();
        _snapshot = null;
        _sourceBitmap = existingImage;
        _clipboardService = clipboardService;
        _isStandaloneImageMode = true;

        BackdropImage.Source = CreateBitmapSourceFromDrawingBitmap(_sourceBitmap);
        InitHandles();
        InitMagnifier();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        _dpiScaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        _dpiScaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        var hwnd = new WindowInteropHelper(this).Handle;

        if (!_isStandaloneImageMode && _snapshot != null)
        {
            var vb = _snapshot.VirtualBounds;
            // 用 Win32 物理像素坐标精确横跨全部显示器
            Win32.SetWindowPos(hwnd, Win32.HWND_TOPMOST, vb.Left, vb.Top, vb.Width, vb.Height, Win32.SWP_SHOWWINDOW);
            _imageDisplayRect = new WpfRect(0, 0, vb.Width / _dpiScaleX, vb.Height / _dpiScaleY);
            BackdropImage.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
            BackdropImage.VerticalAlignment = VerticalAlignment.Stretch;
        }
        else
        {
            // 二次标注模式：覆盖主工作屏，图片居中完整显示并默认选中整图
            var screen = System.Windows.Forms.Screen.PrimaryScreen ?? System.Windows.Forms.Screen.AllScreens[0];
            var sb = screen.Bounds;
            Win32.SetWindowPos(hwnd, Win32.HWND_TOPMOST, sb.Left, sb.Top, sb.Width, sb.Height, Win32.SWP_SHOWWINDOW);

            double winW = sb.Width / _dpiScaleX;
            double winH = sb.Height / _dpiScaleY;
            double maxW = winW * 0.82;
            double maxH = winH * 0.78;
            double fitScale = Math.Min(1.0, Math.Min(maxW / _sourceBitmap.Width, maxH / _sourceBitmap.Height));
            double dispW = _sourceBitmap.Width * fitScale;
            double dispH = _sourceBitmap.Height * fitScale;
            double left = (winW - dispW) * 0.5;
            double top = (winH - dispH) * 0.5 - 24;

            _imageDisplayRect = new WpfRect(left, top, dispW, dispH);
            BackdropImage.Stretch = Stretch.Fill;
            BackdropImage.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            BackdropImage.VerticalAlignment = VerticalAlignment.Top;
            BackdropImage.Margin = new Thickness(left, top, 0, 0);
            BackdropImage.Width = dispW;
            BackdropImage.Height = dispH;

            _hasSelection = true;
            _selection = _imageDisplayRect;
        }

        UpdateMaskAndVisuals();
        HighlightStyleButtons();
        Activate();
        Focus();
    }

    private void InitHandles()
    {
        string[] names = ["NW", "N", "NE", "E", "SE", "S", "SW", "W"];
        System.Windows.Input.Cursor[] cursors =
        [
            System.Windows.Input.Cursors.SizeNWSE, System.Windows.Input.Cursors.SizeNS,
            System.Windows.Input.Cursors.SizeNESW, System.Windows.Input.Cursors.SizeWE,
            System.Windows.Input.Cursors.SizeNWSE, System.Windows.Input.Cursors.SizeNS,
            System.Windows.Input.Cursors.SizeNESW, System.Windows.Input.Cursors.SizeWE
        ];

        for (int i = 0; i < names.Length; i++)
        {
            var tag = names[i];
            var dot = new Border
            {
                Width = 8,
                Height = 8,
                CornerRadius = new CornerRadius(1.5),
                Background = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(MediaColor.FromRgb(0x18, 0x19, 0x1C)),
                BorderThickness = new Thickness(1.5),
                Cursor = cursors[i],
                Tag = tag,
                Visibility = Visibility.Collapsed
            };
            dot.MouseLeftButtonDown += Handle_MouseLeftButtonDown;
            HandlesCanvas.Children.Add(dot);
            _handles[tag] = dot;
        }
    }

    private void InitMagnifier()
    {
        _magBitmap = new WriteableBitmap(11, 11, 96, 96, PixelFormats.Bgra32, null);
        MagnifierImage.Source = _magBitmap;
    }

    private void Handle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_activeTool != AnnotationTool.None || _isStandaloneImageMode) return;
        if (sender is Border b && b.Tag is string handle)
        {
            _dragMode = DragMode.Resizing;
            _resizeHandle = handle;
            _dragStart = e.GetPosition(RootGrid);
            _dragStartRect = _selection;
            RootGrid.CaptureMouse();
            e.Handled = true;
        }
    }

    private void RootGrid_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (InlineTextBox.Visibility == Visibility.Visible)
        {
            CommitInlineText();
            return;
        }

        var pos = e.GetPosition(RootGrid);

        // 点击了工具条则不干扰
        if (ToolbarHost.Visibility == Visibility.Visible && IsPointOverToolbar(pos))
            return;

        if (!_hasSelection)
        {
            _dragMode = DragMode.Creating;
            _dragStart = pos;
            _selection = new WpfRect(pos, new System.Windows.Size(0, 0));
            RootGrid.CaptureMouse();
            return;
        }

        // 如果激活了标注工具并在选区内点击
        if (_activeTool != AnnotationTool.None)
        {
            if (!_selection.Contains(pos)) return;

            if (_activeTool == AnnotationTool.Step)
            {
                AddStepAnnotation(pos);
                return;
            }
            if (_activeTool == AnnotationTool.Text)
            {
                BeginInlineText(pos);
                return;
            }

            _dragMode = DragMode.Drawing;
            BeginDrawingAnnotation(pos);
            RootGrid.CaptureMouse();
            return;
        }

        // 双击选区直接完成复制（QQ 核心肌肉记忆）
        if (_selection.Contains(pos))
        {
            var now = DateTime.UtcNow;
            if ((now - _lastClickTime).TotalMilliseconds <= 320)
            {
                _lastClickTime = DateTime.MinValue;
                ConfirmCopyAndClose();
                return;
            }
            _lastClickTime = now;

            if (!_isStandaloneImageMode)
            {
                _dragMode = DragMode.Moving;
                _dragStart = pos;
                _dragStartRect = _selection;
                RootGrid.CaptureMouse();
            }
        }
    }

    private void RootGrid_MouseMove(object sender, WpfMouseEventArgs e)
    {
        var pos = e.GetPosition(RootGrid);

        if (_dragMode == DragMode.Creating)
        {
            double x = Math.Min(_dragStart.X, pos.X);
            double y = Math.Min(_dragStart.Y, pos.Y);
            double w = Math.Abs(pos.X - _dragStart.X);
            double h = Math.Abs(pos.Y - _dragStart.Y);
            _selection = ClampRectToBounds(new WpfRect(x, y, w, h));
            HoverWindowBorder.Visibility = Visibility.Collapsed;
            UpdateMaskAndVisuals();
            UpdateMagnifier(pos, visible: true);
            return;
        }

        if (_dragMode == DragMode.Moving)
        {
            double dx = pos.X - _dragStart.X;
            double dy = pos.Y - _dragStart.Y;
            double newX = Math.Clamp(_dragStartRect.X + dx, 0, Math.Max(0, ActualWidth - _dragStartRect.Width));
            double newY = Math.Clamp(_dragStartRect.Y + dy, 0, Math.Max(0, ActualHeight - _dragStartRect.Height));
            _selection = new WpfRect(newX, newY, _dragStartRect.Width, _dragStartRect.Height);
            UpdateMaskAndVisuals();
            return;
        }

        if (_dragMode == DragMode.Resizing)
        {
            double l = _dragStartRect.Left;
            double t = _dragStartRect.Top;
            double r = _dragStartRect.Right;
            double b = _dragStartRect.Bottom;

            if (_resizeHandle.Contains('W')) l = pos.X;
            if (_resizeHandle.Contains('E')) r = pos.X;
            if (_resizeHandle.Contains('N')) t = pos.Y;
            if (_resizeHandle.Contains('S')) b = pos.Y;

            double x = Math.Min(l, r);
            double y = Math.Min(t, b);
            double w = Math.Max(12, Math.Abs(r - l));
            double h = Math.Max(12, Math.Abs(b - t));
            _selection = ClampRectToBounds(new WpfRect(x, y, w, h));
            UpdateMaskAndVisuals();
            UpdateMagnifier(pos, visible: true);
            return;
        }

        if (_dragMode == DragMode.Drawing && _currentAnnotation != null)
        {
            var clamped = new WpfPoint(
                Math.Clamp(pos.X, _selection.Left, _selection.Right),
                Math.Clamp(pos.Y, _selection.Top, _selection.Bottom));
            UpdateDrawingAnnotation(clamped);
            return;
        }

        // 未选区时的窗口吸附与放大镜
        if (!_hasSelection && !_isStandaloneImageMode)
        {
            UpdateHoverWindow(pos);
            UpdateMagnifier(pos, visible: true);
        }
        else
        {
            UpdateMagnifier(pos, visible: false);
            if (_activeTool != AnnotationTool.None && _selection.Contains(pos))
                Cursor = System.Windows.Input.Cursors.Cross;
            else if (_hasSelection && _selection.Contains(pos) && !_isStandaloneImageMode)
                Cursor = System.Windows.Input.Cursors.SizeAll;
            else
                Cursor = System.Windows.Input.Cursors.Arrow;
        }
    }

    private void RootGrid_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragMode == DragMode.Creating)
        {
            RootGrid.ReleaseMouseCapture();
            _dragMode = DragMode.None;

            if (_selection.Width < 8 || _selection.Height < 8)
            {
                // 单击未拖拽：选中悬停吸附的窗口
                if (_hoveredWindowDipRect.HasValue)
                {
                    _selection = _hoveredWindowDipRect.Value;
                    _hasSelection = true;
                }
            }
            else
            {
                _hasSelection = true;
            }

            HoverWindowBorder.Visibility = Visibility.Collapsed;
            UpdateMaskAndVisuals();
            UpdateMagnifier(e.GetPosition(RootGrid), visible: false);
            return;
        }

        if (_dragMode == DragMode.Moving || _dragMode == DragMode.Resizing)
        {
            RootGrid.ReleaseMouseCapture();
            _dragMode = DragMode.None;
            UpdateMaskAndVisuals();
            UpdateMagnifier(e.GetPosition(RootGrid), visible: false);
            return;
        }

        if (_dragMode == DragMode.Drawing)
        {
            RootGrid.ReleaseMouseCapture();
            _dragMode = DragMode.None;
            if (_currentAnnotation != null)
            {
                // 过滤极短误触
                bool valid = _currentAnnotation.Tool switch
                {
                    AnnotationTool.Pen => _currentAnnotation.Points.Count >= 2,
                    AnnotationTool.Mosaic => _currentAnnotation.MosaicCells.Count > 0,
                    _ => (_currentAnnotation.End - _currentAnnotation.Start).Length >= 4
                };
                if (valid)
                    _annotations.Add(_currentAnnotation);
                else if (_currentAnnotation.PreviewElement != null)
                    AnnotationCanvas.Children.Remove(_currentAnnotation.PreviewElement);

                _currentAnnotation = null;
            }
        }
    }

    private void RootGrid_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (InlineTextBox.Visibility == Visibility.Visible)
        {
            InlineTextBox.Visibility = Visibility.Collapsed;
            return;
        }

        // QQ 交互：已选区时右键重新框选，未选区时右键退出
        if (_hasSelection && !_isStandaloneImageMode)
        {
            _hasSelection = false;
            _activeTool = AnnotationTool.None;
            _annotations.Clear();
            AnnotationCanvas.Children.Clear();
            UpdateMaskAndVisuals();
            HighlightToolButtons();
            Cursor = System.Windows.Input.Cursors.Cross;
        }
        else
        {
            CloseAndDispose();
        }
    }

    private void Window_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (InlineTextBox.Visibility == Visibility.Visible) return;

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseAndDispose();
            return;
        }

        if (e.Key == Key.C && !_hasSelection && !_isStandaloneImageMode)
        {
            e.Handled = true;
            _clipboardService.CopyTextDirect(_currentHexColor);
            RequestNotifyToast?.Invoke($"已复制色值 {_currentHexColor}");
            CloseAndDispose();
            return;
        }

        if (!_hasSelection) return;

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            ConfirmCopyAndClose();
        }
        else if (e.Key == Key.Z && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            UndoLastAnnotation();
        }
        else if (e.Key == Key.S && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            SaveSelectionAsFile();
        }
        else if (e.Key == Key.T && (Keyboard.Modifiers == ModifierKeys.None))
        {
            e.Handled = true;
            PinSelectionAndClose();
        }
        else if (e.Key is >= Key.D1 and <= Key.D7 && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            var tool = (AnnotationTool)(e.Key - Key.D1 + 1);
            ToggleTool(tool);
        }
    }

    // =========================================================
    // 窗口吸附、遮罩、句柄与放大镜
    // =========================================================
    private void UpdateHoverWindow(WpfPoint dipPos)
    {
        if (_snapshot == null) return;
        int px = (int)Math.Round(dipPos.X * _dpiScaleX);
        int py = (int)Math.Round(dipPos.Y * _dpiScaleY);

        DrawingRect? hit = null;
        foreach (var r in _snapshot.WindowRects)
        {
            if (r.Contains(px, py))
            {
                hit = r;
                break;
            }
        }

        if (hit.HasValue)
        {
            var dr = new WpfRect(
                hit.Value.Left / _dpiScaleX,
                hit.Value.Top / _dpiScaleY,
                hit.Value.Width / _dpiScaleX,
                hit.Value.Height / _dpiScaleY);
            _hoveredWindowDipRect = dr;
            HoverWindowBorder.Margin = new Thickness(dr.Left, dr.Top, 0, 0);
            HoverWindowBorder.Width = dr.Width;
            HoverWindowBorder.Height = dr.Height;
            HoverWindowBorder.Visibility = Visibility.Visible;
        }
        else
        {
            _hoveredWindowDipRect = null;
            HoverWindowBorder.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateMagnifier(WpfPoint dipPos, bool visible)
    {
        if (!visible || _magBitmap == null)
        {
            MagnifierCard.Visibility = Visibility.Collapsed;
            return;
        }

        int cx = Math.Clamp((int)Math.Round(dipPos.X * _dpiScaleX), 0, _sourceBitmap.Width - 1);
        int cy = Math.Clamp((int)Math.Round(dipPos.Y * _dpiScaleY), 0, _sourceBitmap.Height - 1);

        var pixels = new byte[11 * 11 * 4];
        for (int dy = -5; dy <= 5; dy++)
        {
            int sy = Math.Clamp(cy + dy, 0, _sourceBitmap.Height - 1);
            for (int dx = -5; dx <= 5; dx++)
            {
                int sx = Math.Clamp(cx + dx, 0, _sourceBitmap.Width - 1);
                var c = _sourceBitmap.GetPixel(sx, sy);
                int idx = ((dy + 5) * 11 + (dx + 5)) * 4;
                pixels[idx + 0] = c.B;
                pixels[idx + 1] = c.G;
                pixels[idx + 2] = c.R;
                pixels[idx + 3] = 255;
            }
        }

        _magBitmap.WritePixels(new Int32Rect(0, 0, 11, 11), pixels, 11 * 4, 0);

        var centerColor = _sourceBitmap.GetPixel(cx, cy);
        _currentHexColor = $"#{centerColor.R:X2}{centerColor.G:X2}{centerColor.B:X2}";
        ColorSwatch.Background = new SolidColorBrush(MediaColor.FromRgb(centerColor.R, centerColor.G, centerColor.B));
        MagHexText.Text = _currentHexColor;
        MagRgbText.Text = $"{centerColor.R}, {centerColor.G}, {centerColor.B}";
        MagPosText.Text = $"{cx}, {cy}";

        double cardW = 152;
        double cardH = 186;
        double left = dipPos.X + 20;
        double top = dipPos.Y + 20;
        if (left + cardW > ActualWidth - 8) left = dipPos.X - cardW - 18;
        if (top + cardH > ActualHeight - 8) top = dipPos.Y - cardH - 18;

        Canvas.SetLeft(MagnifierCard, Math.Max(8, left));
        Canvas.SetTop(MagnifierCard, Math.Max(8, top));
        MagnifierCard.Visibility = Visibility.Visible;
    }

    private void UpdateMaskAndVisuals()
    {
        var fullRect = new RectangleGeometry(new WpfRect(0, 0, Math.Max(1, ActualWidth), Math.Max(1, ActualHeight)));
        bool showSelection = _hasSelection || (_dragMode == DragMode.Creating && (_selection.Width >= 2 || _selection.Height >= 2));

        if (showSelection)
        {
            var hole = new RectangleGeometry(_selection);
            DimMaskPath.Data = new CombinedGeometry(GeometryCombineMode.Exclude, fullRect, hole);

            Canvas.SetLeft(SelectionBorder, _selection.Left);
            Canvas.SetTop(SelectionBorder, _selection.Top);
            SelectionBorder.Width = Math.Max(0, _selection.Width);
            SelectionBorder.Height = Math.Max(0, _selection.Height);
            SelectionBorder.Visibility = Visibility.Visible;

            AnnotationCanvas.Clip = new RectangleGeometry(_selection);

            // 尺寸胶囊（显示真实物理像素宽高）
            var pxRect = DipRectToSourcePixelRect(_selection);
            SizeBadgeText.Text = $"{pxRect.Width} × {pxRect.Height}";
            SizeBadge.Visibility = Visibility.Visible;
            double badgeTop = _selection.Top >= 30 ? _selection.Top - 28 : _selection.Top + 6;
            Canvas.SetLeft(SizeBadge, Math.Max(6, _selection.Left));
            Canvas.SetTop(SizeBadge, badgeTop);

            PositionHandles(_hasSelection && _activeTool == AnnotationTool.None && !_isStandaloneImageMode);
            PositionToolbar(_hasSelection);
        }
        else
        {
            // 未框选时不加任何暗色蒙层，画面保持原始清晰明亮
            DimMaskPath.Data = null;
            SelectionBorder.Visibility = Visibility.Collapsed;
            SizeBadge.Visibility = Visibility.Collapsed;
            PositionHandles(false);
            PositionToolbar(false);
        }
    }

    private void PositionHandles(bool show)
    {
        if (!show)
        {
            foreach (var h in _handles.Values) h.Visibility = Visibility.Collapsed;
            return;
        }

        double l = _selection.Left, r = _selection.Right, t = _selection.Top, b = _selection.Bottom;
        double mx = (l + r) * 0.5, my = (t + b) * 0.5;
        double half = 4.5;

        void SetPos(string key, double x, double y)
        {
            var el = _handles[key];
            Canvas.SetLeft(el, x - half);
            Canvas.SetTop(el, y - half);
            el.Visibility = Visibility.Visible;
        }

        SetPos("NW", l, t); SetPos("N", mx, t); SetPos("NE", r, t);
        SetPos("E", r, my); SetPos("SE", r, b); SetPos("S", mx, b);
        SetPos("SW", l, b); SetPos("W", l, my);
    }

    private void PositionToolbar(bool show)
    {
        if (!show)
        {
            ToolbarHost.Visibility = Visibility.Collapsed;
            return;
        }

        ToolbarHost.Visibility = Visibility.Visible;
        ToolbarHost.UpdateLayout();

        double tbW = ToolbarHost.ActualWidth > 0 ? ToolbarHost.ActualWidth : 440;
        double tbH = ToolbarHost.ActualHeight > 0 ? ToolbarHost.ActualHeight : 44;

        double left = _selection.Right - tbW;
        if (left < 10) left = _selection.Left;
        if (left + tbW > ActualWidth - 10) left = ActualWidth - tbW - 10;
        if (left < 10) left = 10;

        double top = _selection.Bottom + 10;
        if (top + tbH > ActualHeight - 10)
        {
            top = _selection.Top - tbH - 10;
            if (top < 10) top = _selection.Bottom - tbH - 10;
        }

        Canvas.SetLeft(ToolbarHost, left);
        Canvas.SetTop(ToolbarHost, Math.Max(8, top));
    }

    private bool IsPointOverToolbar(WpfPoint pos)
    {
        double l = Canvas.GetLeft(ToolbarHost);
        double t = Canvas.GetTop(ToolbarHost);
        if (double.IsNaN(l) || double.IsNaN(t)) return false;
        var rect = new WpfRect(l, t, ToolbarHost.ActualWidth, ToolbarHost.ActualHeight);
        return rect.Contains(pos);
    }

    // =========================================================
    // 标注工具（预览 + 撤销）
    // =========================================================
    private void ToggleTool(AnnotationTool tool)
    {
        _activeTool = _activeTool == tool ? AnnotationTool.None : tool;
        StyleBar.Visibility = _activeTool != AnnotationTool.None ? Visibility.Visible : Visibility.Collapsed;
        ColorPanel.Visibility = _activeTool == AnnotationTool.Mosaic ? Visibility.Collapsed : Visibility.Visible;
        HighlightToolButtons();
        PositionHandles(_hasSelection && _activeTool == AnnotationTool.None && !_isStandaloneImageMode);
        PositionToolbar(_hasSelection);
    }

    private void HighlightToolButtons()
    {
        (WpfButton btn, AnnotationTool tool)[] pairs =
        [
            (ToolRectBtn, AnnotationTool.Rect),
            (ToolEllipseBtn, AnnotationTool.Ellipse),
            (ToolArrowBtn, AnnotationTool.Arrow),
            (ToolPenBtn, AnnotationTool.Pen),
            (ToolMosaicBtn, AnnotationTool.Mosaic),
            (ToolStepBtn, AnnotationTool.Step),
            (ToolTextBtn, AnnotationTool.Text)
        ];

        var activeBg = new SolidColorBrush(MediaColor.FromRgb(0xFD, 0xF1, 0xEF));
        var activeFg = new SolidColorBrush(MediaColor.FromRgb(0xE0, 0x3E, 0x2D));
        var normalFg = new SolidColorBrush(MediaColor.FromRgb(0x3E, 0x43, 0x4E));

        foreach (var (btn, t) in pairs)
        {
            bool active = _activeTool == t;
            btn.Background = active ? activeBg : System.Windows.Media.Brushes.Transparent;
            btn.Foreground = active ? activeFg : normalFg;
        }
    }

    private void HighlightStyleButtons()
    {
        var activeBg = new SolidColorBrush(MediaColor.FromRgb(0xEC, 0xEE, 0xF2));
        foreach (var child in SizePanel.Children.OfType<WpfButton>())
        {
            bool match = double.TryParse(child.Tag?.ToString(), out double v) && Math.Abs(v - _activeThickness) < 0.2;
            child.Background = match ? activeBg : System.Windows.Media.Brushes.Transparent;
        }
        foreach (var child in ColorPanel.Children.OfType<WpfButton>())
        {
            if (child.Content is Ellipse el && child.Tag is string hex)
            {
                var c = (MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(hex);
                bool match = c == _activeColor;
                el.Stroke = match ? new SolidColorBrush(MediaColor.FromRgb(0x14, 0x15, 0x17)) : System.Windows.Media.Brushes.White;
                el.StrokeThickness = match ? 2.2 : 1.5;
            }
        }
    }

    private void BeginDrawingAnnotation(WpfPoint start)
    {
        var item = new AnnotationItem
        {
            Tool = _activeTool,
            Color = _activeColor,
            Thickness = _activeThickness,
            Start = start,
            End = start
        };
        var brush = new SolidColorBrush(_activeColor);

        switch (_activeTool)
        {
            case AnnotationTool.Rect:
                var r = new WpfRectangle { Stroke = brush, StrokeThickness = _activeThickness, RadiusX = 2, RadiusY = 2 };
                Canvas.SetLeft(r, start.X); Canvas.SetTop(r, start.Y);
                item.PreviewElement = r;
                AnnotationCanvas.Children.Add(r);
                break;

            case AnnotationTool.Ellipse:
                var el = new Ellipse { Stroke = brush, StrokeThickness = _activeThickness };
                Canvas.SetLeft(el, start.X); Canvas.SetTop(el, start.Y);
                item.PreviewElement = el;
                AnnotationCanvas.Children.Add(el);
                break;

            case AnnotationTool.Arrow:
                var poly = new Polygon { Fill = brush };
                item.PreviewElement = poly;
                AnnotationCanvas.Children.Add(poly);
                break;

            case AnnotationTool.Pen:
                item.Points.Add(start);
                var line = new Polyline
                {
                    Stroke = brush,
                    StrokeThickness = _activeThickness,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round
                };
                line.Points.Add(start);
                item.PreviewElement = line;
                AnnotationCanvas.Children.Add(line);
                break;

            case AnnotationTool.Mosaic:
                var canvas = new Canvas();
                item.PreviewElement = canvas;
                AnnotationCanvas.Children.Add(canvas);
                StampMosaicAround(item, canvas, start);
                break;
        }

        _currentAnnotation = item;
    }

    private void UpdateDrawingAnnotation(WpfPoint cur)
    {
        if (_currentAnnotation == null) return;
        _currentAnnotation.End = cur;

        switch (_currentAnnotation.Tool)
        {
            case AnnotationTool.Rect when _currentAnnotation.PreviewElement is WpfRectangle r:
                Canvas.SetLeft(r, Math.Min(_currentAnnotation.Start.X, cur.X));
                Canvas.SetTop(r, Math.Min(_currentAnnotation.Start.Y, cur.Y));
                r.Width = Math.Abs(cur.X - _currentAnnotation.Start.X);
                r.Height = Math.Abs(cur.Y - _currentAnnotation.Start.Y);
                break;

            case AnnotationTool.Ellipse when _currentAnnotation.PreviewElement is Ellipse el:
                Canvas.SetLeft(el, Math.Min(_currentAnnotation.Start.X, cur.X));
                Canvas.SetTop(el, Math.Min(_currentAnnotation.Start.Y, cur.Y));
                el.Width = Math.Abs(cur.X - _currentAnnotation.Start.X);
                el.Height = Math.Abs(cur.Y - _currentAnnotation.Start.Y);
                break;

            case AnnotationTool.Arrow when _currentAnnotation.PreviewElement is Polygon poly:
                poly.Points = BuildArrowPolygon(_currentAnnotation.Start, cur, _currentAnnotation.Thickness);
                break;

            case AnnotationTool.Pen when _currentAnnotation.PreviewElement is Polyline line:
                if ((cur - _currentAnnotation.Points[^1]).Length >= 1.5)
                {
                    _currentAnnotation.Points.Add(cur);
                    line.Points.Add(cur);
                }
                break;

            case AnnotationTool.Mosaic when _currentAnnotation.PreviewElement is Canvas mc:
                StampMosaicAround(_currentAnnotation, mc, cur);
                break;
        }
    }

    private void StampMosaicAround(AnnotationItem item, Canvas previewCanvas, WpfPoint dipPos)
    {
        int blockPx = _activeThickness < 3.5 ? 9 : _activeThickness < 6 ? 13 : 18;
        int brushRadiusCells = _activeThickness < 3.5 ? 1 : 2;

        var srcPt = DipPointToSourcePixel(dipPos);
        int centerCellX = srcPt.X / blockPx;
        int centerCellY = srcPt.Y / blockPx;

        for (int dy = -brushRadiusCells; dy <= brushRadiusCells; dy++)
        {
            for (int dx = -brushRadiusCells; dx <= brushRadiusCells; dx++)
            {
                if (dx * dx + dy * dy > brushRadiusCells * brushRadiusCells + 1) continue;
                int cx = centerCellX + dx;
                int cy = centerCellY + dy;
                if (!item.MosaicVisited.Add((cx, cy))) continue;

                int px = cx * blockPx;
                int py = cy * blockPx;
                if (px < 0 || py < 0 || px >= _sourceBitmap.Width || py >= _sourceBitmap.Height) continue;

                var avg = SampleBlockAverageColor(px, py, blockPx);
                item.MosaicCells.Add(new MosaicCell
                {
                    CellX = cx,
                    CellY = cy,
                    BlockSizePx = blockPx,
                    Color = avg
                });

                var dipRect = SourcePixelRectToDipRect(new DrawingRect(px, py, blockPx, blockPx));
                var blockRect = new WpfRectangle
                {
                    Width = Math.Ceiling(dipRect.Width) + 0.5,
                    Height = Math.Ceiling(dipRect.Height) + 0.5,
                    Fill = new SolidColorBrush(MediaColor.FromRgb(avg.R, avg.G, avg.B))
                };
                Canvas.SetLeft(blockRect, dipRect.Left);
                Canvas.SetTop(blockRect, dipRect.Top);
                previewCanvas.Children.Add(blockRect);
            }
        }
    }

    private DrawingColor SampleBlockAverageColor(int startX, int startY, int size)
    {
        int endX = Math.Min(_sourceBitmap.Width, startX + size);
        int endY = Math.Min(_sourceBitmap.Height, startY + size);
        int step = Math.Max(1, size / 4);
        long r = 0, g = 0, b = 0, cnt = 0;

        for (int y = startY; y < endY; y += step)
        {
            for (int x = startX; x < endX; x += step)
            {
                var c = _sourceBitmap.GetPixel(x, y);
                r += c.R; g += c.G; b += c.B; cnt++;
            }
        }
        if (cnt == 0) return DrawingColor.Gray;
        return DrawingColor.FromArgb(255, (int)(r / cnt), (int)(g / cnt), (int)(b / cnt));
    }

    private void AddStepAnnotation(WpfPoint pos)
    {
        int nextNum = _annotations.Count(a => a.Tool == AnnotationTool.Step) + 1;
        double diameter = 22 + _activeThickness * 1.4;

        var badge = new Grid { Width = diameter, Height = diameter };
        badge.Children.Add(new Ellipse
        {
            Fill = new SolidColorBrush(_activeColor),
            Stroke = System.Windows.Media.Brushes.White,
            StrokeThickness = 1.6
        });
        badge.Children.Add(new TextBlock
        {
            Text = nextNum.ToString(),
            Foreground = System.Windows.Media.Brushes.White,
            FontSize = diameter * 0.54,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        Canvas.SetLeft(badge, pos.X - diameter * 0.5);
        Canvas.SetTop(badge, pos.Y - diameter * 0.5);
        AnnotationCanvas.Children.Add(badge);

        _annotations.Add(new AnnotationItem
        {
            Tool = AnnotationTool.Step,
            Color = _activeColor,
            Thickness = _activeThickness,
            Start = pos,
            StepNumber = nextNum,
            PreviewElement = badge
        });
    }

    private void BeginInlineText(WpfPoint pos)
    {
        _pendingTextPos = pos;
        InlineTextBox.Text = string.Empty;
        InlineTextBox.Foreground = new SolidColorBrush(_activeColor);
        InlineTextBox.FontSize = 13 + _activeThickness * 1.6;
        Canvas.SetLeft(InlineTextBox, pos.X);
        Canvas.SetTop(InlineTextBox, pos.Y - 12);
        InlineTextBox.Visibility = Visibility.Visible;
        InlineTextBox.Focus();
    }

    private void CommitInlineText()
    {
        if (InlineTextBox.Visibility != Visibility.Visible) return;
        var text = InlineTextBox.Text.TrimEnd();
        InlineTextBox.Visibility = Visibility.Collapsed;

        if (string.IsNullOrWhiteSpace(text)) return;

        double fontSize = 13 + _activeThickness * 1.6;
        var tb = new TextBlock
        {
            Text = text,
            Foreground = new SolidColorBrush(_activeColor),
            FontSize = fontSize,
            FontWeight = FontWeights.SemiBold,
            FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI")
        };
        Canvas.SetLeft(tb, _pendingTextPos.X + 4);
        Canvas.SetTop(tb, _pendingTextPos.Y - 9);
        AnnotationCanvas.Children.Add(tb);

        _annotations.Add(new AnnotationItem
        {
            Tool = AnnotationTool.Text,
            Color = _activeColor,
            Thickness = _activeThickness,
            Start = new WpfPoint(_pendingTextPos.X + 4, _pendingTextPos.Y - 9),
            Text = text,
            PreviewElement = tb
        });
    }

    private void InlineTextBox_LostFocus(object sender, RoutedEventArgs e) => CommitInlineText();

    private void InlineTextBox_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            InlineTextBox.Text = string.Empty;
            InlineTextBox.Visibility = Visibility.Collapsed;
        }
        else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            CommitInlineText();
        }
    }

    private void UndoLastAnnotation()
    {
        if (_annotations.Count == 0) return;
        var last = _annotations[^1];
        _annotations.RemoveAt(_annotations.Count - 1);
        if (last.PreviewElement != null)
            AnnotationCanvas.Children.Remove(last.PreviewElement);
    }

    private static PointCollection BuildArrowPolygon(WpfPoint start, WpfPoint end, double thickness)
    {
        var dir = end - start;
        double len = dir.Length;
        if (len < 2) return [];

        var u = new Vector(dir.X / len, dir.Y / len);
        var perp = new Vector(-u.Y, u.X);

        double headLen = Math.Min(len * 0.45, 11 + thickness * 2.4);
        double headHalfW = 5 + thickness * 1.45;
        double tailHalfW = Math.Max(1.0, thickness * 0.25);
        double neckHalfW = thickness * 0.65;

        var neck = end - u * headLen;
        return new PointCollection
        {
            start + perp * tailHalfW,
            neck + perp * neckHalfW,
            neck + perp * headHalfW,
            end,
            neck - perp * headHalfW,
            neck - perp * neckHalfW,
            start - perp * tailHalfW
        };
    }

    // =========================================================
    // 高清导出合成（原图物理分辨率 + 矢量抗锯齿渲染）
    // =========================================================
    private Bitmap RenderFinalCroppedBitmap()
    {
        CommitInlineText();

        var pxRect = DipRectToSourcePixelRect(_selection);
        var result = new Bitmap(pxRect.Width, pxRect.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);

        double sx = _sourceBitmap.Width / Math.Max(1.0, _imageDisplayRect.Width);
        double sy = _sourceBitmap.Height / Math.Max(1.0, _imageDisplayRect.Height);
        double scaleAvg = (sx + sy) * 0.5;

        DrawingPointF ToCropPx(WpfPoint dip) => new(
            (float)((dip.X - _imageDisplayRect.Left) * sx - pxRect.Left),
            (float)((dip.Y - _imageDisplayRect.Top) * sy - pxRect.Top));

        using var g = Graphics.FromImage(result);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        // 底图原像素拷贝
        g.DrawImage(_sourceBitmap, new DrawingRect(0, 0, pxRect.Width, pxRect.Height), pxRect, GraphicsUnit.Pixel);

        foreach (var item in _annotations)
        {
            var gdiColor = DrawingColor.FromArgb(item.Color.A, item.Color.R, item.Color.G, item.Color.B);
            float strokeW = (float)(item.Thickness * scaleAvg);

            switch (item.Tool)
            {
                case AnnotationTool.Rect:
                {
                    var p1 = ToCropPx(item.Start);
                    var p2 = ToCropPx(item.End);
                    using var pen = new System.Drawing.Pen(gdiColor, strokeW);
                    g.DrawRectangle(pen, Math.Min(p1.X, p2.X), Math.Min(p1.Y, p2.Y), Math.Abs(p2.X - p1.X), Math.Abs(p2.Y - p1.Y));
                    break;
                }
                case AnnotationTool.Ellipse:
                {
                    var p1 = ToCropPx(item.Start);
                    var p2 = ToCropPx(item.End);
                    using var pen = new System.Drawing.Pen(gdiColor, strokeW);
                    g.DrawEllipse(pen, Math.Min(p1.X, p2.X), Math.Min(p1.Y, p2.Y), Math.Abs(p2.X - p1.X), Math.Abs(p2.Y - p1.Y));
                    break;
                }
                case AnnotationTool.Arrow:
                {
                    var poly = BuildArrowPolygon(item.Start, item.End, item.Thickness);
                    if (poly.Count >= 3)
                    {
                        var pts = poly.Select(ToCropPx).ToArray();
                        using var br = new SolidBrush(gdiColor);
                        g.FillPolygon(br, pts);
                    }
                    break;
                }
                case AnnotationTool.Pen:
                {
                    if (item.Points.Count >= 2)
                    {
                        var pts = item.Points.Select(ToCropPx).ToArray();
                        using var pen = new System.Drawing.Pen(gdiColor, strokeW)
                        {
                            StartCap = LineCap.Round,
                            EndCap = LineCap.Round,
                            LineJoin = LineJoin.Round
                        };
                        g.DrawLines(pen, pts);
                    }
                    break;
                }
                case AnnotationTool.Mosaic:
                {
                    foreach (var cell in item.MosaicCells)
                    {
                        int bx = cell.CellX * cell.BlockSizePx - pxRect.Left;
                        int by = cell.CellY * cell.BlockSizePx - pxRect.Top;
                        using var br = new SolidBrush(cell.Color);
                        g.FillRectangle(br, bx, by, cell.BlockSizePx, cell.BlockSizePx);
                    }
                    break;
                }
                case AnnotationTool.Step:
                {
                    var center = ToCropPx(item.Start);
                    float dia = (float)((22 + item.Thickness * 1.4) * scaleAvg);
                    var circleRect = new RectangleF(center.X - dia / 2, center.Y - dia / 2, dia, dia);
                    using var fillBr = new SolidBrush(gdiColor);
                    using var whitePen = new System.Drawing.Pen(DrawingColor.White, (float)(1.6 * scaleAvg));
                    g.FillEllipse(fillBr, circleRect);
                    g.DrawEllipse(whitePen, circleRect);

                    using var font = new Font("Segoe UI", dia * 0.52f, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
                    using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString(item.StepNumber.ToString(), font, System.Drawing.Brushes.White, circleRect, sf);
                    break;
                }
                case AnnotationTool.Text:
                {
                    var pos = ToCropPx(item.Start);
                    float pxFont = (float)((13 + item.Thickness * 1.6) * scaleAvg);
                    using var font = new Font("Microsoft YaHei UI", pxFont, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
                    using var br = new SolidBrush(gdiColor);
                    g.DrawString(item.Text, font, br, pos);
                    break;
                }
            }
        }

        return result;
    }

    private void ConfirmCopyAndClose()
    {
        if (!_hasSelection) return;
        using var finalBmp = RenderFinalCroppedBitmap();
        _clipboardService.AddCapturedImageAndCopy(finalBmp);
        CloseAndDispose();
    }

    private void SaveSelectionAsFile()
    {
        if (!_hasSelection) return;
        using var finalBmp = RenderFinalCroppedBitmap();
        Topmost = false;
        var dlg = new SaveFileDialog
        {
            Title = "保存截图",
            Filter = "PNG 图片 (*.png)|*.png|JPEG 图片 (*.jpg)|*.jpg",
            FileName = $"SnapClip_{DateTime.Now:yyyyMMdd_HHmmss}.png"
        };
        if (dlg.ShowDialog() == true)
        {
            var fmt = dlg.FileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                ? ImageFormat.Jpeg
                : ImageFormat.Png;
            finalBmp.Save(dlg.FileName, fmt);
            _clipboardService.AddCapturedImageAndCopy(finalBmp);
            CloseAndDispose();
        }
        else
        {
            Topmost = true;
            Activate();
        }
    }

    private void PinSelectionAndClose()
    {
        if (!_hasSelection) return;
        var finalBmp = RenderFinalCroppedBitmap();
        _clipboardService.AddCapturedImageAndCopy(finalBmp);

        double screenLeft = Left + _selection.Left;
        double screenTop = Top + _selection.Top;
        double w = _selection.Width;
        double h = _selection.Height;

        CloseAndDispose();
        RequestPinResult?.Invoke(finalBmp, screenLeft, screenTop, w, h);
    }

    private void CloseAndDispose()
    {
        BackdropImage.Source = null;
        MagnifierImage.Source = null;
        _magBitmap = null;
        AnnotationCanvas.Children.Clear();
        _annotations.Clear();
        Close();
        _snapshot?.Dispose();
        if (_isStandaloneImageMode)
            _sourceBitmap.Dispose();
        _ = Task.Delay(250).ContinueWith(_ => Win32.TrimWorkingSet());
    }

    // =========================================================
    // 坐标映射工具
    // =========================================================
    private WpfRect ClampRectToBounds(WpfRect rect)
    {
        double maxW = Math.Max(1, ActualWidth);
        double maxH = Math.Max(1, ActualHeight);
        double x = Math.Clamp(rect.Left, 0, maxW);
        double y = Math.Clamp(rect.Top, 0, maxH);
        double r = Math.Clamp(rect.Right, 0, maxW);
        double b = Math.Clamp(rect.Bottom, 0, maxH);
        return new WpfRect(x, y, Math.Max(0, r - x), Math.Max(0, b - y));
    }

    private System.Drawing.Point DipPointToSourcePixel(WpfPoint dip)
    {
        double sx = _sourceBitmap.Width / Math.Max(1.0, _imageDisplayRect.Width);
        double sy = _sourceBitmap.Height / Math.Max(1.0, _imageDisplayRect.Height);
        int x = Math.Clamp((int)Math.Round((dip.X - _imageDisplayRect.Left) * sx), 0, _sourceBitmap.Width - 1);
        int y = Math.Clamp((int)Math.Round((dip.Y - _imageDisplayRect.Top) * sy), 0, _sourceBitmap.Height - 1);
        return new System.Drawing.Point(x, y);
    }

    private DrawingRect DipRectToSourcePixelRect(WpfRect dipRect)
    {
        double sx = _sourceBitmap.Width / Math.Max(1.0, _imageDisplayRect.Width);
        double sy = _sourceBitmap.Height / Math.Max(1.0, _imageDisplayRect.Height);
        int x = Math.Clamp((int)Math.Round((dipRect.Left - _imageDisplayRect.Left) * sx), 0, _sourceBitmap.Width - 1);
        int y = Math.Clamp((int)Math.Round((dipRect.Top - _imageDisplayRect.Top) * sy), 0, _sourceBitmap.Height - 1);
        int w = Math.Clamp((int)Math.Round(dipRect.Width * sx), 1, _sourceBitmap.Width - x);
        int h = Math.Clamp((int)Math.Round(dipRect.Height * sy), 1, _sourceBitmap.Height - y);
        return new DrawingRect(x, y, w, h);
    }

    private WpfRect SourcePixelRectToDipRect(DrawingRect pxRect)
    {
        double sx = _imageDisplayRect.Width / Math.Max(1.0, _sourceBitmap.Width);
        double sy = _imageDisplayRect.Height / Math.Max(1.0, _sourceBitmap.Height);
        return new WpfRect(
            _imageDisplayRect.Left + pxRect.Left * sx,
            _imageDisplayRect.Top + pxRect.Top * sy,
            pxRect.Width * sx,
            pxRect.Height * sy);
    }

    private static BitmapSource CreateBitmapSourceFromDrawingBitmap(Bitmap bitmap)
    {
        var rect = new DrawingRect(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var bs = BitmapSource.Create(
                bitmap.Width, bitmap.Height, 96, 96,
                PixelFormats.Bgra32, null,
                data.Scan0, data.Stride * bitmap.Height, data.Stride);
            bs.Freeze();
            return bs;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    // 按钮事件
    private void ToolBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is WpfButton b && Enum.TryParse<AnnotationTool>(b.Tag?.ToString(), out var tool))
            ToggleTool(tool);
    }

    private void ThicknessBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is WpfButton b && double.TryParse(b.Tag?.ToString(), out double val))
        {
            _activeThickness = val;
            HighlightStyleButtons();
        }
    }

    private void ColorBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is WpfButton b && b.Tag is string hex)
        {
            _activeColor = (MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(hex);
            HighlightStyleButtons();
        }
    }

    private void UndoBtn_Click(object sender, RoutedEventArgs e) => UndoLastAnnotation();
    private void PinBtn_Click(object sender, RoutedEventArgs e) => PinSelectionAndClose();
    private void SaveBtn_Click(object sender, RoutedEventArgs e) => SaveSelectionAsFile();
    private void CancelBtn_Click(object sender, RoutedEventArgs e) => CloseAndDispose();
    private void ConfirmBtn_Click(object sender, RoutedEventArgs e) => ConfirmCopyAndClose();
}
