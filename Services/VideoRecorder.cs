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

    private volatile bool _stopping;

    /// <summary>还在录制或正在收尾生成 MP4。</summary>
    public bool IsActive => IsRecording || _stopping;

    public event Action<string, long, double, Rectangle?>? Completed;
    public event Action<string>? Failed;

    public void Start(Rectangle? region)
    {
        StopInternal();

        var fileName = $"{Guid.NewGuid()}.mp4";
        _filePath = Path.Combine(VideoGalleryStore.RootDirectory, fileName);

        Rectangle? recordingRegion = null;
        var source = new DisplayRecordingSource(DisplayRecordingSource.MainMonitor);
        var outputOptions = new OutputOptions
        {
            RecorderMode = RecorderMode.Video
        };

        if (region.HasValue)
        {
            var screen = ScreenCapture.PrimaryPhysicalBounds();
            var selected = region.Value;
            selected.Intersect(screen);

            var width = selected.Width & ~1;
            var height = selected.Height & ~1;
            if (width < 64 || height < 64)
            {
                throw new ArgumentException("录制区域不能小于 64×64，请重新选择。");
            }

            selected = new Rectangle(selected.X, selected.Y, width, height);
            recordingRegion = selected;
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

        _recorder = Recorder.CreateRecorder(options);
        _recorder.OnRecordingComplete += OnRecordingCompleted;
        _recorder.OnRecordingFailed += OnRecordingFailed;

        _region = recordingRegion;
        AppLog.Write($"开始录制：{_filePath}，区域={recordingRegion}");
        _elapsed.Restart();
        IsRecording = true;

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
