using System.Drawing;

namespace ScreenshotClicker.Models;

public enum MarkerShape
{
    Custom,
    Crosshair,
    SolidCross,
    CircleCross,
    BoxCross,
    Dot,
    Circle,
    Text
}

public enum MarkerPartType
{
    ClassicCross,
    SolidCross,
    Circle,
    Box,
    Dot,
    CenterDot,
    HorizontalLine,
    VerticalLine,
    Text
}

public enum MarkerOffsetDirection
{
    Center,
    Up,
    Down,
    Left,
    Right,
    UpLeft,
    UpRight,
    DownLeft,
    DownRight
}

public sealed class MarkerPart
{
    public required MarkerPartType Type { get; init; }
    public double SizeScale { get; set; } = 1;
    public double ThicknessScale { get; set; } = 1;
    public double OffsetX { get; set; }
    public double OffsetY { get; set; }
    public string? Text { get; set; }

    public string? ColorHex { get; set; }
    public double? Size { get; set; }
    public double? Thickness { get; set; }
    public double LengthPercent { get; set; } = 100;
    public double GapPercent { get; set; } = 18;
    public MarkerOffsetDirection OffsetDirection { get; set; } = MarkerOffsetDirection.Center;

    public string DisplayName => Type switch
    {
        MarkerPartType.ClassicCross => "经典十字",
        MarkerPartType.SolidCross => "实线十字",
        MarkerPartType.Circle => "圆圈",
        MarkerPartType.Box => "方框",
        MarkerPartType.Dot => "圆点",
        MarkerPartType.CenterDot => "中心小圆点",
        MarkerPartType.HorizontalLine => "横线",
        MarkerPartType.VerticalLine => "竖线",
        MarkerPartType.Text => "文字",
        _ => "形状"
    };
}

public sealed class MarkerDesign
{
    public List<MarkerPart> Parts { get; set; } = new();
    public string ColorHex { get; set; } = "#FF2222";
    public double Size { get; set; } = 32;
    public double Opacity { get; set; } = 0.9;
    public double Thickness { get; set; }
    public double LengthPercent { get; set; } = 100;
    public double GapPercent { get; set; } = 18;
    public MarkerOffsetDirection OffsetDirection { get; set; } = MarkerOffsetDirection.Center;
    public string Text { get; set; } = "标记";
    public string Name { get; set; } = "经典十字 + 中心圆点";

    public MarkerDesign Clone()
    {
        return new MarkerDesign
        {
            Parts = Parts.Select(p => new MarkerPart
            {
                Type = p.Type,
                SizeScale = p.SizeScale,
                ThicknessScale = p.ThicknessScale,
                OffsetX = p.OffsetX,
                OffsetY = p.OffsetY,
                Text = p.Text,
                ColorHex = p.ColorHex,
                Size = p.Size,
                Thickness = p.Thickness,
                LengthPercent = p.LengthPercent,
                GapPercent = p.GapPercent,
                OffsetDirection = p.OffsetDirection
            }).ToList(),
            ColorHex = ColorHex,
            Size = Size,
            Opacity = Opacity,
            Thickness = Thickness,
            LengthPercent = LengthPercent,
            GapPercent = GapPercent,
            OffsetDirection = OffsetDirection,
            Text = Text,
            Name = Name
        };
    }
}

public sealed class ScreenMarker
{
    public required Point Location { get; set; }
    public MarkerShape Shape { get; init; } = MarkerShape.Custom;
    public string ColorHex { get; init; } = "#FF0000";
    public double Size { get; init; } = 24;
    public double Opacity { get; init; } = 0.9;
    public double Thickness { get; init; }
    public string Text { get; init; } = "";
    public bool ShowCenterDot { get; init; } = true;
    public List<MarkerPart> Parts { get; init; } = new();

    public string ShapeName
    {
        get
        {
            if (Parts.Count > 0)
            {
                return Parts.Count == 1 ? Parts[0].DisplayName : $"组合标志（{Parts.Count} 个形状）";
            }

            return Shape switch
            {
                MarkerShape.Crosshair => "经典准心",
                MarkerShape.SolidCross => "实线十字",
                MarkerShape.CircleCross => "圆圈准心",
                MarkerShape.BoxCross => "方框准心",
                MarkerShape.Dot => "圆点",
                MarkerShape.Circle => "空心圆",
                MarkerShape.Text => "文字",
                _ => "自定义标志"
            };
        }
    }
}
