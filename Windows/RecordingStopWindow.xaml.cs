using System;
using System.Windows;

namespace ScreenshotClicker.Windows;

public partial class RecordingStopWindow : Window
{
    private readonly Action _stopRecording;

    public RecordingStopWindow(Action stopRecording)
    {
        InitializeComponent();
        _stopRecording = stopRecording ?? throw new ArgumentNullException(nameof(stopRecording));

        Left = SystemParameters.WorkArea.Right - Width - 20;
        Top = 20;
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        _stopRecording();
    }
}
