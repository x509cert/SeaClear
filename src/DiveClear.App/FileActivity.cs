using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiveClear.App;

public enum FileActivityKind { SavedEdit, ArchivedOriginal, KeptUnchanged, Recycled, SavedStill }

public enum FileActivityState { Available, Recycled, Missing }

// One file write made during this session. Nothing is persisted.
public sealed class FileActivity : INotifyPropertyChanged
{
    private static readonly Brush[] Accents =
    [
        Frozen(Color.FromRgb(0x4D, 0xDC, 0xC3)),
        Frozen(Color.FromRgb(0x7F, 0xB2, 0xFF)),
        Frozen(Color.FromRgb(0xF6, 0xC7, 0x61)),
        Frozen(Color.FromRgb(0xFF, 0x6A, 0x75)),
        Frozen(Color.FromRgb(0x4D, 0xDC, 0xC3))
    ];
    private FileActivityState state;
    private string? youTubeUrl;

    internal FileActivity(FileActivityKind kind, string path, string? sourcePath, BitmapSource? thumbnail, DateTime time)
    {
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        Kind = kind;
        Path = System.IO.Path.GetFullPath(path);
        SourcePath = sourcePath is null ? null : System.IO.Path.GetFullPath(sourcePath);
        Thumbnail = thumbnail;
        Time = time;
        state = kind == FileActivityKind.Recycled ? FileActivityState.Recycled
            : File.Exists(Path) ? FileActivityState.Available : FileActivityState.Missing;
    }

    public FileActivityKind Kind { get; }
    public string Path { get; private set; }
    internal string? RecycledItem { get; private set; }
    public string? SourcePath { get; }
    public BitmapSource? Thumbnail { get; }
    public DateTime Time { get; }
    public string FileName => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public bool IsVideo => VideoService.IsVideo(Path);
    public string MediaLabel => IsVideo ? "VIDEO" : "PHOTO";
    public string TimeLabel => Time.ToString("HH:mm:ss", CultureInfo.CurrentCulture);
    public Brush Accent => Accents[(int)Kind];

    public string Title => Kind switch
    {
        FileActivityKind.SavedEdit => "SAVED EDIT",
        FileActivityKind.SavedStill => "SAVED STILL",
        FileActivityKind.ArchivedOriginal => "ORIGINAL RENAMED",
        FileActivityKind.KeptUnchanged => "APPROVED",
        _ => "RECYCLED"
    };

    public string Detail => Kind switch
    {
        FileActivityKind.SavedEdit => SourcePath is null ? "Corrected copy written" : $"Corrected copy of {System.IO.Path.GetFileName(SourcePath)}",
        FileActivityKind.SavedStill => $"Frame from {System.IO.Path.GetFileName(SourcePath)}",
        FileActivityKind.ArchivedOriginal => "Unchanged source renamed .original",
        FileActivityKind.KeptUnchanged => "Kept unchanged as .approved",
        _ => "Moved to the Recycle Bin"
    };

    public FileActivityState State
    {
        get => state;
        private set
        {
            if (state == value)
                return;
            state = value;
            PropertyChanged?.Invoke(this, new(nameof(State)));
            PropertyChanged?.Invoke(this, new(nameof(IsAvailable)));
            PropertyChanged?.Invoke(this, new(nameof(CanView)));
            PropertyChanged?.Invoke(this, new(nameof(CanReload)));
            PropertyChanged?.Invoke(this, new(nameof(CanPostToYouTube)));
            PropertyChanged?.Invoke(this, new(nameof(ReloadLabel)));
            PropertyChanged?.Invoke(this, new(nameof(LocationLabel)));
            PropertyChanged?.Invoke(this, new(nameof(StateLabel)));
        }
    }

    public bool IsAvailable => state == FileActivityState.Available;
    public bool CanReload => IsAvailable || state == FileActivityState.Recycled && RecycledItem is not null;
    public bool CanView => CanReload;
    public bool CanPostToYouTube => IsVideo && IsAvailable
        && Kind is FileActivityKind.SavedEdit or FileActivityKind.KeptUnchanged;
    public string? YouTubeUrl => youTubeUrl;
    public bool IsUploadedToYouTube => !string.IsNullOrWhiteSpace(youTubeUrl);
    public string YouTubeActionLabel => IsUploadedToYouTube ? "YouTube ✓" : "YouTube queue";
    public string YouTubeToolTip => IsUploadedToYouTube
        ? $"Uploaded to YouTube ({youTubeUrl}). Click to open the YouTube queue."
        : "Open this video in the YouTube queue to review details before uploading";
    public string ReloadLabel => state == FileActivityState.Recycled ? "Restore to edit" : "Reload to edit";
    public string LocationLabel => state == FileActivityState.Recycled ? "Open Recycle Bin" : "Show in File Explorer";

    public string StateLabel => state switch
    {
        FileActivityState.Available => IsUploadedToYouTube ? "On disk · YouTube ✓" : "On disk",
        FileActivityState.Recycled => "In Recycle Bin",
        _ => "Moved or missing"
    };

