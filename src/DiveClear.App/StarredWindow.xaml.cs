using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace DiveClear.App;

/// <summary>A starred photo or video shown in <see cref="StarredWindow"/>.</summary>
public sealed class StarredEntry(string path, string root) : INotifyPropertyChanged
{
    private BitmapSource? thumbnail;
    private bool isCurrent;
    public string Path { get; } = path;
    public string FileName => System.IO.Path.GetFileName(Path);
    public bool IsVideo => VideoService.IsVideo(Path);
    public string Kind => IsVideo ? "VIDEO" : "PHOTO";
    /// <summary>The folder relative to the searched root, so Corrected and Unchanged copies are easy to tell apart.</summary>
    public string Location { get; } = RelativeFolder(path, root);
    public BitmapSource? Thumbnail
    {
        get => thumbnail;
        internal set { thumbnail = value; PropertyChanged?.Invoke(this, new(nameof(Thumbnail))); }
    }
    public bool IsCurrent
    {
        get => isCurrent;
        internal set
        {
            if (isCurrent == value)
                return;
            isCurrent = value;
            PropertyChanged?.Invoke(this, new(nameof(IsCurrent)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;

    private static string RelativeFolder(string path, string root)
    {
        string relative = System.IO.Path.GetRelativePath(root, System.IO.Path.GetDirectoryName(path)!);
        return relative == "." ? "This folder" : relative;
    }
}

/// <summary>
/// Shows starred items under a folder and, optionally, its subfolders, which the single-folder file ribbon cannot.
/// The list follows star changes made anywhere in SeaClear.
/// </summary>
public partial class StarredWindow : Window
{
    private readonly EditorViewModel editor;
    private readonly Action<ProcessStartInfo> startProcess;
    private readonly Dictionary<string, BitmapSource> thumbnails = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? loadCancellation;
    private bool reloadQueued;

    public StarredWindow(EditorViewModel editor, string? root, Action<ProcessStartInfo> startProcess)
    {
        InitializeComponent();
        this.editor = editor;
        this.startProcess = startProcess;
        StarredList.ItemsSource = Entries;
        Root = root is not null && Directory.Exists(root) ? Path.GetFullPath(root) : null;
        StarStore.Changed += StarStore_Changed;
        editor.PropertyChanged += Editor_PropertyChanged;
        Closed += (_, _) =>
        {
            StarStore.Changed -= StarStore_Changed;
            editor.PropertyChanged -= Editor_PropertyChanged;
            loadCancellation?.Cancel();
        };
        Loading = ReloadAsync();
    }

    public string? Root { get; private set; }
    public bool IncludeSubfolders => IncludeSubfoldersBox.IsChecked == true;
    public ObservableCollection<StarredEntry> Entries { get; } = [];
    /// <summary>Completes when the latest search, not its thumbnails, has finished.</summary>
    internal Task Loading { get; private set; }
    internal string TitleLabel => TitleRun.Text;

    internal Task ChangeRootAsync(string root, bool includeSubfolders)
    {
        Root = Path.GetFullPath(root);
        IncludeSubfoldersBox.IsChecked = includeSubfolders;
        return Loading = ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        loadCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        loadCancellation = cancellation;
        RootText.Text = Root is null ? "" : IncludeSubfolders ? $"{Root} and subfolders" : Root;
        RootText.ToolTip = Root;
        if (Root is null)
        {
            Show([], "Open a folder or choose Change folder... to find starred photos and videos.");
            return;
        }
        string root = Root;
        bool recursive = IncludeSubfolders;
        IReadOnlyList<string> paths;
        try
        {
            paths = await Task.Run(() => StarStore.FindStarred(root, recursive, cancellation.Token), cancellation.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Show([], $"Could not search {root}: {ex.Message}");
            return;
        }
        if (cancellation.IsCancellationRequested)
            return;
        Show(paths.Select(path => new StarredEntry(path, root)).ToArray(),
            "No starred photos or videos here yet. Press S while viewing an item to star it.");
        await LoadThumbnailsAsync(Entries.ToArray(), cancellation.Token);
    }

    private void Show(IReadOnlyList<StarredEntry> entries, string emptyMessage)
    {
        Entries.Clear();
        foreach (var entry in entries)
        {
            if (thumbnails.TryGetValue(entry.Path, out var bitmap))
                entry.Thumbnail = bitmap;
            Entries.Add(entry);
        }
        MarkCurrent();
        TitleRun.Text = entries.Count switch
        {
            0 => "No starred items",
            1 => "1 starred item",
            var count => $"{count} starred items"
        };
        EmptyText.Text = entries.Count == 0 ? emptyMessage : "";
    }

    private async Task LoadThumbnailsAsync(StarredEntry[] entries, CancellationToken token)
    {
        foreach (var entry in entries.Where(value => value.Thumbnail is null))
        {
            try
            {
                var bitmap = await Task.Run(async () => (entry.IsVideo
                    ? await VideoService.ReadThumbnailAsync(entry.Path, token, 320)
                    : PhotoService.Load(entry.Path, true, 320)).ToBitmap(), token);
                if (token.IsCancellationRequested)
                    return;
                thumbnails[entry.Path] = bitmap;
                entry.Thumbnail = bitmap;
            }
            catch (OperationCanceledException) { return; }
            // The same failures the file ribbon tolerates, so one unreadable file never ends the rest of the thumbnails.
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                or NotSupportedException or FormatException or InvalidOperationException or ArgumentException
                or OverflowException or System.Runtime.InteropServices.COMException or System.Text.Json.JsonException
                or System.ComponentModel.Win32Exception or System.Security.SecurityException)
            { }
        }
    }

    private void MarkCurrent()
    {
        foreach (var entry in Entries)
            entry.IsCurrent = string.Equals(entry.Path, editor.SourcePath, StringComparison.OrdinalIgnoreCase);
    }

    private void StarStore_Changed(object? sender, EventArgs e)
    {
        // Coalesce bursts of changes, such as a burst save, into one rescan.
        if (reloadQueued)
            return;
        reloadQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            reloadQueued = false;
            if (IsLoaded || IsVisible)
                Loading = ReloadAsync();
        });
    }

    private void Editor_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EditorViewModel.SourcePath) or nameof(EditorViewModel.FileName) or null or "")
            MarkCurrent();
    }

    private void IncludeSubfolders_Click(object sender, RoutedEventArgs e) => Loading = ReloadAsync();

    private void ChangeFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Find starred items in this folder" };
        if (Root is not null)
            dialog.InitialDirectory = Root;
        if (dialog.ShowDialog(this) == true)
            _ = ChangeRootAsync(dialog.FolderName, IncludeSubfolders);
    }

    private static StarredEntry? EntryOf(object sender) => (sender as FrameworkElement)?.DataContext as StarredEntry;

    internal async Task OpenAsync(StarredEntry entry)
    {
        if (!File.Exists(entry.Path))
        {
            Loading = ReloadAsync();
            return;
        }
        if (await editor.OpenStarredAsync(entry.Path))
            Owner?.Activate();
        MarkCurrent();
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is { } entry)
            await OpenAsync(entry);
    }

    private async void Tile_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && EntryOf(sender) is { } entry)
        {
            e.Handled = true;
            await OpenAsync(entry);
        }
    }

    private void Unstar_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } entry)
            return;
        try { StarStore.SetStarred(entry.Path, false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Could not remove the star: {ex.Message}", "SeaClear", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Show_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } entry)
            return;
        try { startProcess(MainWindow.CreateFileLocationStartInfo(entry.Path, Path.GetDirectoryName(entry.Path)!)); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, $"Could not open File Explorer: {ex.Message}", "SeaClear", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
