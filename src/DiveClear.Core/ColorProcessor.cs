using System.Runtime.Intrinsics;

namespace DiveClear.Core;

/// <summary>Processes straight-alpha BGRA32 sRGB frames without changing the source buffer.</summary>
public static class ColorProcessor
{
    private static readonly double[] Linear = Enumerable.Range(0, 256)
        .Select(i => i / 255.0 <= 0.04045 ? i / 255.0 / 12.92 : Math.Pow((i / 255.0 + 0.055) / 1.055, 2.4))
        .ToArray();
    private static readonly double HighlightKnee = Linear[230];
    private static readonly double HighlightLimit = Linear[250];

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
        double redPeak = 0, greenPeak = 0, bluePeak = 0;
        double redMinimum = double.PositiveInfinity, greenMinimum = double.PositiveInfinity, blueMinimum = double.PositiveInfinity;
        int visible = 0;
        for (int i = 0; i < source.Length; i += 4)
        {
            if ((i & 4095) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (source[i + 3] == 0)
                continue;
            visible++;
            transform.GetGradedPixel(source.AsSpan(i, 4), out double r, out double g, out double b);
            redPeak = Math.Max(redPeak, r);
            greenPeak = Math.Max(greenPeak, g);
            bluePeak = Math.Max(bluePeak, b);
            redMinimum = Math.Min(redMinimum, r);
            greenMinimum = Math.Min(greenMinimum, g);
            blueMinimum = Math.Min(blueMinimum, b);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (visible == 0)
            return settings;
        const int binCount = 2048;
        Span<int> bins = stackalloc int[binCount * 3];
        bins.Clear();
        for (int i = 0; i < source.Length; i += 4)
        {
            if ((i & 4095) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (source[i + 3] == 0)
                continue;
            transform.GetGradedPixel(source.AsSpan(i, 4), out double r, out double g, out double b);
            bins[Bin(r, redPeak)]++;
            bins[binCount + Bin(g, greenPeak)]++;
            bins[binCount * 2 + Bin(b, bluePeak)]++;
        }
        double redHighlight = Highlight(Percentile(bins[..binCount], redPeak, visible), redPeak);
        double greenHighlight = Highlight(Percentile(bins.Slice(binCount, binCount), greenPeak, visible), greenPeak);
        double blueHighlight = Highlight(Percentile(bins[(binCount * 2)..], bluePeak, visible), bluePeak);
        // Invert the shoulder so the populated highlights land near 95% after protection.
        double range = HighlightLimit - HighlightKnee;
        double target = HighlightKnee + range * (Linear[242] - HighlightKnee) / (HighlightLimit - Linear[242]);
        double peakCeiling = target;
        double shadowFloor = Linear[8];
        target = LimitTarget(target, redMinimum, redPeak, redHighlight, shadowFloor, peakCeiling);
        target = LimitTarget(target, greenMinimum, greenPeak, greenHighlight, shadowFloor, peakCeiling);
        target = LimitTarget(target, blueMinimum, bluePeak, blueHighlight, shadowFloor, peakCeiling);
        if (redHighlight <= 0 && greenHighlight <= 0 && blueHighlight <= 0
            && settings.RedLuminosity <= 0 && settings.GreenLuminosity <= 0 && settings.BlueLuminosity <= 0)
            return settings;
        var red = Fit(redMinimum, redPeak, redHighlight, settings.RedGain, settings.RedLuminosity);
        var green = Fit(greenMinimum, greenPeak, greenHighlight, settings.GreenGain, settings.GreenLuminosity);
        var blue = Fit(blueMinimum, bluePeak, blueHighlight, settings.BlueGain, settings.BlueLuminosity);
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

        static double Percentile(ReadOnlySpan<int> histogram, double maximum, int count)
        {
            int remaining = (int)Math.Ceiling(count * 0.995);
            for (int i = 0; i < histogram.Length; i++)
            {
                remaining -= histogram[i];
                if (remaining <= 0)
                    return maximum * Math.Min(i + 1, binCount - 1) / (binCount - 1);
            }
            return maximum;
        }

        static double Highlight(double percentile, double maximum) => percentile > 0 ? percentile : maximum;

        static double LimitTarget(double target, double minimum, double maximum, double highlight, double floor, double ceiling)
        {
            // A channel whose peak cannot reach the ceiling at maximum gain cannot limit the other channels.
            if (maximum <= 0 || maximum * 2 + floor < ceiling)
                return target;
            double limit = ceiling * (highlight / maximum);
            if (minimum * (ceiling / maximum) < floor && maximum > minimum)
                limit = floor + (ceiling - floor) * ((highlight - minimum) / (maximum - minimum));
            // A gain-limited channel must not darken every other channel to its achievable level.
            return Math.Min(target, limit);
        }

        (double Gain, double Luminosity) Fit(double minimum, double maximum, double highlight, double gain, double luminosity)
        {
            if (maximum <= 0)
                return (gain, luminosity);
            gain = Math.Min(2, target / highlight);
            luminosity = 0;
            if (minimum * gain < shadowFloor)
            {
                if (highlight > minimum && target > shadowFloor)
                    gain = Math.Min(gain, (target - shadowFloor) / (highlight - minimum));
                if (maximum > minimum)
                    gain = Math.Min(gain, (peakCeiling - shadowFloor) / (maximum - minimum));
                luminosity = shadowFloor - minimum * gain;
            }
            return (Math.Clamp(gain, 0, 2), Math.Clamp(luminosity, 0, 1));
        }
    }

    internal static bool IsNeutral(CorrectionSettings settings)
        => settings.Strength == 0 && settings.Warmth == 0 && settings.Tint == 0 && settings.Exposure == 0
            && settings.RedReconstruction == 0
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
        var transform = new Transform(settings);
        if (source.Length < 16384)
        {
            transform.ProcessRow(source, destination, cancellationToken);
            return;
        }
        ProcessRows(source, destination, width, height, transform, cancellationToken);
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
        private readonly bool protectHighlights;

        internal Transform(CorrectionSettings settings)
        {
            // Bounded artistic compensation, not an inverse optical model.
            double path = settings.DepthMeters * (1 - settings.ArtificialLight) + settings.DistanceMeters;
            double amount = settings.Strength * (1 - Math.Exp(-path / 18));
            redReconstruction = settings.RedReconstruction * (1 - Math.Exp(-path /
                (settings.Water == WaterType.Green ? 12 : 18))) * (1 - settings.ArtificialLight);
            reconstructionGreenWeight = settings.Water == WaterType.Green ? 0.3 : 0.7;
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
        }

        // The layout is shared with Shaders\ColorCorrection.hlsl in the app.
        internal double[] ExportConstants() =>
        [
            .. Linear, .. SrgbEncoding.RoundingThresholds,
            redGain, greenGain, blueGain, exposure, contrast, saturation, haze,
            redChannel, greenChannel, blueChannel, redLuminosity, greenLuminosity, blueLuminosity,
            HighlightKnee, HighlightLimit - HighlightKnee, 0.2126, 0.7152, 0.0722, 0.18,
            0.07, 0.18, 0.22, protectHighlights ? 1 : 0,
            redReconstruction, reconstructionGreenWeight
        ];

        internal void ProcessRow(ReadOnlySpan<byte> source, Span<byte> result, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Vector128.IsHardwareAccelerated)
            {
                // Small rows are faster without SIMD setup.
                if (source.Length < 128)
                {
                    ProcessScalarRow(source, result, token);
                    return;
                }
                var input = source;
                var output = result;
                while (input.Length >= Vector128<double>.Count * 4)
                {
                    if ((input.Length & 4095) < Vector128<double>.Count * 4)
                        token.ThrowIfCancellationRequested();
                    ProcessPair(input, output);
                    input = input[(Vector128<double>.Count * 4)..];
                    output = output[(Vector128<double>.Count * 4)..];
                }
                if (!input.IsEmpty)
                    ProcessPair(source[^(Vector128<double>.Count * 4)..], result[^(Vector128<double>.Count * 4)..]);
                return;
            }
            ProcessScalarRow(source, result, token);
        }

        private void ProcessScalarRow(ReadOnlySpan<byte> source, Span<byte> result, CancellationToken token)
        {
            for (int i = 0; i < source.Length; i += 4)
            {
                if ((i & 4095) == 0)
                    token.ThrowIfCancellationRequested();
                ProcessPixel(source[i..], result[i..]);
            }
        }

        private void ProcessPixel(ReadOnlySpan<byte> source, Span<byte> result)
        {
            GetGradedPixel(source, out double r, out double g, out double b);
            result[2] = SrgbEncoding.Encode(Finish(r * redChannel + redLuminosity));
            result[1] = SrgbEncoding.Encode(Finish(g * greenChannel + greenLuminosity));
            result[0] = SrgbEncoding.Encode(Finish(b * blueChannel + blueLuminosity));
            result[3] = source[3];
        }

        internal void GetGradedPixel(ReadOnlySpan<byte> source, out double r, out double g, out double b)
        {
            r = Linear[source[2]];
            g = Linear[source[1]];
            b = Linear[source[0]];
            if (redReconstruction > 0)
            {
                double estimate = g * reconstructionGreenWeight + b * (1 - reconstructionGreenWeight);
                r += Math.Max(0, estimate - r) * redReconstruction;
            }
            double originalLuma = Luma(r, g, b);
            r *= redGain;
            g *= greenGain;
            b *= blueGain;
            double newLuma = Luma(r, g, b);
            double normalization = newLuma > 0 ? originalLuma / newLuma : 1;
            r *= normalization;
            g *= normalization;
            b *= normalization;
            r = Math.Max(0, (r - haze * 0.07) / (1 - haze));
            g = Math.Max(0, (g - haze * 0.18) / (1 - haze));
            b = Math.Max(0, (b - haze * 0.22) / (1 - haze));
            double luma = Luma(r, g, b);
            r = luma + (r - luma) * saturation;
            g = luma + (g - luma) * saturation;
            b = luma + (b - luma) * saturation;
            r = Grade(r, exposure, contrast);
            g = Grade(g, exposure, contrast);
            b = Grade(b, exposure, contrast);
        }

        private void ProcessPair(ReadOnlySpan<byte> source, Span<byte> result)
        {
            var r = Vector128.Create(Linear[source[2]], Linear[source[6]]);
            var g = Vector128.Create(Linear[source[1]], Linear[source[5]]);
            var b = Vector128.Create(Linear[source[0]], Linear[source[4]]);
            if (redReconstruction > 0)
            {
                var estimate = g * Vector128.Create(reconstructionGreenWeight)
                    + b * Vector128.Create(1 - reconstructionGreenWeight);
                r += Vector128.Max(Vector128<double>.Zero, estimate - r) * Vector128.Create(redReconstruction);
            }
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
            var divisor = Vector128.Create(1 - haze);
            r = Vector128.Max(Vector128<double>.Zero, (r - Vector128.Create(haze * 0.07)) / divisor);
            g = Vector128.Max(Vector128<double>.Zero, (g - Vector128.Create(haze * 0.18)) / divisor);
            b = Vector128.Max(Vector128<double>.Zero, (b - Vector128.Create(haze * 0.22)) / divisor);
            var luma = LumaVector(r, g, b);
            var saturationVector = Vector128.Create(saturation);
            r = GradeVector(luma + (r - luma) * saturationVector) * Vector128.Create(redChannel) + Vector128.Create(redLuminosity);
            g = GradeVector(luma + (g - luma) * saturationVector) * Vector128.Create(greenChannel) + Vector128.Create(greenLuminosity);
            b = GradeVector(luma + (b - luma) * saturationVector) * Vector128.Create(blueChannel) + Vector128.Create(blueLuminosity);
            if (protectHighlights)
            {
                r = ProtectVector(r);
                g = ProtectVector(g);
                b = ProtectVector(b);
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
            var range = Vector128.Create(HighlightLimit - HighlightKnee);
            var excess = Vector128.Max(Vector128<double>.Zero, value - knee);
            return Vector128.ConditionalSelect(Vector128.GreaterThan(value, knee),
                knee + range * (excess / (range + excess)), value);
        }

        private static Vector128<double> LumaVector(Vector128<double> r, Vector128<double> g, Vector128<double> b)
            => Vector128.Create(0.2126) * r + Vector128.Create(0.7152) * g + Vector128.Create(0.0722) * b;
    }

    private static double Luma(double r, double g, double b) => 0.2126 * r + 0.7152 * g + 0.0722 * b;
    private static double Grade(double value, double exposure, double contrast)
        => Math.Max(0, (value * exposure - 0.18) * contrast + 0.18);
}
