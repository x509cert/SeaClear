using System.IO;
using System.Windows.Media.Imaging;
using DiveClear.Core;

namespace DiveClear.App;

public sealed partial class EditorViewModel
{
    private sealed record BackgroundExportJob(MediaItem Item, string Source, VideoInfo Video, CorrectionSettings Settings,
        int Rotation, VideoExportOptions Options, string Destination, string Resolution,
        BitmapSource? EditedThumbnail, BitmapSource? OriginalThumbnail, bool QueueForYouTube = false)
    {
        /// <summary>The corrected, rotated first frame of the exported range; null if it cannot be read.</summary>
        public Task<BitmapSource?> OpeningFrame { get; init; } = Task.FromResult<BitmapSource?>(null);
    }

    private readonly Queue<BackgroundExportJob> backgroundQueue = new();
    private BackgroundExportJob? backgroundCurrent;
    private CancellationTokenSource? backgroundCancellation;
    private Task backgroundTask = Task.CompletedTask;
    private string backgroundExportStatus = "";
    private double backgroundFraction;
    private bool backgroundFinishing;

    public int BackgroundExportCount => backgroundQueue.Count + (backgroundCurrent is null ? 0 : 1);
    public bool HasBackgroundExports => BackgroundExportCount > 0;
    public string BackgroundExportStatus
    {
        get => backgroundExportStatus;
        private set { backgroundExportStatus = value; Notify(); }
    }
    /// <summary>Completes when the background queue is empty.</summary>
    internal Task BackgroundExportsCompleted => backgroundTask;
    /// <summary>Test hook: while set and incomplete, queued jobs wait before starting.</summary>
    internal Task? BackgroundExportGate { get; set; }

    /// <summary>The running export first, then queued exports in order.</summary>
    public IReadOnlyList<BackgroundExportSummary> BackgroundExportItems
    {
        get
        {
            var items = new List<BackgroundExportSummary>();
            if (backgroundCurrent is { } current)
                items.Add(Summarize(current, backgroundFinishing ? "Exporting: finishing" : $"Exporting: {backgroundFraction:P0}", true));
            foreach (var job in backgroundQueue)
                items.Add(Summarize(job, "Queued", false));
            return items;
        }
    }

    private static BackgroundExportSummary Summarize(BackgroundExportJob job, string state, bool running)
    {
        string duration = DurationLabel(job.Video.EditedDurationSeconds);
        if (job.Video.IsTrimmed)
            duration += $" (trimmed from {DurationLabel(job.Video.DurationSeconds)})";
        return new(Path.GetFileName(job.Source), Path.GetDirectoryName(job.Source) ?? "", duration, state, running, job.OpeningFrame);
    }

