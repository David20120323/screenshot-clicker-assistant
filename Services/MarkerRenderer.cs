using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ScreenshotClicker.Models;

namespace ScreenshotClicker.Services;

public static class MarkerRenderer
{
    public static UIElement Create(ScreenMarker marker)
    {
        var root = new Canvas
        {
            Width = Math.Max(8, marker.Size),
            Height = Math.Max(8, marker.Size),
            Opacity = marker.Opacity
        };

        foreach (var part in BuildParts(marker))
        {
            var color = (Brush?)new BrushConverter().ConvertFromString(part.ColorHex ?? marker.ColorHex)
                ?? Brushes.Red;

            var defaultScale = part.Type == MarkerPartType.CenterDot ? 0.18 : part.SizeScale;
            var baseSize = part.Size ?? marker.Size * defaultScale;
            var thickness = part.Thickness ?? (marker.Thickness > 0
                ? marker.Thickness * part.ThicknessScale
                : Math.Max(1.2, baseSize * 0.08));

            var mainSize = baseSize * part.LengthPercent / 100.0;
            var gap = baseSize * part.GapPercent / 100.0;
            var isLineLike = part.Type is MarkerPartType.ClassicCross
                or MarkerPartType.SolidCross
                or MarkerPartType.HorizontalLine
                or MarkerPartType.VerticalLine;
            var offset = isLineLike
                ? (X: 0.0, Y: 0.0)
                : GetDirectionOffset(part.OffsetDirection, gap);

            UIElement element = part.Type == MarkerPartType.Text
                ? CreateText(part, marker, mainSize, thickness, color)
                : CreateShape(part.Type, mainSize, gap, thickness, color);

            if (element is TextBlock text)
            {
                text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(text, root.Width / 2 + part.OffsetX + offset.X - text.DesiredSize.Width / 2);
                Canvas.SetTop(text, root.Height / 2 + part.OffsetY + offset.Y - text.DesiredSize.Height / 2);
            }
            else
            {
                Canvas.SetLeft(element, root.Width / 2 + part.OffsetX + offset.X - mainSize / 2);
                Canvas.SetTop(element, root.Height / 2 + part.OffsetY + offset.Y - mainSize / 2);
            }

            root.Children.Add(element);
        }

        return root;
    }

    private static List<MarkerPart> BuildParts(ScreenMarker marker)
    {
        if (marker.Parts.Count > 0)
        {
            return marker.Parts;
        }

        var parts = new List<MarkerPart>();
        switch (marker.Shape)
        {
            case MarkerShape.SolidCross:
                parts.Add(new MarkerPart { Type = MarkerPartType.SolidCross, GapPercent = 0 });
                break;
            case MarkerShape.CircleCross:
                parts.Add(new MarkerPart { Type = MarkerPartType.Circle, SizeScale = 0.62 });
                parts.Add(new MarkerPart { Type = MarkerPartType.HorizontalLine, GapPercent = 34 });
                parts.Add(new MarkerPart { Type = MarkerPartType.VerticalLine, GapPercent = 34 });
                break;
            case MarkerShape.BoxCross:
                parts.Add(new MarkerPart { Type = MarkerPartType.Box, SizeScale = 0.72 });
                parts.Add(new MarkerPart { Type = MarkerPartType.HorizontalLine, GapPercent = 42 });
                parts.Add(new MarkerPart { Type = MarkerPartType.VerticalLine, GapPercent = 42 });
                break;
            case MarkerShape.Dot:
                parts.Add(new MarkerPart { Type = MarkerPartType.Dot });
                break;
            case MarkerShape.Circle:
                parts.Add(new MarkerPart { Type = MarkerPartType.Circle });
                break;
            case MarkerShape.Text:
                parts.Add(new MarkerPart { Type = MarkerPartType.Text, Text = marker.Text });
                break;
            case MarkerShape.Custom:
                return parts;
            default:
                parts.Add(new MarkerPart { Type = MarkerPartType.ClassicCross });
                break;
        }

        if (marker.ShowCenterDot && marker.Shape is MarkerShape.Crosshair
            or MarkerShape.SolidCross
            or MarkerShape.CircleCross
            or MarkerShape.BoxCross)
        {
            parts.Add(new MarkerPart
            {
                Type = MarkerPartType.CenterDot,
                SizeScale = 0.18,
                ThicknessScale = 1
            });
        }

        return parts;
    }

