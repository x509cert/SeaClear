using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DiveClear.Core;

namespace DiveClear.App;

public sealed class RgbParadeControl : FrameworkElement
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(BitmapSource), typeof(RgbParadeControl), new PropertyMetadata(null, RequestChanged));
    public static readonly DependencyProperty RotationDegreesProperty = DependencyProperty.Register(
        nameof(RotationDegrees), typeof(int), typeof(RgbParadeControl), new PropertyMetadata(0, RequestChanged),
        value => value is 0 or 90 or 180 or 270);
    public static readonly DependencyProperty FrameVersionProperty = DependencyProperty.Register(
        nameof(FrameVersion), typeof(long), typeof(RgbParadeControl), new PropertyMetadata(0L, RequestChanged));
    public static readonly DependencyProperty ProtectHighlightsProperty = DependencyProperty.Register(
        nameof(ProtectHighlights), typeof(bool), typeof(RgbParadeControl), new PropertyMetadata(false, RequestChanged));

    private static readonly Brush LabelBrush = Freeze(new SolidColorBrush(Color.FromRgb(158, 178, 190)));
    private static readonly Pen GridPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(65, 158, 178, 190)), 0.5));
    private static readonly Typeface LabelFont = new("Segoe UI");
    private static readonly Typeface WarningFont = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly DependencyProperty[] ClippingOpacityProperties = new[] { "Red", "Green", "Blue" }
        .Select(channel => DependencyProperty.Register(channel + "ClippingOpacity", typeof(double), typeof(RgbParadeControl),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender))).ToArray();
    private static readonly DoubleAnimation ClippingFade = Freeze(new DoubleAnimation(1, 0, TimeSpan.FromSeconds(0.5))
    {
        FillBehavior = FillBehavior.HoldEnd
    });
    // Warn above the protected rendering of linear white, without mistaking Auto RGB's normal target for overexposure.
    private static readonly int ProtectedClippingLevel = Math.Min(255,
        ColorProcessor.Process([255, 255, 255, 255], 1, 1, CorrectionSettings.Neutral with { ProtectHighlights = true })[0] + 1);
    private readonly DispatcherTimer clippingTimer;
    private readonly long[] clippingSince = new long[3];
    private readonly bool[] clippingLatched = new bool[3];
    private WriteableBitmap? trace;
    private byte[] pixels = [];
    private byte[] raster = [];
    private int[]? calculationBins;
    private int[]? displayedBins;
    private readonly Dictionary<string, FormattedText> labels = new();
    private double labelDpi;
    private Rect warningInkBounds;
    private bool pending;
    private bool updating;
    private bool suspended;
    private int generation;
    internal RgbParade? Parade { get; private set; }
    internal BitmapSource? RenderedSource { get; private set; }
    internal long RenderedVersion { get; private set; }
    internal string? LastError { get; private set; }
    internal bool IsUpdating => updating;
    // Set while another window hides this scope; keeps the last trace and resumes on release.
    internal bool Suspended
    {
        get => suspended;
        set
        {
            if (suspended == value)
                return;
            suspended = value;
            if (value)
                ResetClippingWarnings();
            else
                Request();
        }
    }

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

    public long FrameVersion
    {
        get => (long)GetValue(FrameVersionProperty);
        set => SetValue(FrameVersionProperty, value);
    }

    public bool ProtectHighlights
    {
        get => (bool)GetValue(ProtectHighlightsProperty);
        set => SetValue(ProtectHighlightsProperty, value);
    }

    public RgbParadeControl()
    {
        clippingTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(50) };
        clippingTimer.Tick += CheckClippingWarnings;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.LowQuality);
        IsHitTestVisible = false;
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
        else if (args.Property == SourceProperty && !ReferenceEquals(args.OldValue, args.NewValue)
            || args.Property == ProtectHighlightsProperty)
            control.ResetClippingWarnings();
        control.Request();
    }

    private void Clear()
    {
        generation++;
        pending = false;
        trace = null;
        Parade = null;
        RenderedSource = null;
        RenderedVersion = -1;
        ResetClippingWarnings();
        InvalidateVisual();
    }

    private void Request()
    {
        pending = Source is not null;
        if (pending && IsVisible && !updating && !suspended)
            Update();
    }

    private async void Update()
    {
        updating = true;
        try
        {
            while (pending && IsVisible && !suspended)
            {
                // Coalesce video frames and slider edits; scopes need not run at the decoder's frame rate.
                await Task.Delay(67);
                if (!IsVisible || suspended || Source is not { } source)
                    break;
                pending = false;
                int version = generation;
                long frameVersion = FrameVersion;
                int rotation = RotationDegrees;
                BitmapSource input = source.Format == PixelFormats.Bgra32
                    ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
                int width = input.PixelWidth, height = input.PixelHeight;
                int length = checked(width * height * 4);
                if (pixels.Length != length)
                    pixels = GC.AllocateUninitializedArray<byte>(length);
                if (raster.Length == 0)
                    raster = new byte[RgbParade.Columns * 3 * 256 * 4];
                calculationBins ??= new int[3 * RgbParade.Columns * 256];
                // Snapshot on the UI thread; the worker never touches a live WriteableBitmap.
                input.CopyPixels(pixels, width * 4, 0);
                var result = await Task.Run(() => Calculate(pixels, width, height, calculationBins, raster, rotation));
                if (version != generation || !IsVisible)
                    continue;
                Parade = result;
                (displayedBins, calculationBins) = (calculationBins, displayedBins);
                const int rasterWidth = RgbParade.Columns * 3;
                trace ??= new WriteableBitmap(rasterWidth, 256, 96, 96, PixelFormats.Bgra32, null);
                trace.WritePixels(new Int32Rect(0, 0, rasterWidth, 256), raster, rasterWidth * 4, 0);
                RenderedSource = source;
                RenderedVersion = frameVersion;
                LastError = null;
                UpdateClippingWarnings(result);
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
            if (pending && IsVisible && !suspended)
                Update();
        }
    }

    private static RgbParade Calculate(byte[] pixels, int width, int height, int[] bins, byte[] raster, int rotation)
    {
        var parade = RgbParade.CalculateInto(pixels, width, height, bins, rotation);
        Rasterize(parade, raster);
        return parade;
    }

    /// <summary>Draws the parade into a <see cref="RasterWidth"/> x 256 BGRA32 buffer, level 255 at the top.</summary>
    internal static void Rasterize(RgbParade parade, byte[] raster)
    {
        Array.Clear(raster);
        double scale = Math.Log(1.0 + parade.PeakCount);
        for (int channel = 0; channel < 3; channel++)
            for (int column = 0; column < RgbParade.Columns; column++)
                for (int level = 0; level < 256; level++)
                {
                    int count = parade[channel, column, level];
                    if (count == 0)
                        continue;
                    double intensity = 0.2 + 0.8 * Math.Log(1.0 + count) / scale;
                    int offset = ((255 - level) * RasterWidth + channel * RgbParade.Columns + column) * 4;
                    raster[offset] = (byte)((channel == 2 ? 255 : 65) * intensity);
                    raster[offset + 1] = (byte)((channel == 1 ? 255 : 65) * intensity);
                    raster[offset + 2] = (byte)((channel == 0 ? 255 : 65) * intensity);
                    raster[offset + 3] = 255;
                }
    }

    internal const int RasterWidth = RgbParade.Columns * 3;

    internal double ClippingWarningOpacity(int channel) => (double)GetValue(ClippingOpacityProperties[channel]);

    private void UpdateClippingWarnings(RgbParade parade)
    {
        if (suspended)
            return;
        long now = Stopwatch.GetTimestamp();
        int ceiling = ProtectHighlights ? ProtectedClippingLevel : 255;
        for (int channel = 0; channel < 3; channel++)
        {
            long clipped = 0;
            for (int column = 0; column < RgbParade.Columns; column++)
                for (int level = ceiling; level < 256; level++)
                    clipped += parade[channel, column, level];
            if (parade.SampleCount > 0 && clipped * 100 >= parade.SampleCount)
            {
                if (!clippingLatched[channel] && clippingSince[channel] == 0)
                    clippingSince[channel] = now;
            }
            else
            {
                clippingSince[channel] = 0;
                if (clippingLatched[channel])
                {
                    clippingLatched[channel] = false;
                    BeginAnimation(ClippingOpacityProperties[channel], ClippingFade);
                }
            }
        }
        if (clippingSince.Any(start => start != 0))
            clippingTimer.Start();
        else
            clippingTimer.Stop();
    }

    private void CheckClippingWarnings(object? sender, EventArgs e)
    {
        if (!IsVisible || suspended || Source is null)
        {
            ResetClippingWarnings();
            return;
        }
        for (int channel = 0; channel < 3; channel++)
        {
            if (clippingSince[channel] == 0 || Stopwatch.GetElapsedTime(clippingSince[channel]).TotalMilliseconds < 200)
                continue;
            clippingSince[channel] = 0;
            clippingLatched[channel] = true;
            BeginAnimation(ClippingOpacityProperties[channel], null);
            SetValue(ClippingOpacityProperties[channel], 1d);
        }
        if (clippingSince.All(start => start == 0))
            clippingTimer.Stop();
    }

    private void ResetClippingWarnings()
    {
        clippingTimer.Stop();
        Array.Clear(clippingSince);
        Array.Clear(clippingLatched);
        foreach (var property in ClippingOpacityProperties)
        {
            BeginAnimation(property, null);
            SetValue(property, 0d);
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
            double warningOpacity = ClippingWarningOpacity(channel);
            if (warningOpacity > 0)
            {
                context.PushOpacity(warningOpacity);
                Text(context, "!", x + plot.Width / 6, plot.Top, warning: true);
                context.Pop();
            }
        }
        if (LastError is not null)
            Text(context, "Scope unavailable", plot.Left + 8, plot.Top + 8);
    }

    private void Text(DrawingContext context, string value, double x, double y, bool warning = false)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (labelDpi != dpi)
        {
            labels.Clear();
            labelDpi = dpi;
        }
        if (!labels.TryGetValue(value, out var text))
        {
            text = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                warning ? WarningFont : LabelFont, warning ? 22 : 10, warning ? Brushes.White : LabelBrush, dpi);
            labels.Add(value, text);
            if (warning)
                warningInkBounds = text.BuildGeometry(new Point()).Bounds;
        }
        if (warning)
        {
            x -= warningInkBounds.Left + warningInkBounds.Width / 2;
            y -= warningInkBounds.Top + warningInkBounds.Height / 2;
        }
        context.DrawText(text, new Point(x, y));
    }

    private static T Freeze<T>(T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }
}
