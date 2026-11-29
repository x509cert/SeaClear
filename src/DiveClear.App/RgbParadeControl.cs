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
    public static readonly DependencyProperty GhostSourceProperty = DependencyProperty.Register(
        nameof(GhostSource), typeof(BitmapSource), typeof(RgbParadeControl), new PropertyMetadata(null, GhostChanged));
    public static readonly DependencyProperty GhostVersionProperty = DependencyProperty.Register(
        nameof(GhostVersion), typeof(long), typeof(RgbParadeControl),
        new PropertyMetadata(-1L, (sender, _) => ((RgbParadeControl)sender).Request()));

    private static readonly Brush LabelBrush = Freeze(new SolidColorBrush(Color.FromRgb(158, 178, 190)));
    private static readonly Pen GridPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(65, 158, 178, 190)), 0.5));
    private static readonly Pen[] GhostPens =
    [
        Freeze(new Pen(new SolidColorBrush(Color.FromArgb(205, 255, 184, 190)), 1.25) { LineJoin = PenLineJoin.Round }),
        Freeze(new Pen(new SolidColorBrush(Color.FromArgb(205, 184, 245, 204)), 1.25) { LineJoin = PenLineJoin.Round }),
        Freeze(new Pen(new SolidColorBrush(Color.FromArgb(205, 190, 212, 255)), 1.25) { LineJoin = PenLineJoin.Round })
    ];
    // Ignore the darkest and brightest 0.5% of a column so stray pixels do not stretch the ghost outline.
    private const double GhostTrimFraction = 0.005;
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
    private static readonly double[] SmallLogs = Enumerable.Range(0, 257).Select(i => Math.Log(1.0 + i)).ToArray();
    private readonly DispatcherTimer clippingTimer;
    private readonly long[] clippingSince = new long[3];
    private readonly bool[] clippingLatched = new bool[3];
    private WriteableBitmap? trace;
    private byte[] pixels = [];
    private byte[] raster = [];
    private int[]? calculationBins;
    private int[]? displayedBins;
    private byte[] ghostPixels = [];
    private int[]? ghostBins;
    // Per channel and column: low then high level of the ghost's populated range, or -1 for an empty column.
    private short[]? ghostEnvelope;
    private short[]? displayedGhostEnvelope;
    private short[]? traceEnvelope;
    private short[]? cachedGhostEnvelope;
    // The ghost frame, version, and rotation that displayedGhostEnvelope was measured from.
    private BitmapSource? envelopeGhost;
    private long envelopeGhostVersion;
    private int envelopeGhostRotation;
    private double cachedGhostWidth, cachedGhostHeight;
    private StreamGeometry[]? cachedGhostGeometries;
    private double cachedClipWidth, cachedClipHeight;
    private RectangleGeometry? cachedClip;
    private readonly Dictionary<string, FormattedText> labels = new();
    private double labelDpi;
    private Rect warningInkBounds;
    private bool pending;
    private bool updating;
    private bool suspended;
    private int generation;
    internal RgbParade? Parade { get; private set; }
    internal BitmapSource? RenderedSource { get; private set; }
    internal BitmapSource? RenderedGhostSource { get; private set; }
    // False when the ghost's outline would only retrace the parade, such as with neutral corrections.
    internal bool GhostDrawn { get; private set; }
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

    /// <summary>Another frame, such as the original in side-by-side comparison, outlined over the parade.</summary>
    public BitmapSource? GhostSource
    {
        get => (BitmapSource?)GetValue(GhostSourceProperty);
        set => SetValue(GhostSourceProperty, value);
    }

    /// <summary>
    /// Advances whenever <see cref="GhostSource"/>'s pixels change. While it and the rotation stay the same, the ghost is
    /// not copied or analyzed again. Negative, the default, means unknown: the ghost is then analyzed on every update.
    /// </summary>
    public long GhostVersion
    {
        get => (long)GetValue(GhostVersionProperty);
        set => SetValue(GhostVersionProperty, value);
    }

    /// <summary>The outlined level range of a ghost column, or null without a ghost or samples there.</summary>
    internal (int Low, int High)? GhostRange(int channel, int column)
    {
        if ((uint)channel >= 3 || (uint)column >= RgbParade.Columns)
            throw new ArgumentOutOfRangeException(nameof(channel));
        if (displayedGhostEnvelope is not { } envelope)
            return null;
        int index = (channel * RgbParade.Columns + column) * 2;
        return envelope[index] < 0 ? null : (envelope[index], envelope[index + 1]);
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

    private static void GhostChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var control = (RgbParadeControl)sender;
        if (args.NewValue is null)
        {
            control.displayedGhostEnvelope = null;
            control.envelopeGhost = null;
            control.cachedGhostEnvelope = null;
            control.cachedGhostGeometries = null;
            control.RenderedGhostSource = null;
            control.GhostDrawn = false;
            control.InvalidateVisual();
        }
        control.Request();
    }

    private void Clear()
    {
        generation++;
        pending = false;
        trace = null;
        Parade = null;
        displayedGhostEnvelope = null;
        envelopeGhost = null;
        cachedGhostEnvelope = null;
        cachedGhostGeometries = null;
        RenderedGhostSource = null;
        GhostDrawn = false;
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
                BitmapSource? ghost = GhostSource is { } candidate && !ReferenceEquals(candidate, source) ? candidate : null;
                long ghostVersion = GhostVersion;
                // Slider edits change the trace but not the original behind the ghost, so its envelope is kept.
                bool reuseGhost = ghost is not null && ghostVersion >= 0 && displayedGhostEnvelope is not null
                    && ReferenceEquals(ghost, envelopeGhost) && ghostVersion == envelopeGhostVersion && rotation == envelopeGhostRotation;
                int ghostWidth = 0, ghostHeight = 0;
                if (ghost is not null && !reuseGhost)
                {
                    BitmapSource ghostInput = ghost.Format == PixelFormats.Bgra32
                        ? ghost : new FormatConvertedBitmap(ghost, PixelFormats.Bgra32, null, 0);
                    ghostWidth = ghostInput.PixelWidth;
                    ghostHeight = ghostInput.PixelHeight;
                    int ghostLength = checked(ghostWidth * ghostHeight * 4);
                    if (ghostPixels.Length != ghostLength)
                        ghostPixels = GC.AllocateUninitializedArray<byte>(ghostLength);
                    ghostInput.CopyPixels(ghostPixels, ghostWidth * 4, 0);
                    ghostBins ??= new int[3 * RgbParade.Columns * 256];
                    ghostEnvelope ??= new short[3 * RgbParade.Columns * 2];
                }
                if (ghost is not null)
                    traceEnvelope ??= new short[3 * RgbParade.Columns * 2];
                int[] bins = calculationBins;
                byte[] ghostBuffer = ghostPixels;
                int[]? ghostCounts = ghostBins;
                short[]? envelope = ghost is null ? null : reuseGhost ? displayedGhostEnvelope : ghostEnvelope;
                short[]? traced = traceEnvelope;
                var (result, ghostDiffers) = await Task.Run(() =>
                {
                    var parade = Calculate(pixels, width, height, bins, raster, rotation);
                    if (envelope is null)
                        return (parade, false);
                    if (!reuseGhost)
                        CalculateEnvelope(RgbParade.CalculateInto(ghostBuffer, ghostWidth, ghostHeight, ghostCounts!, rotation), envelope);
                    CalculateEnvelope(parade, traced!);
                    return (parade, !envelope.AsSpan().SequenceEqual(traced));
                });
                if (version != generation || !IsVisible)
                    continue;
                Parade = result;
                (displayedBins, calculationBins) = (calculationBins, displayedBins);
                if (envelope is null)
                    displayedGhostEnvelope = null;
                else if (!reuseGhost)
                {
                    (displayedGhostEnvelope, ghostEnvelope) = (envelope, displayedGhostEnvelope);
                    envelopeGhost = ghost;
                    envelopeGhostVersion = ghostVersion;
                    envelopeGhostRotation = rotation;
                }
                // A reused envelope is the same array with the same contents, so its outline geometry stays valid.
                if (!reuseGhost)
                {
                    cachedGhostEnvelope = null;
                    cachedGhostGeometries = null;
                }
                RenderedGhostSource = ghost;
                GhostDrawn = ghostDiffers;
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
                    double log = (uint)count < (uint)SmallLogs.Length ? SmallLogs[count] : Math.Log(1.0 + count);
                    double intensity = 0.2 + 0.8 * log / scale;
                    int offset = ((255 - level) * RasterWidth + channel * RgbParade.Columns + column) * 4;
                    raster[offset] = (byte)((channel == 2 ? 255 : 65) * intensity);
                    raster[offset + 1] = (byte)((channel == 1 ? 255 : 65) * intensity);
                    raster[offset + 2] = (byte)((channel == 0 ? 255 : 65) * intensity);
                    raster[offset + 3] = 255;
                }
    }

    internal const int RasterWidth = RgbParade.Columns * 3;

    /// <summary>Finds each column's trimmed low and high levels, the outline drawn for a ghost parade.</summary>
    internal static void CalculateEnvelope(RgbParade parade, short[] envelope)
    {
        for (int channel = 0; channel < 3; channel++)
            for (int column = 0; column < RgbParade.Columns; column++)
            {
                long total = 0;
                for (int level = 0; level < 256; level++)
                    total += parade[channel, column, level];
                int index = (channel * RgbParade.Columns + column) * 2;
                if (total == 0)
                {
                    envelope[index] = envelope[index + 1] = -1;
                    continue;
                }
                long trim = (long)(total * GhostTrimFraction);
                int low = 0, high = 255;
                for (long seen = 0; low < 255; low++)
                    if ((seen += parade[channel, column, low]) > trim)
                        break;
                for (long seen = 0; high > 0; high--)
                    if ((seen += parade[channel, column, high]) > trim)
                        break;
                envelope[index] = (short)low;
                envelope[index + 1] = (short)Math.Max(low, high);
            }
    }

    private void DrawGhost(DrawingContext context, Rect plot, short[] envelope)
    {
        if (cachedGhostGeometries is null || !ReferenceEquals(cachedGhostEnvelope, envelope)
            || cachedGhostWidth != plot.Width || cachedGhostHeight != plot.Height)
        {
            double columnWidth = plot.Width / RasterWidth, levelHeight = plot.Height / 256;
            double Top(int level) => plot.Top + (255 - level) * levelHeight;
            double Bottom(int level) => plot.Top + (256 - level) * levelHeight;
            var built = new StreamGeometry[3];
            for (int channel = 0; channel < 3; channel++)
            {
                var geometry = new StreamGeometry();
                using (var figures = geometry.Open())
                {
                    int column = 0;
                    while (column < RgbParade.Columns)
                    {
                        int first = (channel * RgbParade.Columns + column) * 2;
                        if (envelope[first] < 0)
                        {
                            column++;
                            continue;
                        }
                        int start = column;
                        while (column < RgbParade.Columns && envelope[(channel * RgbParade.Columns + column) * 2] >= 0)
                            column++;
                        // Trace the upper edge left to right, then the lower edge back, through column centers.
                        double X(int c) => plot.Left + (channel * RgbParade.Columns + c + 0.5) * columnWidth;
                        double left = plot.Left + (channel * RgbParade.Columns + start) * columnWidth;
                        double right = plot.Left + (channel * RgbParade.Columns + column) * columnWidth;
                        int Index(int c) => (channel * RgbParade.Columns + c) * 2;
                        figures.BeginFigure(new Point(left, Top(envelope[Index(start) + 1])), false, true);
                        for (int c = start; c < column; c++)
                            figures.LineTo(new Point(X(c), Top(envelope[Index(c) + 1])), true, true);
                        figures.LineTo(new Point(right, Top(envelope[Index(column - 1) + 1])), true, true);
                        figures.LineTo(new Point(right, Bottom(envelope[Index(column - 1)])), true, true);
                        for (int c = column - 1; c >= start; c--)
                            figures.LineTo(new Point(X(c), Bottom(envelope[Index(c)])), true, true);
                        figures.LineTo(new Point(left, Bottom(envelope[Index(start)])), true, true);
                    }
                }
                geometry.Freeze();
                built[channel] = geometry;
            }
            cachedGhostGeometries = built;
            cachedGhostEnvelope = envelope;
            cachedGhostWidth = plot.Width;
            cachedGhostHeight = plot.Height;
        }
        for (int channel = 0; channel < 3; channel++)
            context.DrawGeometry(null, GhostPens[channel], cachedGhostGeometries[channel]);
    }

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
        if (GhostDrawn && displayedGhostEnvelope is { } envelope)
        {
            if (cachedClip is null || cachedClipWidth != plot.Width || cachedClipHeight != plot.Height)
            {
                var clip = new RectangleGeometry(plot);
                clip.Freeze();
                cachedClip = clip;
                cachedClipWidth = plot.Width;
                cachedClipHeight = plot.Height;
            }
            context.PushClip(cachedClip);
            DrawGhost(context, plot, envelope);
            context.Pop();
        }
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
