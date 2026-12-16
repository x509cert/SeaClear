using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DiveClear.App;

internal sealed record PixelReading(string Label, byte Red, byte Green, byte Blue, int X, int Y, int Samples)
{
    public byte Luminosity => (byte)Math.Round(0.2126 * Red + 0.7152 * Green + 0.0722 * Blue);
    public Color SwatchColor => Color.FromRgb(Red, Green, Blue);
    public string Coordinates => $"{X}, {Y}";
}

internal sealed record PixelInspection(PixelReading Current, PixelReading Other, bool Average)
{
    public string SamplingLabel => Average
        ? "3x3 preview average (clipped at image edges)"
        : "1 preview pixel | Hold Shift for 3x3 average";
}

internal sealed class PixelInspector : IDisposable
{
    private readonly Window owner;
    private readonly EditorViewModel editor;
    private readonly Dictionary<Image, Func<bool>> images = [];
    private readonly byte[] sampleBuffer = new byte[3 * 3 * 4];
    private readonly PixelInspectorView view = new();
    private readonly Popup popup;
    private readonly DispatcherTimer timer;
    private Image? hoveredImage;
    private Image? cursorImage;
    private Cursor? previousCursor;
    private Cursor? sightCursor;
    private HwndSource? popupSource;
    private bool disposed;

    internal PixelInspection? Inspection { get; private set; }
    internal bool IsOpen => popup.IsOpen;
    internal FrameworkElement Content => view;

    internal PixelInspector(Window owner, EditorViewModel editor)
    {
        this.owner = owner;
        this.editor = editor;
        popup = new Popup
        {
            PlacementTarget = owner,
            Placement = PlacementMode.RelativePoint,
            AllowsTransparency = true,
            StaysOpen = true,
            IsHitTestVisible = false,
            Focusable = false,
            Child = view
        };
        timer = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        timer.Tick += Refresh;
        popup.Opened += Popup_Opened;
        popup.Closed += Popup_Closed;
        owner.Deactivated += Owner_Deactivated;
        owner.Closed += Owner_Closed;
        PropertyChangedEventManager.AddHandler(editor, InspectorPreferenceChanged, nameof(editor.ShowPixelInspector));
    }

