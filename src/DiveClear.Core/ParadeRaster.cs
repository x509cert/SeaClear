namespace DiveClear.Core;

public static class ParadeRaster
{
    public const int Width = RgbParade.Columns * 3;
    public const int Height = 256;
    private static readonly double[] SmallLogs = Enumerable.Range(0, 257).Select(i => Math.Log(1.0 + i)).ToArray();

    public static void Draw(RgbParade parade, Span<byte> raster)
    {
        if (raster.Length != Width * Height * 4)
            throw new ArgumentException("The parade raster must be 288 x 256 BGRA32.", nameof(raster));
        raster.Clear();
        double scale = Math.Log(1.0 + parade.PeakCount);
        for (int channel = 0; channel < 3; channel++)
            for (int column = 0; column < RgbParade.Columns; column++)
                for (int level = 0; level < 256; level++)
                {
                    int count = parade[channel, column, level];
                    if (count == 0)
                        continue;
                    double log = (uint)count < (uint)SmallLogs.Length ? SmallLogs[count] : Math.Log(1.0 + count);
                    double intensity = 0.2 + 0.8 * log / scale;
                    int offset = ((255 - level) * Width + channel * RgbParade.Columns + column) * 4;
                    raster[offset] = (byte)((channel == 2 ? 255 : 65) * intensity);
                    raster[offset + 1] = (byte)((channel == 1 ? 255 : 65) * intensity);
                    raster[offset + 2] = (byte)((channel == 0 ? 255 : 65) * intensity);
                    raster[offset + 3] = 255;
                }
    }
}
