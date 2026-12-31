namespace ScreenshotClicker.Models;

/// <summary>长按连点监听的按键。</summary>
public enum LongPressButton
{
    Left = 0,
    Right = 1,
    Both = 2
}

/// <summary>长按连点设置。</summary>
public sealed class LongPressOptions
{
    /// <summary>是否启用全局长按连点。</summary>
    public bool Enabled { get; set; }

    /// <summary>监听的按键，默认只监听左键。</summary>
    public LongPressButton Button { get; set; } = LongPressButton.Left;

    /// <summary>按住多久（秒）判定成长按。</summary>
    public double HoldSeconds { get; set; } = 1.0;

    /// <summary>连点间隔（毫秒），从一次按下开始到下一次按下结束。</summary>
    public int IntervalMs { get; set; } = 60;

    /// <summary>每次按下后保持的时间（毫秒）。</summary>
    public int PressMs { get; set; } = 20;

    public LongPressOptions Clone() => (LongPressOptions)MemberwiseClone();

    public void Normalize()
    {
        if (Button != LongPressButton.Left && Button != LongPressButton.Right && Button != LongPressButton.Both)
        {
            Button = LongPressButton.Left;
        }

        if (double.IsNaN(HoldSeconds) || HoldSeconds < 0.1 || HoldSeconds > 10)
        {
            HoldSeconds = 1.0;
        }

        IntervalMs = Math.Clamp(IntervalMs, 15, 2000);
        PressMs = Math.Clamp(PressMs, 0, 500);
        if (PressMs >= IntervalMs)
        {
            PressMs = Math.Max(0, IntervalMs / 3);
        }
    }
}
