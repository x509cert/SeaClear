using System.IO;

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

    private static async Task VerifyCompressedExportAsync(VideoInfo video, string path, int rotationDegrees,
        long frames, AudioExport? sourceAudio, VideoExportOptions options, Action<double> progress, CancellationToken token)
    {
        try
        {
            var actual = await ProbeExportVideoAsync(video, path, rotationDegrees, frames, token);
            if (actual.Codec != (options.Format == VideoExportFormat.Hevc ? "hevc" : "h264"))
                throw new VideoEncoderException("Export verification: the encoded video codec does not match the selected format.");
            var audio = await ReadAudioExportAsync(path, token);
            if (sourceAudio is null ? audio is not null
                : audio is null || audio.CodecName != "aac" || audio.SampleRate != AacSampleRate(sourceAudio.SampleRate)
                    || audio.Channels != sourceAudio.Channels
                    || sourceAudio.Layout.Length > 0 && audio.Layout != sourceAudio.Layout)
                throw new VideoEncoderException("Export verification: the compressed audio stream format changed or is missing.");
            if (audio is not null)
            {
                if (!(audio.DurationSeconds > 0) || audio.DurationSeconds > video.EditedDurationSeconds + 0.1)
                    throw new VideoEncoderException("Export verification: the compressed audio duration is invalid.");
                if (sourceAudio!.DurationSeconds > 0)
                {
                    double expectedDuration = Math.Max(0, Math.Min(sourceAudio.StartSeconds + sourceAudio.DurationSeconds, video.EndSeconds)
                        - Math.Max(sourceAudio.StartSeconds, video.TrimStartSeconds));
                    if (Math.Abs(audio.DurationSeconds - expectedDuration) > 0.1)
                        throw new VideoEncoderException("Export verification: the compressed audio duration does not match the retained source.");
                }
            }
            if (options.Verification == VideoVerificationMode.MetadataOnly)
            {
                token.ThrowIfCancellationRequested();
                progress(1);
                return;
            }
            progress(0.05);
            if (options.Verification == VideoVerificationMode.Full)
            {
                long expectedBytes = checked(frames * video.Width * video.Height * 4);
                var decoded = await HashDecodedVideoAsync(path, rotationDegrees, token,
                    bytes => progress(0.05 + 0.85 * Math.Min(1, (double)bytes / expectedBytes)));
                if (decoded.Bytes != expectedBytes)
                    throw new VideoEncoderException("Export verification: the complete compressed video did not decode to the expected frame count.");
                if (audio is not null && (await AudioHashAsync(path, audio, null, token)).Bytes == 0)
                    throw new VideoEncoderException("Export verification: the compressed audio could not be decoded.");
            }
            else
            {
                var indices = QuickFrameIndices(frames);
                int completed = 0;
                await VerifyFrameSamplesAsync(video, path, rotationDegrees, indices, null,
                    () => progress(0.05 + 0.85 * ++completed / indices.Count), token);
                if (audio is not null)
                {
                    double duration = Math.Min(video.EditedDurationSeconds, audio.DurationSeconds);
                    var starts = AudioSampleStarts(duration, audio.SampleRate);
                    if ((await AudioSampleHashAsync(path, audio, null, starts, duration, token)).Bytes == 0)
                        throw new VideoEncoderException("Export verification: selected compressed audio segments could not be decoded.");
                }
            }
            token.ThrowIfCancellationRequested();
            progress(1);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            throw new VideoEncoderException($"Compressed output could not be verified: {ex.Message}");
        }
    }
}
