using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using ScreenshotClicker.Services;
using ImageConverter = ScreenshotClicker.Services.ImageConverter;

namespace ScreenshotClicker.Windows;

public partial class FloatingImageWindow : Window
{
    private const int WmNcHitTest = 0x0084;
    private const int ResizePad = 7;

    private readonly Bitmap _bitmap;

    public FloatingImageWindow(Bitmap bitmap, Rectangle? bounds = null)
    {
        InitializeComponent();
        _bitmap = bitmap;
        PreviewImage.Source = ImageConverter.ToBitmapSource(bitmap);

        Loaded += (_, _) =>
        {
            var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var natW = _bitmap.Width / dpi;
            var natH = _bitmap.Height / dpi;

            // 初始不按原图分辨率铺满：限制为工作区的一部分，保持比例。
            var work = SystemParameters.WorkArea;
            var maxW = work.Width * 0.42;
            var maxH = work.Height * 0.48;
            var fit = Math.Min(1.0, Math.Min(maxW / natW, maxH / natH));

            Width = natW * fit + 2;   // 四周 1px 边框
            Height = natH * fit + 2;

            if (bounds.HasValue)
            {
                Left = bounds.Value.Left / dpi;
                Top = bounds.Value.Top / dpi;
            }
            else
            {
                Left = work.Width - Width - 40;
                Top = 80;
            }
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(WndProc);
    }

    // 无边框窗口默认没有可拖拽的缩放热区，这里按鼠标位置返回边缘命中码。
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmNcHitTest)
        {
            GetCursorPos(out var cursor);
            GetWindowRect(hwnd, out var rect);

            var left = cursor.X <= rect.Left + ResizePad;
            var right = cursor.X >= rect.Right - ResizePad;
            var top = cursor.Y <= rect.Top + ResizePad;
            var bottom = cursor.Y >= rect.Bottom - ResizePad;

            int hit = 0;
            if (top && left) hit = 13;        // HTTOPLEFT
            else if (top && right) hit = 14; // HTTOPRIGHT
            else if (bottom && left) hit = 16;  // HTBOTTOMLEFT
            else if (bottom && right) hit = 17; // HTBOTTOMRIGHT
            else if (left) hit = 10;         // HTLEFT
            else if (right) hit = 11;        // HTRIGHT
            else if (top) hit = 12;          // HTTOP
            else if (bottom) hit = 15;       // HTBOTTOM

            if (hit != 0)
            {
                handled = true;
                return (IntPtr)hit;
            }
        }

        handled = false;
        return IntPtr.Zero;
    }

    private void PreviewImage_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            DragMove();
        }
    }

    private void PreviewImage_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        ChangeZoom(e.Delta > 0 ? 1.12 : 0.89);
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => ChangeZoom(1.15);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => ChangeZoom(0.87);

    private void ChangeZoom(double factor)
    {
        var work = SystemParameters.WorkArea;

        var newW = Width * factor;
        var newH = Height * factor;

        // 限制在最小尺寸与工作区之间，保持当前宽高比。
        var scale = Math.Min(
            Math.Min(newW / Width, newH / Height),
            Math.Min(work.Width / Width, work.Height / Height));
        scale = Math.Max(scale, Math.Max(MinWidth / Width, MinHeight / Height));

        newW = Width * scale;
        newH = Height * scale;

        var cx = Left + Width / 2;
        var cy = Top + Height / 2;

        Width = newW;
        Height = newH;
        Left = cx - newW / 2;
        Top = cy - newH / 2;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "保存悬浮截图",
            FileName = $"悬浮截图_{DateTime.Now:yyyyMMdd_HHmmss}.png",
            Filter = "PNG 图片|*.png|JPEG 图片|*.jpg"
        };

        if (dialog.ShowDialog() == true)
        {
            _bitmap.Save(dialog.FileName);
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetImage((BitmapSource)PreviewImage.Source);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
