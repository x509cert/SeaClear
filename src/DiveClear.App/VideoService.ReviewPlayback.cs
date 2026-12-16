using System.Runtime.CompilerServices;

namespace DiveClear.App;

public static partial class VideoService
{
    private readonly record struct ReviewSegment(long First, long Count, int Stride, bool Reverse)
    {
        internal long Offset(long index) => Reverse ? Math.Max(0, Count - 1 - index * Stride) : Math.Min(Count - 1, index * Stride);

        internal string Filter(VideoInfo video)
        {
            var (width, height) = video.PlaybackSize;
            // Trim and downsample before reverse: FFmpeg buffers every frame reaching that filter.
            string select = Reverse ? $"not(mod({Count - 1}-n,{Stride}))" : $"not(mod(n,{Stride}))+eq(n,{Count - 1})";
            if (Reverse && First == 0)
                select += "+eq(n,0)";
            return $"fps={video.RateText}:eof_action=pass,trim=end_frame={Count},select='{select}',scale={width}:{height}"
                + (Reverse ? ",reverse" : "");
        }
    }

    internal static int ReviewStride(VideoInfo video, int speed)
        => Math.Max(1, (int)Math.Ceiling(video.FrameRate * Math.Abs(speed) / 30));

    private static async IAsyncEnumerable<(PhotoFrame Frame, double Position)> ReadReviewPlaybackAsync(
        VideoInfo video, double seconds, int speed, bool previewCut, Func<byte[]> acquire,
        [EnumeratorCancellation] CancellationToken token)
    {
        int stride = ReviewStride(video, speed);
        long total = Math.Max(1, (long)Math.Round(video.EditedDurationSeconds * video.FrameRate));
        long start = Math.Clamp((long)Math.Round((seconds - video.TrimStartSeconds) * video.FrameRate), 0, total - 1);
        long edge = Math.Max(1, (long)Math.Round(2 * video.FrameRate));
        IEnumerable<(long First, long Count)> Ranges()
        {
            if (previewCut)
            {
                if (total <= 2 * edge)
                    yield return (0, total);
                else
                {
                    yield return (0, edge);
                    yield return (total - edge, edge);
                }
            }
            else if (speed < 0)
            {
                // Reserve one of the 48 slots for frame zero when the stride would skip it.
                int chunk = stride == 1 ? 48 : 47 * stride;
                for (long end = start + 1; end > 0; end -= chunk)
                {
                    long first = Math.Max(0, end - chunk);
                    yield return (first, end - first);
                }
            }
            else
                yield return (start, total - start);
        }
        foreach (var (first, count) in Ranges())
        {
            double position = video.TrimStartSeconds + first / video.FrameRate;
            await foreach (var frame in ReadPlaybackCoreAsync(video, position, acquire, token,
                new ReviewSegment(first, count, stride, speed < 0)).ConfigureAwait(false))
                yield return frame;
        }
    }
}
