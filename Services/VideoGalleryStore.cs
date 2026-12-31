using System.Drawing;
using System.IO;
using System.Text.Json;
using ScreenshotClicker.Models;

namespace ScreenshotClicker.Services;

public static class VideoGalleryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static string RootDir
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ScreenshotClicker",
                "videos");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static string MetadataPath => Path.Combine(RootDir, "videos.json");

    public static string RootDirectory => RootDir;

    public static string GetPath(string fileName) => Path.Combine(RootDir, fileName);

    private sealed record CapturedVideoRecord(
        string Id,
        string FileName,
        DateTime CreatedAt,
        long FileSizeBytes,
        double DurationSeconds,
        int? X,
        int? Y,
        int? Width,
        int? Height);

    public static List<CapturedVideo> Load()
    {
        var result = new List<CapturedVideo>();
        if (!File.Exists(MetadataPath))
        {
            return result;
        }

        try
        {
            var json = File.ReadAllText(MetadataPath);
            var records = JsonSerializer.Deserialize<List<CapturedVideoRecord>>(json, JsonOptions);
            if (records is null)
            {
                return result;
            }

            foreach (var record in records)
            {
                var path = Path.Combine(RootDir, record.FileName);
                if (!File.Exists(path))
                {
                    continue;
                }

                Rectangle? bounds = null;
                if (record.X.HasValue && record.Y.HasValue && record.Width.HasValue && record.Height.HasValue)
                {
                    bounds = new Rectangle(record.X.Value, record.Y.Value, record.Width.Value, record.Height.Value);
                }

                var fileInfo = new FileInfo(path);
                result.Add(new CapturedVideo
                {
                    Id = Guid.Parse(record.Id),
                    FileName = record.FileName,
                    CreatedAt = record.CreatedAt,
                    FileSizeBytes = fileInfo.Exists ? fileInfo.Length : record.FileSizeBytes,
                    DurationSeconds = record.DurationSeconds,
                    Bounds = bounds
                });
            }
        }
        catch
        {
            // 视频元数据损坏时不阻止启动。
        }

        return result;
    }

    public static void SaveMetadata(IEnumerable<CapturedVideo> videos)
    {
        var records = videos.Select(item => new CapturedVideoRecord(
            item.Id.ToString(),
            item.FileName,
            item.CreatedAt,
            item.FileSizeBytes,
            item.DurationSeconds,
            item.Bounds?.X,
            item.Bounds?.Y,
            item.Bounds?.Width,
            item.Bounds?.Height)).ToList();

        File.WriteAllText(MetadataPath, JsonSerializer.Serialize(records, JsonOptions));
    }

    public static void DeleteFile(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return;
        }

        try
        {
            var path = Path.Combine(RootDir, fileName);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 文件被占用时先保留，下次再清理。
        }
    }
}
