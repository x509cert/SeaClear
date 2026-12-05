using System.Buffers;

namespace DiveClear.Core;

public readonly record struct PhotoBlurAnalysis(
    double SharpnessScore,
    double PeakEdgeStrength,
    bool IsBlurry);

/// <summary>
/// Estimates whether an underwater photo is out of focus or motion-blurred from a BGRA32 buffer.
/// Uses pre-smoothed tiled high-frequency energy so smooth blue water or macro bokeh around a sharp
/// subject does not trigger false positives, while capping per-pixel spikes so backscatter specks
/// cannot mask a soft image.
/// </summary>
public static class PhotoBlurDetector
{
    /// <summary>Default score threshold below which a photo (normalized near 800 px long edge) is flagged as blurry.</summary>
    public const double DefaultBlurThreshold = 4.0;

    private const int MinDimension = 16;
    private const float PixelResponseCap = 35f;

    public static PhotoBlurAnalysis Analyze(byte[] bgraPixels, int width, int height,
        double blurThreshold = DefaultBlurThreshold, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bgraPixels);
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Image dimensions must be positive.");
        if ((long)width * height * 4 != bgraPixels.Length)
            throw new ArgumentException("Pixel buffer length does not match width * height * 4.", nameof(bgraPixels));
        if (!double.IsFinite(blurThreshold) || blurThreshold < 0)
            throw new ArgumentOutOfRangeException(nameof(blurThreshold));

        if (width < MinDimension || height < MinDimension)
            return new PhotoBlurAnalysis(0, 0, true);

        int count = width * height;
        cancellationToken.ThrowIfCancellationRequested();
        float[] scratch = ArrayPool<float>.Shared.Rent(2 * count);
        try
        {
            return Analyze(bgraPixels, width, height, blurThreshold, cancellationToken,
                scratch.AsSpan(0, count), scratch.AsSpan(count, count));
        }
        finally { ArrayPool<float>.Shared.Return(scratch); }
    }

    private static PhotoBlurAnalysis Analyze(byte[] bgraPixels, int width, int height, double blurThreshold,
        CancellationToken cancellationToken, Span<float> smoothed, Span<float> horizontal)
    {
        // The vertical pass can overwrite luma once the horizontal pass is complete.
        Span<float> luma = smoothed;
        for (int i = 0; i < luma.Length; i++)
        {
            int offset = i * 4;
            luma[i] = 0.0722f * bgraPixels[offset] + 0.7152f * bgraPixels[offset + 1] + 0.2126f * bgraPixels[offset + 2];
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Separable [1, 2, 1] / 4 pre-smoothing attenuates single-pixel sensor noise and tiny backscatter specks
        // while preserving true focused edges.
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            horizontal[row] = luma[row];
            for (int x = 1; x < width - 1; x++)
                horizontal[row + x] = 0.25f * (luma[row + x - 1] + 2f * luma[row + x] + luma[row + x + 1]);
            horizontal[row + width - 1] = luma[row + width - 1];
        }

        cancellationToken.ThrowIfCancellationRequested();

        horizontal[..width].CopyTo(smoothed);
        for (int y = 1; y < height - 1; y++)
        {
            int prev = (y - 1) * width;
            int row = y * width;
            int next = (y + 1) * width;
            for (int x = 0; x < width; x++)
                smoothed[row + x] = 0.25f * (horizontal[prev + x] + 2f * horizontal[row + x] + horizontal[next + x]);
        }
        horizontal[^width..].CopyTo(smoothed[^width..]);

        cancellationToken.ThrowIfCancellationRequested();

        // Divide the frame into tiles (~8x6 on landscape, ~6x8 on portrait) so sharp subjects surrounded by
        // smooth open water or macro bokeh still score high in their local subject tiles.
        int cols = Math.Clamp(width / 80, 3, 10);
        int rows = Math.Clamp(height / 80, 3, 10);
        int tileCount = cols * rows;
        double[] tileScores = new double[tileCount];
        double[] tileEdges = new double[tileCount];
        int validTiles = 0;

        for (int ty = 0; ty < rows; ty++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int y0 = Math.Max(1, ty * height / rows);
            int y1 = Math.Min(height - 1, (ty + 1) * height / rows);
            for (int tx = 0; tx < cols; tx++)
            {
                int x0 = Math.Max(1, tx * width / cols);
                int x1 = Math.Min(width - 1, (tx + 1) * width / cols);

                double lxSumSq = 0;
                double lySumSq = 0;
                double gradSum = 0;
                int pixels = 0;
                for (int y = y0; y < y1; y++)
                {
                    int prev = (y - 1) * width;
                    int row = y * width;
                    int next = (y + 1) * width;
                    for (int x = x0; x < x1; x++)
                    {
                        if (bgraPixels[(row + x) * 4 + 3] == 0)
                            continue;
                        float center = smoothed[row + x];
                        // Measure horizontal and vertical second-derivative curvature separately so 1D directional
                        // motion blur collapses the tile score instead of hiding behind the perpendicular axis.
                        float lx = MathF.Min(MathF.Abs(2f * center - smoothed[row + x - 1] - smoothed[row + x + 1]), PixelResponseCap);
                        float ly = MathF.Min(MathF.Abs(2f * center - smoothed[prev + x] - smoothed[next + x]), PixelResponseCap);
                        lxSumSq += lx * lx;
                        lySumSq += ly * ly;

                        float gx = smoothed[row + x + 1] - smoothed[row + x - 1];
                        float gy = smoothed[next + x] - smoothed[prev + x];
                        float grad = MathF.Min(MathF.Sqrt(gx * gx + gy * gy), PixelResponseCap * 2f);
                        gradSum += grad;
                        pixels++;
                    }
                }

                if (pixels > 0)
                {
                    double lxRms = Math.Sqrt(lxSumSq / pixels);
                    double lyRms = Math.Sqrt(lySumSq / pixels);
                    tileScores[validTiles] = Math.Sqrt(lxRms * lyRms);
                    tileEdges[validTiles] = gradSum / pixels;
                    validTiles++;
                }
            }
        }

        if (validTiles == 0)
            return new PhotoBlurAnalysis(0, 0, true);

        Array.Sort(tileScores, 0, validTiles);
        Array.Sort(tileEdges, 0, validTiles);

        // Average the sharpest ~8% of tiles (minimum 2 when available) so a single noisy hotspot cannot
        // masquerade as focus while small sharp macro subjects still score cleanly.
        int topCount = Math.Clamp((int)Math.Ceiling(validTiles * 0.08), 1, validTiles);
        if (validTiles >= 4)
            topCount = Math.Max(2, topCount);

        double sharpnessSum = 0;
        double edgeSum = 0;
        for (int i = validTiles - topCount; i < validTiles; i++)
        {
            sharpnessSum += tileScores[i];
            edgeSum += tileEdges[i];
        }

        double sharpness = sharpnessSum / topCount;
        double peakEdge = edgeSum / topCount;
        return new PhotoBlurAnalysis(sharpness, peakEdge, sharpness < blurThreshold);
    }
}
