using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace DiveClear.App;

/// <summary>Start, skip, and play / stop buttons for the video bound as the DataContext.</summary>
public partial class VideoTransportBar : WrapPanel
{
    public VideoTransportBar() => InitializeComponent();

    private EditorViewModel? Editor => DataContext as EditorViewModel;

    internal static bool HandleFrameStep(EditorViewModel editor, KeyEventArgs e)
    {
        if (!editor.CanScrub || Keyboard.Modifiers != ModifierKeys.None
            || Keyboard.FocusedElement is TextBoxBase or ComboBox or ComboBoxItem
            || e.Key is not (Key.OemComma or Key.OemPeriod))
            return false;
        editor.StepFrame(e.Key == Key.OemPeriod);
        e.Handled = true;
        return true;
    }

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
