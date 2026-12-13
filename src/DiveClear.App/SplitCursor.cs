using System.IO;
using System.Windows.Input;

namespace DiveClear.App;

/// <summary>
/// The cursor over the split-view divider: a double bar between left and right arrows, white with a black outline,
/// so grabbing the divider looks different from the horizontal-resize cursor that scrubs video.
/// </summary>
public static class SplitCursor
{
    private const int Size = 32, Center = 16;

    public static Cursor Instance { get; } = Create();

    private static Cursor Create()
    {
        using var stream = new MemoryStream(CreateData());
        return new Cursor(stream, scaleWithDpi: true);
    }

    private static bool IsFill(int x, int y)
    {
        if ((uint)x >= Size || (uint)y >= Size)
            return false;
        double dx = Math.Abs(x + 0.5 - Center), dy = Math.Abs(y + 0.5 - Center);
        return (dx is >= 1 and <= 3 && dy <= 11)
            || (dx is >= 4.5 and <= 8 && dy <= 1)
            || (dx is >= 8 and <= 14 && dy <= (14 - dx) * 0.85 + 0.5);
    }

    private static bool IsOutline(int x, int y)
    {
        if (IsFill(x, y))
            return false;
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
                if (IsFill(x + dx, y + dy))
                    return true;
        return false;
    }

    internal static byte[] CreateData()
    {
        const int pixelBytes = Size * Size * 4, maskBytes = Size * 4;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        // A CUR directory followed by a bottom-up BGRA DIB and its transparency mask.
        writer.Write((ushort)0);
        writer.Write((ushort)2);
        writer.Write((ushort)1);
        writer.Write((byte)Size);
        writer.Write((byte)Size);
        writer.Write((ushort)0);
        writer.Write((ushort)Center);
        writer.Write((ushort)Center);
        writer.Write(40 + pixelBytes + maskBytes);
        writer.Write(22);
        writer.Write(40);
        writer.Write(Size);
        writer.Write(Size * 2);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(0);
        writer.Write(pixelBytes);
        for (int i = 0; i < 4; i++)
            writer.Write(0);
        for (int y = Size - 1; y >= 0; y--)
            for (int x = 0; x < Size; x++)
                writer.Write(IsFill(x, y) ? 0xFFFFFFFFu : IsOutline(x, y) ? 0xFF000000u : 0u);
        for (int y = Size - 1; y >= 0; y--)
            for (int x = 0; x < Size; x += 8)
            {
                byte mask = 0;
                for (int bit = 0; bit < 8; bit++)
                    if (!IsFill(x + bit, y) && !IsOutline(x + bit, y))
                        mask |= (byte)(1 << (7 - bit));
                writer.Write(mask);
            }
        return stream.ToArray();
    }
}
