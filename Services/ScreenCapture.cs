using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ScreenshotClicker.Services;

public static class ScreenCapture
{
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    public static Rectangle PrimaryPhysicalBounds()
    {
        return new Rectangle(0, 0, GetSystemMetrics(0), GetSystemMetrics(1));
    }

    /// <summary>所有显示器组成的虚拟桌面范围（物理像素），用于整屏截图与多屏点击点换算。</summary>
    public static Rectangle VirtualScreenBounds()
    {
        const int smXVirtualScreen = 76;
        const int smYVirtualScreen = 77;
        const int smCxVirtualScreen = 78;
        const int smCyVirtualScreen = 79;
        return new Rectangle(
            GetSystemMetrics(smXVirtualScreen),
            GetSystemMetrics(smYVirtualScreen),
            GetSystemMetrics(smCxVirtualScreen),
            GetSystemMetrics(smCyVirtualScreen));
    }

    public static Bitmap Capture(Rectangle bounds)
    {
        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.CopyFromScreen(
            bounds.Left,
            bounds.Top,
            0,
            0,
            bitmap.Size,
            CopyPixelOperation.SourceCopy);
        return bitmap;
    }

    public static Bitmap ResizeToWidth(Bitmap source, int targetWidth)
    {
        if (source.Width <= targetWidth)
        {
            return (Bitmap)source.Clone();
        }

        var targetHeight = Math.Max(1, (int)Math.Round(source.Height * (double)targetWidth / source.Width));
        var result = new Bitmap(targetWidth, targetHeight, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(result);
        graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
        graphics.DrawImage(source, 0, 0, targetWidth, targetHeight);
        return result;
    }

    public static double ChangedPixelRatio(Bitmap current, Bitmap baseline, int pixelThreshold)
    {
        using var a = ResizeToWidth(current, 180);
        using var b = ResizeToWidth(baseline, 180);

        if (a.Size != b.Size)
        {
            using var resizedBaseline = new Bitmap(a.Width, a.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(resizedBaseline))
            {
                g.DrawImage(b, 0, 0, a.Width, a.Height);
            }
            return ChangedPixelRatio(a, resizedBaseline, pixelThreshold);
        }

        var rect = new Rectangle(0, 0, a.Width, a.Height);
        var dataA = a.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var dataB = b.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);

        try
        {
            var bytes = Math.Abs(dataA.Stride) * a.Height;
            var bufferA = new byte[bytes];
            var bufferB = new byte[bytes];
            Marshal.Copy(dataA.Scan0, bufferA, 0, bytes);
            Marshal.Copy(dataB.Scan0, bufferB, 0, bytes);

            long changed = 0;
            long total = a.Width * a.Height;

            for (var i = 0; i < bytes; i += 4)
            {
                var diffR = Math.Abs(bufferA[i + 2] - bufferB[i + 2]);
                var diffG = Math.Abs(bufferA[i + 1] - bufferB[i + 1]);
                var diffB = Math.Abs(bufferA[i] - bufferB[i]);
                var maxDiff = Math.Max(diffR, Math.Max(diffG, diffB));
                if (maxDiff >= pixelThreshold)
                {
                    changed++;
                }
            }

            return total == 0 ? 0 : changed * 100.0 / total;
        }
        finally
        {
            a.UnlockBits(dataA);
            b.UnlockBits(dataB);
        }
    }

    public static double AverageColorDifference(Bitmap current, Bitmap baseline)
    {
        using var a = ResizeToWidth(current, 80);
        using var b = ResizeToWidth(baseline, 80);

        if (a.Size != b.Size)
        {
            using var resizedBaseline = new Bitmap(a.Width, a.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(resizedBaseline))
            {
                g.DrawImage(b, 0, 0, a.Width, a.Height);
            }
            return AverageColorDifference(a, resizedBaseline);
        }

        var rect = new Rectangle(0, 0, a.Width, a.Height);
        var dataA = a.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var dataB = b.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);

        try
        {
            var bytes = Math.Abs(dataA.Stride) * a.Height;
            var bufferA = new byte[bytes];
            var bufferB = new byte[bytes];
            Marshal.Copy(dataA.Scan0, bufferA, 0, bytes);
            Marshal.Copy(dataB.Scan0, bufferB, 0, bytes);

            long sum = 0;
            long pixels = a.Width * a.Height;
            for (var i = 0; i < bytes; i += 4)
            {
                sum += Math.Abs(bufferA[i + 2] - bufferB[i + 2]);
                sum += Math.Abs(bufferA[i + 1] - bufferB[i + 1]);
                sum += Math.Abs(bufferA[i] - bufferB[i]);
            }

            return pixels == 0 ? 0 : sum / (double)pixels / 3.0;
        }
        finally
        {
            a.UnlockBits(dataA);
            b.UnlockBits(dataB);
        }
    }
}
