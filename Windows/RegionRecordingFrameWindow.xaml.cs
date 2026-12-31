using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using ScreenshotClicker.Services;

namespace ScreenshotClicker.Windows;

/// <summary>
/// 区域录屏时贴在屏幕上的蓝色取景框（与区域选择时的蓝色选框同色）。
/// 框体整圈都画在录制区域外侧并留出少量间隙，因此不会被录进 MP4；窗口鼠标穿透、不抢焦点、不占任务栏。
/// </summary>
public partial class RegionRecordingFrameWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TRANSPARENT = 0x00000020;
    private const long WS_EX_TOOLWINDOW = 0x00000080;
    private const long WS_EX_NOACTIVATE = 0x08000000;

    /// <summary>蓝框粗细（DIP）。</summary>
    private const double FrameThickness = 3;

    /// <summary>蓝框内侧与录制区域边界之间的间隙（DIP），保证抗锯齿也不会压进录制画面。</summary>
    private const double Gap = 2;

    private const double BadgeSpacing = 4;

    private readonly Rectangle _regionPhysical;
    private bool _placed;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    public RegionRecordingFrameWindow(Rectangle regionPhysical)
    {
        InitializeComponent();
        _regionPhysical = regionPhysical;
        FrameRect.StrokeThickness = FrameThickness;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var hwnd = new WindowInteropHelper(this).Handle;
        var style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        style |= WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style));

        PlaceFrame(hwnd);
        AppLog.Write($"录屏取景框已显示：区域={_regionPhysical}, 窗口=({Left:0.#},{Top:0.#}) {Width:0.#}x{Height:0.#}");
    }

    private void PlaceFrame(IntPtr hwnd)
    {
        if (_placed)
        {
            return;
        }

        _placed = true;

        var dpi = GetDpiForWindow(hwnd);
        var scale = dpi <= 0 ? 1.0 : dpi / 96.0;

        // 物理像素 → WPF DIP
        var leftDip = _regionPhysical.X / scale;
        var topDip = _regionPhysical.Y / scale;
        var widthDip = _regionPhysical.Width / scale;
        var heightDip = _regionPhysical.Height / scale;

        var offset = Gap + FrameThickness;
        var frameW = widthDip + offset * 2;
        var frameH = heightDip + offset * 2;

        // 顶部/底部是否有空间放“录制中”小标签
        RecBadge.Visibility = Visibility.Visible;
        RecBadge.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        var badgeW = RecBadge.DesiredSize.Width;
        var badgeH = RecBadge.DesiredSize.Height;
        var screenH = SystemParameters.PrimaryScreenHeight;
        var badgeAbove = topDip - offset - badgeH - BadgeSpacing >= 0;
        var badgeBelow = !badgeAbove && topDip + heightDip + offset + badgeH + BadgeSpacing <= screenH;
        var showBadge = badgeAbove || badgeBelow;
        if (!showBadge)
        {
            RecBadge.Visibility = Visibility.Collapsed;
        }

        var badgeSpace = showBadge ? badgeH + BadgeSpacing : 0;
        double windowTop = topDip - offset;
        double frameTop;

        if (badgeAbove)
        {
            windowTop = topDip - offset - badgeSpace;
            frameTop = badgeSpace;
        }
        else
        {
            frameTop = 0;
        }

        Left = leftDip - offset;
        Top = windowTop;
        Width = frameW;
        Height = frameH + badgeSpace;

        // 描边以矩形边线为中心向两侧各画一半，所以矩形内缩半个线宽，描边正好落在窗口内部且不进入录制区。
        Canvas.SetLeft(FrameRect, FrameThickness / 2);
        Canvas.SetTop(FrameRect, frameTop + FrameThickness / 2);
        FrameRect.Width = frameW - FrameThickness;
        FrameRect.Height = frameH - FrameThickness;

        if (showBadge)
        {
            Canvas.SetLeft(RecBadge, FrameThickness / 2 + 2);
            Canvas.SetTop(RecBadge, badgeAbove ? 0 : frameH + BadgeSpacing);
            RecBadge.Width = Math.Min(badgeW, Math.Max(0, frameW - FrameThickness - 4));
        }
    }
}
