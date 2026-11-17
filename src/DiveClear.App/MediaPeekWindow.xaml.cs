using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace DiveClear.App;

// Small viewer for a file in the activity log. It owns a separate editor, so the main edit is untouched.
public partial class MediaPeekWindow : Window
{
    private readonly EditorViewModel editor = new();

    public MediaPeekWindow(FileActivity entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        PeekPath = entry.Path;
        KindLabel = entry.Title;
        Accent = entry.Accent;
        InitializeComponent();
        DataContext = editor;
        Title = $"{entry.FileName} - SeaClear viewer";
        // Show the file as stored, not the automatic correction a fresh load applies.
        editor.SetFullscreenOriginal(true);
        Loaded += (_, _) => Loading = editor.LoadAsync(PeekPath);
        Closed += (_, _) => editor.Dispose();
    }

    public string PeekPath { get; }
    public string PeekFileName => Path.GetFileName(PeekPath);
    public string KindLabel { get; }
    public Brush Accent { get; }
    internal EditorViewModel Editor => editor;
    internal Task Loading { get; private set; } = Task.CompletedTask;

    // Closes the viewer and waits until it no longer reads the file.
    internal async Task CloseAndReleaseAsync()
    {
        if (IsLoaded)
            Close();
        await Loading;
        await editor.StopPlaybackAsync();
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
