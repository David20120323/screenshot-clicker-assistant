using System;
using System.IO;

namespace ScreenshotClicker.Services;

public static class AppLog
{
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScreenshotClicker",
        "app.log");

    public static void Write(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
            // 日志写入失败不应影响主程序。
        }
    }

    public static void WriteException(string prefix, Exception ex)
    {
        Write($"{prefix}: {ex.GetType().FullName}: {ex.Message}{Environment.NewLine}{ex.StackTrace}");
    }
}
