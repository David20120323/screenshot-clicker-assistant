namespace ScreenshotClicker.Models;

public enum TimerMode
{
    CountDown = 0,
    CountUp = 1
}

public enum TimerShape
{
    Circle = 0,
    RoundedSquare = 1,
    Capsule = 2,
    Plain = 3
}

public sealed class TimerSettings
{
    public string Name { get; set; } = "计时器";

    public int DurationSeconds { get; set; } = 60;

    public TimerMode Mode { get; set; } = TimerMode.CountDown;

    public TimerShape Shape { get; set; } = TimerShape.Circle;

    public string ColorHex { get; set; } = "#4CC2FF";

    public double Size { get; set; } = 200;

    public bool ClickThrough { get; set; }

    public TimerSettings Clone() => new()
    {
        Name = Name,
        DurationSeconds = DurationSeconds,
        Mode = Mode,
        Shape = Shape,
        ColorHex = ColorHex,
        Size = Size,
        ClickThrough = ClickThrough
    };
}
