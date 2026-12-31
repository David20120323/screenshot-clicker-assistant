using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace ScreenshotClicker.Windows;

/// <summary>
/// “打开方式”选择框：列出系统里能打开该类文件（图片 / 视频）的程序，也可以浏览选择任意 exe，
/// 或者改回系统默认程序。选择结果由调用方保存到 OpenWithStore。
/// </summary>
public sealed class OpenWithDialog : Window
{
    private sealed class Choice
    {
        public string Name { get; set; } = string.Empty;
        public string? Path { get; set; }
        public override string ToString() => Path is null ? Name : $"{Name}    （{Path}）";
    }

    private readonly ListBox _list;
    private readonly string _kind;
    private readonly string _extension;

    /// <summary>确认后选择的程序路径；null 表示“使用系统默认程序”。仅在 ShowDialog()==true 时有效。</summary>
    public string? SelectedPath { get; private set; }

    /// <summary>确认后选择的程序名称。</summary>
    public string? SelectedName { get; private set; }

    public OpenWithDialog(string kind, string currentName)
    {
        _kind = kind;
        _extension = kind == "image" ? ".png" : ".mp4";
        var kindLabel = kind == "image" ? "图片" : "视频";

        Title = $"选择打开{kindLabel}的程序";
        Width = 560;
        Height = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = Brushes.White;

        var root = new StackPanel { Margin = new Thickness(18) };

        var header = new TextBlock
        {
            Text = $"选择以后打开{kindLabel}时使用的程序（当前：{currentName}）。\n选好后点「打开所选」就会直接用这个程序打开，随时可以再点「打开方式」更改。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(0x34, 0x40, 0x54)),
            Margin = new Thickness(0, 0, 0, 10)
        };
        root.Children.Add(header);

        _list = new ListBox
        {
            Height = 220,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD0, 0xD5, 0xDD)),
            BorderThickness = new Thickness(1)
        };
        System.Windows.Controls.ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Auto);
        _list.MouseDoubleClick += (_, _) => Accept();
        root.Children.Add(_list);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var ok = new Button { Content = "确定", Width = 84, Height = 30, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        ok.Click += (_, _) => Accept();
        var browse = new Button { Content = "浏览其他程序…", Width = 118, Height = 30, Margin = new Thickness(0, 0, 8, 0) };
        browse.Click += (_, _) => Browse();
        var cancel = new Button { Content = "取消", Width = 84, Height = 30, IsCancel = true };
        cancel.Click += (_, _) => Close();
        buttons.Children.Add(ok);
        buttons.Children.Add(browse);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);

        var choices = new List<Choice>
        {
            new() { Name = "使用系统默认程序", Path = null }
        };
        choices.AddRange(FindCandidates(_extension));
        _list.ItemsSource = choices;
        _list.SelectedIndex = 0;

        Content = root;
    }

    private void Accept()
    {
        if (_list.SelectedItem is Choice c)
        {
            SelectedPath = c.Path;
            SelectedName = c.Name;
            DialogResult = true;
        }
    }

    private void Browse()
    {
        var dlg = new OpenFileDialog
        {
            Title = _kind == "image" ? "选择用来打开图片的程序" : "选择用来打开视频的程序",
            Filter = "程序 (*.exe)|*.exe",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) != true)
        {
            return;
        }

        var name = FriendlyName(dlg.FileName);
        _list.ItemsSource = new List<Choice>
        {
            new() { Name = $"使用刚刚选择的程序：{name}", Path = dlg.FileName }
        };
        _list.SelectedIndex = 0;
    }

    // ---------------- 查找系统里已注册能打开该类型文件的程序 ----------------

    private static List<Choice> FindCandidates(string ext)
    {
        var found = new List<Choice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddExe(string? exe)
        {
            if (string.IsNullOrWhiteSpace(exe))
            {
                return;
            }

            exe = Environment.ExpandEnvironmentVariables(exe.Trim().Trim('"'));
            string full;
            try
            {
                full = Path.GetFullPath(exe);
            }
            catch
            {
                return;
            }

            if (!File.Exists(full) || !full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!seen.Add(full))
            {
                return;
            }

            found.Add(new Choice { Name = FriendlyName(full), Path = full });
        }

        // 1) 该扩展名“打开方式”列表里出现过的程序（用户曾用过的）
        try
        {
            using var ow = Registry.CurrentUser.OpenSubKey(
                $@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{ext}\OpenWithList");
            if (ow is not null)
            {
                foreach (var valueName in ow.GetValueNames())
                {
                    if (valueName.Equals("MRUList", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (ow.GetValue(valueName) is string exeName && exeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        AddExe(ResolveApplicationExe(exeName));
                    }
                }
            }
        }
        catch
        {
            // 忽略注册表读取失败。
        }

        // 2) 该扩展名注册的 OpenWithProgids（关联程序）
        foreach (var root in new[] { Registry.ClassesRoot, Registry.CurrentUser })
        {
            try
            {
                using var extKey = root.OpenSubKey(ext);
                if (extKey?.GetValue(null) is string defaultProgId)
                {
                    AddExe(CommandExeOfProgId(defaultProgId));
                }
            }
            catch
            {
                // 忽略。
            }

            try
            {
                using var progIds = root.OpenSubKey($@"{ext}\OpenWithProgids");
                if (progIds is not null)
                {
                    foreach (var progId in progIds.GetValueNames())
                    {
                        AddExe(CommandExeOfProgId(progId));
                    }
                }
            }
            catch
            {
                // 忽略。
            }
        }

        // 3) 注册了 SupportedTypes（声明自己能打开该扩展名）的应用程序
        try
        {
            using var apps = Registry.ClassesRoot.OpenSubKey("Applications");
            if (apps is not null)
            {
                foreach (var appName in apps.GetSubKeyNames())
                {
                    try
                    {
                        using var appKey = apps.OpenSubKey(appName);
                        using var supported = appKey?.OpenSubKey("SupportedTypes");
                        if (supported?.GetValue(ext) is null)
                        {
                            continue;
                        }

                        AddExe(ResolveApplicationExe(appName));
                    }
                    catch
                    {
                        // 忽略单个程序的读取错误。
                    }
                }
            }
        }
        catch
        {
            // 忽略。
        }

        return found;
    }

    private static string? ResolveApplicationExe(string exeName)
    {
        try
        {
            using var cmd = Registry.ClassesRoot.OpenSubKey($@"Applications\{exeName}\shell\open\command");
            return ExtractExe(cmd?.GetValue(null) as string);
        }
        catch
        {
            return null;
        }
    }

    private static string? CommandExeOfProgId(string progId)
    {
        try
        {
            using var cmd = Registry.ClassesRoot.OpenSubKey($@"{progId}\shell\open\command");
            return ExtractExe(cmd?.GetValue(null) as string);
        }
        catch
        {
            return null;
        }
    }

    private static string? ExtractExe(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }

        command = command.Trim();
        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            return end > 1 ? command.Substring(1, end - 1) : null;
        }

        var idx = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return idx > 0 ? command.Substring(0, idx + 4) : command.Split(' ')[0];
    }

    private static string FriendlyName(string exeFullPath)
    {
        try
        {
            var desc = FileVersionInfo.GetVersionInfo(exeFullPath).FileDescription;
            if (!string.IsNullOrWhiteSpace(desc))
            {
                return desc.Trim();
            }
        }
        catch
        {
            // 读取版本信息失败时退回文件名。
        }

        return Path.GetFileNameWithoutExtension(exeFullPath);
    }
}
