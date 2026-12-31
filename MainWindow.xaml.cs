using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ScreenshotClicker.Models;
using ScreenshotClicker.Services;
using ScreenshotClicker.Windows;
using DrawingPoint = System.Drawing.Point;
using MouseAction = ScreenshotClicker.Models.MouseAction;
using WpfImage = System.Windows.Controls.Image;
using ImageConverter = ScreenshotClicker.Services.ImageConverter;

namespace ScreenshotClicker;

public partial class MainWindow : Window
{
    private readonly MonitorEngine _engine = new();
    private readonly SequenceEngine _sequenceEngine = new();
    private readonly List<DrawingPoint> _sequencePoints = new();
    private readonly List<ScreenMarker> _markers = new();
    private readonly MarkerSettings _markerSettings = MarkerSettingsStore.Load();
    private MarkerDesign _markerDesign = new();
    private MarkerOverlayWindow? _markerOverlay;
    private MarkerActionWindow? _markerActionPopup;
    private bool _markerOverlayVisible;
    private bool _hideMarkersDuringMonitor = true;
    private bool _minimizedForVideoRecording;
    private GlobalHotkey? _hotkey;
    private GlobalMouseHook? _mouseHook;
    private PreClickHintWindow? _preClickHint;
    private TaskCompletionSource<bool>? _prepTcs;
    private bool _preparing;
    private bool _restarting;
    private bool _isClosing;
    private bool _emergencyHotkeyReady;
    private bool _allHotkeysOk;
    private System.Windows.Threading.DispatcherTimer? _hotkeyRetryTimer;
    private bool _suppressRepeatConfirm;
    private int _lastRepeatIndex = 2;
    private readonly List<(bool Ctrl, bool Alt, Key Key, Action Action)> _hotkeyDefs = new();
    private readonly List<MonitorTarget> _targets = new();
    private readonly List<CapturedImage> _capturedImages = new();
    private readonly VideoRecorder _videoRecorder = new();
    private RecordingStopWindow? _recordingStopWindow;
    private RegionRecordingFrameWindow? _recordingFrameWindow;
    private readonly List<CapturedVideo> _capturedVideos = VideoGalleryStore.Load();
    private readonly TimerSettings _timerSettings = TimerSettingsStore.Load();
    private TimerOverlayWindow? _timerOverlay;
    private bool _timerUiReady;
    private readonly LongPressOptions _longPressOptions = LongPressSettingsStore.Load();
    private LongPressClicker? _longPressClicker;
    private bool _longPressUiReady;
    private readonly System.Windows.Threading.DispatcherTimer _longPressStatusTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(300)
    };
    private DrawingPoint? _clickPoint;

    public MainWindow()
    {
        InitializeComponent();
        ClearClipboardTempDir();

        _capturedImages = CaptureGalleryStore.Load();
        RefreshCaptureGallery();
        RefreshVideos();

        _videoRecorder.Completed += OnVideoRecordingCompleted;
        _videoRecorder.Failed += OnVideoRecordingFailed;

        _markerDesign = _markerSettings.Current?.Clone() ?? new MarkerDesign();

        ModeCombo.SelectionChanged += (_, _) => UpdateModeUi();
        PreClickCountBox.TextChanged += (_, _) => UpdatePreClickIntervalEnabled();
        PostTriggerCombo.SelectionChanged += (_, _) => UpdatePostTriggerEnabled();
        _engine.Log += message => Dispatcher.Invoke(() => AppendLog(message));
        _engine.ManualClicksRequested += OnManualClicksRequested;
        _engine.Stopped += () =>
        {
            if (_isClosing)
            {
                return;
            }

            Dispatcher.BeginInvoke(new Action(OnEngineStopped));
        };
        _sequenceEngine.Log += message => Dispatcher.Invoke(() => AppendSequenceLog(message));
        _sequenceEngine.Stopped += () =>
        {
            if (!_isClosing)
            {
                Dispatcher.BeginInvoke(new Action(OnSequenceStopped));
            }
        };

        // 监测运行中，在本工具窗口内点击（按钮/滑块/下拉等）引起的画面变化忽略。
        PreviewMouseDown += (_, _) => _engine.NotifyUiClick();

        SourceInitialized += OnSourceInitialized;
        Closed += OnClosed;

        AppendLog("程序已启动。");
        UpdateModeUi();
        UpdatePreClickIntervalEnabled();
        UpdatePostTriggerEnabled();
        ActionCombo.SelectionChanged += (_, _) => UpdatePressDurationUi();
        SequenceActionCombo.SelectionChanged += (_, _) => UpdatePressDurationUi();
        UpdatePressDurationUi();
        UpdateSequenceModeUi();
        RefreshSequencePoints();
        RefreshCaptureGallery();
        RefreshVideos();
        UpdateMarkerSummary();
        RefreshPresets();
        RefreshMarkers();
        InitTimerUi();
        InitLongPressUi();
    }

    private void UpdatePreClickIntervalEnabled()
    {
        // 次数 ≥1 时，点完最后一次手动点击后需要短暂等待页面响应，再记录基准。
        var count = int.TryParse(PreClickCountBox.Text, out var n) ? n : 0;
        PreClickIntervalBox.IsEnabled = count >= 1;
    }

    private void UpdatePostTriggerEnabled()
    {
        if (PostTriggerCombo is null)
        {
            return;
        }

        // 下拉框始终可展开，避免用户误以为控件损坏；非“新变化”模式下引擎会忽略该设置。
        PostTriggerCombo.IsEnabled = true;
        PostClickCountBox.IsEnabled =
            RepeatCombo.SelectedIndex == 0 && PostTriggerCombo.SelectedIndex != 0;
    }

    private void UpdatePressDurationUi()
    {
        // 双击需要固定的按下/抬起与两次点击间隔，因此不使用自定义按下时间。
        PressDurationBox.IsEnabled = ActionCombo.SelectedIndex != 2;
        SequencePressDurationBox.IsEnabled = SequenceActionCombo.SelectedIndex != 2;
    }

    private void UpdateSequenceModeUi()
    {
        var regionMode = SequenceModeCombo.SelectedIndex == 1;
        SequenceThresholdLabel.Text = "变化像素比例 ≥ (%)：";
        SequenceThresholdBox.IsEnabled = regionMode;
        SequencePixelBox.IsEnabled = regionMode;
        SequenceDetectIntervalBox.IsEnabled = regionMode;
        SequenceCooldownBox.IsEnabled = regionMode;
    }

    private void SequenceModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
        {
            UpdateSequenceModeUi();
        }
    }

    private void RefreshSequencePoints()
    {
        SequencePointItems.Items.Clear();

        if (_sequencePoints.Count == 0)
        {
            SequencePointItems.Items.Add(new TextBlock
            {
                Text = "尚未添加点位。点击“添加点击点”后，按添加顺序执行。",
                Foreground = System.Windows.Media.Brushes.Gray,
                Margin = new Thickness(0, 2, 0, 2),
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        for (var i = 0; i < _sequencePoints.Count; i++)
        {
            var point = _sequencePoints[i];
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 6)
            };

            var label = new TextBlock
            {
                Text = $"{i + 1}. X={point.X}, Y={point.Y}",
                Width = 230,
                VerticalAlignment = VerticalAlignment.Center
            };

            var delete = new Button
            {
                Content = "删除",
                Width = 64,
                Height = 26,
                Tag = i
            };
            delete.Click += DeleteSequencePoint_Click;

            row.Children.Add(label);
            row.Children.Add(delete);
            SequencePointItems.Items.Add(row);
        }
    }

    private async void AddSequencePoint_Click(object sender, RoutedEventArgs e)
    {
        if (_sequenceEngine.IsRunning || _engine.IsRunning || _preparing)
        {
            MessageBox.Show("请先停止当前监测或连点，再添加点位。", "提示");
            return;
        }

        var point = await PickScreenPointAsync();
        if (point.HasValue)
        {
            _sequencePoints.Add(point.Value);
            RefreshSequencePoints();
            AppendSequenceLog($"已添加第 {_sequencePoints.Count} 个点位：{point.Value}");
        }
    }

    private void UseSelectedSequencePoint_Click(object sender, RoutedEventArgs e)
    {
        if (_sequenceEngine.IsRunning || _engine.IsRunning || _preparing)
        {
            MessageBox.Show("请先停止当前监测或连点，再添加点位。", "提示");
            return;
        }

        if (_clickPoint is null)
        {
            MessageBox.Show("请先在“变化自动点击”页选择点击位置。", "提示");
            return;
        }

        _sequencePoints.Add(_clickPoint.Value);
        RefreshSequencePoints();
        AppendSequenceLog($"已使用当前点击位置：{_clickPoint.Value}");
    }

    private void ClearSequencePoints_Click(object sender, RoutedEventArgs e)
    {
        if (_sequenceEngine.IsRunning)
        {
            MessageBox.Show("请先停止连点，再清空点位。", "提示");
            return;
        }

        _sequencePoints.Clear();
        RefreshSequencePoints();
    }

    private void DeleteSequencePoint_Click(object sender, RoutedEventArgs e)
    {
        if (_sequenceEngine.IsRunning)
        {
            return;
        }

        if (sender is Button button && button.Tag is int index && index >= 0 && index < _sequencePoints.Count)
        {
            _sequencePoints.RemoveAt(index);
            RefreshSequencePoints();
        }
    }

    private async Task<DrawingPoint?> PickScreenPointAsync()
    {
        Hide();
        await Task.Delay(160);

        try
        {
            var selector = new RegionSelectorWindow(true);
            if (selector.ShowDialog() == true && selector.SelectedPoint.HasValue)
            {
                return selector.SelectedPoint;
            }
        }
        finally
        {
            Show();
        }

        return null;
    }

    private void AppendSequenceLog(string message)
    {
        SequenceLogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}\n");
        SequenceLogBox.ScrollToEnd();
    }

    private async void StartSequence_Click(object sender, RoutedEventArgs e)
    {
        if (_sequenceEngine.IsRunning)
        {
            return;
        }

        if (_engine.IsRunning || _preparing)
        {
            MessageBox.Show("请先停止“变化自动点击”监测，再启动连点器。", "提示");
            return;
        }

        if (_sequencePoints.Count == 0)
        {
            MessageBox.Show("请至少添加一个点击点。", "缺少点位");
            return;
        }

        if (!int.TryParse(SequenceIntervalBox.Text, out var interval) || interval < 0)
        {
            MessageBox.Show("点击间隔必须是不小于 0 的整数毫秒。", "参数错误");
            return;
        }

        if (!int.TryParse(SequencePressDurationBox.Text, out var sequencePressDuration)
            || sequencePressDuration < 0 || sequencePressDuration > 10000)
        {
            MessageBox.Show("按下时间必须是 0 到 10000 毫秒之间的整数。", "参数错误");
            return;
        }

        if (!int.TryParse(SequenceDetectIntervalBox.Text, out var detectInterval) || detectInterval < 10)
        {
            MessageBox.Show("检测间隔不能小于 10 毫秒。", "参数错误");
            return;
        }

        if (!int.TryParse(SequenceCooldownBox.Text, out var cooldown) || cooldown < 0)
        {
            MessageBox.Show("触发冷却不能为负数。", "参数错误");
            return;
        }

        if (!double.TryParse(SequenceThresholdBox.Text, out var threshold) || threshold < 0)
        {
            MessageBox.Show("变化阈值必须是不小于 0 的数字。", "参数错误");
            return;
        }

        if (!int.TryParse(SequencePixelBox.Text, out var pixelThreshold) || pixelThreshold < 0 || pixelThreshold > 255)
        {
            MessageBox.Show("单像素差异阈值必须是 0 到 255 之间的整数。", "参数错误");
            return;
        }

        var regionMode = SequenceModeCombo.SelectedIndex == 1;
        var regions = _targets.Where(t => t.Enabled).ToList();
        if (regionMode && regions.Count == 0)
        {
            MessageBox.Show("区域变化模式需要先在“变化自动点击”页选择并启用至少一个监测区域。", "缺少监测区域");
            return;
        }

        var options = new SequenceOptions
        {
            Points = _sequencePoints.ToList(),
            Regions = regions,
            TriggerOnRegionChange = regionMode,
            IntervalMs = interval,
            DetectionIntervalMs = detectInterval,
            CooldownMs = cooldown,
            Mode = DetectionMode.ImageChange,
            Threshold = threshold,
            PixelThreshold = pixelThreshold,
            MouseAction = SequenceActionCombo.SelectedIndex switch
            {
                1 => MouseAction.RightClick,
                2 => MouseAction.DoubleClick,
                _ => MouseAction.LeftClick
            },
            PressDurationMs = sequencePressDuration
        };

        StartSequenceButton.IsEnabled = false;
        StartSequenceButton.Content = "连点中...";
        StopSequenceButton.IsEnabled = true;
        SequenceStatusText.Text = regionMode ? "等待区域变化" : "连点中";
        WindowState = WindowState.Minimized;
        await Task.Delay(220);

        HideMarkersForMonitoring();
        _sequenceEngine.Start(options);
    }

    private void StopSequence_Click(object sender, RoutedEventArgs e) => StopSequence();

    private void StopSequence()
    {
        if (!_sequenceEngine.IsRunning)
        {
            return;
        }

        _sequenceEngine.Stop();
        SequenceStatusText.Text = "正在停止...";
        AppendSequenceLog("正在停止连点器。");
    }

    private void OnSequenceStopped()
    {
        StartSequenceButton.IsEnabled = true;
        StartSequenceButton.Content = "开始连点";
        StopSequenceButton.IsEnabled = true;
        SequenceStatusText.Text = "已停止";
        AppendSequenceLog("连点器已停止。");
        RestoreMarkersAfterMonitoring();

        WindowState = WindowState.Normal;
        Show();
        Activate();
    }

    private void UpdateMarkerSummary()
    {
        var name = _markerDesign.Parts.Count == 0
            ? "尚未选择形状"
            : _markerDesign.Name;
        MarkerSummaryText.Text = $"{name}｜{_markerDesign.ColorHex}｜{_markerDesign.Size:0.##}px｜不透明度 {_markerDesign.Opacity:0.##}";
    }

    private void OpenMarkerDesigner_Click(object sender, RoutedEventArgs e)
    {
        if (_engine.IsRunning || _sequenceEngine.IsRunning || _preparing)
        {
            MessageBox.Show("请先停止自动点击或连点，再设计屏幕标志。", "提示");
            return;
        }

        var window = new MarkerDesignerWindow()
        {
            Owner = this
        };
        window.SavePresetRequested += (name, design) => SaveMarkerPreset(name, design);

        if (window.ShowDialog() == true)
        {
            _markerDesign = window.Result!.Clone();
            _markerSettings.Current = _markerDesign.Clone();
            SaveMarkerSettings();
            UpdateMarkerSummary();
            OpenMarkerActionPopup();
            Activate();
            FocusManager.SetFocusedElement(this, null);
        }
    }

    private void SaveCurrentMarker_Click(object sender, RoutedEventArgs e)
    {
        if (_markerDesign.Parts.Count == 0)
        {
            MessageBox.Show("请先打开标志设计器并添加至少一个形状。", "尚未设计标志");
            return;
        }

        var name = InputDialogWindow.Show(
            this,
            "保存我的标志",
            "标志名称：",
            string.IsNullOrWhiteSpace(_markerDesign.Name) ? "我的标志" : _markerDesign.Name);

        if (name is null)
        {
            return;
        }

        SaveMarkerPreset(name, _markerDesign);
    }

    private void SaveMarkerPreset(string name, MarkerDesign design, string? presetId = null)
    {
        name = name.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            MessageBox.Show("请输入标志名称。", "无法保存");
            return;
        }

        var existing = presetId is not null
            ? _markerSettings.Presets.FirstOrDefault(p => p.Id == presetId)
            : _markerSettings.Presets.FirstOrDefault(p =>
                string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            var overwrite = MessageBox.Show(
                $"已存在名为“{existing.Name}”的标志，是否覆盖？",
                "确认覆盖",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (overwrite != MessageBoxResult.Yes)
            {
                return;
            }

            existing.Name = name;
            existing.Design = design.Clone();
            existing.Design.Name = name;
            existing.CreatedAt = DateTime.Now;
        }
        else
        {
            var preset = new MarkerPreset
            {
                Name = name,
                Design = design.Clone()
            };
            preset.Design.Name = name;
            _markerSettings.Presets.Add(preset);
        }

        SaveMarkerSettings();
        RefreshPresets();
        MessageBox.Show($"已保存“{name}”。", "保存成功");
    }

    private void SaveMarkerSettings()
    {
        MarkerSettingsStore.Save(_markerSettings);
    }

    private void RefreshPresets()
    {
        MarkerPresetItems.Items.Clear();

        if (_markerSettings.Presets.Count == 0)
        {
            MarkerPresetItems.Items.Add(new TextBlock
            {
                Text = "还没有保存的标志。设计完成后点击“保存当前设计”，下次可直接添加。",
                Foreground = System.Windows.Media.Brushes.Gray,
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        for (var i = 0; i < _markerSettings.Presets.Count; i++)
        {
            var preset = _markerSettings.Presets[i];
            var row = new Grid
            {
                Margin = new Thickness(0, 0, 0, 6)
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var summary = new TextBlock
            {
                Text = $"{preset.Name}｜{preset.Design.Parts.Count} 个形状｜{preset.Design.ColorHex}",
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(summary, 0);
            row.Children.Add(summary);

            var add = new Button
            {
                Content = "添加",
                Width = 64,
                Height = 28,
                Margin = new Thickness(0, 0, 6, 0),
                Tag = preset.Id
            };
            add.Click += AddPreset_Click;
            Grid.SetColumn(add, 1);
            row.Children.Add(add);

            var edit = new Button
            {
                Content = "编辑",
                Width = 64,
                Height = 28,
                Margin = new Thickness(0, 0, 6, 0),
                Tag = preset.Id
            };
            edit.Click += EditPreset_Click;
            Grid.SetColumn(edit, 2);
            row.Children.Add(edit);

            var delete = new Button
            {
                Content = "删除",
                Width = 64,
                Height = 28,
                Tag = preset.Id
            };
            delete.Click += DeletePreset_Click;
            Grid.SetColumn(delete, 3);
            row.Children.Add(delete);

            MarkerPresetItems.Items.Add(row);
        }
    }

    private void AddPreset_Click(object sender, RoutedEventArgs e)
    {
        if (_engine.IsRunning || _sequenceEngine.IsRunning || _preparing)
        {
            MessageBox.Show("请先停止自动点击或连点，再添加屏幕标志。", "提示");
            return;
        }

        if (sender is not Button button || button.Tag is not string id)
        {
            return;
        }

        var preset = _markerSettings.Presets.FirstOrDefault(p => p.Id == id);
        if (preset is null)
        {
            return;
        }

        _markerDesign = preset.Design.Clone();
        _markerSettings.Current = _markerDesign.Clone();
        SaveMarkerSettings();
        UpdateMarkerSummary();
        OpenMarkerActionPopup();
    }

    private void EditPreset_Click(object sender, RoutedEventArgs e)
    {
        if (_engine.IsRunning || _sequenceEngine.IsRunning || _preparing)
        {
            MessageBox.Show("请先停止自动点击或连点，再编辑屏幕标志。", "提示");
            return;
        }

        if (sender is not Button button || button.Tag is not string id)
        {
            return;
        }

        var preset = _markerSettings.Presets.FirstOrDefault(p => p.Id == id);
        if (preset is null)
        {
            return;
        }

        var window = new MarkerDesignerWindow(preset.Design)
        {
            Owner = this
        };
        window.SavePresetRequested += (name, design) => SaveMarkerPreset(name, design, preset.Id);

        if (window.ShowDialog() == true)
        {
            var result = window.Result!.Clone();
            preset.Design = result;
            preset.Design.Name = preset.Name;
            _markerDesign = result.Clone();
            _markerSettings.Current = _markerDesign.Clone();
            SaveMarkerSettings();
            RefreshPresets();
            UpdateMarkerSummary();
        }
    }

    private void DeletePreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string id)
        {
            return;
        }

        var preset = _markerSettings.Presets.FirstOrDefault(p => p.Id == id);
        if (preset is null)
        {
            return;
        }

        var confirm = MessageBox.Show(
            $"确定删除保存的标志“{preset.Name}”吗？已添加到屏幕上的标志不会被删除。",
            "删除标志",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        _markerSettings.Presets.Remove(preset);
        SaveMarkerSettings();
        RefreshPresets();
    }

    private void RefreshMarkers()
    {
        MarkerItems.Items.Clear();

        if (_markers.Count == 0)
        {
            MarkerItems.Items.Add(new TextBlock
            {
                Text = "尚未添加标志。",
                Foreground = System.Windows.Media.Brushes.Gray,
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        for (var i = 0; i < _markers.Count; i++)
        {
            var marker = _markers[i];
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock
            {
                Text = $"{i + 1}. {marker.ShapeName} X={marker.Location.X}, Y={marker.Location.Y}",
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(label, 0);
            row.Children.Add(label);

            var move = new Button
            {
                Content = "移动位置",
                Width = 76,
                Height = 26,
                Margin = new Thickness(0, 0, 6, 0),
                Tag = i
            };
            move.Click += MoveMarker_Click;
            Grid.SetColumn(move, 1);
            row.Children.Add(move);

            var delete = new Button
            {
                Content = "删除",
                Width = 64,
                Height = 26,
                Tag = i
            };
            delete.Click += DeleteMarker_Click;
            Grid.SetColumn(delete, 2);
            row.Children.Add(delete);

            MarkerItems.Items.Add(row);
        }
    }

    private MarkerOverlayWindow EnsureMarkerOverlay()
    {
        if (_markerOverlay is null)
        {
            _markerOverlay = new MarkerOverlayWindow();
            _markerOverlay.RenderMarkers(_markers);
        }

        return _markerOverlay;
    }

    private ScreenMarker? CreateMarkerFromDesign(DrawingPoint location, MarkerDesign? design = null)
    {
        var source = design ?? _markerDesign;
        if (source.Parts.Count == 0)
        {
            MessageBox.Show("请先打开标志设计器并添加至少一个形状。", "尚未设计标志");
            return null;
        }

        return new ScreenMarker
        {
            Location = location,
            Shape = MarkerShape.Custom,
            ColorHex = source.ColorHex,
            Size = source.Size,
            Opacity = source.Opacity,
            Thickness = source.Thickness,
            Text = source.Text,
            Parts = source.Clone().Parts
        };
    }

    private void AddMarker(ScreenMarker marker)
    {
        _markers.Add(marker);
        RefreshMarkers();
        MarkerItems.BringIntoView();

        var overlay = EnsureMarkerOverlay();
        overlay.RenderMarkers(_markers);
        _markerOverlayVisible = true;
        overlay.ShowOverlay();
    }

    private bool CanEditMarkers()
    {
        if (_engine.IsRunning || _sequenceEngine.IsRunning || _preparing)
        {
            MessageBox.Show("请先停止自动点击或连点，再添加或移动屏幕标志。", "提示");
            return false;
        }

        return true;
    }

    private void OpenMarkerActionPopup(int? markerIndex = null)
    {
        CloseMarkerActionPopup();
        _markerActionPopup = new MarkerActionWindow(
            markerIndex,
            _hideMarkersDuringMonitor,
            PickPointForMarker,
            CenterForMarker,
            ToggleMarkerOverlay,
            ClearMarkers,
            value => _hideMarkersDuringMonitor = value,
            CloseMarkerActionPopup)
        {
            Owner = this
        };
        _markerActionPopup.UpdateToggleButton(_markerOverlayVisible);
        _markerActionPopup.Show();
    }

    private void CloseMarkerActionPopup()
    {
        if (_markerActionPopup is null)
        {
            return;
        }

        try
        {
            _markerActionPopup.Close();
        }
        catch
        {
            // 弹窗可能已被关闭。
        }

        _markerActionPopup = null;
    }

    private async void PickPointForMarker(int? markerIndex)
    {
        if (!CanEditMarkers())
        {
            return;
        }

        CloseMarkerActionPopup();
        var point = await PickScreenPointAsync();
        if (!point.HasValue)
        {
            return;
        }

        if (markerIndex is int index && index >= 0 && index < _markers.Count)
        {
            _markers[index].Location = point.Value;
            RefreshMarkers();
            var overlay = EnsureMarkerOverlay();
            overlay.RenderMarkers(_markers);
            _markerOverlayVisible = true;
            overlay.ShowOverlay();
            return;
        }

        var marker = CreateMarkerFromDesign(point.Value);
        if (marker is not null)
        {
            AddMarker(marker);
        }
    }

    private void CenterForMarker(int? markerIndex)
    {
        if (!CanEditMarkers())
        {
            return;
        }

        CloseMarkerActionPopup();
        var bounds = ScreenCapture.PrimaryPhysicalBounds();
        var center = new DrawingPoint(
            bounds.Left + bounds.Width / 2,
            bounds.Top + bounds.Height / 2);

        if (markerIndex is int index && index >= 0 && index < _markers.Count)
        {
            _markers[index].Location = center;
            RefreshMarkers();
            var overlay = EnsureMarkerOverlay();
            overlay.RenderMarkers(_markers);
            _markerOverlayVisible = true;
            overlay.ShowOverlay();
            return;
        }

        var marker = CreateMarkerFromDesign(center);
        if (marker is not null)
        {
            AddMarker(marker);
        }
    }

    private void ToggleMarkerOverlay()
    {
        var overlay = EnsureMarkerOverlay();
        _markerOverlayVisible = !_markerOverlayVisible;

        if (_markerOverlayVisible)
        {
            overlay.RenderMarkers(_markers);
            overlay.ShowOverlay();
        }
        else
        {
            overlay.HideOverlay();
        }

        _markerActionPopup?.UpdateToggleButton(_markerOverlayVisible);
    }

    private void ClearMarkers()
    {
        _markers.Clear();
        RefreshMarkers();

        if (_markerOverlay is not null)
        {
            _markerOverlay.RenderMarkers(_markers);
        }
    }

    private void MoveMarker_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is int index && index >= 0 && index < _markers.Count)
        {
            OpenMarkerActionPopup(index);
        }
    }

    private void DeleteMarker_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is int index && index >= 0 && index < _markers.Count)
        {
            _markers.RemoveAt(index);
            RefreshMarkers();

            if (_markerOverlay is not null)
            {
                _markerOverlay.RenderMarkers(_markers);
            }
        }
    }

    private void HideMarkersForMonitoring()
    {
        if (!_hideMarkersDuringMonitor || !_markerOverlayVisible || _markerOverlay is null)
        {
            return;
        }

        _markerOverlay.HideForMonitoring();
    }

    private void RestoreMarkersAfterMonitoring()
    {
        if (_markerOverlay is null)
        {
            return;
        }

        _markerOverlay.RestoreAfterMonitoring();
        if (_markerOverlay.IsVisible)
        {
            _markerOverlayVisible = true;
            _markerActionPopup?.UpdateToggleButton(_markerOverlayVisible);
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        BuildHotkeyDefinitions();
        TryRegisterHotkeys();

        if (!_emergencyHotkeyReady)
        {
            AppendLog("紧急停止快捷键 Ctrl+Alt+Q 注册失败，可能被其他程序占用；开始监测前会再次检查。");
        }

        // 万一启动时快捷键被别的程序占用，等它释放后（窗口被点开或定时重试）自动补注册。
        StartHotkeyRetryTimer();
        Activated += (_, _) => RetryRegisterHotkeysIfNeeded();
    }

    private void StartHotkeyRetryTimer()
    {
        if (_hotkeyRetryTimer != null)
        {
            return;
        }

        _hotkeyRetryTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(4)
        };
        _hotkeyRetryTimer.Tick += (_, _) => RetryRegisterHotkeysIfNeeded();
        _hotkeyRetryTimer.Start();
    }

    private void RetryRegisterHotkeysIfNeeded()
    {
        if (_allHotkeysOk || _isClosing)
        {
            return;
        }

        TryRegisterHotkeys(quiet: true);
        if (_allHotkeysOk)
        {
            AppendLog("全局快捷键已恢复注册。");
        }
    }

    private void BuildHotkeyDefinitions()
    {
        _hotkeyDefs.Clear();
        _hotkeyDefs.Add((true, true, Key.S, () => Dispatcher.Invoke(CaptureRegionAsync)));
        _hotkeyDefs.Add((true, true, Key.F, () => Dispatcher.Invoke(CaptureFullAsync)));
        _hotkeyDefs.Add((true, true, Key.M, () => Dispatcher.Invoke(ToggleMonitor)));
        _hotkeyDefs.Add((true, true, Key.Q, () => Dispatcher.Invoke(StopMonitor)));
        _hotkeyDefs.Add((true, true, Key.R, () => Dispatcher.Invoke(() => StopVideo_Click(this, new RoutedEventArgs()))));
    }

    /// <summary>（重新）注册全部全局快捷键；返回紧急停止键 Ctrl+Alt+Q 是否成功。</summary>
    private bool TryRegisterHotkeys(bool quiet = false)
    {
        try
        {
            _hotkey?.Dispose();
            _hotkey = new GlobalHotkey(this);

            var allOk = true;
            var emergencyOk = false;
            foreach (var def in _hotkeyDefs)
            {
                var ok = _hotkey.Register(def.Ctrl, def.Alt, def.Key, def.Action);
                if (!ok)
                {
                    allOk = false;
                    if (!quiet)
                    {
                        AppendLog($"快捷键 Ctrl+Alt+{def.Key} 注册失败，可能被其他程序占用。");
                        AppLog.Write($"快捷键 Ctrl+Alt+{def.Key} 注册失败，可能被其他程序占用。");
                    }
                }

                if (def.Key == Key.Q)
                {
                    emergencyOk = ok;
                }
            }

            _emergencyHotkeyReady = emergencyOk;
            _allHotkeysOk = allOk;
            if (allOk && !quiet)
            {
                AppendLog("全局快捷键已注册。");
            }

            return emergencyOk;
        }
        catch (Exception ex)
        {
            _emergencyHotkeyReady = false;
            _allHotkeysOk = false;
            if (!quiet)
            {
                AppendLog($"全局快捷键注册失败：{ex.Message}");
            }

            return false;
        }
    }

    /// <summary>开始监测前确保紧急停止键可用；若之前被占用，尝试重新注册一次。</summary>
    private bool EnsureEmergencyHotkeyReady()
    {
        if (_emergencyHotkeyReady)
        {
            return true;
        }

        return TryRegisterHotkeys();
    }

    private void AddCapturedImage(Bitmap source, Rectangle? bounds)
    {
        var clone = (Bitmap)source.Clone();
        var id = Guid.NewGuid();
        var fileName = CaptureGalleryStore.SaveImage(clone, id);
        var item = new CapturedImage
        {
            Id = id,
            Bitmap = clone,
            Bounds = bounds,
            FileName = fileName,
            Thumbnail = ImageConverter.ToBitmapSource(clone)
        };
        _capturedImages.Add(item);
        CaptureGalleryStore.SaveMetadata(_capturedImages);
        RefreshCaptureGallery();
    }

    private int _openResultWindows;

    /// <summary>
    /// 记录结果小窗；restoreMainOnClose 为 true 时，全部结果小窗都关闭后把主界面重新显示出来。
    /// 截图结果小窗（选框/全屏/快捷键）传 false：选完选项或关闭后主界面保持最小化，不再自动弹出。
    /// </summary>
    private void TrackResultWindow(Window window, bool restoreMainOnClose = true)
    {
        _openResultWindows++;
        window.Closed += (_, _) =>
        {
            _openResultWindows = Math.Max(0, _openResultWindows - 1);
            if (restoreMainOnClose && _openResultWindows == 0 && !_isClosing)
            {
                RestoreMainWindowFromResult();
            }
        };
    }

    private void ShowCaptureResult(Bitmap bitmap, Rectangle? bounds)
    {
        var window = new CaptureResultWindow(bitmap, bounds, AddCapturedImage);
        TrackResultWindow(window, restoreMainOnClose: false);
        window.Show();
    }

    private void RefreshCaptureGallery()
    {
        CapturedItems.Items.Clear();
        foreach (var item in _capturedImages)
        {
            CapturedItems.Items.Add(item);
        }

        UpdateCaptureGalleryCount();
    }

    private void UpdateCaptureGalleryCount()
    {
        var selected = _capturedImages.Count(i => i.IsSelected);
        CaptureCountText.Text = $"共 {_capturedImages.Count} 张，已选 {selected} 张";
    }

    private void RefreshVideos()
    {
        VideoItems.Items.Clear();
        foreach (var item in _capturedVideos)
        {
            VideoItems.Items.Add(item);
        }

        UpdateVideoRecordingUi();
        StartLoadingVideoThumbnails();
    }

    private static readonly HashSet<string> VideoThumbnailAttempted = new();

    /// <summary>后台读取每个视频第 1 秒处的画面作为列表缩略图（结果已缓存，读取失败时保留 MP4 占位）。</summary>
    private void StartLoadingVideoThumbnails()
    {
        foreach (var item in _capturedVideos.ToList())
        {
            if (item.Thumbnail is not null)
            {
                continue;
            }

            lock (VideoThumbnailAttempted)
            {
                if (!VideoThumbnailAttempted.Add(item.FileName))
                {
                    continue;
                }
            }

            var target = item;
            var path = VideoGalleryStore.GetPath(item.FileName);
            _ = Task.Run(() =>
            {
                var bmp = VideoEditor.GetThumbnailFrame(path);
                if (bmp is null)
                {
                    return;
                }

                try
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            target.Thumbnail = bmp;
                        }
                        catch
                        {
                            // 界面已关闭等情况忽略。
                        }
                    }));
                }
                catch
                {
                    // 应用退出中忽略。
                }
            });
        }
    }

    private List<CapturedVideo> GetSelectedVideos() =>
        _capturedVideos.Where(i => i.IsSelected).ToList();

    private void UpdateVideoRecordingUi()
    {
        var recording = _videoRecorder.IsRecording;
        var busy = _videoRecorder.IsActive;
        StopVideoButton.IsEnabled = recording;
        RecordRegionVideoButton.IsEnabled = !busy;
        RecordFullVideoButton.IsEnabled = !busy;

        var allSelected = _capturedVideos.Count > 0 && _capturedVideos.All(v => v.IsSelected);
        SelectAllVideosButton.Content = allSelected ? "取消全选" : "全选";
        SelectAllVideosButton.IsEnabled = _capturedVideos.Count > 0;
        EditVideoButton.IsEnabled = _capturedVideos.Count > 0;

        VideoStatusText.Text = recording
            ? "正在录制，点击“停止录制”生成 MP4。"
            : busy
                ? "正在生成 MP4 文件，请稍候…"
                : _capturedVideos.Count == 0
                    ? "暂无视频。"
                    : $"共 {_capturedVideos.Count} 个 MP4 视频。";
    }

    private bool CanStartVideoRecording()
    {
        if (_videoRecorder.IsActive)
        {
            MessageBox.Show("已有视频正在录制或正在生成文件，请稍候。", "提示");
            return false;
        }

        if (_engine.IsRunning || _sequenceEngine.IsRunning || _preparing)
        {
            MessageBox.Show("请先停止自动点击或连点，再录制视频。", "提示");
            return false;
        }

        return true;
    }

    private async void RecordRegionVideo_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartVideoRecording())
        {
            return;
        }

        MinimizeMainWindowForSelector();
        await Task.Delay(220);
        AppLog.Write("进入视频区域选择。");

        Rectangle? bounds = null;
        Bitmap? snapshot = null;
        try
        {
            snapshot = ScreenCapture.Capture(ScreenCapture.PrimaryPhysicalBounds());
            var selector = new RegionSelectorWindow(false, snapshot)
            {
                Owner = null,
                Topmost = true,
                ShowActivated = true,
                WindowState = WindowState.Normal
            };
            if (selector.ShowDialog() == true && selector.SelectedRectangle.HasValue)
            {
                bounds = selector.SelectedRectangle.Value;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "选择录制区域失败");
            RestoreMainWindowAfterRecording();
        }
        finally
        {
            snapshot?.Dispose();
        }

        AppLog.Write($"视频区域选择结束：{(bounds.HasValue ? bounds.ToString() : "已取消")}");
        if (bounds.HasValue)
        {
            HideMainWindowForRecording();
            StartVideoRecording(bounds, true);
        }
        else
        {
            RestoreMainWindowAfterRecording();
        }
    }

    private void MinimizeMainWindowForSelector()
    {
        _minimizedForVideoRecording = true;
        WindowState = WindowState.Minimized;
        Hide();
    }

    private void HideMainWindowForRecording()
    {
        _minimizedForVideoRecording = true;
        WindowState = WindowState.Minimized;
        Hide();
    }

    private void RestoreMainWindowAfterRecording()
    {
        if (!_minimizedForVideoRecording && WindowState != WindowState.Minimized && IsVisible)
        {
            return;
        }

        WindowState = WindowState.Normal;
        Show();
        Activate();
        _minimizedForVideoRecording = false;
    }

    /// <summary>显示结果小窗时，主界面只保留任务栏图标，不占屏幕。</summary>
    private void MinimizeMainWindowForResult()
    {
        _minimizedForVideoRecording = false;
        WindowState = WindowState.Minimized;
        if (!IsVisible)
        {
            Show();
        }
    }

    /// <summary>取消或失败时把主界面恢复到正常可见状态。</summary>
    private void RestoreMainWindowFromResult()
    {
        if (!IsVisible)
        {
            Show();
        }

        WindowState = WindowState.Normal;
        Activate();
        _minimizedForVideoRecording = false;
    }

    private void RecordFullVideo_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartVideoRecording())
        {
            return;
        }

        HideMainWindowForRecording();
        StartVideoRecording(null, true);
    }

    private void StartVideoRecording(Rectangle? region, bool keepMinimized)
    {
        try
        {
            CloseRecordingFrame();
            // 先显示“录制中”胶囊并拿到窗口句柄：录制器启动时会把这个窗口排除出录制画面（必须在创建录制器之前设置），
            // 所以哪怕胶囊被拖进了框选区域里，也不会被录进视频。
            var excludeHwnd = ShowRecordingStopWindow();
            _videoRecorder.Start(region, excludeHwnd);
            _minimizedForVideoRecording = keepMinimized;
            if (_videoRecorder.CurrentRegion.HasValue)
            {
                ShowRecordingFrame(_videoRecorder.CurrentRegion.Value);
            }

            UpdateVideoRecordingUi();
        }
        catch (Exception ex)
        {
            AppLog.WriteException("视频录制启动失败", ex);
            CloseRecordingFrame();
            CloseRecordingStopWindow();
            MessageBox.Show($"视频录制启动失败：{ex.Message}", "录制失败");
            RestoreMainWindowAfterRecording();
            UpdateVideoRecordingUi();
        }
    }

    private void StopVideo_Click(object sender, RoutedEventArgs e)
    {
        CloseRecordingFrame();
        _videoRecorder.Stop();
        // 点“结束”或按 Ctrl+Alt+R 后胶囊立即收起，不用等 MP4 收尾完成。
        _recordingStopWindow?.Close();
        UpdateVideoRecordingUi();
    }

    /// <summary>显示“录制中”胶囊窗口，返回它的窗口句柄（供录制器在启动前把胶囊排除出画面）。</summary>
    private IntPtr ShowRecordingStopWindow()
    {
        CloseRecordingStopWindow();
        _recordingStopWindow = new RecordingStopWindow(_videoRecorder, () => Dispatcher.BeginInvoke(new Action(() => StopVideo_Click(this, new RoutedEventArgs()))));
        _recordingStopWindow.Closed += (sender, _) =>
        {
            if (ReferenceEquals(_recordingStopWindow, sender))
            {
                _recordingStopWindow = null;
            }
        };
        _recordingStopWindow.Show();
        return new System.Windows.Interop.WindowInteropHelper(_recordingStopWindow).Handle;
    }

    private void CloseRecordingStopWindow()
    {
        CloseRecordingFrame();
        _recordingStopWindow?.Close();
        _recordingStopWindow = null;
    }

    /// <summary>在屏幕上显示区域录屏的蓝色取景框（框体画在录制区域外侧，不会进入视频；鼠标穿透）。</summary>
    private void ShowRecordingFrame(Rectangle regionPhysical)
    {
        CloseRecordingFrame();
        try
        {
            var frame = new RegionRecordingFrameWindow(regionPhysical)
            {
                Owner = null,
                ShowActivated = false
            };
            frame.Closed += (sender, _) =>
            {
                if (ReferenceEquals(_recordingFrameWindow, sender))
                {
                    _recordingFrameWindow = null;
                }
            };
            _recordingFrameWindow = frame;
            frame.Show();
        }
        catch (Exception ex)
        {
            AppLog.WriteException("显示录屏取景框失败", ex);
            CloseRecordingFrame();
        }
    }

    /// <summary>关闭屏幕上的区域录屏蓝色取景框（停止录制、录制完成/失败、退出软件时都会调用）。</summary>
    private void CloseRecordingFrame()
    {
        var frame = _recordingFrameWindow;
        _recordingFrameWindow = null;
        if (frame is null)
        {
            return;
        }

        try
        {
            frame.Close();
        }
        catch
        {
            // 退出/收尾时忽略关闭异常。
        }
    }

    private void OnVideoRecordingCompleted(string path, long fileSizeBytes, double durationSeconds, Rectangle? bounds)
    {
        // 录制回调可能来自后台线程：用 BeginInvoke 异步切回界面线程，绝不让回调线程等待界面线程。
        Dispatcher.BeginInvoke(new Action(() =>
        {
            CloseRecordingStopWindow();
            var video = new CapturedVideo
            {
                FileName = Path.GetFileName(path),
                FileSizeBytes = fileSizeBytes,
                DurationSeconds = durationSeconds,
                Bounds = bounds,
                CreatedAt = DateTime.Now
            };

            _capturedVideos.Add(video);
            VideoGalleryStore.SaveMetadata(_capturedVideos);
            RefreshVideos();
            // 只显示视频结果小窗，主界面保持最小化，不占屏幕。
            MinimizeMainWindowForResult();
            ShowVideoResult(video);
        }));
    }

    private void OnVideoRecordingFailed(string error)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            CloseRecordingStopWindow();
            MessageBox.Show($"视频录制失败：{error}", "录制失败");
            RestoreMainWindowAfterRecording();
            RefreshVideos();
        }));
    }

    private void ShowVideoResult(CapturedVideo video)
    {
        var window = new VideoResultWindow(video, SaveVideoAs, DeleteVideo);
        TrackResultWindow(window);
        window.Show();
    }

    private void VideoSelection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox check && check.DataContext is CapturedVideo item)
        {
            item.IsSelected = check.IsChecked == true;
            UpdateVideoRecordingUi();
        }
    }

    private void SelectAllVideos_Click(object sender, RoutedEventArgs e)
    {
        if (_capturedVideos.Count == 0)
        {
            return;
        }

        // 已全部选中时再点一次 = 取消全选
        var selectAll = !_capturedVideos.All(v => v.IsSelected);
        foreach (var item in _capturedVideos)
        {
            item.IsSelected = selectAll;
        }

        RefreshVideos();
    }

    private void EditVideo_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedVideos();
        if (selected.Count == 0)
        {
            MessageBox.Show("请先在下方勾选 1 个要剪辑的视频，再点“剪辑”。", "提示");
            return;
        }

        if (selected.Count > 1)
        {
            MessageBox.Show("一次只能剪辑 1 个视频，请只勾选 1 个。", "提示");
            return;
        }

        var source = selected[0];
        var sourcePath = VideoGalleryStore.GetPath(source.FileName);
        if (!File.Exists(sourcePath))
        {
            MessageBox.Show("找不到该视频文件（可能已被删除）。", "提示");
            return;
        }

        var editor = new VideoEditorWindow(source, sourcePath) { Owner = this };
        if (editor.ShowDialog() == true && editor.ResultVideos.Count > 0)
        {
            foreach (var newVideo in editor.ResultVideos)
            {
                _capturedVideos.Add(newVideo);
            }

            VideoGalleryStore.SaveMetadata(_capturedVideos);
            RefreshVideos();
            VideoStatusText.Text = editor.ResultVideos.Count > 1
                ? "剪辑完成，已生成 2 个新视频（原视频保留）。"
                : "剪辑完成，已生成新视频（原视频保留）。";
        }
    }

    private void OpenSelectedVideo_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedVideos();
        if (selected.Count == 0)
        {
            MessageBox.Show("请先勾选要打开的视频。", "提示");
            return;
        }

        foreach (var video in selected)
        {
            var path = VideoGalleryStore.GetPath(video.FileName);
            if (!OpenWithStore.Open(path, "video", out var error))
            {
                MessageBox.Show(error, "无法打开视频");
                break;
            }
        }
    }

    private void OpenWithVideo_Click(object sender, RoutedEventArgs e)
    {
        ChooseOpenWith("video", "视频");
    }

    private void ChooseOpenWith(string kind, string label)
    {
        var (_, current) = OpenWithStore.Get(kind);
        var currentText = string.IsNullOrWhiteSpace(current) ? "系统默认程序" : current!;
        var dialog = new OpenWithDialog(kind, currentText) { Owner = this };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        OpenWithStore.Set(kind, dialog.SelectedPath, dialog.SelectedName);
        if (dialog.SelectedPath is null)
        {
            MessageBox.Show($"已改回：打开{label}时使用系统默认程序。", "打开方式");
        }
        else
        {
            MessageBox.Show($"已设置：以后打开{label}时使用「{dialog.SelectedName}」。\n随时可以再点「打开方式」更改。", "打开方式");
        }
    }

    private void SaveSelectedVideo_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedVideos();
        if (selected.Count == 0)
        {
            MessageBox.Show("请先勾选要另存的视频。", "提示");
            return;
        }

        var first = selected[0];
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "另存所选视频（其余视频会保存到同一文件夹）",
            FileName = $"视频_{first.CreatedAt:yyyyMMdd_HHmmss}.mp4",
            Filter = "MP4 视频|*.mp4"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var folder = Path.GetDirectoryName(dialog.FileName);
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        Directory.CreateDirectory(folder);
        for (var i = 0; i < selected.Count; i++)
        {
            var video = selected[i];
            var sourcePath = VideoGalleryStore.GetPath(video.FileName);
            var targetName = i == 0
                ? Path.GetFileName(dialog.FileName)
                : $"视频_{video.CreatedAt:yyyyMMdd_HHmmss}_{i + 1}.mp4";
            File.Copy(sourcePath, Path.Combine(folder, targetName), true);
        }

        MessageBox.Show($"已保存 {selected.Count} 个视频到：\n{folder}", "保存成功");
    }

    private void SaveVideoAs(CapturedVideo video)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "另存视频",
            FileName = $"视频_{video.CreatedAt:yyyyMMdd_HHmmss}.mp4",
            Filter = "MP4 视频|*.mp4"
        };

        if (dialog.ShowDialog() == true)
        {
            File.Copy(VideoGalleryStore.GetPath(video.FileName), dialog.FileName, true);
        }
    }

    private void DeleteSelectedVideo_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedVideos();
        if (selected.Count == 0)
        {
            MessageBox.Show("请先勾选要删除的视频。", "提示");
            return;
        }

        var confirm = MessageBox.Show($"确定删除勾选的 {selected.Count} 个视频吗？收藏夹内的 MP4 文件会一并删除。", "删除视频", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        foreach (var video in selected)
        {
            _capturedVideos.Remove(video);
            VideoGalleryStore.DeleteFile(video.FileName);
        }

        VideoGalleryStore.SaveMetadata(_capturedVideos);
        RefreshVideos();
    }

    private void DeleteVideo(CapturedVideo video)
    {
        _capturedVideos.Remove(video);
        VideoGalleryStore.DeleteFile(video.FileName);
        VideoGalleryStore.SaveMetadata(_capturedVideos);
        RefreshVideos();
    }

    private List<CapturedImage> GetSelectedCaptured() =>
        _capturedImages.Where(i => i.IsSelected).ToList();

    private void OpenSelectedCapture_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedCaptured();
        if (selected.Count == 0)
        {
            MessageBox.Show("请先勾选要打开的截图。", "提示");
            return;
        }

        foreach (var image in selected)
        {
            if (string.IsNullOrWhiteSpace(image.FileName))
            {
                continue;
            }

            var path = CaptureGalleryStore.GetPath(image.FileName);
            if (!OpenWithStore.Open(path, "image", out var error))
            {
                MessageBox.Show(error, "无法打开图片");
                break;
            }
        }
    }

    private void OpenWithCapture_Click(object sender, RoutedEventArgs e)
    {
        ChooseOpenWith("image", "图片");
    }

    private static string GetClipboardTempDir() =>
        Path.Combine(Path.GetTempPath(), "ScreenshotClickerClipboard");

    private static void ClearClipboardTempDir()
    {
        var dir = GetClipboardTempDir();
        if (Directory.Exists(dir))
        {
            try
            {
                Directory.Delete(dir, true);
            }
            catch
            {
                // 被占用的临时文件留到下次清理。
            }
        }
    }

    private void CaptureSelection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox check && check.DataContext is CapturedImage item)
        {
            item.IsSelected = check.IsChecked == true;
            UpdateCaptureGalleryCount();
        }
    }

    private void SelectAllCapture_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _capturedImages)
        {
            item.IsSelected = true;
        }
        RefreshCaptureGallery();
    }

    private void ClearCaptureSelection_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _capturedImages)
        {
            item.IsSelected = false;
        }
        RefreshCaptureGallery();
    }

    private void CopySelectedCapture_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedCaptured();
        if (selected.Count == 0)
        {
            MessageBox.Show("请先勾选要复制的截图。", "提示");
            return;
        }

        if (selected.Count == 1)
        {
            Clipboard.SetImage(selected[0].Thumbnail!);
            return;
        }

        var tempDir = GetClipboardTempDir();
        Directory.CreateDirectory(tempDir);
        foreach (var oldFile in Directory.GetFiles(tempDir))
        {
            try
            {
                File.Delete(oldFile);
            }
            catch
            {
                // 旧临时文件被占用时保留，不影响本次复制。
            }
        }

        var files = new System.Collections.Specialized.StringCollection();
        for (var i = 0; i < selected.Count; i++)
        {
            var item = selected[i];
            var fileName = $"截图_{item.CreatedAt:yyyyMMdd_HHmmss}_{i + 1}.png";
            var path = Path.Combine(tempDir, fileName);
            item.Bitmap.Save(path, ImageFormat.Png);
            files.Add(path);
        }

        var data = new DataObject();
        data.SetData(DataFormats.Bitmap, selected[0].Thumbnail!);
        data.SetFileDropList(files);
        Clipboard.SetDataObject(data, true);
    }

    private void SaveSelectedCapture_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedCaptured();
        if (selected.Count == 0)
        {
            MessageBox.Show("请先勾选要保存的截图。", "提示");
            return;
        }

        var first = selected[0];
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "保存所选截图（其余图片会保存到同一文件夹）",
            FileName = $"截图_{first.CreatedAt:yyyyMMdd_HHmmss}.png",
            Filter = "PNG 图片|*.png"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var folder = Path.GetDirectoryName(dialog.FileName);
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }
        Directory.CreateDirectory(folder);

        for (var i = 0; i < selected.Count; i++)
        {
            var item = selected[i];
            var fileName = i == 0
                ? Path.GetFileName(dialog.FileName)
                : $"截图_{item.CreatedAt:yyyyMMdd_HHmmss}_{i + 1}.png";
            item.Bitmap.Save(Path.Combine(folder, fileName), ImageFormat.Png);
        }

        MessageBox.Show($"已保存 {selected.Count} 张截图到：\n{folder}", "保存成功");
    }

    private void FloatSelectedCapture_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedCaptured();
        if (selected.Count == 0)
        {
            MessageBox.Show("请先勾选要悬浮的截图。", "提示");
            return;
        }

        foreach (var item in selected)
        {
            var bitmap = (Bitmap)item.Bitmap.Clone();
            var floating = new FloatingImageWindow(bitmap, item.Bounds);
            floating.Show();
        }
    }

    private void DeleteSelectedCapture_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetSelectedCaptured();
        if (selected.Count == 0)
        {
            MessageBox.Show("请先勾选要删除的截图。", "提示");
            return;
        }

        var confirm = MessageBox.Show($"确定删除勾选的 {selected.Count} 张截图吗？收藏夹内的图片文件会一并删除。", "删除截图", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        foreach (var item in selected)
        {
            _capturedImages.Remove(item);
            CaptureGalleryStore.DeleteFile(item.FileName);
            item.Bitmap.Dispose();
        }

        CaptureGalleryStore.SaveMetadata(_capturedImages);
        RefreshCaptureGallery();
    }

    private async void CaptureRegion_Click(object sender, RoutedEventArgs e) => await CaptureRegionAsync();

    private async void CaptureFull_Click(object sender, RoutedEventArgs e) => await CaptureFullAsync();

    private async Task CaptureRegionAsync()
    {
        if (_engine.IsRunning)
        {
            MessageBox.Show("监测正在运行，请先停止后再截图。", "提示");
            return;
        }

        // 先把软件自身最小化并隐藏，等窗口彻底从屏幕上消失再抓屏，
        // 这样冻结快照里不会带上本软件的窗口，也不用用户手动先最小化。
        MinimizeMainWindowForSelector();
        await Task.Delay(220);

        Bitmap? snapshot = null;
        Bitmap? captured = null;
        Rectangle? bounds = null;
        try
        {
            snapshot = ScreenCapture.Capture(ScreenCapture.PrimaryPhysicalBounds());
            var selector = new RegionSelectorWindow(false, snapshot);
            var result = selector.ShowDialog();

            if (result == true && selector.SelectedRectangle.HasValue)
            {
                bounds = selector.SelectedRectangle.Value;
                captured = selector.CropSnapshot();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "截图失败");
        }
        finally
        {
            snapshot?.Dispose();
        }

        if (captured != null && bounds.HasValue)
        {
            // 只显示结果小窗，主界面保持最小化不占屏幕；选完选项或关闭小窗后也不自动弹回主界面。
            MinimizeMainWindowForResult();
            ShowCaptureResult(captured, bounds);
        }
        else
        {
            RestoreMainWindowFromResult();
        }
    }

    private async Task CaptureFullAsync()
    {
        if (_engine.IsRunning)
        {
            MessageBox.Show("监测正在运行，请先停止后再截图。", "提示");
            return;
        }

        MinimizeMainWindowForSelector();
        await Task.Delay(220);

        try
        {
            var bounds = ScreenCapture.PrimaryPhysicalBounds();
            var bitmap = ScreenCapture.Capture(bounds);
            MinimizeMainWindowForResult();
            ShowCaptureResult(bitmap, bounds);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "截图失败");
            RestoreMainWindowFromResult();
        }
    }

    private async void SelectRegion_Click(object sender, RoutedEventArgs e) => await SelectMonitorRegionAsync();

    private async Task SelectMonitorRegionAsync()
    {
        if (_engine.IsRunning)
        {
            MessageBox.Show("请先停止监测，再重新选择区域。", "提示");
            return;
        }

        Hide();
        await Task.Delay(160);

        try
        {
            var selector = new RegionSelectorWindow(false);
            if (selector.ShowDialog() == true && selector.SelectedRectangle.HasValue)
            {
                var r = selector.SelectedRectangle.Value;

                // 主窗口仍处于隐藏状态，先截取该区域作为缩略图，避免把本窗口截进去。
                Bitmap? thumbnail = null;
                try
                {
                    thumbnail = ScreenCapture.Capture(r);
                }
                catch (Exception ex)
                {
                    AppendLog($"区域缩略图截取失败：{ex.Message}");
                }

                var index = _targets.Count + 1;
                _targets.Add(new MonitorTarget
                {
                    Region = r,
                    Thumbnail = thumbnail,
                    Enabled = true,
                    Label = $"区域 {index}（{r.Width}×{r.Height}）"
                });

                RegionText.Text = $"已选择 {_targets.Count} 个监测区域";
                RefreshRegionList();
                AppendLog($"已添加监测区域 {index}：{r}");
            }
        }
        finally
        {
            Show();
        }
    }

    /// <summary>根据 _targets 生成缩略图卡片；只有一个区域时不显示勾选框。</summary>
    private void RefreshRegionList()
    {
        RegionItems.Items.Clear();
        var multiple = _targets.Count > 1;

        foreach (var target in _targets)
        {
            var card = new Border
            {
                Width = 176,
                Margin = new Thickness(0, 0, 10, 10),
                Padding = new Thickness(6),
                Background = new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#F4F6FA")),
                BorderBrush = new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#C9D2E0")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6)
            };

            var stack = new StackPanel();

            var image = new WpfImage
            {
                Height = 96,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                Source = target.Thumbnail == null
                    ? null
                    : ScreenshotClicker.Services.ImageConverter.ToBitmapSource(target.Thumbnail)
            };
            stack.Children.Add(image);

            var label = new TextBlock
            {
                Text = target.Label,
                FontSize = 11,
                Foreground = new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#555555")),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 4)
            };
            stack.Children.Add(label);

            var bottom = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left
            };

            if (multiple)
            {
                var check = new CheckBox
                {
                    Content = "启用检测",
                    IsChecked = target.Enabled,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                check.Checked += (_, _) => target.Enabled = true;
                check.Unchecked += (_, _) => target.Enabled = false;
                bottom.Children.Add(check);
            }
            else
            {
                bottom.Children.Add(new TextBlock
                {
                    Text = "唯一区域，默认启用",
                    FontSize = 11,
                    Foreground = new System.Windows.Media.SolidColorBrush(
                        (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#888888")),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            var remove = new Button
            {
                Content = "删除",
                Width = 48,
                Height = 24,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0)
            };
            remove.Click += (_, _) => RemoveTarget(target);
            bottom.Children.Add(remove);

            stack.Children.Add(bottom);
            card.Child = stack;
            RegionItems.Items.Add(card);
        }
    }

    private void RemoveTarget(MonitorTarget target)
    {
        target.Thumbnail?.Dispose();
        _targets.Remove(target);

        for (var i = 0; i < _targets.Count; i++)
        {
            var r = _targets[i].Region;
            _targets[i].Label = $"区域 {i + 1}（{r.Width}×{r.Height}）";
        }

        RegionText.Text = _targets.Count == 0 ? "尚未选择" : $"已选择 {_targets.Count} 个监测区域";
        RefreshRegionList();
    }

    private async void SelectPoint_Click(object sender, RoutedEventArgs e) => await SelectClickPointAsync();

    private async Task SelectClickPointAsync()
    {
        if (_engine.IsRunning)
        {
            MessageBox.Show("请先停止监测，再重新选择点击位置。", "提示");
            return;
        }

        Hide();
        await Task.Delay(160);

        try
        {
            var selector = new RegionSelectorWindow(true);
            if (selector.ShowDialog() == true && selector.SelectedPoint.HasValue)
            {
                _clickPoint = selector.SelectedPoint;
                PointText.Text = $"X={_clickPoint.Value.X}，Y={_clickPoint.Value.Y}";
                AppendLog($"点击位置已设置：{_clickPoint.Value}");

                // 主窗口仍处于隐藏状态，此时截整屏不会截到本工具；在点击点画红点。
                ShowPointPreview();
            }
        }
        finally
        {
            Show();
        }
    }

    /// <summary>截取整个虚拟屏幕，在选定点击位置画红点，显示在“选择点击位置”按钮下方。</summary>
    private void ShowPointPreview()
    {
        if (_clickPoint is null)
        {
            return;
        }

        var bounds = ScreenCapture.VirtualScreenBounds();
        using var bitmap = ScreenCapture.Capture(bounds);

        var x = _clickPoint.Value.X - bounds.Left;
        var y = _clickPoint.Value.Y - bounds.Top;
        const float radius = 11;

        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.FillEllipse(System.Drawing.Brushes.Red, x - radius, y - radius, radius * 2, radius * 2);
            using var outline = new System.Drawing.Pen(System.Drawing.Color.White, 2);
            graphics.DrawEllipse(outline, x - radius, y - radius, radius * 2, radius * 2);
        }

        PointPreviewImage.Source = ScreenshotClicker.Services.ImageConverter.ToBitmapSource(bitmap);
        PointPreviewCaption.Text = $"红点为点击位置（X={_clickPoint.Value.X}，Y={_clickPoint.Value.Y}）";
        PointPreviewCard.Visibility = Visibility.Visible;
    }

    private void Start_Click(object sender, RoutedEventArgs e) => StartMonitor();

    /// <summary>选择“每次出现新变化时点击”时二次确认；取消则回退到上一项。</summary>
    private void RepeatCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressRepeatConfirm)
        {
            UpdatePostTriggerEnabled();
            return;
        }

        UpdatePostTriggerEnabled();

        if (RepeatCombo.SelectedIndex != 0)
        {
            _lastRepeatIndex = RepeatCombo.SelectedIndex;
            return;
        }

        var result = MessageBox.Show(
            "选择“每次出现新变化时点击”后，只要监测区域出现新的变化，程序就会在设定位置自动点击，可能连续触发。\n确定要使用该方式吗？",
            "确认重复方式",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question);

        if (result == MessageBoxResult.OK)
        {
            _lastRepeatIndex = 0;
        }
        else
        {
            _suppressRepeatConfirm = true;
            RepeatCombo.SelectedIndex = _lastRepeatIndex;
            _suppressRepeatConfirm = false;
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => StopMonitor();

    private void ToggleMonitor()
    {
        if (_preparing)
        {
            CancelPreparation();
            return;
        }

        if (_sequenceEngine.IsRunning)
        {
            StopSequence();
            return;
        }

        if (_engine.IsRunning)
        {
            StopMonitor();
        }
        else
        {
            StartMonitor();
        }
    }

    private async void StartMonitor()
    {
        // 紧急停止快捷键不可用时不允许开始（会尝试重新注册一次）。
        if (!EnsureEmergencyHotkeyReady())
        {
            MessageBox.Show(
                "紧急停止快捷键 Ctrl+Alt+Q 不可用（可能被其他程序占用），无法开始监测。\n请关闭占用程序后重试。",
                "快捷键不可用",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var enabledRegions = _targets.Where(t => t.Enabled).ToList();
        if (enabledRegions.Count == 0)
        {
            MessageBox.Show("请先选择至少一个监测区域；多个区域时请勾选要检测的图片。", "缺少监测区域");
            return;
        }

        var useSpaceKey = ActionCombo.SelectedIndex == 3;
        if (!useSpaceKey && _clickPoint is null)
        {
            MessageBox.Show("请先选择自动点击的目标位置；如果使用空格键跳跃，请在动作中选择“空格键跳跃”。", "缺少点击位置");
            return;
        }

        if (!double.TryParse(ThresholdBox.Text, out var threshold) || threshold < 0)
        {
            MessageBox.Show("变化阈值必须是不小于 0 的数字。", "参数错误");
            return;
        }

        if (!int.TryParse(PixelThresholdBox.Text, out var pixelThreshold) || pixelThreshold < 0 || pixelThreshold > 255)
        {
            MessageBox.Show("单像素差异阈值必须是 0 到 255 之间的整数。", "参数错误");
            return;
        }

        if (!int.TryParse(IntervalBox.Text, out var interval) || interval < 10)
        {
            MessageBox.Show("检测间隔不能小于 10 毫秒；数值越小反应越快，但 CPU 占用越高。", "参数错误");
            return;
        }

        if (!int.TryParse(CooldownBox.Text, out var cooldown) || cooldown < 0)
        {
            MessageBox.Show("冷却时间不能为负数。", "参数错误");
            return;
        }

        if (!int.TryParse(PressDurationBox.Text, out var pressDuration)
            || pressDuration < 0 || pressDuration > 10000)
        {
            MessageBox.Show("按下时间必须是 0 到 10000 毫秒之间的整数。", "参数错误");
            return;
        }

        if (!int.TryParse(PreClickCountBox.Text, out var preClickCount) || preClickCount < 0 || preClickCount > 100)
        {
            MessageBox.Show("开始前点击次数必须是 0 到 100 之间的整数。", "参数错误");
            return;
        }

        if (!int.TryParse(PreClickIntervalBox.Text, out var preClickInterval) || preClickInterval < 50)
        {
            MessageBox.Show("点完后等待时间建议不低于 50 毫秒。", "参数错误");
            return;
        }

        if (!int.TryParse(PostClickCountBox.Text, out var postClickCount) || postClickCount < 0 || postClickCount > 100)
        {
            MessageBox.Show("触发后补点/手动点击次数必须是 0 到 100 之间的整数。", "参数错误");
            return;
        }

        var postTriggerBehavior = PostTriggerCombo.SelectedIndex switch
        {
            1 => PostTriggerBehavior.AutoClick,
            2 => PostTriggerBehavior.WaitManual,
            _ => PostTriggerBehavior.None
        };

        var options = new MonitorOptions
        {
            Regions = enabledRegions,
            ClickPoint = _clickPoint ?? new DrawingPoint(0, 0),
            Mode = ModeCombo.SelectedIndex == 1 ? DetectionMode.ColorChange : DetectionMode.ImageChange,
            Threshold = threshold,
            PixelThreshold = pixelThreshold,
            IntervalMs = interval,
            CooldownMs = cooldown,
            PreClickCount = preClickCount,
            PreClickIntervalMs = preClickInterval,
            PostClickCount = postClickCount,
            PostTriggerBehavior = postTriggerBehavior,
            MouseAction = ActionCombo.SelectedIndex switch
            {
                1 => MouseAction.RightClick,
                2 => MouseAction.DoubleClick,
                3 => MouseAction.SpaceKey,
                _ => MouseAction.LeftClick
            },
            PressDurationMs = pressDuration,
            RepeatMode = RepeatCombo.SelectedIndex switch
            {
                1 => RepeatMode.WhileActive,
                2 => RepeatMode.Once,
                _ => RepeatMode.NewChange
            },
            DinoAutoShiftEnabled = DinoAutoShiftCheck.IsChecked == true
        };

        // 每次开始前先彻底停掉上一轮任务（含手动点击等待），避免旧线程残留。
        if (_preparing)
        {
            CancelPreparation();
        }

        if (_engine.IsRunning)
        {
            _restarting = true;
            _engine.Stop();
            await _engine.WaitForStopAsync();
            _restarting = false;
        }

        // 最小化到任务栏（不隐藏窗口），避免挡住监测区域或让模拟点击落到本工具按钮上。
        StartButton.IsEnabled = false;
        StartButton.Content = "监测中...";
        RegionItems.IsEnabled = false;
        StatusText.Text = "正在启动...";
        WindowState = WindowState.Minimized;
        await Task.Delay(220);

        if (preClickCount > 0)
        {
            var completed = await WaitForManualClicksAsync(preClickCount, preClickInterval);
            if (!completed)
            {
                RestoreAfterCancel();
                return;
            }
        }

        HideMarkersForMonitoring();
        _engine.Start(options);
        StatusText.Text = "监测中";
        AppendLog("监测已启动，主窗口已隐藏；按 Ctrl+Alt+M 或 Ctrl+Alt+Q 停止并恢复窗口。");
    }

    private void OnManualClicksRequested(int count, int postWaitMs)
    {
        Dispatcher.InvokeAsync(async () =>
        {
            var completed = await WaitForManualClicksAsync(count, postWaitMs, true);
            _engine.CompleteManualClicks();
            if (!completed)
            {
                AppendLog("已取消触发后的手动点击等待。");
            }
        });
    }

    /// <summary>开始后或每轮触发后等待用户在目标界面手动点击 N 次；这些点击造成的变化由稳定期忽略。</summary>
    private async Task<bool> WaitForManualClicksAsync(int count, int postWaitMs, bool afterTrigger = false)
    {
        _preparing = true;
        var tcs = new TaskCompletionSource<bool>();
        _prepTcs = tcs;

        var hint = new PreClickHintWindow(count, afterTrigger);
        _preClickHint = hint;
        hint.CancelRequested += () => CancelPreparation();
        hint.Show();

        var hook = new GlobalMouseHook();
        _mouseHook = hook;

        void OnPhysicalClick(DrawingPoint point)
        {
            // 点在提示窗上的“取消”等操作不计入。
            if (hint.IsPointOver(point))
            {
                return;
            }

            var remaining = hint.Decrement();
            if (remaining <= 0)
            {
                hook.PhysicalClick -= OnPhysicalClick;
                tcs.TrySetResult(true);
            }
        }

        hook.PhysicalClick += OnPhysicalClick;

        var completed = await tcs.Task;

        hook.Dispose();
        _mouseHook = null;
        hint.Close();
        _preClickHint = null;
        _preparing = false;
        _prepTcs = null;

        if (completed)
        {
            // 最后一次手动点击后稍等，让页面开始响应；随后引擎记录基准并进入稳定期。
            await Task.Delay(postWaitMs);
        }

        return completed;
    }

    private void CancelPreparation()
    {
        _prepTcs?.TrySetResult(false);
    }

    private void RestoreAfterCancel()
    {
        StartButton.Content = "开始监测";
        StartButton.IsEnabled = true;
        RegionItems.IsEnabled = true;
        StatusText.Text = "已取消";
        AppendLog("已取消开始前手动点击。");
        WindowState = WindowState.Normal;
        Show();
        Activate();
    }

    private void StopMonitor()
    {
        if (_preparing)
        {
            CancelPreparation();
        }

        if (_sequenceEngine.IsRunning)
        {
            StopSequence();
        }

        if (!_engine.IsRunning)
        {
            return;
        }

        _engine.Stop();
        StatusText.Text = "正在停止...";
        AppendLog("正在停止监测。");
    }

    private void OnEngineStopped()
    {
        // 正在“停止旧任务→立即开始新任务”，界面由新一轮启动流程接管，避免闪烁。
        if (_restarting)
        {
            return;
        }

        var completedOnce = _engine.CompletedOnce;

        StartButton.Content = "开始监测";
        StartButton.IsEnabled = true;
        RegionItems.IsEnabled = true;
        StatusText.Text = completedOnce ? "单次触发已完成" : "已停止";
        AppendLog(completedOnce
            ? "单次触发已完成，监测自动停止。"
            : "监测已停止。");

        RestoreMarkersAfterMonitoring();

        // 停止后从任务栏恢复主窗口。
        WindowState = WindowState.Normal;
        Show();
        Activate();
    }

    private void UpdateModeUi()
    {
        var colorMode = ModeCombo.SelectedIndex == 1;
        ThresholdLabel.Text = colorMode ? "平均颜色差异 ≥ (0-255)：" : "变化像素比例 ≥ (%)：";
        PixelLabel.Text = colorMode ? "单像素差异阈值（颜色模式不使用）：" : "单像素差异阈值：";
        PixelThresholdBox.IsEnabled = !colorMode;

        if (colorMode && ThresholdBox.Text.Trim() is "1.0" or "")
        {
            ThresholdBox.Text = "20";
        }
        else if (!colorMode && ThresholdBox.Text.Trim() is "20" or "")
        {
            ThresholdBox.Text = "1.0";
        }
    }

    private void AppendLog(string message)
    {
        LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}\n");
        LogBox.ScrollToEnd();
    }

    private Popup? _openHelp;

    /// <summary>点击规则旁的“?”：在按钮下方弹出解释，点击别处自动关闭。</summary>
    private void Help_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn)
        {
            return;
        }

        if (_openHelp != null)
        {
            _openHelp.IsOpen = false;
            _openHelp = null;
        }

        var text = btn.Tag as string ?? "";
        var panel = new Border
        {
            Width = 280,
            Padding = new Thickness(10),
            Background = System.Windows.Media.Brushes.White,
            BorderBrush = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#BBBBBB")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0)
        };
        panel.Child = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = System.Windows.Media.Brushes.Black
        };

        var popup = new Popup
        {
            Child = panel,
            PlacementTarget = btn,
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade
        };
        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openHelp, popup))
            {
                _openHelp = null;
            }
        };

        _openHelp = popup;
        popup.IsOpen = true;
    }

    private static readonly string[] TimerColorValues =
    {
        "#4CC2FF", "#2ECC71", "#F5A623", "#E53935", "#A66BFF", "#FFFFFF"
    };

    private void InitTimerUi()
    {
        TimerNameBox.Text = _timerSettings.Name;
        TimerMinutesBox.Text = (_timerSettings.DurationSeconds / 60).ToString();
        TimerSecondsBox.Text = (_timerSettings.DurationSeconds % 60).ToString();
        TimerModeCombo.SelectedIndex = (int)_timerSettings.Mode;
        TimerShapeCombo.SelectedIndex = (int)_timerSettings.Shape;

        var colorIndex = Array.FindIndex(
            TimerColorValues,
            c => string.Equals(c, _timerSettings.ColorHex, StringComparison.OrdinalIgnoreCase));
        TimerColorCombo.SelectedIndex = colorIndex < 0 ? 0 : colorIndex;

        TimerSizeSlider.Value = Math.Clamp(_timerSettings.Size, TimerSizeSlider.Minimum, TimerSizeSlider.Maximum);
        TimerSizeText.Text = ((int)TimerSizeSlider.Value).ToString();
        TimerClickThroughCheck.IsChecked = _timerSettings.ClickThrough;

        UpdateTimerColorPreview();
        _timerUiReady = true;
        UpdateTimerStatus();
    }

    private void ReadTimerSettingsFromUi()
    {
        _timerSettings.Name = string.IsNullOrWhiteSpace(TimerNameBox.Text) ? "计时器" : TimerNameBox.Text.Trim();

        var minutes = int.TryParse(TimerMinutesBox.Text, out var m) ? Math.Clamp(m, 0, 600) : 0;
        var seconds = int.TryParse(TimerSecondsBox.Text, out var s) ? Math.Clamp(s, 0, 59) : 0;
        _timerSettings.DurationSeconds = Math.Max(1, minutes * 60 + seconds);

        _timerSettings.Mode = (TimerMode)Math.Max(0, TimerModeCombo.SelectedIndex);
        _timerSettings.Shape = (TimerShape)Math.Max(0, TimerShapeCombo.SelectedIndex);
        _timerSettings.ColorHex = TimerColorValues[Math.Max(0, TimerColorCombo.SelectedIndex)];
        _timerSettings.Size = Math.Round(TimerSizeSlider.Value);
        _timerSettings.ClickThrough = TimerClickThroughCheck.IsChecked == true;
    }

    private void UpdateTimerColorPreview()
    {
        var index = Math.Max(0, TimerColorCombo.SelectedIndex);
        try
        {
            var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(TimerColorValues[index]);
            TimerColorPreview.Background = new SolidColorBrush(color);
        }
        catch
        {
            TimerColorPreview.Background = new SolidColorBrush(System.Windows.Media.Colors.DeepSkyBlue);
        }
    }

    private void TimerSetting_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_timerUiReady)
        {
            return;
        }

        ReadTimerSettingsFromUi();
        TimerSettingsStore.Save(_timerSettings);
        UpdateTimerColorPreview();
        _timerOverlay?.ApplySettings(_timerSettings);
        UpdateTimerStatus();
    }

    private void TimerSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TimerSizeText != null)
        {
            TimerSizeText.Text = ((int)e.NewValue).ToString();
        }

        TimerSetting_Changed(sender, e);
    }

    private void TimerClickThrough_Click(object sender, RoutedEventArgs e)
    {
        if (!_timerUiReady)
        {
            return;
        }

        _timerSettings.ClickThrough = TimerClickThroughCheck.IsChecked == true;
        TimerSettingsStore.Save(_timerSettings);
        _timerOverlay?.ApplyClickThrough(_timerSettings.ClickThrough);
        UpdateTimerStatus();
    }

    private void EnsureTimerOverlay()
    {
        if (_timerOverlay != null)
        {
            return;
        }

        ReadTimerSettingsFromUi();
        TimerSettingsStore.Save(_timerSettings);

        var overlay = new TimerOverlayWindow(_timerSettings);
        overlay.Closed += (_, _) =>
        {
            if (ReferenceEquals(_timerOverlay, overlay))
            {
                _timerOverlay = null;
                UpdateTimerStatus();
            }
        };

        _timerOverlay = overlay;
        overlay.Show();
    }

    private void ShowTimer_Click(object sender, RoutedEventArgs e)
    {
        EnsureTimerOverlay();
        _timerOverlay?.ApplySettings(_timerSettings);

        if (_timerOverlay is { IsVisible: false })
        {
            _timerOverlay.Show();
        }

        if (_timerOverlay is { IsRunning: false })
        {
            _timerOverlay?.Begin();
        }

        UpdateTimerStatus();
    }

    private void StartTimer_Click(object sender, RoutedEventArgs e)
    {
        EnsureTimerOverlay();
        _timerOverlay?.Begin();
        UpdateTimerStatus();
    }

    private void PauseTimer_Click(object sender, RoutedEventArgs e)
    {
        _timerOverlay?.Pause();
        UpdateTimerStatus();
    }

    private void ResetTimer_Click(object sender, RoutedEventArgs e)
    {
        _timerOverlay?.Reset();
        UpdateTimerStatus();
    }

    private void CloseTimer_Click(object sender, RoutedEventArgs e)
    {
        _timerOverlay?.Close();
        _timerOverlay = null;
        UpdateTimerStatus();
    }

    private void UpdateTimerStatus()
    {
        if (_timerOverlay == null)
        {
            TimerStatusText.Text = "尚未显示。点击“显示计时器”后出现在屏幕右侧，可拖动到任意位置。";
            return;
        }

        var mode = _timerSettings.Mode == TimerMode.CountDown ? "倒计时" : "正计时";
        var state = _timerOverlay.IsRunning ? "运行中" : "已暂停";
        var lockText = _timerSettings.ClickThrough ? "鼠标穿透已锁定" : "可拖动";
        TimerStatusText.Text = $"{_timerSettings.Name}｜{mode} {_timerSettings.DurationSeconds} 秒｜{state}｜{lockText}";
    }

    private void InitLongPressUi()
    {
        // 退出软件即停用所有功能：长按连点每次启动都从未启用状态开始，不会自动恢复上次的开启状态。
        _longPressOptions.Enabled = false;
        LongPressButtonCombo.SelectedIndex = (int)_longPressOptions.Button;
        LongPressHoldBox.Text = _longPressOptions.HoldSeconds.ToString("0.0#");
        LongPressIntervalBox.Text = _longPressOptions.IntervalMs.ToString();
        LongPressPressBox.Text = _longPressOptions.PressMs.ToString();
        LongPressEnableCheck.IsChecked = false;
        _longPressStatusTimer.Tick += (_, _) => UpdateLongPressStatusText();

        _longPressUiReady = true;
        ApplyLongPressState(showInstalled: false);
        LongPressSettingsStore.Save(_longPressOptions);
    }

    private void LongPressSetting_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_longPressUiReady)
        {
            return;
        }

        ReadLongPressOptionsFromUi();
        LongPressSettingsStore.Save(_longPressOptions);
        ApplyLongPressState(showInstalled: true);
    }

    private void ReadLongPressOptionsFromUi()
    {
        _longPressOptions.Button = (LongPressButton)Math.Clamp(LongPressButtonCombo.SelectedIndex, 0, 2);
        _longPressOptions.HoldSeconds = double.TryParse(LongPressHoldBox.Text, out var hold) && hold > 0 ? hold : 1.0;
        _longPressOptions.IntervalMs = int.TryParse(LongPressIntervalBox.Text, out var interval) && interval > 0 ? interval : 60;
        _longPressOptions.PressMs = int.TryParse(LongPressPressBox.Text, out var press) && press >= 0 ? press : 20;
        _longPressOptions.Enabled = LongPressEnableCheck.IsChecked == true;
        _longPressOptions.Normalize();
    }

    /// <summary>按当前设置启动/停止长按连点，并刷新状态文字。</summary>
    private void ApplyLongPressState(bool showInstalled)
    {
        if (_longPressOptions.Enabled)
        {
            _longPressClicker ??= new LongPressClicker(_longPressOptions);
            _longPressClicker.UpdateOptions(_longPressOptions);
            if (_longPressClicker.Start())
            {
                if (!_longPressStatusTimer.IsEnabled)
                {
                    _longPressStatusTimer.Start();
                }

                AppendLog($"长按连点已启用：{DescribeLongPressButton()}，按住 {_longPressOptions.HoldSeconds:0.##} 秒起连点，间隔 {_longPressOptions.IntervalMs} 毫秒。");
            }
            else if (showInstalled)
            {
                AppendLog("长按连点启用失败：低级鼠标钩子安装不上。");
            }
        }
        else
        {
            if (_longPressClicker is { IsRunning: true })
            {
                AppendLog("长按连点已关闭。");
            }

            _longPressClicker?.Stop();
            _longPressClicker?.ResetCount();
            _longPressStatusTimer.Stop();
        }

        UpdateLongPressStatusText();
    }

    private string DescribeLongPressButton() => _longPressOptions.Button switch
    {
        LongPressButton.Left => "左键",
        LongPressButton.Right => "右键",
        _ => "左右键"
    };

    private void UpdateLongPressStatusText()
    {
        if (_longPressOptions.Enabled && _longPressClicker is { IsRunning: true })
        {
            var perSecond = 1000.0 / Math.Max(1, _longPressOptions.IntervalMs);
            var count = _longPressClicker.ClickCount;
            var countText = count > 0 ? $"｜已连点 {count} 次" : string.Empty;
            LongPressStatusText.Text =
                $"监听中：{DescribeLongPressButton()}按住超过 {_longPressOptions.HoldSeconds:0.##} 秒开始连点，" +
                $"每 {_longPressOptions.IntervalMs} 毫秒一次（约 {perSecond:0.#} 次/秒），松手立即停止{countText}。";
            LongPressStatusText.Foreground = System.Windows.Media.Brushes.ForestGreen;
            return;
        }

        if (_longPressOptions.Enabled)
        {
            LongPressStatusText.Text = "启用失败：鼠标钩子没有装上，请重启软件后再试。";
            LongPressStatusText.Foreground = System.Windows.Media.Brushes.Firebrick;
            return;
        }

        LongPressStatusText.Text = "未启用：勾选上面的开关后开始全局监听。";
        LongPressStatusText.Foreground = System.Windows.Media.Brushes.Gray;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _isClosing = true;
        _hotkeyRetryTimer?.Stop();

        // 退出软件 = 停用所有功能：停掉并复位每一个可能还在运行的功能，不留在后台。
        DisableAllFeaturesOnExit();

        try
        {
            var clipboardTempDir = GetClipboardTempDir();
            if (Directory.Exists(clipboardTempDir))
            {
                Directory.Delete(clipboardTempDir, true);
            }
        }
        catch
        {
            // 临时文件被占用时留给系统/下次启动清理。
        }

        // 即使还有悬浮窗/截图结果窗等子窗口，也强制结束整个应用，避免残留进程。
        Application.Current.Shutdown();
    }

    /// <summary>退出时停用软件的所有功能：停止正在运行的监测/连点/长按连点/录屏，关闭计时器、屏幕标志、悬浮窗等，并清掉会跨启动保留的启用状态。</summary>
    private void DisableAllFeaturesOnExit()
    {
        // 1) 长按连点：卸载鼠标钩子，并把“启用”写回关闭状态（下次打开默认停用）。
        _longPressOptions.Enabled = false;
        LongPressSettingsStore.Save(_longPressOptions);
        _longPressStatusTimer.Stop();
        try
        {
            _longPressClicker?.Dispose();
        }
        catch
        {
            // 退出时忽略清理异常。
        }

        _longPressClicker = null;

        // 2) 画面变化自动点击、顺序连点器。
        CancelPreparation();
        try
        {
            _engine.Dispose();
        }
        catch
        {
            // 忽略。
        }

        try
        {
            _sequenceEngine.Dispose();
        }
        catch
        {
            // 忽略。
        }

        // 3) 视频录制（停止并把正在写的 MP4 收尾，同时清掉屏幕上的蓝色录屏取景框）。
        try
        {
            CloseRecordingFrame();
        }
        catch
        {
            // 忽略。
        }

        try
        {
            CloseRecordingStopWindow();
        }
        catch
        {
            // 忽略。
        }

        try
        {
            _videoRecorder.Dispose();
        }
        catch
        {
            // 忽略。
        }

        // 4) 屏幕计时器。
        try
        {
            _timerOverlay?.Close();
        }
        catch
        {
            // 忽略。
        }

        _timerOverlay = null;

        // 5) 屏幕标志（含操作弹窗）。
        try
        {
            CloseMarkerActionPopup();
        }
        catch
        {
            // 忽略。
        }

        _markerOverlayVisible = false;
        try
        {
            _markerOverlay?.Close();
        }
        catch
        {
            // 忽略。
        }

        _markerOverlay = null;

        // 6) 悬浮截图窗口、结果小窗、选择器等其它所有窗口。
        CloseAuxiliaryWindows();

        // 7) 全局鼠标钩子、全局快捷键。
        try
        {
            _mouseHook?.Dispose();
        }
        catch
        {
            // 忽略。
        }

        _mouseHook = null;
        try
        {
            _hotkey?.Dispose();
        }
        catch
        {
            // 忽略。
        }

        _hotkey = null;

        foreach (var item in _capturedImages)
        {
            try
            {
                item.Bitmap.Dispose();
            }
            catch
            {
                // 忽略。
            }
        }
    }

    private void CloseAuxiliaryWindows()
    {
        var windows = new List<Window>();
        foreach (Window window in Application.Current.Windows)
        {
            if (!ReferenceEquals(window, this))
            {
                windows.Add(window);
            }
        }

        foreach (var window in windows)
        {
            try
            {
                window.Close();
            }
            catch
            {
                // 忽略单个窗口的关闭异常。
            }
        }
    }
}
