using System.Buffers;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace DiveClear.Core;

/// <summary>Settings from <see cref="ColorProcessor.FitNeutral"/>; <paramref name="IsLimited"/> means a gain hit 0% or 200%,
/// so the sampled area is only partly neutral.</summary>
public sealed record NeutralFit(CorrectionSettings Settings, bool IsLimited);

/// <summary>Processes straight-alpha BGRA32 sRGB frames without changing the source buffer.</summary>
public static partial class ColorProcessor
{
    private static readonly double[] Linear = Enumerable.Range(0, 256)
        .Select(i => i / 255.0 <= 0.04045 ? i / 255.0 / 12.92 : Math.Pow((i / 255.0 + 0.055) / 1.055, 2.4))
        .ToArray();
    private static readonly double HighlightKnee = Linear[230];
    private static readonly double HighlightLimit = Linear[250];
    // Smaller frames finish faster on the calling thread than with parallel scheduling.
    private const int ParallelThresholdBytes = 16384;
    // Table lookups are memory-bound, so they need far larger rows of work than the arithmetic path to gain from threads.
    private const int TableParallelThresholdBytes = 1 << 20;
    // The full pipeline differs from a channel table only by rounding, below 1e-13 at the limits of exposure, contrast,
    // and gain. A table entry this far from every 8-bit rounding threshold therefore encodes identically. Round gains
    // such as 110% put dark levels exactly on a threshold, so such entries do occur.
    private const double TableMargin = 1e-10;
    // Keep water blue starts fading the red estimate where linear blue exceeds this multiple of green, and removes it
    // completely one more multiple of green above that, so open water keeps its blue while cyan or gray subjects get red.
    private const double WaterProtectionStart = 1.5;

    public static byte[] Process(byte[] source, int width, int height, CorrectionSettings settings,
        CancellationToken cancellationToken = default)
    {
        Validate(source, width, height, settings, cancellationToken);
        var result = GC.AllocateUninitializedArray<byte>(source.Length);
        ProcessCore(source, result, width, height, settings, cancellationToken);
        return result;
    }

    /// <summary>Writes a complete corrected frame to a reusable, nonoverlapping destination buffer.</summary>
    public static void ProcessInto(byte[] source, byte[] destination, int width, int height, CorrectionSettings settings,
        CancellationToken cancellationToken = default)
    {
        Validate(source, width, height, settings, cancellationToken);
        ArgumentNullException.ThrowIfNull(destination);
        if (destination.Length != source.Length || ReferenceEquals(source, destination))
            throw new ArgumentException("Use a separate destination buffer with the same length as the source.", nameof(destination));
        ProcessCore(source, destination, width, height, settings, cancellationToken);
    }

