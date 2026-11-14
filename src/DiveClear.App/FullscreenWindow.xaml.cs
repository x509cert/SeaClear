using System.Windows;
using System.Windows.Input;

namespace DiveClear.App;

public partial class FullscreenWindow : Window
{
    public static readonly DependencyProperty ShowOriginalProperty = DependencyProperty.Register(
        nameof(ShowOriginal), typeof(bool), typeof(FullscreenWindow), new PropertyMetadata(false));

    private readonly EditorViewModel editor;
    internal PixelInspector PixelInspector { get; }

    public bool ShowOriginal
    {
        get => (bool)GetValue(ShowOriginalProperty);
        private set => SetValue(ShowOriginalProperty, value);
    }

    public FullscreenWindow(EditorViewModel editor)
    {
        this.editor = editor;
        InitializeComponent();
        DataContext = editor;
        ShowOriginal = editor.ShowOriginal;
        PixelInspector = new PixelInspector(this, editor);
        PixelInspector.Attach(FullscreenImage, () => ShowOriginal);
    }

    private void Playback_Click(object sender, RoutedEventArgs e) => editor.TogglePlayback();

    private void ToggleOriginal_Click(object sender, RoutedEventArgs e) => ShowOriginal = !ShowOriginal;

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (!e.IsRepeat)
                editor.RestoreLoadedCorrection();
            e.Handled = true;
        }
        else if (e.Key is Key.Escape or Key.F12)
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
