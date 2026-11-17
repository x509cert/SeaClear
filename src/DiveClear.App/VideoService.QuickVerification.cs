using System.IO;
using System.IO.Hashing;

namespace DiveClear.App;

public static partial class VideoService
{
    internal static SortedSet<long> QuickFrameIndices(long frames)
    {
        if (frames < 1)
            throw new ArgumentOutOfRangeException(nameof(frames));
        SortedSet<long> indices = [0, (frames - 1) / 2, frames - 1];
        while (indices.Count < Math.Min(7, frames))
            indices.Add(Random.Shared.NextInt64(frames));
        return indices;
    }

    internal static string QuickFrameHash(ReadOnlySpan<byte> pixels)
        => "CRC64=" + Convert.ToHexString(Crc64.Hash(pixels));

    private static async Task VerifyQuickExportAsync(VideoInfo video, string path, int rotationDegrees, long frames,
        IReadOnlyDictionary<long, string> samples, AudioExport? audio, Action<double> progress, CancellationToken token,
        string? audioFilter = null)
    {
        try
        {
            double videoSteps = samples.Count + 1, total = videoSteps + 1 + (audio is null ? 0 : 2);
            await VerifyQuickVideoAsync(video, path, rotationDegrees, frames, samples,
                fraction => progress(fraction * videoSteps / total), token);
            var actualAudio = await ReadAudioExportAsync(path, token);
            if (audio is null ? actualAudio is not null
                : actualAudio is null || actualAudio.Codec != audio.Codec
                    || actualAudio.SampleRate != audio.SampleRate || actualAudio.Channels != audio.Channels
                    || audio.Layout.Length > 0 && actualAudio.Layout != audio.Layout)
                throw new VideoEncoderException("Quick verification: the exported audio stream format changed. No output was accepted.");
            progress((videoSteps + 1) / total);
            if (audio is not null)
            {
                double duration = actualAudio!.DurationSeconds is > 0 and < double.PositiveInfinity
                    ? Math.Min(video.EditedDurationSeconds, actualAudio.DurationSeconds) : video.EditedDurationSeconds;
                var starts = AudioSampleStarts(duration, audio.SampleRate);
                var expected = await AudioSampleHashAsync(video.Path, audio, video, starts, duration, token, audioFilter);
                progress((videoSteps + 2) / total);
                var actual = await AudioSampleHashAsync(path, audio, null, starts, duration, token);
                if (expected.Bytes == 0 || actual.Bytes != expected.Bytes || actual.Hash != expected.Hash)
                    throw new VideoEncoderException("Quick verification: selected decoded audio samples did not match. No output was accepted.");
            }
            token.ThrowIfCancellationRequested();
            progress(1);
        }
        catch (InvalidDataException ex)
        {
            throw new VideoEncoderException($"Quick verification could not read the exported samples: {ex.Message}");
        }
    }

    internal static async Task VerifyQuickVideoAsync(VideoInfo video, string path, int rotationDegrees, long frames,
        IReadOnlyDictionary<long, string> samples, Action<double>? progress = null, CancellationToken token = default)
    {
        if (frames < 1 || samples.Count == 0 || !samples.ContainsKey(0) || !samples.ContainsKey(frames - 1)
            || samples.Keys.Any(index => index < 0 || index >= frames))
            throw new ArgumentException("Quick verification requires valid first and last frame references.", nameof(samples));
        await ProbeExportVideoAsync(video, path, rotationDegrees, frames, token);
        int completed = 1;
        progress?.Invoke((double)completed / (samples.Count + 1));
        await VerifyFrameSamplesAsync(video, path, rotationDegrees, samples.Keys, samples,
            () => progress?.Invoke((double)++completed / (samples.Count + 1)), token);
    }

    private static async Task<VideoInfo> ProbeExportVideoAsync(VideoInfo video, string path, int rotationDegrees,
        long frames, CancellationToken token)
    {
        var actual = await ProbeAsync(path, token);
        int width = rotationDegrees % 180 == 0 ? video.Width : video.Height;
        int height = rotationDegrees % 180 == 0 ? video.Height : video.Width;
        if (actual.Width != width || actual.Height != height || Math.Abs(actual.FrameRate - video.FrameRate) > 0.0001
            || actual.FrameCount is { } count && count != frames
            || Math.Abs(actual.DurationSeconds - frames / video.FrameRate) > Math.Max(0.01, 1 / video.FrameRate))
            throw new VideoEncoderException("Export verification: video dimensions, duration, frame rate or frame count changed. No output was accepted.");
        return actual;
    }