    private static string DurationLabel(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Round(Math.Max(0, seconds), 1));
        return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss\.f");
    }

    private static async Task<BitmapSource?> ReadOpeningFrameAsync(VideoInfo video, CorrectionSettings settings,
        CorrectionTimeline? timeline, int rotation)
    {
        try
        {
            var frame = await VideoService.ReadThumbnailAsync(video, video.TrimStartSeconds);
            var corrected = PhotoService.Correct(frame, timeline?.Evaluate(video.TrimStartSeconds, settings) ?? settings);
            return corrected.ToBitmap(rotation);
        }
        catch (Exception ex) when (IsPhotoError(ex) || ex is OperationCanceledException)
        {
            return null;
        }
    }

    private bool IsBackgroundExportPending(string path)
    {
        string full = Path.GetFullPath(path);
        return backgroundCurrent is { } current && string.Equals(current.Source, full, StringComparison.OrdinalIgnoreCase)
            || backgroundQueue.Any(job => string.Equals(job.Source, full, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Queues the current video for export to a versioned name beside <paramref name="destination"/> and opens the next item.
    /// The original is renamed only after its export succeeds; a failed or canceled export returns it to the ribbon.
    /// </summary>
    internal async Task<bool> QueueBackgroundExportAsync(string destination, bool queueForYouTube = false)
    {
        if (!CanReview || video is null || sourcePath is null || disposed)
            return false;
        string source = sourcePath;
        int index = selectedMediaIndex;
        var next = NextReviewItem(index);
        var item = index >= 0 && index < MediaItems.Count && string.Equals(MediaItems[index].Path, source, StringComparison.OrdinalIgnoreCase)
            ? MediaItems[index] : new MediaItem(source);
        var editedThumbnail = FileActivityLog.Snapshot(EditedPreview, rotationDegrees);
        EnsureOriginalPreview();
        var options = CreateVideoExportOptions();
        var exportVideo = video;
        var exportSettings = settings;
        int exportRotation = rotationDegrees;
        var job = new BackgroundExportJob(item, source, video, settings, rotationDegrees, options,
            Path.GetFullPath(destination), ExportResolutionLabel, editedThumbnail, FileActivityLog.Snapshot(originalBitmap, rotationDegrees),
            queueForYouTube)
        {
            OpeningFrame = Task.Run(() => ReadOpeningFrameAsync(exportVideo, exportSettings, options.Corrections, exportRotation))
        };
        IsBusy = true;
        try
        {
            PausePlayback();
            CancelPreview();
            CancelSeek();
            await playbackTask;
            await StopScrubStripAsync();
        }
        finally { IsBusy = false; }
        if (disposed)
            return false;
        backgroundQueue.Enqueue(job);
        folderSavedCount++;
        selectedMediaIndex = -1;
        folderItems.RemoveAll(value => string.Equals(value.Path, source, StringComparison.OrdinalIgnoreCase));
        index = MediaItems.IndexOf(item);
        if (index >= 0)
            MediaItems.RemoveAt(index);
        ClearMedia();
        NotifyFolder();
        NotifyBackground();
        if (backgroundTask.IsCompleted)
            backgroundTask = RunBackgroundExportsAsync();
        else
            UpdateBackgroundStatus();
        string queued = $"Queued {Path.GetFileName(source)} for background export. The original will be renamed after saving.";
        if (next is not null)
            await SelectMediaAsync(MediaItems.IndexOf(next));
        Status = queued;
        return true;
    }

    private async Task RunBackgroundExportsAsync()
    {
        await Task.Yield();
        while (!disposed)
        {
            if (BackgroundExportGate is { } gate)
                await gate;
            if (disposed || !backgroundQueue.TryDequeue(out var job))
                break;
            // The opening-frame read is brief; finish it before the source can be moved.
            await job.OpeningFrame;
            backgroundCurrent = job;
            backgroundFraction = 0;
            backgroundFinishing = false;
            var cancellation = new CancellationTokenSource();
            backgroundCancellation = cancellation;
            NotifyBackground();
            UpdateBackgroundStatus();
            string name = Path.GetFileName(job.Source);
            string? temporary = null;
            try
            {
                string directory = Path.GetDirectoryName(job.Destination)!;
                Directory.CreateDirectory(directory);
                temporary = Path.Combine(directory, $"{ExportFileNames.TemporaryVideoPrefix}{Guid.NewGuid():N}.mp4");
                var progress = new Progress<VideoExportProgress>(value =>
                {
                    if (disposed || !ReferenceEquals(backgroundCurrent, job) || cancellation.IsCancellationRequested)
                        return;
                    backgroundFinishing = value.Phase != VideoExportPhase.Rendering;
                    if (!backgroundFinishing)
                        backgroundFraction = value.Fraction ?? 0;
                    UpdateBackgroundStatus();
                });
                string render = temporary;
                await Task.Run(() => VideoService.ExportAsync(job.Video, render, job.Settings, token: cancellation.Token,
                    rotationDegrees: job.Rotation, options: job.Options, statusProgress: progress));
                cancellation.Token.ThrowIfCancellationRequested();
                string saved = ExportFileNames.Publish(temporary, job.Destination, job.Resolution);
                TrackPublishedFile(saved);
                ActivityLog.Record(FileActivityKind.SavedEdit, saved, job.Source, job.EditedThumbnail);
                string ytNote = "";
                if (job.QueueForYouTube && !disposed)
                {
                    try
                    {
                        YouTubeQueue.EnqueueWithDefaults(saved);
                        ytNote = " Added to YouTube queue. Review its details there before uploading.";
                    }
                    catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
                        or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException or InvalidDataException)
                    {
                        ytNote = $" Could not queue for YouTube: {ex.Message}";
                    }
                }
                string moved;
                try
                {
                    await HoldThumbnailAsync(job.Source);
                    await CancelPreloadAsync(job.Source);
                    moved = ExportFileNames.RenameSource(job.Source, job.Video, approved: false);
                }
                catch (Exception ex) when (IsPhotoError(ex))
                {
                    RestoreBackgroundItem(job);
                    ReportBackground($"Saved {Path.GetFileName(saved)} in the background, but {name} could not be renamed: {ex.Message}");
                    continue;
                }
                finally { ReleaseThumbnail(job.Source); }
                bool starred = StarStore.Transfer(job.Source, saved);
                TrackPublishedFile(moved);
                ActivityLog.Record(FileActivityKind.ArchivedOriginal, moved, job.Source, job.OriginalThumbnail);
                PushReviewUndo(new(ReviewAction.KeepCorrected, job.Source, moved, saved, null, starred));
                BackgroundExportStatus = $"Background: {SavedFileStatus(saved)} Original renamed to {Path.GetFileName(moved)}.{ytNote}";
            }
            catch (Exception ex) when (cancellation.IsCancellationRequested && (ex is OperationCanceledException || IsPhotoError(ex)))
            {
                RestoreBackgroundItem(job);
                ReportBackground($"Background export of {name} canceled. Original kept and returned to the file ribbon.");
            }
            catch (Exception ex) when (IsPhotoError(ex))
            {
                RestoreBackgroundItem(job);
                ReportBackground($"Background export of {name} failed: {ex.Message} Original kept and returned to the file ribbon.");
            }
            finally
            {
                if (temporary is not null && File.Exists(temporary))
                {
                    try { File.Delete(temporary); }
                    catch (Exception ex) when (IsPhotoError(ex)) { }
                }
                backgroundCurrent = null;
                backgroundCancellation = null;
                cancellation.Dispose();
                NotifyBackground();
            }
        }
    }

    public void CancelBackgroundExports()
    {
        var queued = backgroundQueue.ToArray();
        backgroundQueue.Clear();
        foreach (var job in queued)
            RestoreBackgroundItem(job);
        backgroundCancellation?.Cancel();
        NotifyBackground();
        if (backgroundCurrent is not null)
            ReportBackground("Canceling background exports. Originals stay in place and return to the file ribbon.");
        else if (queued.Length > 0)
            ReportBackground("Background exports canceled. Originals kept and returned to the file ribbon.");
    }

    private void RestoreBackgroundItem(BackgroundExportJob job)
    {
        if (disposed)
            return;
        folderSavedCount = Math.Max(0, folderSavedCount - 1);
        // A restored item is reopened only when nothing else is being edited.
        if (InsertFolderItem(job.Item) is { } item && !HasImage && CanOpen)
        {
            int index = MediaItems.IndexOf(item);
            if (index >= 0)
                _ = SelectMediaAsync(index);
        }
        NotifyFolderComplete();
    }

    private void ReportBackground(string message)
    {
        BackgroundExportStatus = message;
        Status = message;
    }

    private void UpdateBackgroundStatus()
    {
        if (backgroundCurrent is not { } job)
            return;
        int waiting = backgroundQueue.Count;
        string progress = backgroundFinishing ? "finishing" : $"{backgroundFraction:P0}";
        BackgroundExportStatus = $"Background export: {Path.GetFileName(job.Source)} {progress}"
            + (waiting > 0 ? $" | {waiting} queued" : "");
    }

    private void NotifyBackground()
    {
        Notify(nameof(BackgroundExportCount)); Notify(nameof(HasBackgroundExports)); Notify(nameof(BackgroundExportItems));
        NotifyFolderComplete();
    }
}

/// <summary>One unfinished background video export, for display.</summary>
public sealed record BackgroundExportSummary(string FileName, string Folder, string Duration, string State, bool IsRunning,
    Task<BitmapSource?> OpeningFrame);
