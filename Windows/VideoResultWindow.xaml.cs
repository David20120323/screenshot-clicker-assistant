using System.Diagnostics;
using System.Windows;
using ScreenshotClicker.Models;
using ScreenshotClicker.Services;

namespace ScreenshotClicker.Windows;

public partial class VideoResultWindow : Window
{
    private readonly CapturedVideo _video;
    private readonly Action<CapturedVideo>? _saveAs;
    private readonly Action<CapturedVideo>? _delete;

    public VideoResultWindow(CapturedVideo video, Action<CapturedVideo>? saveAs = null, Action<CapturedVideo>? delete = null)
    {
        InitializeComponent();
        _video = video;
        _saveAs = saveAs;
        _delete = delete;

        VideoInfoText.Text = $"已保存：{video.Label}";

        Loaded += (_, _) =>
        {
            Left = SystemParameters.WorkArea.Width - Width - 30;
            Top = SystemParameters.WorkArea.Height - Height - 60;
        };
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var path = VideoGalleryStore.GetPath(_video.FileName);
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "无法打开视频");
        }
    }

    private void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        _saveAs?.Invoke(_video);
        Close();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        _delete?.Invoke(_video);
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
