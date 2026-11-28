using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiveClear.App;

/// <summary>
/// Lists unfinished background video exports. As an exit prompt it asks whether to cancel them and exit;
/// otherwise it is a live view of the export queue.
/// </summary>
public partial class BackgroundExportsWindow : Window
{
    private readonly EditorViewModel editor;
    private readonly bool exitPrompt;

    public BackgroundExportsWindow(EditorViewModel editor, bool exitPrompt = true)
    {
        InitializeComponent();
        this.editor = editor;
        this.exitPrompt = exitPrompt;
        if (!exitPrompt)
        {
            Title = "SeaClear | Export queue";
            DetailText.Text = "Video exports run one at a time. Each is published to Corrected, and its original moved to Original, "
                + "only after it succeeds. Canceling keeps the originals and returns them to the file ribbon.";
            ExitButton.Content = "Cancel all";
            ExitButton.ToolTip = "Cancel every queued and running export. Their originals stay in place.";
            StayButton.Content = "Close";
        }
        editor.PropertyChanged += Editor_PropertyChanged;
        Closed += (_, _) => editor.PropertyChanged -= Editor_PropertyChanged;
        Loaded += (_, _) =>
        {
            if (exitPrompt && Items.Count == 0)
                DialogResult = true;
        };
        Rebuild();
    }

    internal IReadOnlyList<BackgroundExportSummary> Items { get; private set; } = [];

    private void Editor_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EditorViewModel.BackgroundExportItems) or nameof(EditorViewModel.BackgroundExportStatus)
            or null or "")
            Rebuild();
    }

    private void Rebuild()
    {
        Items = editor.BackgroundExportItems;
        if (exitPrompt && Items.Count == 0 && IsLoaded)
        {
            // Everything finished while the prompt was open, so nothing would be canceled by exiting.
            DialogResult = true;
            return;
        }
        TitleText.Text = (exitPrompt, Items.Count) switch
        {
            (true, 1) => "1 video export has not finished",
            (true, var count) => $"{count} video exports have not finished",
            (false, 0) => "No video exports are queued",
            (false, 1) => "1 video export in the queue",
            (false, var count) => $"{count} video exports in the queue"
        };
        if (!exitPrompt)
            ExitButton.Visibility = Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        JobPanel.Children.Clear();
        foreach (var item in Items)
            JobPanel.Children.Add(CreateRow(item));
    }

    private static Border CreateRow(BackgroundExportSummary item)
    {
        var image = new Image { Width = 160, Height = 90, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        if (item.OpeningFrame.IsCompletedSuccessfully)
            image.Source = item.OpeningFrame.Result;
        else
            _ = ShowWhenReadyAsync(image, item.OpeningFrame);
        var frame = new Border
        {
            Width = 160,
            Height = 90,
            Background = Brushes.Black,
            CornerRadius = new CornerRadius(4),
            Child = image,
            ToolTip = "Opening frame of the export, with its correction"
        };
        var text = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = item.FileName,
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        text.Children.Add(new TextBlock { Text = $"Duration {item.Duration}", Foreground = Brush("#B6C9D4"), Margin = new Thickness(0, 3, 0, 0) });
        text.Children.Add(new TextBlock
        {
            Text = item.State,
            Foreground = item.IsRunning ? Brush("#4DDCC3") : Brush("#9EB2BE"),
            Margin = new Thickness(0, 3, 0, 0)
        });
        text.Children.Add(new TextBlock
        {
            Text = item.Folder,
            Foreground = Brush("#6F8794"),
            FontSize = 11,
            Margin = new Thickness(0, 3, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = item.Folder
        });
        var row = new DockPanel();
        DockPanel.SetDock(frame, Dock.Left);
        row.Children.Add(frame);
        row.Children.Add(text);
        return new Border
        {
            Background = Brush("#1B2E3A"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10),
            Margin = new Thickness(0, 0, 0, 8),
            Child = row,
            Tag = item
        };
    }

    private static async Task ShowWhenReadyAsync(Image image, Task<BitmapSource?> opening)
    {
        try
        {
            image.Source = await opening;
        }
        catch (Exception) { }
    }

    private static SolidColorBrush Brush(string color) => (SolidColorBrush)new BrushConverter().ConvertFromString(color)!;

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        if (exitPrompt)
            DialogResult = true;
        else
            editor.CancelBackgroundExports();
    }

    private void Stay_Click(object sender, RoutedEventArgs e)
    {
        if (exitPrompt)
            DialogResult = false;
        else
            Close();
    }
}
