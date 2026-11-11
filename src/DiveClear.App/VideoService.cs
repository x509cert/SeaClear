using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using System.Security.Cryptography;
using System.IO.Pipes;
using DiveClear.Core;

namespace DiveClear.App;

public sealed record VideoInfo(string Path, int Width, int Height, double DurationSeconds, double FrameRate)
{
    public bool PreviouslyEditedBySeaClear { get; init; }
    public double TrimStartSeconds { get; init; }
    public double? TrimEndSeconds { get; init; }
    public double EndSeconds => TrimEndSeconds ?? DurationSeconds;
    public double EditedDurationSeconds => EndSeconds - TrimStartSeconds;
    public bool IsTrimmed => TrimStartSeconds > 0 || EndSeconds < DurationSeconds;
    public double LastFrameSeconds => Math.Max(TrimStartSeconds, EndSeconds - 1 / FrameRate);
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

    internal void ValidateTrim()
    {
        if (!double.IsFinite(TrimStartSeconds) || !double.IsFinite(EndSeconds)
            || TrimStartSeconds < 0 || EndSeconds > DurationSeconds || EndSeconds <= TrimStartSeconds
            || (IsTrimmed && EditedDurationSeconds + 0.000001 < 1 / FrameRate))
            throw new ArgumentOutOfRangeException(nameof(TrimStartSeconds), "The edited video range must be inside the source and contain at least one frame.");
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

    public static Task<VideoInfo> ProbeAsync(string path, CancellationToken token = default)
        => ProbeCoreAsync(path, token, background: false);

    private static async Task<VideoInfo> ProbeCoreAsync(string path, CancellationToken token, bool background)
    {
        token.ThrowIfCancellationRequested();
        path = Path.GetFullPath(path);
        List<string> arguments = ["-v", "error"];
        if (background)
            arguments.AddRange(["-threads", "1"]);
        arguments.AddRange(
        [
            "-select_streams", "v:0", "-show_entries",
            "stream=width,height,avg_frame_rate,duration,sample_aspect_ratio,color_transfer:stream_side_data=rotation:format=duration:format_tags=comment",
            "-of", "json", "-i", path
        ]);
        using var process = Start("ffprobe", arguments, background: background);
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
            bool previouslyEdited = root.TryGetProperty("format", out var container)
                && container.TryGetProperty("tags", out var tags) && tags.EnumerateObject().Any(tag =>
                    tag.Name.Equals("comment", StringComparison.OrdinalIgnoreCase) && ExportMetadata.IsSeaClearEdit(tag.Value.ToString()));
            return new(path, width, height, duration, rate) { PreviouslyEditedBySeaClear = previouslyEdited };
        }
        finally { Stop(process); }
    }

    public static Task<PhotoFrame> ReadFrameAsync(VideoInfo video, double seconds, bool preview,
        CancellationToken token = default)
        => ReadFrameCoreAsync(video, seconds, preview, null, token);

    internal static async Task<PhotoFrame> ReadThumbnailAsync(string path, CancellationToken token = default)
    {
        var video = await ProbeCoreAsync(path, token, background: true).ConfigureAwait(false);
        double scale = Math.Min(1, 160.0 / Math.Max(video.Width, video.Height));
        video = video with { Width = Math.Max(1, (int)(video.Width * scale)), Height = Math.Max(1, (int)(video.Height * scale)) };
        return await ReadFrameCoreAsync(video, 0, true, null, token, background: true).ConfigureAwait(false);
    }

    internal static Task<PhotoFrame> ReadFrameIntoAsync(VideoInfo video, double seconds, byte[] pixels,
        CancellationToken token = default)
        => ReadFrameCoreAsync(video, seconds, true, pixels, token);

