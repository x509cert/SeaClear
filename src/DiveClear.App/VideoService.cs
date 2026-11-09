using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using DiveClear.Core;

namespace DiveClear.App;

public sealed record VideoInfo(string Path, int Width, int Height, double DurationSeconds, double FrameRate)
{
    public double LastFrameSeconds => Math.Max(0, DurationSeconds - 1 / FrameRate);
    public string RateText => FrameRate.ToString("0.########", CultureInfo.InvariantCulture);
    public double PlaybackRate => Math.Min(30, FrameRate);
    public (int Width, int Height) PlaybackSize
    {
        get
        {
            double scale = Math.Min(1, 640.0 / Math.Max(Width, Height));
            return (Math.Max(1, (int)Math.Round(Width * scale)), Math.Max(1, (int)Math.Round(Height * scale)));
        }
    }

    public (int Width, int Height) PreviewSize
    {
        get
        {
            double scale = Math.Min(1, (double)PhotoService.PreviewSize / Math.Max(Width, Height));
            return (Math.Max(1, (int)Math.Round(Width * scale)), Math.Max(1, (int)Math.Round(Height * scale)));
        }
    }
}

public static class VideoService
{
    private static string? lastCleanupWarning;
    internal static string? LastCleanupWarning => Volatile.Read(ref lastCleanupWarning);

    public static bool IsVideo(string path) => Path.GetExtension(path).ToLowerInvariant()
        is ".mp4" or ".mov" or ".m4v" or ".mkv" or ".avi" or ".wmv" or ".webm" or ".mts" or ".m2ts";