    /// <summary>Fits nonempty channels with a 3% shadow floor and 95% peak ceiling, within channel limits.</summary>
    public static CorrectionSettings AutoFitRgb(byte[] source, int width, int height, CorrectionSettings settings,
        CancellationToken cancellationToken = default)
    {
        Validate(source, width, height, settings, cancellationToken);
        var transform = new Transform(settings);
        bool allVisible = BitConverter.IsLittleEndian
            && MemoryMarshal.Cast<byte, uint>(source.AsSpan()).IndexOfAnyInRange(0u, 0x00FF_FFFFu) < 0;
        var graded = GradedRange.Empty;
        ScanRows(source, width, height, () => GradedRange.Empty,
            (pixels, local) => local.Include(transform, pixels, allVisible, cancellationToken),
            local => graded = graded.Merge(local), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (graded.Visible == 0)
            return settings;
        double redPeak = graded.RedPeak, greenPeak = graded.GreenPeak, bluePeak = graded.BluePeak;
        double redMinimum = graded.RedMinimum, greenMinimum = graded.GreenMinimum, blueMinimum = graded.BlueMinimum;
        int visible = graded.Visible;
        const int binCount = 2048;
        const int totalBins = binCount * 3;
        int[] counts = ArrayPool<int>.Shared.Rent(totalBins);
        counts.AsSpan(0, totalBins).Clear();
        double redHighlight, greenHighlight, blueHighlight;
        double redMedian, greenMedian, blueMedian;
        try
        {
            if (source.Length < ParallelThresholdBytes)
            {
                CountBins(transform, source, counts, redPeak, greenPeak, bluePeak, allVisible, cancellationToken);
            }
            else
            {
                var gate = new Lock();
                Parallel.For(0, height, new ParallelOptions { CancellationToken = cancellationToken },
                    static () =>
                    {
                        int[] local = ArrayPool<int>.Shared.Rent(totalBins);
                        local.AsSpan(0, totalBins).Clear();
                        return local;
                    },
                    (y, _, local) => CountBins(transform, source.AsSpan(y * width * 4, width * 4), local,
                        redPeak, greenPeak, bluePeak, allVisible, cancellationToken),
                    local =>
                    {
                        try
                        {
                            lock (gate)
                            {
                                for (int i = 0; i < totalBins; i++)
                                    counts[i] += local[i];
                            }
                        }
                        finally { ArrayPool<int>.Shared.Return(local); }
                    });
            }
            ReadOnlySpan<int> bins = counts.AsSpan(0, totalBins);
            var redBins = bins[..binCount];
            var greenBins = bins.Slice(binCount, binCount);
            var blueBins = bins[(binCount * 2)..];
            int highRank = (int)Math.Ceiling(visible * 0.995);
            redHighlight = Highlight(Percentile(redBins, redPeak, highRank), redPeak);
            greenHighlight = Highlight(Percentile(greenBins, greenPeak, highRank), greenPeak);
            blueHighlight = Highlight(Percentile(blueBins, bluePeak, highRank), bluePeak);
            int midRank = (visible + 1) / 2;
            redMedian = Percentile(redBins, redPeak, midRank);
            greenMedian = Percentile(greenBins, greenPeak, midRank);
            blueMedian = Percentile(blueBins, bluePeak, midRank);
        }
        finally
        {
            ArrayPool<int>.Shared.Return(counts);
        }
        // Invert the shoulder so the populated highlights land near 95% after protection.
        double range = HighlightLimit - HighlightKnee;
        double target = HighlightKnee + range * (Linear[242] - HighlightKnee) / (HighlightLimit - Linear[242]);
        double peakCeiling = target;
        double shadowFloor = Linear[8];
        double redLimit = PeakLimit(redMinimum, redPeak, redHighlight, shadowFloor, peakCeiling);
        double greenLimit = PeakLimit(greenMinimum, greenPeak, greenHighlight, shadowFloor, peakCeiling);
        double blueLimit = PeakLimit(blueMinimum, bluePeak, blueHighlight, shadowFloor, peakCeiling);
        // Lowering can let another channel reach the target, so repeat until stable; the result is order-independent.
        bool lowered;
        do
        {
            lowered = false;
            lowered |= LowerTarget(ref target, redMinimum, redHighlight, redLimit, shadowFloor);
            lowered |= LowerTarget(ref target, greenMinimum, greenHighlight, greenLimit, shadowFloor);
            lowered |= LowerTarget(ref target, blueMinimum, blueHighlight, blueLimit, shadowFloor);
        }
        while (lowered);
        if (redHighlight <= 0 && greenHighlight <= 0 && blueHighlight <= 0
            && settings.RedLuminosity <= 0 && settings.GreenLuminosity <= 0 && settings.BlueLuminosity <= 0)
            return settings;
        var red = Fit(redMinimum, redPeak, redHighlight, settings.RedGain, settings.RedLuminosity, target);
        var green = Fit(greenMinimum, greenPeak, greenHighlight, settings.GreenGain, settings.GreenLuminosity, target);
        var blue = Fit(blueMinimum, bluePeak, blueHighlight, settings.BlueGain, settings.BlueLuminosity, target);
        if (blue.Gain < 1 && blueMedian > Linear[16])
        {
            // If the midtones are blue both before and after balancing the highlights, retain some water color.
            // A neutral subject, bright blue outlier, or green-water scene alone is not evidence for this bias.
            double lead = Math.Min(BlueLead(redMedian, greenMedian, blueMedian),
                BlueLead(redMedian * red.Gain + red.Luminosity, greenMedian * green.Gain + green.Luminosity,
                    blueMedian * blue.Gain + blue.Luminosity));
            double retention = 0.625 * Math.Clamp((lead - 0.05) / 0.30, 0, 1);
            if (retention > 0)
            {
                double gain = blue.Gain + retention * (1 - blue.Gain);
                double blueTarget = gain * blueHighlight + Math.Max(0, shadowFloor - gain * blueMinimum);
                blue = Fit(blueMinimum, bluePeak, blueHighlight, blue.Gain, blue.Luminosity, blueTarget);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return settings with
        {
            RedGain = red.Gain,
            GreenGain = green.Gain,
            BlueGain = blue.Gain,
            RedLuminosity = red.Luminosity,
            GreenLuminosity = green.Luminosity,
            BlueLuminosity = blue.Luminosity,
            ProtectHighlights = true
        };

        static int Bin(double value, double maximum)
            => maximum > 0 ? Math.Clamp((int)(value / maximum * (binCount - 1)), 0, binCount - 1) : 0;

        static double BlueLead(double r, double g, double b) => b > 0 ? 1 - Math.Max(r, g) / b : 0;

        static double Percentile(ReadOnlySpan<int> histogram, double maximum, int remaining)
        {
            for (int i = 0; i < histogram.Length; i++)
            {
                remaining -= histogram[i];
                if (remaining <= 0)
                    return maximum * Math.Min(i + 1, binCount - 1) / (binCount - 1);
            }
            return maximum;
        }

        static double Highlight(double percentile, double maximum) => percentile > 0 ? percentile : maximum;

        static int[] CountBins(in Transform transform, ReadOnlySpan<byte> pixels, int[] bins,
            double redPeak, double greenPeak, double bluePeak, bool allVisible, CancellationToken token)
        {
            ReadOnlySpan<double> linear = Linear;
            if (allVisible)
            {
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    if ((i & 4095) == 0)
                        token.ThrowIfCancellationRequested();
                    transform.GetGradedPixel(pixels.Slice(i, 4), linear, out double r, out double g, out double b);
                    bins[Bin(r, redPeak)]++;
                    bins[binCount + Bin(g, greenPeak)]++;
                    bins[binCount * 2 + Bin(b, bluePeak)]++;
                }
            }
            else
            {
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    if ((i & 4095) == 0)
                        token.ThrowIfCancellationRequested();
                    if (pixels[i + 3] == 0)
                        continue;
                    transform.GetGradedPixel(pixels.Slice(i, 4), linear, out double r, out double g, out double b);
                    bins[Bin(r, redPeak)]++;
                    bins[binCount + Bin(g, greenPeak)]++;
                    bins[binCount * 2 + Bin(b, bluePeak)]++;
                }
            }
            return bins;
        }

        // The highest target at which this channel's highlight can sit without its peak exceeding the ceiling.
        static double PeakLimit(double minimum, double maximum, double highlight, double floor, double ceiling)
        {
            if (maximum <= 0)
                return double.PositiveInfinity;
            if (minimum * (ceiling / maximum) < floor && maximum > minimum)
                return floor + (ceiling - floor) * ((highlight - minimum) / (maximum - minimum));
            return ceiling * (highlight / maximum);
        }

        static bool LowerTarget(ref double target, double minimum, double highlight, double limit, double floor)
        {
            // Only a channel whose highlight can reach the target at maximum gain (with Fit's shadow lift) may lower it.
            // A gain-limited channel, such as sparse bubbles in red-free water, caps its own gain in Fit instead.
            double reach = highlight * 2 + Math.Max(0, floor - minimum * 2);
            if (reach < target || limit >= target)
                return false;
            target = limit;
            return true;
        }

        (double Gain, double Luminosity) Fit(double minimum, double maximum, double highlight, double gain, double luminosity, double aim)
        {
            if (maximum <= 0)
                return (gain, luminosity);
            gain = Math.Min(2, Math.Min(aim / highlight, peakCeiling / maximum));
            luminosity = 0;
            if (minimum * gain < shadowFloor)
            {
                if (highlight > minimum && aim > shadowFloor)
                    gain = Math.Min(gain, (aim - shadowFloor) / (highlight - minimum));
                if (maximum > minimum)
                    gain = Math.Min(gain, (peakCeiling - shadowFloor) / (maximum - minimum));
                luminosity = shadowFloor - minimum * gain;
            }
            return (Math.Clamp(gain, 0, 2), Math.Clamp(luminosity, 0, 1));
        }
    }

    /// <summary>
    /// Sets the RGB gains so the visible pixels within <paramref name="radius"/> of (<paramref name="x"/>, <paramref name="y"/>)
    /// render as a neutral gray at their current brightness. All other settings, including luminosity, are kept.
    /// Returns null when the area is transparent or nearly black.
    /// </summary>
    public static NeutralFit? FitNeutral(byte[] source, int width, int height, CorrectionSettings settings, int x, int y, int radius = 2)
    {
        Validate(source, width, height, settings, CancellationToken.None);
        ArgumentOutOfRangeException.ThrowIfNegative(radius);
        if ((uint)x >= (uint)width)
            throw new ArgumentOutOfRangeException(nameof(x));
        if ((uint)y >= (uint)height)
            throw new ArgumentOutOfRangeException(nameof(y));
        var transform = new Transform(settings);
        double red = 0, green = 0, blue = 0;
        int visible = 0;
        for (int row = Math.Max(0, y - radius); row <= Math.Min(height - 1, y + radius); row++)
            for (int column = Math.Max(0, x - radius); column <= Math.Min(width - 1, x + radius); column++)
            {
                var pixel = source.AsSpan((row * width + column) * 4, 4);
                if (pixel[3] == 0)
                    continue;
                transform.GetGradedPixel(pixel, out double r, out double g, out double b);
                red += r;
                green += g;
                blue += b;
                visible++;
            }
        if (visible == 0 || Math.Max(red, Math.Max(green, blue)) / visible < Linear[3])
            return null;
        red /= visible;
        green /= visible;
        blue /= visible;
        // The highlight shoulder and sRGB encoding treat channels alike, so equal linear values stay gray.
        double target = Luma(red * settings.RedGain + settings.RedLuminosity,
            green * settings.GreenGain + settings.GreenLuminosity, blue * settings.BlueGain + settings.BlueLuminosity);
        if (target <= 0)
            target = Luma(red, green, blue);
        bool limited = false;
        var fitted = settings with
        {
            RedGain = Gain(red, settings.RedLuminosity),
            GreenGain = Gain(green, settings.GreenLuminosity),
            BlueGain = Gain(blue, settings.BlueLuminosity)
        };
        return new(fitted, limited);

        double Gain(double value, double luminosity)
        {
            double gain = value > 0 ? (target - luminosity) / value : double.PositiveInfinity;
            double clamped = Math.Clamp(gain, 0, 2);
            limited |= clamped != gain;
            return clamped;
        }
    }

    private delegate T RowScan<T>(ReadOnlySpan<byte> pixels, T partial);

    // Partial results must merge exactly in any order (integer counts and extrema) so threading cannot change a fit.
    private static void ScanRows<T>(byte[] source, int width, int height, Func<T> create, RowScan<T> scan, Action<T> merge,
        CancellationToken cancellationToken)
    {
        if (source.Length < ParallelThresholdBytes)
        {
            merge(scan(source, create()));
            return;
        }
        var gate = new Lock();
        Parallel.For(0, height, new ParallelOptions { CancellationToken = cancellationToken }, create,
            (y, _, partial) => scan(source.AsSpan(y * width * 4, width * 4), partial),
            partial =>
            {
                lock (gate)
                    merge(partial);
            });
    }

    private readonly record struct GradedRange(int Visible, double RedMinimum, double RedPeak,
        double GreenMinimum, double GreenPeak, double BlueMinimum, double BluePeak)
    {
        internal static GradedRange Empty => new(0, double.PositiveInfinity, 0, double.PositiveInfinity, 0, double.PositiveInfinity, 0);

        internal GradedRange Include(in Transform transform, ReadOnlySpan<byte> pixels, bool allVisible, CancellationToken token)
        {
            int visible = Visible;
            double redMinimum = RedMinimum, greenMinimum = GreenMinimum, blueMinimum = BlueMinimum;
            double redPeak = RedPeak, greenPeak = GreenPeak, bluePeak = BluePeak;
            ReadOnlySpan<double> linear = Linear;
            if (allVisible)
            {
                visible += pixels.Length >> 2;
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    if ((i & 4095) == 0)
                        token.ThrowIfCancellationRequested();
                    transform.GetGradedPixel(pixels.Slice(i, 4), linear, out double r, out double g, out double b);
                    redPeak = Math.Max(redPeak, r);
                    greenPeak = Math.Max(greenPeak, g);
                    bluePeak = Math.Max(bluePeak, b);
                    redMinimum = Math.Min(redMinimum, r);
                    greenMinimum = Math.Min(greenMinimum, g);
                    blueMinimum = Math.Min(blueMinimum, b);
                }
            }
            else
            {
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    if ((i & 4095) == 0)
                        token.ThrowIfCancellationRequested();
                    if (pixels[i + 3] == 0)
                        continue;
                    visible++;
                    transform.GetGradedPixel(pixels.Slice(i, 4), linear, out double r, out double g, out double b);
                    redPeak = Math.Max(redPeak, r);
                    greenPeak = Math.Max(greenPeak, g);
                    bluePeak = Math.Max(bluePeak, b);
                    redMinimum = Math.Min(redMinimum, r);
                    greenMinimum = Math.Min(greenMinimum, g);
                    blueMinimum = Math.Min(blueMinimum, b);
                }
            }
            return new(visible, redMinimum, redPeak, greenMinimum, greenPeak, blueMinimum, bluePeak);
        }