    internal void MarkUploadedToYouTube(string watchUrl)
    {
        if (string.Equals(youTubeUrl, watchUrl, StringComparison.Ordinal))
            return;
        youTubeUrl = watchUrl;
        foreach (string name in new[] { nameof(YouTubeUrl), nameof(IsUploadedToYouTube), nameof(YouTubeActionLabel), nameof(YouTubeToolTip), nameof(StateLabel) })
            PropertyChanged?.Invoke(this, new(name));
    }

    internal void Refresh()
    {
        if (state != FileActivityState.Recycled)
            State = File.Exists(Path) ? FileActivityState.Available : FileActivityState.Missing;
    }

    internal void MarkRecycled(string? recycledItem)
    {
        RecycledItem = recycledItem;
        State = FileActivityState.Recycled;
    }

    internal void MarkRestored(string path)
    {
        Path = path;
        RecycledItem = null;
        State = FileActivityState.Available;
        foreach (string name in new[] { nameof(Path), nameof(FileName), nameof(Folder) })
            PropertyChanged?.Invoke(this, new(name));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

// Session-only, newest-first list of file writes.
public sealed class FileActivityLog : INotifyPropertyChanged
{
    public ObservableCollection<FileActivity> Entries { get; } = [];
    public int Count => Entries.Count;
    public bool IsEmpty => Entries.Count == 0;
    public int SavedCount => CountOf(FileActivityKind.SavedEdit) + CountOf(FileActivityKind.SavedStill);
    public int MovedCount => CountOf(FileActivityKind.ArchivedOriginal) + CountOf(FileActivityKind.KeptUnchanged);
    public int RecycledCount => CountOf(FileActivityKind.Recycled);
    public FileActivity? LatestPublishableVideo => Entries.FirstOrDefault(entry => entry.CanPostToYouTube);
    public bool HasPublishableVideo => LatestPublishableVideo is not null;
    public IReadOnlyList<FileActivity> PublishableVideos()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<FileActivity>();
        foreach (var entry in Entries)
        {
            if (entry.CanPostToYouTube && seen.Add(entry.Path))
                list.Add(entry);
        }
        return list;
    }

    internal void MarkUploadedToYouTube(string videoPath, string watchUrl)
    {
        string full = System.IO.Path.GetFullPath(videoPath);
        foreach (var entry in Entries)
        {
            if (string.Equals(entry.Path, full, StringComparison.OrdinalIgnoreCase))
                entry.MarkUploadedToYouTube(watchUrl);
        }
        NotifyPublishableVideo();
    }
    public string PostToYouTubeToolTip => LatestPublishableVideo is { } video
        ? $"Open the YouTube queue and review details for {video.FileName}"
        : "Open the YouTube queue to review video details before uploading";
    public string Summary => IsEmpty ? "No files written yet"
        : $"{Plural(SavedCount, "saved file")} · {Plural(MovedCount, "rename")} · {RecycledCount} recycled";

    internal FileActivity Record(FileActivityKind kind, string path, string? sourcePath = null, BitmapSource? thumbnail = null,
        string? recycledItem = null)
    {
        var entry = new FileActivity(kind, path, sourcePath, thumbnail, DateTime.Now);
        if (kind == FileActivityKind.Recycled)
        {
            entry.MarkRecycled(recycledItem);
            foreach (var earlier in Entries)
            {
                if (string.Equals(earlier.Path, entry.Path, StringComparison.OrdinalIgnoreCase))
                    if (earlier.State != FileActivityState.Recycled)
                        earlier.MarkRecycled(recycledItem);
            }
        }
        Entries.Insert(0, entry);
        NotifySummary();
        return entry;
    }

    public void Refresh()
    {
        foreach (var entry in Entries)
            entry.Refresh();
        NotifyPublishableVideo();
    }

    internal void MarkRestored(string recycledItem, string path)
    {
        foreach (var entry in Entries.Where(entry => entry.RecycledItem == recycledItem))
            entry.MarkRestored(path);
        NotifyPublishableVideo();
    }

    private void NotifySummary()
    {
        foreach (string name in new[] { nameof(Count), nameof(IsEmpty), nameof(SavedCount), nameof(MovedCount), nameof(RecycledCount), nameof(Summary) })
            PropertyChanged?.Invoke(this, new(name));
        NotifyPublishableVideo();
    }

    private void NotifyPublishableVideo()
    {
        foreach (string name in new[] { nameof(LatestPublishableVideo), nameof(HasPublishableVideo), nameof(PostToYouTubeToolTip) })
            PropertyChanged?.Invoke(this, new(name));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private int CountOf(FileActivityKind kind) => Entries.Count(entry => entry.Kind == kind);

    private static string Plural(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";

    // Scales a preview to a small frozen thumbnail, applying the editor rotation.
    internal static BitmapSource? Snapshot(BitmapSource? preview, int rotationDegrees, int maxSize = 160)
    {
        if (preview is null || preview.PixelWidth <= 0 || preview.PixelHeight <= 0)
            return null;
        double scale = Math.Min(1, (double)maxSize / Math.Max(preview.PixelWidth, preview.PixelHeight));
        var transform = new TransformGroup();
        transform.Children.Add(new ScaleTransform(scale, scale));
        if (rotationDegrees % 360 != 0)
            transform.Children.Add(new RotateTransform(rotationDegrees));
        var scaled = new TransformedBitmap(preview, transform);
        var copy = new WriteableBitmap(scaled);
        copy.Freeze();
        return copy;
    }
}
