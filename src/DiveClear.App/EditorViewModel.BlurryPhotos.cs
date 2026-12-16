using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Windows.Media.Imaging;
using DiveClear.Core;

namespace DiveClear.App;

public sealed class BlurryPhotoCandidate : INotifyPropertyChanged
{
    private bool isMarkedForDeletion;

    internal BlurryPhotoCandidate(string path, double sharpnessScore, BitmapSource thumbnail)
    {
        Path = System.IO.Path.GetFullPath(path);
        FileName = System.IO.Path.GetFileName(Path);
        Folder = System.IO.Path.GetDirectoryName(Path) ?? "";
        SharpnessScore = sharpnessScore;
        Thumbnail = thumbnail;
    }

    public string Path { get; }
    public string FileName { get; }
    public string Folder { get; }
    public double SharpnessScore { get; }
    public string SharpnessLabel => $"Sharpness {SharpnessScore:0.0}";
    public BitmapSource Thumbnail { get; }

    public bool IsMarkedForDeletion
    {
        get => isMarkedForDeletion;
        set
        {
            if (isMarkedForDeletion == value)
                return;
            isMarkedForDeletion = value;
            PropertyChanged?.Invoke(this, new(nameof(IsMarkedForDeletion)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed partial class EditorViewModel
{
    private const int BlurScanEdge = 800;
    private const int BlurTileEdge = 360;

    internal const double MaxBlurScanThreshold = 8.0;

    internal event EventHandler? FolderOpened;

    private int blurryPhotosNotificationCount;

    public bool HasBlurryPhotosNotification => blurryPhotosNotificationCount > 0;
    public string BlurryPhotosReviewLabel => HasBlurryPhotosNotification
        ? $"Review blurry photos ({blurryPhotosNotificationCount})"
        : "View Blurry photos";
    public string BlurryPhotosNotificationText => HasBlurryPhotosNotification
        ? $"{blurryPhotosNotificationCount} potentially blurry photo{(blurryPhotosNotificationCount == 1 ? "" : "s")} found. Review before selecting any for the Recycle Bin."
        : "Review potentially blurry photos. No photos are selected for the Recycle Bin automatically.";

    internal void SetBlurryPhotosNotification(int count)
    {
        blurryPhotosNotificationCount = Math.Max(0, count);
        Notify(nameof(HasBlurryPhotosNotification));
        Notify(nameof(BlurryPhotosReviewLabel));
        Notify(nameof(BlurryPhotosNotificationText));
    }

    /// <summary>
    /// Scans all photos (never videos) in the currently open folder off the UI thread and returns blurry candidates
    /// ordered blurriest-first with crisp thumbnails ready for review.
    /// </summary>
    internal async Task<IReadOnlyList<BlurryPhotoCandidate>> FindBlurryPhotosAsync(
        CancellationToken cancellationToken = default,
        double blurThreshold = PhotoBlurDetector.DefaultBlurThreshold)
    {
        var scanned = await ScanBlurryCandidatesAsync(cancellationToken, Math.Max(blurThreshold, MaxBlurScanThreshold));
        return scanned.Where(item => item.SharpnessScore < blurThreshold).ToArray();
    }

    /// <summary>
    /// Scans all photos in the open folder up to <paramref name="maxThreshold"/> so the review dialog can adjust
    /// blur sensitivity live without rescanning disk.
    /// </summary>
    internal async Task<IReadOnlyList<BlurryPhotoCandidate>> ScanBlurryCandidatesAsync(
        CancellationToken cancellationToken = default,
        double maxThreshold = MaxBlurScanThreshold)
    {
        if (disposed || folderItems.Count == 0)
            return [];

        string[] photoPaths = folderItems
            .Where(item => !item.IsVideo && !item.IsProcessed)
            .Select(item => item.Path)
            .ToArray();
        if (photoPaths.Length == 0)
            return [];

        var results = new ConcurrentBag<BlurryPhotoCandidate>();
        var options = new ParallelOptions
        {
            CancellationToken = cancellationToken,
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 2, 6)
        };

        await Parallel.ForEachAsync(photoPaths, options, (path, token) =>
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var frame = PhotoService.Load(path, preview: true, maximumEdge: BlurScanEdge);
                var analysis = PhotoBlurDetector.Analyze(frame.Pixels, frame.Width, frame.Height, maxThreshold, token);
                if (analysis.IsBlurry)
                {
                    var thumbnail = FileActivityLog.Snapshot(frame.ToBitmap(), 0, BlurTileEdge)!;
                    results.Add(new BlurryPhotoCandidate(path, analysis.SharpnessScore, thumbnail));
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (IsPhotoError(ex))
            {
                // Skip unreadable or temporarily locked photos rather than failing the whole folder scan.
            }
            return ValueTask.CompletedTask;
        });

        cancellationToken.ThrowIfCancellationRequested();
        return results
            .OrderBy(candidate => candidate.SharpnessScore)
            .ThenBy(candidate => candidate.FileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// Moves the selected photos to the Recycle Bin, records each in ActivityLog and Undo history,
    /// removes them from the folder ribbon, and advances the editor if the open photo was deleted.
    /// </summary>
    internal async Task<int> RecyclePhotosAsync(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (disposed || paths.Count == 0 || !CanOpen)
            return 0;

        var targetSet = new HashSet<string>(paths.Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
        var matchingItems = folderItems
            .Where(item => !item.IsVideo && targetSet.Contains(item.Path))
            .ToArray();
        if (matchingItems.Length == 0)
            return 0;

        string? current = sourcePath;
        if (current is not null && matchingItems.Any(item => string.Equals(item.Path, current, StringComparison.OrdinalIgnoreCase))
            && ConfirmMediaSwitch?.Invoke() == false)
            return 0;
        int firstIndex = matchingItems
            .Select(item => MediaItems.IndexOf(item))
            .Where(index => index >= 0)
            .DefaultIfEmpty(Math.Max(0, selectedMediaIndex))
            .Min();

        IsBusy = true;
        PausePlayback();
        CancelPreview();
        CancelSeek();
        thumbnailCancellation?.Cancel();

        int deleted = 0;
        bool currentDeleted = false;
        string? failure = null;
        try
        {
            await playbackTask;
            await ThumbnailsLoaded;
            foreach (var item in matchingItems)
            {
                if (disposed)
                    break;
                Status = $"Moving blurry photo {deleted + 1} of {matchingItems.Length} to the Recycle Bin: {item.FileName}...";
                await CancelPreloadAsync(item.Path);
                bool isCurrent = string.Equals(item.Path, current, StringComparison.OrdinalIgnoreCase);
                bool starred = StarStore.IsStarred(item.Path);
                BitmapSource? thumbnail = isCurrent
                    ? FileActivityLog.Snapshot(originalBitmap ?? EditedPreview, rotationDegrees)
                    : FileActivityLog.Snapshot(item.Thumbnail, 0);
                try
                {
                    string? recycledItem = await recycleFile(item.Path);
                    StarStore.Forget(item.Path);
                    ActivityLog.Record(FileActivityKind.Recycled, item.Path, thumbnail: thumbnail, recycledItem: recycledItem);
                    PushReviewUndo(new(ReviewAction.Delete, item.Path, null, null, recycledItem, starred));
                    ReleaseThumbnail(item.Path);
                    folderItems.Remove(item);
                    folderRecycledCount++;
                    currentDeleted |= isCurrent;
                    deleted++;
                }
                catch (Exception ex) when (IsPhotoError(ex))
                {
                    failure = $"Could not recycle {item.FileName}: {ex.Message}";
                }
            }
        }
        finally
        {
            IsBusy = false;
        }

        if (disposed)
            return deleted;

        if (currentDeleted)
            ClearMedia();
        RefreshMediaItems();
        if (!HasImage && MediaItems.Count > 0)
            await SelectMediaAsync(Math.Clamp(firstIndex, 0, MediaItems.Count - 1));
        EnsureThumbnailsLoading();

        string summary = deleted == 1
            ? "Moved 1 blurry photo to the Recycle Bin."
            : $"Moved {deleted} blurry photos to the Recycle Bin.";
        Status = failure is null ? summary : $"{summary} {failure}";
        return deleted;
    }
}
