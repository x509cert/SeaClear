using System.IO;
using DiveClear.Core;

namespace DiveClear.App;

public sealed partial class EditorViewModel
{
    /// <summary>Neighboring photos captured at most this far apart belong to the same burst.</summary>
    internal static readonly TimeSpan BurstGap = TimeSpan.FromSeconds(5);

    /// <summary>The ribbon items in the selected photo's burst, in ribbon order; empty when it is not in a burst.</summary>
    public IReadOnlyList<MediaItem> CurrentBurst
    {
        get
        {
            if (selectedMediaIndex < 0 || selectedMediaIndex >= MediaItems.Count || !MediaItems[selectedMediaIndex].IsBurst)
                return [];
            int group = MediaItems[selectedMediaIndex].BurstGroup;
            return MediaItems.Where(item => item.BurstGroup == group).ToArray();
        }
    }
    public bool HasCurrentBurst => CurrentBurst.Count > 1;
    public bool CanViewBurst => HasCurrentBurst && CanOpen;
    public string ViewBurstLabel => HasCurrentBurst ? $"View burst ({CurrentBurst.Count})" : "View burst";

    // Groups consecutive ribbon photos whose capture times are within BurstGap; videos and unknown dates break a burst.
    private void UpdateBursts()
    {
        int group = 0;
        int start = 0;
        for (int index = 1; index <= MediaItems.Count; index++)
        {
            if (index < MediaItems.Count && IsBurstNeighbor(MediaItems[index - 1], MediaItems[index]))
                continue;
            int count = index - start;
            for (int member = start; member < index; member++)
                MediaItems[member].SetBurst(group, member - start + 1, count);
            if (count > 1)
                group++;
            start = index;
        }
        Notify(nameof(CurrentBurst)); Notify(nameof(HasCurrentBurst)); Notify(nameof(CanViewBurst)); Notify(nameof(ViewBurstLabel));
    }

    internal static bool IsBurstNeighbor(MediaItem previous, MediaItem next)
        => !previous.IsVideo && !next.IsVideo && previous.CaptureTime is { } first && next.CaptureTime is { } second
            && first.IsUtc == second.IsUtc && (second.Value - first.Value).Duration() <= BurstGap;

    /// <summary>
    /// Saves every photo in the current burst with the current correction into Corrected and moves each original to Original.
    /// Each item can be undone separately; a failure or cancellation leaves the remaining originals in place.
    /// </summary>
    public async Task<int> SaveBurstAsync()
    {
        var items = CurrentBurst;
        if (!CanReview || items.Count < 2 || disposed)
            return 0;
        var snapshot = settings;
        int rotation = rotationDegrees;
        string? current = sourcePath;
        int firstIndex = MediaItems.IndexOf(items[0]);
        var editedThumbnail = FileActivityLog.Snapshot(EditedPreview, rotation);
        var cancellation = new CancellationTokenSource();
        exportCancellation = cancellation;
        IsBusy = true;
        IsExporting = true;
        ExportDetails = "";
        StartExportTracking(false);
        PausePlayback();
        CancelPreview();
        CancelSeek();
        thumbnailCancellation?.Cancel();
        int saved = 0;
        bool currentSaved = false;
        string? failure = null;
        try
        {
            await playbackTask;
            await ThumbnailsLoaded;
            foreach (var item in items)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                Status = $"Saving burst photo {saved + 1} of {items.Count}: {item.FileName}...";
                await CancelPreloadAsync(item.Path);
                bool isCurrent = string.Equals(item.Path, current, StringComparison.OrdinalIgnoreCase);
                string folder = Path.GetDirectoryName(item.Path)!;
                string directory = Path.Combine(folder, "Corrected");
                Directory.CreateDirectory(directory);
                string extension = Path.GetExtension(item.Path).ToLowerInvariant() is ".jpg" or ".jpeg" ? ".jpg" : ".png";
                string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + extension);
                string savedPath;
                try
                {
                    await Task.Run(() => PhotoService.Export(item.Path, temporary, snapshot, cancellation.Token, isCurrent ? rotation : 0));
                    cancellation.Token.ThrowIfCancellationRequested();
                    savedPath = MoveToDirectory(temporary, directory, Path.GetFileNameWithoutExtension(item.Path) + extension);
                }
                finally
                {
                    if (File.Exists(temporary))
                        File.Delete(temporary);
                }
                ActivityLog.Record(FileActivityKind.SavedEdit, savedPath, item.Path,
                    isCurrent ? editedThumbnail : FileActivityLog.Snapshot(item.Thumbnail, 0));
                string moved = MoveToDirectory(item.Path, Path.Combine(folder, "Original"), item.FileName);
                bool starred = StarStore.Transfer(item.Path, savedPath);
                ActivityLog.Record(FileActivityKind.ArchivedOriginal, moved, item.Path, FileActivityLog.Snapshot(item.Thumbnail, 0));
                PushReviewUndo(new(ReviewAction.KeepCorrected, item.Path, moved, savedPath, null, starred));
                folderItems.Remove(item);
                folderSavedCount++;
                currentSaved |= isCurrent;
                saved++;
            }
        }
        catch (Exception ex) when (cancellation.IsCancellationRequested && (ex is OperationCanceledException || IsPhotoError(ex)))
        {
            failure = "Burst save canceled; remaining originals kept.";
        }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            failure = $"Burst save stopped; remaining originals kept: {ex.Message}";
        }
        finally
        {
            StopExportTracking();
            exportCancellation = null;
            cancellation.Dispose();
            IsExporting = false;
            IsBusy = false;
        }
        if (disposed)
            return saved;
        if (currentSaved)
            ClearMedia();
        RefreshMediaItems();
        string result = $"Saved {saved} of {items.Count} burst photos to Corrected with the same correction; originals moved to Original.";
        if (failure is not null)
            result += " " + failure;
        if (!HasImage && MediaItems.Count > 0)
            await SelectMediaAsync(Math.Clamp(firstIndex, 0, MediaItems.Count - 1));
        else if (HasImage && !currentSaved)
            QueuePreview();
        ReloadMissingThumbnails();
        Status = result;
        return saved;
    }
}
