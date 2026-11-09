using System.ComponentModel;
using System.IO;
using System.Windows.Media.Imaging;

namespace DiveClear.App;

public sealed class MediaItem(string path) : INotifyPropertyChanged
{
    private BitmapSource? thumbnail;
    public string Path { get; } = System.IO.Path.GetFullPath(path);
    public string FileName => System.IO.Path.GetFileName(Path);
    public bool IsVideo => VideoService.IsVideo(Path);
    public string Kind => IsVideo ? "VIDEO" : "PHOTO";
    public BitmapSource? Thumbnail
    {
        get => thumbnail;
        internal set
        {
            thumbnail = value;
            PropertyChanged?.Invoke(this, new(nameof(Thumbnail)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;

    public static bool IsSupported(string path) => VideoService.IsVideo(path)
        || System.IO.Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".tif" or ".tiff" or ".bmp";

    public static MediaItem[] ReadFolder(string folder) => Directory.EnumerateFiles(folder)
        .Where(IsSupported).OrderBy(System.IO.Path.GetFileName, StringComparer.OrdinalIgnoreCase)
        .ThenBy(path => path, StringComparer.Ordinal).Select(path => new MediaItem(path)).ToArray();
}
