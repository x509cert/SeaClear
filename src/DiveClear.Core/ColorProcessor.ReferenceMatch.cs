namespace DiveClear.Core;

/// <summary>A reference frame's linear-light color ratios, normalized to unit luminance.</summary>
public sealed class ColorReference
{
    internal ColorReference(double red, double green, double blue) => (Red, Green, Blue) = (red, green, blue);
    internal double Red { get; }
    internal double Green { get; }
    internal double Blue { get; }
}

public sealed record ReferenceMatchFit(CorrectionSettings Settings, bool IsLimited);

public static partial class ColorProcessor
{
    public static ColorReference CaptureColorReference(byte[] source, int width, int height, CorrectionSettings settings,
        CancellationToken token = default)
    {
        Validate(source, width, height, settings, token);
        var (red, green, blue, visible) = GradedMeans(source, width, height, settings, token);
        if (visible == 0)
            throw new InvalidOperationException("Choose a reference frame with visible color.");
        red = Math.Max(0, red * settings.RedGain + settings.RedLuminosity);
        green = Math.Max(0, green * settings.GreenGain + settings.GreenLuminosity);
        blue = Math.Max(0, blue * settings.BlueGain + settings.BlueLuminosity);
        double luminance = Luma(red, green, blue);
        if (luminance < Linear[4])
            throw new InvalidOperationException("Choose a brighter reference frame with visible color.");
        return new(red / luminance, green / luminance, blue / luminance);
    }

    /// <summary>Matches the reference's color ratios with RGB gains, retaining scene brightness and all other adjustments.</summary>
    public static ReferenceMatchFit MatchColorReference(byte[] source, int width, int height, CorrectionSettings settings,
        ColorReference reference, double strength = 1, CancellationToken token = default)
    {
        Validate(source, width, height, settings, token);
        ArgumentNullException.ThrowIfNull(reference);
        if (!double.IsFinite(strength) || strength is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(strength));
        if (strength == 0)
            return new(settings, false);
        var (red, green, blue, visible) = GradedMeans(source, width, height, settings, token);
        if (visible == 0)
            return new(settings, false);
        double luminance = Luma(Math.Max(0, red * settings.RedGain + settings.RedLuminosity),
            Math.Max(0, green * settings.GreenGain + settings.GreenLuminosity),
            Math.Max(0, blue * settings.BlueGain + settings.BlueLuminosity));
        if (luminance < Linear[4])
            return new(settings, false);
        bool limited = false;
        // If a channel cannot reach the requested brightness, lower all targets together to retain the reference hue.
        double TargetLimit(double mean, double ratio, double offset)
            => mean > 1e-10 && ratio > 1e-10 ? Math.Max(0, (mean * 2 + offset) / ratio) : double.PositiveInfinity;
        double boundedLuminance = Math.Min(luminance, Math.Min(TargetLimit(red, reference.Red, settings.RedLuminosity),
            Math.Min(TargetLimit(green, reference.Green, settings.GreenLuminosity),
                TargetLimit(blue, reference.Blue, settings.BlueLuminosity))));
        limited = boundedLuminance < luminance - 1e-9;
        luminance = boundedLuminance;
        double Gain(double mean, double target, double gain, double offset)
        {
            if (mean <= 1e-10)
            {
                limited |= target > 1e-5;
                return gain;
            }
            double wanted = (target - offset) / mean;
            double bounded = Math.Clamp(wanted, 0, 2);
            limited |= Math.Abs(wanted - bounded) > 1e-9;
            return gain + (bounded - gain) * strength;
        }
        var matched = settings with
        {
            RedGain = Gain(red, reference.Red * luminance, settings.RedGain, settings.RedLuminosity),
            GreenGain = Gain(green, reference.Green * luminance, settings.GreenGain, settings.GreenLuminosity),
            BlueGain = Gain(blue, reference.Blue * luminance, settings.BlueGain, settings.BlueLuminosity)
        };
        return new(matched, limited);
    }

    private static (double Red, double Green, double Blue, int Visible) GradedMeans(byte[] pixels, int width, int height,
        CorrectionSettings settings, CancellationToken token)
    {
        var transform = new Transform(settings);
        double red = 0, green = 0, blue = 0;
        int visible = 0;
        for (int y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int i = y * width * 4, end = i + width * 4; i < end; i += 4)
            {
                if (pixels[i + 3] == 0)
                    continue;
                transform.GetGradedPixel(pixels.AsSpan(i, 4), out double r, out double g, out double b);
                red += r;
                green += g;
                blue += b;
                visible++;
            }
        }
        token.ThrowIfCancellationRequested();
        return visible == 0 ? (0, 0, 0, 0) : (red / visible, green / visible, blue / visible, visible);
    }
}