    public static string FindTool(string name)
    {
        string local = Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg", name + ".exe");
        if (File.Exists(local))
            return local;
        foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(directory))
                continue;
            string candidate = Path.Combine(directory.Trim('"'), name + ".exe");
            if (File.Exists(candidate))
                return candidate;
        }
        throw new FileNotFoundException("Video tools are not installed. Run .\\build.ps1 -Video, then reopen SeaClear.");
    }

    public static async Task<VideoInfo> ProbeAsync(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        path = Path.GetFullPath(path);
        using var process = Start("ffprobe",
        [
            "-v", "error", "-select_streams", "v:0", "-show_entries",
            "stream=width,height,avg_frame_rate,duration,sample_aspect_ratio,color_transfer:stream_side_data=rotation:format=duration",
            "-of", "json", "-i", path
        ]);
        using var cancellation = token.Register(() => Stop(process));
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            string json = await process.StandardOutput.ReadToEndAsync(token);
            await process.WaitForExitAsync(token);
            CheckExit(process, await errors);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!root.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0)
                throw new InvalidDataException("This file has no video stream.");
            var stream = streams[0];
            int width = stream.GetProperty("width").GetInt32(), height = stream.GetProperty("height").GetInt32();
            string transfer = Text(stream, "color_transfer");
            if (transfer is "smpte2084" or "arib-std-b67")
                throw new NotSupportedException("HDR video is not supported yet. Convert it to SDR before opening it.");
            double aspect = Ratio(Text(stream, "sample_aspect_ratio"), ':');
            if (aspect > 0)
                width = checked((int)Math.Round(width * aspect));
            if (stream.TryGetProperty("side_data_list", out var sideData))
            {
                foreach (var item in sideData.EnumerateArray())
                {
                    if (item.TryGetProperty("rotation", out var rotation) && Math.Abs(rotation.GetDouble()) % 180 == 90)
                        (width, height) = (height, width);
                }
            }
            double rate = Ratio(Text(stream, "avg_frame_rate"), '/');
            double duration = Number(Text(stream, "duration"));
            if (duration <= 0 && root.TryGetProperty("format", out var format))
                duration = Number(Text(format, "duration"));
            if (width <= 0 || height <= 0 || (long)width * height > 100_000_000)
                throw new NotSupportedException("Video frames must be between 1 and 100 megapixels.");
            if (!double.IsFinite(rate) || rate < 0.1 || rate > 240 || !double.IsFinite(duration) || duration <= 0)
                throw new NotSupportedException("The video needs a finite duration and a frame rate between 0.1 and 240 fps.");
            return new(path, width, height, duration, rate);
        }
        finally { Stop(process); }
    }

    public static Task<PhotoFrame> ReadFrameAsync(VideoInfo video, double seconds, bool preview,
        CancellationToken token = default)
        => ReadFrameCoreAsync(video, seconds, preview, null, token);

    internal static Task<PhotoFrame> ReadFrameIntoAsync(VideoInfo video, double seconds, byte[] pixels,
        CancellationToken token = default)
        => ReadFrameCoreAsync(video, seconds, true, pixels, token);

    private static async Task<PhotoFrame> ReadFrameCoreAsync(VideoInfo video, double seconds, bool preview,
        byte[]? pixels, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!double.IsFinite(seconds))
            throw new ArgumentOutOfRangeException(nameof(seconds));
        seconds = Math.Clamp(seconds, 0, video.LastFrameSeconds);
        var (width, height) = preview ? video.PreviewSize : (video.Width, video.Height);
        int length = checked(width * height * 4);
        if (pixels is not null && pixels.Length != length)
            throw new ArgumentException("The pixel buffer must match the decoded frame size.", nameof(pixels));
        using var process = Start("ffmpeg",
        [
            "-v", "error", "-nostdin", "-ss", Seconds(seconds), "-i", video.Path,
            "-map", "0:v:0", "-frames:v", "1", "-an", "-sn", "-dn",
            "-vf", $"scale={width}:{height},setsar=1", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"
        ]);
        using var cancellation = token.Register(() => Stop(process));
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            pixels ??= GC.AllocateUninitializedArray<byte>(length);
            bool received = await ReadPixelsAsync(process.StandardOutput.BaseStream, pixels, token);
            await process.WaitForExitAsync(token);
            CheckExit(process, await errors);
            if (!received)
                throw new InvalidDataException("No video frame could be decoded at this position.");
            return new(pixels, width, height, 96, 96);
        }
        finally { Stop(process); }
    }

    public static IAsyncEnumerable<(PhotoFrame Frame, double Position)> ReadPlaybackAsync(
        VideoInfo video, double seconds, CancellationToken token = default)
        => ReadPlaybackCoreAsync(video, seconds, null, false, token);

    // The caller must not supply a buffer that is still retained by a displayed frame or worker.
    internal static IAsyncEnumerable<(PhotoFrame Frame, double Position)> ReadPlaybackBufferedAsync(
        VideoInfo video, double seconds, Func<byte[]> acquirePixels, CancellationToken token = default, bool loop = false)
        => ReadPlaybackCoreAsync(video, seconds, acquirePixels, loop, token);

    private static async IAsyncEnumerable<(PhotoFrame Frame, double Position)> ReadPlaybackCoreAsync(
        VideoInfo video, double seconds, Func<byte[]>? acquirePixels, bool loop, [EnumeratorCancellation] CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!double.IsFinite(seconds))
            throw new ArgumentOutOfRangeException(nameof(seconds));
        seconds = Math.Clamp(seconds, 0, video.LastFrameSeconds);
        var (width, height) = video.PlaybackSize;
        string rate = video.PlaybackRate.ToString("0.########", CultureInfo.InvariantCulture);
        List<string> arguments = ["-v", "error", "-nostdin"];
        if (loop)
            arguments.AddRange(["-stream_loop", "-1"]);
        arguments.AddRange(
        [
            "-ss", Seconds(seconds), "-i", video.Path,
            "-map", "0:v:0", "-an", "-sn", "-dn",
            "-vf", $"setpts=PTS-STARTPTS,fps={rate},scale={width}:{height},setsar=1",
            "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"
        ]);
        using var process = Start("ffmpeg", arguments);
        using var cancellation = token.Register(() => Stop(process));
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            long index = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int length = checked(width * height * 4);
                var pixels = acquirePixels?.Invoke() ?? GC.AllocateUninitializedArray<byte>(length);
                if (pixels.Length != length)
                    throw new ArgumentException("The pixel buffer must match the playback frame size.", nameof(acquirePixels));
                if (!await ReadPixelsAsync(process.StandardOutput.BaseStream, pixels, token).ConfigureAwait(false))
                    break;
                double position = seconds + index++ / video.PlaybackRate;
                if (loop)
                {
                    position %= video.DurationSeconds;
                    if (video.DurationSeconds - position < 0.000001)
                        position = 0;
                }
                yield return (new(pixels, width, height, 96, 96), Math.Min(video.LastFrameSeconds, position));
            }
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            CheckExit(process, await errors.ConfigureAwait(false));
            if (index == 0)
                throw new InvalidDataException("No video frames could be decoded for playback.");
        }
        finally { Stop(process); }
    }

    public static async Task ExportAsync(VideoInfo video, string destination, CorrectionSettings settings,
        IProgress<double>? progress = null, CancellationToken token = default, int rotationDegrees = 0)
    {
        token.ThrowIfCancellationRequested();
        settings.Validate();
        if (rotationDegrees is not (0 or 90 or 180 or 270))
            throw new ArgumentOutOfRangeException(nameof(rotationDegrees));
        destination = Path.GetFullPath(destination);
        if (string.Equals(video.Path, destination, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a different file name to keep your original video unchanged.");
        if (!Path.GetExtension(destination).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Corrected videos are exported as MP4 (.mp4).");
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".mp4";
        try
        {
            await EncodeAsync(video, temporary, settings, progress, token, rotationDegrees);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
            progress?.Report(1);
        }
        catch (Exception ex) when (token.IsCancellationRequested && ex is IOException or InvalidOperationException)
        {
            throw new OperationCanceledException("Video export was canceled.", ex, token);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static async Task EncodeAsync(VideoInfo video, string destination, CorrectionSettings settings,
        IProgress<double>? progress, CancellationToken token, int rotationDegrees)
    {
        string rotation = rotationDegrees switch
        {
            90 => "transpose=clock,",
            180 => "hflip,vflip,",
            270 => "transpose=cclock,",
            _ => ""
        };
        using var decoder = Start("ffmpeg",
        [
            "-v", "error", "-nostdin", "-i", video.Path, "-map", "0:v:0", "-an", "-sn", "-dn",
            "-vf", $"setpts=PTS-STARTPTS,fps={video.RateText},scale={video.Width}:{video.Height},setsar=1",
            "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"
        ]);
        var decodeErrors = decoder.StandardError.ReadToEndAsync();
        using var decoderCancellation = token.Register(() => Stop(decoder));
        try
        {
            using var encoder = Start("ffmpeg",
            [
                "-v", "error", "-nostdin", "-y", "-f", "rawvideo", "-pixel_format", "bgra",
                "-video_size", $"{video.Width}x{video.Height}", "-framerate", video.RateText, "-i", "pipe:0",
                "-i", video.Path, "-map", "0:v:0", "-map", "1:a:0?", "-map_metadata", "-1",
                "-c:v", "libx264", "-preset", "fast", "-crf", "18", "-pix_fmt", "yuv420p",
                "-vf", rotation + "pad=ceil(iw/2)*2:ceil(ih/2)*2,setsar=1",
                "-c:a", "aac", "-b:a", "192k", "-t", Seconds(video.DurationSeconds),
                "-metadata:s:v:0", "rotate=0", "-movflags", "+faststart", destination
            ], input: true);
            using var encoderCancellation = token.Register(() => Stop(encoder));
            var encodeErrors = encoder.StandardError.ReadToEndAsync();
            try
            {
                byte[] pixels = new byte[checked(video.Width * video.Height * 4)];
                byte[] corrected = GC.AllocateUninitializedArray<byte>(pixels.Length);
                long frames = 0;
                while (await ReadPixelsAsync(decoder.StandardOutput.BaseStream, pixels, token))
                {
                    ColorProcessor.ProcessInto(pixels, corrected, video.Width, video.Height, settings, token);
                    await encoder.StandardInput.BaseStream.WriteAsync(corrected, token);
                    frames++;
                    progress?.Report(Math.Min(0.99, frames / (video.DurationSeconds * video.FrameRate)));
                }
                await decoder.WaitForExitAsync(token);
                CheckExit(decoder, await decodeErrors);
                if (frames == 0)
                    throw new InvalidDataException("The video did not contain any decodable frames.");
                encoder.StandardInput.Close();
                await encoder.WaitForExitAsync(token);
                CheckExit(encoder, await encodeErrors);
            }
            catch (IOException ex) when (!token.IsCancellationRequested && encoder.HasExited && encoder.ExitCode != 0)
            {
                throw new InvalidDataException($"Video encoding failed: {(await encodeErrors).Trim()}", ex);
            }
            finally { Stop(encoder); }
        }
        finally { Stop(decoder); }
    }

    private static Process Start(string tool, IEnumerable<string> arguments, bool input = false)
    {
        var start = new ProcessStartInfo(FindTool(tool))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = input
        };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new IOException($"Could not start {tool}.");
    }

    private static async Task<bool> ReadPixelsAsync(Stream stream, byte[] pixels, CancellationToken token)
    {
        int offset = 0;
        while (offset < pixels.Length)
        {
            int read = await stream.ReadAsync(pixels.AsMemory(offset), token).ConfigureAwait(false);
            if (read == 0)
            {
                token.ThrowIfCancellationRequested();
                if (offset > 0)
                    throw new InvalidDataException("The decoder returned an incomplete video frame.");
                return false;
            }
            offset += read;
        }
        return true;
    }

    private static void Stop(Process process) => Stop(process, static ownedProcess => ownedProcess.Kill());

    internal static void Stop(Process process, Action<Process> terminate)
    {
        try
        {
            if (!process.HasExited)
                terminate(process);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception ex)
        {
            // Cancellation callbacks must not throw; FFmpeg is a direct child, not a process tree.
            Volatile.Write(ref lastCleanupWarning, $"{DateTime.Now:HH:mm:ss}: Video process cleanup failed: {ex.Message}");
            Trace.TraceWarning(LastCleanupWarning);
        }
    }

    private static void CheckExit(Process process, string error)
    {
        if (process.ExitCode != 0)
            throw new InvalidDataException($"Video tool failed: {error.Trim()}");
    }

    private static string Text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) ? value.ToString() : "";
    private static double Number(string value)
        => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double result) ? result : 0;
    private static double Ratio(string text, char separator)
    {
        string[] parts = text.Split(separator);
        if (parts.Length != 2 || Number(parts[1]) <= 0)
            return 0;
        return Number(parts[0]) / Number(parts[1]);
    }
    private static string Seconds(double seconds) => seconds.ToString("0.########", CultureInfo.InvariantCulture);
}
