using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;

namespace DiveClear.Core;

public enum RedChannelState { Usable, Weak, Absent }

/// <summary>The overall cast of an image: None when red is close to green and blue.</summary>
public enum ColorCast { None, Blue, Cyan, Green }

public enum RestorationVerdict { Good, Fair, Poor, VeryPoor }

/// <summary>8-bit level statistics of one channel over the visible pixels. Percentiles use the nearest-rank method.</summary>
public readonly record struct ChannelStatistics(double Mean, double StandardDeviation, int P1, int P5, int P50, int P95, int P99,
    double ClippedPercent, double ZeroPercent)
{
    /// <summary>The spread between the 1st and 99th percentiles, in levels.</summary>
    public int Range => P99 - P1;
}

/// <summary>Channel statistics of the visible (alpha != 0) pixels of a BGRA32 image, measured on the encoded 8-bit values.</summary>
public sealed class ImageStatistics
{
    private const int ResidualBins = 2041;

    private ImageStatistics() { }

    public int Width { get; private init; }
    public int Height { get; private init; }
    public long PixelCount { get; private init; }
    public ChannelStatistics Red { get; private init; }
    public ChannelStatistics Green { get; private init; }
    public ChannelStatistics Blue { get; private init; }
    /// <summary>Rec. 709 luma (Y') of the encoded values.</summary>
    public ChannelStatistics Luma { get; private init; }
    /// <summary>Percent of visible pixels with luma 3 or less.</summary>
    public double CrushedPercent { get; private init; }
    /// <summary>
    /// Robust noise estimates in levels from the median 3x3 Laplacian residual of fully opaque neighborhoods; NaN when the
    /// image has none. Compression and in-camera noise reduction hide some noise.
    /// </summary>
    public double RedNoise { get; private init; }
    public double GreenNoise { get; private init; }
    public double BlueNoise { get; private init; }
    /// <summary>Pearson correlations between channels; NaN when a channel is constant.</summary>
    public double RedGreenCorrelation { get; private init; }
    public double RedBlueCorrelation { get; private init; }
    public double GreenBlueCorrelation { get; private init; }
    /// <summary>Percent of visible pixels whose red exceeds both green and blue by more than 16 levels.</summary>
    public double RedDominantPercent { get; private init; }
    public double RedToGreen => Green.Mean > 0 ? Red.Mean / Green.Mean : double.NaN;
    public double BlueToGreen => Green.Mean > 0 ? Blue.Mean / Green.Mean : double.NaN;

    public ColorCast Cast
    {
        get
        {
            if (Red.Mean >= 0.8 * Math.Max(Green.Mean, Blue.Mean))
                return ColorCast.None;
            if (Blue.Mean >= 1.05 * Green.Mean)
                return ColorCast.Blue;
            return Green.Mean >= 1.15 * Blue.Mean ? ColorCast.Green : ColorCast.Cyan;
        }
    }

    /// <summary>Compares red with the stronger of green and blue, the channels Apply Red Filter rebuilds red from.</summary>
    public RedChannelState RedState
    {
        get
        {
            if (Red.P99 <= 16 || Red.Range <= 8)
                return RedChannelState.Absent;
            int referencePeak = Math.Max(Green.P99, Blue.P99);
            double referenceMean = Math.Max(Green.Mean, Blue.Mean);
            return Red.P99 < 0.35 * referencePeak || Red.Mean < 0.25 * referenceMean || Red.Range <= 40
                ? RedChannelState.Weak : RedChannelState.Usable;
        }
    }

