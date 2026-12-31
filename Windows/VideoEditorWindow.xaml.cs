using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using ScreenshotClicker.Models;
using ScreenshotClicker.Services;
using DrawingRectangle = System.Drawing.Rectangle;

namespace ScreenshotClicker.Windows;

public partial class VideoEditorWindow : Window
{
    private const double MinKeepSeconds = 0.1;
    private const double MaxZoom = 50;
    private const double MinVisibleSpan = 0.25;
    private const int MaxSegments = 8;
    private const double TrackTop = 4;
    private const double TrackHeight = 56;

    private readonly CapturedVideo _source;
    private readonly string _sourcePath;
    private readonly DispatcherTimer _timer;

    private double _durationSeconds;
    private double _positionSec;
    private bool _mediaReady;
    private bool _isPlaying;
    private bool _closed;

    // ---------------- 播放位置 / 片段（分段） ----------------
    private sealed class Segment
    {
        public double Start;
        public double End;
    }

    // 时间轴上的片段列表：一开始是 1 段 [0, 时长]；点「分割」会在播放头处把所在片段拆成两段
    private readonly List<Segment> _segments = new();
    private int _selectedSegment;

    // 当前选中片段的保留范围（秒），两端蓝色手柄调整的就是它
    private double _trimStart;
    private double _trimEnd;

    private double _zoom = 1;    // 时间轴放大倍数（1 = 看整条）
    private double _viewStart;   // 当前时间轴最左侧对应的时间（秒）
    private bool _updatingZoomSlider;

    private enum TimelineDrag { None, Start, End, Playhead, Boundary, PanCandidate, Pan }
    private TimelineDrag _tlDrag = TimelineDrag.None;
    private int _dragBoundary = -1;
    private double _panDownX;
    private double _panDownTime;
    private double _panDownViewStart;

    // 时间轴胶片缩略图
    private List<BitmapSource> _filmThumbnails = new();
    private readonly List<Image> _stripImages = new();
    private bool _filmRequested;

    // 时间轴上的图形元素
    private Rectangle _trackBg = null!;
    private Rectangle _playhead = null!;
    private Border _leftHandle = null!;
    private Border _rightHandle = null!;
    private readonly Rectangle[] _gapVeils = new Rectangle[MaxSegments + 1];
    private readonly Rectangle[] _segRects = new Rectangle[MaxSegments];
    private readonly Border[] _boundaryHandles = new Border[MaxSegments - 1];

    // ---------------- 画面裁剪（手机相册式，从四边/四角向内拖） ----------------
    // 当前保留的画面区域（视频像素坐标）。默认等于整幅画面。
    private Rect _cropPx = Rect.Empty;
    // 视频画面在 OverlayCanvas 坐标系里的实际显示矩形（按比例完整显示，无黑边）
    private Rect _videoDisplayRect = Rect.Empty;

    private const int HandleL = 1;
    private const int HandleR = 2;
    private const int HandleT = 4;
    private const int HandleB = 8;
    private const int HandleMove = 16;

    private bool _cropDragging;
    private int _cropHandle;
    private Point _cropDragStartPx;
    private Rect _cropStartRect;

    private Rectangle _dimTop = null!;
    private Rectangle _dimBottom = null!;
    private Rectangle _dimLeftV = null!;
    private Rectangle _dimRightV = null!;
    private Rectangle _cropBorder = null!;
    private readonly Rectangle[] _cropHandles = new Rectangle[8];

    private bool _exporting;
    private CancellationTokenSource? _exportCts;

    /// <summary>导出成功后生成的新视频（原视频保持不变）；分成多段后可一次导出多个新视频。</summary>
    public List<CapturedVideo> ResultVideos { get; } = new();

    /// <summary>导出成功后生成的新视频（取第一段，兼容旧调用）。</summary>
    public CapturedVideo? ResultVideo => ResultVideos.Count > 0 ? ResultVideos[0] : null;

    public VideoEditorWindow(CapturedVideo source, string sourcePath)
    {
        InitializeComponent();
        _source = source;
        _sourcePath = sourcePath;

        PlayTimeText.Text = $"00:00.0 / {FormatTime(source.DurationSeconds)}";
        KeepDurationText.Text = $"将保留约 {source.DurationSeconds:0.#} 秒（原视频 {source.DurationSeconds:0.#} 秒）";

        BuildCropVisuals();
        BuildTimelineVisuals();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _timer.Tick += (_, _) => OnTimerTick();
        _timer.Start();

        Loaded += (_, _) =>
        {
            try
            {
                Preview.Source = new Uri(sourcePath, UriKind.Absolute);
                Preview.Play();
                _isPlaying = true;
            }
            catch (Exception ex)
            {
                ExportStatusText.Text = $"无法加载视频：{ex.Message}";
            }
        };
    }

    // ================================================================
    //  初始化图形元素
    // ================================================================

