using System.IO;
using DiveClear.Core;

namespace DiveClear.App;

public sealed partial class EditorViewModel
{
    private sealed record LoadedSource(PhotoFrame Frame, VideoInfo? Video, CorrectionSettings AutoSettings, string Metadata,
        int SourceWidth, int SourceHeight, bool PreviouslyEditedBySeaClear);

    private sealed record PreloadEntry(string Path, bool FullResolution, int EdgeLimit, DateTime LastWriteUtc, long Length,
        CancellationTokenSource Cancellation, Task<LoadedSource> Task);

    private PreloadEntry? preload;
    private int preloadsUsed;

    /// <summary>Number of opens served by a preloaded next item; used by tests.</summary>
    internal int PreloadsUsed => preloadsUsed;
    internal string? PreloadingPath => preload?.Path;

    private static async Task<LoadedSource> ReadSourceAsync(string path, bool fullResolution, int edgeLimit, CancellationToken token)
    {
        VideoInfo? info = VideoService.IsVideo(path) ? await VideoService.ProbeAsync(path, token) : null;
        // A photo's preview and header details come from one decoder.
        var (frame, photoDetails) = info is null ? PhotoService.LoadPreview(path)
            : (await VideoService.ReadFrameAsync(fullResolution ? info with { FullResolutionPreview = true, PreviewEdgeLimit = edgeLimit } : info,
                0, preview: true, token), default);
        var fitted = ColorProcessor.AutoFitRgb(frame.Pixels, frame.Width, frame.Height, CorrectionSettings.Neutral, token);
        string details = info is null ? photoDetails.Description
            : $"{info.Width:N0} x {info.Height:N0} | {info.FrameRate:0.##} fps | {TimeLabel(info.DurationSeconds)} | {CaptureTime.Describe(info.CaptureTime)}";
        details += $" | {Path.GetExtension(path).TrimStart('.').ToUpperInvariant()} | {new FileInfo(path).Length / 1048576.0:0.##} MB";
        return new(frame, info, fitted, details, info?.Width ?? photoDetails.Width, info?.Height ?? photoDetails.Height,
            info?.PreviouslyEditedBySeaClear ?? photoDetails.PreviouslyEditedBySeaClear);
    }

    // Decodes the next ribbon item and its Auto RGB while the current one is reviewed.
    private void StartPreload(int index)
    {
        if (disposed || index < 0 || index >= MediaItems.Count)
            return;
        string path = MediaItems[index].Path;
        bool fullResolution = fullscreenVideoResolution;
        int edgeLimit = fullscreenEdgeLimit;
        if (preload is { } existing && string.Equals(existing.Path, path, StringComparison.OrdinalIgnoreCase)
            && existing.FullResolution == fullResolution && existing.EdgeLimit == edgeLimit)
            return;
        CancelPreload();
        FileInfo file;
        try
        {
            file = new FileInfo(path);
            if (!file.Exists)
                return;
        }
        catch (Exception ex) when (IsPhotoError(ex)) { return; }
        var cancellation = new CancellationTokenSource();
        var task = Task.Run(() => ReadSourceAsync(path, fullResolution, edgeLimit, cancellation.Token), cancellation.Token);
        // Observe failures; a faulted preload is simply ignored by the next open.
        _ = task.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        preload = new(path, fullResolution, edgeLimit, file.LastWriteTimeUtc, file.Length, cancellation, task);
    }

    // Returns the preload for this exact file and preview size, or cancels a preload for anything else.
    private Task<LoadedSource>? TakePreload(string path, bool fullResolution, int edgeLimit)
    {
        var entry = preload;
        if (entry is null)
            return null;
        preload = null;
        try
        {
            var file = new FileInfo(path);
            if (string.Equals(entry.Path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)
                && entry.FullResolution == fullResolution && entry.EdgeLimit == edgeLimit && file.Exists
                && file.LastWriteTimeUtc == entry.LastWriteUtc && file.Length == entry.Length)
            {
                Interlocked.Increment(ref preloadsUsed);
                _ = entry.Task.ContinueWith(_ => entry.Cancellation.Dispose(), TaskScheduler.Default);
                return entry.Task;
            }
        }
        catch (Exception ex) when (IsPhotoError(ex)) { }
        entry.Cancellation.Cancel();
        _ = entry.Task.ContinueWith(_ => entry.Cancellation.Dispose(), TaskScheduler.Default);
        return null;
    }

    private void CancelPreload()
    {
        var entry = Interlocked.Exchange(ref preload, null);
        if (entry is null)
            return;
        entry.Cancellation.Cancel();
        _ = entry.Task.ContinueWith(_ => entry.Cancellation.Dispose(), TaskScheduler.Default);
    }

    // Stops a preload that may be reading a file that is about to move.
    private async Task CancelPreloadAsync(string path)
    {
        var entry = preload;
        if (entry is null || !string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase))
            return;
        CancelPreload();
        try
        {
            await entry.Task;
        }
        catch (Exception) { }
    }
}
