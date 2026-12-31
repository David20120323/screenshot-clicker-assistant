using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using ScreenshotClicker.Models;
using ScreenshotClicker.Services;

namespace ScreenshotClicker.Windows;

public partial class MarkerOverlayWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExLayered = 0x00080000;
    private const int WsExTransparent = 0x00000020;
    private const int WsExNoActivate = 0x08000000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private bool _hiddenForMonitoring;
    private bool _wasVisibleBeforeMonitoring;
    private double _dpiScaleX = 1;
    private IReadOnlyList<ScreenMarker> _markers = Array.Empty<ScreenMarker>();

    public MarkerOverlayWindow()
    {
        InitializeComponent();

        // WPF 的 Left/Top/Width/Height 使用 DIP；不能直接使用 GetSystemMetrics 的物理像素。
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        DpiChanged += (_, e) =>
        {
            _dpiScaleX = e.NewDpi.DpiScaleX;
            RenderMarkers(_markers);
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var handle = new WindowInteropHelper(this).Handle;
        var exStyle = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        exStyle |= WsExLayered | WsExTransparent | WsExNoActivate;
        SetWindowLongPtr(handle, GwlExStyle, new IntPtr(exStyle));

        _dpiScaleX = VisualTreeHelper.GetDpi(this).DpiScaleX;
        RenderMarkers(_markers);
    }

    public void RenderMarkers(IReadOnlyList<ScreenMarker> markers)
    {
        _markers = markers;
        if (!IsLoaded)
        {
            return;
        }

        MarkerCanvas.Children.Clear();

        var physicalBounds = ScreenCapture.VirtualScreenBounds();

        foreach (var marker in markers)
        {
            var element = MarkerRenderer.Create(marker);
            var dipX = (marker.Location.X - physicalBounds.Left) / _dpiScaleX;
            var dipY = (marker.Location.Y - physicalBounds.Top) / _dpiScaleX;

            Canvas.SetLeft(element, dipX - marker.Size / 2);
            Canvas.SetTop(element, dipY - marker.Size / 2);
            MarkerCanvas.Children.Add(element);
        }
    }

    public void ShowOverlay()
    {
        _hiddenForMonitoring = false;
        if (!IsVisible)
        {
            Show();
        }
    }

    public void HideOverlay()
    {
        if (IsVisible)
        {
            Hide();
        }
    }

    public void HideForMonitoring()
    {
        if (!IsVisible)
        {
            return;
        }

        _wasVisibleBeforeMonitoring = true;
        _hiddenForMonitoring = true;
        Hide();
    }

    public void RestoreAfterMonitoring()
    {
        if (!_hiddenForMonitoring)
        {
            return;
        }

        _hiddenForMonitoring = false;
        if (_wasVisibleBeforeMonitoring)
        {
            Show();
        }

        _wasVisibleBeforeMonitoring = false;
    }
}
