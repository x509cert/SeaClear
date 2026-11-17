using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using System.IO.Hashing;
using System.IO.Pipes;
using Microsoft.Win32.SafeHandles;
using DiveClear.Core;

namespace DiveClear.App;

public sealed record VideoInfo(string Path, int Width, int Height, double DurationSeconds, double FrameRate)
{
    internal long? FrameCount { get; init; }
    internal string Codec { get; init; } = "";
    internal string PixelFormat { get; init; } = "";
    internal bool FullResolutionPreview { get; init; }
    public bool PreviouslyEditedBySeaClear { get; init; }
    internal CaptureTime? CaptureTime { get; init; }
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
            if (FullResolutionPreview)
                return (Width, Height);
            double scale = Math.Min(1, 640.0 / Math.Max(Width, Height));
            return (Math.Max(1, (int)Math.Round(Width * scale)), Math.Max(1, (int)Math.Round(Height * scale)));
        }
    }

    public (int Width, int Height) PreviewSize
    {
        get
        {
            if (FullResolutionPreview)
                return (Width, Height);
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

public static partial class VideoService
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
        throw new FileNotFoundException("Video tools are not installed. Run .\\build.ps1 -Setup, then reopen SeaClear.");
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
            "stream=width,height,avg_frame_rate,duration,nb_frames,codec_name,pix_fmt,sample_aspect_ratio,color_transfer:stream_side_data=rotation:format=duration:format_tags=comment,creation_time",
            "-of", "json", "-i", path
        ]);
        using var process = Start("ffprobe", arguments, background: background);
        using var cancellation = token.Register(() => Stop(process));
        var errors = ReadToEndOffPoolAsync(process.StandardError);
        var output = ReadToEndOffPoolAsync(process.StandardOutput);
        try
        {
            string json = await output;
            await process.WaitForExitAsync(token);
            CheckExit(process, await errors, token);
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
            var tags = root.TryGetProperty("format", out var container) && container.TryGetProperty("tags", out var found)
                ? found.EnumerateObject().ToArray() : [];
            bool previouslyEdited = tags.Any(tag =>
                tag.Name.Equals("comment", StringComparison.OrdinalIgnoreCase) && ExportMetadata.IsSeaClearEdit(tag.Value.ToString()));
            var created = CaptureTime.FromVideoTag(tags.Where(tag => tag.Name.Equals("creation_time", StringComparison.OrdinalIgnoreCase)
                && tag.Value.ValueKind == JsonValueKind.String).Select(tag => tag.Value.GetString()).FirstOrDefault());
            return new(path, width, height, duration, rate)
            {
                PreviouslyEditedBySeaClear = previouslyEdited,
                CaptureTime = created,
                Codec = Text(stream, "codec_name"),
                PixelFormat = Text(stream, "pix_fmt"),
                FrameCount = long.TryParse(Text(stream, "nb_frames"), out long frames) && frames > 0 ? frames : null
            };
        }
        finally { await StopAsync(process); }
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
        using var pipe = new ExportPipe(PipeDirection.In);
        // -y skips FFmpeg's overwrite probe, which would open and close the pipe before the real output.
        List<string> arguments = ["-v", "error", "-nostdin", "-y"];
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
        arguments.AddRange(["-pix_fmt", "bgra", "-f", "rawvideo", pipe.Url]);
        using var process = Start("ffmpeg", arguments, background: background);
        using var cancellation = token.Register(() => Stop(process));
        var errors = ReadToEndOffPoolAsync(process.StandardError);
        try
        {
            pixels ??= GC.AllocateUninitializedArray<byte>(length);
            bool received = await pipe.TryConnectAsync(process, token) && await ReadPixelsAsync(pipe.Stream, pixels, token);
            await process.WaitForExitAsync(token);
            CheckExit(process, await errors, token);
            if (!received)
                throw new InvalidDataException("No video frame could be decoded at this position.");
            return new(pixels, width, height, 96, 96);
        }
        finally { await StopAsync(process); }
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
        int capacity = video.FullResolutionPreview ? 1 : 4;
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
                    if (++count == Math.Min(3, capacity))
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
        var attempt = ReadPlaybackAttemptAsync(video, seconds, acquirePixels, CanDecodePlaybackInHardware(video), token)
            .GetAsyncEnumerator(token);
        try
        {
            bool ready;
            // A hardware failure surfaces before the first frame, so retrying cannot repeat displayed frames.
            try { ready = await attempt.MoveNextAsync().ConfigureAwait(false); }
            catch (HardwareDecodingException ex)
            {
                token.ThrowIfCancellationRequested();
                Trace.TraceWarning($"Hardware video decoding failed; using software decoding: {ex.Message}");
                await attempt.DisposeAsync().ConfigureAwait(false);
                attempt = ReadPlaybackAttemptAsync(video, seconds, acquirePixels, false, token).GetAsyncEnumerator(token);
                ready = await attempt.MoveNextAsync().ConfigureAwait(false);
                HardwareDecodingFailed = true;
            }
            while (ready)
            {
                yield return attempt.Current;
                ready = await attempt.MoveNextAsync().ConfigureAwait(false);
            }
        }
        finally { await attempt.DisposeAsync().ConfigureAwait(false); }
    }

    private static async IAsyncEnumerable<(PhotoFrame Frame, double Position)> ReadPlaybackAttemptAsync(VideoInfo video,
        double seconds, Func<byte[]>? acquirePixels, bool hardware, [EnumeratorCancellation] CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        video.ValidateTrim();
        if (!double.IsFinite(seconds))
            throw new ArgumentOutOfRangeException(nameof(seconds));
        seconds = Math.Clamp(seconds, video.TrimStartSeconds, video.LastFrameSeconds);
        var (width, height) = video.PlaybackSize;
        string rate = video.PlaybackRate.ToString("0.########", CultureInfo.InvariantCulture);
        using var pipe = new ExportPipe(PipeDirection.In);
        List<string> arguments = ["-v", "error", "-nostdin", "-y"];
        if (hardware)
            arguments.AddRange(HardwareDecodingArguments);
        arguments.AddRange(["-ss", Seconds(seconds), "-i", video.Path]);
        if (video.IsTrimmed)
            arguments.AddRange(["-t", Seconds(video.EndSeconds - seconds)]);
        arguments.AddRange(
        [
            "-map", "0:v:0", "-an", "-sn", "-dn",
            "-vf", $"{DecodedFormat(video, hardware)}setpts=PTS-STARTPTS,fps={rate}{(video.IsTrimmed ? ":eof_action=pass" : "")},scale={width}:{height},setsar=1",
            "-pix_fmt", "bgra", "-f", "rawvideo", pipe.Url
        ]);
        using var process = Start("ffmpeg", arguments);
        using var cancellation = token.Register(() => Stop(process));
        var errors = ReadToEndOffPoolAsync(process.StandardError);
        try
        {
            long index = 0;
            bool connected = await pipe.TryConnectAsync(process, token).ConfigureAwait(false);
            while (connected)
            {
                token.ThrowIfCancellationRequested();
                int length = checked(width * height * 4);
                var pixels = acquirePixels?.Invoke() ?? GC.AllocateUninitializedArray<byte>(length);
                if (pixels.Length != length)
                    throw new ArgumentException("The pixel buffer must match the playback frame size.", nameof(acquirePixels));
                if (!await ReadPixelsAsync(pipe.Stream, pixels, token).ConfigureAwait(false))
                    break;
                double position = seconds + index++ / video.PlaybackRate;
                yield return (new(pixels, width, height, 96, 96), Math.Min(video.LastFrameSeconds, position));
            }
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            string error = await errors.ConfigureAwait(false);
            if (hardware && index == 0)
                throw new HardwareDecodingException(error.Trim());
            CheckExit(process, error, token);
            if (index == 0)
                throw new InvalidDataException("No video frames could be decoded for playback.");
        }
        finally { await StopAsync(process).ConfigureAwait(false); }
    }

    public static async Task ExportAsync(VideoInfo video, string destination, CorrectionSettings settings,
        IProgress<double>? progress = null, CancellationToken token = default, int rotationDegrees = 0,
        VideoExportOptions? options = null, IProgress<string>? stage = null, IProgress<VideoExportProgress>? statusProgress = null)
    {
        token.ThrowIfCancellationRequested();
        video.ValidateTrim();
        settings.Validate();
        options ??= new();
        if (!Enum.IsDefined(options.Verification) || !Enum.IsDefined(options.Format) || !Enum.IsDefined(options.Resolution))
            throw new ArgumentOutOfRangeException(nameof(options));
        if (options.Format == VideoExportFormat.Lossless && options.Verification == VideoVerificationMode.MetadataOnly)
            throw new NotSupportedException("Metadata-only verification is available only for lossy H.264 or HEVC exports.");
        if (rotationDegrees is not (0 or 90 or 180 or 270))
            throw new ArgumentOutOfRangeException(nameof(rotationDegrees));
        if (!(options.FadeInSeconds is >= 0 and <= VideoFadeSettings.MaximumSeconds)
            || !(options.FadeOutSeconds is >= 0 and <= VideoFadeSettings.MaximumSeconds))
            throw new ArgumentOutOfRangeException(nameof(options), "Fade durations must be between 0 and 10 seconds.");
        options = options with
        {
            FadeInSeconds = Math.Min(options.FadeInSeconds, video.EditedDurationSeconds),
            FadeOutSeconds = Math.Min(options.FadeOutSeconds, video.EditedDurationSeconds)
        };
        video = SizeForExport(video, options.Resolution);
        destination = Path.GetFullPath(destination);
        if (string.Equals(video.Path, destination, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a different file name to keep your original video unchanged.");
        if (!Path.GetExtension(destination).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Corrected videos are exported as MP4 (.mp4).");
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".mp4";
        try
        {
            await EncodeAsync(video, temporary, settings, progress, token, rotationDegrees, options, stage, statusProgress);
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
            for (int attempt = 0; File.Exists(temporary); attempt++)
            {
                try { File.Delete(temporary); }
                catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33 && attempt < 6)
                {
                    // Brief file-scanner locks must not mask cancellation or a verification mismatch.
                    await Task.Delay(25 * (attempt + 1), CancellationToken.None);
                }
            }
        }
    }

    private sealed class VideoEncoderException(string message) : IOException(message);
    private sealed record AudioExport(string Codec, int SampleRate, int Channels, string Layout, double DurationSeconds,
        string CodecName, double StartSeconds);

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
            bool connected;
            try { connected = await TryConnectAsync(process, token); }
            catch (IOException ex) when (encoder && !token.IsCancellationRequested)
            {
                throw new VideoEncoderException($"Video encoder input failed: {ex.Message}");
            }
            if (connected)
                return;
            string error = (await errors).Trim();
            if (encoder)
                throw new VideoEncoderException($"Video encoder did not open its input: {error}");
            throw new InvalidDataException($"Video decoder did not open its output: {error}");
        }

        // Returns false when the process exited without opening the pipe.
        internal async Task<bool> TryConnectAsync(Process process, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(token);
            Task connected = Stream.WaitForConnectionAsync(waiting.Token);
            Task exited = process.WaitForExitAsync(waiting.Token);
            try
            {
                if (await Task.WhenAny(connected, exited).ConfigureAwait(false) == exited)
                {
                    await exited.ConfigureAwait(false);
                    // A connection completion can still be queued behind the exit notification. Canceling
                    // the wait now settles it: a completed connection still succeeds, an absent one cancels.
                    waiting.Cancel();
                }
                await connected.ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && exited.IsCompletedSuccessfully)
            {
                return false;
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
        var audio = await ReadAudioExportAsync(video.Path, token, options.Format == VideoExportFormat.Lossless);
        (string Hash, long Bytes)? audioHash = audio is not null && options.Format == VideoExportFormat.Lossless
            && options.Verification == VideoVerificationMode.Full
            ? await AudioHashAsync(video.Path, audio, video, token, filter: AudioFade(video, options)) : null;
        bool hardwareDecode = CanDecodeInHardware(video), hardwareDecodeFailed = false;
        async Task AttemptAsync(bool hardwareEncode)
        {
            if (hardwareDecode)
            {
                try
                {
                    await EncodeAttemptAsync(video, destination, settings, progress, token, rotationDegrees, options, stage, statusProgress,
                        audio, audioHash, hardwareEncode, hardwareDecode: true);
                    return;
                }
                catch (HardwareDecodingException ex)
                {
                    token.ThrowIfCancellationRequested();
                    Trace.TraceWarning($"Hardware video decoding failed; retrying with software decoding: {ex.Message}");
                    hardwareDecode = false;
                    hardwareDecodeFailed = true;
                }
            }
            await EncodeAttemptAsync(video, destination, settings, progress, token, rotationDegrees, options, stage, statusProgress,
                audio, audioHash, hardwareEncode, hardwareDecode: false);
            // Only a working software retry shows that the hardware decoder, not the source, was at fault.
            if (hardwareDecodeFailed)
                HardwareDecodingFailed = true;
        }
        if (options.UseHardwareEncoding)
        {
            try
            {
                await AttemptAsync(hardwareEncode: true);
                return;
            }
            catch (VideoEncoderException ex) when (!token.IsCancellationRequested)
            {
                Trace.TraceWarning($"Hardware encoding failed; retrying software in {options.Format} format: {ex.Message}");
                stage?.Report($"Hardware export failed; retrying software in the same {options.Format} format. {ex.Message}");
            }
        }
        await AttemptAsync(hardwareEncode: false);
    }

    private static async Task EncodeAttemptAsync(VideoInfo video, string destination, CorrectionSettings settings,
        IProgress<double>? progress, CancellationToken token, int rotationDegrees, VideoExportOptions options, IProgress<string>? stage,
        IProgress<VideoExportProgress>? statusProgress, AudioExport? audio, (string Hash, long Bytes)? audioHash, bool hardware,
        bool hardwareDecode)
    {
        token.ThrowIfCancellationRequested();
        bool lossless = options.Format == VideoExportFormat.Lossless;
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
        List<string> decoding = ["-v", "error", "-nostdin", "-y"];
        if (hardwareDecode)
            decoding.AddRange(HardwareDecodingArguments);
        decoding.AddRange(
        [
            "-ss", Seconds(video.TrimStartSeconds), "-i", video.Path,
            "-t", Seconds(video.EditedDurationSeconds), "-map", "0:v:0", "-an", "-sn", "-dn",
            "-vf", $"{DecodedFormat(video, hardwareDecode)}setpts=PTS-STARTPTS,fps={video.RateText},scale={video.Width}:{video.Height},setsar=1",
            "-pix_fmt", "bgra", "-f", "rawvideo", decodedPipe.Url
        ]);
        using var decoder = Start("ffmpeg", decoding);
        var decodeErrors = ReadToEndOffPoolAsync(decoder.StandardError);
        using var decoderCancellation = token.Register(() => Stop(decoder));
        try
        {
            if (!await decodedPipe.TryConnectAsync(decoder, token))
            {
                string error = (await decodeErrors).Trim();
                if (hardwareDecode)
                    throw new HardwareDecodingException(error);
                throw new InvalidDataException($"Video decoder did not open its output: {error}");
            }
            List<string> encoding =
            [
                "-v", "error", "-nostdin", "-y", "-f", "rawvideo", "-pixel_format", "bgra",
                "-video_size", $"{video.Width}x{video.Height}", "-framerate", video.RateText, "-i", encodingPipe.Url,
                "-ss", Seconds(video.TrimStartSeconds), "-i", video.Path, "-map", "0:v:0", "-map", "1:a:0?", "-map_metadata", "-1"
            ];
            encoding.AddRange(EncoderArguments(options.Format, hardware, video.Width % 2 != 0 || video.Height % 2 != 0));
            encoding.AddRange(
            [
                "-colorspace", lossless ? "rgb" : "bt709", "-color_range", lossless ? "pc" : "tv",
                "-color_primaries", "bt709", "-color_trc", "iec61966-2-1",
                "-vf", rotation + (lossless ? "setsar=1" : "scale=in_range=pc:out_range=tv:out_color_matrix=bt709,setsar=1"),
            ]);
            if (audio is not null && AudioFade(video, options) is { } audioFade)
                encoding.AddRange(["-af", audioFade]);
            encoding.AddRange(
            [
                "-c:a", lossless ? audio?.Codec ?? "pcm_f64le" : "aac",
            ]);
            if (!lossless && audio is not null)
                encoding.AddRange(["-b:a", Math.Clamp(audio.Channels * 96000, 96000, 512000).ToString(CultureInfo.InvariantCulture),
                    "-ar", AacSampleRate(audio.SampleRate).ToString(CultureInfo.InvariantCulture)]);
            if (options.Format == VideoExportFormat.Hevc)
                encoding.AddRange(["-tag:v", "hvc1"]);
            encoding.AddRange(
            [
                "-t", Seconds(video.EditedDurationSeconds),
                "-metadata", $"comment={ExportMetadata.CreateComment()}",
                "-metadata:s:v:0", "rotate=0", "-movflags", "+faststart", destination
            ]);
            using var encoder = Start("ffmpeg", encoding);
            using var encoderCancellation = token.Register(() => Stop(encoder));
            var encodeErrors = ReadToEndOffPoolAsync(encoder.StandardError);
            try
            {
                await encodingPipe.ConnectAsync(encoder, encodeErrors, encoder: true, token);
                using var processor = new ExportFrameProcessor(video.Width, video.Height, settings, options.UseDirectX);
                var expected = lossless && options.Verification == VideoVerificationMode.Full ? new Crc64() : null;
                var sampleIndices = lossless && options.Verification == VideoVerificationMode.Quick
                    ? QuickFrameIndices(Math.Max(1, (long)Math.Ceiling(video.EditedDurationSeconds * video.FrameRate))) : null;
                Dictionary<long, string>? samples = sampleIndices is null ? null : [];
                long corrected = 0, frames = 0;
                byte[]? lastFrame = null;
                string? reportedBackend = null;
                string backend = "";
                string encoderName = options.Format switch
                {
                    VideoExportFormat.H264 => hardware ? "NVIDIA NVENC H.264" : "software libx264",
                    VideoExportFormat.Hevc => hardware ? "NVIDIA NVENC HEVC" : "software libx265",
                    _ => hardware ? "NVIDIA NVENC" : "software libx264rgb"
                };
                // Decoding, correction, and encoding overlap; correction keeps frame order for hashes and keyframe times.
                await RunFramePipelineAsync(checked(video.Width * video.Height * 4),
                    (pixels, stageToken) => ReadPixelsAsync(decodedPipe.Stream, pixels, stageToken),
                    (source, target, stageToken) =>
                    {
                        var frameSettings = options.Corrections?.Evaluate(video.TrimStartSeconds + corrected / video.FrameRate, settings)
                            ?? settings;
                        processor.ProcessInto(source, target, frameSettings, stageToken);
                        if (!lossless && HasTransparency(target))
                            throw new NotSupportedException("MP4 video export cannot preserve transparency. The original is unchanged.");
                        VideoFade.Apply(target, VideoFade.Factor(corrected, video.FrameRate, video.EditedDurationSeconds,
                            options.FadeInSeconds, options.FadeOutSeconds));
                        expected?.Append(target);
                        if (sampleIndices?.Contains(corrected) == true)
                            samples![corrected] = QuickFrameHash(target);
                        corrected++;
                        lastFrame = target;
                        return (processor.Backend, processor.VerificationIssue);
                    },
                    async (pixels, state, stageToken) =>
                    {
                        if (reportedBackend != state.Backend)
                        {
                            reportedBackend = state.Backend;
                            backend = $"Correction: {state.Backend}; encoding: {(hardware ? "HW" : "SW")} ({encoderName})";
                            if (state.VerificationIssue is { } issue)
                                statusProgress?.Report(new(VideoExportPhase.Rendering, Backend: backend, VerificationIssue: issue));
                            stage?.Report($"{backend}; {(lossless ? "lossless RGB + lossless PCM audio" : "high-quality compressed video + AAC audio")}.");
                        }
                        try { await encodingPipe.Stream.WriteAsync(pixels, stageToken).ConfigureAwait(false); }
                        catch (IOException ex) when (!stageToken.IsCancellationRequested)
                        {
                            throw new VideoEncoderException($"Video encoder stopped accepting frames: {ex.Message}");
                        }
                        frames++;
                        double fraction = frames / (video.EditedDurationSeconds * video.FrameRate);
                        progress?.Report(Math.Min(0.99, fraction));
                        statusProgress?.Report(new(VideoExportPhase.Rendering, Math.Min(1, fraction), backend));
                    }, token);
                await decoder.WaitForExitAsync(token);
                string decodeError = await decodeErrors;
                if (hardwareDecode && frames == 0)
                {
                    token.ThrowIfCancellationRequested();
                    throw new HardwareDecodingException(decodeError.Trim());
                }
                CheckExit(decoder, decodeError, token);
                if (frames == 0)
                    throw new InvalidDataException("The video did not contain any decodable frames.");
                statusProgress?.Report(new(VideoExportPhase.Finalizing, Backend: backend));
                stage?.Report("Finalizing MP4: finishing encoding and writing seek metadata...");
                encodingPipe.Dispose();
                await encoder.WaitForExitAsync(token);
                string error = await encodeErrors;
                if (encoder.ExitCode != 0)
                    throw new VideoEncoderException($"Video encoding failed: {error.Trim()}");
                statusProgress?.Report(new(VideoExportPhase.Verifying, 0, backend));
                stage?.Report(!lossless
                    ? options.Verification == VideoVerificationMode.MetadataOnly
                        ? "Checking exported stream metadata only; no video/audio decode checks..."
                        : $"Verifying compressed output: {options.Verification} structure and decode checks; not pixel/sample-exact..."
                    : options.Verification == VideoVerificationMode.Full
                    ? "Verifying decoded RGB pixels and PCM audio before saving (Full: every pixel and sample)..."
                    : "Quick verification: checking metadata and selected video/audio samples. Unsampled errors can be missed.");
                try
                {
                    void ReportVerification(double fraction)
                        => statusProgress?.Report(new(VideoExportPhase.Verifying, Math.Clamp(fraction, 0, 1), backend));
                    if (!lossless)
                        await VerifyCompressedExportAsync(video, destination, rotationDegrees, frames, audio, options, ReportVerification, token);
                    else if (options.Verification == VideoVerificationMode.Full)
                    {
                        string expectedHash = "CRC64=" + Convert.ToHexString(expected!.GetCurrentHash());
                        await VerifyExportAsync(destination, rotationDegrees, expectedHash, checked(frames * lastFrame!.LongLength), audio, audioHash,
                            ReportVerification, token);
                    }
                    else
                    {
                        // The pipeline has finished, so the last corrected buffer still holds the final frame.
                        samples![frames - 1] = QuickFrameHash(lastFrame!);
                        await VerifyQuickExportAsync(video, destination, rotationDegrees, frames, samples, audio, ReportVerification, token,
                            AudioFade(video, options));
                    }
                }
                catch (IOException ex) when (!token.IsCancellationRequested)
                {
                    string issue = $"Verification failed ({(hardware ? "hardware" : "software")} encoding): {ex.Message}";
                    statusProgress?.Report(new(VideoExportPhase.Verifying, Backend: backend, VerificationIssue: issue));
                    stage?.Report(issue);
                    throw;
                }
                stage?.Report(!lossless
                    ? options.Verification == VideoVerificationMode.MetadataOnly
                        ? $"{backend}; high-quality {options.Format} + AAC; metadata-only checks passed (video/audio decoding not checked)."
                        : $"{backend}; high-quality {options.Format} + AAC; {options.Verification} decode checks verified (not pixel/sample-exact)."
                    : options.Verification == VideoVerificationMode.Full
                    ? $"{backend}; lossless RGB/PCM; decoded CRC-64 verified."
                    : $"{backend}; lossless encoding; Quick verification passed (sampled video/audio only, not fully verified).");
            }
            catch (IOException ex) when (!token.IsCancellationRequested && encoder.HasExited && encoder.ExitCode != 0)
            {
                throw new VideoEncoderException($"Video encoding failed: {(await encodeErrors).Trim()} ({ex.Message})");
            }
            finally { await StopAsync(encoder); }
        }
        finally { await StopAsync(decoder); }
    }

    private static async Task VerifyExportAsync(string path, int rotationDegrees, string expectedHash, long expectedBytes,
        AudioExport? audio, (string Hash, long Bytes)? audioHash, Action<double> progress, CancellationToken token)
    {
        try
        {
            double totalBytes = expectedBytes + (double)(audioHash?.Bytes ?? 0);
            var actual = await HashDecodedVideoAsync(path, rotationDegrees, token, bytes => progress(bytes / totalBytes));
            if (actual.Bytes != expectedBytes || !actual.Hash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new VideoEncoderException("Decoded RGB pixels did not match the corrected frames. No output was accepted. H.264 cannot preserve video alpha.");
            if (audio is not null)
            {
                var actualAudio = await ReadAudioExportAsync(path, token);
                if (actualAudio is null || actualAudio.SampleRate != audio.SampleRate || actualAudio.Channels != audio.Channels
                    || audio.Layout.Length > 0 && actualAudio.Layout != audio.Layout)
                    throw new VideoEncoderException($"Audio format changed: {audio.SampleRate} Hz, {audio.Channels} channels ({audio.Layout}) -> " +
                        $"{actualAudio?.SampleRate} Hz, {actualAudio?.Channels} channels ({actualAudio?.Layout}). No output was accepted.");
                var actualHash = await AudioHashAsync(path, audio, null, token, bytes => progress((expectedBytes + bytes) / totalBytes));
                if (audioHash is not { } expectedAudio || actualHash.Bytes != expectedAudio.Bytes
                    || !string.Equals(expectedAudio.Hash, actualHash.Hash, StringComparison.OrdinalIgnoreCase))
                    throw new VideoEncoderException("Decoded audio did not match the selected source samples. No output was accepted.");
            }
        }
        catch (InvalidDataException ex)
        {
            throw new VideoEncoderException($"Lossless output could not be verified: {ex.Message}");
        }
    }

    internal static Task<(string Hash, long Bytes)> HashDecodedVideoAsync(string path, int rotationDegrees, CancellationToken token,
        Action<long>? progress = null)
    {
        string inverse = rotationDegrees switch
        {
            90 => "transpose=cclock",
            180 => "hflip,vflip",
            270 => "transpose=clock",
            _ => "null"
        };
        return HashAsync(
            ["-v", "error", "-nostdin", "-noautorotate", "-i", path, "-map", "0:v:0",
                "-an", "-sn", "-dn", "-vf", inverse, "-pix_fmt", "bgra", "-fps_mode", "passthrough",
                "-threads:v", "1", "-f", "rawvideo"], token, progress);
    }

    private static async Task<AudioExport?> ReadAudioExportAsync(string path, CancellationToken token, bool lossless = true)
    {
        token.ThrowIfCancellationRequested();
        using var probe = Start("ffprobe",
            ["-v", "error", "-select_streams", "a:0", "-show_entries", "stream=sample_fmt,sample_rate,channels,channel_layout,duration,start_time,codec_name", "-of", "json", "-i", path]);
        using var cancellation = token.Register(() => Stop(probe));
        var errors = ReadToEndOffPoolAsync(probe.StandardError);
        var output = ReadToEndOffPoolAsync(probe.StandardOutput);
        try
        {
            string json = await output;
            await probe.WaitForExitAsync(token);
            CheckExit(probe, await errors, token);
            using var document = JsonDocument.Parse(json);
            var streams = document.RootElement.GetProperty("streams");
            if (streams.GetArrayLength() == 0)
                return null;
            string format = Text(streams[0], "sample_fmt");
            string codec = format switch
            {
                "flt" or "fltp" => "pcm_f32le",
                "dbl" or "dblp" => "pcm_f64le",
                "s64" or "s64p" when !lossless => "pcm_s64le",
                "s64" or "s64p" => throw new NotSupportedException("64-bit integer audio is not supported by this lossless MP4 exporter. It will not be narrowed or converted to floating point."),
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
            return new AudioExport(codec, rate, channels, layout, Number(Text(streams[0], "duration")),
                Text(streams[0], "codec_name"), Number(Text(streams[0], "start_time")));
        }
        finally { await StopAsync(probe); }
    }

    private static string? AudioFade(VideoInfo video, VideoExportOptions options)
        => VideoFade.AudioFilter(video.EditedDurationSeconds, options.FadeInSeconds, options.FadeOutSeconds);

    private static Task<(string Hash, long Bytes)> AudioHashAsync(string path, AudioExport audio, VideoInfo? trim, CancellationToken token,
        Action<long>? progress = null, string? filter = null)
    {
        List<string> arguments = ["-v", "error", "-nostdin"];
        if (trim is not null)
            arguments.AddRange(["-ss", Seconds(trim.TrimStartSeconds)]);
        arguments.AddRange(["-i", path, "-map", "0:a:0", "-vn"]);
        if (trim is not null)
            arguments.AddRange(["-t", Seconds(trim.EditedDurationSeconds)]);
        if (filter is not null)
            arguments.AddRange(["-af", filter]);
        arguments.AddRange(["-c:a", audio.Codec, "-f", audio.Codec["pcm_".Length..]]);
        return HashAsync(arguments, token, progress);
    }

    private static async Task<(string Hash, long Bytes)> HashAsync(IEnumerable<string> arguments, CancellationToken token,
        Action<long>? progress = null)
    {
        token.ThrowIfCancellationRequested();
        using var pipe = new ExportPipe(PipeDirection.In);
        // Skip the overwrite probe: it opens and closes the pipe before the real output.
        using var process = Start("ffmpeg", ["-y", "-xerror", "-err_detect", "explode", .. arguments, pipe.Url]);
        using var cancellation = token.Register(() => Stop(process));
        var errors = ReadToEndOffPoolAsync(process.StandardError);
        try
        {
            await pipe.ConnectAsync(process, errors, encoder: false, token);
            var hash = new Crc64();
            byte[] buffer = GC.AllocateUninitializedArray<byte>(1024 * 1024);
            long total = 0, lastProgress = 0;
            int count;
            while ((count = await pipe.Stream.ReadAsync(buffer, token)) != 0)
            {
                hash.Append(buffer.AsSpan(0, count));
                total += count;
                if (lastProgress == 0 || Stopwatch.GetElapsedTime(lastProgress).TotalMilliseconds >= 250)
                {
                    progress?.Invoke(total);
                    lastProgress = Stopwatch.GetTimestamp();
                }
            }
            await process.WaitForExitAsync(token);
            token.ThrowIfCancellationRequested();
            CheckExit(process, await errors, token);
            progress?.Invoke(total);
            token.ThrowIfCancellationRequested();
            return ("CRC64=" + Convert.ToHexString(hash.GetCurrentHash()), total);
        }
        finally { await StopAsync(process); }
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

    // Redirected process streams use synchronous handles, so their "async" reads block thread-pool workers.
    // Text output is drained on a dedicated thread instead; killing the process ends the stream.
    private static Task<string> ReadToEndOffPoolAsync(StreamReader reader)
        => Task.Factory.StartNew(static state => ((StreamReader)state!).ReadToEnd(), reader, CancellationToken.None,
            TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);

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

    // Kill sets the exit code at once, so HasExited and WaitForExitAsync report an exit while Windows is still closing
    // the process's handles; a killed GPU decoder keeps its input locked for about 100 ms. Waiting on the process object
    // lets callers move, recycle, or delete the file as soon as a read ends. A natural exit is signaled within milliseconds.
    private static async Task StopAsync(Process process)
    {
        Stop(process);
        SafeProcessHandle handle = process.SafeHandle;
        bool referenced = false;
        try
        {
            handle.DangerousAddRef(ref referenced);
            using var exit = new ProcessExitHandle(handle);
            var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var registration = ThreadPool.RegisterWaitForSingleObject(exit,
                static (state, timedOut) => ((TaskCompletionSource<bool>)state!).TrySetResult(!timedOut), exited,
                millisecondsTimeOutInterval: 2000, executeOnlyOnce: true);
            bool signaled = await exited.Task.ConfigureAwait(false);
            registration.Unregister(null);
            if (!signaled)
            {
                Volatile.Write(ref lastCleanupWarning, $"{DateTime.Now:HH:mm:ss}: Video process cleanup failed: it did not exit within 2 seconds.");
                Trace.TraceWarning(LastCleanupWarning);
            }
        }
        finally
        {
            if (referenced)
                handle.DangerousRelease();
        }
    }

    private sealed class ProcessExitHandle : WaitHandle
    {
        internal ProcessExitHandle(SafeProcessHandle process)
            => SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), ownsHandle: false);
    }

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

    // WaitForExitAsync does not observe a token once the process has exited, so a process killed by cancellation
    // would otherwise be reported as a tool failure.
    private static void CheckExit(Process process, string error, CancellationToken token)
    {
        if (process.ExitCode == 0)
            return;
        token.ThrowIfCancellationRequested();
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
