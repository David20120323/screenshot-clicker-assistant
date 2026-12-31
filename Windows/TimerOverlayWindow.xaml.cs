using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ScreenshotClicker.Models;

namespace ScreenshotClicker.Windows;

public partial class TimerOverlayWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TRANSPARENT = 0x00000020;

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly Stopwatch _stopwatch = new();
    private TimerSettings _settings = new();
    private bool _running;
    private bool _finished;
    private bool _positioned;
    private Color _accent = Colors.DeepSkyBlue;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    public TimerOverlayWindow(TimerSettings settings)
    {
        InitializeComponent();
        _timer.Tick += (_, _) => UpdateDisplay(_stopwatch.Elapsed.TotalSeconds);

        RootGrid.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed || _settings.ClickThrough)
            {
                return;
            }

            try
            {
                DragMove();
            }
            catch
            {
                // 拖动异常时忽略，不影响计时。
            }
        };

        ApplySettings(settings);

        Loaded += (_, _) =>
        {
            if (_positioned)
            {
                return;
            }

            _positioned = true;
            var area = SystemParameters.WorkArea;
            Left = Math.Max(area.Left + 10, area.Right - Width - 80);
            Top = Math.Max(area.Top + 10, area.Top + (area.Height - Height) / 2);
        };
    }

    public bool IsRunning => _running;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyClickThrough(_settings.ClickThrough);
    }

    public void ApplySettings(TimerSettings settings)
    {
        _settings = settings.Clone();
        ApplyLayout();
        ApplyVisualStyle();
        ApplyClickThrough(_settings.ClickThrough);
        UpdateDisplay(_stopwatch.Elapsed.TotalSeconds);
    }

    public void Begin()
    {
        if (_settings.Mode == TimerMode.CountDown &&
            _stopwatch.Elapsed.TotalSeconds >= Math.Max(1, _settings.DurationSeconds))
        {
            _stopwatch.Reset();
            _finished = false;
        }

        _finished = false;
        ApplyVisualStyle();
        _stopwatch.Start();
        _running = true;
        _timer.Start();
        UpdateDisplay(_stopwatch.Elapsed.TotalSeconds);
    }

    public void Pause()
    {
        _stopwatch.Stop();
        _running = false;
        _timer.Stop();
        UpdateDisplay(_stopwatch.Elapsed.TotalSeconds);
    }

    public void Reset()
    {
        _stopwatch.Reset();
        _running = false;
        _finished = false;
        _timer.Stop();
        ApplyVisualStyle();
        UpdateDisplay(0);
    }

    private void ApplyLayout()
    {
        var size = Math.Clamp(_settings.Size, 90, 400);
        double width;
        double height;

        switch (_settings.Shape)
        {
            case TimerShape.Capsule:
                width = size * 1.5;
                height = size * 0.72;
                break;
            case TimerShape.Plain:
                width = size;
                height = size * 0.52;
                break;
            default:
                width = size;
                height = size;
                break;
        }

        RootGrid.Width = width;
        RootGrid.Height = height;

        TimeText.FontSize = Math.Max(20, height * (_settings.Shape == TimerShape.Plain ? 0.52 : 0.29));
        CaptionText.FontSize = Math.Max(11, TimeText.FontSize * 0.31);
        CaptionText.MaxWidth = Math.Max(80, width - 28);
        BarLayer.Width = Math.Max(40, width - 44);
    }

    private void ApplyVisualStyle()
    {
        _accent = ParseColor(_settings.ColorHex);

        var circle = _settings.Shape == TimerShape.Circle;
        var panel = _settings.Shape is TimerShape.RoundedSquare or TimerShape.Capsule;

        TrackRing.Visibility = circle ? Visibility.Visible : Visibility.Collapsed;
        ArcPath.Visibility = circle ? Visibility.Visible : Visibility.Collapsed;
        PanelBorder.Visibility = panel ? Visibility.Visible : Visibility.Collapsed;
        BarLayer.Visibility = panel ? Visibility.Visible : Visibility.Collapsed;

        if (panel)
        {
            PanelBorder.CornerRadius = new CornerRadius(_settings.Shape == TimerShape.Capsule
                ? RootGrid.Height / 2
                : Math.Max(12, RootGrid.Width * 0.16));
            PanelBorder.BorderBrush = new SolidColorBrush(_finished
                ? Color.FromRgb(0xFF, 0x52, 0x52)
                : _accent);
        }

        ArcPath.Stroke = new SolidColorBrush(_finished ? Color.FromRgb(0xFF, 0x52, 0x52) : _accent);
        BarFill.Background = new SolidColorBrush(_accent);
        TimeText.Foreground = new SolidColorBrush(_finished ? Color.FromRgb(0xFF, 0x52, 0x52) : _accent);
        CaptionText.Foreground = new SolidColorBrush(Color.FromArgb(0xE0, 0xEA, 0xF2, 0xFF));

        if (circle)
        {
            var thickness = Math.Max(5, RootGrid.Width * 0.055);
            TrackRing.StrokeThickness = thickness;
            TrackRing.Margin = new Thickness(thickness / 2 + 4);
            var ringColor = _finished ? Color.FromRgb(0xFF, 0x52, 0x52) : _accent;
            var ringAlpha = _finished ? (byte)0x66 : (byte)0x3A;
            TrackRing.Stroke = new SolidColorBrush(Color.FromArgb(ringAlpha, ringColor.R, ringColor.G, ringColor.B));
            ArcPath.StrokeThickness = thickness;
        }
    }

    private void UpdateDisplay(double elapsedSeconds)
    {
        var total = Math.Max(1, _settings.DurationSeconds);
        double fraction;
        string text;

        if (_settings.Mode == TimerMode.CountDown)
        {
            var remaining = Math.Max(0, total - elapsedSeconds);
            fraction = remaining / total;
            text = Format(remaining, true);

            if (remaining <= 0.001 && _running)
            {
                _timer.Stop();
                _stopwatch.Stop();
                _running = false;
                _finished = true;
                ApplyVisualStyle();
                CaptionText.Text = string.IsNullOrWhiteSpace(_settings.Name) ? "时间到" : $"{_settings.Name} · 时间到";
            }
            else if (!_finished)
            {
                CaptionText.Text = string.IsNullOrWhiteSpace(_settings.Name) ? "计时器" : _settings.Name;
            }
        }
        else
        {
            fraction = Math.Min(1, elapsedSeconds / total);
            text = Format(elapsedSeconds, false);
            CaptionText.Text = string.IsNullOrWhiteSpace(_settings.Name) ? "计时器" : _settings.Name;
        }

        TimeText.Text = text;

        if (_settings.Shape == TimerShape.Circle)
        {
            UpdateArc(fraction);
        }
        else if (BarLayer.Visibility == Visibility.Visible)
        {
            BarFill.Width = Math.Max(0, BarLayer.Width * fraction);
        }
    }

    private void UpdateArc(double fraction)
    {
        var size = RootGrid.Width;
        if (size <= 0)
        {
            return;
        }

        if (fraction <= 0.0008)
        {
            ArcPath.Data = null;
            return;
        }

        fraction = Math.Min(fraction, 0.9995);
        var thickness = ArcPath.StrokeThickness;
        var radius = (size - thickness) / 2 - 4;
        var center = new Point(size / 2, size / 2);

        var figure = new PathFigure
        {
            StartPoint = PointOnCircle(center, radius, -90),
            IsClosed = false
        };
        figure.Segments.Add(new ArcSegment(
            PointOnCircle(center, radius, -90 + 360 * fraction),
            new Size(radius, radius),
            0,
            fraction > 0.5,
            SweepDirection.Clockwise,
            true));

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        ArcPath.Data = geometry;
    }

    private static Point PointOnCircle(Point center, double radius, double angleDegrees)
    {
        var radians = angleDegrees * Math.PI / 180.0;
        return new Point(center.X + radius * Math.Cos(radians), center.Y + radius * Math.Sin(radians));
    }

    private static string Format(double seconds, bool roundUp)
    {
        var value = roundUp ? Math.Ceiling(seconds - 0.0001) : Math.Floor(seconds);
        var total = (int)Math.Max(0, value);
        var hours = total / 3600;
        var minutes = total % 3600 / 60;
        var secs = total % 60;
        return hours > 0 ? $"{hours}:{minutes:00}:{secs:00}" : $"{minutes:00}:{secs:00}";
    }

    private static Color ParseColor(string hex)
    {
        try
        {
            if (ColorConverter.ConvertFromString(hex) is Color color)
            {
                return color;
            }
        }
        catch
        {
            // 非法颜色时回退默认色。
        }

        return Color.FromRgb(0x4C, 0xC2, 0xFF);
    }

    public void ApplyClickThrough(bool clickThrough)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        style = clickThrough ? style | WS_EX_TRANSPARENT : style & ~WS_EX_TRANSPARENT;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style));
        Cursor = clickThrough ? Cursors.Arrow : Cursors.SizeAll;
    }

    private void StartMenu_Click(object sender, RoutedEventArgs e) => Begin();

    private void PauseMenu_Click(object sender, RoutedEventArgs e) => Pause();

    private void ResetMenu_Click(object sender, RoutedEventArgs e) => Reset();

    private void CloseMenu_Click(object sender, RoutedEventArgs e) => Close();
}
