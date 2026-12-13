using System.Diagnostics;

namespace DiveClear.App;

public sealed partial class EditorViewModel
{
    private ScrubStrip? scrubStrip;
    private CancellationTokenSource? scrubStripCancellation;
    private Task scrubStripTask = Task.CompletedTask;
    // The exact-frame read of the running seek, canceled when the position moves on because its frame would be discarded.
    private CancellationTokenSource? exactSeekRead;
    private double exactSeekPosition;

    /// <summary>Test hook: whether loaded videos decode a scrub strip.</summary>
    internal static bool UseScrubStrips { get; set; } = true;
    internal ScrubStrip? ScrubStrip => scrubStrip;
    /// <summary>Completes when the current strip has finished decoding, failed, or been canceled.</summary>
    internal Task ScrubStripTask => scrubStripTask;
    internal bool IsApproximateFrame => approximateFrame;

    // Replaces any strip of the previous media with one for the loaded video.
    private void StartScrubStrip()
    {
        CancelScrubStrip();
        if (video is null || disposed || !UseScrubStrips)
            return;
        var strip = new ScrubStrip(video);
        var cancellation = new CancellationTokenSource();
        scrubStrip = strip;
        scrubStripCancellation = cancellation;
        scrubStripTask = BuildScrubStripAsync(video, strip, cancellation);
    }

    private async Task BuildScrubStripAsync(VideoInfo source, ScrubStrip strip, CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Run(() => VideoService.BuildScrubStripAsync(source, strip, cancellation.Token), cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            // Scrubbing falls back to keyframes beyond the decoded part; nothing the user asked for has failed.
            Trace.TraceWarning($"Scrub frames stopped after {strip.Count} of {strip.Capacity}: {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(scrubStripCancellation, cancellation))
                scrubStripCancellation = null;
            cancellation.Dispose();
        }
    }

    private void CancelScrubStrip()
    {
        scrubStripCancellation?.Cancel();
        scrubStripCancellation = null;
        scrubStrip = null;
    }

    // Returns once the strip's decoder has exited and released the source file.
    private Task StopScrubStripAsync()
    {
        CancelScrubStrip();
        return scrubStripTask;
    }

    private ScrubStrip? ScrubStripFor(VideoInfo source)
        => scrubStrip is { } strip && string.Equals(strip.Path, source.Path, StringComparison.OrdinalIgnoreCase) ? strip : null;
}
