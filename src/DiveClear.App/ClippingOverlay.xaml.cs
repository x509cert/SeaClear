using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace DiveClear.App;

public partial class ClippingOverlay : UserControl
{
    private Window? host;
    private ToggleButton? toggle;
    private EditorViewModel? held;
    private bool rendering;

    public ClippingOverlay()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            host = Window.GetWindow(this);
            if (host is null)
                return;
            host.PreviewKeyDown += KeyPressed;
            host.PreviewKeyUp += KeyReleased;
            host.Deactivated += ReleaseShortcut;
        };
        Unloaded += (_, _) =>
        {
            Stop(this, EventArgs.Empty);
            if (host is null)
                return;
            host.PreviewKeyDown -= KeyPressed;
            host.PreviewKeyUp -= KeyReleased;
            host.Deactivated -= ReleaseShortcut;
            host = null;
        };
    }

    internal void AttachToggle(ToggleButton button)
    {
        toggle = button;
        button.Checked += (_, _) =>
        {
            if (DataContext is not EditorViewModel { IsPreviewVisible: true } editor)
            {
                button.IsChecked = false;
                return;
            }
            if (editor.ShowOriginal)
                editor.ShowOriginal = false;
            Start(editor);
        };
        button.Unchecked += Stop;
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.J || Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is TextBoxBase
            || !IsVisible || DataContext is not EditorViewModel { HasImage: true } editor
            || (host is FullscreenWindow full ? full.ShowOriginal : editor.ShowOriginal))
            return;
        e.Handled = true;
        if (!e.IsRepeat)
            Start(editor);
    }

    private void Start(EditorViewModel editor)
    {
        if (held is not null)
            return;
        held = editor;
        editor.PropertyChanged += FrameChanged;
        Refresh();
    }

    private void KeyReleased(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.J && held is not null)
        {
            ReleaseShortcut(sender, e);
            e.Handled = true;
        }
    }

    private void ReleaseShortcut(object? sender, EventArgs e)
    {
        if (toggle?.IsChecked != true)
            Stop(sender, e);
    }

    internal void Stop(object? sender, EventArgs e)
    {
        if (held is not null)
            held.PropertyChanged -= FrameChanged;
        held = null;
        Overlay.Visibility = Visibility.Collapsed;
        Mask.Source = null;
        if (toggle?.IsChecked == true)
            toggle.IsChecked = false;
    }

    private void FrameChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (held is null || !held.IsPreviewVisible || held.ShowOriginal && host is not FullscreenWindow)
            Stop(sender, e);
        else if (e.PropertyName == nameof(EditorViewModel.PreviewVersion))
        {
            Overlay.Visibility = Visibility.Collapsed;
            Refresh();
        }
    }

    private async void Refresh()
    {
        if (rendering)
            return;
        rendering = true;
        try
        {
            while (held is { OriginalFrame: { } frame, EditedPreview: { } bitmap } editor)
            {
                long version = editor.PreviewVersion;
                bool protectHighlights = editor.PreviewProtectsHighlights;
                using var source = editor.AcquireSourcePixels();
                using var edited = editor.AcquirePreviewPixels(bitmap);
                if (source is null || edited is null || source.Pixels.Length != edited.Pixels.Length)
                    return;
                var mask = FrameBufferCache.Rent(source.Pixels.Length);
                try
                {
                    await Task.Run(() => Mark(source.Pixels, edited.Pixels, mask, protectHighlights));
                    if (held != editor || version != editor.PreviewVersion)
                        continue;
                    Mask.Source = (frame with { Pixels = mask }).UpdateBitmap(Mask.Source as WriteableBitmap);
                    Overlay.Visibility = Visibility.Visible;
                    return;
                }
                finally { FrameBufferCache.Return(mask); }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OutOfMemoryException)
        {
            held?.ReportStatus($"Could not show clipping: {ex.Message}");
            Stop(this, EventArgs.Empty);
        }
        finally { rendering = false; }
    }

    internal static void Mark(ReadOnlySpan<byte> original, ReadOnlySpan<byte> edited, Span<byte> mask, bool protectHighlights)
    {
        int warningLevel = protectHighlights ? RgbParadeControl.ProtectedClippingLevel : 250;
        for (int i = 0; i < original.Length; i += 4)
        {
            bool high = false, low = false, bright = false;
            for (int c = i; c < i + 3; c++)
            {
                high |= edited[c] == 255 && original[c] != 255;
                low |= edited[c] == 0 && original[c] != 0;
                bright |= edited[c] >= warningLevel && edited[c] > original[c];
            }
            bool amber = bright && !high && !low;
            bool blue = low && !high;
            mask[i] = blue ? (byte)255 : (byte)0;
            mask[i + 1] = amber ? (byte)170 : blue ? (byte)90 : (byte)0;
            mask[i + 2] = high || amber ? (byte)255 : (byte)0;
            mask[i + 3] = high || low || amber ? original[i + 3] : (byte)0;
        }
    }
}
