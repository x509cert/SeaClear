namespace DiveClear.App;

public static partial class VideoService
{
    internal static bool IsExportResolutionAvailable(VideoInfo video, VideoExportResolution resolution)
        => resolution == VideoExportResolution.Original || ExportScale(video, resolution) <= 1;

    internal static VideoInfo SizeForExport(VideoInfo video, VideoExportResolution resolution)
    {
        if (resolution == VideoExportResolution.Original)
            return video;
        double scale = ExportScale(video, resolution);
        if (scale >= 1)
            return video;
        return video with
        {
            Width = Math.Min(video.Width, Math.Max(1, (int)Math.Round(video.Width * scale / 2) * 2)),
            Height = Math.Min(video.Height, Math.Max(1, (int)Math.Round(video.Height * scale / 2) * 2))
        };
    }

    private static double ExportScale(VideoInfo video, VideoExportResolution resolution)
    {
        var (longEdge, shortEdge) = resolution switch
        {
            VideoExportResolution.Uhd4K => (3840, 2160),
            VideoExportResolution.FullHd1080 => (1920, 1080),
            VideoExportResolution.Hd720 => (1280, 720),
            _ => throw new ArgumentOutOfRangeException(nameof(resolution))
        };
        return Math.Min((double)longEdge / Math.Max(video.Width, video.Height),
            (double)shortEdge / Math.Min(video.Width, video.Height));
    }

    private static string[] EncoderArguments(VideoExportFormat format, bool hardware, bool oddDimensions)
    {
        if (format == VideoExportFormat.Lossless)
            return hardware
                ? ["-c:v", "h264_nvenc", "-preset", "p1", "-tune", "lossless", "-rc", "constqp", "-qp", "0",
                    "-rc-lookahead", "0", "-bf", "0", "-profile:v", "high444p", "-pix_fmt", "gbrp"]
                : ["-c:v", "libx264rgb", "-preset", "fast", "-crf", "0", "-pix_fmt", "bgr0"];
        string pixelFormat = oddDimensions ? "yuv444p" : "yuv420p";
        if (hardware)
            return ["-c:v", format == VideoExportFormat.Hevc ? "hevc_nvenc" : "h264_nvenc",
                "-preset", "p5", "-tune", "hq", "-rc", "vbr", "-cq", format == VideoExportFormat.Hevc ? "20" : "18",
                "-b:v", "0", "-pix_fmt", pixelFormat];
        return format == VideoExportFormat.Hevc
            ? ["-c:v", "libx265", "-preset", "medium", "-crf", "20", "-pix_fmt", pixelFormat, "-x265-params", "log-level=error"]
            : ["-c:v", "libx264", "-preset", "medium", "-crf", "18", "-pix_fmt", pixelFormat];
    }

    private static int AacSampleRate(int sourceRate)
        => new[] { 8000, 11025, 12000, 16000, 22050, 24000, 32000, 44100, 48000 }
            .OrderBy(rate => Math.Abs((long)rate - sourceRate)).First();

}
