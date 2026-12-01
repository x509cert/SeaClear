using System.IO;
using DiveClear.Core;

namespace DiveClear.App;

public sealed partial class EditorViewModel
{
    private sealed record ReviewUndoEntry(ReviewAction Action, string Source, string? MovedPath, string? SavedPath, string? RecycledItem,
        bool Starred = false);

    private const int MaximumUndoEntries = 50;
    private readonly List<ReviewUndoEntry> reviewUndo = [];
    private CorrectionSettings? copiedCorrection;
    private bool carryCorrectionForward;
    private bool hasLoadedMedia;

    public bool HasCopiedCorrection => copiedCorrection is not null;
    public bool CanPasteCorrection => CanEdit && copiedCorrection is not null;
    internal CorrectionSettings CurrentCorrection => settings;

    /// <summary>
    /// When on, each newly opened asset starts with the correction shown for the previous asset instead of Auto RGB.
    /// Like the RGB links, it is a workflow preference that carries between media and survives Reset.
    /// </summary>
    public bool CarryCorrectionForward
    {
        get => carryCorrectionForward;
        set
        {
            if (carryCorrectionForward == value)
                return;
            carryCorrectionForward = value;
            Notify();
            if (!disposed)
                Status = value ? "Next items open with this correction instead of Auto RGB."
                    : "Next items open neutral with Auto RGB.";
        }
    }

    public void CopyCorrection()
    {
        if (!CanEdit || disposed)
            return;
        copiedCorrection = settings;
        Notify(nameof(HasCopiedCorrection)); Notify(nameof(CanPasteCorrection));
        Status = "Copied this correction. Open another item and use Paste (Ctrl+Shift+V) to apply it.";
    }

    public void PasteCorrection()
    {
        if (!CanPasteCorrection || disposed)
            return;
        PausePlayback();
        ClearCorrectionKeyframes();
        settings = copiedCorrection!;
        Notify(string.Empty);
        QueuePreview();
        Status = "Pasted the copied correction. Rotation and trims unchanged; keyframes cleared. Ctrl+Z restores the loaded correction.";
    }

    public bool CanUndoReview => CanOpen && reviewUndo.Count > 0 && !disposed;
    public string UndoReviewToolTip => reviewUndo.Count == 0
        ? "Undo the last Delete, Save edited, or Keep original (Ctrl+Shift+Z). Nothing to undo yet."
        : $"Undo: {DescribeUndo(reviewUndo[^1])} (Ctrl+Shift+Z). Reopens the item.";
    internal int UndoCount => reviewUndo.Count;

    private static string DescribeUndo(ReviewUndoEntry entry) => entry.Action switch
    {
        ReviewAction.Delete => $"restore {Path.GetFileName(entry.Source)} from the Recycle Bin",
        ReviewAction.KeepAsIs => $"move {Path.GetFileName(entry.Source)} back from Unchanged",
        _ => $"move {Path.GetFileName(entry.Source)} back from Original and recycle its saved edit"
    };

    private void PushReviewUndo(ReviewUndoEntry entry)
    {
        reviewUndo.Add(entry);
        if (reviewUndo.Count > MaximumUndoEntries)
            reviewUndo.RemoveAt(0);
        NotifyUndo();
    }

    private void NotifyUndo()
    {
        Notify(nameof(CanUndoReview)); Notify(nameof(UndoReviewToolTip));
    }

