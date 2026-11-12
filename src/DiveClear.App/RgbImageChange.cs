namespace DiveClear.App;

public sealed record RgbChannelChange(double Original, double Edited)
{
    public double Delta => Edited - Original;
    public string Summary => $"{Original:0.#} -> {Edited:0.#} ({Delta:+0.#;-0.#;0})";
}

public sealed record RgbImageChange(RgbChannelChange Red, RgbChannelChange Green, RgbChannelChange Blue)
{
    public static RgbImageChange Empty { get; } = new(new(0, 0), new(0, 0), new(0, 0));

    internal static RgbImageChange Calculate(byte[] original, byte[] edited, CancellationToken token)
    {
        long sourceRed = 0, sourceGreen = 0, sourceBlue = 0;
        long editedRed = 0, editedGreen = 0, editedBlue = 0, count = 0;
        for (int i = 0; i < original.Length; i += 4)
        {
            if ((i & 16383) == 0)
                token.ThrowIfCancellationRequested();
            if (original[i + 3] == 0)
                continue;
            sourceBlue += original[i];
            sourceGreen += original[i + 1];
            sourceRed += original[i + 2];
            editedBlue += edited[i];
            editedGreen += edited[i + 1];
            editedRed += edited[i + 2];
            count++;
        }
        return count == 0 ? Empty : new(
            new(sourceRed / (double)count, editedRed / (double)count),
            new(sourceGreen / (double)count, editedGreen / (double)count),
            new(sourceBlue / (double)count, editedBlue / (double)count));
    }
}