    public static ImageStatistics Calculate(byte[] pixels, int width, int height, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (width <= 0 || height <= 0 || (long)width * height * 4 != pixels.Length)
            throw new ArgumentException("The pixel buffer must contain exactly width * height BGRA32 pixels.");
        token.ThrowIfCancellationRequested();
        // Little-endian BGRA pixels read as uint carry alpha in the top byte; otherwise each neighborhood is checked.
        bool allVisible = BitConverter.IsLittleEndian
            && MemoryMarshal.Cast<byte, uint>(pixels.AsSpan()).IndexOfAnyInRange(0u, 0x00FF_FFFFu) < 0;
        var total = new Totals();
        var gate = new Lock();
        // Rows merge with integer adds, so the result does not depend on scheduling.
        Parallel.For(0, height, new ParallelOptions { CancellationToken = token }, () => new Partial(),
            (y, _, partial) => partial.AddRow(pixels, width, height, y, allVisible),
            partial =>
            {
                try
                {
                    lock (gate)
                        total.Merge(partial);
                }
                finally { partial.Return(); }
            });
        token.ThrowIfCancellationRequested();
        var levels = total.Levels;
        long count = 0;
        for (int level = 0; level < 256; level++)
            count += levels[level];
        if (count == 0)
            throw new ArgumentException("The image has no visible pixels.");
        var red = Moments(levels.AsSpan(0, 256));
        var green = Moments(levels.AsSpan(256, 256));
        var blue = Moments(levels.AsSpan(512, 256));
        return new()
        {
            Width = width,
            Height = height,
            PixelCount = count,
            Red = Describe(levels.AsSpan(0, 256), count, red),
            Green = Describe(levels.AsSpan(256, 256), count, green),
            Blue = Describe(levels.AsSpan(512, 256), count, blue),
            Luma = Describe(levels.AsSpan(768, 256), count, Moments(levels.AsSpan(768, 256))),
            CrushedPercent = (levels[768] + levels[769] + levels[770] + levels[771]) * 100.0 / count,
            RedNoise = Noise(total.Residuals.AsSpan(0, ResidualBins)),
            GreenNoise = Noise(total.Residuals.AsSpan(ResidualBins, ResidualBins)),
            BlueNoise = Noise(total.Residuals.AsSpan(2 * ResidualBins, ResidualBins)),
            RedGreenCorrelation = Correlation(count, red, green, total.RedGreen),
            RedBlueCorrelation = Correlation(count, red, blue, total.RedBlue),
            GreenBlueCorrelation = Correlation(count, green, blue, total.GreenBlue),
            RedDominantPercent = total.RedDominant * 100.0 / count
        };
    }

    private static (long Sum, Int128 Spread) Moments(ReadOnlySpan<long> histogram)
    {
        long count = 0, sum = 0;
        Int128 squares = 0;
        for (int level = 0; level < histogram.Length; level++)
        {
            count += histogram[level];
            sum += histogram[level] * level;
            squares += (Int128)histogram[level] * (level * level);
        }
        // N * sum(x^2) - sum(x)^2 is exact, so constant channels have exactly zero spread.
        return (sum, count * squares - (Int128)sum * sum);
    }

    private static ChannelStatistics Describe(ReadOnlySpan<long> histogram, long count, (long Sum, Int128 Spread) moments)
        => new((double)moments.Sum / count, Math.Sqrt((double)moments.Spread) / count,
            Percentile(histogram, count, 0.01), Percentile(histogram, count, 0.05), Percentile(histogram, count, 0.50),
            Percentile(histogram, count, 0.95), Percentile(histogram, count, 0.99),
            histogram[^1] * 100.0 / count, histogram[0] * 100.0 / count);

    private static int Percentile(ReadOnlySpan<long> histogram, long count, double fraction)
    {
        long rank = Math.Max(1, (long)Math.Ceiling(fraction * count - 1e-9));
        long seen = 0;
        for (int level = 0; level < histogram.Length; level++)
        {
            seen += histogram[level];
            if (seen >= rank)
                return level;
        }
        return histogram.Length - 1;
    }

    // For Gaussian noise the kernel's residual has a standard deviation of 6 sigma and a median magnitude of 0.6745 times that.
    private static double Noise(ReadOnlySpan<long> residuals)
    {
        long count = 0;
        foreach (long value in residuals)
            count += value;
        return count == 0 ? double.NaN : Percentile(residuals, count, 0.5) / (0.6745 * 6);
    }

    private static double Correlation(long count, (long Sum, Int128 Spread) x, (long Sum, Int128 Spread) y, long products)
    {
        if (x.Spread == 0 || y.Spread == 0)
            return double.NaN;
        Int128 covariance = count * (Int128)products - (Int128)x.Sum * y.Sum;
        return Math.Clamp((double)covariance / Math.Sqrt((double)x.Spread * (double)y.Spread), -1, 1);
    }

    private sealed class Partial
    {
        private const int LevelCount = 4 * 256;
        private const int ResidualCount = 3 * ResidualBins;
        internal readonly int[] Levels;
        internal readonly int[] Residuals;
        internal long RedGreen, RedBlue, GreenBlue;
        internal int RedDominant;

