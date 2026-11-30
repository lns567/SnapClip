using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;
using SnapClip.Models;
using SnapClip.Native;
using FormsClipboard = System.Windows.Forms.Clipboard;
using WpfApplication = System.Windows.Application;
using WpfClipboard = System.Windows.Clipboard;

namespace SnapClip.Services;

public sealed class ClipboardService
{
    private const int MaxUnpinnedItems = 200;
    private const long MaxImageFileBytes = 25 * 1024 * 1024;
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff"
    };

    private readonly string _dataDir;
    private readonly string _imagesDir;
    private readonly string _historyFile;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = false };

    private string? _suppressHash;
    private DateTime _suppressUntil = DateTime.MinValue;
    private bool _reading;

    public ObservableCollection<ClipItem> Items { get; } = [];
    public string ImagesDirectory => _imagesDir;

    public event Action? HistoryChanged;

    public ClipboardService()
    {
        _dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SnapClip");
        _imagesDir = Path.Combine(_dataDir, "images");
        _historyFile = Path.Combine(_dataDir, "history.json");

        Directory.CreateDirectory(_dataDir);
        Directory.CreateDirectory(_imagesDir);
        LoadHistory();
    }

    public async void OnSystemClipboardUpdated()
    {
        if (_reading) return;
        _reading = true;
        try
        {
            await Task.Delay(55);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (TryCaptureFromClipboard())
                        break;
                }
                catch
                {
                    await Task.Delay(65);
                }
            }
        }
        finally
        {
            _reading = false;
        }
    }

    private bool TryCaptureFromClipboard()
    {
        // 1. 优先识别图片像素数据（微信/QQ/浏览器等右键复制图片常同时带临时文件路径，应优先作为图片展示）
        if (FormsClipboard.ContainsImage())
        {
            using var img = FormsClipboard.GetImage();
            if (img != null)
            {
                using var bmp = new Bitmap(img);
                RecordBitmapInternal(bmp, fromSelf: false);
                return true;
            }
        }
        else if (WpfClipboard.ContainsImage())
        {
            var src = WpfClipboard.GetImage();
            if (src != null)
            {
                var pngBytes = EncodeBitmapSourceToPng(src);
                RecordPngBytesInternal(pngBytes, src.PixelWidth, src.PixelHeight, fromSelf: false);
                return true;
            }
        }

        // 2. 文件列表（如果只复制了单张图片文件，直接解码作为图片卡片展示，支持缩略图/贴图/二次标注）
        if (WpfClipboard.ContainsFileDropList())
        {
            var files = WpfClipboard.GetFileDropList();
            if (files.Count > 0)
            {
                var list = new List<string>(files.Count);
                foreach (var f in files)
                {
                    if (!string.IsNullOrWhiteSpace(f))
                        list.Add(f);
                }

                if (list.Count == 1 && TryCaptureSingleImageFile(list[0]))
                    return true;

                if (list.Count > 0)
                {
                    var hash = ComputeSha256("FILES:" + string.Join("|", list));
                    if (IsSuppressed(hash)) return true;
                    AddOrBumpItem(new ClipItem
                    {
                        Type = ClipItemType.Files,
                        FilePaths = list,
                        ContentHash = hash,
                        CreatedAt = DateTime.Now,
                        UpdatedAt = DateTime.Now
                    });
                    return true;
                }
            }
        }

        // 3. 文本
        if (WpfClipboard.ContainsText())
        {
            var text = WpfClipboard.GetText();
            if (!string.IsNullOrWhiteSpace(text))
            {
                var hash = ComputeSha256("TEXT:" + text);
                if (IsSuppressed(hash)) return true;

                AddOrBumpItem(new ClipItem
                {
                    Type = ClipItemType.Text,
                    TextContent = text,
                    ContentHash = hash,
                    CreatedAt = DateTime.Now,
                    UpdatedAt = DateTime.Now
                });
                return true;
            }
        }

        return true;
    }

    private bool TryCaptureSingleImageFile(string filePath)
    {
        try
        {
            if (!File.Exists(filePath)) return false;
            var ext = Path.GetExtension(filePath);
            if (!ImageExtensions.Contains(ext)) return false;

            var info = new FileInfo(filePath);
            if (info.Length == 0 || info.Length > MaxImageFileBytes) return false;

            // 先用 WPF/WIC 解码（原生支持 png/jpg/bmp/gif/webp 等格式且不锁原文件）
            var frame = BitmapFrame.Create(
                new Uri(filePath, UriKind.Absolute),
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);

            if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0) return false;

            var pngBytes = EncodeBitmapSourceToPng(frame);
            RecordPngBytesInternal(pngBytes, frame.PixelWidth, frame.PixelHeight, fromSelf: false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public ClipItem AddCapturedImageAndCopy(Bitmap bitmap)
    {
        var pngBytes = EncodeDrawingBitmapToPng(bitmap);
        var hash = ComputeSha256(pngBytes);
        SuppressNext(hash);

        // 先落盘得到本地 PNG 路径，再一次性原子写入 CF_DIB + PNG + CF_HDROP，兼容 QQ/微信/终端/浏览器
        var item = RecordPngBytesInternal(pngBytes, bitmap.Width, bitmap.Height, fromSelf: true);
        Win32.SetClipboardImageMultiFormat(bitmap, pngBytes, item.FullImagePath);
        return item;
    }

    public void CopyTextDirect(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var hash = ComputeSha256("TEXT:" + text);
        SuppressNext(hash);
        TrySetClipboardWithRetry(() => WpfClipboard.SetText(text));

        AddOrBumpItem(new ClipItem
        {
            Type = ClipItemType.Text,
            TextContent = text,
            ContentHash = hash,
            CreatedAt = DateTime.Now,
            UpdatedAt = DateTime.Now
        });
    }

    public bool CopyItemToClipboard(ClipItem item)
    {
        SuppressNext(item.ContentHash);

        try
        {
            switch (item.Type)
            {
                case ClipItemType.Text:
                    if (item.TextContent == null) return false;
                    if (!TrySetClipboardWithRetry(() => WpfClipboard.SetText(item.TextContent)))
                        return false;
                    break;

                case ClipItemType.Image:
                    if (string.IsNullOrEmpty(item.FullImagePath) || !File.Exists(item.FullImagePath))
                        return false;
                    var pngBytes = File.ReadAllBytes(item.FullImagePath);
                    using (var ms = new MemoryStream(pngBytes))
                    using (var bmp = new Bitmap(ms))
                    {
                        if (!Win32.SetClipboardImageMultiFormat(bmp, pngBytes, item.FullImagePath))
                            return false;
                    }
                    break;

                case ClipItemType.Files:
                    if (item.FilePaths == null || item.FilePaths.Count == 0) return false;
                    var col = new StringCollection();
                    foreach (var p in item.FilePaths) col.Add(p);
                    if (!TrySetClipboardWithRetry(() => WpfClipboard.SetFileDropList(col)))
                        return false;
                    break;
            }

            item.UpdatedAt = DateTime.Now;
            SortItems();
            SaveHistory();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TrySetClipboardWithRetry(Action setAction)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                setAction();
                return true;
            }
            catch
            {
                Thread.Sleep(30);
            }
        }
        return false;
    }

    public void TogglePin(ClipItem item)
    {
        item.IsPinned = !item.IsPinned;
        SortItems();
        SaveHistory();
        HistoryChanged?.Invoke();
    }

    public void RemoveItem(ClipItem item)
    {
        Items.Remove(item);
        item.ReleaseThumbnail();
        TryDeleteImageFile(item.FullImagePath);
        SaveHistory();
        HistoryChanged?.Invoke();
    }

    public void ClearUnpinned()
    {
        var toRemove = Items.Where(x => !x.IsPinned).ToList();
        foreach (var item in toRemove)
        {
            Items.Remove(item);
            item.ReleaseThumbnail();
            TryDeleteImageFile(item.FullImagePath);
        }
        SaveHistory();
        HistoryChanged?.Invoke();
    }

    public void ReleaseAllThumbnails()
    {
        foreach (var item in Items)
            item.ReleaseThumbnail();
    }

    private ClipItem RecordBitmapInternal(Bitmap bitmap, bool fromSelf)
    {
        var pngBytes = EncodeDrawingBitmapToPng(bitmap);
        return RecordPngBytesInternal(pngBytes, bitmap.Width, bitmap.Height, fromSelf);
    }

    private ClipItem RecordPngBytesInternal(byte[] pngBytes, int width, int height, bool fromSelf)
    {
        var hash = ComputeSha256(pngBytes);
        if (!fromSelf && IsSuppressed(hash))
        {
            var existing = Items.FirstOrDefault(x => x.ContentHash == hash);
            if (existing != null) return existing;
        }

        var existingItem = Items.FirstOrDefault(x => x.ContentHash == hash);
        if (existingItem != null)
        {
            existingItem.UpdatedAt = DateTime.Now;
            SortItems();
            SaveHistory();
            HistoryChanged?.Invoke();
            return existingItem;
        }

        var id = Guid.NewGuid().ToString("N");
        var fileName = $"{id}.png";
        var fullPath = Path.Combine(_imagesDir, fileName);
        File.WriteAllBytes(fullPath, pngBytes);

        var item = new ClipItem
        {
            Id = id,
            Type = ClipItemType.Image,
            ImageFileName = fileName,
            FullImagePath = fullPath,
            ImageWidth = width,
            ImageHeight = height,
            ContentHash = hash,
            CreatedAt = DateTime.Now,
            UpdatedAt = DateTime.Now
        };
        AddOrBumpItem(item);
        return item;
    }

    private void AddOrBumpItem(ClipItem incoming)
    {
        WpfApplication.Current?.Dispatcher.Invoke(() =>
        {
            var existing = Items.FirstOrDefault(x => x.ContentHash == incoming.ContentHash);
            if (existing != null)
            {
                existing.UpdatedAt = DateTime.Now;
                if (incoming.Type == ClipItemType.Image && incoming.FullImagePath != existing.FullImagePath)
                {
                    TryDeleteImageFile(incoming.FullImagePath);
                }
            }
            else
            {
                Items.Insert(0, incoming);
                EnforceLimit();
            }

            SortItems();
            SaveHistory();
            HistoryChanged?.Invoke();
        });
    }

    private void EnforceLimit()
    {
        var unpinned = Items.Where(x => !x.IsPinned).OrderByDescending(x => x.UpdatedAt).ToList();
        if (unpinned.Count <= MaxUnpinnedItems) return;

        foreach (var old in unpinned.Skip(MaxUnpinnedItems))
        {
            Items.Remove(old);
            old.ReleaseThumbnail();
            TryDeleteImageFile(old.FullImagePath);
        }
    }

    private void SortItems()
    {
        var sorted = Items
            .OrderByDescending(x => x.IsPinned)
            .ThenByDescending(x => x.UpdatedAt)
            .ToList();

        for (int i = 0; i < sorted.Count; i++)
        {
            int curIdx = Items.IndexOf(sorted[i]);
            if (curIdx != i && curIdx >= 0)
                Items.Move(curIdx, i);
        }
    }

    private void LoadHistory()
    {
        if (!File.Exists(_historyFile)) return;
        try
        {
            var json = File.ReadAllText(_historyFile, Encoding.UTF8);
            var list = JsonSerializer.Deserialize<List<ClipItem>>(json, _jsonOptions);
            if (list == null) return;

            foreach (var item in list)
            {
                if (item.Type == ClipItemType.Image && !string.IsNullOrEmpty(item.ImageFileName))
                {
                    item.FullImagePath = Path.Combine(_imagesDir, item.ImageFileName);
                    if (!File.Exists(item.FullImagePath)) continue;
                }
                Items.Add(item);
            }
            SortItems();
        }
        catch
        {
            // 损坏索引忽略重来
        }
    }

    private void SaveHistory()
    {
        try
        {
            var json = JsonSerializer.Serialize(Items.ToList(), _jsonOptions);
            var temp = _historyFile + ".tmp";
            File.WriteAllText(temp, json, Encoding.UTF8);
            File.Move(temp, _historyFile, overwrite: true);
        }
        catch
        {
            // 忽略临时 IO 冲突
        }
    }

    private void SuppressNext(string hash)
    {
        _suppressHash = hash;
        _suppressUntil = DateTime.UtcNow.AddMilliseconds(700);
    }

    private bool IsSuppressed(string hash)
        => DateTime.UtcNow <= _suppressUntil && string.Equals(_suppressHash, hash, StringComparison.Ordinal);

    private static void TryDeleteImageFile(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    private static byte[] EncodeDrawingBitmapToPng(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    private static byte[] EncodeBitmapSourceToPng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static BitmapImage? LoadBitmapSourceFromBytes(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static string ComputeSha256(string text)
        => ComputeSha256(Encoding.UTF8.GetBytes(text));

    private static string ComputeSha256(byte[] data)
        => Convert.ToHexString(SHA256.HashData(data));
}
