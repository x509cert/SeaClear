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
        PeakCount = bins.Max();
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
        int orientedWidth = rotationDegrees % 180 == 0 ? width : height;
        for (int y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                int pixel = (y * width + x) * 4;
                if (pixels[pixel + 3] == 0)
                    continue;
                int orientedX = rotationDegrees switch
                {
                    90 => height - 1 - y,
                    180 => width - 1 - x,
                    270 => y,
                    _ => x
                };
                int column = (int)((long)orientedX * Columns / orientedWidth);
                bins[column * 256 + pixels[pixel + 2]]++;
                bins[(Columns + column) * 256 + pixels[pixel + 1]]++;
                bins[(2 * Columns + column) * 256 + pixels[pixel]]++;
                count++;
            }
        }
        return new(bins, count);
    }
}
