using System.IO;
using System.Text.Json;
using ScreenshotClicker.Models;

namespace ScreenshotClicker.Services;

public static class LongPressSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static string SettingsPath
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ScreenshotClicker");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "longpress-settings.json");
        }
    }

    public static LongPressOptions Load()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                return new LongPressOptions();
            }

            var json = File.ReadAllText(SettingsPath);
            var options = JsonSerializer.Deserialize<LongPressOptions>(json, JsonOptions) ?? new LongPressOptions();
            options.Normalize();
            return options;
        }
        catch
        {
            return new LongPressOptions();
        }
    }

    public static void Save(LongPressOptions options)
    {
        try
        {
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(options, JsonOptions));
        }
        catch
        {
            // 保存失败不影响长按连点使用。
        }
    }
}
