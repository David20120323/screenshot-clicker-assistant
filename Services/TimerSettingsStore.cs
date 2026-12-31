using System.IO;
using System.Text.Json;
using ScreenshotClicker.Models;

namespace ScreenshotClicker.Services;

public static class TimerSettingsStore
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
            return Path.Combine(dir, "timer-settings.json");
        }
    }

    public static TimerSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                return new TimerSettings();
            }

            var json = File.ReadAllText(SettingsPath);
            var settings = JsonSerializer.Deserialize<TimerSettings>(json, JsonOptions) ?? new TimerSettings();
            if (settings.DurationSeconds <= 0)
            {
                settings.DurationSeconds = 60;
            }

            if (settings.Size < 90 || settings.Size > 400)
            {
                settings.Size = 200;
            }

            return settings;
        }
        catch
        {
            return new TimerSettings();
        }
    }

    public static void Save(TimerSettings settings)
    {
        try
        {
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, JsonOptions));
        }
        catch
        {
            // 保存失败不影响计时器使用。
        }
    }
}
