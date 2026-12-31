using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ScreenshotClicker.Services;

namespace ScreenshotClicker.Windows;

/// <summary>
/// “录制中”悬浮胶囊：左边蓝色圆环内是实时跳动的声波线，右边是已录时长（mm:ss）以及暂停/继续、结束两个符号按钮。
/// 胶囊整体可以按住拖动；它会被排除出录制画面，所以拖进框选区域也不会被录进视频。
/// </summary>
public partial class RecordingStopWindow : Window
{
    private static readonly Brush ActiveRingBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x4C, 0xC2, 0xFF)));
    private static readonly Brush ActiveFillBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x26, 0x4C, 0xC2, 0xFF)));
    private static readonly Brush PausedRingBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x8A, 0x93, 0xA0)));
    private static readonly Brush PausedFillBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x1F, 0x8A, 0x93, 0xA0)));

    private const double WaveCanvasHeight = 20;
    private const double BarMinHeight = 3.5;
    private const double BarMaxHeight = 16.5;

    private readonly VideoRecorder _recorder;
    private readonly Action _stopRecording;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _animWatch = Stopwatch.StartNew();
    private readonly Rectangle[] _bars;
    private bool _pausedShown;
    private bool _finished;

    public RecordingStopWindow(VideoRecorder recorder, Action stopRecording)
    {
        InitializeComponent();
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
        _stopRecording = stopRecording ?? throw new ArgumentNullException(nameof(stopRecording));
        _bars = new[] { WaveBar0, WaveBar1, WaveBar2, WaveBar3, WaveBar4 };

        Loaded += (_, _) =>
        {
            // 默认放在屏幕右上角；之后用户可以按住胶囊拖到任意位置。
            var workArea = SystemParameters.WorkArea;
            Left = workArea.Right - ActualWidth - 4;
            Top = workArea.Top + 2;
        };

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(70) };
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();

        UpdateElapsedText();
        AnimateWave();
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        base.OnClosed(e);
    }

    private static Brush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    private void OnTick()
    {
        if (_finished)
        {
            return;
        }

        UpdateElapsedText();

        var paused = _recorder.IsPaused;
        if (paused != _pausedShown)
        {
            _pausedShown = paused;
            ApplyPausedVisual(paused);
        }

        if (!paused)
        {
            AnimateWave();
        }
    }

    private void UpdateElapsedText()
    {
        var elapsed = _recorder.Elapsed;
        var totalSeconds = Math.Max(0, (int)elapsed.TotalSeconds);
        ElapsedText.Text = $"{totalSeconds / 60:00}:{totalSeconds % 60:00}";
    }

    private void AnimateWave()
    {
        // 没有真实音频可采集，这里用多组不同频率的正弦波叠加模拟“录音时的声波抖动”
        var t = _animWatch.Elapsed.TotalSeconds;
        for (var i = 0; i < _bars.Length; i++)
        {
            var envelope = 0.45 + 0.55 * Math.Abs(Math.Sin(t * 2.1 + i * 0.9));
            var jitter = Math.Abs(Math.Sin(t * (5.2 + i * 1.13) + i * 1.7));
            var height = BarMinHeight + (BarMaxHeight - BarMinHeight) * jitter * envelope;
            SetBarHeight(i, height);
        }
    }

    private void SetBarHeight(int index, double height)
    {
        var bar = _bars[index];
        bar.Height = height;
        Canvas.SetTop(bar, (WaveCanvasHeight - height) / 2);
    }

    private void ApplyPausedVisual(bool paused)
    {
        PauseIcon.Visibility = paused ? Visibility.Collapsed : Visibility.Visible;
        ResumeIcon.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
        PauseButton.ToolTip = paused ? "继续录制" : "暂停录制";
        WaveRing.Stroke = paused ? PausedRingBrush : ActiveRingBrush;
        WaveRing.Fill = paused ? PausedFillBrush : ActiveFillBrush;

        if (paused)
        {
            // 暂停时声波变平、停止抖动
            for (var i = 0; i < _bars.Length; i++)
            {
                SetBarHeight(i, BarMinHeight);
            }
        }
        else
        {
            AnimateWave();
        }
    }

    private void PauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_finished)
        {
            return;
        }

        if (_recorder.IsPaused)
        {
            _recorder.Resume();
        }
        else
        {
            _recorder.Pause();
        }

        var paused = _recorder.IsPaused;
        _pausedShown = paused;
        ApplyPausedVisual(paused);
        UpdateElapsedText();
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        _timer.Stop();
        StopButton.IsEnabled = false;
        PauseButton.IsEnabled = false;
        _stopRecording();
    }

    private void Capsule_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 按在按钮上时不触发拖动
        if (IsInsideButton(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        try
        {
            DragMove();
        }
        catch
        {
            // 未按下或拖动被打断时忽略。
        }
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ButtonBase)
            {
                return true;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }
}
