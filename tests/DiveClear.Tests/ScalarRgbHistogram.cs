namespace DiveClear.Tests;

internal sealed class ScalarRgbHistogram
{
    public IReadOnlyList<int> Red { get; }
    public IReadOnlyList<int> Green { get; }
    public IReadOnlyList<int> Blue { get; }
    public int SampleCount { get; }
    public int PeakCount { get; }

    private ScalarRgbHistogram(int[] red, int[] green, int[] blue, int sampleCount)
    {
        Red = Array.AsReadOnly(red);
        Green = Array.AsReadOnly(green);
        Blue = Array.AsReadOnly(blue);
        SampleCount = sampleCount;
        PeakCount = Math.Max(red.Max(), Math.Max(green.Max(), blue.Max()));
    }

    public static ScalarRgbHistogram Calculate(byte[] pixels, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Length % 4 != 0)
            throw new ArgumentException("The pixel buffer must contain complete BGRA32 pixels.", nameof(pixels));
        cancellationToken.ThrowIfCancellationRequested();
        int[] red = new int[256], green = new int[256], blue = new int[256];
        int count = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if ((i & 4095) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (pixels[i + 3] == 0)
                continue;
            blue[pixels[i]]++;
            green[pixels[i + 1]]++;
            red[pixels[i + 2]]++;
            count++;
        }
        return new(red, green, blue, count);
    }
}
