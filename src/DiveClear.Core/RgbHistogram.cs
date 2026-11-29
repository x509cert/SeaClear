using System.Buffers;

namespace DiveClear.Core;

public sealed class RgbHistogram
{
    private readonly int[] red, green, blue;
    public IReadOnlyList<int> Red { get; }
    public IReadOnlyList<int> Green { get; }
    public IReadOnlyList<int> Blue { get; }
    public int SampleCount { get; }
    public int PeakCount { get; }

    internal ReadOnlySpan<int> RedSpan => red;
    internal ReadOnlySpan<int> GreenSpan => green;
    internal ReadOnlySpan<int> BlueSpan => blue;

    private RgbHistogram(int[] red, int[] green, int[] blue, int sampleCount)
    {
        this.red = red;
        this.green = green;
        this.blue = blue;
        Red = Array.AsReadOnly(red);
        Green = Array.AsReadOnly(green);
        Blue = Array.AsReadOnly(blue);
        SampleCount = sampleCount;
        int peak = 0;
        for (int i = 0; i < 256; i++)
        {
            int channelMax = Math.Max(red[i], Math.Max(green[i], blue[i]));
            if (channelMax > peak)
                peak = channelMax;
        }
        PeakCount = peak;
    }

    /// <summary>Counts 8-bit sRGB channels in straight-alpha BGRA32 pixels, excluding fully transparent pixels.</summary>
    public static RgbHistogram Calculate(byte[] pixels, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Length % 4 != 0)
            throw new ArgumentException("The pixel buffer must contain complete BGRA32 pixels.", nameof(pixels));
        cancellationToken.ThrowIfCancellationRequested();
        int[] red = new int[256], green = new int[256], blue = new int[256];
        if (pixels.Length >= 1048576 && Environment.ProcessorCount > 1)
            return CalculateParallel(pixels, red, green, blue, cancellationToken);
        int count = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if ((i & 4095) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (pixels[i + 3] == 0)
                continue;
            blue[pixels[i]]++;
            green[pixels[i + 1]]++;
            red[pixels[i + 2]]++;
            count++;
        }
        return new(red, green, blue, count);
    }

    private static RgbHistogram CalculateParallel(byte[] pixels, int[] red, int[] green, int[] blue, CancellationToken token)
    {
        const int blockSize = 65536;
        int blocks = (pixels.Length - 1) / blockSize + 1;
        int count = 0;
        var gate = new object();
        Parallel.For(0, blocks, new ParallelOptions { CancellationToken = token },
            static () =>
            {
                var local = ArrayPool<int>.Shared.Rent(769);
                local.AsSpan(0, 769).Clear();
                return local;
            }, (block, _, local) =>
            {
                int start = block * blockSize;
                int end = (int)Math.Min((long)start + blockSize, pixels.Length);
                for (int i = start; i < end; i += 4)
                {
                    if ((i & 4095) == 0)
                        token.ThrowIfCancellationRequested();
                    if (pixels[i + 3] == 0)
                        continue;
                    local[pixels[i]]++;
                    local[256 + pixels[i + 1]]++;
                    local[512 + pixels[i + 2]]++;
                    local[768]++;
                }
                return local;
            }, local =>
            {
                // Merge once per worker; pixel counting never contends on shared bins.
                try
                {
                    lock (gate)
                    {
                        for (int i = 0; i < 256; i++)
                        {
                            blue[i] += local[i];
                            green[i] += local[256 + i];
                            red[i] += local[512 + i];
                        }
                        count += local[768];
                    }
                }
                finally { ArrayPool<int>.Shared.Return(local); }
            });
        return new(red, green, blue, count);
    }
}
