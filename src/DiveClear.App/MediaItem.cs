using System.ComponentModel;
using System.IO;
using System.Windows.Media.Imaging;
using DiveClear.Core;

namespace DiveClear.App;

public sealed class MediaItem(string path) : INotifyPropertyChanged
{
    private BitmapSource? thumbnail;
    private int burstIndex;
    private int burstCount;
    private int burstGroup = -1;
    private bool sceneFromPreview;
    public string Path { get; } = System.IO.Path.GetFullPath(path);
    public string FileName => System.IO.Path.GetFileName(Path);
    public bool IsVideo { get; } = VideoService.IsVideo(path);
    public bool IsProcessed { get; } = ExportFileNames.IsProcessed(path);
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
    internal CaptureTime? CaptureTime { get; set; }
    internal bool CaptureTimeRead { get; set; }
    /// <summary>The scene its statistics suggest: from the thumbnail until the item opens, then from its full preview.</summary>
    internal DiveScene? Scene { get; private set; }
    public bool HasScene => Scene is not null;
    public string SceneLabel => Scene is { } scene ? DiveScenes.ShortName(scene) : "";
    public string SceneToolTip => Scene is { } scene ? $"Suggested scene: {DiveScenes.Name(scene)}" : "";

    internal void SetScene(DiveScene? scene, bool fromPreview)
    {
        if (sceneFromPreview && !fromPreview)
            return;
        sceneFromPreview |= fromPreview;
        if (Scene == scene)
            return;
        Scene = scene;
        foreach (string name in new[] { nameof(HasScene), nameof(SceneLabel), nameof(SceneToolTip) })
            PropertyChanged?.Invoke(this, new(name));
    }
    /// <summary>1-based position within a burst of photos taken seconds apart; 0 when not in a burst.</summary>
    public int BurstIndex => burstIndex;
    public int BurstCount => burstCount;
    public bool IsBurst => burstCount > 1;
    public string BurstLabel => IsBurst ? $"BURST {burstIndex}/{burstCount}" : "";
    /// <summary>Neighboring bursts alternate colors so adjacent groups stay distinct.</summary>
    public bool IsAlternateBurst => IsBurst && burstGroup % 2 == 1;
    internal int BurstGroup => burstGroup;
    public bool IsStarred { get; private set; } = StarStore.IsStarred(path);
    private readonly List<string> aiVersions = [];
    internal IReadOnlyList<string> AiVersions => aiVersions;
    public bool HasAiVersions => aiVersions.Count > 0;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void AddAiVersion(string copy)
    {
        if (aiVersions.Contains(copy, StringComparer.OrdinalIgnoreCase)) return;
        aiVersions.Add(copy);
        if (aiVersions.Count == 1)
            PropertyChanged?.Invoke(this, new(nameof(HasAiVersions)));
    }

    internal void RefreshStar()
    {
        bool starred = StarStore.IsStarred(Path);
        if (IsStarred == starred)
            return;
        IsStarred = starred;
        PropertyChanged?.Invoke(this, new(nameof(IsStarred)));
    }

    internal void SetBurst(int group, int index, int count)
    {
        if (count < 2)
            (group, index, count) = (-1, 0, 0);
        if (burstGroup == group && burstIndex == index && burstCount == count)
            return;
        (burstGroup, burstIndex, burstCount) = (group, index, count);
        foreach (string name in new[] { nameof(BurstIndex), nameof(BurstCount), nameof(IsBurst), nameof(BurstLabel), nameof(IsAlternateBurst) })
            PropertyChanged?.Invoke(this, new(name));
    }

    internal static int Compare(MediaItem left, MediaItem right)
    {
        int result = StringComparer.OrdinalIgnoreCase.Compare(left.FileName, right.FileName);
        return result != 0 ? result : StringComparer.Ordinal.Compare(left.Path, right.Path);
    }

    public static bool IsSupported(string path) => VideoService.IsVideo(path)
        || System.IO.Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".tif" or ".tiff" or ".bmp";

    public static MediaItem[] ReadFolder(string folder)
    {
        var items = Directory.EnumerateFiles(folder).Where(path => IsSupported(path)
            && !System.IO.Path.GetFileName(path).StartsWith(ExportFileNames.TemporaryVideoPrefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(System.IO.Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => path, StringComparer.Ordinal).Select(path => new MediaItem(path)).ToArray();
        AiPhotoCorrection.FindVersions(folder, items);
        return items;
    }
}
