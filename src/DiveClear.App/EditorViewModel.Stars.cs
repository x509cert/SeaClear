using System.IO;
using System.Windows.Threading;

namespace DiveClear.App;

public sealed partial class EditorViewModel
{
    private Dispatcher? starDispatcher;

    public bool IsStarred => sourcePath is not null && StarStore.IsStarred(sourcePath);
    public bool CanStar => HasImage && sourcePath is not null && !disposed;
    public string StarToolTip => IsStarred
        ? "Starred. Click or press S to remove the star."
        : "Star this item (S) to find it later with Starred, across this folder and its subfolders.";

    private void SubscribeToStars()
    {
        starDispatcher = Dispatcher.CurrentDispatcher;
        StarStore.Changed += OnStarsChanged;
    }

    private void UnsubscribeFromStars() => StarStore.Changed -= OnStarsChanged;

    public void ToggleStar()
    {
        if (!CanStar)
            return;
        bool starred = !IsStarred;
        try
        {
            StarStore.SetStarred(sourcePath!, starred);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Could not {(starred ? "star" : "unstar")} {FileName}: {ex.Message}";
            return;
        }
        Status = starred ? $"Starred {FileName}. Open Starred to see starred items in this folder and its subfolders."
            : $"Removed the star from {FileName}.";
    }

    private void OnStarsChanged(object? sender, EventArgs e)
    {
        if (starDispatcher is null || starDispatcher.CheckAccess())
            RefreshStars();
        else
            starDispatcher.BeginInvoke(RefreshStars);
    }

    private void RefreshStars()
    {
        if (disposed)
            return;
        foreach (var item in folderItems)
            item.RefreshStar();
        Notify(nameof(IsStarred)); Notify(nameof(StarToolTip));
    }

    /// <summary>Opens a starred file, switching the review folder when it lives elsewhere.</summary>
    public async Task<bool> OpenStarredAsync(string path)
    {
        if (!CanOpen || disposed || !File.Exists(path))
            return false;
        path = Path.GetFullPath(path);
        string folder = Path.GetDirectoryName(path)!;
        bool isVideo = VideoService.IsVideo(path);
        bool previousPhotos = showPhotos, previousVideos = showVideos, previousProcessed = showProcessed;
        UpdateMediaFilters(showPhotos || !isVideo, showVideos || isVideo, showProcessed || ExportFileNames.IsProcessed(path));
        int index = IndexOfMedia(path);
        if (index < 0 || !string.Equals(folder, folderPath, StringComparison.OrdinalIgnoreCase))
        {
            await OpenFolderAsync(folder, path);
            index = IndexOfMedia(path);
        }
        else
            await SelectMediaAsync(index);
        bool opened = index >= 0 && index == selectedMediaIndex;
        if (!opened)
            UpdateMediaFilters(previousPhotos, previousVideos, previousProcessed);
        return opened;
    }

    private int IndexOfMedia(string path)
    {
        for (int index = 0; index < MediaItems.Count; index++)
        {
            if (string.Equals(MediaItems[index].Path, path, StringComparison.OrdinalIgnoreCase))
                return index;
        }
        return -1;
    }
}
