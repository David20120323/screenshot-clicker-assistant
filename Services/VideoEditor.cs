using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScreenshotClicker.Services;

/// <summary>
/// 基于 Windows 自带 Media Foundation 的本地视频处理（不依赖第三方程序）：
/// 1) 读取视频第一帧生成缩略图；2) 按所选时间段 + 画面裁剪区域重新编码导出新 MP4（录制视频无声，导出同样无声）。
/// </summary>
public static class VideoEditor
{
    private const uint MF_VERSION = 0x00020070;
    private const uint MFSTARTUP_LITE = 1;
    private const uint MF_SOURCE_READER_FIRST_VIDEO_STREAM = 0xFFFFFFFC;
    private const uint MF_SOURCE_READERF_ERROR = 0x00000001;
    private const uint MF_SOURCE_READERF_ENDOFSTREAM = 0x00000002;

    private static Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd6d-cbfa76f47e15");
    private static Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    private static Guid MF_MT_MPEG2_PROFILE = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    private static Guid MF_MT_DEFAULT_STRIDE = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    private static Guid MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS = new("a634a91c-822b-41b9-a494-4de4643612b0");
    private static Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    private static Guid MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
    private static Guid MFMediaType_Video = new("73646976-0000-0010-8000-00aa00389b71");
    private static Guid MFVideoFormat_RGB32 = new("00000016-0000-0010-8000-00aa00389b71");
    private static Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00aa00389b71");

    private const uint MFVideoInterlace_Progressive = 2;
    private const uint H264_PROFILE_MAIN = 77;

    /// <summary>修正后（偶数尺寸、限制在画面内）的画面裁剪区域。</summary>
    public readonly record struct PixelCrop(int X, int Y, int Width, int Height);

    // ---------------- 公开接口 ----------------

    /// <summary>缩略图取视频播放到第 1 秒处的画面（不足 1 秒的超短视频取能读到的最后一帧）。失败（文件损坏/解码器缺失等）返回 null。</summary>
    public static BitmapSource? GetThumbnailFrame(string path, double atSeconds = 1.0)
    {
        var targetTicks = atSeconds <= 0 ? 0 : (long)Math.Round(atSeconds * TimeSpan.TicksPerSecond);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var hr = MFStartup(MF_VERSION, MFSTARTUP_LITE);
            if (hr < 0)
            {
                return null;
            }

            try
            {
                // 首选启用视频处理（H264→RGB32 自动转换）；个别文件该路径读不到帧，再去掉该属性重试一次
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    IMFSourceReader? firstReader = null;
                    try
                    {
                        firstReader = CreateSourceReader(path, enableVideoProcessing: attempt == 0);
                        var info = ConfigureRgbReader(firstReader);
                        var frame = ReadFrameAt(firstReader, info, targetTicks);
                        if (frame is not null)
                        {
                            return frame;
                        }
                    }
                    catch (Exception ex)
                    {
                        AppLog.Write($"读取视频缩略图（尝试 {attempt + 1}）失败：{path}：{ex.Message}");
                    }
                    finally
                    {
                        Release(firstReader);
                    }
                }

                return null;
            }
            finally
            {
                MFShutdown();
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"读取视频缩略图失败：{path}：{ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 单次顺序解码抽取整条时间轴的胶片缩略图：把 [0, durationSeconds] 等分成 count 段，每段取其中间时刻的那一帧。
    /// 依次返回 count 张图（不足 count 张时调用方可自行补齐）。失败返回空列表。
    /// </summary>
    public static List<BitmapSource> GetTimelineThumbnails(string path, double durationSeconds, int count)
    {
        var result = new List<BitmapSource>();
        if (!File.Exists(path) || durationSeconds <= 0 || count <= 0)
        {
            return result;
        }

        count = Math.Clamp(count, 1, 120);
        var spanTicks = (long)Math.Round(durationSeconds * TimeSpan.TicksPerSecond);
        var targets = new long[count];
        for (var i = 0; i < count; i++)
        {
            targets[i] = (long)Math.Round((i + 0.5) / count * spanTicks);
        }

        try
        {
            var hr = MFStartup(MF_VERSION, MFSTARTUP_LITE);
            if (hr < 0)
            {
                return result;
            }

            try
            {
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    IMFSourceReader? reader = null;
                    try
                    {
                        reader = CreateSourceReader(path, enableVideoProcessing: attempt == 0);
                        var info = ConfigureRgbReader(reader);
                        var list = new List<BitmapSource>();
                        BitmapSource? firstBmp = null;
                        BitmapSource? lastAdded = null;
                        var idx = 0;

                        for (var guard = 0; guard < 400000 && idx < count; guard++)
                        {
                            Check(
                                reader.ReadSample(MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, out _, out var flags, out var timestamp, out var sample),
                                "ReadSample");

                            if ((flags & MF_SOURCE_READERF_ERROR) != 0)
                            {
                                Release(sample);
                                break;
                            }

                            if ((flags & MF_SOURCE_READERF_ENDOFSTREAM) != 0)
                            {
                                Release(sample);
                                break;
                            }

                            if (sample is null)
                            {
                                continue;
                            }

                            try
                            {
                                if (firstBmp is null || timestamp >= targets[idx])
                                {
                                    var bmp = DecodeSampleToBitmap(sample, info);
                                    if (bmp is null)
                                    {
                                        continue;
                                    }

                                    firstBmp ??= bmp;
                                    while (idx < count && timestamp >= targets[idx])
                                    {
                                        list.Add(bmp);
                                        lastAdded = bmp;
                                        idx++;
                                    }
                                }
                            }
                            finally
                            {
                                Release(sample);
                            }
                        }

                        var fill = lastAdded ?? firstBmp;
                        if (fill is not null)
                        {
                            while (idx < count)
                            {
                                list.Add(fill);
                                idx++;
                            }

                            return list;
                        }
                    }
                    catch (Exception ex)
                    {
                        AppLog.Write($"读取时间轴缩略图（尝试 {attempt + 1}）失败：{path}：{ex.Message}");
                    }
                    finally
                    {
                        Release(reader);
                    }
                }

                return result;
            }
            finally
            {
                MFShutdown();
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"读取时间轴缩略图失败：{path}：{ex.Message}");
            return result;
        }
    }