    private void BuildCropVisuals()
    {
        var veil = new SolidColorBrush(Color.FromArgb(0x66, 0x0F, 0x17, 0x2A));
        var borderBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6));

        _dimTop = MakeVeil(veil);
        _dimBottom = MakeVeil(veil);
        _dimLeftV = MakeVeil(veil);
        _dimRightV = MakeVeil(veil);
        _cropBorder = new Rectangle
        {
            Stroke = borderBrush,
            StrokeThickness = 2,
            Fill = Brushes.Transparent,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        OverlayCanvas.Children.Add(_dimTop);
        OverlayCanvas.Children.Add(_dimBottom);
        OverlayCanvas.Children.Add(_dimLeftV);
        OverlayCanvas.Children.Add(_dimRightV);
        OverlayCanvas.Children.Add(_cropBorder);

        for (var i = 0; i < _cropHandles.Length; i++)
        {
            var h = new Rectangle
            {
                Width = 10,
                Height = 10,
                RadiusX = 2,
                RadiusY = 2,
                Fill = Brushes.White,
                Stroke = borderBrush,
                StrokeThickness = 2,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            _cropHandles[i] = h;
            OverlayCanvas.Children.Add(h);
        }
    }

    private static Rectangle MakeVeil(Brush brush) => new()
    {
        Fill = brush,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed
    };

    private void BuildTimelineVisuals()
    {
        _trackBg = new Rectangle
        {
            RadiusX = 6,
            RadiusY = 6,
            Fill = new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9)),
            Stroke = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0)),
            StrokeThickness = 1,
            IsHitTestVisible = false
        };
        TimelineCanvas.Children.Add(_trackBg);

        // 被裁掉的部分（不属于任何片段的空白区）盖半透明白
        var gapBrush = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
        for (var i = 0; i < _gapVeils.Length; i++)
        {
            _gapVeils[i] = new Rectangle
            {
                RadiusX = 6,
                RadiusY = 6,
                Fill = gapBrush,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            TimelineCanvas.Children.Add(_gapVeils[i]);
        }

        // 每个片段一个独立边框：选中的片段用蓝色粗框，未选中的用灰色细框
        for (var i = 0; i < _segRects.Length; i++)
        {
            _segRects[i] = new Rectangle
            {
                RadiusX = 5,
                RadiusY = 5,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            TimelineCanvas.Children.Add(_segRects[i]);
        }

        _playhead = new Rectangle
        {
            Width = 2,
            Fill = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)),
            IsHitTestVisible = false
        };
        TimelineCanvas.Children.Add(_playhead);

        _leftHandle = MakeTimelineHandle();
        _rightHandle = MakeTimelineHandle();
        TimelineCanvas.Children.Add(_leftHandle);
        TimelineCanvas.Children.Add(_rightHandle);

        // 段与段之间的分割手柄
        for (var i = 0; i < _boundaryHandles.Length; i++)
        {
            _boundaryHandles[i] = MakeTimelineHandle();
            TimelineCanvas.Children.Add(_boundaryHandles[i]);
        }
    }

    private static Border MakeTimelineHandle()
    {
        var grip = new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        for (var i = 0; i < 3; i++)
        {
            grip.Children.Add(new Rectangle
            {
                Width = 2,
                Height = 9,
                RadiusX = 1,
                RadiusY = 1,
                Fill = Brushes.White,
                Margin = new Thickness(0, 1, 0, 1)
            });
        }

        return new Border
        {
            Width = 14,
            Height = 58,
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)),
            BorderBrush = Brushes.White,
            BorderThickness = new Thickness(1.5),
            Child = grip,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
    }

    // ================================================================
    //  播放
    // ================================================================

    private void Preview_MediaOpened(object sender, RoutedEventArgs e)
    {
        _mediaReady = true;
        var natural = Preview.NaturalDuration.HasTimeSpan ? Preview.NaturalDuration.TimeSpan.TotalSeconds : 0;
        _durationSeconds = natural > 0.05 ? natural : Math.Max(0.1, _source.DurationSeconds);

        _segments.Clear();
        _segments.Add(new Segment { Start = 0, End = _durationSeconds });
        _selectedSegment = 0;
        _trimStart = 0;
        _trimEnd = _durationSeconds;
        _positionSec = 0;
        _zoom = 1;
        _viewStart = 0;

        var vw = Preview.NaturalVideoWidth;
        var vh = Preview.NaturalVideoHeight;
        if (vw > 0 && vh > 0)
        {
            _cropPx = new Rect(0, 0, vw, vh);
        }

        _updatingZoomSlider = true;
        ZoomSlider.Value = 0;
        _updatingZoomSlider = false;

        UpdateTrimTexts();
        UpdateSplitUi();
        UpdateZoomLabel();
        UpdateVideoDisplayRect();
        RedrawCropVisuals();
        UpdateCropInfoText();
        RedrawRuler();
        RedrawTimeline();

        if (!_filmRequested)
        {
            _filmRequested = true;
            _ = LoadFilmstripAsync();
        }

        if (Preview.Source is not null && !_isPlaying)
        {
            try
            {
                Preview.Position = TimeSpan.Zero;
                Preview.Play();
                _isPlaying = true;
            }
            catch
            {
                // 忽略重新播放失败。
            }
        }
    }

    private void Preview_MediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        ExportStatusText.Text = $"视频预览失败：{e.ErrorException?.Message ?? "未知错误"}（仍可尝试导出）";
    }

    private void OnTimerTick()
    {
        if (_closed || !_mediaReady)
        {
            return;
        }

        try
        {
            if (_isPlaying)
            {
                var pos = Preview.Position.TotalSeconds;
                if (_trimEnd > _trimStart + 0.05 && pos >= _trimEnd)
                {
                    // 播放到当前选中片段的终点：跳回该片段起点循环预览
                    Preview.Position = TimeSpan.FromSeconds(_trimStart);
                    pos = _trimStart;
                }

                _positionSec = Math.Clamp(pos, 0, _durationSeconds);

                // 放大后播放头走出可视范围时，自动跟随滚动
                var span = VisibleSpan;
                if (span < _durationSeconds - 0.01 && (_positionSec < _viewStart || _positionSec > _viewStart + span))
                {
                    _viewStart = Math.Clamp(_positionSec - span * 0.15, 0, _durationSeconds - span);
                    RedrawRuler();
                }

                UpdatePlayTimeText(_positionSec);
                RedrawTimeline();
            }
        }
        catch
        {
            // 播放器状态切换时偶发异常忽略。
        }

        PlayPauseButton.Content = _isPlaying ? "⏸ 暂停" : "▶ 播放";
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (!_mediaReady)
        {
            return;
        }

        if (_isPlaying)
        {
            Preview.Pause();
            _isPlaying = false;
        }
        else
        {
            if (_positionSec < _trimStart || _positionSec >= _trimEnd)
            {
                SeekTo(_trimStart);
            }

            Preview.Play();
            _isPlaying = true;
        }

        PlayPauseButton.Content = _isPlaying ? "⏸ 暂停" : "▶ 播放";
    }

    private void SeekTo(double seconds)
    {
        _positionSec = Math.Clamp(seconds, 0, _durationSeconds);
        try
        {
            Preview.Position = TimeSpan.FromSeconds(_positionSec);
        }
        catch
        {
            // 忽略定位异常。
        }

        UpdatePlayTimeText(_positionSec);
        UpdatePlayheadOnly();
    }

    // ================================================================
    //  底部时间轴（剪映式，可缩放，可分段）
    // ================================================================

    private double VisibleSpan
    {
        get
        {
            if (_durationSeconds <= 0)
            {
                return 1;
            }

            return Math.Min(_durationSeconds, Math.Max(_durationSeconds / _zoom, MinVisibleSpan));
        }
    }

    private double TimeToX(double t, double width) => (t - _viewStart) / VisibleSpan * width;

    private double XToTime(double x, double width) => _viewStart + x / Math.Max(1, width) * VisibleSpan;

    private async Task LoadFilmstripAsync()
    {
        var duration = _durationSeconds;
        var path = _sourcePath;
        if (duration <= 0.05)
        {
            return;
        }

        // 每 0.25 秒一张缩略图，放大后也足够清晰；限制在 8~80 张之间
        var count = Math.Clamp((int)Math.Round(duration / 0.25), 8, 80);
        try
        {
            var list = await Task.Run(() => VideoEditor.GetTimelineThumbnails(path, duration, count));
            if (_closed || list.Count == 0)
            {
                return;
            }

            _filmThumbnails = list;
            BuildStripImages();
            RedrawTimeline();
        }
        catch
        {
            // 缩略图失败不影响剪辑，时间轴仍可用纯色轨道。
        }
    }

    private void BuildStripImages()
    {
        foreach (var old in _stripImages)
        {
            TimelineCanvas.Children.Remove(old);
        }

        _stripImages.Clear();
        for (var i = 0; i < _filmThumbnails.Count; i++)
        {
            var img = new Image
            {
                Source = _filmThumbnails[i],
                Stretch = Stretch.Fill,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.Linear);
            _stripImages.Add(img);
            // 放在轨道底色之上、遮罩/边框/手柄之下
            TimelineCanvas.Children.Insert(Math.Min(1 + i, TimelineCanvas.Children.Count), img);
        }
    }

    private void LayoutFilmstrip(double w, double trackTop, double trackHeight)
    {
        if (_stripImages.Count == 0 || _durationSeconds <= 0)
        {
            return;
        }

        var span = VisibleSpan;
        var n = _stripImages.Count;
        var slot = _durationSeconds / n;
        for (var i = 0; i < n; i++)
        {
            var img = _stripImages[i];
            var x1 = (i * slot - _viewStart) / span * w;
            var x2 = ((i + 1) * slot - _viewStart) / span * w;
            if (x2 < -1 || x1 > w + 1)
            {
                img.Visibility = Visibility.Collapsed;
                continue;
            }

            // 左右多留 0.5 像素，避免相邻缩略图之间出现细缝
            Canvas.SetLeft(img, x1);
            Canvas.SetTop(img, trackTop);
            img.Width = Math.Max(1, x2 - x1 + 0.5);
            img.Height = trackHeight;
            img.Visibility = Visibility.Visible;
        }
    }

    private void TimelineCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        RedrawRuler();
        RedrawTimeline();
    }

    private void UpdateZoomLabel()
    {
        ZoomLabel.Text = _zoom <= 1.001 ? "×1（整条）" : $"×{_zoom:0.#}";
    }

    private void ZoomSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingZoomSlider || !_mediaReady)
        {
            return;
        }

        var targetZoom = Math.Pow(MaxZoom, ZoomSlider.Value / 100.0);
        // 以当前可视区域中心为锚点缩放，避免画面跳到播放头处
        var centerTime = _viewStart + VisibleSpan / 2;
        SetZoom(targetZoom, centerTime, 0.5);
    }

    private void SetZoom(double targetZoom, double anchorTime, double anchorFrac)
    {
        targetZoom = Math.Clamp(targetZoom, 1, MaxZoom);
        _zoom = targetZoom;
        if (_zoom <= 1.0001)
        {
            _zoom = 1;
            _viewStart = 0;
        }
        else
        {
            var span = VisibleSpan;
            _viewStart = Math.Clamp(anchorTime - anchorFrac * span, 0, Math.Max(0, _durationSeconds - span));
        }

        _updatingZoomSlider = true;
        ZoomSlider.Value = Math.Log(_zoom, MaxZoom) * 100.0;
        _updatingZoomSlider = false;

        UpdateZoomLabel();
        RedrawRuler();
        RedrawTimeline();
    }

    private void Timeline_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_mediaReady || _exporting)
        {
            return;
        }

        var w = TimelineCanvas.ActualWidth;
        if (w <= 1)
        {
            return;
        }

        var p = e.GetPosition(TimelineCanvas);
        var anchorTime = XToTime(p.X, w);
        var factor = e.Delta > 0 ? 1.25 : 1 / 1.25;
        SetZoom(_zoom * factor, anchorTime, Math.Clamp(p.X / w, 0, 1));
        e.Handled = true;
    }

    private void PanLeft_Click(object sender, RoutedEventArgs e)
    {
        PanView(-1);
    }

    private void PanRight_Click(object sender, RoutedEventArgs e)
    {
        PanView(1);
    }

    /// <summary>direction：-1 向左（看更早的片段），+1 向右（看更晚的片段），每次移动当前可视范围的一半。</summary>
    private void PanView(int direction)
    {
        if (!_mediaReady || _exporting)
        {
            return;
        }

        var span = VisibleSpan;
        var maxStart = Math.Max(0, _durationSeconds - span);
        if (maxStart <= 0.0001)
        {
            return;
        }

        var step = Math.Max(0.05, span * 0.5) * direction;
        var newStart = Math.Clamp(_viewStart + step, 0, maxStart);
        if (Math.Abs(newStart - _viewStart) < 1e-6)
        {
            // 已经到最左 / 最右端
            return;
        }

        _viewStart = newStart;
        RedrawRuler();
        RedrawTimeline();
    }

    private void LocatePlayhead_Click(object sender, RoutedEventArgs e)
    {
        if (!_mediaReady || _exporting)
        {
            return;
        }

        var span = VisibleSpan;
        if (span >= _durationSeconds - 0.001)
        {
            return;
        }

        _viewStart = Math.Clamp(_positionSec - span / 2, 0, Math.Max(0, _durationSeconds - span));
        RedrawRuler();
        RedrawTimeline();
    }

    // ---------------- 分段（分割 / 选中 / 合并） ----------------

    private void Split_Click(object sender, RoutedEventArgs e)
    {
        if (!_mediaReady || _exporting)
        {
            return;
        }

        var minGap = Math.Min(MinKeepSeconds, _durationSeconds / 2);

        // 播放头正好在两段的分割点上：再点一次「分割」= 合并这两段
        for (var i = 0; i < _segments.Count - 1; i++)
        {
            if (Math.Abs(_positionSec - _segments[i].End) <= 0.06)
            {
                MergeSegments(i);
                return;
            }
        }

        if (_segments.Count >= MaxSegments)
        {
            MessageBox.Show(this, $"最多只能分成 {MaxSegments} 段。", "分割");
            return;
        }

        var idx = -1;
        for (var i = 0; i < _segments.Count; i++)
        {
            var s = _segments[i];
            if (_positionSec > s.Start + minGap && _positionSec < s.End - minGap)
            {
                idx = i;
                break;
            }
        }

        if (idx < 0)
        {
            MessageBox.Show(this, "请先把播放头（红色竖线）拖到某一段的内部（离两端至少 0.1 秒），再点「分割」。", "分割");
            return;
        }

        var seg = _segments[idx];
        var right = new Segment { Start = _positionSec, End = seg.End };
        seg.End = _positionSec;
        _segments.Insert(idx + 1, right);

        // 选中新分出来的后一段（红线和蓝色手柄跟随到这一段）
        SelectSegment(idx + 1, seekIfOutside: false);
    }

    private void MergeSegments(int index)
    {
        if (index < 0 || index >= _segments.Count - 1)
        {
            return;
        }

        _segments[index].End = _segments[index + 1].End;
        _segments.RemoveAt(index + 1);
        SelectSegment(Math.Min(index, _segments.Count - 1), seekIfOutside: false);
    }

    private void SelectSegment(int index, bool seekIfOutside = true)
    {
        if (index < 0 || index >= _segments.Count)
        {
            return;
        }

        _selectedSegment = index;
        _trimStart = _segments[index].Start;
        _trimEnd = _segments[index].End;

        if (seekIfOutside && _mediaReady && (_positionSec < _trimStart || _positionSec > _trimEnd))
        {
            SeekTo(_trimStart);
        }

        UpdateTrimTexts();
        UpdateSplitUi();
        RedrawTimeline();
    }

    private void SyncSelectedSegment()
    {
        if (_selectedSegment >= 0 && _selectedSegment < _segments.Count)
        {
            _segments[_selectedSegment].Start = _trimStart;
            _segments[_selectedSegment].End = _trimEnd;
        }
    }

    private void UpdateSplitUi()
    {
        if (_segments.Count > 1)
        {
            var parts = _segments.Select((s, i) => $"第{i + 1}段 {FormatTime(s.Start)}–{FormatTime(s.End)}");
            SplitInfoText.Text = $"已分成 {_segments.Count} 段：{string.Join("，", parts)}。点击时间轴上的某一段即可选中并单独裁剪它（蓝框为当前选中段），选中后点「🗑删除」可删掉这一段；拖动段间蓝色手柄可移动分割点；在分割点上再点一次「✂分割」可合并相邻两段。";
            SplitInfoText.Visibility = Visibility.Visible;
        }
        else
        {
            SplitInfoText.Text = string.Empty;
            SplitInfoText.Visibility = Visibility.Collapsed;
        }

        // 只有在已分成多段、并且选中了其中某一段时才显示「删除」按钮
        if (DeleteSegmentButton is not null)
        {
            DeleteSegmentButton.Visibility = _segments.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void DeleteSegment_Click(object sender, RoutedEventArgs e)
    {
        if (!_mediaReady || _exporting || _segments.Count <= 1)
        {
            return;
        }

        if (_selectedSegment < 0 || _selectedSegment >= _segments.Count)
        {
            return;
        }

        var seg = _segments[_selectedSegment];
        var msg = $"确定要删除第 {_selectedSegment + 1} 段（{FormatTime(seg.Start)} – {FormatTime(seg.End)}）吗？\n删除后这一部分将不再保留在视频里，其它片段不受影响。";
        var answer = MessageBox.Show(this, msg, "删除片段", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        var removedIndex = _selectedSegment;
        _segments.RemoveAt(removedIndex);

        // 优先选中被删段后面的那一段；如果删的是最后一段，就选中它前面的那一段
        var nextIndex = Math.Min(removedIndex, _segments.Count - 1);
        SelectSegment(nextIndex, seekIfOutside: true);
        UpdateTrimTexts();
        UpdateSplitUi();
        RedrawTimeline();
    }

    private void Timeline_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_mediaReady || _exporting)
        {
            return;
        }

        var w = TimelineCanvas.ActualWidth;
        if (w <= 1)
        {
            return;
        }

        var p = e.GetPosition(TimelineCanvas);
        const double hit = 12;

        // 1) 段与段之间的分割手柄（优先）
        var bestBoundary = -1;
        var bestBoundaryDist = double.MaxValue;
        for (var i = 0; i < _segments.Count - 1; i++)
        {
            var xb = TimeToX(_segments[i].End, w);
            if (xb < -1 || xb > w + 1)
            {
                continue;
            }

            var d = Math.Abs(p.X - xb);
            if (d <= hit && d < bestBoundaryDist)
            {
                bestBoundaryDist = d;
                bestBoundary = i;
            }
        }

        if (bestBoundary >= 0)
        {
            _tlDrag = TimelineDrag.Boundary;
            _dragBoundary = bestBoundary;
            TimelineCanvas.CaptureMouse();
            e.Handled = true;
            return;
        }

        // 2) 选中片段两端的蓝色手柄
        var xStart = Math.Clamp(TimeToX(_trimStart, w), 0, w);
        var xEnd = Math.Clamp(TimeToX(_trimEnd, w), 0, w);
        var xPos = Math.Clamp(TimeToX(_positionSec, w), 0, w);
        var dStart = Math.Abs(p.X - xStart);
        var dEnd = Math.Abs(p.X - xEnd);

        if (dStart <= hit || dEnd <= hit)
        {
            if (Math.Abs(dStart - dEnd) < 0.01 && Math.Abs(xStart - xEnd) < 0.01)
            {
                _tlDrag = _trimStart < _viewStart ? TimelineDrag.Start : TimelineDrag.End;
            }
            else
            {
                _tlDrag = dStart <= dEnd ? TimelineDrag.Start : TimelineDrag.End;
            }
        }
        else if (Math.Abs(p.X - xPos) <= 8 && xPos > 1 && xPos < w - 1)
        {
            _tlDrag = TimelineDrag.Playhead;
        }
        else
        {
            // 空白处：按下先记为候选——没移动=点击（选中该处片段并定位）；横向拖动=平移时间轴
            _tlDrag = TimelineDrag.PanCandidate;
            _panDownX = p.X;
            _panDownTime = XToTime(p.X, w);
            _panDownViewStart = _viewStart;
        }

        TimelineCanvas.CaptureMouse();
        e.Handled = true;
    }

    private void Timeline_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_mediaReady || _exporting)
        {
            return;
        }

        var w = TimelineCanvas.ActualWidth;
        if (w <= 1)
        {
            return;
        }

        var p = e.GetPosition(TimelineCanvas);

        if (_tlDrag == TimelineDrag.None)
        {
            var xS = Math.Clamp(TimeToX(_trimStart, w), 0, w);
            var xE = Math.Clamp(TimeToX(_trimEnd, w), 0, w);
            var xP = Math.Clamp(TimeToX(_positionSec, w), 0, w);
            var nearHandle = Math.Abs(p.X - xS) <= 12 || Math.Abs(p.X - xE) <= 12 || Math.Abs(p.X - xP) <= 8;
            if (!nearHandle)
            {
                for (var i = 0; i < _segments.Count - 1 && !nearHandle; i++)
                {
                    var xb = TimeToX(_segments[i].End, w);
                    if (xb >= 0 && xb <= w && Math.Abs(p.X - xb) <= 12)
                    {
                        nearHandle = true;
                    }
                }
            }

            TimelineCanvas.Cursor = nearHandle ? Cursors.SizeWE : Cursors.Hand;
            return;
        }

        if (_tlDrag == TimelineDrag.PanCandidate)
        {
            if (Math.Abs(p.X - _panDownX) < 4)
            {
                return;
            }

            _tlDrag = TimelineDrag.Pan;
        }

        if (_tlDrag == TimelineDrag.Pan)
        {
            var span = VisibleSpan;
            var dx = p.X - _panDownX;
            _viewStart = Math.Clamp(_panDownViewStart - dx / w * span, 0, Math.Max(0, _durationSeconds - span));
            RedrawRuler();
            RedrawTimeline();
            return;
        }

        // 拖手柄 / 播放头：鼠标贴近左右边缘时自动平移时间轴
        var curSpan = VisibleSpan;
        if (curSpan < _durationSeconds - 0.01)
        {
            const double edge = 26;
            double dir = 0;
            if (p.X < edge)
            {
                dir = -(edge - p.X) / edge;
            }
            else if (p.X > w - edge)
            {
                dir = (p.X - (w - edge)) / edge;
            }

            if (dir != 0)
            {
                var newStart = Math.Clamp(_viewStart + dir * curSpan * 0.05, 0, Math.Max(0, _durationSeconds - curSpan));
                if (Math.Abs(newStart - _viewStart) > 1e-6)
                {
                    _viewStart = newStart;
                    RedrawRuler();
                }
            }
        }

        var t = Math.Clamp(XToTime(Math.Clamp(p.X, 0, w), w), 0, _durationSeconds);
        var minGap = Math.Min(MinKeepSeconds, _durationSeconds / 2);

        if (_tlDrag == TimelineDrag.Start)
        {
            var minStart = _selectedSegment > 0 ? _segments[_selectedSegment - 1].End : 0;
            var maxStart = Math.Max(minStart, _trimEnd - minGap);
            _trimStart = Math.Clamp(t, minStart, maxStart);
            SyncSelectedSegment();
            if (_positionSec < _trimStart)
            {
                SeekTo(_trimStart);
            }

            UpdateTrimTexts();
            RedrawTimeline();
        }
        else if (_tlDrag == TimelineDrag.End)
        {
            var maxEnd = _selectedSegment < _segments.Count - 1 ? _segments[_selectedSegment + 1].Start : _durationSeconds;
            var minEnd = Math.Min(maxEnd, _trimStart + minGap);
            _trimEnd = Math.Clamp(t, minEnd, maxEnd);
            SyncSelectedSegment();
            if (_positionSec > _trimEnd)
            {
                SeekTo(_trimEnd);
            }

            UpdateTrimTexts();
            RedrawTimeline();
        }
        else if (_tlDrag == TimelineDrag.Boundary && _dragBoundary >= 0 && _dragBoundary < _segments.Count - 1)
        {
            var left = _segments[_dragBoundary];
            var right = _segments[_dragBoundary + 1];
            var lo = left.Start + minGap;
            var hi = right.End - minGap;
            if (hi > lo)
            {
                var nt = Math.Clamp(t, lo, hi);
                left.End = nt;
                right.Start = nt;
                if (_selectedSegment == _dragBoundary)
                {
                    _trimEnd = nt;
                }
                else if (_selectedSegment == _dragBoundary + 1)
                {
                    _trimStart = nt;
                }

                UpdateTrimTexts();
                RedrawTimeline();
            }
        }
        else if (_tlDrag == TimelineDrag.Playhead)
        {
            SeekTo(t);
        }
    }

    private void Timeline_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_tlDrag == TimelineDrag.None)
        {
            return;
        }

        var mode = _tlDrag;
        _tlDrag = TimelineDrag.None;
        _dragBoundary = -1;
        TimelineCanvas.ReleaseMouseCapture();

        if (mode == TimelineDrag.PanCandidate)
        {
            // 空白处单击（没有拖动）→ 选中点击处的片段（若有）并把播放头跳到该位置
            var t = Math.Clamp(_panDownTime, 0, _durationSeconds);
            for (var i = 0; i < _segments.Count; i++)
            {
                if (t >= _segments[i].Start && t <= _segments[i].End)
                {
                    SelectSegment(i, seekIfOutside: false);
                    break;
                }
            }

            SeekTo(t);
        }
        else if (mode == TimelineDrag.Start || mode == TimelineDrag.End)
        {
            if (_positionSec < _trimStart || _positionSec > _trimEnd)
            {
                SeekTo(_trimStart);
            }

            UpdateTrimTexts();
            UpdateSplitUi();
            RedrawTimeline();
        }
        else if (mode == TimelineDrag.Boundary)
        {
            UpdateTrimTexts();
            UpdateSplitUi();
            RedrawTimeline();
        }
    }

    private void RedrawTimeline()
    {
        var w = TimelineCanvas.ActualWidth;
        if (w <= 1 || !_mediaReady)
        {
            return;
        }

        SetRect(_trackBg, 0, TrackTop, w, TrackHeight);
        LayoutFilmstrip(w, TrackTop, TrackHeight);

        // 1) 空白区（被裁掉的时间）盖半透明白
        var gaps = new List<(double A, double B)>();
        var prevEnd = 0.0;
        foreach (var s in _segments)
        {
            if (s.Start > prevEnd + 1e-4)
            {
                gaps.Add((prevEnd, s.Start));
            }

            prevEnd = Math.Max(prevEnd, s.End);
        }

        if (prevEnd < _durationSeconds - 1e-4)
        {
            gaps.Add((prevEnd, _durationSeconds));
        }

        for (var i = 0; i < _gapVeils.Length; i++)
        {
            if (i < gaps.Count)
            {
                var x1 = TimeToX(gaps[i].A, w);
                var x2 = TimeToX(gaps[i].B, w);
                SetRect(_gapVeils[i], x1, TrackTop, Math.Max(0, x2 - x1), TrackHeight);
                _gapVeils[i].Visibility = Visibility.Visible;
            }
            else
            {
                _gapVeils[i].Visibility = Visibility.Collapsed;
            }
        }

        // 2) 每个片段一个边框
        var selStroke = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB));
        var unselStroke = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
        var unselFill = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
        for (var i = 0; i < MaxSegments; i++)
        {
            if (i < _segments.Count)
            {
                var s = _segments[i];
                var x1 = TimeToX(s.Start, w);
                var x2 = TimeToX(s.End, w);
                var selected = i == _selectedSegment;
                SetRect(_segRects[i], x1, TrackTop, Math.Max(2, x2 - x1), TrackHeight);
                _segRects[i].Stroke = selected ? selStroke : unselStroke;
                _segRects[i].StrokeThickness = selected ? 2.5 : 1.5;
                _segRects[i].Fill = selected ? Brushes.Transparent : unselFill;
                _segRects[i].Visibility = Visibility.Visible;
            }
            else
            {
                _segRects[i].Visibility = Visibility.Collapsed;
            }
        }

        // 3) 选中片段的两端蓝色手柄
        var xs1 = Math.Clamp(TimeToX(_trimStart, w), 0, w);
        var xs2 = Math.Clamp(TimeToX(_trimEnd, w), 0, w);
        _leftHandle.Visibility = Visibility.Visible;
        _rightHandle.Visibility = Visibility.Visible;
        Canvas.SetLeft(_leftHandle, Math.Clamp(xs1 - 7, 0, Math.Max(0, w - 14)));
        Canvas.SetTop(_leftHandle, 3);
        Canvas.SetLeft(_rightHandle, Math.Clamp(xs2 - 7, 0, Math.Max(0, w - 14)));
        Canvas.SetTop(_rightHandle, 3);

        // 4) 段与段之间的分割手柄
        for (var i = 0; i < _boundaryHandles.Length; i++)
        {
            if (i < _segments.Count - 1)
            {
                var xb = TimeToX(_segments[i].End, w);
                if (xb >= -2 && xb <= w + 2)
                {
                    _boundaryHandles[i].Visibility = Visibility.Visible;
                    Canvas.SetLeft(_boundaryHandles[i], Math.Clamp(xb - 7, 0, Math.Max(0, w - 14)));
                    Canvas.SetTop(_boundaryHandles[i], 3);
                }
                else
                {
                    _boundaryHandles[i].Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                _boundaryHandles[i].Visibility = Visibility.Collapsed;
            }
        }

        // 5) 播放头
        var xp = Math.Clamp(TimeToX(_positionSec, w), 0, w);
        _playhead.Visibility = Visibility.Visible;
        Canvas.SetLeft(_playhead, xp - 1);
        Canvas.SetTop(_playhead, 0);
        _playhead.Height = 64;
    }

    private void UpdatePlayheadOnly()
    {
        if (!_mediaReady)
        {
            return;
        }

        var w = TimelineCanvas.ActualWidth;
        if (w <= 1)
        {
            return;
        }

        var xp = Math.Clamp(TimeToX(_positionSec, w), 0, w);
        Canvas.SetLeft(_playhead, xp - 1);
    }

    private void RedrawRuler()
    {
        RulerCanvas.Children.Clear();
        var w = RulerCanvas.ActualWidth;
        if (w <= 1 || !_mediaReady || _durationSeconds <= 0)
        {
            return;
        }

        var span = VisibleSpan;
        double[] candidates = { 0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600 };
        var step = candidates[^1];
        foreach (var c in candidates)
        {
            if (c / span * w >= 64)
            {
                step = c;
                break;
            }
        }

        var tickBrush = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));
        var labelBrush = new SolidColorBrush(Color.FromRgb(0x66, 0x70, 0x85));
        var first = Math.Ceiling(_viewStart / step - 1e-9) * step;
        var viewEnd = _viewStart + span;

        for (var t = first; t <= viewEnd + 1e-6; t += step)
        {
            var x = (t - _viewStart) / span * w;
            if (x < -1 || x > w + 1)
            {
                continue;
            }

            var tick = new Rectangle
            {
                Width = 1,
                Height = 7,
                Fill = tickBrush,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(tick, x);
            Canvas.SetTop(tick, 15);
            RulerCanvas.Children.Add(tick);

            var label = new TextBlock
            {
                Text = FormatRulerTime(t, step < 1),
                FontSize = 10,
                Foreground = labelBrush,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(label, x + 3);
            Canvas.SetTop(label, 0);
            RulerCanvas.Children.Add(label);
        }
    }

    private static string FormatRulerTime(double seconds, bool withTenth)
    {
        if (seconds < 0)
        {
            seconds = 0;
        }

        var ts = TimeSpan.FromSeconds(seconds);
        if (ts.TotalHours >= 1)
        {
            return withTenth
                ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 100}"
                : $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}";
        }

        return withTenth
            ? $"{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 100}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}";
    }

    private void UpdateTrimTexts()
    {
        StartTimeText.Text = FormatTime(_trimStart);
        EndTimeText.Text = FormatTime(_trimEnd);
        var keep = Math.Max(0, _trimEnd - _trimStart);
        KeepDurationText.Text = $"将保留 {keep:0.#} 秒（原视频 {_durationSeconds:0.#} 秒）";
    }

    // ================================================================
    //  画面裁剪（手机相册式：拖动四边 / 四角手柄向内裁）
    // ================================================================

    private void OverlayCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateVideoDisplayRect();
    }

    private void UpdateVideoDisplayRect()
    {
        var cw = OverlayCanvas.ActualWidth;
        var ch = OverlayCanvas.ActualHeight;
        var vw = Preview.NaturalVideoWidth;
        var vh = Preview.NaturalVideoHeight;
        if (cw < 2 || ch < 2 || vw <= 0 || vh <= 0)
        {
            _videoDisplayRect = Rect.Empty;
            RedrawCropVisuals();
            return;
        }

        var scale = Math.Min(cw / vw, ch / vh);
        var dw = vw * scale;
        var dh = vh * scale;
        _videoDisplayRect = new Rect((cw - dw) / 2, (ch - dh) / 2, dw, dh);
        if (_cropPx.IsEmpty)
        {
            _cropPx = new Rect(0, 0, vw, vh);
        }

        RedrawCropVisuals();
    }

    private bool CropIsFullFrame()
    {
        var vw = Preview.NaturalVideoWidth;
        var vh = Preview.NaturalVideoHeight;
        if (_cropPx.IsEmpty || vw <= 0 || vh <= 0)
        {
            return true;
        }

        return _cropPx.Left <= 0.5 && _cropPx.Top <= 0.5 && _cropPx.Right >= vw - 0.5 && _cropPx.Bottom >= vh - 0.5;
    }

    private void RedrawCropVisuals()
    {
        var vw = Preview.NaturalVideoWidth;
        var vh = Preview.NaturalVideoHeight;
        if (!_mediaReady || _videoDisplayRect.IsEmpty || _cropPx.IsEmpty || vw <= 0 || vh <= 0)
        {
            _dimTop.Visibility = _dimBottom.Visibility = _dimLeftV.Visibility = _dimRightV.Visibility = Visibility.Collapsed;
            _cropBorder.Visibility = Visibility.Collapsed;
            foreach (var h in _cropHandles)
            {
                h.Visibility = Visibility.Collapsed;
            }

            return;
        }

        var d = _videoDisplayRect;
        var scale = d.Width / vw;
        var r = new Rect(
            d.Left + _cropPx.X * scale,
            d.Top + _cropPx.Y * scale,
            _cropPx.Width * scale,
            _cropPx.Height * scale);

        // 裁剪框之外的画面区域盖一层半透明遮罩
        SetVisibleRect(_dimTop, d.Left, d.Top, d.Width, r.Top - d.Top);
        SetVisibleRect(_dimBottom, d.Left, r.Bottom, d.Width, d.Bottom - r.Bottom);
        SetVisibleRect(_dimLeftV, d.Left, r.Top, r.Left - d.Left, r.Height);
        SetVisibleRect(_dimRightV, r.Right, r.Top, d.Right - r.Right, r.Height);

        SetVisibleRect(_cropBorder, r.Left, r.Top, r.Width, r.Height);
        _cropBorder.Visibility = Visibility.Visible;

        // 8 个手柄：四角 + 四边中点
        var mx = (r.Left + r.Right) / 2;
        var my = (r.Top + r.Bottom) / 2;
        Point[] pts =
        {
            new(r.Left, r.Top), new(r.Right, r.Top), new(r.Left, r.Bottom), new(r.Right, r.Bottom),
            new(mx, r.Top), new(mx, r.Bottom), new(r.Left, my), new(r.Right, my)
        };
        for (var i = 0; i < pts.Length; i++)
        {
            var h = _cropHandles[i];
            Canvas.SetLeft(h, pts[i].X - h.Width / 2);
            Canvas.SetTop(h, pts[i].Y - h.Height / 2);
            h.Visibility = Visibility.Visible;
        }
    }

    private static void SetVisibleRect(Rectangle rect, double x, double y, double w, double h)
    {
        if (w <= 0.5 || h <= 0.5)
        {
            rect.Visibility = Visibility.Collapsed;
            return;
        }

        rect.Visibility = Visibility.Visible;
        Canvas.SetLeft(rect, x);
        Canvas.SetTop(rect, y);
        rect.Width = w;
        rect.Height = h;
    }

    private static void SetRect(Rectangle rect, double x, double y, double w, double h)
    {
        if (w < 0)
        {
            w = 0;
        }

        if (h < 0)
        {
            h = 0;
        }

        Canvas.SetLeft(rect, x);
        Canvas.SetTop(rect, y);
        rect.Width = w;
        rect.Height = h;
    }

    private Point CanvasToVideoPx(Point p)
    {
        var vw = Preview.NaturalVideoWidth;
        var vh = Preview.NaturalVideoHeight;
        var d = _videoDisplayRect;
        if (d.IsEmpty || vw <= 0)
        {
            return new Point(0, 0);
        }

        var scale = vw / d.Width;
        return new Point(
            Math.Clamp((p.X - d.Left) * scale, 0, vw),
            Math.Clamp((p.Y - d.Top) * scale, 0, vh));
    }

    private int HitTestCropHandle(Point p)
    {
        if (_videoDisplayRect.IsEmpty || _cropPx.IsEmpty || !_mediaReady)
        {
            return 0;
        }

        var vw = Preview.NaturalVideoWidth;
        var scale = _videoDisplayRect.Width / Math.Max(1, vw);
        var d = _videoDisplayRect;
        var r = new Rect(d.Left + _cropPx.X * scale, d.Top + _cropPx.Y * scale, _cropPx.Width * scale, _cropPx.Height * scale);
        var mx = (r.Left + r.Right) / 2;
        var my = (r.Top + r.Bottom) / 2;

        (Point P, int Mask)[] handles =
        {
            (new Point(r.Left, r.Top), HandleL | HandleT),
            (new Point(r.Right, r.Top), HandleR | HandleT),
            (new Point(r.Left, r.Bottom), HandleL | HandleB),
            (new Point(r.Right, r.Bottom), HandleR | HandleB),
            (new Point(mx, r.Top), HandleT),
            (new Point(mx, r.Bottom), HandleB),
            (new Point(r.Left, my), HandleL),
            (new Point(r.Right, my), HandleR)
        };

        const double threshold = 11;
        var bestMask = 0;
        var bestDist = threshold + 1;
        foreach (var (hp, mask) in handles)
        {
            var dist = Math.Max(Math.Abs(p.X - hp.X), Math.Abs(p.Y - hp.Y));
            if (dist <= threshold && dist < bestDist)
            {
                bestDist = dist;
                bestMask = mask;
            }
        }

        if (bestMask != 0)
        {
            return bestMask;
        }

        if (r.Contains(p))
        {
            return HandleMove;
        }

        return 0;
    }

    private void Overlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_mediaReady || _exporting || _videoDisplayRect.IsEmpty)
        {
            return;
        }

        var p = e.GetPosition(OverlayCanvas);
        if (!_videoDisplayRect.Contains(p) && HitTestCropHandle(p) == 0)
        {
            return;
        }

        var mask = HitTestCropHandle(p);
        if (mask == 0)
        {
            return;
        }

        _cropDragging = true;
        _cropHandle = mask;
        _cropStartRect = _cropPx;
        _cropDragStartPx = CanvasToVideoPx(p);
        OverlayCanvas.CaptureMouse();
        e.Handled = true;
    }

    private void Overlay_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_cropDragging)
        {
            if (_mediaReady && !_exporting)
            {
                OverlayCanvas.Cursor = CursorForMask(HitTestCropHandle(e.GetPosition(OverlayCanvas)));
            }

            return;
        }

        var vw = (double)Preview.NaturalVideoWidth;
        var vh = (double)Preview.NaturalVideoHeight;
        if (vw <= 0 || vh <= 0)
        {
            return;
        }

        var px = CanvasToVideoPx(e.GetPosition(OverlayCanvas));
        const double minSize = 16;
        var l = _cropStartRect.Left;
        var t = _cropStartRect.Top;
        var r = _cropStartRect.Right;
        var b = _cropStartRect.Bottom;

        if (_cropHandle == HandleMove)
        {
            var w = _cropStartRect.Width;
            var h = _cropStartRect.Height;
            l = Math.Clamp(_cropStartRect.Left + (px.X - _cropDragStartPx.X), 0, Math.Max(0, vw - w));
            t = Math.Clamp(_cropStartRect.Top + (px.Y - _cropDragStartPx.Y), 0, Math.Max(0, vh - h));
            r = l + w;
            b = t + h;
        }
        else
        {
            if ((_cropHandle & HandleL) != 0)
            {
                l = Math.Clamp(px.X, 0, Math.Max(0, r - minSize));
            }

            if ((_cropHandle & HandleR) != 0)
            {
                r = Math.Clamp(px.X, Math.Min(vw, l + minSize), vw);
            }

            if ((_cropHandle & HandleT) != 0)
            {
                t = Math.Clamp(px.Y, 0, Math.Max(0, b - minSize));
            }

            if ((_cropHandle & HandleB) != 0)
            {
                b = Math.Clamp(px.Y, Math.Min(vh, t + minSize), vh);
            }
        }

        l = Math.Round(Math.Clamp(l, 0, vw - minSize));
        t = Math.Round(Math.Clamp(t, 0, vh - minSize));
        r = Math.Round(Math.Clamp(r, l + minSize, vw));
        b = Math.Round(Math.Clamp(b, t + minSize, vh));
        _cropPx = new Rect(l, t, r - l, b - t);

        RedrawCropVisuals();
        UpdateCropInfoText();
    }

    private void Overlay_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_cropDragging)
        {
            return;
        }

        _cropDragging = false;
        _cropHandle = 0;
        OverlayCanvas.ReleaseMouseCapture();
        RedrawCropVisuals();
        UpdateCropInfoText();
    }

    private void Overlay_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_cropDragging)
        {
            OverlayCanvas.Cursor = Cursors.Arrow;
        }
    }

    private static Cursor CursorForMask(int mask)
    {
        return mask switch
        {
            HandleL | HandleT => Cursors.SizeNWSE,
            HandleR | HandleB => Cursors.SizeNWSE,
            HandleR | HandleT => Cursors.SizeNESW,
            HandleL | HandleB => Cursors.SizeNESW,
            HandleL | HandleR => Cursors.SizeWE,
            HandleT | HandleB => Cursors.SizeNS,
            HandleMove => Cursors.SizeAll,
            _ => Cursors.Arrow
        };
    }

    private void UpdateCropInfoText()
    {
        var vw = Preview.NaturalVideoWidth;
        var vh = Preview.NaturalVideoHeight;
        if (vw <= 0 || vh <= 0)
        {
            CropInfoText.Text = "等待视频加载…";
            return;
        }

        if (CropIsFullFrame())
        {
            CropInfoText.Text = $"整幅画面 {vw}×{vh}（未裁剪）。拖动画面四边/四角的小方块可向内裁剪。";
        }
        else
        {
            var c = _cropPx;
            CropInfoText.Text = $"保留区域 {Math.Round(c.Width)}×{Math.Round(c.Height)}（左上 X={Math.Round(c.X)}, Y={Math.Round(c.Y)}），框外画面会被裁掉。";
        }
    }

    private void ResetCrop_Click(object sender, RoutedEventArgs e)
    {
        var vw = Preview.NaturalVideoWidth;
        var vh = Preview.NaturalVideoHeight;
        if (vw > 0 && vh > 0)
        {
            _cropPx = new Rect(0, 0, vw, vh);
        }

        _cropDragging = false;
        _cropHandle = 0;
        RedrawCropVisuals();
        UpdateCropInfoText();
    }

    // ================================================================
    //  导出
    // ================================================================

    /// <summary>多段时让用户选择导出哪一段：返回 0=取消，1..N=只导出第 k 段，-1=全部导出。</summary>
    private int AskSegmentsExportChoice()
    {
        var win = new Window
        {
            Owner = this,
            Title = "选择要导出的片段",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Background = Brushes.White
        };
        var choice = 0;
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = $"视频已分成 {_segments.Count} 段，请选择要导出的内容：",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
            Foreground = new SolidColorBrush(Color.FromRgb(0x34, 0x40, 0x54))
        });

        Button MakeButton(string text, int value)
        {
            var b = new Button
            {
                Content = text,
                Height = 34,
                Margin = new Thickness(0, 0, 0, 8),
                FontWeight = FontWeights.SemiBold
            };
            b.Click += (_, _) =>
            {
                choice = value;
                win.DialogResult = true;
            };
            return b;
        }

        for (var i = 0; i < _segments.Count; i++)
        {
            var s = _segments[i];
            panel.Children.Add(MakeButton($"只导出第 {i + 1} 段（{FormatTime(s.Start)} – {FormatTime(s.End)}）", i + 1));
        }

        panel.Children.Add(MakeButton($"全部导出（共 {_segments.Count} 段，分别保存为 {_segments.Count} 个新视频加入列表）", -1));
        var cancel = new Button
        {
            Content = "取消",
            Height = 34,
            FontWeight = FontWeights.Normal
        };
        cancel.Click += (_, _) =>
        {
            choice = 0;
            win.DialogResult = true;
        };
        panel.Children.Add(cancel);
        win.Content = panel;
        win.ShowDialog();
        return choice;
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_exporting || !_mediaReady)
        {
            return;
        }

        var vw = Preview.NaturalVideoWidth;
        var vh = Preview.NaturalVideoHeight;
        if (vw <= 0 || vh <= 0)
        {
            MessageBox.Show(this, "视频还没有加载完成，请稍候再试。", "剪辑");
            return;
        }

        // 先决定要导出哪些片段：1 段=直接导出当前选中段；多段=让用户选某一段 / 全部
        var jobs = new List<(double Start, double End, string Label)>();
        if (_segments.Count > 1)
        {
            var choice = AskSegmentsExportChoice();
            if (choice == 0)
            {
                return;
            }

            if (choice == -1)
            {
                for (var i = 0; i < _segments.Count; i++)
                {
                    jobs.Add((_segments[i].Start, _segments[i].End, $"第{i + 1}段"));
                }
            }
            else if (choice >= 1 && choice <= _segments.Count)
            {
                var s = _segments[choice - 1];
                jobs.Add((s.Start, s.End, $"第{choice}段"));
            }
            else
            {
                return;
            }
        }
        else
        {
            jobs.Add((_trimStart, _trimEnd, string.Empty));
        }

        if (jobs.Any(j => j.End - j.Start < 0.15))
        {
            MessageBox.Show(this, "保留的片段太短了，请调整起点/终点。", "剪辑");
            return;
        }

        VideoEditor.PixelCrop? requestedCrop = null;
        VideoEditor.PixelCrop normalized;
        try
        {
            if (!CropIsFullFrame())
            {
                var c = _cropPx;
                requestedCrop = new VideoEditor.PixelCrop(
                    (int)Math.Round(c.X),
                    (int)Math.Round(c.Y),
                    (int)Math.Round(c.Width),
                    (int)Math.Round(c.Height));
            }

            normalized = VideoEditor.NormalizeCrop(requestedCrop, vw, vh);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "剪辑");
            return;
        }

        _exporting = true;
        _exportCts = new CancellationTokenSource();
        var token = _exportCts.Token;
        SetBusy(true);
        ExportProgress.Value = 0;
        ExportStatusText.Text = "正在剪辑导出… 0%";
        try
        {
            Preview.Pause();
            _isPlaying = false;
        }
        catch
        {
            // 忽略暂停失败。
        }

        var createdFiles = new List<string>();
        var videos = new List<CapturedVideo>();
        try
        {
            for (var ji = 0; ji < jobs.Count; ji++)
            {
                var job = jobs[ji];
                var start = TimeSpan.FromSeconds(job.Start);
                var end = TimeSpan.FromSeconds(job.End);
                var newFileName = $"{Guid.NewGuid()}.mp4";
                var destPath = VideoGalleryStore.GetPath(newFileName);
                createdFiles.Add(newFileName);
                var jobIndex = ji;
                var totalJobs = jobs.Count;

                await Task.Run(() => VideoEditor.Export(
                    _sourcePath,
                    destPath,
                    start,
                    end,
                    requestedCrop,
                    p =>
                    {
                        try
                        {
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (_closed)
                                {
                                    return;
                                }

                                var overall = (jobIndex + p) / totalJobs;
                                ExportProgress.Value = overall * 100;
                                var prefix = totalJobs > 1 ? $"{job.Label} · " : string.Empty;
                                ExportStatusText.Text = $"正在剪辑导出 {prefix}{overall * 100:0}%";
                            }));
                        }
                        catch
                        {
                            // 窗口已关闭时忽略进度更新。
                        }
                    },
                    token), token);

                if (_closed)
                {
                    foreach (var f in createdFiles)
                    {
                        VideoGalleryStore.DeleteFile(f);
                    }

                    return;
                }

                var fi = new FileInfo(destPath);
                DrawingRectangle? newBounds = null;
                if (_source.Bounds is DrawingRectangle original)
                {
                    newBounds = new DrawingRectangle(
                        original.X + normalized.X,
                        original.Y + normalized.Y,
                        normalized.Width,
                        normalized.Height);
                }

                videos.Add(new CapturedVideo
                {
                    FileName = newFileName,
                    CreatedAt = DateTime.Now,
                    FileSizeBytes = fi.Exists ? fi.Length : 0,
                    DurationSeconds = (end - start).TotalSeconds,
                    Bounds = newBounds,
                    IsSelected = false
                });
            }

            ResultVideos.Clear();
            ResultVideos.AddRange(videos);
            ExportProgress.Value = 100;
            ExportStatusText.Text = jobs.Count > 1 ? $"剪辑完成（已导出 {jobs.Count} 段新视频）。" : "剪辑完成。";
            DialogResult = true;
            Close();
        }
        catch (OperationCanceledException)
        {
            foreach (var f in createdFiles)
            {
                VideoGalleryStore.DeleteFile(f);
            }

            if (!_closed)
            {
                ExportProgress.Value = 0;
                ExportStatusText.Text = "已取消导出。";
            }
        }
        catch (Exception ex)
        {
            foreach (var f in createdFiles)
            {
                VideoGalleryStore.DeleteFile(f);
            }

            if (!_closed)
            {
                ExportProgress.Value = 0;
                ExportStatusText.Text = "导出失败。";
                MessageBox.Show(this, $"剪辑失败：{ex.Message}", "剪辑失败");
            }
        }
        finally
        {
            _exporting = false;
            if (!_closed)
            {
                SetBusy(false);
            }
        }
    }

    private void SetBusy(bool busy)
    {
        ExportButton.IsEnabled = !busy;
        ZoomSlider.IsEnabled = !busy;
        PlayPauseButton.IsEnabled = !busy;
        PanLeftButton.IsEnabled = !busy;
        PanRightButton.IsEnabled = !busy;
        LocatePlayheadButton.IsEnabled = !busy;
        SplitButton.IsEnabled = !busy;
        DeleteSegmentButton.IsEnabled = !busy;
        CancelButton.Content = busy ? "取消导出" : "关闭";
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_exporting)
        {
            _exportCts?.Cancel();
            ExportStatusText.Text = "正在取消…";
            return;
        }

        Close();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _closed = true;
        try
        {
            _exportCts?.Cancel();
        }
        catch
        {
            // 忽略。
        }
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _timer.Stop();
        try
        {
            Preview.Stop();
            Preview.Close();
            Preview.Source = null;
        }
        catch
        {
            // 释放播放器失败忽略。
        }

        _exportCts?.Dispose();
    }

    // ================================================================
    //  工具
    // ================================================================

    private void UpdatePlayTimeText(double seconds)
    {
        PlayTimeText.Text = $"{FormatTime(seconds)} / {FormatTime(_durationSeconds)}";
    }

    private static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
        {
            seconds = 0;
        }

        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 100}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 100}";
    }
}
