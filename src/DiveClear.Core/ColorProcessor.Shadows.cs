using System.Buffers;

namespace DiveClear.Core;

public static partial class ColorProcessor
{
    // Both the CPU and DirectX grade feed this pass. Read a stable neighborhood, never a row already lifted.
    internal static void ApplyShadowLift(byte[] source, byte[] destination, int width, int height,
        CorrectionSettings settings, CancellationToken token)
    {
        if (settings.LiftShadows == 0 || settings.Amount == 0)
            return;

        var grade = ArrayPool<byte>.Shared.Rent(destination.Length);
        try
        {
            int stride = width * 4;
            double amount = settings.Amount;
            // With a partial blend, preserve the original pipeline's unrounded highlights in destination.
            // Only shadows need the full-strength grade for their neighborhood and final linear blend.
            if (amount == 1)
                destination.CopyTo(grade, 0);
            else
                ProcessGrade(source, grade, width, height, settings with { Amount = 1 }, token);
            double cutoff = Linear[180];
            if (destination.Length < ParallelThresholdBytes)
            {
                for (int y = 0; y < height; y++)
                    ProcessRow(y);
            }
            else
                Parallel.For(0, height, new ParallelOptions { CancellationToken = token }, ProcessRow);

            void ProcessRow(int y)
            {
                int start = y * stride;
                for (int i = start; i < start + stride; i += 4)
                {
                    if ((i & 4095) == 0)
                        token.ThrowIfCancellationRequested();
                    double b = Linear[grade[i]], g = Linear[grade[i + 1]], r = Linear[grade[i + 2]];
                    double peak = Math.Max(r, Math.Max(g, b));
                    if (peak > 0 && peak < cutoff && grade[i + 3] != 0)
                    {
                        double fade = 1 - peak / cutoff;
                        double lift = settings.LiftShadows * fade * fade;
                        double luma = Luma(r, g, b);
                        double dr = 0, dg = 0, db = 0, weight = 1;
                        if (i > start) Include(i - 4);
                        if (i + 4 < start + stride) Include(i + 4);
                        if (y > 0) Include(i - stride);
                        if (y + 1 < height) Include(i + stride);
                        double gain = 1 + 2 * lift;
                        double smooth = lift / weight;
                        r = Math.Max(0, r + dr * smooth) * gain;
                        g = Math.Max(0, g + dg * smooth) * gain;
                        b = Math.Max(0, b + db * smooth) * gain;

                        // Subtract the brightness difference so only chroma crosses between similar pixels.
                        void Include(int j)
                        {
                            if (grade[j + 3] == 0)
                                return;
                            double nr = Linear[grade[j + 2]], ng = Linear[grade[j + 1]], nb = Linear[grade[j]];
                            double delta = Luma(nr, ng, nb) - luma;
                            double distance = Math.Max(Math.Abs(delta) * 2,
                                Math.Max(Math.Abs(nr - r), Math.Max(Math.Abs(ng - g), Math.Abs(nb - b))));
                            double w = 1 - distance / (0.025 + 0.5 * luma);
                            if (w <= 0)
                                return;
                            weight += w;
                            dr += (nr - r - delta) * w;
                            dg += (ng - g - delta) * w;
                            db += (nb - b - delta) * w;
                        }
                    }
                    else
                        continue;
                    destination[i] = SrgbEncoding.Encode(Linear[source[i]] * (1 - amount) + b * amount);
                    destination[i + 1] = SrgbEncoding.Encode(Linear[source[i + 1]] * (1 - amount) + g * amount);
                    destination[i + 2] = SrgbEncoding.Encode(Linear[source[i + 2]] * (1 - amount) + r * amount);
                }
            }
        }
        finally { ArrayPool<byte>.Shared.Return(grade); }
    }
}