    private static async Task VerifyFrameSamplesAsync(VideoInfo video, string path, int rotationDegrees,
        IEnumerable<long> indices, IReadOnlyDictionary<long, string>? samples, Action progress, CancellationToken token)
    {
        List<List<long>> groups = [];
        foreach (long index in indices.Order())
        {
            if (groups.Count == 0 || index - groups[^1][^1] > video.FrameRate * 2)
                groups.Add([]);
            groups[^1].Add(index);
        }
        foreach (var group in groups)
            await VerifyQuickFrameGroupAsync(video, path, rotationDegrees, group, samples,
                progress, token);
    }

    private static async Task VerifyQuickFrameGroupAsync(VideoInfo video, string path, int rotationDegrees,
        List<long> indices, IReadOnlyDictionary<long, string>? samples, Action progress, CancellationToken token)
    {
        string inverse = rotationDegrees switch
        {
            90 => "transpose=cclock",
            180 => "hflip,vflip",
            270 => "transpose=clock",
            _ => "null"
        };
        // Seek between frames so timestamp rounding cannot skip the requested first frame.
        double start = Math.Max(0, (indices[0] - 0.5) / video.FrameRate);
        string select = string.Join("+", indices.Select(index => $"eq(n,{index - indices[0]})"));
        using var pipe = new ExportPipe(System.IO.Pipes.PipeDirection.In);
        using var process = Start("ffmpeg",
        [
            "-v", "error", "-nostdin", "-y", "-xerror", "-err_detect", "explode", "-ss", Seconds(start), "-noautorotate", "-i", path,
            "-map", "0:v:0", "-an", "-sn", "-dn", "-vf", $"{inverse},select='{select}'",
            "-frames:v", indices.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-pix_fmt", "bgra", "-fps_mode", "passthrough", "-threads:v", "1", "-f", "rawvideo", pipe.Url
        ]);
        using var cancellation = token.Register(() => Stop(process));
        var errors = ReadToEndOffPoolAsync(process.StandardError);
        try
        {
            await pipe.ConnectAsync(process, errors, encoder: false, token);
            byte[] pixels = GC.AllocateUninitializedArray<byte>(checked(video.Width * video.Height * 4));
            foreach (long index in indices)
            {
                if (!await ReadPixelsAsync(pipe.Stream, pixels, token) || samples is not null && QuickFrameHash(pixels) != samples[index])
                    throw new VideoEncoderException($"Quick verification: decoded RGB pixels at sampled frame {index} did not match. No output was accepted.");
                progress();
            }
            await process.WaitForExitAsync(token);
            CheckExit(process, await errors, token);
        }
        finally { await StopAsync(process); }
    }

    private static SortedSet<long> AudioSampleStarts(double duration, int rate)
    {
        long count = Math.Max(1, (long)Math.Floor(duration * rate));
        long length = Math.Min(count, Math.Max(1, rate / 4));
        long last = count - length;
        SortedSet<long> starts = [0, last / 2, last];
        while (starts.Count < Math.Min(5, last + 1))
            starts.Add(Random.Shared.NextInt64(last + 1));
        return starts;
    }

    private static Task<(string Hash, long Bytes)> AudioSampleHashAsync(string path, AudioExport audio,
        VideoInfo? trim, SortedSet<long> starts, double duration, CancellationToken token, string? fade = null)
    {
        long length = Math.Min(Math.Max(1, (long)Math.Floor(duration * audio.SampleRate)), Math.Max(1, audio.SampleRate / 4));
        List<string> arguments = ["-v", "error", "-nostdin"];
        if (trim is not null)
            arguments.AddRange(["-ss", Seconds(trim.TrimStartSeconds)]);
        arguments.AddRange(["-i", path]);
        var parts = starts.Select((start, index) =>
            $"[s{index}]atrim=start_sample={start}:end_sample={start + length},asetpts=PTS-STARTPTS[a{index}]").ToList();
        string split = "[0:a:0]" + (fade is null ? "" : fade + ",") + "asplit=" + starts.Count + string.Concat(Enumerable.Range(0, starts.Count).Select(i => $"[s{i}]"));
        string concat = string.Concat(Enumerable.Range(0, starts.Count).Select(i => $"[a{i}]")) + $"concat=n={starts.Count}:v=0:a=1[out]";
        // Trim by decoded sample index, not independent seeks, to preserve exact AAC/PCM alignment.
        string filter = string.Join(";", new[] { split }.Concat(parts).Append(concat));
        arguments.AddRange(["-filter_complex", filter, "-map", "[out]", "-vn", "-c:a", audio.Codec, "-f", audio.Codec["pcm_".Length..]]);
        return HashAsync(arguments, token);
    }
}
