using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace DiveClear.App;

/// <summary>Start, skip, and play / stop buttons for the video bound as the DataContext.</summary>
public partial class VideoTransportBar : WrapPanel
{
    public VideoTransportBar() => InitializeComponent();

    private EditorViewModel? Editor => DataContext as EditorViewModel;

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        if (Editor is { } editor)
            editor.VideoPosition = editor.VideoMinimum;
    }

    private void Playback_Click(object sender, RoutedEventArgs e) => Editor?.TogglePlayback();

    private void Skip_Click(object sender, RoutedEventArgs e)
    {
        if (Editor is { CanScrub: true } editor && sender is Button { Tag: string seconds })
            editor.VideoPosition = Math.Clamp(editor.VideoPosition + double.Parse(seconds, CultureInfo.InvariantCulture),
                editor.VideoMinimum, editor.VideoMaximum);
    }
}
