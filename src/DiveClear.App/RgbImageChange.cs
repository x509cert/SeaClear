using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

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
        if (original.Length == 0)
            return Empty;
        long sourceRed = 0, sourceGreen = 0, sourceBlue = 0;
        long editedRed = 0, editedGreen = 0, editedBlue = 0, count = 0;
        bool allVisible = BitConverter.IsLittleEndian
            && MemoryMarshal.Cast<byte, uint>(original.AsSpan()).IndexOfAnyInRange(0u, 0x00FF_FFFFu) < 0;
        if (allVisible && Vector128.IsHardwareAccelerated && original.Length >= 16 && edited.Length == original.Length)
        {
            Vector128<ulong> origBG = default, origRA = default;
            Vector128<ulong> editBG = default, editRA = default;
            int offset = 0;
            while (offset + 16 <= original.Length)
            {
                if ((offset & 16383) == 0)
                    token.ThrowIfCancellationRequested();
                // 128 iterations * 510 <= 65,280, so ushort accumulation cannot overflow.
                int chunkEnd = Math.Min(original.Length - (original.Length & 15), offset + 2048);
                var origChunk = original.AsSpan(offset, chunkEnd - offset);
                var editChunk = edited.AsSpan(offset, chunkEnd - offset);
                Vector128<ushort> origU16 = default, editU16 = default;
                while (origChunk.Length >= 16)
                {
                    var (ol, ou) = Vector128.Widen(Vector128.Create<byte>(origChunk));
                    var (el, eu) = Vector128.Widen(Vector128.Create<byte>(editChunk));
                    origU16 += ol + ou;
                    editU16 += el + eu;
                    origChunk = origChunk[16..];
                    editChunk = editChunk[16..];
                }
                var (ol32, ou32) = Vector128.Widen(origU16);
                var (o64Lo, o64Hi) = Vector128.Widen(ol32 + ou32);
                origBG += o64Lo;
                origRA += o64Hi;
                var (el32, eu32) = Vector128.Widen(editU16);
                var (e64Lo, e64Hi) = Vector128.Widen(el32 + eu32);
                editBG += e64Lo;
                editRA += e64Hi;
                offset = chunkEnd;
            }
            sourceBlue = (long)origBG.GetElement(0);
            sourceGreen = (long)origBG.GetElement(1);
            sourceRed = (long)origRA.GetElement(0);
            editedBlue = (long)editBG.GetElement(0);
            editedGreen = (long)editBG.GetElement(1);
            editedRed = (long)editRA.GetElement(0);
            count = offset >> 2;
            for (int i = offset; i < original.Length; i += 4)
            {
                sourceBlue += original[i];
                sourceGreen += original[i + 1];
                sourceRed += original[i + 2];
                editedBlue += edited[i];
                editedGreen += edited[i + 1];
                editedRed += edited[i + 2];
                count++;
            }
        }
        else
        {
            for (int i = 0; i < original.Length; i += 4)
            {
                if ((i & 16383) == 0)
                    token.ThrowIfCancellationRequested();
                if (!allVisible && original[i + 3] == 0)
                    continue;
                sourceBlue += original[i];
                sourceGreen += original[i + 1];
                sourceRed += original[i + 2];
                editedBlue += edited[i];
                editedGreen += edited[i + 1];
                editedRed += edited[i + 2];
                count++;
            }
        }
        return count == 0 ? Empty : new(
            new(sourceRed / (double)count, editedRed / (double)count),
            new(sourceGreen / (double)count, editedGreen / (double)count),
            new(sourceBlue / (double)count, editedBlue / (double)count));
    }
}
