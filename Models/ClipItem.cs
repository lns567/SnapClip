using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows.Media.Imaging;

namespace SnapClip.Models;

public enum ClipItemType
{
    Text = 0,
    Image = 1,
    Files = 2
}

public sealed class ClipItem : INotifyPropertyChanged
{
    private bool _isPinned;
    private DateTime _updatedAt;
    private BitmapImage? _thumbnailCache;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ClipItemType Type { get; set; }
    public string? TextContent { get; set; }
    public string? ImageFileName { get; set; }
    public List<string>? FilePaths { get; set; }
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public string ContentHash { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public DateTime UpdatedAt
    {
        get => _updatedAt;
        set
        {
            if (_updatedAt == value) return;
            _updatedAt = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RelativeTime));
        }
    }

    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (_isPinned == value) return;
            _isPinned = value;
            OnPropertyChanged();
        }
    }

    [JsonIgnore]
    public string? FullImagePath { get; set; }

    [JsonIgnore]
    public bool IsImage => Type == ClipItemType.Image;

    [JsonIgnore]
    public bool IsText => Type == ClipItemType.Text;

    [JsonIgnore]
    public bool IsFiles => Type == ClipItemType.Files;

    [JsonIgnore]
    public string DisplayPreview
    {
        get
        {
            if (Type == ClipItemType.Text)
            {
                if (string.IsNullOrEmpty(TextContent)) return string.Empty;
                var normalized = TextContent.Replace("\r\n", "\n").Trim();
                return normalized.Length > 220 ? normalized[..220] + "…" : normalized;
            }
            if (Type == ClipItemType.Files && FilePaths is { Count: > 0 })
            {
                if (FilePaths.Count == 1)
                    return Path.GetFileName(FilePaths[0]) + "\n" + FilePaths[0];
                return $"共 {FilePaths.Count} 个文件：{Path.GetFileName(FilePaths[0])} 等";
            }
            return $"图片 · {ImageWidth} × {ImageHeight}";
        }
    }

    [JsonIgnore]
    public string MetaText
    {
        get
        {
            return Type switch
            {
                ClipItemType.Text => $"{TextContent?.Length ?? 0} 字 · {RelativeTime}",
                ClipItemType.Image => $"图片 · {ImageWidth} × {ImageHeight} · {RelativeTime}",
                ClipItemType.Files => $"文件 · {FilePaths?.Count ?? 0} 个 · {RelativeTime}",
                _ => RelativeTime
            };
        }
    }

    [JsonIgnore]
    public string RelativeTime
    {
        get
        {
            var span = DateTime.Now - UpdatedAt;
            if (span.TotalSeconds < 45) return "刚刚";
            if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes} 分钟前";
            if (span.TotalHours < 24) return $"{(int)span.TotalHours} 小时前";
            if (span.TotalDays < 7) return $"{(int)span.TotalDays} 天前";
            return UpdatedAt.ToString("MM-dd HH:mm");
        }
    }

    [JsonIgnore]
    public BitmapImage? Thumbnail
    {
        get
        {
            if (Type != ClipItemType.Image || string.IsNullOrEmpty(FullImagePath) || !File.Exists(FullImagePath))
                return null;

            if (_thumbnailCache != null) return _thumbnailCache;

            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 220;
                bmp.UriSource = new Uri(FullImagePath, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                _thumbnailCache = bmp;
                return _thumbnailCache;
            }
            catch
            {
                return null;
            }
        }
    }

    public void ReleaseThumbnail()
    {
        _thumbnailCache = null;
    }

    public void NotifyTimeRefresh()
    {
        OnPropertyChanged(nameof(RelativeTime));
        OnPropertyChanged(nameof(MetaText));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
