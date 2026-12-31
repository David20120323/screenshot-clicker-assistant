using System.Drawing;

namespace ScreenshotClicker.Models;

public sealed class CapturedVideo
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string FileName { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.Now;
    public long FileSizeBytes { get; set; }
    public double DurationSeconds { get; set; }
    public Rectangle? Bounds { get; init; }
    public bool IsSelected { get; set; }

    public string Label =>
        $"{CreatedAt:HH:mm:ss} {DurationSeconds:0.#}秒 {FileSizeBytes / 1024.0 / 1024.0:0.##}MB";
}