    private static async Task<PhotoFrame> ReadFrameCoreAsync(VideoInfo video, double seconds, bool preview,
        byte[]? pixels, CancellationToken token, bool background = false)
    {
        token.ThrowIfCancellationRequested();
        video.ValidateTrim();
        if (!double.IsFinite(seconds))
            throw new ArgumentOutOfRangeException(nameof(seconds));
        seconds = Math.Clamp(seconds, video.TrimStartSeconds, video.LastFrameSeconds);
        var (width, height) = preview ? video.PreviewSize : (video.Width, video.Height);
        int length = checked(width * height * 4);
        if (pixels is not null && pixels.Length != length)
            throw new ArgumentException("The pixel buffer must match the decoded frame size.", nameof(pixels));
        List<string> arguments = ["-v", "error", "-nostdin"];
        // A single thumbnail must not start a full decoder/filter thread pool beside live playback.
        if (background)
            arguments.AddRange(["-threads", "1", "-filter_threads", "1"]);
        arguments.AddRange(
        [
            "-ss", Seconds(seconds), "-i", video.Path,
            "-map", "0:v:0", "-frames:v", "1", "-an", "-sn", "-dn",
            "-vf", $"scale={width}:{height},setsar=1"
        ]);
        if (background)
            arguments.AddRange(["-threads", "1"]);
        arguments.AddRange(["-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"]);
        using var process = Start("ffmpeg", arguments, background: background);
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
        => ReadPlaybackCoreAsync(video, seconds, null, token);

    // The caller must not supply a buffer that is still retained by a displayed frame or worker.
    internal static IAsyncEnumerable<(PhotoFrame Frame, double Position)> ReadPlaybackBufferedAsync(
        VideoInfo video, double seconds, Func<byte[]> acquirePixels, CancellationToken token = default, bool loop = false)
        => loop
            ? ReadAheadPlaybackAsync(video, seconds, acquirePixels, token)
            : ReadPlaybackCoreAsync(video, seconds, acquirePixels, token);

    private static async IAsyncEnumerable<(PhotoFrame Frame, double Position)> ReadAheadPlaybackAsync(
        VideoInfo video, double seconds, Func<byte[]> acquirePixels, [EnumeratorCancellation] CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        video.ValidateTrim();
        const int capacity = 4;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var frames = Channel.CreateBounded<(PhotoFrame Frame, double Position)>(new BoundedChannelOptions(capacity)
        { SingleReader = true, SingleWriter = true });
        var available = Channel.CreateBounded<byte[]>(capacity + 1);
        var (width, height) = video.PlaybackSize;
        for (int i = 0; i <= capacity; i++)
            available.Writer.TryWrite(GC.AllocateUninitializedArray<byte>(checked(width * height * 4)));
        var primed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task DecodeAsync()
        {
            Exception? error = null;
            byte[] pixels = [];
            try
            {
                await using var reader = ReadLoopingPlaybackAsync(video, seconds, () => pixels, cancellation.Token).GetAsyncEnumerator();
                int count = 0;
                while (true)
                {
                    pixels = await available.Reader.ReadAsync(cancellation.Token).ConfigureAwait(false);
                    if (!await reader.MoveNextAsync().ConfigureAwait(false))
                        break;
                    await frames.Writer.WriteAsync(reader.Current, cancellation.Token).ConfigureAwait(false);
                    if (++count == 3)
                        primed.TrySetResult();
                }
            }
            catch (Exception ex) { error = ex; }
            finally
            {
                frames.Writer.TryComplete(error);
                primed.TrySetResult();
            }
        }
        var decoding = Task.Run(DecodeAsync);
        try
        {
            await primed.Task.WaitAsync(token).ConfigureAwait(false);
            await foreach (var (frame, position) in frames.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                byte[] pixels = acquirePixels();
                if (pixels.Length != frame.Pixels.Length)
                    throw new ArgumentException("The pixel buffer must match the playback frame size.", nameof(acquirePixels));
                frame.Pixels.CopyTo(pixels, 0);
                available.Writer.TryWrite(frame.Pixels);
                yield return (frame with { Pixels = pixels }, position);
            }
        }
        finally
        {
            cancellation.Cancel();
            await decoding.ConfigureAwait(false);
        }
    }

    private static async IAsyncEnumerable<(PhotoFrame Frame, double Position)> ReadLoopingPlaybackAsync(
        VideoInfo video, double seconds, Func<byte[]> acquirePixels, [EnumeratorCancellation] CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        video.ValidateTrim();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var (width, height) = video.PlaybackSize;
        byte[] currentBuffer = GC.AllocateUninitializedArray<byte>(checked(width * height * 4));
        byte[] nextBuffer = GC.AllocateUninitializedArray<byte>(currentBuffer.Length);
        IAsyncEnumerator<(PhotoFrame Frame, double Position)> Reader(double start, byte[] buffer)
            => ReadPlaybackCoreAsync(video, start, () => buffer, cancellation.Token).GetAsyncEnumerator();
        var current = Reader(seconds, currentBuffer);
        IAsyncEnumerator<(PhotoFrame Frame, double Position)>? next = null;
        Task<bool>? nextReady = null;
        try
        {
            bool ready = await current.MoveNextAsync().ConfigureAwait(false);
            while (ready)
            {
                token.ThrowIfCancellationRequested();
                var (frame, position) = current.Current;
                bool singleFrame = video.EditedDurationSeconds <= 1 / video.FrameRate + 0.000001;
                // Prime the next pass in a separate buffer while the current pass plays.
                if (!singleFrame && next is null)
                {
                    next = Reader(video.TrimStartSeconds, nextBuffer);
                    nextReady = next.MoveNextAsync().AsTask();
                }
                byte[] pixels = acquirePixels();
                if (pixels.Length != frame.Pixels.Length)
                    throw new ArgumentException("The pixel buffer must match the playback frame size.", nameof(acquirePixels));
                frame.Pixels.CopyTo(pixels, 0);
                yield return (frame with { Pixels = pixels }, position);
                if (singleFrame)
                    continue;
                ready = await current.MoveNextAsync().ConfigureAwait(false);
                if (!ready)
                {
                    await current.DisposeAsync().ConfigureAwait(false);
                    current = next!;
                    next = null;
                    ready = await nextReady!.ConfigureAwait(false);
                    nextReady = null;
                    (currentBuffer, nextBuffer) = (nextBuffer, currentBuffer);
                }
            }
        }
        finally
        {
            cancellation.Cancel();
            if (nextReady is not null)
            {
                try { await nextReady.ConfigureAwait(false); }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException
                    or System.ComponentModel.Win32Exception)
                { }
            }
            await current.DisposeAsync().ConfigureAwait(false);
            if (next is not null)
                await next.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async IAsyncEnumerable<(PhotoFrame Frame, double Position)> ReadPlaybackCoreAsync(
        VideoInfo video, double seconds, Func<byte[]>? acquirePixels, [EnumeratorCancellation] CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        video.ValidateTrim();
        if (!double.IsFinite(seconds))
            throw new ArgumentOutOfRangeException(nameof(seconds));
        seconds = Math.Clamp(seconds, video.TrimStartSeconds, video.LastFrameSeconds);
        var (width, height) = video.PlaybackSize;
        string rate = video.PlaybackRate.ToString("0.########", CultureInfo.InvariantCulture);
        List<string> arguments = ["-v", "error", "-nostdin"];
        arguments.AddRange(["-ss", Seconds(seconds), "-i", video.Path]);
        if (video.IsTrimmed)
            arguments.AddRange(["-t", Seconds(video.EndSeconds - seconds)]);
        arguments.AddRange(
        [
            "-map", "0:v:0", "-an", "-sn", "-dn",
            "-vf", $"setpts=PTS-STARTPTS,fps={rate}{(video.IsTrimmed ? ":eof_action=pass" : "")},scale={width}:{height},setsar=1",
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
        IProgress<double>? progress = null, CancellationToken token = default, int rotationDegrees = 0,
        VideoExportOptions? options = null, IProgress<string>? stage = null, IProgress<VideoExportProgress>? statusProgress = null)
    {
        token.ThrowIfCancellationRequested();
        video.ValidateTrim();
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
            await EncodeAsync(video, temporary, settings, progress, token, rotationDegrees, options ?? new(), stage, statusProgress);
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

    private sealed class VideoEncoderException(string message) : IOException(message);
    private sealed record AudioExport(string Codec, int SampleRate, int Channels, string Layout);

    private sealed class ExportPipe : IDisposable
    {
        private readonly string name = "SeaClear-export-" + Guid.NewGuid().ToString("N");
        internal NamedPipeServerStream Stream { get; }
        internal string Url => @"\\.\pipe\" + name;

        internal ExportPipe(PipeDirection direction)
        {
            const int capacity = 1024 * 1024;
            Stream = new NamedPipeServerStream(name, direction, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                direction == PipeDirection.In ? capacity : 0, direction == PipeDirection.Out ? capacity : 0);
        }

        internal async Task ConnectAsync(Process process, Task<string> errors, bool encoder, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(token);
            Task connected = Stream.WaitForConnectionAsync(waiting.Token);
            Task exited = process.WaitForExitAsync(waiting.Token);
            try
            {
                if (await Task.WhenAny(connected, exited) == exited && !Stream.IsConnected)
                {
                    await exited;
                    string error = (await errors).Trim();
                    if (encoder)
                        throw new VideoEncoderException($"Lossless video encoder did not open its input: {error}");
                    throw new InvalidDataException($"Video decoder did not open its output: {error}");
                }
                await connected;
            }
            catch (IOException ex) when (encoder && !token.IsCancellationRequested)
            {
                throw new VideoEncoderException($"Lossless video encoder input failed: {ex.Message}");
            }
            finally { waiting.Cancel(); }
        }

        public void Dispose() => Stream.Dispose();
    }

    private static async Task EncodeAsync(VideoInfo video, string destination, CorrectionSettings settings,
        IProgress<double>? progress, CancellationToken token, int rotationDegrees, VideoExportOptions options, IProgress<string>? stage,
        IProgress<VideoExportProgress>? statusProgress)
    {
        statusProgress?.Report(new(VideoExportPhase.Rendering, 0));
        var audio = await ReadAudioExportAsync(video.Path, token);
        string? audioHash = audio is null ? null : await AudioHashAsync(video.Path, audio, video, token);
        if (options.UseHardwareEncoding)
        {
            try
            {
                await EncodeAttemptAsync(video, destination, settings, progress, token, rotationDegrees, options, stage, statusProgress, audio, audioHash, hardware: true);
                return;
            }
            catch (VideoEncoderException ex) when (!token.IsCancellationRequested)
            {
                Trace.TraceWarning($"Lossless hardware encoding failed; retrying software lossless: {ex.Message}");
                stage?.Report("Hardware unavailable or verification failed; retrying software lossless RGB.");
            }
        }
        await EncodeAttemptAsync(video, destination, settings, progress, token, rotationDegrees, options, stage, statusProgress, audio, audioHash, hardware: false);
    }

    private static async Task EncodeAttemptAsync(VideoInfo video, string destination, CorrectionSettings settings,
        IProgress<double>? progress, CancellationToken token, int rotationDegrees, VideoExportOptions options, IProgress<string>? stage,
        IProgress<VideoExportProgress>? statusProgress, AudioExport? audio, string? audioHash, bool hardware)
    {
        token.ThrowIfCancellationRequested();
        statusProgress?.Report(new(VideoExportPhase.Rendering, 0, "Detecting HW / SW..."));
        string rotation = rotationDegrees switch
        {
            90 => "transpose=clock,",
            180 => "hflip,vflip,",
            270 => "transpose=cclock,",
            _ => ""
        };
        using var decodedPipe = new ExportPipe(PipeDirection.In);
        using var encodingPipe = new ExportPipe(PipeDirection.Out);
        using var decoder = Start("ffmpeg",
        [
            "-v", "error", "-nostdin", "-y", "-ss", Seconds(video.TrimStartSeconds), "-i", video.Path,
            "-t", Seconds(video.EditedDurationSeconds), "-map", "0:v:0", "-an", "-sn", "-dn",
            "-vf", $"setpts=PTS-STARTPTS,fps={video.RateText},scale={video.Width}:{video.Height},setsar=1",
            "-pix_fmt", "bgra", "-f", "rawvideo", decodedPipe.Url
        ]);
        var decodeErrors = decoder.StandardError.ReadToEndAsync();
        using var decoderCancellation = token.Register(() => Stop(decoder));
        try
        {
            await decodedPipe.ConnectAsync(decoder, decodeErrors, encoder: false, token);
            List<string> encoding =
            [
                "-v", "error", "-nostdin", "-y", "-f", "rawvideo", "-pixel_format", "bgra",
                "-video_size", $"{video.Width}x{video.Height}", "-framerate", video.RateText, "-i", encodingPipe.Url,
                "-ss", Seconds(video.TrimStartSeconds), "-i", video.Path, "-map", "0:v:0", "-map", "1:a:0?", "-map_metadata", "-1"
            ];
            encoding.AddRange(hardware
                ? ["-c:v", "h264_nvenc", "-preset", "p1", "-tune", "lossless", "-rc", "constqp", "-qp", "0",
                    "-rc-lookahead", "0", "-bf", "0", "-profile:v", "high444p", "-pix_fmt", "gbrp"]
                : ["-c:v", "libx264rgb", "-preset", "fast", "-crf", "0", "-pix_fmt", "bgr0"]);
            encoding.AddRange(
            [
                "-colorspace", "rgb", "-color_range", "pc", "-color_primaries", "bt709", "-color_trc", "iec61966-2-1",
                "-vf", rotation + "setsar=1",
                "-c:a", audio?.Codec ?? "pcm_f64le", "-t", Seconds(video.EditedDurationSeconds),
                "-metadata", $"comment={ExportMetadata.CreateComment()}",
                "-metadata:s:v:0", "rotate=0", "-movflags", "+faststart", destination
            ]);
            using var encoder = Start("ffmpeg", encoding);
            using var encoderCancellation = token.Register(() => Stop(encoder));
            var encodeErrors = encoder.StandardError.ReadToEndAsync();
            try
            {
                await encodingPipe.ConnectAsync(encoder, encodeErrors, encoder: true, token);
                byte[] pixels = new byte[checked(video.Width * video.Height * 4)];
                byte[] corrected = GC.AllocateUninitializedArray<byte>(pixels.Length);
                using var processor = new ExportFrameProcessor(video.Width, video.Height, settings, options.UseDirectX);
                using var expected = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long frames = 0;
                string? reportedBackend = null;
                string backend = "";
                while (await ReadPixelsAsync(decodedPipe.Stream, pixels, token))
                {
                    processor.ProcessInto(pixels, corrected, token);
                    if (reportedBackend != processor.Backend)
                    {
                        reportedBackend = processor.Backend;
                        backend = $"Correction: {processor.Backend}; encoding: {(hardware ? "HW (NVIDIA NVENC)" : "SW (software libx264rgb)")}";
                        stage?.Report($"{backend}; lossless RGB + lossless PCM audio.");
                    }
                    expected.AppendData(corrected);
                    try { await encodingPipe.Stream.WriteAsync(corrected, token); }
                    catch (IOException ex) when (!token.IsCancellationRequested)
                    {
                        throw new VideoEncoderException($"Lossless video encoder stopped accepting frames: {ex.Message}");
                    }
                    frames++;
                    double fraction = frames / (video.EditedDurationSeconds * video.FrameRate);
                    progress?.Report(Math.Min(0.99, fraction));
                    statusProgress?.Report(new(VideoExportPhase.Rendering, Math.Min(1, fraction), backend));
                }
                await decoder.WaitForExitAsync(token);
                CheckExit(decoder, await decodeErrors);
                if (frames == 0)
                    throw new InvalidDataException("The video did not contain any decodable frames.");
                statusProgress?.Report(new(VideoExportPhase.Finalizing, Backend: backend));
                stage?.Report("Finalizing MP4: finishing encoding and writing seek metadata...");
                encodingPipe.Dispose();
                await encoder.WaitForExitAsync(token);
                string error = await encodeErrors;
                if (encoder.ExitCode != 0)
                    throw new VideoEncoderException($"Lossless video encoding failed: {error.Trim()}");
                statusProgress?.Report(new(VideoExportPhase.Verifying, Backend: backend));
                stage?.Report("Verifying decoded RGB pixels and PCM audio before saving...");
                string expectedHash = "SHA256=" + Convert.ToHexString(expected.GetHashAndReset());
                await VerifyExportAsync(destination, rotationDegrees, expectedHash, audio, audioHash, token);
                stage?.Report($"{backend}; lossless RGB/PCM; decoded hashes verified.");
            }
            catch (IOException ex) when (!token.IsCancellationRequested && encoder.HasExited && encoder.ExitCode != 0)
            {
                throw new VideoEncoderException($"Lossless video encoding failed: {(await encodeErrors).Trim()} ({ex.Message})");
            }
            finally { Stop(encoder); }
        }
        finally { Stop(decoder); }
    }

    private static async Task VerifyExportAsync(string path, int rotationDegrees, string expectedHash,
        AudioExport? audio, string? audioHash, CancellationToken token)
    {
        try
        {
            string inverse = rotationDegrees switch
            {
                90 => "transpose=cclock",
                180 => "hflip,vflip",
                270 => "transpose=clock",
                _ => "null"
            };
            string actual = await HashAsync(
                ["-v", "error", "-nostdin", "-noautorotate", "-i", path, "-map", "0:v:0",
                    "-an", "-vf", inverse, "-pix_fmt", "bgra", "-fps_mode", "passthrough", "-f", "hash", "-hash", "sha256", "-"], token);
            if (!actual.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new VideoEncoderException("Decoded RGB pixels did not match the corrected frames. No output was accepted. H.264 cannot preserve video alpha.");
            if (audio is not null)
            {
                var actualAudio = await ReadAudioExportAsync(path, token);
                if (actualAudio is null || actualAudio.SampleRate != audio.SampleRate || actualAudio.Channels != audio.Channels
                    || audio.Layout.Length > 0 && actualAudio.Layout != audio.Layout)
                    throw new VideoEncoderException($"Audio format changed: {audio.SampleRate} Hz, {audio.Channels} channels ({audio.Layout}) -> " +
                        $"{actualAudio?.SampleRate} Hz, {actualAudio?.Channels} channels ({actualAudio?.Layout}). No output was accepted.");
                if (!string.Equals(audioHash, await AudioHashAsync(path, audio, null, token), StringComparison.OrdinalIgnoreCase))
                    throw new VideoEncoderException("Decoded audio did not match the selected source samples. No output was accepted.");
            }
        }
        catch (InvalidDataException ex)
        {
            throw new VideoEncoderException($"Lossless output could not be verified: {ex.Message}");
        }
    }

    private static async Task<AudioExport?> ReadAudioExportAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var probe = Start("ffprobe",
            ["-v", "error", "-select_streams", "a:0", "-show_entries", "stream=sample_fmt,sample_rate,channels,channel_layout", "-of", "json", "-i", path]);
        using var cancellation = token.Register(() => Stop(probe));
        var errors = probe.StandardError.ReadToEndAsync();
        try
        {
            string json = await probe.StandardOutput.ReadToEndAsync(token);
            await probe.WaitForExitAsync(token);
            CheckExit(probe, await errors);
            using var document = JsonDocument.Parse(json);
            var streams = document.RootElement.GetProperty("streams");
            if (streams.GetArrayLength() == 0)
                return null;
            string format = Text(streams[0], "sample_fmt");
            string codec = format switch
            {
                "flt" or "fltp" => "pcm_f32le",
                "dbl" or "dblp" => "pcm_f64le",
                "s64" or "s64p" => throw new NotSupportedException("64-bit integer audio is not supported by this MP4 exporter. It will not be narrowed or converted to floating point."),
                "s32" or "s32p" => "pcm_s32le",
                "u8" or "u8p" or "s16" or "s16p" => "pcm_s16le",
                _ => throw new NotSupportedException($"Cannot preserve audio sample format '{format}' losslessly.")
            };
            if (!int.TryParse(Text(streams[0], "sample_rate"), out int rate) || rate <= 0
                || !int.TryParse(Text(streams[0], "channels"), out int channels) || channels <= 0)
                throw new InvalidDataException("The audio sample rate or channel count is missing.");
            string layout = Text(streams[0], "channel_layout");
            if (layout.Length == 0 && channels <= 2)
                layout = channels == 1 ? "mono" : "stereo";
            return new AudioExport(codec, rate, channels, layout);
        }
        finally { Stop(probe); }
    }

    private static Task<string> AudioHashAsync(string path, AudioExport audio, VideoInfo? trim, CancellationToken token)
    {
        List<string> arguments = ["-v", "error", "-nostdin"];
        if (trim is not null)
            arguments.AddRange(["-ss", Seconds(trim.TrimStartSeconds)]);
        arguments.AddRange(["-i", path, "-map", "0:a:0", "-vn"]);
        if (trim is not null)
            arguments.AddRange(["-t", Seconds(trim.EditedDurationSeconds)]);
        arguments.AddRange(["-c:a", audio.Codec, "-f", "hash", "-hash", "sha256", "-"]);
        return HashAsync(arguments, token);
    }

    private static async Task<string> HashAsync(IEnumerable<string> arguments, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var process = Start("ffmpeg", arguments);
        using var cancellation = token.Register(() => Stop(process));
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            string hash = await process.StandardOutput.ReadToEndAsync(token);
            await process.WaitForExitAsync(token);
            CheckExit(process, await errors);
            hash = hash.Trim();
            if (!hash.StartsWith("SHA256=", StringComparison.Ordinal) || hash.Length != 71)
                throw new InvalidDataException("The video tool did not return a verification hash.");
            return hash;
        }
        finally { Stop(process); }
    }

    private static Process Start(string tool, IEnumerable<string> arguments, bool background = false)
    {
        var start = new ProcessStartInfo(FindTool(tool))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        var process = Process.Start(start) ?? throw new IOException($"Could not start {tool}.");
        if (background)
        {
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception ex)
            {
                Trace.TraceWarning($"Could not lower thumbnail process priority: {ex.Message}");
            }
        }
        return process;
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