    /// <summary>
    /// 从源视频中截取 [start, end] 时间段，并把画面裁剪为 crop 指定区域，重新编码导出为新的 MP4（30fps、H.264）。
    /// crop 传 null 表示保留整幅画面。progress 回调范围 0~1。
    /// 说明：本机 Media Foundation 的 H.264 硬件编码器对很小的画面尺寸会写出无效数据（实测小于 320×240 时不可靠），
    /// 因此裁剪结果小于 320×240 时会等比放大到至少 320×240 再编码，保证导出的视频可以被正常播放和再次读取。
    /// </summary>
    public static PixelCrop Export(
        string sourcePath,
        string destPath,
        TimeSpan start,
        TimeSpan end,
        PixelCrop? crop,
        Action<double>? progress,
        CancellationToken ct)
    {
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("源视频不存在。", sourcePath);
        }

        const double Fps = 30;
        const uint Bitrate = 6_000_000;
        const int MinOutputWidth = 320;
        const int MinOutputHeight = 240;
        var startTicks = start.Ticks;
        var endTicks = end.Ticks;
        if (endTicks <= startTicks)
        {
            throw new ArgumentException("结束时间必须晚于开始时间。");
        }

        var hr = MFStartup(MF_VERSION, MFSTARTUP_LITE);
        Check(hr, "MFStartup");

