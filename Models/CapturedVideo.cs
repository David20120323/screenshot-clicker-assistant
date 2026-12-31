using System.ComponentModel;
using System.Drawing;
using System.Windows.Media;

namespace ScreenshotClicker.Models;

public sealed class CapturedVideo : INotifyPropertyChanged
{
    private ImageSource? _thumbnail;

    public Guid Id { get; init; } = Guid.NewGuid();
    public required string FileName { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.Now;
    public long FileSizeBytes { get; set; }
    public double DurationSeconds { get; set; }
    public Rectangle? Bounds { get; init; }
    public bool IsSelected { get; set; }

    /// <summary>视频第一帧缩略图（异步加载，加载完成后通知界面刷新）。</summary>
    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (!ReferenceEquals(_thumbnail, value))
            {
                _thumbnail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Label =>
        $"{CreatedAt:HH:mm:ss} {DurationSeconds:0.#}秒 {FileSizeBytes / 1024.0 / 1024.0:0.##}MB";
}
