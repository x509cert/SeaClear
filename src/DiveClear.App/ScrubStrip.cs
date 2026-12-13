namespace DiveClear.App;

/// <summary>
/// Small frames sampled evenly across a whole video and decoded once in the background, so scrubbing can show the picture
/// under the pointer at once instead of waiting for FFmpeg to seek. Frames use the playback size and fill in order from the
/// start of the source. Times are source-media seconds, so trimming does not invalidate a strip.
/// </summary>
internal sealed class ScrubStrip
{
    /// <summary>Upper bound on the decoded pixels a strip holds.</summary>
    internal const long MaximumBytes = 128L * 1024 * 1024;

    private readonly byte[]?[] frames;
    private int count;
    private volatile bool complete;

    internal ScrubStrip(VideoInfo video)
    {
        ArgumentNullException.ThrowIfNull(video);
        Path = video.Path;
        (Width, Height) = (video with { FullResolutionPreview = false }).PlaybackSize;
        long frameBytes = 4L * Width * Height;
        int capacity = (int)Math.Clamp(MaximumBytes / frameBytes, 1, int.MaxValue);
        double sourceFrames = Math.Max(1, Math.Ceiling(video.DurationSeconds * video.FrameRate - 0.000001));
        // Whole source frames between samples, so every sample is a real frame of a constant-rate video.
        int step = (int)Math.Max(1, Math.Ceiling(sourceFrames / capacity));
        Interval = step / video.FrameRate;
        frames = new byte[]?[(int)Math.Min(capacity, Math.Ceiling(sourceFrames / step))];
    }

    internal string Path { get; }
    internal int Width { get; }
    internal int Height { get; }
    /// <summary>Source seconds between consecutive frames; frame <c>i</c> shows source time <c>i * Interval</c>.</summary>
    internal double Interval { get; }
    internal int Capacity => frames.Length;
    internal int FrameLength => checked(Width * Height * 4);
    internal int Count => Volatile.Read(ref count);
    /// <summary>True once the decoder has delivered every frame it will produce.</summary>
    internal bool IsComplete => complete;

    /// <summary>Appends the next frame. Only the single builder calls this; readers may run concurrently.</summary>
    internal bool Add(byte[] pixels)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Length != FrameLength)
            throw new ArgumentException("The frame must match the strip size.", nameof(pixels));
        int next = count;
        if (next >= frames.Length)
            return false;
        frames[next] = pixels;
        Volatile.Write(ref count, next + 1);
        return true;
    }

    internal void MarkComplete() => complete = true;

    /// <summary>
    /// The decoded frame nearest <paramref name="seconds"/>, or null while that part of the video is still decoding. Frames
    /// are never modified after <see cref="Add"/>, so callers may read them but must copy them before changing pixels.
    /// </summary>
    internal (byte[] Pixels, int Index)? Find(double seconds)
    {
        if (!double.IsFinite(seconds))
            return null;
        int built = Count;
        int index = (int)Math.Clamp(Math.Round(Math.Max(0, seconds) / Interval), 0, int.MaxValue);
        if (index >= built)
        {
            if (!complete || built == 0)
                return null;
            index = built - 1;
        }
        return (frames[index]!, index);
    }
}