        IMFSourceReader? reader = null;
        IMFSinkWriter? writer = null;
        try
        {
            reader = CreateSourceReader(sourcePath);
            var info = ConfigureRgbReader(reader);

            var pixelCrop = NormalizeCrop(crop, info.Width, info.Height);
            var cropW = pixelCrop.Width;
            var cropH = pixelCrop.Height;
            var outW = cropW;
            var outH = cropH;
            if (outW < MinOutputWidth || outH < MinOutputHeight)
            {
                var scale = Math.Max(MinOutputWidth / (double)outW, MinOutputHeight / (double)outH);
                outW = RoundUpToMultipleOf4((int)Math.Ceiling(cropW * scale));
                outH = RoundUpToMultipleOf4((int)Math.Ceiling(cropH * scale));
            }

            var frameSize = PackSize((uint)outW, (uint)outH);
            var frameRate = PackSize((uint)Math.Round(Fps), 1);
            var frameDurTicks = (long)Math.Round(10_000_000.0 / Fps);

            var dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            Check(MFCreateAttributes(out var sinkAttrs, 1), "MFCreateAttributes(sink)");
            Check(sinkAttrs.SetUINT32(ref MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, 1), "sink:hw");
            Check(MFCreateSinkWriterFromURL(destPath, IntPtr.Zero, sinkAttrs, out writer), "MFCreateSinkWriterFromURL");
            Release(sinkAttrs);
            uint streamIndex;

            // 输出类型：H.264（Main Profile），MP4 容器由 Sink Writer 根据 .mp4 扩展名自动选择
            Check(MFCreateMediaType(out var outType), "MFCreateMediaType(out)");
            try
            {
                Check(outType.SetGUID(ref MF_MT_MAJOR_TYPE, ref MFMediaType_Video), "out:major");
                Check(outType.SetGUID(ref MF_MT_SUBTYPE, ref MFVideoFormat_H264), "out:subtype");
                Check(outType.SetUINT64(ref MF_MT_FRAME_SIZE, frameSize), "out:frameSize");
                Check(outType.SetUINT64(ref MF_MT_FRAME_RATE, frameRate), "out:frameRate");
                Check(outType.SetUINT32(ref MF_MT_AVG_BITRATE, Bitrate), "out:bitrate");
                Check(outType.SetUINT32(ref MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive), "out:interlace");
                outType.SetUINT32(ref MF_MT_MPEG2_PROFILE, H264_PROFILE_MAIN);
                Check(writer.AddStream(outType, out streamIndex), "AddStream");

                // 输入类型：RGB32（自下而上）。outType 需要保留到 SetInputMediaType 之后再释放
                Check(MFCreateMediaType(out var inType), "MFCreateMediaType(in)");
                try
                {
                    Check(inType.SetGUID(ref MF_MT_MAJOR_TYPE, ref MFMediaType_Video), "in:major");
                    Check(inType.SetGUID(ref MF_MT_SUBTYPE, ref MFVideoFormat_RGB32), "in:subtype");
                    Check(inType.SetUINT64(ref MF_MT_FRAME_SIZE, frameSize), "in:frameSize");
                    Check(inType.SetUINT64(ref MF_MT_FRAME_RATE, frameRate), "in:frameRate");
                    Check(inType.SetUINT32(ref MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive), "in:interlace");
                    Check(inType.SetUINT64(ref MF_MT_PIXEL_ASPECT_RATIO, PackSize(1, 1)), "in:par");
                    Check(writer.SetInputMediaType(streamIndex, inType, null!), "SetInputMediaType");
                }
                finally
                {
                    Release(inType);
                }
            }
            finally
            {
                Release(outType);
            }

            Check(writer.BeginWriting(), "BeginWriting");
            var cropRowBytes = cropW * 4;
            var cropBytes = cropRowBytes * cropH;
            var cropped = new byte[cropBytes];
            var outRowBytes = outW * 4;
            var frameBytes = (uint)(outRowBytes * outH);
            var needsScale = outW != cropW || outH != cropH;
            var scaledRow = needsScale ? new byte[outRowBytes] : null;
            long outIndex = 0;
            var lastProgress = 0.0;

            while (true)
            {
                ct.ThrowIfCancellationRequested();

                Check(
                    reader.ReadSample(MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, out _, out var flags, out var timestamp, out var sample),
                    "ReadSample");

                if ((flags & MF_SOURCE_READERF_ENDOFSTREAM) != 0)
                {
                    Release(sample);
                    break;
                }

                if ((flags & MF_SOURCE_READERF_ERROR) != 0)
                {
                    Release(sample);
                    throw new InvalidOperationException("读取视频帧时出错。");
                }

                if (sample is null)
                {
                    continue;
                }

                try
                {
                    if (timestamp < startTicks)
                    {
                        continue;
                    }

                    if (timestamp >= endTicks)
                    {
                        break;
                    }

                    GetSampleBuffer(sample, out var srcBuf);
                    try
                    {
                        Check(srcBuf.Lock(out var srcPtr, out _, out var srcLength), "srcBuf.Lock");
                        var srcStride = ResolveBufferStride(info, srcLength);
                        try
                        {
                            // 先按“自上而下”的行序把裁剪区域拷到 cropped
                            for (var y = 0; y < cropH; y++)
                            {
                                var srcRow = pixelCrop.Y + y;
                                if (info.BottomUp)
                                {
                                    srcRow = info.Height - 1 - srcRow;
                                }

                                Marshal.Copy(
                                    IntPtr.Add(srcPtr, srcRow * srcStride + pixelCrop.X * 4),
                                    cropped,
                                    y * cropRowBytes,
                                    cropRowBytes);
                            }
                        }
                        finally
                        {
                            srcBuf.Unlock();
                        }

                        Check(MFCreateMemoryBuffer(frameBytes, out var dstBuf), "MFCreateMemoryBuffer");
                        try
                        {
                            Check(dstBuf.Lock(out var dstPtr, out _, out _), "dstBuf.Lock");
                            try
                            {
                                // 编码器输入 RGB32 为“自下而上”，因此按倒序行写入
                                if (!needsScale)
                                {
                                    for (var y = 0; y < outH; y++)
                                    {
                                        Marshal.Copy(
                                            cropped,
                                            y * outRowBytes,
                                            IntPtr.Add(dstPtr, (outH - 1 - y) * outRowBytes),
                                            outRowBytes);
                                    }
                                }
                                else
                                {
                                    // 最近邻等比放大（小裁剪区域放大到最小可编码尺寸）
                                    for (var ty = 0; ty < outH; ty++)
                                    {
                                        var sy = Math.Min(cropH - 1, (int)((long)ty * cropH / outH));
                                        var srcRowStart = sy * cropRowBytes;
                                        for (var tx = 0; tx < outW; tx++)
                                        {
                                            var sx = Math.Min(cropW - 1, (int)((long)tx * cropW / outW));
                                            var si = srcRowStart + sx * 4;
                                            var di = tx * 4;
                                            scaledRow![di] = cropped[si];
                                            scaledRow[di + 1] = cropped[si + 1];
                                            scaledRow[di + 2] = cropped[si + 2];
                                            scaledRow[di + 3] = cropped[si + 3];
                                        }

                                        Marshal.Copy(scaledRow!, 0, IntPtr.Add(dstPtr, (outH - 1 - ty) * outRowBytes), outRowBytes);
                                    }
                                }
                            }
                            finally
                            {
                                dstBuf.Unlock();
                            }

                            Check(dstBuf.SetCurrentLength(frameBytes), "dstBuf.SetCurrentLength");
                            Check(MFCreateSample(out var outSample), "MFCreateSample");
                            try
                            {
                                Check(outSample.AddBuffer(dstBuf), "AddBuffer");
                                Check(outSample.SetSampleTime(outIndex * frameDurTicks), "SetSampleTime");
                                Check(outSample.SetSampleDuration(frameDurTicks), "SetSampleDuration");
                                Check(writer.WriteSample(streamIndex, outSample), "WriteSample");
                            }
                            finally
                            {
                                Release(outSample);
                            }
                        }
                        finally
                        {
                            Release(dstBuf);
                        }
                    }
                    finally
                    {
                        Release(srcBuf);
                    }

                    outIndex++;
                    var p = Math.Clamp((timestamp - startTicks) / (double)(endTicks - startTicks), 0.0, 1.0);
                    if (p - lastProgress >= 0.01 || p >= 1.0)
                    {
                        lastProgress = p;
                        progress?.Invoke(p);
                    }
                }
                finally
                {
                    Release(sample);
                }
            }

            if (outIndex == 0)
            {
                throw new InvalidOperationException("所选时间段内没有读到任何画面，请调整时间范围。");
            }

            progress?.Invoke(1.0);
            Check(writer.Finalize_(), "Finalize");

            // 导出后自检：能被正常解码才算成功（防止个别显卡编码器写出无效视频）
            if (GetThumbnailFrame(destPath) is null)
            {
                throw new InvalidOperationException("导出失败：当前电脑的视频编码器无法处理这个画面尺寸，请把裁剪区域调大一些后再试。");
            }

            return pixelCrop;
        }
        catch
        {
            try
            {
                if (File.Exists(destPath))
                {
                    File.Delete(destPath);
                }
            }
            catch
            {
                // 忽略清理失败。
            }

            throw;
        }
        finally
        {
            Release(writer);
            Release(reader);
            MFShutdown();
        }
    }

    private static int RoundUpToMultipleOf4(int value) => (value + 3) & ~3;

    public static PixelCrop NormalizeCrop(PixelCrop? crop, int width, int height)
    {
        var x = 0;
        var y = 0;
        var w = width;
        var h = height;
        if (crop.HasValue)
        {
            x = Math.Clamp(crop.Value.X, 0, Math.Max(0, width - 2));
            y = Math.Clamp(crop.Value.Y, 0, Math.Max(0, height - 2));
            w = Math.Clamp(crop.Value.Width, 2, width - x);
            h = Math.Clamp(crop.Value.Height, 2, height - y);
        }

        // H.264 需要偶数宽高
        w &= ~1;
        h &= ~1;
        if (w < 16 || h < 16)
        {
            throw new ArgumentException("裁剪区域太小（至少需要 16×16）。");
        }

        x = Math.Min(x, width - w);
        y = Math.Min(y, height - h);
        return new PixelCrop(x, y, w, h);
    }

    // ---------------- 内部实现 ----------------

    private sealed class ReaderInfo
    {
        public int Width;
        public int Height;
        public int Stride;
        public bool BottomUp;
    }

    private static IMFSourceReader CreateSourceReader(string path, bool enableVideoProcessing = true)
    {
        if (!enableVideoProcessing)
        {
            Check(MFCreateSourceReaderFromURL(path, null, out var plainReader), "MFCreateSourceReaderFromURL");
            return plainReader;
        }

        Check(MFCreateAttributes(out var attrs, 1), "MFCreateAttributes");
        try
        {
            Check(attrs.SetUINT32(ref MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, 1), "set video processing");
            Check(MFCreateSourceReaderFromURL(path, attrs, out var reader), "MFCreateSourceReaderFromURL");
            return reader;
        }
        finally
        {
            Release(attrs);
        }
    }

    private static ReaderInfo ConfigureRgbReader(IMFSourceReader reader)
    {
        // 先读原生类型拿宽高，便于给输出类型声明默认 stride
        uint nativeW = 0;
        uint nativeH = 0;
        if (reader.GetNativeMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, out var nativeType) >= 0 && nativeType is not null)
        {
            try
            {
                if (nativeType.GetUINT64(ref MF_MT_FRAME_SIZE, out var fs) >= 0)
                {
                    nativeW = (uint)(fs >> 32);
                    nativeH = (uint)(fs & 0xFFFFFFFF);
                }
            }
            finally
            {
                Release(nativeType);
            }
        }

        Check(MFCreateMediaType(out var type), "MFCreateMediaType");
        try
        {
            Check(type.SetGUID(ref MF_MT_MAJOR_TYPE, ref MFMediaType_Video), "major");
            Check(type.SetGUID(ref MF_MT_SUBTYPE, ref MFVideoFormat_RGB32), "subtype");
            var hrSet = reader.SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, IntPtr.Zero, type);
            if (hrSet < 0)
            {
                // 有些视频处理器对带 stride 预设的类型敏感：清掉后重试
                type.DeleteItem(ref MF_MT_DEFAULT_STRIDE);
                hrSet = reader.SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, IntPtr.Zero, type);
            }

            Check(hrSet, "SetCurrentMediaType(RGB32)");
        }
        finally
        {
            Release(type);
        }

        Check(reader.GetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, out var cur), "GetCurrentMediaType");
        try
        {
            Check(cur.GetUINT64(ref MF_MT_FRAME_SIZE, out var fs), "GetUINT64(frame size)");
            var info = new ReaderInfo
            {
                Width = (int)(fs >> 32),
                Height = (int)(fs & 0xFFFFFFFF)
            };

            var hasStride = cur.GetUINT32(ref MF_MT_DEFAULT_STRIDE, out var strideRaw) >= 0;
            var stride = hasStride ? unchecked((int)strideRaw) : info.Width * 4;
            if (stride == 0)
            {
                stride = info.Width * 4;
            }

            info.Stride = stride;
            info.BottomUp = stride < 0;
            return info;
        }
        finally
        {
            Release(cur);
        }
    }

    /// <summary>
    /// 解码读取视频到 targetTicks 时刻的那一帧；如果视频比目标时间短（提前读完），返回能读到的最后一帧。
    /// 一帧都读不出来（文件损坏/编码无效）时返回 null。
    /// </summary>
    private static BitmapSource? ReadFrameAt(IMFSourceReader reader, ReaderInfo info, long targetTicks)
    {
        BitmapSource? fallback = null;
        for (var guard = 0; guard < 1200; guard++)
        {
            Check(
                reader.ReadSample(MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, out _, out var flags, out var timestamp, out var sample),
                "ReadSample");

            if ((flags & MF_SOURCE_READERF_ERROR) != 0)
            {
                Release(sample);
                return fallback;
            }

            if ((flags & MF_SOURCE_READERF_ENDOFSTREAM) != 0)
            {
                Release(sample);
                return fallback;
            }

            if (sample is null)
            {
                continue;
            }

            try
            {
                var bmp = DecodeSampleToBitmap(sample, info);
                if (bmp is null)
                {
                    continue;
                }

                if (timestamp >= targetTicks)
                {
                    return bmp;
                }

                fallback = bmp;
            }
            finally
            {
                Release(sample);
            }
        }

        return fallback;
    }

    private static BitmapSource? DecodeSampleToBitmap(IMFSample sample, ReaderInfo info)
    {
        GetSampleBuffer(sample, out var buf);
        try
        {
            Check(buf.Lock(out var ptr, out _, out var currentLength), "Lock");
            try
            {
                var w = info.Width;
                var h = info.Height;
                var rowBytes = w * 4;
                var stride = ResolveBufferStride(info, currentLength);

                var pixels = new byte[rowBytes * h];
                for (var y = 0; y < h; y++)
                {
                    var srcRow = info.BottomUp ? h - 1 - y : y;
                    Marshal.Copy(IntPtr.Add(ptr, srcRow * stride), pixels, y * rowBytes, rowBytes);
                }

                var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, rowBytes);
                bmp.Freeze();
                return bmp;
            }
            finally
            {
                buf.Unlock();
            }
        }
        finally
        {
            Release(buf);
        }
    }

    /// <summary>
    /// 计算一帧 RGB32 缓冲区的真实行跨度（字节）。某些宽度（如 792）下 Media Foundation 报告的 stride 比实际缓冲区行跨度小，
    /// 直接按报告值逐行拷贝会让画面逐行错位（出现斜纹/白线），所以优先按缓冲区实际长度推算真实跨度。
    /// </summary>
    private static int ResolveBufferStride(ReaderInfo info, uint currentLength)
    {
        var rowBytes = info.Width * 4;
        var reported = Math.Abs(info.Stride);
        if (reported < rowBytes)
        {
            reported = rowBytes;
        }

        if (currentLength > 0 && info.Height > 0)
        {
            var len = (long)currentLength;
            var h = (long)info.Height;
            if (len == (long)rowBytes * h)
            {
                return rowBytes;
            }

            if (len % h == 0)
            {
                var candidate = len / h;
                if (candidate >= rowBytes)
                {
                    return (int)candidate;
                }
            }

            if (h > 1 && len >= rowBytes && (len - rowBytes) % (h - 1) == 0)
            {
                var candidate2 = (len - rowBytes) / (h - 1);
                if (candidate2 >= rowBytes)
                {
                    return (int)candidate2;
                }
            }
        }

        return reported;
    }

    private static ulong PackSize(uint high, uint low) => ((ulong)high << 32) | low;

    private static void GetSampleBuffer(IMFSample sample, out IMFMediaBuffer buf)
    {
        var hr = sample.GetBufferByIndex(0, out var b);
        if (hr >= 0 && b is not null)
        {
            buf = b;
            return;
        }

        Check(sample.ConvertToContiguousBuffer(out var b2), "ConvertToContiguousBuffer");
        buf = b2!;
    }

    private static void Check(int hr, string what)
    {
        if (hr < 0)
        {
            throw new COMException($"{what} 失败 (HRESULT 0x{hr:X8})", hr);
        }
    }

    private static void Release(object? comObject)
    {
        if (comObject is not null && Marshal.IsComObject(comObject))
        {
            try
            {
                Marshal.ReleaseComObject(comObject);
            }
            catch
            {
                // 忽略释放异常。
            }
        }
    }

    // ---------------- Media Foundation COM 互操作 ----------------

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt;
        public ushort r1;
        public ushort r2;
        public ushort r3;
        public long v1;
        public long v2;
    }

    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFAttributes
    {
        [PreserveSig] int GetItem(ref Guid guidKey, out IntPtr pValue);
        [PreserveSig] int GetItemType(ref Guid guidKey, out uint pType);
        [PreserveSig] int CompareItem(ref Guid guidKey, IntPtr value);
        [PreserveSig] int Compare(IMFAttributes? pTheirs, uint matchType, out int pbResult);
        [PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);
        [PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);
        [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
        [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
        [PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);
        [PreserveSig] int GetString(ref Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
        [PreserveSig] int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
        [PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
        [PreserveSig] int GetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
        [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
        [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int SetItem(ref Guid guidKey, IntPtr value);
        [PreserveSig] int DeleteItem(ref Guid guidKey);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue);
        [PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue);
        [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
        [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
        [PreserveSig] int SetString(ref Guid guidKey, IntPtr wszValue);
        [PreserveSig] int SetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize);
        [PreserveSig] int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount(out uint pcItems);
        [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, out IntPtr pValue);
        [PreserveSig] int CopyAllItems(IMFAttributes pDest);
    }

    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaType : IMFAttributes
    {
    }

    [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaBuffer
    {
        [PreserveSig] int Lock(out IntPtr ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength);
        [PreserveSig] int Unlock();
        [PreserveSig] int GetCurrentLength(out uint pcbCurrentLength);
        [PreserveSig] int SetCurrentLength(uint cbCurrentLength);
        [PreserveSig] int GetMaxLength(out uint pcbMaxLength);
    }

    // 注意：C# 内置 COM 互操作不会为“继承的 ComImport 接口”做 vtable 偏移，
    // 因此 IMFSample 必须把 IMFAttributes 的 30 个方法按顺序完整展开声明，再声明自己的方法。
    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSample
    {
        [PreserveSig] int GetItem(ref Guid guidKey, out IntPtr pValue);
        [PreserveSig] int GetItemType(ref Guid guidKey, out uint pType);
        [PreserveSig] int CompareItem(ref Guid guidKey, IntPtr value);
        [PreserveSig] int Compare(IMFAttributes? pTheirs, uint matchType, out int pbResult);
        [PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);
        [PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);
        [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
        [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
        [PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);
        [PreserveSig] int GetString(ref Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
        [PreserveSig] int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
        [PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
        [PreserveSig] int GetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
        [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
        [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int SetItem(ref Guid guidKey, IntPtr value);
        [PreserveSig] int DeleteItem(ref Guid guidKey);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue);
        [PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue);
        [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
        [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
        [PreserveSig] int SetString(ref Guid guidKey, IntPtr wszValue);
        [PreserveSig] int SetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize);
        [PreserveSig] int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount(out uint pcItems);
        [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, out IntPtr pValue);
        [PreserveSig] int CopyAllItems(IMFAttributes pDest);

        [PreserveSig] int GetSampleFlags(out uint pdwSampleFlags);
        [PreserveSig] int SetSampleFlags(uint dwSampleFlags);
        [PreserveSig] int GetSampleTime(out long phnsSampleTime);
        [PreserveSig] int SetSampleTime(long hnsSampleTime);
        [PreserveSig] int GetSampleDuration(out long phnsSampleDuration);
        [PreserveSig] int SetSampleDuration(long hnsSampleDuration);
        [PreserveSig] int GetBufferCount(out uint pdwBufferCount);
        [PreserveSig] int GetBufferByIndex(uint dwIndex, out IMFMediaBuffer ppBuffer);
        [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer? ppBuffer);
        [PreserveSig] int AddBuffer(IMFMediaBuffer pBuffer);
        [PreserveSig] int RemoveBufferByIndex(uint dwIndex);
        [PreserveSig] int RemoveAllBuffers();
        [PreserveSig] int GetTotalLength(out uint pcbTotalLength);
        [PreserveSig] int CopyToBuffer(IMFMediaBuffer pBuffer);
    }

    [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSourceReader
    {
        [PreserveSig] int GetStreamSelection(uint dwStreamIndex, [MarshalAs(UnmanagedType.Bool)] out bool pfSelected);
        [PreserveSig] int SetStreamSelection(uint dwStreamIndex, [MarshalAs(UnmanagedType.Bool)] bool fSelected);
        [PreserveSig] int GetNativeMediaType(uint dwStreamIndex, uint dwMediaTypeIndex, out IMFMediaType? ppMediaType);
        [PreserveSig] int GetCurrentMediaType(uint dwStreamIndex, out IMFMediaType ppMediaType);
        [PreserveSig] int SetCurrentMediaType(uint dwStreamIndex, IntPtr pdwReserved, IMFMediaType? pMediaType);
        [PreserveSig] int SetCurrentPosition(ref Guid guidTimeFormat, ref PROPVARIANT varPosition);
        [PreserveSig] int ReadSample(uint dwStreamIndex, uint dwControlFlags, out uint pdwActualStreamIndex, out uint pdwStreamFlags, out long pllTimestamp, out IMFSample? ppSample);
        [PreserveSig] int Flush(uint dwStreamIndex);
        [PreserveSig] int GetServiceForStream(uint dwStreamIndex, ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
        [PreserveSig] int GetPresentationAttribute(uint dwStreamIndex, ref Guid guidAttribute, out PROPVARIANT pvarAttribute);
    }

    [ComImport, Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSinkWriter
    {
        [PreserveSig] int AddStream(IMFMediaType pTargetMediaType, out uint pdwStreamIndex);
        [PreserveSig] int SetInputMediaType(uint dwStreamIndex, IMFMediaType pInputMediaType, IMFAttributes? pEncodingParameters);
        [PreserveSig] int BeginWriting();
        [PreserveSig] int WriteSample(uint dwStreamIndex, IMFSample pSample);
        [PreserveSig] int SendStreamTick(uint dwStreamIndex, long llTimestamp);
        [PreserveSig] int PlaceMarker(uint dwStreamIndex, IntPtr pvContext);
        [PreserveSig] int NotifyEndOfSegment(uint dwStreamIndex);
        [PreserveSig] int Flush(uint dwStreamIndex);
        [PreserveSig] int Finalize_();
        [PreserveSig] int GetServiceForStream(uint dwStreamIndex, ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
        [PreserveSig] int GetStatistics(uint dwStreamIndex, IntPtr pStats);
    }

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFStartup(uint version, uint dwFlags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFShutdown();

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateAttributes(out IMFAttributes ppMFAttributes, uint cInitialSize);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateMediaType(out IMFMediaType ppMFType);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateMemoryBuffer(uint cbMaxLength, out IMFMediaBuffer ppBuffer);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateSample(out IMFSample ppIMFSample);

    [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int MFCreateSourceReaderFromURL([MarshalAs(UnmanagedType.LPWStr)] string pwszURL, IMFAttributes? pAttributes, out IMFSourceReader ppSourceReader);

    [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int MFCreateSinkWriterFromURL([MarshalAs(UnmanagedType.LPWStr)] string pwszOutputURL, IntPtr pByteStream, IMFAttributes? pAttributes, out IMFSinkWriter ppSinkWriter);
}
