namespace DiveClear.App;

public static partial class VideoService
{
    internal static bool IsExportResolutionAvailable(VideoInfo video, VideoExportResolution resolution)
        => resolution == VideoExportResolution.Original || ExportScale(video.Width, video.Height, resolution) <= 1;

    internal static VideoInfo SizeForExport(VideoInfo video, VideoExportResolution resolution)
    {
        var (width, height) = FitDimensions(video.Width, video.Height, resolution);
        return (width, height) == (video.Width, video.Height) ? video : video with { Width = width, Height = height };
    }

    internal static (int Width, int Height) FitDimensions(int width, int height, VideoExportResolution resolution)
    {
        double scale = resolution == VideoExportResolution.Original ? 1 : ExportScale(width, height, resolution);
        if (scale >= 1) return (width, height);
        return (Math.Min(width, Math.Max(1, (int)Math.Round(width * scale / 2) * 2)),
            Math.Min(height, Math.Max(1, (int)Math.Round(height * scale / 2) * 2)));
    }

    private static double ExportScale(int width, int height, VideoExportResolution resolution)
    {
        var (longEdge, shortEdge) = resolution switch
        {
            VideoExportResolution.Uhd4K => (3840, 2160),
            VideoExportResolution.FullHd1080 => (1920, 1080),
            VideoExportResolution.Hd720 => (1280, 720),
            _ => throw new ArgumentOutOfRangeException(nameof(resolution))
        };
        return Math.Min((double)longEdge / Math.Max(width, height), (double)shortEdge / Math.Min(width, height));
    }

    /// <summary>The software encoder, or a hardware encoder in the order an export tries them.</summary>
    internal enum VideoEncoder { Software, Nvenc, QuickSync, Amf, MediaFoundation }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(VideoEncoder, VideoExportFormat), bool> hardwareEncoderResults = new();

    /// <summary>
    /// Hardware encoders worth trying for this format, in order. An encoder that failed for a format without ever
    /// succeeding in it this session is left out, so later exports do not repeat a failed start. One that has worked
    /// stays in, because its failures (such as a busy encoder) can be temporary.
    /// </summary>
    internal static VideoEncoder[] HardwareEncoderCandidates(VideoExportFormat format, bool oddDimensions)
    {
        // Only NVENC encodes lossless RGB, or the 4:4:4 frames that odd dimensions need.
        VideoEncoder[] encoders = format == VideoExportFormat.Lossless || oddDimensions
            ? [VideoEncoder.Nvenc]
            : [VideoEncoder.Nvenc, VideoEncoder.QuickSync, VideoEncoder.Amf, VideoEncoder.MediaFoundation];
        return Array.FindAll(encoders, encoder => !hardwareEncoderResults.TryGetValue((encoder, format), out bool worked) || worked);
    }

    internal static void RecordHardwareEncoder(VideoEncoder encoder, VideoExportFormat format, bool worked)
    {
        if (worked)
            hardwareEncoderResults[(encoder, format)] = true;
        else
            hardwareEncoderResults.TryAdd((encoder, format), false);
    }

    /// <summary>Test hook: forgets which hardware encoders worked or failed.</summary>
    internal static void ResetHardwareEncoders() => hardwareEncoderResults.Clear();

    internal static string EncoderLabel(VideoEncoder encoder, VideoExportFormat format)
    {
        string codec = format switch
        {
            VideoExportFormat.H264 => " H.264",
            VideoExportFormat.Hevc => " HEVC",
            _ => ""
        };
        return encoder switch
        {
            VideoEncoder.Nvenc => "NVIDIA NVENC" + codec,
            VideoEncoder.QuickSync => "Intel Quick Sync" + codec,
            VideoEncoder.Amf => "AMD AMF" + codec,
            VideoEncoder.MediaFoundation => "Media Foundation" + codec,
            _ => format switch
            {
                VideoExportFormat.H264 => "software libx264",
                VideoExportFormat.Hevc => "software libx265",
                _ => "software libx264rgb"
            }
        };
    }

    internal static string[] EncoderArguments(VideoExportFormat format, VideoEncoder encoder, bool oddDimensions)
    {
        if (format == VideoExportFormat.Lossless)
            return encoder == VideoEncoder.Nvenc
                ? ["-c:v", "h264_nvenc", "-preset", "p1", "-tune", "lossless", "-rc", "constqp", "-qp", "0",
                    "-rc-lookahead", "0", "-bf", "0", "-profile:v", "high444p", "-pix_fmt", "gbrp"]
                : ["-c:v", "libx264rgb", "-preset", "fast", "-crf", "0", "-pix_fmt", "bgr0"];
        bool hevc = format == VideoExportFormat.Hevc;
        string pixelFormat = oddDimensions ? "yuv444p" : "yuv420p";
        // Each hardware encoder targets constant quality near the software encoders' CRF 18 (H.264) and 20 (HEVC).
        string quality = hevc ? "20" : "18";
        return encoder switch
        {
            VideoEncoder.Nvenc => ["-c:v", hevc ? "hevc_nvenc" : "h264_nvenc",
                "-preset", "p5", "-tune", "hq", "-rc", "vbr", "-cq", quality, "-b:v", "0", "-pix_fmt", pixelFormat],
            VideoEncoder.QuickSync => ["-c:v", hevc ? "hevc_qsv" : "h264_qsv",
                "-preset", "medium", "-global_quality", quality, "-pix_fmt", "nv12"],
            VideoEncoder.Amf => ["-c:v", hevc ? "hevc_amf" : "h264_amf",
                "-quality", "quality", "-rc", "cqp", "-qp_i", quality, "-qp_p", quality, "-pix_fmt", "nv12"],
            // Media Foundation reaches vendor encoders that have no dedicated FFmpeg encoder, such as Qualcomm's on ARM64.
            VideoEncoder.MediaFoundation => ["-c:v", hevc ? "hevc_mf" : "h264_mf",
                "-hw_encoding", "1", "-rate_control", "quality", "-quality", "85", "-pix_fmt", "nv12"],
            _ => hevc
                ? ["-c:v", "libx265", "-preset", "medium", "-crf", "20", "-pix_fmt", pixelFormat, "-x265-params", "log-level=error"]
                : ["-c:v", "libx264", "-preset", "medium", "-crf", "18", "-pix_fmt", pixelFormat]
        };
    }

    private static int AacSampleRate(int sourceRate)
        => new[] { 8000, 11025, 12000, 16000, 22050, 24000, 32000, 44100, 48000 }
            .OrderBy(rate => Math.Abs((long)rate - sourceRate)).First();

}
