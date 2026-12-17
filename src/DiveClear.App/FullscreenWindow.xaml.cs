using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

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
        Loaded += (_, _) =>
        {
            editor.SetFullscreenOriginal(ShowOriginal);
            ApplyVideoResolution();
        };
        SizeChanged += (_, _) =>
        {
            if (IsLoaded)
                ApplyVideoResolution();
        };
        Closed += (_, _) =>
        {
            editor.SetFullscreenOriginal(null);
            editor.SetFullscreenVideoResolution(false);
        };
    }

    /// <summary>Video frames are never decoded below this long edge in fullscreen, whatever the display size.</summary>
    internal const int MinimumVideoEdge = 1920;

    // Frames larger than the display cost decoding, correction, and upload time without showing more detail.
    private void ApplyVideoResolution()
    {
        var toDevice = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
        double edge = Math.Max(ActualWidth * toDevice.M11, ActualHeight * toDevice.M22);
        editor.SetFullscreenVideoResolution(true, Math.Max(MinimumVideoEdge, (int)Math.Ceiling(edge)));
    }

    private void ToggleOriginal_Click(object sender, RoutedEventArgs e)
    {
        FullscreenClipping.Stop(sender, e);
        // Refresh a skipped original upload before the image binding switches to it.
        editor.SetFullscreenOriginal(!ShowOriginal);
        ShowOriginal = !ShowOriginal;
    }

    private void Return_Click(object sender, RoutedEventArgs e) => Close();

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (VideoTransportBar.HandleFrameStep(editor, e))
            return;
        if (e.Key is Key.Z or Key.Y && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (!e.IsRepeat)
            {
                if (e.Key == Key.Z)
                    editor.UndoEdit();
                else
                    editor.RedoEdit();
            }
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
        else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (!e.IsRepeat)
                editor.ToggleStar();
            e.Handled = true;
        }
        else if (!editor.IsVideo && Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.Left or Key.Right or Key.Delete)
        {
            e.Handled = true;
            if (e.Key == Key.Delete)
            {
                if (e.IsRepeat || !editor.CanReview)
                    return;
                PixelInspector.Hide();
                await editor.ReviewAsync(ReviewAction.Delete);
                if (!editor.HasImage && !editor.IsBusy && IsVisible)
                    Close();
            }
            else if (e.Key == Key.Left ? editor.CanPrevious : editor.CanNext)
            {
                PixelInspector.Hide();
                await editor.MoveMediaAsync(e.Key == Key.Left ? -1 : 1);
            }
        }
    }
}
