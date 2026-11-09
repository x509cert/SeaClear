using System.Buffers;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DiveClear.Core;

namespace DiveClear.App;

public sealed class RgbParadeControl : FrameworkElement
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(BitmapSource), typeof(RgbParadeControl), new PropertyMetadata(null, RequestChanged));
    public static readonly DependencyProperty RotationDegreesProperty = DependencyProperty.Register(
        nameof(RotationDegrees), typeof(int), typeof(RgbParadeControl), new PropertyMetadata(0, RequestChanged),
        value => value is 0 or 90 or 180 or 270);

    private static readonly Brush LabelBrush = Freeze(new SolidColorBrush(Color.FromRgb(158, 178, 190)));
    private static readonly Pen GridPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(65, 158, 178, 190)), 0.5));
    private static readonly Typeface LabelFont = new("Segoe UI");
    private BitmapSource? trace;
    private bool pending;
    private bool updating;
    private int generation;
    internal RgbParade? Parade { get; private set; }
    internal BitmapSource? RenderedSource { get; private set; }
    internal string? LastError { get; private set; }
    internal bool IsUpdating => updating;

    public BitmapSource? Source
    {
        get => (BitmapSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public int RotationDegrees
    {
        get => (int)GetValue(RotationDegreesProperty);
        set => SetValue(RotationDegreesProperty, value);
    }

    public RgbParadeControl()
    {
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.LowQuality);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                Request();
            else
                Clear();
        };
        Unloaded += (_, _) => Clear();
    }

    private static void RequestChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var control = (RgbParadeControl)sender;
        if (args.Property == RotationDegreesProperty || args.NewValue is null)
            control.Clear();
        control.Request();
    }

    private void Clear()
    {
        generation++;
        pending = false;
        trace = null;
        Parade = null;
        RenderedSource = null;
        InvalidateVisual();
    }

    private void Request()
    {
        pending = Source is not null;
        if (pending && IsVisible && !updating)
            Update();
    }

    private async void Update()
    {
        updating = true;
        try
        {
            while (pending && IsVisible)
            {
                // Coalesce video frames and slider edits; scopes need not run at the decoder's frame rate.
                await Task.Delay(67);
                if (!IsVisible || Source is not { } source)
                    break;
                pending = false;
                int version = generation;
                int rotation = RotationDegrees;
                var input = source.IsFrozen ? source : (BitmapSource)source.GetCurrentValueAsFrozen();
                var result = await Task.Run(() => Calculate(input, rotation));
                if (version != generation || !IsVisible)
                    continue;
                Parade = result.Parade;
                trace = result.Trace;
                RenderedSource = source;
                LastError = null;
                InvalidateVisual();
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException
            or System.Runtime.InteropServices.COMException)
        {
            Clear();
            LastError = ex.Message;
        }
        finally
        {
            updating = false;
            if (pending && IsVisible)
                Update();
        }
    }

    private static (RgbParade Parade, BitmapSource Trace) Calculate(BitmapSource source, int rotation)
    {
        BitmapSource input = source.Format == PixelFormats.Bgra32
            ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int length = checked(input.PixelWidth * input.PixelHeight * 4);
        byte[] pixels = ArrayPool<byte>.Shared.Rent(length);
        const int rasterWidth = RgbParade.Columns * 3;
        byte[] raster = ArrayPool<byte>.Shared.Rent(rasterWidth * 256 * 4);
        try
        {
            input.CopyPixels(pixels, input.PixelWidth * 4, 0);
            var parade = RgbParade.Calculate(pixels.AsSpan(0, length), input.PixelWidth, input.PixelHeight, rotation);
            raster.AsSpan(0, rasterWidth * 256 * 4).Clear();
            double scale = Math.Log(1.0 + parade.PeakCount);
            for (int channel = 0; channel < 3; channel++)
                for (int column = 0; column < RgbParade.Columns; column++)
                    for (int level = 0; level < 256; level++)
                    {
                        int count = parade[channel, column, level];
                        if (count == 0)
                            continue;
                        double intensity = 0.2 + 0.8 * Math.Log(1.0 + count) / scale;
                        int offset = ((255 - level) * rasterWidth + channel * RgbParade.Columns + column) * 4;
                        raster[offset] = (byte)((channel == 2 ? 255 : 65) * intensity);
                        raster[offset + 1] = (byte)((channel == 1 ? 255 : 65) * intensity);
                        raster[offset + 2] = (byte)((channel == 0 ? 255 : 65) * intensity);
                        raster[offset + 3] = 255;
                    }
            var bitmap = BitmapSource.Create(rasterWidth, 256, 96, 96, PixelFormats.Bgra32, null, raster, rasterWidth * 4);
            bitmap.Freeze();
            return (parade, bitmap);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(pixels);
            ArrayPool<byte>.Shared.Return(raster);
        }
    }

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        if (ActualWidth <= 30 || ActualHeight <= 30)
            return;
        context.DrawRectangle(Brushes.Black, null, new Rect(RenderSize));
        var plot = new Rect(28, 8, ActualWidth - 29, ActualHeight - 28);
        if (trace is not null)
            context.DrawImage(trace, plot);
        for (int i = 0; i <= 4; i++)
        {
            double y = plot.Top + plot.Height * i / 4;
            context.DrawLine(GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            Text(context, (100 - i * 25).ToString(CultureInfo.InvariantCulture), 0, y - 6);
        }
        for (int channel = 0; channel < 3; channel++)
        {
            double x = plot.Left + channel * plot.Width / 3;
            if (channel > 0)
                context.DrawLine(GridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            Text(context, channel == 0 ? "R" : channel == 1 ? "G" : "B", x + plot.Width / 6 - 4, plot.Bottom + 3);
        }
        if (LastError is not null)
            Text(context, "Scope unavailable", plot.Left + 8, plot.Top + 8);
    }

    private void Text(DrawingContext context, string value, double x, double y)
        => context.DrawText(new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            LabelFont, 10, LabelBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip), new Point(x, y));

    private static T Freeze<T>(T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }
}
