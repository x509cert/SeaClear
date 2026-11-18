using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace DiveClear.App;

// Small viewer for a file in the activity log. It owns a separate editor, so the main edit is untouched.
public partial class MediaPeekWindow : Window
{
    private readonly EditorViewModel editor = new();
    private RecycleBinService.ViewingCopy? viewingCopy;
    private bool closed;

    public MediaPeekWindow(FileActivity entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        PeekPath = entry.Path;
        RecycledItem = entry.RecycledItem;
        KindLabel = entry.Title;
        Accent = entry.Accent;
        InitializeComponent();
        DataContext = editor;
        Title = $"{entry.FileName} - SeaClear viewer";
        // Show the file as stored, not the automatic correction a fresh load applies.
        editor.SetFullscreenOriginal(true);
        Loaded += (_, _) => Loading = LoadAsync();
        Closed += (_, _) =>
        {
            closed = true;
            editor.Dispose();
            Released = ReleaseAsync();
        };
    }

    public string PeekPath { get; }
    public string PeekFileName => Path.GetFileName(PeekPath);
    public string KindLabel { get; }
    public Brush Accent { get; }
    internal EditorViewModel Editor => editor;
    internal string? RecycledItem { get; }
    internal Task Loading { get; private set; } = Task.CompletedTask;
    internal Task Released { get; private set; } = Task.CompletedTask;

    private async Task LoadAsync()
    {
        try
        {
            if (RecycledItem is { } recycledItem)
            {
                PeekStatus.Text = "Opening a temporary viewing copy from the Recycle Bin...";
                viewingCopy = await RecycleBinService.CopyForViewingAsync(PeekPath, recycledItem);
                if (closed)
                    return;
                PeekStatus.SetBinding(TextBlock.TextProperty, new Binding(nameof(EditorViewModel.Status)));
            }
            await editor.LoadAsync(viewingCopy?.Path ?? PeekPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or System.Runtime.InteropServices.COMException or ArgumentException or InvalidOperationException)
        {
            if (!closed)
                PeekStatus.Text = $"Could not view {PeekFileName}: {error.Message}";
        }
    }

    private async Task ReleaseAsync()
    {
        await Loading;
        await editor.StopPlaybackAsync();
        if (viewingCopy is null)
            return;
        try { await viewingCopy.DisposeAsync(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Could not remove the temporary viewing copy:\n{viewingCopy.Path}\n\n{error.Message}\n\nThe original remains in the Recycle Bin.",
                "SeaClear", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // Closes the viewer and waits until it no longer reads the file.
    internal async Task CloseAndReleaseAsync()
    {
        if (!closed)
            Close();
        await Released;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key is Key.Space or Key.P && Keyboard.Modifiers == ModifierKeys.None && editor.CanPlay)
        {
            if (!e.IsRepeat)
                editor.TogglePlayback();
            e.Handled = true;
        }
    }
}
