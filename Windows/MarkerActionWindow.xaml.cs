using System;
using System.Windows;

namespace ScreenshotClicker.Windows;

public partial class MarkerActionWindow : Window
{
    private readonly int? _markerIndex;
    private readonly Action<int?>? _pickPoint;
    private readonly Action<int?>? _center;
    private readonly Action? _toggle;
    private readonly Action? _clear;
    private readonly Action<bool>? _hideDuringMonitorChanged;
    private readonly Action? _close;

    public MarkerActionWindow(
        int? markerIndex,
        bool hideDuringMonitor,
        Action<int?> pickPoint,
        Action<int?> center,
        Action toggle,
        Action clear,
        Action<bool> hideDuringMonitorChanged,
        Action close)
    {
        InitializeComponent();

        HideDuringMonitorCheck.Checked += HideDuringMonitorCheck_Changed;
        HideDuringMonitorCheck.Unchecked += HideDuringMonitorCheck_Changed;

        _markerIndex = markerIndex;
        _pickPoint = pickPoint;
        _center = center;
        _toggle = toggle;
        _clear = clear;
        _hideDuringMonitorChanged = hideDuringMonitorChanged;
        _close = close;

        Title = markerIndex.HasValue ? "移动标志" : "添加标志";
        HeaderText.Text = markerIndex.HasValue
            ? $"正在操作第 {markerIndex.Value + 1} 个标志"
            : "设计完成后选择放置方式。";
        HideDuringMonitorCheck.IsChecked = hideDuringMonitor;
    }

    public void UpdateToggleButton(bool visible)
    {
        ToggleButton.Content = visible ? "隐藏标志" : "显示标志";
    }

    private void PickPoint_Click(object sender, RoutedEventArgs e) => _pickPoint?.Invoke(_markerIndex);

    private void Center_Click(object sender, RoutedEventArgs e) => _center?.Invoke(_markerIndex);

    private void Toggle_Click(object sender, RoutedEventArgs e) => _toggle?.Invoke();

    private void Clear_Click(object sender, RoutedEventArgs e) => _clear?.Invoke();

    private void HideDuringMonitorCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (HideDuringMonitorCheck.IsChecked.HasValue)
        {
            _hideDuringMonitorChanged?.Invoke(HideDuringMonitorCheck.IsChecked.Value);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => _close?.Invoke();

    protected override void OnClosed(EventArgs e)
    {
        HideDuringMonitorCheck.Checked -= HideDuringMonitorCheck_Changed;
        HideDuringMonitorCheck.Unchecked -= HideDuringMonitorCheck_Changed;
        base.OnClosed(e);
    }
}
