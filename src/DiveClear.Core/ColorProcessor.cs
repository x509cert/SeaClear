using System.Runtime.Intrinsics;

namespace DiveClear.Core;

/// <summary>Processes straight-alpha BGRA32 sRGB frames without changing the source buffer.</summary>
public static class ColorProcessor
{
    private static readonly double[] Linear = Enumerable.Range(0, 256)
        .Select(i => i / 255.0 <= 0.04045 ? i / 255.0 / 12.92 : Math.Pow((i / 255.0 + 0.055) / 1.055, 2.4))
        .ToArray();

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

    private static void ProcessCore(byte[] source, byte[] destination, int width, int height, CorrectionSettings settings,
        CancellationToken cancellationToken)
    {
        if (settings.Strength == 0 && settings.Warmth == 0 && settings.Tint == 0 && settings.Exposure == 0
            && settings.Contrast == 0 && settings.Saturation == 0 && settings.Dehaze == 0
            && settings.RedGain == 1 && settings.GreenGain == 1 && settings.BlueGain == 1
            && settings.RedLuminosity == 0 && settings.GreenLuminosity == 0 && settings.BlueLuminosity == 0)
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

    private static void Validate(byte[] source, int width, int height, CorrectionSettings settings, CancellationToken token)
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

        internal Transform(CorrectionSettings settings)
        {
            // Bounded artistic compensation, not an inverse optical model.
            double path = settings.DepthMeters * (1 - settings.ArtificialLight) + settings.DistanceMeters;
            double amount = settings.Strength * (1 - Math.Exp(-path / 18));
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
        }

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
            double r = Linear[source[2]];
            double g = Linear[source[1]];
            double b = Linear[source[0]];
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
            result[2] = SrgbEncoding.Encode(Grade(r, exposure, contrast) * redChannel + redLuminosity);
            result[1] = SrgbEncoding.Encode(Grade(g, exposure, contrast) * greenChannel + greenLuminosity);
            result[0] = SrgbEncoding.Encode(Grade(b, exposure, contrast) * blueChannel + blueLuminosity);
            result[3] = source[3];
        }

        private void ProcessPair(ReadOnlySpan<byte> source, Span<byte> result)
        {
            var r = Vector128.Create(Linear[source[2]], Linear[source[6]]);
            var g = Vector128.Create(Linear[source[1]], Linear[source[5]]);
            var b = Vector128.Create(Linear[source[0]], Linear[source[4]]);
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

        private static Vector128<double> LumaVector(Vector128<double> r, Vector128<double> g, Vector128<double> b)
            => Vector128.Create(0.2126) * r + Vector128.Create(0.7152) * g + Vector128.Create(0.0722) * b;
    }

    private static double Luma(double r, double g, double b) => 0.2126 * r + 0.7152 * g + 0.0722 * b;
    private static double Grade(double value, double exposure, double contrast)
        => Math.Max(0, (value * exposure - 0.18) * contrast + 0.18);
}
