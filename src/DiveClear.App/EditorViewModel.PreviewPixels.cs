using System.Windows.Media.Imaging;

namespace DiveClear.App;

public sealed partial class EditorViewModel
{
    private byte[]? displayedCorrection;
    internal bool PreviewProtectsHighlights { get; private set; }
    private readonly Dictionary<byte[], (int Readers, bool Retired)> previewReaders = [];

    // Acquire and release on the dispatcher. Only the pixel array crosses to the scope worker.
    internal sealed class PreviewPixelLease(EditorViewModel owner, byte[] pixels) : IDisposable
    {
        private EditorViewModel? editor = owner;
        internal byte[] Pixels { get; } = pixels;

        public void Dispose()
        {
            editor?.ReleasePreviewReader(Pixels);
            editor = null;
        }
    }

    internal PreviewPixelLease? AcquirePreviewPixels(BitmapSource bitmap)
    {
        byte[]? pixels = ReferenceEquals(bitmap, correctedBitmap) ? displayedCorrection
            : ReferenceEquals(bitmap, originalBitmap) && !originalBitmapStale ? original?.Pixels : null;
        return AcquirePixels(pixels);
    }

    internal PreviewPixelLease? AcquireSourcePixels() => AcquirePixels(original?.Pixels);

    private PreviewPixelLease? AcquirePixels(byte[]? pixels)
    {
        if (pixels is null || disposed)
            return null;
        var entry = previewReaders.GetValueOrDefault(pixels);
        previewReaders[pixels] = (entry.Readers + 1, false);
        return new(this, pixels);
    }

    private void ReleasePreviewReader(byte[] pixels)
    {
        var (readers, retired) = previewReaders[pixels];
        if (readers > 1)
            previewReaders[pixels] = (readers - 1, retired);
        else
        {
            previewReaders.Remove(pixels);
            if (retired)
                FrameBufferCache.Return(pixels);
        }
    }

    private bool DeferPixelReuse(byte[] pixels)
    {
        if (!previewReaders.TryGetValue(pixels, out var entry))
            return false;
        previewReaders[pixels] = (entry.Readers, true);
        return true;
    }

    // Keep the decoder supplied even when a scope still reads the frame it would normally reuse.
    private byte[] WritableVideoBuffer(byte[] pixels)
        => DeferPixelReuse(pixels) ? FrameBufferCache.Rent(pixels.Length) : pixels;

    private void ReturnPreviewBuffer(byte[]? pixels)
    {
        if (pixels is not null && !DeferPixelReuse(pixels))
            FrameBufferCache.Return(pixels);
    }

    private static byte[] GetWorkingBuffer(ref byte[]? working, int length)
    {
        if (working?.Length != length)
        {
            if (working is not null)
                FrameBufferCache.Return(working);
            working = FrameBufferCache.Rent(length);
        }
        return working;
    }

    private void UploadCorrected(PhotoFrame frame, ref byte[]? working, bool protectHighlights)
    {
        correctedBitmap = frame.UpdateBitmap(correctedBitmap);
        // Swap rather than passing every frame through the cache, even at full-screen resolutions above its limit.
        working = displayedCorrection is { } previous && !DeferPixelReuse(previous) ? previous : null;
        displayedCorrection = frame.Pixels;
        PreviewProtectsHighlights = protectHighlights;
    }
}
