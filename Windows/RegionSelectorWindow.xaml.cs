using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ScreenshotClicker.Services;
using ImageConverter = ScreenshotClicker.Services.ImageConverter;
using WpfPoint = System.Windows.Point;

namespace ScreenshotClicker.Windows;

public partial class RegionSelectorWindow : Window
{
    private readonly bool _pointMode;
    private readonly Bitmap? _snapshot;
    private WpfPoint _start;
    private bool _dragging;

    private const int SW_SHOW = 5;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_SHOWWINDOW = 0x0040;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    public Rectangle? SelectedRectangle { get; private set; }
    public System.Drawing.Point? SelectedPoint { get; private set; }

    public RegionSelectorWindow(bool pointMode = false, Bitmap? snapshot = null)
    {
        InitializeComponent();
        _pointMode = pointMode;
        _snapshot = snapshot;

        if (snapshot != null)
        {
            SnapshotImage.Source = ImageConverter.ToBitmapSource(snapshot);
        }

        Width = SystemParameters.PrimaryScreenWidth;
        Height = SystemParameters.PrimaryScreenHeight;
        Left = 0;
        Top = 0;

        HintText.Text = pointMode
            ? "单击选择目标位置，按 Esc 取消"
            : "拖动鼠标选择区域，按 Esc 取消";

        MouseLeftButtonDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseUp;
        KeyDown += OnKeyDown;

        AppLog.Write($"选择器窗口已构造：pointMode={pointMode}, 快照={(_snapshot is null ? "无" : $"{_snapshot.Width}x{_snapshot.Height}")}");
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var helper = new WindowInteropHelper(this);
        var dpi = VisualTreeHelper.GetDpi(this);
        AppLog.Write($"选择器 HWND={helper.Handle}, DIP={Width}x{Height}, DPI={dpi.DpiScaleX:0.##}x{dpi.DpiScaleY:0.##}, 可见={IsVisible}");

        ShowWindow(helper.Handle, SW_SHOW);
        BringWindowToTop(helper.Handle);
        SetForegroundWindow(helper.Handle);
        SetWindowPos(helper.Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        AppLog.Write("选择器已激活到前台。");
    }

    protected override void OnClosed(EventArgs e)
    {
        AppLog.Write($"选择器已关闭：{SelectedRectangle}");
        base.OnClosed(e);
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_pointMode)
        {
            var physical = ToPhysical(e.GetPosition(this));
            SelectedPoint = physical;
            DialogResult = true;
            return;
        }

        _dragging = true;
        _start = e.GetPosition(this);
        SelectionRect.Visibility = Visibility.Visible;
        Canvas.SetLeft(SelectionRect, _start.X);
        Canvas.SetTop(SelectionRect, _start.Y);
        SelectionRect.Width = 0;
        SelectionRect.Height = 0;
        CaptureMouse();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        var current = e.GetPosition(this);
        var left = Math.Min(_start.X, current.X);
        var top = Math.Min(_start.Y, current.Y);
        var width = Math.Abs(current.X - _start.X);
        var height = Math.Abs(current.Y - _start.Y);

        Canvas.SetLeft(SelectionRect, left);
        Canvas.SetTop(SelectionRect, top);
        SelectionRect.Width = width;
        SelectionRect.Height = height;
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging)
            return;

        _dragging = false;
        ReleaseMouseCapture();

        var current = e.GetPosition(this);
        var left = Math.Min(_start.X, current.X);
        var top = Math.Min(_start.Y, current.Y);
        var right = Math.Max(_start.X, current.X);
        var bottom = Math.Max(_start.Y, current.Y);

        if (right - left < 5 || bottom - top < 5)
        {
            DialogResult = false;
            return;
        }

        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        SelectedRectangle = new Rectangle(
            (int)(left * scale),
            (int)(top * scale),
            (int)((right - left) * scale),
            (int)((bottom - top) * scale));

        DialogResult = true;
    }

    public Bitmap? CropSnapshot()
    {
        if (_snapshot == null || !SelectedRectangle.HasValue)
        {
            return null;
        }

        var rect = SelectedRectangle.Value;
        var bounds = new Rectangle(0, 0, _snapshot.Width, _snapshot.Height);
        rect.Intersect(bounds);
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return null;
        }

        return _snapshot.Clone(rect, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
        }
    }

    private System.Drawing.Point ToPhysical(WpfPoint dip)
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        return new System.Drawing.Point((int)(dip.X * scale), (int)(dip.Y * scale));
    }
}
