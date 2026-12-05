using System.Runtime.InteropServices;
using Android.Content;
using Android.Graphics;
using DiveClear.Core;
using Uri = Android.Net.Uri;

namespace SeaClear.Pocket;

internal sealed record PhotoFrameData(byte[] Pixels, int Width, int Height, string? MimeType = null);

internal static class PhotoCodec
{
    private sealed class Header(int edge, bool editable) : Java.Lang.Object, ImageDecoder.IOnHeaderDecodedListener
    {
        public bool TooLarge { get; private set; }
        public string? MimeType { get; private set; }

        public void OnHeaderDecoded(ImageDecoder decoder, ImageDecoder.ImageInfo info, ImageDecoder.Source source)
        {
            var size = info.Size!;
            MimeType = info.MimeType;
            decoder.Allocator = ImageDecoderAllocator.Software;
            decoder.SetTargetColorSpace(ColorSpace.Get(ColorSpace.Named.Srgb!)!);
            int longest = Math.Max(size.Width, size.Height);
            if (edge > 0 && longest > edge)
                decoder.SetTargetSize(Math.Max(1, (int)((long)size.Width * edge / longest)),
                    Math.Max(1, (int)((long)size.Height * edge / longest)));
            else
                decoder.UnpremultipliedRequired = true;
            if (editable)
            {
                decoder.MutableRequired = true;
                long budget = Math.Min(256L << 20, Java.Lang.Runtime.GetRuntime()!.MaxMemory() / 2);
                if ((long)size.Width * size.Height * 4 > budget)
                {
                    TooLarge = true;
                    decoder.UnpremultipliedRequired = false;
                    decoder.SetTargetSize(1, 1);
                }
            }
        }
    }

    public static PhotoFrameData Read(Context context, Uri uri, int maxEdge)
    {
        using var source = ImageDecoder.CreateSource(context.ContentResolver!, uri);
        using var header = new Header(maxEdge, false);
        using var bitmap = ImageDecoder.DecodeBitmap(source, header);
        return FromBitmap(bitmap) with { MimeType = header.MimeType };
    }

    public static PhotoFrameData FromBitmap(Bitmap bitmap)
    {
        int w = bitmap.Width, h = bitmap.Height;
        byte[] pixels = GC.AllocateUninitializedArray<byte>(checked(w * h * 4));
        int[] stripe = new int[w * Math.Min(64, h)];
        for (int y = 0; y < h; y += 64)
        {
            int rows = Math.Min(64, h - y);
            bitmap.GetPixels(stripe, 0, w, 0, y, w, rows);
            MemoryMarshal.AsBytes(stripe.AsSpan(0, rows * w)).CopyTo(pixels.AsSpan(y * w * 4));
        }
        return new(pixels, w, h);
    }

    public static Bitmap BitmapFrom(PhotoFrameData frame)
    {
        var bitmap = Bitmap.CreateBitmap(frame.Width, frame.Height, Bitmap.Config.Argb8888!)!;
        WriteBitmap(bitmap, frame);
        return bitmap;
    }

    internal static void WriteBitmap(Bitmap bitmap, PhotoFrameData frame)
    {
        int w = frame.Width, h = frame.Height;
        int[] stripe = new int[w * Math.Min(64, h)];
        for (int y = 0; y < h; y += 64)
        {
            int rows = Math.Min(64, h - y);
            MemoryMarshal.Cast<byte, int>(frame.Pixels.AsSpan(y * w * 4, rows * w * 4)).CopyTo(stripe);
            bitmap.SetPixels(stripe, 0, w, 0, y, w, rows);
        }
    }

    internal static void Export(Context context, Uri uri, string temporary, bool png, CorrectionSettings settings,
        IProgress<double> progress, CancellationToken token)
    {
        using var source = ImageDecoder.CreateSource(context.ContentResolver!, uri);
        using var header = new Header(0, true);
        using var image = ImageDecoder.DecodeBitmap(source, header);
        if (header.MimeType != (png ? "image/png" : "image/jpeg"))
            throw new NotSupportedException("Only JPEG and PNG photos can be saved, in their original format.");
        if (header.TooLarge)
            throw new NotSupportedException("This photo is too large to save at full resolution on this phone.");
        int w = image.Width, h = image.Height;
        int[] stripe = new int[checked(w * Math.Min(64, h))];
        byte[] input = new byte[stripe.Length * 4], output = new byte[input.Length];
        for (int y = 0; y < h; y += 64)
        {
            token.ThrowIfCancellationRequested();
            int rows = Math.Min(64, h - y);
            if (input.Length != rows * w * 4)
            {
                input = new byte[rows * w * 4];
                output = new byte[input.Length];
            }
            image.GetPixels(stripe, 0, w, 0, y, w, rows);
            MemoryMarshal.AsBytes(stripe.AsSpan(0, rows * w)).CopyTo(input);
            ColorProcessor.ProcessInto(input, output, w, rows, settings, token);
            MemoryMarshal.Cast<byte, int>(output).CopyTo(stripe);
            image.SetPixels(stripe, 0, w, 0, y, w, rows);
            progress.Report((double)(y + rows) / h);
        }
        using (var file = File.Create(temporary))
            if (!image.Compress(png ? Bitmap.CompressFormat.Png! : Bitmap.CompressFormat.Jpeg!, 95, file))
                throw new IOException("Android could not encode this photo.");
        token.ThrowIfCancellationRequested();
        using var bounds = new BitmapFactory.Options { InJustDecodeBounds = true };
        BitmapFactory.DecodeFile(temporary, bounds)?.Dispose();
        if (bounds.OutWidth != w || bounds.OutHeight != h)
            throw new IOException("The encoded photo could not be verified.");
    }
}