    private void InspectorPreferenceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!editor.ShowPixelInspector)
            Hide();
    }

    internal void Attach(Image image, Func<bool> original)
    {
        images.Add(image, original);
        image.MouseMove += Image_MouseMove;
        image.MouseLeave += Image_MouseLeave;
        image.Unloaded += Image_Unloaded;
    }

    private void Popup_Opened(object? sender, EventArgs e)
    {
        popupSource = PresentationSource.FromVisual(view) as HwndSource;
        popupSource?.AddHook(PopupMessage);
    }

    private void Popup_Closed(object? sender, EventArgs e)
    {
        if (popupSource is { IsDisposed: false })
            popupSource.RemoveHook(PopupMessage);
        popupSource = null;
    }

    private static nint PopupMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        // WPF's IsHitTestVisible does not make the Popup's native window mouse-transparent.
        if (message == 0x0084) // WM_NCHITTEST
        {
            handled = true;
            return -1; // HTTRANSPARENT
        }
        return 0;
    }

    private void Image_MouseMove(object sender, MouseEventArgs e)
    {
        if (!editor.ShowPixelInspector)
            return;
        var image = (Image)sender;
        if (Mouse.LeftButton == MouseButtonState.Pressed)
        {
            Hide();
            return;
        }
        var point = e.GetPosition(owner);
        if (ReferenceEquals(hoveredImage, image) && popup.IsOpen)
        {
            MovePopup(point);
            return;
        }
        if (Inspect(image, point, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)))
        {
            hoveredImage = image;
            timer.Start();
        }
    }

    private void Refresh(object? sender, EventArgs e)
    {
        if (hoveredImage is not { IsMouseOver: true } image || !owner.IsActive
            || Mouse.LeftButton == MouseButtonState.Pressed)
        {
            Hide();
            return;
        }
        Inspect(image, Mouse.GetPosition(owner), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    internal bool Inspect(Image image, Point ownerPoint, bool average)
    {
        if (disposed || !editor.ShowPixelInspector || !image.IsVisible || editor.IsBusy || editor.IsEditingSubject
            || (editor.HasPinnedReference && ReferenceEquals(image.Source, editor.ComparisonPreview)) || !images.TryGetValue(image, out var original)
            || editor.OriginalFrame is not { } source || editor.EditedPreview is not { } edited
            || !TryGetBitmapPosition(image, owner.TranslatePoint(ownerPoint, image), out double u, out double v))
        {
            Hide();
            return false;
        }
        bool originalFirst = original();
        // Hidden playback can skip original bitmap uploads, so read original pixels from the current frame.
        var sourceReading = Sample(source, u, v, average, originalFirst ? "ORIGINAL (hovered)" : "ORIGINAL (matching)");
        var editedReading = Sample(edited, u, v, average, originalFirst ? "EDITED (matching)" : "EDITED (hovered)");
        var inspection = originalFirst
            ? new PixelInspection(sourceReading, editedReading, average)
            : new PixelInspection(editedReading, sourceReading, average);
        if (inspection != Inspection)
        {
            Inspection = inspection;
            view.DataContext = inspection;
        }
        if (!ReferenceEquals(cursorImage, image))
        {
            RestoreCursor();
            if (sightCursor is null)
            {
                using var stream = new MemoryStream(CreateSightCursorData());
                sightCursor = new Cursor(stream, scaleWithDpi: true);
            }
            previousCursor = image.Cursor;
            cursorImage = image;
            image.SetCurrentValue(FrameworkElement.CursorProperty, sightCursor);
        }
        MovePopup(ownerPoint);
        popup.IsOpen = true;
        return true;
    }

    private void MovePopup(Point point)
    {
        popup.HorizontalOffset = point.X + 18;
        popup.VerticalOffset = point.Y + 18;
    }

    /// <summary>
    /// Maps <paramref name="point"/>, in <paramref name="image"/> coordinates, to a normalized bitmap position.
    /// Returns false outside the uniformly fitted bitmap.
    /// </summary>
    internal static bool TryGetBitmapPosition(Image image, Point point, out double u, out double v)
    {
        u = v = 0;
        var bounds = BitmapBounds(image);
        if (!bounds.Contains(point) || point.X >= bounds.Right || point.Y >= bounds.Bottom)
            return false;
        u = (point.X - bounds.Left) / bounds.Width;
        v = (point.Y - bounds.Top) / bounds.Height;
        return true;
    }

    internal static Rect BitmapBounds(Image image)
    {
        if (image.Source is not BitmapSource displayed)
            return Rect.Empty;
        double scale = Math.Min(image.ActualWidth / displayed.Width, image.ActualHeight / displayed.Height);
        double width = displayed.Width * scale, height = displayed.Height * scale;
        double left = (image.ActualWidth - width) / 2, top = (image.ActualHeight - height) / 2;
        return width > 0 && height > 0 ? new Rect(left, top, width, height) : Rect.Empty;
    }

    internal static byte[] CreateSightCursorData()
    {
        const int size = 32, center = 16;
        const int pixelBytes = size * size * 4, maskBytes = size * 4;
        static bool Stroke(int x, int y)
        {
            int dx = Math.Abs(x - center), dy = Math.Abs(y - center);
            return (dx <= 1 && dy is >= 4 and <= 14) || (dy <= 1 && dx is >= 4 and <= 14);
        }
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        // A CUR directory followed by a bottom-up BGRA DIB and its transparency mask.
        writer.Write((ushort)0);
        writer.Write((ushort)2);
        writer.Write((ushort)1);
        writer.Write((byte)size);
        writer.Write((byte)size);
        writer.Write((ushort)0);
        writer.Write((ushort)center);
        writer.Write((ushort)center);
        writer.Write(40 + pixelBytes + maskBytes);
        writer.Write(22);
        writer.Write(40);
        writer.Write(size);
        writer.Write(size * 2);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(0);
        writer.Write(pixelBytes);
        for (int i = 0; i < 4; i++)
            writer.Write(0);
        for (int y = size - 1; y >= 0; y--)
            for (int x = 0; x < size; x++)
            {
                bool visible = Stroke(x, y);
                bool core = (x == center && Math.Abs(y - center) is > 4 and < 14)
                    || (y == center && Math.Abs(x - center) is > 4 and < 14);
                writer.Write(visible ? core ? 0xFF000000u : 0xFFFFFFFFu : 0u);
            }
        for (int y = size - 1; y >= 0; y--)
            for (int x = 0; x < size; x += 8)
            {
                byte mask = 0;
                for (int bit = 0; bit < 8; bit++)
                    if (!Stroke(x + bit, y))
                        mask |= (byte)(1 << (7 - bit));
                writer.Write(mask);
            }
        return stream.ToArray();
    }

    private void RestoreCursor()
    {
        cursorImage?.SetCurrentValue(FrameworkElement.CursorProperty, previousCursor);
        cursorImage = null;
        previousCursor = null;
    }

    private PixelReading Sample(BitmapSource bitmap, double u, double v, bool average, string label)
    {
        var area = SampleArea(bitmap.PixelWidth, bitmap.PixelHeight, u, v, average, out int x, out int y);
        if (bitmap.Format != PixelFormats.Bgra32)
            bitmap = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        bitmap.CopyPixels(area, sampleBuffer, area.Width * 4, 0);
        return Average(area, x, y, label);
    }

    private PixelReading Sample(PhotoFrame frame, double u, double v, bool average, string label)
    {
        var area = SampleArea(frame.Width, frame.Height, u, v, average, out int x, out int y);
        for (int row = 0; row < area.Height; row++)
            frame.Pixels.AsSpan(((area.Y + row) * frame.Width + area.X) * 4, area.Width * 4)
                .CopyTo(sampleBuffer.AsSpan(row * area.Width * 4));
        return Average(area, x, y, label);
    }

    private static Int32Rect SampleArea(int pixelWidth, int pixelHeight, double u, double v, bool average, out int x, out int y)
    {
        x = Math.Clamp((int)(u * pixelWidth), 0, pixelWidth - 1);
        y = Math.Clamp((int)(v * pixelHeight), 0, pixelHeight - 1);
        int radius = average ? 1 : 0;
        int left = Math.Max(0, x - radius), top = Math.Max(0, y - radius);
        return new Int32Rect(left, top,
            Math.Min(pixelWidth - 1, x + radius) - left + 1,
            Math.Min(pixelHeight - 1, y + radius) - top + 1);
    }

    private PixelReading Average(Int32Rect area, int x, int y, string label)
    {
        int red = 0, green = 0, blue = 0, count = area.Width * area.Height;
        for (int i = 0; i < count * 4; i += 4)
        {
            blue += sampleBuffer[i];
            green += sampleBuffer[i + 1];
            red += sampleBuffer[i + 2];
        }
        return new(label, (byte)((red + count / 2) / count), (byte)((green + count / 2) / count),
            (byte)((blue + count / 2) / count), x, y, count);
    }

    internal void Hide()
    {
        timer.Stop();
        RestoreCursor();
        hoveredImage = null;
        popup.IsOpen = false;
        Inspection = null;
        view.DataContext = null;
    }

    private void Image_MouseLeave(object sender, MouseEventArgs e) => Hide();
    private void Image_Unloaded(object sender, RoutedEventArgs e) => Hide();
    private void Owner_Deactivated(object? sender, EventArgs e) => Hide();
    private void Owner_Closed(object? sender, EventArgs e) => Dispose();

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        Hide();
        timer.Tick -= Refresh;
        popup.Opened -= Popup_Opened;
        popup.Closed -= Popup_Closed;
        owner.Deactivated -= Owner_Deactivated;
        owner.Closed -= Owner_Closed;
        PropertyChangedEventManager.RemoveHandler(editor, InspectorPreferenceChanged, nameof(editor.ShowPixelInspector));
        foreach (var image in images.Keys)
        {
            image.MouseMove -= Image_MouseMove;
            image.MouseLeave -= Image_MouseLeave;
            image.Unloaded -= Image_Unloaded;
        }
        images.Clear();
        popup.Child = null;
        popup.PlacementTarget = null;
        sightCursor?.Dispose();
    }
}
