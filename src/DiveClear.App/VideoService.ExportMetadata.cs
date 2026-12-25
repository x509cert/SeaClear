using System.IO;

namespace DiveClear.App;

public static partial class VideoService
{
    internal static async Task<VideoInfo> CheckExportVideoMetadataAsync(VideoInfo video, string path,
        int rotationDegrees, long frames, CancellationToken token = default)
    {
        var actual = await ProbeAsync(path, token);
        int width = rotationDegrees % 180 == 0 ? video.Width : video.Height;
        int height = rotationDegrees % 180 == 0 ? video.Height : video.Width;
        if (actual.Width != width || actual.Height != height || Math.Abs(actual.FrameRate - video.FrameRate) > 0.0001
            || actual.FrameCount is { } count && count != frames
            || Math.Abs(actual.DurationSeconds - frames / video.FrameRate) > Math.Max(0.01, 1 / video.FrameRate))
            throw new VideoEncoderException("Export metadata: video dimensions, duration, frame rate or frame count changed. No output was accepted.");
        return actual;
    }

    private static async Task CheckExportMetadataAsync(VideoInfo video, string path, int rotationDegrees,
        long frames, AudioExport? sourceAudio, VideoExportOptions options, CancellationToken token)
    {
        try
        {
            var actual = await CheckExportVideoMetadataAsync(video, path, rotationDegrees, frames, token);
            if (actual.Codec != (options.Format == VideoExportFormat.Hevc ? "hevc" : "h264"))
                throw new VideoEncoderException("Export metadata: the encoded video codec does not match the selected format.");
            bool lossless = options.Format == VideoExportFormat.Lossless;
            var audio = await ReadAudioExportAsync(path, token, lossless);
            if (sourceAudio is null ? audio is not null
                : audio is null || audio.CodecName != (lossless ? sourceAudio.Codec : "aac")
                    || audio.SampleRate != (lossless ? sourceAudio.SampleRate : AacSampleRate(sourceAudio.SampleRate))
                    || audio.Channels != sourceAudio.Channels
                    || sourceAudio.Layout.Length > 0 && audio.Layout != sourceAudio.Layout)
                throw new VideoEncoderException("Export metadata: the audio stream format changed or is missing.");
            if (audio is not null)
            {
                if (!(audio.DurationSeconds > 0) || audio.DurationSeconds > video.EditedDurationSeconds + 0.1)
                    throw new VideoEncoderException("Export metadata: the audio duration is invalid.");
                if (sourceAudio!.DurationSeconds > 0)
                {
                    double start = video.AudioStartSeconds, end = start + video.EditedDurationSeconds;
                    double expectedDuration = Math.Max(0, Math.Min(sourceAudio.StartSeconds + sourceAudio.DurationSeconds, end)
                        - Math.Max(sourceAudio.StartSeconds, start));
                    if (audio.DurationSeconds < expectedDuration - 0.1
                        || !sourceAudio.DurationIsMinimum && audio.DurationSeconds > expectedDuration + 0.1)
                        throw new VideoEncoderException("Export metadata: the audio duration does not match the retained source.");
                }
            }
            token.ThrowIfCancellationRequested();
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            throw new VideoEncoderException($"Export metadata could not be checked: {ex.Message}");
        }
    }
}
