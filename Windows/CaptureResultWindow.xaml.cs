using System.Drawing;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using ScreenshotClicker.Services;
using ImageConverter = ScreenshotClicker.Services.ImageConverter;

namespace ScreenshotClicker.Windows;

public partial class CaptureResultWindow : Window
{
    private readonly Bitmap _bitmap;
    private readonly Rectangle? _bounds;
    private readonly Action<Bitmap, Rectangle?>? _addToGallery;

    public CaptureResultWindow(Bitmap bitmap, Rectangle? bounds = null, Action<Bitmap, Rectangle?>? addToGallery = null)
    {
        InitializeComponent();
        _bitmap = bitmap;
        _bounds = bounds;
        _addToGallery = addToGallery;
        PreviewImage.Source = ImageConverter.ToBitmapSource(bitmap);

        Closed += (_, _) => _bitmap.Dispose();

        Loaded += (_, _) =>
        {
            var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            if (bounds.HasValue)
            {
                Left = Math.Min(bounds.Value.Left / scale, SystemParameters.WorkArea.Width - Width - 10);
                Top = Math.Min((bounds.Value.Bottom + 12) / scale, SystemParameters.WorkArea.Height - Height - 10);
            }
            else
            {
                Left = SystemParameters.WorkArea.Width - Width - 30;
                Top = SystemParameters.WorkArea.Height - Height - 60;
            }
        };
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.A:
                Gallery_Click(this, new RoutedEventArgs());
                break;
            case Key.Q:
                Pin_Click(this, new RoutedEventArgs());
                break;
            case Key.W:
                Copy_Click(this, new RoutedEventArgs());
                break;
            case Key.E:
                Save_Click(this, new RoutedEventArgs());
                break;
            case Key.Z:
                Delete_Click(this, new RoutedEventArgs());
                break;
            default:
                base.OnKeyDown(e);
                return;
        }

        e.Handled = true;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "保存截图",
            FileName = $"截图_{DateTime.Now:yyyyMMdd_HHmmss}.png",
            Filter = "PNG 图片|*.png|JPEG 图片|*.jpg|所有文件|*.*"
        };

        if (dialog.ShowDialog() == true)
        {
            _bitmap.Save(dialog.FileName);
        }
        Close();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetImage((BitmapSource)PreviewImage.Source);
        Close();
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        var floating = new FloatingImageWindow((Bitmap)_bitmap.Clone(), _bounds);
        floating.Show();
        Close();
    }

    private void Gallery_Click(object sender, RoutedEventArgs e)
    {
        _addToGallery?.Invoke(_bitmap, _bounds);
        Close();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
