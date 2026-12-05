using System.Runtime.InteropServices;

namespace DiveClear.Core;

public static class PictureFade
{
    public static double Factor(double positionSeconds, double remainingSeconds, double fadeIn, double fadeOut)
    {
        double factor = 1;
        if (fadeIn > 0)
            factor = Math.Min(factor, positionSeconds / fadeIn);
        if (fadeOut > 0)
            factor = Math.Min(factor, remainingSeconds / fadeOut);
        return Math.Clamp(factor, 0, 1);
    }

    public static void Apply(Span<byte> bgra, double factor)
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
}
