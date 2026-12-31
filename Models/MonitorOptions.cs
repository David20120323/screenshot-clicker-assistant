using System.Drawing;

namespace ScreenshotClicker.Models;

public enum DetectionMode
{
    ImageChange,
    ColorChange
}

public enum MouseAction
{
    LeftClick,
    RightClick,
    DoubleClick,
    SpaceKey
}

public enum RepeatMode
{
    NewChange,
    WhileActive,
    Once
}

public enum PostTriggerBehavior
{
    None,
    AutoClick,
    WaitManual
}

/// <summary>
/// 一个可监测的屏幕区域。Thumbnail 仅用于界面缩略图，引擎不依赖它。
/// </summary>
public sealed class MonitorTarget
{
    public Rectangle Region { get; init; }
    public Bitmap? Thumbnail { get; init; }
    public bool Enabled { get; set; } = true;
    public string Label { get; set; } = "";
}

public sealed class MonitorOptions
{
    public IReadOnlyList<MonitorTarget> Regions { get; init; } = Array.Empty<MonitorTarget>();
    public Point ClickPoint { get; init; }
    public DetectionMode Mode { get; init; }
    public double Threshold { get; init; }
    public int PixelThreshold { get; init; }
    public int IntervalMs { get; init; }
    public int CooldownMs { get; init; }
    public int PreClickCount { get; init; }
    public int PreClickIntervalMs { get; init; }
    public int PostClickCount { get; init; }
    public PostTriggerBehavior PostTriggerBehavior { get; init; }
    public MouseAction MouseAction { get; init; }
    public int PressDurationMs { get; init; } = 10;
    public RepeatMode RepeatMode { get; init; }
    public bool DinoAutoShiftEnabled { get; init; }
}