    private static (double X, double Y) GetDirectionOffset(MarkerOffsetDirection direction, double distance)
    {
        return direction switch
        {
            MarkerOffsetDirection.Up => (0, -distance),
            MarkerOffsetDirection.Down => (0, distance),
            MarkerOffsetDirection.Left => (-distance, 0),
            MarkerOffsetDirection.Right => (distance, 0),
            MarkerOffsetDirection.UpLeft => (-distance / Math.Sqrt(2), -distance / Math.Sqrt(2)),
            MarkerOffsetDirection.UpRight => (distance / Math.Sqrt(2), -distance / Math.Sqrt(2)),
            MarkerOffsetDirection.DownLeft => (-distance / Math.Sqrt(2), distance / Math.Sqrt(2)),
            MarkerOffsetDirection.DownRight => (distance / Math.Sqrt(2), distance / Math.Sqrt(2)),
            _ => (0, 0)
        };
    }

    private static UIElement CreateShape(
        MarkerPartType type,
        double size,
        double gap,
        double thickness,
        Brush brush)
    {
        var center = size / 2;
        var outer = Math.Max(1, size / 2);
        gap = Math.Min(gap, outer * 0.9);

        if (type is MarkerPartType.Dot or MarkerPartType.CenterDot)
        {
            return new Ellipse
            {
                Width = size,
                Height = size,
                Fill = brush,
                Stroke = brush,
                StrokeThickness = thickness
            };
        }

        if (type == MarkerPartType.Circle)
        {
            return new Ellipse
            {
                Width = size,
                Height = size,
                Stroke = brush,
                StrokeThickness = thickness,
                Fill = Brushes.Transparent
            };
        }

        var geometry = type switch
        {
            MarkerPartType.Circle => BuildCircleGeometry(size, center),

            MarkerPartType.Box => BuildBoxGeometry(size, center),

            MarkerPartType.HorizontalLine => gap > 0
                ? Geometry.Parse(
                    $"M {center - outer},{center} L {center - gap},{center} " +
                    $"M {center + gap},{center} L {center + outer},{center}")
                : Geometry.Parse(
                    $"M {center - outer},{center} L {center + outer},{center}"),

            MarkerPartType.VerticalLine => gap > 0
                ? Geometry.Parse(
                    $"M {center},{center - outer} L {center},{center - gap} " +
                    $"M {center},{center + gap} L {center},{center + outer}")
                : Geometry.Parse(
                    $"M {center},{center - outer} L {center},{center + outer}"),

            MarkerPartType.SolidCross => Geometry.Parse(
                $"M {center - outer},{center} L {center + outer},{center} " +
                $"M {center},{center - outer} L {center},{center + outer}"),

            _ => Geometry.Parse(
                $"M {center - outer},{center} L {center - gap},{center} " +
                $"M {center + gap},{center} L {center + outer},{center} " +
                $"M {center},{center - outer} L {center},{center - gap} " +
                $"M {center},{center + gap} L {center},{center + outer}")
        };

        return new Path
        {
            Data = geometry,
            Stroke = brush,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
    }

    private static TextBlock CreateText(MarkerPart part, ScreenMarker marker, double size, double thickness, Brush brush)
    {
        var weight = (int)Math.Clamp(100 + (thickness - 1) / 19.0 * 800, 100, 900);
        return new TextBlock
        {
            Text = part.Text ?? marker.Text,
            Foreground = brush,
            FontSize = size,
            FontWeight = FontWeight.FromOpenTypeWeight(weight),
            TextAlignment = TextAlignment.Center
        };
    }

    private static Geometry BuildCircleGeometry(double size, double center)
    {
        var radius = size / 2;
        return Geometry.Parse(
            $"M {center - radius},{center} " +
            $"a {radius},{radius} 0 1 0 {radius * 2},0 " +
            $"a {radius},{radius} 0 1 0 {-radius * 2},0");
    }

    private static Geometry BuildBoxGeometry(double size, double center)
    {
        var half = size / 2;
        return Geometry.Parse(
            $"M {center - half},{center - half} L {center + half},{center - half} " +
            $"L {center + half},{center + half} L {center - half},{center + half} Z");
    }
}
