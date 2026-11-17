using System.Globalization;
using System.Runtime.InteropServices;

namespace DiveClear.App;

public sealed record VideoFadeSettings(bool FadeIn = true, double FadeInSeconds = VideoFadeSettings.DefaultSeconds,
    bool FadeOut = true, double FadeOutSeconds = VideoFadeSettings.DefaultSeconds)
{
    public const double DefaultSeconds = 1;
    public const double MaximumSeconds = 10;
    public double InSeconds => FadeIn ? FadeInSeconds : 0;
    public double OutSeconds => FadeOut ? FadeOutSeconds : 0;
}

internal static class VideoFade
{
    internal static bool IsValidSeconds(double seconds) => seconds is > 0 and <= VideoFadeSettings.MaximumSeconds;

    internal static bool TryParseSeconds(string text, out double seconds)
    {
        text = text.Trim();
        if (text.EndsWith('s'))
            text = text[..^1].TrimEnd();
        return (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out seconds)
                || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds))
            && IsValidSeconds(seconds);
    }

    internal static string Format(double seconds) => seconds.ToString("0.###", CultureInfo.CurrentCulture);

    // Frame brightness from 0 to 1: the first frame of a fade-in and the last frame of a fade-out are black.
    internal static double Factor(long frame, double frameRate, double duration, double fadeIn, double fadeOut)
    {
        double start = frame / frameRate, factor = 1;
        if (fadeIn > 0)
            factor = Math.Min(factor, start / fadeIn);
        if (fadeOut > 0)
            factor = Math.Min(factor, (duration - start - 1 / frameRate) / fadeOut);
        return Math.Clamp(factor, 0, 1);
    }

    // Scales BGR toward black and keeps alpha.
    internal static void Apply(Span<byte> bgra, double factor)
    {
        if (factor >= 1)
            return;
        uint scale = (uint)Math.Round(Math.Max(0, factor) * 256);
        foreach (ref uint pixel in MemoryMarshal.Cast<byte, uint>(bgra))
        {
            uint redBlue = ((pixel & 0x00FF00FFu) * scale >> 8) & 0x00FF00FFu;
            uint green = ((pixel & 0x0000FF00u) * scale >> 8) & 0x0000FF00u;
            pixel = (pixel & 0xFF000000u) | redBlue | green;
        }
    }

    internal static string? AudioFilter(double duration, double fadeIn, double fadeOut)
    {
        List<string> filters = [];
        if (fadeIn > 0)
            filters.Add($"afade=t=in:st=0:d={Seconds(fadeIn)}");
        if (fadeOut > 0)
            filters.Add($"afade=t=out:st={Seconds(Math.Max(0, duration - fadeOut))}:d={Seconds(fadeOut)}");
        return filters.Count == 0 ? null : string.Join(",", filters);
    }

    private static string Seconds(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
