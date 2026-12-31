using System.Diagnostics;
using System.Drawing;
using System.IO;
using ScreenRecorderLib;

namespace ScreenshotClicker.Services;

public sealed class VideoRecorder : IDisposable
{
    private Recorder? _recorder;
    private readonly Stopwatch _elapsed = new();
    private string _filePath = string.Empty;
    private Rectangle? _region;

    public bool IsRecording { get; private set; }

    /// <summary>录制是否处于暂停状态（暂停期间画面不录入、计时也暂停）。</summary>
    public bool IsPaused { get; private set; }

    /// <summary>已录制时长（不含暂停的时间）。</summary>
    public TimeSpan Elapsed => _elapsed.Elapsed;

    /// <summary>当前（最近一次）录制实际使用的物理像素区域；全屏录制时为 null。</summary>
    public Rectangle? CurrentRegion { get; private set; }

    /// <summary>暂停录制</summary>
    public void Pause()
    {
        var recorder = _recorder;
        if (!IsRecording || IsPaused || _stopping || recorder is null)
        {
            return;
        }

        try
        {
            recorder.Pause();
            IsPaused = true;
            _elapsed.Stop();
            AppLog.Write("录制已暂停。");
        }
        catch (Exception ex)
        {
            AppLog.WriteException("暂停录制失败", ex);
        }
    }

    /// <summary>从暂停处继续录制。</summary>
    public void Resume()
    {
        var recorder = _recorder;
        if (!IsRecording || !IsPaused || _stopping || recorder is null)
        {
            return;
        }

        try
        {
            recorder.Resume();
            IsPaused = false;
            _elapsed.Start();
            AppLog.Write("录制已继续。");
        }
        catch (Exception ex)
        {
            AppLog.WriteException("继续录制失败", ex);
        }
    }

    private volatile bool _stopping;

    /// <summary>还在录制或正在收尾生成 MP4。</summary>
    public bool IsActive => IsRecording || _stopping;

    public event Action<string, long, double, Rectangle?>? Completed;
    public event Action<string>? Failed;

    public void Start(Rectangle? region)
    {
        Start(region, IntPtr.Zero);
    }

    /// <summary>
    /// 开始录制。excludeWindow 不为 0 时，会把这个窗口排除出录制画面（必须在创建录制器之前设置才生效；
    /// 用于“录制中”胶囊：即使胶囊被拖进了框选区域里，也不会被录进视频）。
    /// </summary>
    public void Start(Rectangle? region, IntPtr excludeWindow)
    {
        StopInternal();

        var fileName = $"{Guid.NewGuid()}.mp4";
        _filePath = Path.Combine(VideoGalleryStore.RootDirectory, fileName);

        Rectangle? recordingRegion = null;
        CurrentRegion = null;
        // 使用 Windows Graphics Capture：画面区域选择更稳定，并且支持把悬浮胶囊窗口排除出录制画面。
        var source = new DisplayRecordingSource(DisplayRecordingSource.MainMonitor)
        {
            RecorderApi = RecorderApi.WindowsGraphicsCapture
        };
        var outputOptions = new OutputOptions
        {
            RecorderMode = RecorderMode.Video
        };

        if (region.HasValue)
        {
            var screen = ScreenCapture.PrimaryPhysicalBounds();
            var selected = region.Value;
            selected.Intersect(screen);

            // 录制宽度必须是 16 的倍数：否则 ScreenRecorderLib 产出的 MP4 会出现逐行错位（斜纹/白线）。
            // 这里把选区宽度向下对齐到 16 的倍数（最多缩小 15 像素），蓝色取景框也同步显示对齐后的实际录制区域。
            var width = selected.Width & ~15;
            var height = selected.Height & ~1;
            if (width < 64 || height < 64)
            {
                throw new ArgumentException("录制区域不能小于 64×64，请重新选择。");
            }

            selected = new Rectangle(selected.X, selected.Y, width, height);
            recordingRegion = selected;
            CurrentRegion = selected;
            source.SourceRect = new ScreenRect(
                selected.X,
                selected.Y,
                selected.Width,
                selected.Height);
            outputOptions.OutputFrameSize = new ScreenSize(selected.Width, selected.Height);
        }

        var options = new RecorderOptions
        {
            SourceOptions = new SourceOptions
            {
                RecordingSources = new List<RecordingSourceBase> { source }
            },
            OutputOptions = outputOptions,
            AudioOptions = new AudioOptions
            {
                IsAudioEnabled = false
            },
            VideoEncoderOptions = new VideoEncoderOptions
            {
                Encoder = new H264VideoEncoder
                {
                    BitrateMode = H264BitrateControlMode.CBR,
                    EncoderProfile = H264Profile.Main
                },
                Framerate = 30,
                Bitrate = 6_000_000,
                IsHardwareEncodingEnabled = false,
                IsLowLatencyEnabled = false,
                IsThrottlingDisabled = false,
                IsFixedFramerate = false,
                IsMp4FastStartEnabled = true
            },
            MouseOptions = new MouseOptions
            {
                IsMousePointerEnabled = true,
                IsMouseClicksDetected = false
            }
        };

        if (excludeWindow != IntPtr.Zero)
        {
            // 该排除列表在创建录制器时生效，所以必须放在 CreateRecorder 之前调用。
            try
            {
                var ok = Recorder.SetExcludeFromCapture(excludeWindow, true);
                AppLog.Write($"录制胶囊窗口排除出画面（开始录制前）：hwnd=0x{excludeWindow.ToInt64():X}，结果={ok}");
            }
            catch (Exception ex)
            {
                AppLog.WriteException("设置窗口排除出录制画面失败", ex);
            }
        }

        _recorder = Recorder.CreateRecorder(options);
        _recorder.OnRecordingComplete += OnRecordingCompleted;
        _recorder.OnRecordingFailed += OnRecordingFailed;

        _region = recordingRegion;
        AppLog.Write($"开始录制：{_filePath}，区域={recordingRegion}");
        _elapsed.Restart();
        IsRecording = true;
        IsPaused = false;

        try
        {
            _recorder.Record(_filePath);
            AppLog.Write("录制已启动。");
        }
        catch
        {
            CleanupRecorder();
            IsRecording = false;
            try
            {
                if (File.Exists(_filePath) && new FileInfo(_filePath).Length == 0)
                {
                    File.Delete(_filePath);
                }
            }
            catch
            {
                // 临时文件占用时保留。
            }
            throw;
        }
    }