    public async Task UndoReviewAsync()
    {
        if (!CanUndoReview)
            return;
        var entry = reviewUndo[^1];
        if (entry.Action == ReviewAction.Delete && entry.RecycledItem is null)
        {
            reviewUndo.RemoveAt(reviewUndo.Count - 1);
            NotifyUndo();
            Status = $"Cannot undo: the Recycle Bin item for {Path.GetFileName(entry.Source)} is unknown. Restore it from the Recycle Bin.";
            return;
        }
        IsBusy = true;
        Status = $"Undo: {DescribeUndo(entry)}...";
        string restored;
        try
        {
            PausePlayback();
            CancelPreview();
            CancelSeek();
            await playbackTask;
            if (File.Exists(entry.Source))
                throw new IOException($"{Path.GetFileName(entry.Source)} already exists in its original folder.");
            if (entry.Action == ReviewAction.Delete)
            {
                restored = await RecycleBinService.RestoreAsync(entry.Source, entry.RecycledItem!);
                ActivityLog.MarkRestored(entry.RecycledItem!, restored);
            }
            else
            {
                if (entry.MovedPath is not null)
                    await YouTubeQueue.CancelByPathAsync(entry.MovedPath);
                if (entry.SavedPath is not null)
                    await YouTubeQueue.CancelByPathAsync(entry.SavedPath);
                File.Move(entry.MovedPath!, entry.Source, overwrite: false);
                restored = entry.Source;
                if (entry.SavedPath is not null && File.Exists(entry.SavedPath))
                {
                    try
                    {
                        string? recycledItem = await recycleFile(entry.SavedPath);
                        ActivityLog.Record(FileActivityKind.Recycled, entry.SavedPath, entry.Source, recycledItem: recycledItem);
                    }
                    catch (Exception ex) when (IsPhotoError(ex))
                    {
                        Status = $"Restored {Path.GetFileName(entry.Source)}, but its saved edit could not be recycled: {ex.Message}";
                    }
                }
            }
            reviewUndo.RemoveAt(reviewUndo.Count - 1);
            if (entry.Action == ReviewAction.Delete)
                folderRecycledCount = Math.Max(0, folderRecycledCount - 1);
            else if (entry.Action == ReviewAction.KeepAsIs)
                folderKeptCount = Math.Max(0, folderKeptCount - 1);
            else
                folderSavedCount = Math.Max(0, folderSavedCount - 1);
            if (entry.Starred)
            {
                StarStore.Forget(entry.MovedPath);
                StarStore.Forget(entry.SavedPath);
                try { StarStore.SetStarred(restored, true); }
                catch (Exception ex) when (IsPhotoError(ex)) { }
            }
        }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            Status = $"Could not undo: {ex.Message}";
            return;
        }
        finally
        {
            IsBusy = false;
            NotifyUndo();
        }
        ActivityLog.Refresh();
        if (disposed)
            return;
        string result = $"Undone: {Path.GetFileName(restored)} is back in {Path.GetDirectoryName(restored)}.";
        if (InsertFolderItem(new MediaItem(restored)) is { } item)
        {
            int index = MediaItems.IndexOf(item);
            if (index >= 0)
            {
                await SelectMediaAsync(index);
                ReloadMissingThumbnails();
                Status = result;
                return;
            }
        }
        if (await LoadMediaAsync(restored))
        {
            selectedMediaIndex = -1;
            NotifyFolder();
        }
        Status = result;
    }

    // Returns a file to the open folder's ribbon in folder order; null when it belongs to another folder.
    private MediaItem? InsertFolderItem(MediaItem item)
    {
        if (folderPath is null || !File.Exists(item.Path)
            || !string.Equals(Path.GetDirectoryName(item.Path), folderPath, StringComparison.OrdinalIgnoreCase))
            return null;
        var existing = folderItems.Find(value => string.Equals(value.Path, item.Path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            return existing;
        int insert = folderItems.FindIndex(value => MediaItem.Compare(value, item) > 0);
        folderItems.Insert(insert < 0 ? folderItems.Count : insert, item);
        RefreshMediaItems();
        return item;
    }

    private void ReloadMissingThumbnails()
    {
        if (disposed)
            return;
        thumbnailCancellation?.Cancel();
        ThumbnailsLoaded = LoadThumbnailsAsync(MediaItems.Where(value => value.Thumbnail is null).ToArray());
    }
}
