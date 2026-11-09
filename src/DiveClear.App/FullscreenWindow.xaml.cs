using System.Windows;
using System.Windows.Input;

namespace DiveClear.App;

public partial class FullscreenWindow : Window
{
    private readonly EditorViewModel editor;

    public FullscreenWindow(EditorViewModel editor)
    {
        this.editor = editor;
        InitializeComponent();
        DataContext = editor;
    }

    private void Playback_Click(object sender, RoutedEventArgs e) => editor.TogglePlayback();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape or Key.F12)
        {
            if (!e.IsRepeat)
                Close();
            e.Handled = true;
        }
        else if (e.Key is Key.P or Key.Space && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (!e.IsRepeat)
                editor.TogglePlayback();
            e.Handled = true;
        }
    }
}
