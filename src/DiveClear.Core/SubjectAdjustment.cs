namespace DiveClear.Core;

/// <summary>One stationary oval in normalized, unrotated source coordinates, independent of the global grade.</summary>
public sealed record SubjectAdjustment(double X, double Y, double Width, double Height,
    double Exposure = 0, double Warmth = 0, double Feather = 0.4)
{
    public void Validate()
    {
        if (!(X >= 0 && Y >= 0 && Width > 0 && Height > 0 && X + Width <= 1.000000001 && Y + Height <= 1.000000001))
            throw new ArgumentOutOfRangeException(nameof(Width), "The subject oval must fit inside the image.");
        if (Exposure is not (>= -3 and <= 3))
            throw new ArgumentOutOfRangeException(nameof(Exposure));
        if (Warmth is not (>= -1 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(Warmth));
        if (Feather is not (>= 0 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(Feather));
    }
}

public static partial class ColorProcessor
{
    // Apply to the completed CPU or GPU grade, before rotation and video fades.
    internal static void ApplySubject(byte[] pixels, int width, int height, SubjectAdjustment? subject,
        double amount, CancellationToken token)
    {
        if (subject is null)
            return;
        subject.Validate();
        token.ThrowIfCancellationRequested();
        if (amount == 0 || (subject.Exposure == 0 && subject.Warmth == 0))
            return;
        double rx = subject.Width * width / 2, ry = subject.Height * height / 2;
        double cx = subject.X * width + rx, cy = subject.Y * height + ry;
        double gain = Math.Pow(2, subject.Exposure), warmth = Math.Exp(subject.Warmth * 0.35);
        double red = gain * warmth - 1, green = gain - 1, blue = gain / warmth - 1;
        double inner = 1 - subject.Feather;
        int bottom = Math.Min(height, (int)Math.Ceiling(cy + ry));
        for (int y = (int)Math.Floor(subject.Y * height); y < bottom; y++)
        {
            token.ThrowIfCancellationRequested();
            double dy = (y + 0.5 - cy) / ry;
            if (Math.Abs(dy) >= 1)
                continue;
            double extent = rx * Math.Sqrt(1 - dy * dy);
            int right = Math.Min(width, (int)Math.Ceiling(cx + extent));
            for (int x = Math.Max(0, (int)Math.Floor(cx - extent)); x < right; x++)
            {
                double dx = (x + 0.5 - cx) / rx;
                double distanceSquared = dx * dx + dy * dy;
                if (distanceSquared >= 1)
                    continue;
                double weight = amount;
                if (distanceSquared > inner * inner)
                {
                    double t = (1 - Math.Sqrt(distanceSquared)) / subject.Feather;
                    weight *= t * t * (3 - 2 * t);
                }
                int i = (y * width + x) * 4;
                pixels[i] = SrgbEncoding.Encode(Linear[pixels[i]] * (1 + blue * weight));
                pixels[i + 1] = SrgbEncoding.Encode(Linear[pixels[i + 1]] * (1 + green * weight));
                pixels[i + 2] = SrgbEncoding.Encode(Linear[pixels[i + 2]] * (1 + red * weight));
            }
        }
    }
}
