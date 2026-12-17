using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace DiveClear.App;

public partial class CompactPlaybackWindow : Window
{
    private readonly MainWindow editorWindow;
    private Point? lastAnchorPosition;
    private bool positioning;
    private bool moved;

    internal CompactPlaybackWindow(MainWindow owner)
    {
        InitializeComponent();
        editorWindow = owner;
        Owner = owner;
        DataContext = owner.Editor;
        IsVisibleChanged += (_, _) => TrackPreview(IsVisible && !moved);
        Closed += (_, _) => TrackPreview(false);
        SizeChanged += (_, _) => owner.PlaybackBarSlot.Height = ActualHeight;
        LocationChanged += (_, _) =>
        {
            if (!positioning && IsVisible && lastAnchorPosition.HasValue)
            {
                moved = true;
                TrackPreview(false);
            }
        };
    }

    private void TrackPreview(bool track)
    {
        editorWindow.LayoutUpdated -= PositionAbovePreview;
        editorWindow.LocationChanged -= PositionAbovePreview;
        lastAnchorPosition = null;
        editorWindow.PlaybackBarSlot.Visibility = track ? Visibility.Visible : Visibility.Collapsed;
        if (track)
        {
            editorWindow.LayoutUpdated += PositionAbovePreview;
            editorWindow.LocationChanged += PositionAbovePreview;
            PositionAbovePreview(this, EventArgs.Empty);
        }
    }

    private void PositionAbovePreview(object? sender, EventArgs e)
    {
        var slot = editorWindow.PlaybackBarSlot;
        if (!slot.IsArrangeValid || !slot.IsVisible || slot.ActualWidth == 0 || ActualWidth == 0 || positioning)
            return;
        Point origin = slot.PointToScreen(new Point((slot.ActualWidth - ActualWidth) / 2, 0));
        if (lastAnchorPosition == origin)
            return;
        // PointToScreen and SetWindowPos both use screen pixels, including on mixed-DPI monitors.
        positioning = true;
        try
        {
            if (SetWindowPos(new WindowInteropHelper(this).Handle, 0, (int)Math.Round(origin.X), (int)Math.Round(origin.Y),
                0, 0, 0x0001 | 0x0004 | 0x0010))
                lastAnchorPosition = origin;
        }
        finally { positioning = false; }
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint handle, nint insertAfter, int x, int y, int width, int height, uint flags);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (DataContext is EditorViewModel active && VideoTransportBar.HandleFrameStep(active, e))
            return;
        if (e.Key == Key.P && Keyboard.Modifiers == ModifierKeys.None && DataContext is EditorViewModel { CanPlay: true } editor)
        {
            if (!e.IsRepeat)
                editor.TogglePlayback();
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }
}