        internal Partial()
        {
            Levels = ArrayPool<int>.Shared.Rent(LevelCount);
            Levels.AsSpan(0, LevelCount).Clear();
            Residuals = ArrayPool<int>.Shared.Rent(ResidualCount);
            Residuals.AsSpan(0, ResidualCount).Clear();
        }

        internal void Return()
        {
            ArrayPool<int>.Shared.Return(Levels);
            ArrayPool<int>.Shared.Return(Residuals);
        }

        internal Partial AddRow(byte[] pixels, int width, int height, int y, bool allVisible)
        {
            int stride = width * 4;
            ReadOnlySpan<byte> row = pixels.AsSpan(y * stride, stride);
            var levels = Levels;
            long redGreen = 0, redBlue = 0, greenBlue = 0;
            int dominant = 0;
            if (allVisible)
            {
                for (int i = 0; i < row.Length; i += 4)
                {
                    int b = row[i], g = row[i + 1], r = row[i + 2];
                    levels[r]++;
                    levels[256 + g]++;
                    levels[512 + b]++;
                    levels[768 + (2126 * r + 7152 * g + 722 * b + 5000) / 10000]++;
                    redGreen += r * g;
                    redBlue += r * b;
                    greenBlue += g * b;
                    if (r > g + 16 && r > b + 16)
                        dominant++;
                }
            }
            else
            {
                for (int i = 0; i < row.Length; i += 4)
                {
                    if (row[i + 3] == 0)
                        continue;
                    int b = row[i], g = row[i + 1], r = row[i + 2];
                    levels[r]++;
                    levels[256 + g]++;
                    levels[512 + b]++;
                    levels[768 + (2126 * r + 7152 * g + 722 * b + 5000) / 10000]++;
                    redGreen += r * g;
                    redBlue += r * b;
                    greenBlue += g * b;
                    if (r > g + 16 && r > b + 16)
                        dominant++;
                }
            }
            RedGreen += redGreen;
            RedBlue += redBlue;
            GreenBlue += greenBlue;
            RedDominant += dominant;
            if (y == 0 || y == height - 1 || width < 3)
                return this;
            ReadOnlySpan<byte> above = pixels.AsSpan((y - 1) * stride, stride);
            ReadOnlySpan<byte> below = pixels.AsSpan((y + 1) * stride, stride);
            var residuals = Residuals;
            if (allVisible)
            {
                for (int x = 4; x < stride - 4; x += 4)
                {
                    for (int channel = 0; channel < 3; channel++)
                    {
                        int i = x + channel;
                        int residual = above[i - 4] - 2 * above[i] + above[i + 4]
                            - 2 * row[i - 4] + 4 * row[i] - 2 * row[i + 4]
                            + below[i - 4] - 2 * below[i] + below[i + 4];
                        // BGRA byte order: channel 0 is blue, stored last.
                        residuals[(2 - channel) * ResidualBins + Math.Abs(residual)]++;
                    }
                }
            }
            else
            {
                for (int x = 4; x < stride - 4; x += 4)
                {
                    if (!(above[x - 1] != 0 && above[x + 3] != 0 && above[x + 7] != 0
                        && row[x - 1] != 0 && row[x + 3] != 0 && row[x + 7] != 0
                        && below[x - 1] != 0 && below[x + 3] != 0 && below[x + 7] != 0))
                        continue;
                    for (int channel = 0; channel < 3; channel++)
                    {
                        int i = x + channel;
                        int residual = above[i - 4] - 2 * above[i] + above[i + 4]
                            - 2 * row[i - 4] + 4 * row[i] - 2 * row[i + 4]
                            + below[i - 4] - 2 * below[i] + below[i + 4];
                        // BGRA byte order: channel 0 is blue, stored last.
                        residuals[(2 - channel) * ResidualBins + Math.Abs(residual)]++;
                    }
                }
            }
            return this;
        }
    }

    private sealed class Totals
    {
        internal readonly long[] Levels = new long[4 * 256];
        internal readonly long[] Residuals = new long[3 * ResidualBins];
        internal long RedGreen, RedBlue, GreenBlue, RedDominant;