        internal GradedRange Merge(GradedRange other) => new(Visible + other.Visible,
            Math.Min(RedMinimum, other.RedMinimum), Math.Max(RedPeak, other.RedPeak),
            Math.Min(GreenMinimum, other.GreenMinimum), Math.Max(GreenPeak, other.GreenPeak),
            Math.Min(BlueMinimum, other.BlueMinimum), Math.Max(BluePeak, other.BluePeak));
    }

    internal static bool IsNeutral(CorrectionSettings settings)
        => settings.Amount == 0
            || settings.Strength == 0 && settings.Warmth == 0 && settings.Tint == 0 && settings.Exposure == 0
            && settings.RedReconstruction == 0 && settings.LiftShadows == 0
            && settings.Contrast == 0 && settings.Saturation == 0 && settings.Dehaze == 0
            && settings.RedGain == 1 && settings.GreenGain == 1 && settings.BlueGain == 1
            && settings.RedLuminosity == 0 && settings.GreenLuminosity == 0 && settings.BlueLuminosity == 0
            && !settings.ProtectHighlights;

    private static void ProcessCore(byte[] source, byte[] destination, int width, int height, CorrectionSettings settings,
        CancellationToken cancellationToken)
    {
        if (IsNeutral(settings))
        {
            source.AsSpan().CopyTo(destination);
            cancellationToken.ThrowIfCancellationRequested();
            return;
        }
        ProcessGrade(source, destination, width, height, settings, cancellationToken);
        ApplyShadowLift(source, destination, width, height, settings, cancellationToken);
    }

    private static void ProcessGrade(byte[] source, byte[] destination, int width, int height, CorrectionSettings settings,
        CancellationToken cancellationToken)
    {
        var transform = new Transform(settings);
        Span<byte> tables = stackalloc byte[ChannelTables.Length];
        if (transform.TryCreateChannelTables(tables))
        {
            ProcessTables(source, destination, width, height, transform, tables, cancellationToken);
            return;
        }
        if (source.Length < ParallelThresholdBytes)
        {
            transform.ProcessRow(source, destination, cancellationToken);
            return;
        }
        ProcessRows(source, destination, width, height, transform, cancellationToken);
    }

    /// <summary>
    /// True when each output channel depends only on its own input byte, so correction is three table lookups per pixel with
    /// the same bytes as the full pipeline. Neutral settings, which copy the frame, return false.
    /// </summary>
    internal static bool UsesChannelTables(CorrectionSettings settings)
    {
        settings.Validate();
        return settings.LiftShadows == 0 && !IsNeutral(settings) && new Transform(settings).CanUseChannelTables;
    }

    // Blue, green, then red output tables in BGRA byte order, each followed by flags for its inexact entries.
    private static class ChannelTables
    {
        internal const int Length = 6 * 256;
        internal const int Flags = 3 * 256;
        // Marks whether any entry is flagged, so exact tables skip the per-pixel flag test.
        internal static bool AnyFlagged(ReadOnlySpan<byte> tables) => tables[Flags..].ContainsAnyExcept((byte)0);
    }

    private static void ProcessTables(byte[] source, byte[] destination, int width, int height, Transform transform,
        ReadOnlySpan<byte> tables, CancellationToken cancellationToken)
    {
        bool flagged = ChannelTables.AnyFlagged(tables);
        if (source.Length < TableParallelThresholdBytes || Environment.ProcessorCount == 1)
        {
            int stride = width * 4;
            for (int y = 0; y < height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                transform.ApplyTables(source.AsSpan(y * stride, stride), destination.AsSpan(y * stride, stride), tables, flagged);
            }
            return;
        }
        // Spans cannot be captured, so workers read a copy of the tables.
        byte[] shared = tables.ToArray();
        int rowsPerBlock = Math.Max(1, 262144 / (width * 4));
        int blocks = (height + rowsPerBlock - 1) / rowsPerBlock;
        Parallel.For(0, blocks, new ParallelOptions { CancellationToken = cancellationToken }, block =>
        {
            int first = block * rowsPerBlock, last = Math.Min(height, first + rowsPerBlock);
            int offset = first * width * 4, length = (last - first) * width * 4;
            transform.ApplyTables(source.AsSpan(offset, length), destination.AsSpan(offset, length), shared, flagged);
        });
    }

    private static void ProcessRows(byte[] source, byte[] destination, int width, int height, Transform transform,
        CancellationToken cancellationToken)
    {
        Parallel.For(0, height, new ParallelOptions { CancellationToken = cancellationToken }, y =>
        {
            int offset = y * width * 4;
            transform.ProcessRow(source.AsSpan(offset, width * 4), destination.AsSpan(offset, width * 4), cancellationToken);
        });
    }

    internal static double[] CreateExportConstants(CorrectionSettings settings)
    {
        settings.Validate();
        return new Transform(settings).ExportConstants();
    }

    /// <summary>Identifies the shader branches and the optional shared shadow pass for export verification.</summary>
    internal static int ExportBranches(CorrectionSettings settings)
    {
        settings.Validate();
        return new Transform(settings).Branches | (settings.LiftShadows > 0 ? 16 : 0);
    }

    internal static void Validate(byte[] source, int width, int height, CorrectionSettings settings, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        if (width <= 0 || height <= 0 || (long)width * height * 4 != source.Length)
            throw new ArgumentException("The pixel buffer must contain exactly width * height * 4 bytes.");
        token.ThrowIfCancellationRequested();
    }

    private readonly struct Transform
    {
        private readonly double redGain, greenGain, blueGain, exposure, contrast, saturation, haze;
        private readonly double redChannel, greenChannel, blueChannel;
        private readonly double redLuminosity, greenLuminosity, blueLuminosity;
        private readonly double redReconstruction, reconstructionGreenWeight;
        private readonly bool protectHighlights, keepWaterBlue;
        // The share of the correction kept by the final blend with the source, and the source's share; mix is false at the full correction.
        private readonly double blendAmount, blendSource;
        private readonly bool mix;
        // False when every dive gain is exactly 1: luma normalization then multiplies each channel by exactly 1.
        private readonly bool rebalance;

        internal Transform(CorrectionSettings settings)
        {
            // Bounded artistic compensation, not an inverse optical model.
            double path = settings.DepthMeters * (1 - settings.ArtificialLight) + settings.DistanceMeters;
            double amount = settings.Strength * (1 - Math.Exp(-path / 18));
            redReconstruction = settings.RedReconstruction * (1 - Math.Exp(-path /
                (settings.Water == WaterType.Green ? 12 : 18))) * (1 - settings.ArtificialLight);
            reconstructionGreenWeight = settings.EffectiveRedSourceGreen;
            redGain = Math.Exp(amount * 1.45 + settings.Warmth * 0.35 + settings.Tint * 0.12);
            greenGain = Math.Exp(amount * (settings.Water == WaterType.Green ? -0.16 : 0.16) - settings.Tint * 0.24);
            blueGain = Math.Exp(-amount * (settings.Water == WaterType.Green ? 0.02 : 0.13) - settings.Warmth * 0.35);
            exposure = Math.Pow(2, settings.Exposure);
            contrast = Math.Pow(2, settings.Contrast);
            saturation = 1 + settings.Saturation;
            haze = settings.Dehaze;
            redChannel = settings.RedGain;
            greenChannel = settings.GreenGain;
            blueChannel = settings.BlueGain;
            redLuminosity = settings.RedLuminosity;
            greenLuminosity = settings.GreenLuminosity;
            blueLuminosity = settings.BlueLuminosity;
            protectHighlights = settings.ProtectHighlights;
            keepWaterBlue = settings.KeepWaterBlue;
            blendAmount = settings.Amount;
            blendSource = 1 - blendAmount;
            mix = blendAmount != 1;
            rebalance = redGain != 1 || greenGain != 1 || blueGain != 1;
        }

        // Matches the shader's C[534] > 0, C[533] != 0, C[536] != 1, and C[537] != 0 tests.
        internal int Branches => (redReconstruction > 0 ? 1 : 0) | (protectHighlights ? 2 : 0) | (mix ? 4 : 0)
            | (redReconstruction > 0 && keepWaterBlue ? 8 : 0);

        // The layout is shared with Shaders\ColorCorrection.hlsl in the app.
        internal double[] ExportConstants() =>
        [
            .. Linear, .. SrgbEncoding.RoundingThresholds,
            redGain, greenGain, blueGain, exposure, contrast, saturation, haze,
            redChannel, greenChannel, blueChannel, redLuminosity, greenLuminosity, blueLuminosity,
            HighlightKnee, HighlightLimit - HighlightKnee, 0.2126, 0.7152, 0.0722, 0.18,
            0.07, 0.18, 0.22, protectHighlights ? 1 : 0,
            redReconstruction, reconstructionGreenWeight,
            blendAmount, keepWaterBlue ? 1 : 0, WaterProtectionStart, blendSource
        ];

        internal void ProcessRow(ReadOnlySpan<byte> source, Span<byte> result, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ReadOnlySpan<double> linear = Linear;
            if (Vector128.IsHardwareAccelerated)
            {
                // Small rows are faster without SIMD setup.
                if (source.Length < 128)
                {
                    ProcessScalarRow(source, result, linear, token);
                    return;
                }
                if (Vector256.IsHardwareAccelerated)
                {
                    ProcessWideRow(source, result, linear, token);
                    return;
                }
                int offset = 0;
                while (offset < source.Length)
                {
                    token.ThrowIfCancellationRequested();
                    int chunkEnd = Math.Min(source.Length, offset + 4096);
                    var input = source[offset..chunkEnd];
                    var output = result[offset..chunkEnd];
                    while (input.Length >= Vector128<double>.Count * 4)
                    {
                        ProcessPair(input, output, linear);
                        input = input[(Vector128<double>.Count * 4)..];
                        output = output[(Vector128<double>.Count * 4)..];
                    }
                    if (!input.IsEmpty)
                        ProcessPair(source[(chunkEnd - Vector128<double>.Count * 4)..], result[(chunkEnd - Vector128<double>.Count * 4)..], linear);
                    offset = chunkEnd;
                }
                return;
            }
            ProcessScalarRow(source, result, linear, token);
        }

        // Four pixels at a time with the same operations, in the same order, as ProcessPair; each lane is IEEE-identical.
        private void ProcessWideRow(ReadOnlySpan<byte> source, Span<byte> result, ReadOnlySpan<double> linear, CancellationToken token)
        {
            const int step = 4 * 4;
            var zero = Vector256<double>.Zero;
            var lumaRed = Vector256.Create(0.2126);
            var lumaGreen = Vector256.Create(0.7152);
            var lumaBlue = Vector256.Create(0.0722);
            var reconstruction = Vector256.Create(redReconstruction);
            var greenWeight = Vector256.Create(reconstructionGreenWeight);
            var blueWeight = Vector256.Create(1 - reconstructionGreenWeight);
            var gainRed = Vector256.Create(redGain);
            var gainGreen = Vector256.Create(greenGain);
            var gainBlue = Vector256.Create(blueGain);
            var hazeDivisor = Vector256.Create(1 - haze);
            var hazeRed = Vector256.Create(haze * 0.07);
            var hazeGreen = Vector256.Create(haze * 0.18);
            var hazeBlue = Vector256.Create(haze * 0.22);
            var saturationVector = Vector256.Create(saturation);
            var exposureVector = Vector256.Create(exposure);
            var contrastVector = Vector256.Create(contrast);
            var pivot = Vector256.Create(0.18);
            var channelRed = Vector256.Create(redChannel);
            var channelGreen = Vector256.Create(greenChannel);
            var channelBlue = Vector256.Create(blueChannel);
            var luminosityRed = Vector256.Create(redLuminosity);
            var luminosityGreen = Vector256.Create(greenLuminosity);
            var luminosityBlue = Vector256.Create(blueLuminosity);
            var knee = Vector256.Create(HighlightKnee);
            var range = Vector256.Create(HighlightLimit - HighlightKnee);
            var waterStart = Vector256.Create(WaterProtectionStart);
            var amountVector = Vector256.Create(blendAmount);
            var sourceShare = Vector256.Create(blendSource);
            bool reconstruct = redReconstruction > 0, dehaze = haze != 0;
            // The last block overlaps finished pixels so a row of any length still fills whole vectors.
            int last = source.Length - step;
            for (int at = 0; ; at = Math.Min(at + step, last))
            {
                if ((at & 4095) == 0)
                    token.ThrowIfCancellationRequested();
                var input = source.Slice(at, step);
                var output = result.Slice(at, step);
                var r = Vector256.Create(linear[input[2]], linear[input[6]], linear[input[10]], linear[input[14]]);
                var g = Vector256.Create(linear[input[1]], linear[input[5]], linear[input[9]], linear[input[13]]);
                var b = Vector256.Create(linear[input[0]], linear[input[4]], linear[input[8]], linear[input[12]]);
                var sourceRed = r;
                var sourceGreen = g;
                var sourceBlue = b;
                if (reconstruct)
                {
                    var estimate = g * greenWeight + b * blueWeight;
                    var lift = Vector256.Max(zero, estimate - r) * reconstruction;
                    if (keepWaterBlue)
                    {
                        var excess = Vector256.Max(zero, b - g * waterStart);
                        lift *= Vector256<double>.One - Vector256.ConditionalSelect(Vector256.GreaterThanOrEqual(excess, g),
                            Vector256<double>.One, excess / g);
                    }
                    r += lift;
                }
                if (rebalance)
                {
                    var originalLuma = lumaRed * r + lumaGreen * g + lumaBlue * b;
                    r *= gainRed;
                    g *= gainGreen;
                    b *= gainBlue;
                    var newLuma = lumaRed * r + lumaGreen * g + lumaBlue * b;
                    var normalization = Vector256.ConditionalSelect(Vector256.GreaterThan(newLuma, zero),
                        originalLuma / newLuma, Vector256<double>.One);
                    r *= normalization;
                    g *= normalization;
                    b *= normalization;
                }
                if (dehaze)
                {
                    r = Vector256.Max(zero, (r - hazeRed) / hazeDivisor);
                    g = Vector256.Max(zero, (g - hazeGreen) / hazeDivisor);
                    b = Vector256.Max(zero, (b - hazeBlue) / hazeDivisor);
                }
                var luma = lumaRed * r + lumaGreen * g + lumaBlue * b;
                r = Vector256.Max(zero, ((luma + (r - luma) * saturationVector) * exposureVector - pivot) * contrastVector + pivot)
                    * channelRed + luminosityRed;
                g = Vector256.Max(zero, ((luma + (g - luma) * saturationVector) * exposureVector - pivot) * contrastVector + pivot)
                    * channelGreen + luminosityGreen;
                b = Vector256.Max(zero, ((luma + (b - luma) * saturationVector) * exposureVector - pivot) * contrastVector + pivot)
                    * channelBlue + luminosityBlue;
                if (protectHighlights
                    && !(Vector256.LessThanOrEqualAll(r, knee) && Vector256.LessThanOrEqualAll(g, knee) && Vector256.LessThanOrEqualAll(b, knee)))
                {
                    r = Vector256.ConditionalSelect(Vector256.GreaterThan(r, knee),
                        knee + range * (Vector256.Max(zero, r - knee) / (range + Vector256.Max(zero, r - knee))), r);
                    g = Vector256.ConditionalSelect(Vector256.GreaterThan(g, knee),
                        knee + range * (Vector256.Max(zero, g - knee) / (range + Vector256.Max(zero, g - knee))), g);
                    b = Vector256.ConditionalSelect(Vector256.GreaterThan(b, knee),
                        knee + range * (Vector256.Max(zero, b - knee) / (range + Vector256.Max(zero, b - knee))), b);
                }
                if (mix)
                {
                    r = sourceRed * sourceShare + r * amountVector;
                    g = sourceGreen * sourceShare + g * amountVector;
                    b = sourceBlue * sourceShare + b * amountVector;
                }
                for (int lane = 0; lane < 4; lane++)
                {
                    int pixel = lane * 4;
                    output[pixel + 2] = SrgbEncoding.Encode(r.GetElement(lane));
                    output[pixel + 1] = SrgbEncoding.Encode(g.GetElement(lane));
                    output[pixel] = SrgbEncoding.Encode(b.GetElement(lane));
                    output[pixel + 3] = input[pixel + 3];
                }
                if (at == last)
                    break;
            }
        }

        private void ProcessScalarRow(ReadOnlySpan<byte> source, Span<byte> result, ReadOnlySpan<double> linear, CancellationToken token)
        {
            for (int i = 0; i < source.Length; i += 4)
            {
                if ((i & 4095) == 0)
                    token.ThrowIfCancellationRequested();
                ProcessPixel(source[i..], result[i..], linear);
            }
        }

        private void ProcessPixel(ReadOnlySpan<byte> source, Span<byte> result, ReadOnlySpan<double> linear)
        {
            GetGradedPixel(source, linear, out double r, out double g, out double b);
            result[2] = SrgbEncoding.Encode(Mix(Finish(r * redChannel + redLuminosity), linear[source[2]]));
            result[1] = SrgbEncoding.Encode(Mix(Finish(g * greenChannel + greenLuminosity), linear[source[1]]));
            result[0] = SrgbEncoding.Encode(Mix(Finish(b * blueChannel + blueLuminosity), linear[source[0]]));
            result[3] = source[3];
        }

        // A weighted sum rather than original + (value - original) * amount: a channel corrected to exactly 0 then blends to one
        // rounded product, which a GPU that fuses multiply-add computes identically. Skipped at the full correction.
        private double Mix(double value, double original) => mix ? original * blendSource + value * blendAmount : value;

        internal void GetGradedPixel(ReadOnlySpan<byte> source, out double r, out double g, out double b)
            => GetGradedPixel(source, Linear, out r, out g, out b);

        internal void GetGradedPixel(ReadOnlySpan<byte> source, ReadOnlySpan<double> linear, out double r, out double g, out double b)
        {
            r = linear[source[2]];
            g = linear[source[1]];
            b = linear[source[0]];
            if (redReconstruction > 0)
            {
                double estimate = g * reconstructionGreenWeight + b * (1 - reconstructionGreenWeight);
                double lift = Math.Max(0, estimate - r) * redReconstruction;
                if (keepWaterBlue)
                {
                    double excess = Math.Max(0, b - g * WaterProtectionStart);
                    lift *= 1 - (excess >= g ? 1 : excess / g);
                }
                r += lift;
            }
            // Skipped stages return their nonnegative input bit-for-bit: x * 1, luma / luma, and (x - 0) / 1 are exact.
            if (rebalance)
            {
                double originalLuma = Luma(r, g, b);
                r *= redGain;
                g *= greenGain;
                b *= blueGain;
                double newLuma = Luma(r, g, b);
                double normalization = newLuma > 0 ? originalLuma / newLuma : 1;
                r *= normalization;
                g *= normalization;
                b *= normalization;
            }
            if (haze != 0)
            {
                r = Math.Max(0, (r - haze * 0.07) / (1 - haze));
                g = Math.Max(0, (g - haze * 0.18) / (1 - haze));
                b = Math.Max(0, (b - haze * 0.22) / (1 - haze));
            }
            double luma = Luma(r, g, b);
            r = luma + (r - luma) * saturation;
            g = luma + (g - luma) * saturation;
            b = luma + (b - luma) * saturation;
            r = Grade(r, exposure, contrast);
            g = Grade(g, exposure, contrast);
            b = Grade(b, exposure, contrast);
        }

        internal void GetGradedPair(ReadOnlySpan<byte> source, ReadOnlySpan<double> linear,
            out Vector128<double> r, out Vector128<double> g, out Vector128<double> b)
        {
            r = Vector128.Create(linear[source[2]], linear[source[6]]);
            g = Vector128.Create(linear[source[1]], linear[source[5]]);
            b = Vector128.Create(linear[source[0]], linear[source[4]]);
            if (redReconstruction > 0)
            {
                var estimate = g * Vector128.Create(reconstructionGreenWeight)
                    + b * Vector128.Create(1 - reconstructionGreenWeight);
                var lift = Vector128.Max(Vector128<double>.Zero, estimate - r) * Vector128.Create(redReconstruction);
                if (keepWaterBlue)
                {
                    var excess = Vector128.Max(Vector128<double>.Zero, b - g * Vector128.Create(WaterProtectionStart));
                    lift *= Vector128<double>.One - Vector128.ConditionalSelect(Vector128.GreaterThanOrEqual(excess, g),
                        Vector128<double>.One, excess / g);
                }
                r += lift;
            }
            if (rebalance)
            {
                var originalLuma = LumaVector(r, g, b);
                r *= Vector128.Create(redGain);
                g *= Vector128.Create(greenGain);
                b *= Vector128.Create(blueGain);
                var newLuma = LumaVector(r, g, b);
                var normalization = Vector128.ConditionalSelect(Vector128.GreaterThan(newLuma, Vector128<double>.Zero),
                    originalLuma / newLuma, Vector128<double>.One);
                r *= normalization;
                g *= normalization;
                b *= normalization;
            }
            if (haze != 0)
            {
                var divisor = Vector128.Create(1 - haze);
                r = Vector128.Max(Vector128<double>.Zero, (r - Vector128.Create(haze * 0.07)) / divisor);
                g = Vector128.Max(Vector128<double>.Zero, (g - Vector128.Create(haze * 0.18)) / divisor);
                b = Vector128.Max(Vector128<double>.Zero, (b - Vector128.Create(haze * 0.22)) / divisor);
            }
            var luma = LumaVector(r, g, b);
            var saturationVector = Vector128.Create(saturation);
            r = GradeVector(luma + (r - luma) * saturationVector);
            g = GradeVector(luma + (g - luma) * saturationVector);
            b = GradeVector(luma + (b - luma) * saturationVector);
        }

        private void ProcessPair(ReadOnlySpan<byte> source, Span<byte> result, ReadOnlySpan<double> linear)
        {
            GetGradedPair(source, linear, out var r, out var g, out var b);
            r = r * Vector128.Create(redChannel) + Vector128.Create(redLuminosity);
            g = g * Vector128.Create(greenChannel) + Vector128.Create(greenLuminosity);
            b = b * Vector128.Create(blueChannel) + Vector128.Create(blueLuminosity);
            if (protectHighlights)
            {
                r = ProtectVector(r);
                g = ProtectVector(g);
                b = ProtectVector(b);
            }
            if (mix)
            {
                var amountVector = Vector128.Create(blendAmount);
                var sourceShare = Vector128.Create(blendSource);
                var sourceRed = Vector128.Create(linear[source[2]], linear[source[6]]);
                var sourceGreen = Vector128.Create(linear[source[1]], linear[source[5]]);
                var sourceBlue = Vector128.Create(linear[source[0]], linear[source[4]]);
                r = sourceRed * sourceShare + r * amountVector;
                g = sourceGreen * sourceShare + g * amountVector;
                b = sourceBlue * sourceShare + b * amountVector;
            }
            result[2] = SrgbEncoding.Encode(r.GetElement(0));
            result[1] = SrgbEncoding.Encode(g.GetElement(0));
            result[0] = SrgbEncoding.Encode(b.GetElement(0));
            result[3] = source[3];
            result[6] = SrgbEncoding.Encode(r.GetElement(1));
            result[5] = SrgbEncoding.Encode(g.GetElement(1));
            result[4] = SrgbEncoding.Encode(b.GetElement(1));
            result[7] = source[7];
        }

        private Vector128<double> GradeVector(Vector128<double> value)
            => Vector128.Max(Vector128<double>.Zero,
                (value * Vector128.Create(exposure) - Vector128.Create(0.18)) * Vector128.Create(contrast) + Vector128.Create(0.18));

        private double Finish(double value)
        {
            if (!protectHighlights || value <= HighlightKnee)
                return value;
            double excess = value - HighlightKnee;
            double range = HighlightLimit - HighlightKnee;
            return HighlightKnee + range * (excess / (range + excess));
        }

        private static Vector128<double> ProtectVector(Vector128<double> value)
        {
            var knee = Vector128.Create(HighlightKnee);
            // Below the knee the select keeps every lane, so the division is not needed.
            if (Vector128.LessThanOrEqualAll(value, knee))
                return value;
            var range = Vector128.Create(HighlightLimit - HighlightKnee);
            var excess = Vector128.Max(Vector128<double>.Zero, value - knee);
            return Vector128.ConditionalSelect(Vector128.GreaterThan(value, knee),
                knee + range * (excess / (range + excess)), value);
        }

        private static Vector128<double> LumaVector(Vector128<double> r, Vector128<double> g, Vector128<double> b)
            => Vector128.Create(0.2126) * r + Vector128.Create(0.7152) * g + Vector128.Create(0.0722) * b;

        internal bool CanUseChannelTables => !rebalance && redReconstruction == 0 && haze == 0 && saturation == 1;

        /// <summary>
        /// Fills <see cref="ChannelTables"/> when no stage mixes channels: without red reconstruction, dive gains, dehaze,
        /// or a saturation change, luma normalization and saturation only return each channel to itself, within rounding.
        /// An entry too close to an 8-bit rounding threshold for that rounding to be ignored is flagged, and pixels that
        /// use it run the full pipeline. Returns false when a stage mixes channels.
        /// </summary>
        internal bool TryCreateChannelTables(Span<byte> tables)
        {
            if (!CanUseChannelTables)
                return false;
            Fill(tables, 0, blueChannel, blueLuminosity);
            Fill(tables, 256, greenChannel, greenLuminosity);
            Fill(tables, 512, redChannel, redLuminosity);
            return true;
        }

        private void Fill(Span<byte> tables, int channel, double gain, double luminosity)
        {
            ReadOnlySpan<double> linear = Linear;
            for (int level = 0; level < 256; level++)
            {
                double value = Mix(Finish(Grade(linear[level], exposure, contrast) * gain + luminosity), linear[level]);
                bool exact = SrgbEncoding.TryEncodeAwayFromThresholds(value, TableMargin, out tables[channel + level]);
                tables[ChannelTables.Flags + channel + level] = exact ? (byte)0 : (byte)1;
            }
        }

        internal void ApplyTables(ReadOnlySpan<byte> source, Span<byte> destination, ReadOnlySpan<byte> tables, bool flagged)
        {
            ReadOnlySpan<byte> blue = tables[..256], green = tables.Slice(256, 256), red = tables.Slice(512, 256);
            if (flagged)
            {
                ReadOnlySpan<byte> blueFlags = tables.Slice(ChannelTables.Flags, 256),
                    greenFlags = tables.Slice(ChannelTables.Flags + 256, 256), redFlags = tables.Slice(ChannelTables.Flags + 512, 256);
                ReadOnlySpan<double> linear = Linear;
                for (int i = 0; i < source.Length; i += 4)
                {
                    byte b = source[i], g = source[i + 1], r = source[i + 2];
                    if ((blueFlags[b] | greenFlags[g] | redFlags[r]) != 0)
                    {
                        ProcessPixel(source[i..], destination[i..], linear);
                        continue;
                    }
                    destination[i] = blue[b];
                    destination[i + 1] = green[g];
                    destination[i + 2] = red[r];
                    destination[i + 3] = source[i + 3];
                }
                return;
            }
            if (BitConverter.IsLittleEndian)
            {
                ReadOnlySpan<uint> input = MemoryMarshal.Cast<byte, uint>(source);
                Span<uint> output = MemoryMarshal.Cast<byte, uint>(destination);
                for (int i = 0; i < input.Length; i++)
                {
                    uint pixel = input[i];
                    output[i] = (pixel & 0xFF000000u) | ((uint)red[(int)((pixel >> 16) & 255)] << 16)
                        | ((uint)green[(int)((pixel >> 8) & 255)] << 8) | blue[(int)(pixel & 255)];
                }
                return;
            }
            for (int i = 0; i < source.Length; i += 4)
            {
                destination[i] = blue[source[i]];
                destination[i + 1] = green[source[i + 1]];
                destination[i + 2] = red[source[i + 2]];
                destination[i + 3] = source[i + 3];
            }
        }
    }

    private static double Luma(double r, double g, double b) => 0.2126 * r + 0.7152 * g + 0.0722 * b;
    private static double Grade(double value, double exposure, double contrast)
        => Math.Max(0, (value * exposure - 0.18) * contrast + 0.18);
}
