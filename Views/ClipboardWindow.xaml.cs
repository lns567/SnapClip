using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using SnapClip.Models;
using SnapClip.Native;
using SnapClip.Services;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMessageBox = System.Windows.MessageBox;
using FormsScreen = System.Windows.Forms.Screen;

namespace SnapClip.Views;

public partial class ClipboardWindow : Window
{
    private readonly ClipboardService _clipboardService;
    private readonly ICollectionView _itemsView;
    private IntPtr _previousForegroundHwnd = IntPtr.Zero;
    private bool _isWindowPinned;
    private string _currentFilter = "all";

    public event Action? RequestCapture;
    public event Action<ClipItem>? RequestPinImage;
    public event Action<ClipItem>? RequestAnnotateImage;

    public ClipboardWindow(ClipboardService clipboardService)
    {
        InitializeComponent();
        _clipboardService = clipboardService;

        _itemsView = CollectionViewSource.GetDefaultView(_clipboardService.Items);
        _itemsView.Filter = FilterItem;
        HistoryList.ItemsSource = _itemsView;

        _clipboardService.HistoryChanged += () => Dispatcher.BeginInvoke(RefreshView);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        Win32.ApplyWin11RoundedCorners(hwnd);
        RefreshView();
    }

    public void ShowPopup(IntPtr previousForegroundHwnd)
    {
        _previousForegroundHwnd = previousForegroundHwnd;

        PositionNearCursor();

        foreach (var item in _clipboardService.Items)
            item.NotifyTimeRefresh();

        SearchBox.Clear();
        RefreshView();

        Show();
        Activate();
        SearchBox.Focus();

        if (HistoryList.Items.Count > 0)
        {
            HistoryList.SelectedIndex = 0;
            HistoryList.ScrollIntoView(HistoryList.SelectedItem);
        }
    }

    public void HideAndTrim()
    {
        if (!IsVisible) return;
        Hide();
        _clipboardService.ReleaseAllThumbnails();
        _ = Task.Delay(350).ContinueWith(_ => Win32.TrimWorkingSet());
    }

    private void PositionNearCursor()
    {
        Win32.GetCursorPos(out var pt);
        var screen = FormsScreen.FromPoint(new System.Drawing.Point(pt.X, pt.Y));
        var workArea = screen.WorkingArea;

        var dpi = VisualTreeHelper.GetDpi(this);
        double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        double waLeft = workArea.Left / scaleX;
        double waTop = workArea.Top / scaleY;
        double waRight = workArea.Right / scaleX;
        double waBottom = workArea.Bottom / scaleY;

        double cursorX = pt.X / scaleX;
        double cursorY = pt.Y / scaleY;

        double targetLeft = cursorX - Width * 0.5;
        double targetTop = cursorY - 72;

        if (targetLeft < waLeft + 12) targetLeft = waLeft + 12;
        if (targetLeft + Width > waRight - 12) targetLeft = waRight - Width - 12;
        if (targetTop < waTop + 12) targetTop = waTop + 12;
        if (targetTop + Height > waBottom - 12) targetTop = waBottom - Height - 12;

        Left = targetLeft;
        Top = targetTop;
    }

    private bool FilterItem(object obj)
    {
        if (obj is not ClipItem item) return false;

        bool matchTab = _currentFilter switch
        {
            "text" => item.Type == ClipItemType.Text || item.Type == ClipItemType.Files,
            "image" => item.Type == ClipItemType.Image,
            "pinned" => item.IsPinned,
            _ => true
        };
        if (!matchTab) return false;

        var q = SearchBox?.Text?.Trim();
        if (string.IsNullOrEmpty(q)) return true;

        if (item.Type == ClipItemType.Text && item.TextContent != null)
            return item.TextContent.Contains(q, StringComparison.OrdinalIgnoreCase);

        if (item.Type == ClipItemType.Files && item.FilePaths != null)
            return item.FilePaths.Any(p => p.Contains(q, StringComparison.OrdinalIgnoreCase));

        if (item.Type == ClipItemType.Image)
            return $"图片 {item.ImageWidth}x{item.ImageHeight}".Contains(q, StringComparison.OrdinalIgnoreCase);

        return false;
    }

