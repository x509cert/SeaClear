using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiveClear.App;

internal sealed class RecordingCaption
{
    private readonly record struct CaptionKey(int Width, int Height, double Dpi, string Title, ImageSource? Icon,
        bool Active, WindowState State, WindowStyle Style, ResizeMode Resize);

    private CaptionKey last;
    private BitmapSource? image;

    internal static Rect Bounds(Window window, Rect client)
    {
        if (window.WindowStyle == WindowStyle.None || !GetWindowRect(new WindowInteropHelper(window).Handle, out var bounds)
            || bounds.Right <= bounds.Left || bounds.Top >= client.Top)
            return Rect.Empty;
        return new Rect(bounds.Left, bounds.Top, bounds.Right - bounds.Left, Math.Round(client.Top - bounds.Top));
    }

    internal BitmapSource? Image(Window window, Rect bounds)
    {
        var key = new CaptionKey((int)bounds.Width, (int)bounds.Height, VisualTreeHelper.GetDpi(window).DpiScaleX,
            window.Title, window.Icon, window.IsActive, window.WindowState, window.WindowStyle, window.ResizeMode);
        if (key != last)
        {
            image = ReadTitleBar(new WindowInteropHelper(window).Handle, key.Width, key.Height);
            last = key;
        }
        return image;
    }

    private static BitmapSource? ReadTitleBar(nint window, int width, int height)
    {
        if (width <= 0 || height <= 0) return null;
        int stride = checked(width * 4), bytes = checked(stride * height);
        var header = new BitmapHeader { Size = (uint)Marshal.SizeOf<BitmapHeader>(), Width = width, Height = -height, Planes = 1, Bits = 32 };
        nint dc = CreateCompatibleDC(0);
        if (dc == 0) return null;
        nint bitmap = 0, previous = 0;
        try
        {
            // Ask only this SeaClear HWND to paint. The memory DC retains only its title strip,
            // never desktop pixels from a window that happens to cover the dialog.
            bitmap = CreateDIBSection(dc, ref header, 0, out nint bits, 0, 0);
            if (bitmap == 0) return null;
            previous = SelectObject(dc, bitmap);
            if (previous == 0 || !PrintWindow(window, dc, 2 /* PW_RENDERFULLCONTENT */)) return null;
            GdiFlush();
            var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, bits, bytes, stride);
            result.Freeze();
            return result;
        }
        finally
        {
            if (previous != 0) SelectObject(dc, previous);
            if (bitmap != 0) DeleteObject(bitmap);
            DeleteDC(dc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int PixelsPerMeterX, PixelsPerMeterY;
        public uint ColorsUsed, ImportantColors;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out NativeRect bounds);
    [DllImport("user32.dll")]
    private static extern bool PrintWindow(nint window, nint dc, uint flags);
    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(nint dc, ref BitmapHeader header, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")]
    private static extern bool GdiFlush();
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(nint dc);
}
