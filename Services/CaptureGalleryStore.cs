using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text.Json;
using ScreenshotClicker.Models;

namespace ScreenshotClicker.Services;

public static class CaptureGalleryStore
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
                "captures");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static string MetadataPath => Path.Combine(RootDir, "gallery.json");

    public static string RootDirectory => RootDir;

    public static string GetPath(string fileName) => Path.Combine(RootDir, fileName);

    private sealed record CapturedImageRecord(
        string Id,
        string FileName,
        DateTime CreatedAt,
        int? X,
        int? Y,
        int? Width,
        int? Height);

    public static List<CapturedImage> Load()
    {
        var result = new List<CapturedImage>();
        if (!File.Exists(MetadataPath))
        {
            return result;
        }

        try
        {
            var json = File.ReadAllText(MetadataPath);
            var records = JsonSerializer.Deserialize<List<CapturedImageRecord>>(json, JsonOptions);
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

                using var fs = File.OpenRead(path);
                using var ms = new MemoryStream();
                fs.CopyTo(ms);
                ms.Position = 0;
                var bitmap = new Bitmap(ms);

                Rectangle? bounds = null;
                if (record.X.HasValue && record.Y.HasValue && record.Width.HasValue && record.Height.HasValue)
                {
                    bounds = new Rectangle(record.X.Value, record.Y.Value, record.Width.Value, record.Height.Value);
                }

                result.Add(new CapturedImage
                {
                    Id = Guid.Parse(record.Id),
                    Bitmap = bitmap,
                    Bounds = bounds,
                    CreatedAt = record.CreatedAt,
                    FileName = record.FileName,
                    Thumbnail = ImageConverter.ToBitmapSource(bitmap)
                });
            }
        }
        catch
        {
            // 收藏夹元数据损坏时，不让程序启动失败。
        }

        return result;
    }

    public static string SaveImage(Bitmap bitmap, Guid id)
    {
        var fileName = $"{id}.png";
        var path = Path.Combine(RootDir, fileName);
        bitmap.Save(path, ImageFormat.Png);
        return fileName;
    }

    public static void SaveMetadata(IEnumerable<CapturedImage> images)
    {
        var records = images.Select(item => new CapturedImageRecord(
            item.Id.ToString(),
            item.FileName ?? string.Empty,
            item.CreatedAt,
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
            // 文件被占用时保留，元数据中移除后下次不再显示。
        }
    }
}
