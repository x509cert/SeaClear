using Android.Graphics;
using DiveClear.Core;

namespace SeaClear.Pocket;

public sealed partial class MainActivity
{
    private readonly int[] scopeBins = new int[3 * RgbParade.Columns * 256];
    private readonly byte[] scopeRaster = new byte[ParadeRaster.Width * ParadeRaster.Height * 4];
    private PhotoFrameData? pendingScope, lastScopeFrame;
    private Bitmap? scopeBitmap;
    private bool scopeRunning;
    private long scopeGeneration;

    // Frames supplied here are immutable through completion. Keep only the newest pending sample.
    private async void QueueScope(PhotoFrameData displayed)
    {
        if (!RenderScope || reviewLife is null)
            return;
        lastScopeFrame = pendingScope = displayed;
        if (scopeRunning)
            return;
        scopeRunning = true;
        try
        {
            while (pendingScope is { } next && RenderScope && reviewLife is not null)
            {
                long generation = scopeGeneration;
                var token = reviewLife.Token;
                pendingScope = null;
                try
                {
                    await Task.Run(() =>
                    {
                        var parade = RgbParade.CalculateInto(next.Pixels, next.Width, next.Height, scopeBins, token: token);
                        ParadeRaster.Draw(parade, scopeRaster);
                    }, token);
                    if (generation != scopeGeneration || token.IsCancellationRequested || !RenderScope)
                        continue;
                    var raster = new PhotoFrameData(scopeRaster, ParadeRaster.Width, ParadeRaster.Height);
                    if (scopeBitmap is null)
                        scopeBitmap = PhotoCodec.BitmapFrom(raster);
                    else
                        PhotoCodec.WriteBitmap(scopeBitmap, raster);
                    paradeImage!.SetImageBitmap(scopeBitmap);
                    paradeImage.Invalidate();
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (reviewLife is not null)
                reviewStatus.Text = $"Parade unavailable: {ex.Message}";
        }
        finally { scopeRunning = false; }
    }

    private void RefreshScope()
    {
        if (reviewed?.IsVideo == true && RequestClipScope())
            return;
        if (lastScopeFrame is { } frame)
            QueueScope(frame);
        else
            LookChanged();
    }

    private void ReleaseParade()
    {
        InvalidateScope();
        scopeBitmap?.Dispose();
        scopeBitmap = null;
    }

    private void InvalidateScope()
    {
        scopeGeneration++;
        pendingScope = null;
        paradeImage?.SetImageDrawable(null);
    }
}
