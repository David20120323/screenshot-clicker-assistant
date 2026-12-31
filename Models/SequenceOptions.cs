using System.Drawing;

namespace ScreenshotClicker.Models;

public sealed class SequenceOptions
{
    public required IReadOnlyList<Point> Points { get; init; }
    public required IReadOnlyList<MonitorTarget> Regions { get; init; }
    public bool TriggerOnRegionChange { get; init; }
    public int IntervalMs { get; init; }
    public int DetectionIntervalMs { get; init; }
    public int CooldownMs { get; init; }
    public DetectionMode Mode { get; init; }
    public double Threshold { get; init; }
    public int PixelThreshold { get; init; }
    public MouseAction MouseAction { get; init; }
    public int PressDurationMs { get; init; } = 10;
}