    public void Stop()
    {
        var recorder = _recorder;
        if (!IsRecording || recorder is null || _stopping)
        {
            return;
        }

        _stopping = true;
        IsRecording = false;
        IsPaused = false;
        _elapsed.Stop();

        // ScreenRecorderLib 的 Stop() 会阻塞等待录制线程收尾并触发完成事件。
        // 如果直接在界面线程调用，界面线程又在等收尾、收尾回调又想回到界面线程，就会互相等待把整个程序卡死（窗口消失、双击启动也没反应）。
        // 所以这里放到后台线程去停，完成回调一律用 BeginInvoke 异步回界面线程。
        Task.Run(() =>
        {
            try
            {
                recorder.Stop();
            }
            catch (Exception ex)
            {
                AppLog.WriteException("停止录制出错", ex);
                IsRecording = false;
                Failed?.Invoke(ex.Message);
            }
            finally
            {
                _stopping = false;
            }
        });
    }

    private void OnRecordingCompleted(object? sender, RecordingCompleteEventArgs e)
    {
        IsRecording = false;
        IsPaused = false;
        _stopping = false;
        _elapsed.Stop();

        var path = string.IsNullOrWhiteSpace(e.FilePath) ? _filePath : e.FilePath;
        var fileInfo = File.Exists(path) ? new FileInfo(path) : null;
        AppLog.Write($"录制完成：{path}，大小={fileInfo?.Length ?? 0}，时长={_elapsed.Elapsed.TotalSeconds:0.##}s");
        Completed?.Invoke(
            path,
            fileInfo?.Length ?? 0,
            _elapsed.Elapsed.TotalSeconds,
            _region);

        CleanupRecorder();
    }

    private void OnRecordingFailed(object? sender, RecordingFailedEventArgs e)
    {
        IsRecording = false;
        IsPaused = false;
        _stopping = false;
        CleanupRecorder();

        try
        {
            if (File.Exists(_filePath))
            {
                File.Delete(_filePath);
            }
        }
        catch
        {
            // 临时文件被占用时留给系统清理。
        }

        AppLog.WriteException($"录制失败：{e.Error}", new InvalidOperationException(e.Error));
        Failed?.Invoke(e.Error);
    }

    private void StopInternal()
    {
        var recorder = _recorder;
        _recorder = null;
        var wasRecording = IsRecording;
        IsRecording = false;
        IsPaused = false;
        _stopping = false;
        _elapsed.Reset();

        if (recorder is null)
        {
            return;
        }

        recorder.OnRecordingComplete -= OnRecordingCompleted;
        recorder.OnRecordingFailed -= OnRecordingFailed;

        if (!wasRecording)
        {
            try
            {
                recorder.Dispose();
            }
            catch
            {
                // 忽略。
            }

            return;
        }

        // 与 Stop() 同理：停止和释放都放到后台线程，绝不阻塞界面线程。
        Task.Run(() =>
        {
            try
            {
                recorder.Stop();
            }
            catch
            {
                // 停止失败时继续释放对象。
            }

            try
            {
                recorder.Dispose();
            }
            catch
            {
                // 忽略。
            }
        });
    }

    private void CleanupRecorder()
    {
        if (_recorder is null)
        {
            return;
        }

        _recorder.OnRecordingComplete -= OnRecordingCompleted;
        _recorder.OnRecordingFailed -= OnRecordingFailed;
        _recorder.Dispose();
        _recorder = null;
    }

    public void Dispose() => StopInternal();
}
