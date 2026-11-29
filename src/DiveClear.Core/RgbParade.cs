using System.Buffers;
using System.Runtime.InteropServices;

namespace DiveClear.Core;

/// <summary>Spatial sRGB waveform density: channels R/G/B, image columns, then levels 0-255.</summary>
public sealed class RgbParade
{
    public const int Columns = 96;
    private readonly int[] bins;
    public int SampleCount { get; }
    public int PeakCount { get; }

    private RgbParade(int[] bins, int sampleCount)
    {
        this.bins = bins;
        SampleCount = sampleCount;
        int peak = 0;
        foreach (int value in bins)
            if (value > peak)
                peak = value;
        PeakCount = peak;
    }

    public int this[int channel, int column, int level]
    {
        get
        {
            if ((uint)channel >= 3 || (uint)column >= Columns || (uint)level >= 256)
                throw new ArgumentOutOfRangeException(nameof(channel));
            return bins[(channel * Columns + column) * 256 + level];
        }
    }

    public static RgbParade Calculate(ReadOnlySpan<byte> pixels, int width, int height,
        int rotationDegrees = 0, CancellationToken token = default)
        => CalculateInto(pixels, width, height, new int[3 * Columns * 256], rotationDegrees, token);

    /// <summary>Uses caller-owned bins, which must not be changed while the returned parade is being read.</summary>
    public static RgbParade CalculateInto(ReadOnlySpan<byte> pixels, int width, int height, int[] bins,
        int rotationDegrees = 0, CancellationToken token = default)
    {
        if (width <= 0 || height <= 0 || pixels.Length % 4 != 0 || (long)width * height != pixels.Length / 4)
            throw new ArgumentException("The pixel buffer must contain exactly width * height BGRA32 pixels.");
        if (rotationDegrees is not (0 or 90 or 180 or 270))
            throw new ArgumentOutOfRangeException(nameof(rotationDegrees));
        ArgumentNullException.ThrowIfNull(bins);
        if (bins.Length != 3 * Columns * 256)
            throw new ArgumentException("The bins must cover all parade channels, columns, and levels.", nameof(bins));
        token.ThrowIfCancellationRequested();
        Array.Clear(bins);
        int count = 0;
        const int greenBase = Columns * 256;
        const int blueBase = 2 * Columns * 256;
        bool allVisible = BitConverter.IsLittleEndian
            && MemoryMarshal.Cast<byte, uint>(pixels).IndexOfAnyInRange(0u, 0x00FF_FFFFu) < 0;
        if (rotationDegrees is 0 or 180)
        {
            int[] rented = ArrayPool<int>.Shared.Rent(width);
            try
            {
                Span<int> colOffsets = rented.AsSpan(0, width);
                if (rotationDegrees == 0)
                    for (int x = 0; x < width; x++)
                        colOffsets[x] = (int)((long)x * Columns / width) * 256;
                else
                    for (int x = 0; x < width; x++)
                        colOffsets[x] = (int)((long)(width - 1 - x) * Columns / width) * 256;
                int stride = width * 4;
                for (int y = 0; y < height; y++)
                {
                    token.ThrowIfCancellationRequested();
                    ReadOnlySpan<byte> row = pixels.Slice(y * stride, stride);
                    if (allVisible)
                    {
                        for (int x = 0; x < width; x++)
                        {
                            int pixel = x * 4;
                            int colOffset = colOffsets[x];
                            bins[colOffset + row[pixel + 2]]++;
                            bins[greenBase + colOffset + row[pixel + 1]]++;
                            bins[blueBase + colOffset + row[pixel]]++;
                        }
                        count += width;
                    }
                    else
                    {
                        for (int x = 0; x < width; x++)
                        {
                            int pixel = x * 4;
                            if (row[pixel + 3] == 0)
                                continue;
                            int colOffset = colOffsets[x];
                            bins[colOffset + row[pixel + 2]]++;
                            bins[greenBase + colOffset + row[pixel + 1]]++;
                            bins[blueBase + colOffset + row[pixel]]++;
                            count++;
                        }
                    }
                }
            }
            finally { ArrayPool<int>.Shared.Return(rented); }
        }
        else
        {
            int stride = width * 4;
            for (int y = 0; y < height; y++)
            {
                token.ThrowIfCancellationRequested();
                int orientedX = rotationDegrees == 90 ? height - 1 - y : y;
                int colOffset = (int)((long)orientedX * Columns / height) * 256;
                ReadOnlySpan<byte> row = pixels.Slice(y * stride, stride);
                if (allVisible)
                {
                    for (int pixel = 0; pixel < stride; pixel += 4)
                    {
                        bins[colOffset + row[pixel + 2]]++;
                        bins[greenBase + colOffset + row[pixel + 1]]++;
                        bins[blueBase + colOffset + row[pixel]]++;
                    }
                    count += width;
                }
                else
                {
                    for (int pixel = 0; pixel < stride; pixel += 4)
                    {
                        if (row[pixel + 3] == 0)
                            continue;
                        bins[colOffset + row[pixel + 2]]++;
                        bins[greenBase + colOffset + row[pixel + 1]]++;
                        bins[blueBase + colOffset + row[pixel]]++;
                        count++;
                    }
                }
            }
        }
        return new(bins, count);
    }
}
