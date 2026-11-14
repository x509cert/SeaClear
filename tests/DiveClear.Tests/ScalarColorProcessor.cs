using DiveClear.Core;

namespace DiveClear.Tests;

internal static class ScalarColorProcessor
{
    private static readonly double[] Linear = Enumerable.Range(0, 256)
        .Select(i => i / 255.0 <= 0.04045 ? i / 255.0 / 12.92 : Math.Pow((i / 255.0 + 0.055) / 1.055, 2.4))
        .ToArray();

    public static byte[] Process(byte[] source, int width, int height, CorrectionSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        if (width <= 0 || height <= 0 || (long)width * height * 4 != source.Length)
            throw new ArgumentException("The pixel buffer must contain exactly width * height * 4 bytes.");
        cancellationToken.ThrowIfCancellationRequested();
        var result = new byte[source.Length];
        double path = settings.DepthMeters * (1 - settings.ArtificialLight) + settings.DistanceMeters;
        double amount = settings.Strength * (1 - Math.Exp(-path / 18));
        double reconstruction = settings.RedReconstruction * (1 - Math.Exp(-path /
            (settings.Water == WaterType.Green ? 12 : 18))) * (1 - settings.ArtificialLight);
        double greenWeight = settings.Water == WaterType.Green ? 0.3 : 0.7;
        double redGain = Math.Exp(amount * 1.45 + settings.Warmth * 0.35 + settings.Tint * 0.12);
        double greenGain = Math.Exp(amount * (settings.Water == WaterType.Green ? -0.16 : 0.16) - settings.Tint * 0.24);
        double blueGain = Math.Exp(-amount * (settings.Water == WaterType.Green ? 0.02 : 0.13) - settings.Warmth * 0.35);
        double exposure = Math.Pow(2, settings.Exposure);
        double contrast = Math.Pow(2, settings.Contrast);
        double saturation = 1 + settings.Saturation;
        double haze = settings.Dehaze;
        Parallel.For(0, height, new ParallelOptions { CancellationToken = cancellationToken }, y =>
        {
            int end = (y + 1) * width * 4;
            for (int i = y * width * 4; i < end; i += 4)
            {
                if ((i & 4095) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                double r = Linear[source[i + 2]];
                double g = Linear[source[i + 1]];
                double b = Linear[source[i]];
                if (reconstruction > 0)
                {
                    double estimate = g * greenWeight + b * (1 - greenWeight);
                    r += Math.Max(0, estimate - r) * reconstruction;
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
                result[i + 2] = Encode(Protect(Math.Max(0, (r * exposure - 0.18) * contrast + 0.18) * settings.RedGain + settings.RedLuminosity));
                result[i + 1] = Encode(Protect(Math.Max(0, (g * exposure - 0.18) * contrast + 0.18) * settings.GreenGain + settings.GreenLuminosity));
                result[i] = Encode(Protect(Math.Max(0, (b * exposure - 0.18) * contrast + 0.18) * settings.BlueGain + settings.BlueLuminosity));
                result[i + 3] = source[i + 3];
            }
        });
        return result;

        double Protect(double value)
        {
            double knee = Linear[230], range = Linear[250] - knee;
            if (!settings.ProtectHighlights || value <= knee)
                return value;
            double excess = value - knee;
            return knee + range * (excess / (range + excess));
        }
    }

    private static double Luma(double r, double g, double b) => 0.2126 * r + 0.7152 * g + 0.0722 * b;

    internal static byte Encode(double value)
    {
        value = Math.Clamp(value, 0, 1);
        double srgb = value <= 0.0031308 ? value * 12.92 : 1.055 * Math.Pow(value, 1 / 2.4) - 0.055;
        return (byte)Math.Clamp((int)Math.Round(srgb * 255), 0, 255);
    }
}
