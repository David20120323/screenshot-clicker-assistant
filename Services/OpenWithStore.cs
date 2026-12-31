using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace ScreenshotClicker.Services;

/// <summary>
/// 记住用户为「图片」「视频」分别选择的打开程序（下次点“打开所选”时直接用这个程序）。
/// 选“系统默认程序”则清空对应记录，回到系统默认打开方式。
/// </summary>
public static class OpenWithStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private sealed class Settings
    {
        public string? ImagePath { get; set; }
        public string? ImageName { get; set; }
        public string? VideoPath { get; set; }
        public string? VideoName { get; set; }
    }

    private static string Dir
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ScreenshotClicker");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static string FilePath => Path.Combine(Dir, "openwith.json");

    private static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), JsonOptions) ?? new Settings();
            }
        }
        catch
        {
            // 配置损坏时回到系统默认。
        }

        return new Settings();
    }

    private static void Save(Settings s)
    {
        try
        {
            File.WriteAllText(FilePath, JsonSerializer.Serialize(s, JsonOptions));
        }
        catch
        {
            // 写入失败不影响本次打开。
        }
    }

    /// <summary>kind：image 或 video。</summary>
    public static (string? Path, string? Name) Get(string kind)
    {
        var s = Load();
        return kind == "image" ? (s.ImagePath, s.ImageName) : (s.VideoPath, s.VideoName);
    }

    public static void Set(string kind, string? exePath, string? appName)
    {
        var s = Load();
        if (kind == "image")
        {
            s.ImagePath = string.IsNullOrWhiteSpace(exePath) ? null : exePath;
            s.ImageName = string.IsNullOrWhiteSpace(exePath) ? null : appName;
        }
        else
        {
            s.VideoPath = string.IsNullOrWhiteSpace(exePath) ? null : exePath;
            s.VideoName = string.IsNullOrWhiteSpace(exePath) ? null : appName;
        }

        Save(s);
    }

    /// <summary>
    /// 用已记住的程序打开文件；未指定则用系统默认程序。
    /// 成功返回 true；失败返回 false 并给出原因（例如系统没有默认程序、原程序已被卸载）。
    /// </summary>
    public static bool Open(string filePath, string kind, out string error)
    {
        error = string.Empty;
        var (exe, _) = Get(kind);
        if (!string.IsNullOrWhiteSpace(exe))
        {
            if (File.Exists(exe))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(exe)
                    {
                        Arguments = "\"" + filePath + "\"",
                        UseShellExecute = true
                    });
                    return true;
                }
                catch (Exception ex)
                {
                    error = $"用所选程序打开失败：{ex.Message}";
                    return false;
                }
            }
            else
            {
                error = "之前选择的打开程序已经不存在（可能被卸载或移动了）。请点「打开方式」重新选择。";
                return false;
            }
        }

        try
        {
            Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            error = "系统没有能用默认方式打开它的程序。请点「打开方式」选择一个程序。" + Environment.NewLine + ex.Message;
            return false;
        }
    }
}
