using System.Drawing;
using System.Windows.Media.Imaging;

namespace ScreenshotClicker.Models;

public sealed class CapturedImage
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Bitmap Bitmap { get; init; }
    public Rectangle? Bounds { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.Now;
    public bool IsSelected { get; set; }
    public BitmapSource? Thumbnail { get; set; }
    public string? FileName { get; init; }

    public string Label => $"{CreatedAt:HH:mm:ss} {Bitmap.Width}×{Bitmap.Height}";
}
