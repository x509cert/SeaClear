using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;

namespace DiveClear.App;

public static partial class VideoService
{
    /// <summary>
    /// Decodes the frames of <paramref name="strip"/> in one background FFmpeg pass over the whole source, adding each as it
    /// arrives so scrubbing can use the decoded part while the rest is still decoding. Uses GPU decoding where available
    /// and retries in software when the GPU decoder produces nothing.
    /// </summary>
    internal static async Task BuildScrubStripAsync(VideoInfo video, ScrubStrip strip, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(video);
        ArgumentNullException.ThrowIfNull(strip);
        bool hardware = CanDecodeInHardware(video);
        try
        {
            await BuildScrubStripAttemptAsync(video, strip, hardware, token).ConfigureAwait(false);
        }
        catch (HardwareDecodingException ex)
        {
            token.ThrowIfCancellationRequested();
            Trace.TraceWarning($"Hardware video decoding failed for scrub frames; using software decoding: {ex.Message}");
            await BuildScrubStripAttemptAsync(video, strip, false, token).ConfigureAwait(false);
            HardwareDecodingFailed = true;
        }
        strip.MarkComplete();
    }

    private static async Task BuildScrubStripAttemptAsync(VideoInfo video, ScrubStrip strip, bool hardware, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string rate = (1 / strip.Interval).ToString("0.##########", CultureInfo.InvariantCulture);
        using var pipe = new ExportPipe(PipeDirection.In);
        List<string> arguments = ["-v", "error", "-nostdin", "-y"];
        if (hardware)
            arguments.AddRange(HardwareDecodingArguments);
        arguments.AddRange(
        [
            "-i", video.Path, "-map", "0:v:0", "-an", "-sn", "-dn",
            // Timestamps start at zero like playback's, so frame i is source time i * Interval.
            "-vf", $"{DecodedFormat(video, hardware)}setpts=PTS-STARTPTS,fps={rate},scale={strip.Width}:{strip.Height},setsar=1",
            "-frames:v", strip.Capacity.ToString(CultureInfo.InvariantCulture),
            "-pix_fmt", "bgra", "-f", "rawvideo", pipe.Url
        ]);
        // Below-normal priority keeps playback, seeks, and the interface ahead of this read.
        using var process = Start("ffmpeg", arguments, background: true);
        using var cancellation = token.Register(() => Stop(process));
        var errors = ReadToEndOffPoolAsync(process.StandardError);
        int received = 0;
        try
        {
            bool connected = await pipe.TryConnectAsync(process, token).ConfigureAwait(false);
            while (connected && strip.Count < strip.Capacity)
            {
                var pixels = GC.AllocateUninitializedArray<byte>(strip.FrameLength);
                if (!await ReadPixelsAsync(pipe.Stream, pixels, token).ConfigureAwait(false))
                    break;
                strip.Add(pixels);
                received++;
            }
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            string error = await errors.ConfigureAwait(false);
            if (hardware && received == 0)
                throw new HardwareDecodingException(error.Trim());
            CheckExit(process, error, token);
        }
        finally { await StopAsync(process).ConfigureAwait(false); }
    }
}
