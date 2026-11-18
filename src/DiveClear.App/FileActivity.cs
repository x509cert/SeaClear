using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiveClear.App;

public enum FileActivityKind { SavedEdit, ArchivedOriginal, KeptUnchanged, Recycled }

public enum FileActivityState { Available, Recycled, Missing }

// One file write made during this session. Nothing is persisted.
public sealed class FileActivity : INotifyPropertyChanged
{
    private static readonly Brush[] Accents =
    [
        Frozen(Color.FromRgb(0x4D, 0xDC, 0xC3)),
        Frozen(Color.FromRgb(0x7F, 0xB2, 0xFF)),
        Frozen(Color.FromRgb(0xF6, 0xC7, 0x61)),
        Frozen(Color.FromRgb(0xFF, 0x6A, 0x75))
    ];
    private FileActivityState state;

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
        FileActivityKind.ArchivedOriginal => "ORIGINAL ARCHIVED",
        FileActivityKind.KeptUnchanged => "KEPT AS IS",
        _ => "RECYCLED"
    };

    public string Detail => Kind switch
    {
        FileActivityKind.SavedEdit => SourcePath is null ? "Corrected copy written" : $"Corrected copy of {System.IO.Path.GetFileName(SourcePath)}",
        FileActivityKind.ArchivedOriginal => "Original moved to the original folder",
        FileActivityKind.KeptUnchanged => "Moved to color_correction_not_needed",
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
            PropertyChanged?.Invoke(this, new(nameof(ReloadLabel)));
            PropertyChanged?.Invoke(this, new(nameof(LocationLabel)));
            PropertyChanged?.Invoke(this, new(nameof(StateLabel)));
        }
    }

    public bool IsAvailable => state == FileActivityState.Available;
    public bool CanReload => IsAvailable || state == FileActivityState.Recycled && RecycledItem is not null;
    public bool CanView => CanReload;
    public string ReloadLabel => state == FileActivityState.Recycled ? "Restore to edit" : "Reload to edit";
    public string LocationLabel => state == FileActivityState.Recycled ? "Open Recycle Bin" : "Show in File Explorer";

    public string StateLabel => state switch
    {
        FileActivityState.Available => "On disk",
        FileActivityState.Recycled => "In Recycle Bin",
        _ => "Moved or missing"
    };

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
    public int SavedCount => CountOf(FileActivityKind.SavedEdit);
    public int MovedCount => CountOf(FileActivityKind.ArchivedOriginal) + CountOf(FileActivityKind.KeptUnchanged);
    public int RecycledCount => CountOf(FileActivityKind.Recycled);
    public string Summary => IsEmpty ? "No files written yet"
        : $"{Plural(SavedCount, "saved edit")} · {Plural(MovedCount, "move")} · {RecycledCount} recycled";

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
        foreach (string name in new[] { nameof(Count), nameof(IsEmpty), nameof(SavedCount), nameof(MovedCount), nameof(RecycledCount), nameof(Summary) })
            PropertyChanged?.Invoke(this, new(name));
        return entry;
    }

    public void Refresh()
    {
        foreach (var entry in Entries)
            entry.Refresh();
    }

    internal void MarkRestored(string recycledItem, string path)
    {
        foreach (var entry in Entries.Where(entry => entry.RecycledItem == recycledItem))
            entry.MarkRestored(path);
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