        internal void Merge(Partial partial)
        {
            for (int i = 0; i < Levels.Length; i++)
                Levels[i] += partial.Levels[i];
            for (int i = 0; i < Residuals.Length; i++)
                Residuals[i] += partial.Residuals[i];
            RedGreen += partial.RedGreen;
            RedBlue += partial.RedBlue;
            GreenBlue += partial.GreenBlue;
            RedDominant += partial.RedDominant;
        }
    }
}

/// <summary>
/// A heuristic likelihood that post-processing can give a good, natural result, from channel statistics only. It does not
/// consider focus, motion blur, backscatter, or the subject.
/// </summary>
public sealed record RestorationOutlook(int Likelihood, RestorationVerdict Verdict, IReadOnlyList<string> Reasons,
    IReadOnlyList<string> Notes)
{
    public static RestorationOutlook Assess(ImageStatistics statistics, int? bitsPerChannel = null, bool previouslyEdited = false)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        int score = 100;
        var reasons = new List<string>();
        var notes = new List<string>();
        void Penalize(int points, string reason)
        {
            score -= points;
            reasons.Add(Text($"{reason} (-{points})"));
        }

        var red = statistics.Red;
        bool greenReference = statistics.Green.P99 >= statistics.Blue.P99;
        var state = statistics.RedState;
        if (state == RedChannelState.Absent)
            Penalize(40, Text($"Red is essentially absent (R 99th percentile {red.P99}, 1st-99th percentile spread {red.Range} levels): gain would only amplify noise, so red must be rebuilt from green/blue, which gives estimated rather than recovered color"));
        else if (state == RedChannelState.Weak)
            Penalize(20, Text($"Red is weak (R/G mean ratio {statistics.RedToGreen:0.00}; R 99th percentile {red.P99} vs {(greenReference ? "G" : "B")} {(greenReference ? statistics.Green.P99 : statistics.Blue.P99)}): it can be restored, but strong gain lifts noise"));
        if (state != RedChannelState.Usable && bitsPerChannel == 8)
            Penalize(10, "8-bit source: pushing a weak red channel hard shows banding and compression blocks");

        var (clippedName, clipped) = new[] { ("R", red.ClippedPercent), ("G", statistics.Green.ClippedPercent), ("B", statistics.Blue.ClippedPercent) }
            .MaxBy(channel => channel.Item2);
        if (clipped > 2)
            Penalize(clipped > 10 ? 20 : 10, Text($"{clippedName} is clipped at 255 in {clipped:0.0}% of pixels; that detail cannot be recovered"));
        if (statistics.CrushedPercent > 5)
            Penalize(10, Text($"{statistics.CrushedPercent:0.0}% of pixels are crushed to black (luma 3 or less)"));
        double brightness = statistics.Luma.Mean;
        if (brightness < 40)
            Penalize(brightness < 20 ? 20 : 10, Text($"The image is very dark (mean luma {brightness:0} of 255)"));
        else if (brightness > 200)
            Penalize(10, Text($"The image is very bright (mean luma {brightness:0} of 255)"));
        int contrast = statistics.Luma.Range;
        if (contrast < 80)
            Penalize(contrast < 50 ? 20 : 10, Text($"Low contrast: luma spans only {contrast} levels between the 1st and 99th percentiles, typical of haze or backscatter"));
        if (double.IsFinite(statistics.RedNoise) && statistics.RedNoise / Math.Max(1, red.Range) > 0.08)
            Penalize(10, Text($"Red is noisy relative to its signal (noise sigma {statistics.RedNoise:0.0} over a {red.Range}-level spread)"));
        if (reasons.Count == 0)
            reasons.Add("All three channels hold usable signal without significant clipping, crushed shadows, or noise");

        if (state == RedChannelState.Usable && statistics.Cast == ColorCast.None)
            notes.Add(Text($"Red is close to green and blue (R/G mean ratio {statistics.RedToGreen:0.00}) with no blue or green cast: this may not be underwater, or needs little correction"));
        if (previouslyEdited)
            notes.Add("This file was already exported by SeaClear; correcting it again compounds the earlier edits");

        int likelihood = Math.Clamp(score, 5, 95);
        var verdict = likelihood >= 75 ? RestorationVerdict.Good
            : likelihood >= 55 ? RestorationVerdict.Fair
            : likelihood >= 35 ? RestorationVerdict.Poor
            : RestorationVerdict.VeryPoor;
        return new(likelihood, verdict, reasons, notes);
    }

    private static string Text(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);
}
