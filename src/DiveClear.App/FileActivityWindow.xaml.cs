using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace DiveClear.App;

public partial class FileActivityWindow : Window
{
    private readonly EditorViewModel editor;
    private readonly Action<ProcessStartInfo> startProcess;
    private readonly Action<string>? postToYouTube;

    public FileActivityWindow(EditorViewModel editor, Action<ProcessStartInfo> startProcess, Action<string>? postToYouTube = null)
    {
        this.editor = editor;
        this.startProcess = startProcess;
        this.postToYouTube = postToYouTube;
        InitializeComponent();
        DataContext = editor;
        Activated += (_, _) => editor.ActivityLog.Refresh();
    }

    internal MediaPeekWindow? Peek { get; private set; }

    internal void View(FileActivity entry)
    {
        entry.Refresh();
        if (!entry.CanView)
            return;
        if (Peek is { } open && string.Equals(open.PeekPath, entry.Path, StringComparison.OrdinalIgnoreCase)
            && open.RecycledItem == entry.RecycledItem)
        {
            open.Activate();
            return;
        }
        Peek?.Close();
        var peek = new MediaPeekWindow(entry) { Owner = this };
        peek.Closed += (_, _) =>
        {
            if (Peek == peek)
                Peek = null;
        };
        Peek = peek;
        peek.Show();
    }

    internal async Task<bool> ReloadAsync(FileActivity entry)
    {
        await ReleasePeekAsync(entry.Path);
        bool opened = await editor.OpenActivityFileAsync(entry);
        if (opened)
            Owner?.Activate();
        return opened;
    }

    internal async Task<bool> RecycleAsync(FileActivity entry)
    {
        await ReleasePeekAsync(entry.Path);
        return await editor.RecycleActivityFileAsync(entry);
    }

    private async Task ReleasePeekAsync(string path)
    {
        if (Peek is { } peek && string.Equals(peek.PeekPath, path, StringComparison.OrdinalIgnoreCase))
            await peek.CloseAndReleaseAsync();
    }

    private static FileActivity? EntryOf(object sender) => (sender as FrameworkElement)?.DataContext as FileActivity;

    private void View_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is { } entry)
            View(entry);
    }

    private async void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is { } entry)
            await ReloadAsync(entry);
    }

    private async void Recycle_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is { } entry)
            await RecycleAsync(entry);
    }

    private void PostToYouTube_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } entry)
            return;
        entry.Refresh();
        if (!entry.CanPostToYouTube)
            return;
        if (postToYouTube is not null)
            postToYouTube(entry.Path);
        else
            new YouTubeUploadWindow(editor, entry.Path) { Owner = this }.Show();
    }

    private void ShowInFolder_Click(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } entry)
            return;
        entry.Refresh();
        if (entry.State != FileActivityState.Recycled && !Directory.Exists(entry.Folder))
        {
            MessageBox.Show(this, $"The folder no longer exists:\n{entry.Folder}", "SeaClear", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            startProcess(entry.State == FileActivityState.Recycled
                ? new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = false }
                : MainWindow.CreateFileLocationStartInfo(entry.IsAvailable ? entry.Path : null, entry.Folder));
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, $"Could not open File Explorer: {error.Message}", "SeaClear", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            Close();
            e.Handled = true;
        }
    }
}
