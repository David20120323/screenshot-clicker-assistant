using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScreenshotClicker.Models;

namespace ScreenshotClicker.Services;

public static class MarkerSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private static string FilePath
    {
        get
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ScreenshotClicker");
            Directory.CreateDirectory(directory);
            return Path.Combine(directory, "marker-settings.json");
        }
    }

    public static MarkerSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return new MarkerSettings();
            }

            var json = File.ReadAllText(FilePath);
            var settings = JsonSerializer.Deserialize<MarkerSettings>(json, JsonOptions);
            if (settings is null)
                return new MarkerSettings();

            settings.Presets ??= new List<MarkerPreset>();
            foreach (var preset in settings.Presets)
            {
                preset.Design ??= new MarkerDesign();
                preset.Design.Parts ??= new List<MarkerPart>();
                if (string.IsNullOrWhiteSpace(preset.Name))
                    preset.Name = "未命名标志";
            }

            return settings;
        }
        catch
        {
            return new MarkerSettings();
        }
    }

    public static void Save(MarkerSettings settings)
    {
        try
        {
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(FilePath, json);
        }
        catch
        {
            // 配置保存失败不应影响截图、监测和点击主流程。
        }
    }
}