    private void RefreshView()
    {
        _itemsView.Refresh();
        int count = HistoryList.Items.Count;
        CountLabel.Text = $"{count} 项";
        EmptyState.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (count > 0 && HistoryList.SelectedIndex < 0)
            HistoryList.SelectedIndex = 0;
    }

    private async Task PasteSelectedItemAsync()
    {
        if (HistoryList.SelectedItem is not ClipItem item) return;
        if (!_clipboardService.CopyItemToClipboard(item)) return;

        var target = _previousForegroundHwnd;
        if (!_isWindowPinned)
            HideAndTrim();
        else
            Hide();

        await PasteHelper.RestoreFocusAndPasteAsync(target);
    }

    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (!_isWindowPinned && IsVisible)
        {
            HideAndTrim();
        }
    }

    private async void Window_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            HideAndTrim();
            return;
        }

        if (e.Key == Key.Down)
        {
            e.Handled = true;
            if (HistoryList.Items.Count > 0)
            {
                int next = Math.Min(HistoryList.Items.Count - 1, HistoryList.SelectedIndex + 1);
                HistoryList.SelectedIndex = next;
                HistoryList.ScrollIntoView(HistoryList.SelectedItem);
            }
            return;
        }

        if (e.Key == Key.Up)
        {
            e.Handled = true;
            if (HistoryList.Items.Count > 0)
            {
                int prev = Math.Max(0, HistoryList.SelectedIndex - 1);
                HistoryList.SelectedIndex = prev;
                HistoryList.ScrollIntoView(HistoryList.SelectedItem);
            }
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await PasteSelectedItemAsync();
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool empty = string.IsNullOrEmpty(SearchBox.Text);
        SearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ClearSearchBtn.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        RefreshView();
    }

    private void SearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        SearchContainer.Background = (SolidColorBrush)FindResource("BgSurfaceBrush");
        SearchContainer.BorderBrush = (SolidColorBrush)FindResource("BorderFocusBrush");
    }

    private void SearchBox_LostFocus(object sender, RoutedEventArgs e)
    {
        SearchContainer.Background = (SolidColorBrush)FindResource("BgSubtleBrush");
        SearchContainer.BorderBrush = System.Windows.Media.Brushes.Transparent;
    }

    private void ClearSearchBtn_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (FilterText.IsChecked == true) _currentFilter = "text";
        else if (FilterImage.IsChecked == true) _currentFilter = "image";
        else if (FilterPinned.IsChecked == true) _currentFilter = "pinned";
        else _currentFilter = "all";
        RefreshView();
    }

    private async void HistoryList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        await PasteSelectedItemAsync();
    }

    private void CaptureBtn_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        RequestCapture?.Invoke();
    }

    private void PinWindowBtn_Click(object sender, RoutedEventArgs e)
    {
        _isWindowPinned = !_isWindowPinned;
        PinWindowBtn.Foreground = _isWindowPinned
            ? (SolidColorBrush)FindResource("AccentBrush")
            : (SolidColorBrush)FindResource("InkSecondaryBrush");
        PinWindowBtn.Background = _isWindowPinned
            ? (SolidColorBrush)FindResource("AccentSoftBrush")
            : System.Windows.Media.Brushes.Transparent;
    }

    private void ClearBtn_Click(object sender, RoutedEventArgs e)
    {
        if (WpfMessageBox.Show("清空所有未收藏的剪贴板记录？", "SnapClip", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            _clipboardService.ClearUnpinned();
            RefreshView();
        }
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => HideAndTrim();

    private void PinImageBtn_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ClipItem item)
        {
            if (!_isWindowPinned) HideAndTrim();
            RequestPinImage?.Invoke(item);
        }
    }

    private void AnnotateImageBtn_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ClipItem item)
        {
            Hide();
            RequestAnnotateImage?.Invoke(item);
        }
    }

    private void StarItemBtn_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ClipItem item)
        {
            _clipboardService.TogglePin(item);
            RefreshView();
        }
    }

    private void CopyOnlyBtn_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ClipItem item)
        {
            _clipboardService.CopyItemToClipboard(item);
            if (!_isWindowPinned) HideAndTrim();
        }
    }

    private void DeleteItemBtn_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ClipItem item)
        {
            _clipboardService.RemoveItem(item);
            RefreshView();
        }
    }
}
