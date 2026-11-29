namespace DiveClear.Core;

internal static class SrgbEncoding
{
    private const int TableSize = 4096;
    private static readonly double[] Thresholds = CreateThresholds();
    private static readonly byte[] Table = CreateTable();
    internal static ReadOnlySpan<double> RoundingThresholds => Thresholds;
    internal static ReadOnlySpan<byte> LookupTable => Table;

    internal static byte Encode(double value)
    {
        if (value > 0 && value < 1)
        {
            // A power-of-two bucket is narrower than one byte transition; correct its single possible boundary.
            int result = Table[(int)(value * TableSize)];
            return (byte)(result < 255 && value >= Thresholds[result] ? result + 1 : result);
        }
        return value >= 1 ? (byte)255 : value <= 0 ? (byte)0 : EncodeScalar(value);
    }

    /// <summary>
    /// Encodes <paramref name="value"/> and reports whether every value within <paramref name="margin"/> of it encodes to the
    /// same byte, so a result computed with slightly different rounding cannot differ.
    /// </summary>
    internal static bool TryEncodeAwayFromThresholds(double value, double margin, out byte result)
    {
        result = Encode(value);
        // Thresholds[i] is the smallest value that encodes above i.
        return !double.IsNaN(value)
            && (result == 0 || value - Thresholds[result - 1] > margin)
            && (result == 255 || Thresholds[result] - value > margin);
    }

    private static double[] CreateThresholds()
    {
        var thresholds = new double[255];
        for (int i = 0; i < thresholds.Length; i++)
        {
            long low = 0;
            long high = BitConverter.DoubleToInt64Bits(1);
            // Locate the exact rounded-byte transition, including ties-to-even and libm rounding.
            while (high - low > 1)
            {
                long middle = low + (high - low) / 2;
                if (EncodeScalar(BitConverter.Int64BitsToDouble(middle)) > i)
                    high = middle;
                else
                    low = middle;
            }
            thresholds[i] = BitConverter.Int64BitsToDouble(high);
        }
        return thresholds;
    }

    private static byte[] CreateTable()
    {
        var table = new byte[TableSize];
        int result = 0;
        for (int i = 0; i < table.Length; i++)
        {
            double value = (double)i / TableSize;
            while (result < 255 && value >= Thresholds[result])
                result++;
            table[i] = (byte)result;
        }
        return table;
    }

    private static byte EncodeScalar(double value)
    {
        value = Math.Clamp(value, 0, 1);
        double srgb = value <= 0.0031308 ? value * 12.92 : 1.055 * Math.Pow(value, 1 / 2.4) - 0.055;
        return (byte)Math.Clamp((int)Math.Round(srgb * 255), 0, 255);
    }
}
