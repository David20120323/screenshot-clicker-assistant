using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ScreenshotClicker.Windows;

public static class InputDialogWindow
{
    public static string? Show(Window owner, string title, string label, string defaultValue = "")
    {
        var window = new Window
        {
            Title = title,
            Width = 380,
            Height = 190,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            ResizeMode = ResizeMode.NoResize,
            Background = System.Windows.Media.Brushes.White
        };

        var panel = new StackPanel
        {
            Margin = new Thickness(16)
        };

        panel.Children.Add(new TextBlock
        {
            Text = label,
            Margin = new Thickness(0, 0, 0, 8)
        });

        var textBox = new TextBox
        {
            Text = defaultValue,
            Height = 30,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        textBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                window.DialogResult = true;
                e.Handled = true;
            }
        };
        panel.Children.Add(textBox);

        var buttonPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };

        var cancel = new Button
        {
            Content = "取消",
            Width = 76,
            Height = 30,
            Margin = new Thickness(0, 0, 8, 0)
        };
        cancel.Click += (_, _) => window.DialogResult = false;

        var ok = new Button
        {
            Content = "确定",
            Width = 76,
            Height = 30
        };
        ok.Click += (_, _) => window.DialogResult = true;

        buttonPanel.Children.Add(cancel);
        buttonPanel.Children.Add(ok);
        panel.Children.Add(buttonPanel);

        window.Content = panel;
        window.Loaded += (_, _) =>
        {
            textBox.Focus();
            textBox.SelectAll();
        };

        return window.ShowDialog() == true ? textBox.Text.Trim() : null;
    }
}
