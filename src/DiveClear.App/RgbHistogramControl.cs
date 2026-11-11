using System.Windows;
using System.Windows.Media;
using DiveClear.Core;

namespace DiveClear.App;

public sealed class RgbHistogramControl : FrameworkElement
{
    public static readonly DependencyProperty HistogramProperty = DependencyProperty.Register(
        nameof(Histogram), typeof(RgbHistogram), typeof(RgbHistogramControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty UseLogarithmicScaleProperty = DependencyProperty.Register(
        nameof(UseLogarithmicScale), typeof(bool), typeof(RgbHistogramControl),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty UseSmoothingProperty = DependencyProperty.Register(
        nameof(UseSmoothing), typeof(bool), typeof(RgbHistogramControl),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Brush BackgroundBrush = MakeBrush(255, 12, 23, 31);
    private static readonly Pen GridPen = MakePen(45, 114, 148, 166, 0.5);
    private static readonly Brush RedFill = MakeBrush(48, 255, 106, 117);
    private static readonly Brush GreenFill = MakeBrush(48, 85, 221, 152);
    private static readonly Brush BlueFill = MakeBrush(48, 97, 168, 255);
    private static readonly Pen RedPen = MakePen(255, 255, 106, 117, 1.25);
    private static readonly Pen GreenPen = MakePen(255, 85, 221, 152, 1.25);
    private static readonly Pen BluePen = MakePen(255, 97, 168, 255, 1.25);

    public RgbHistogram? Histogram
    {
        get => (RgbHistogram?)GetValue(HistogramProperty);
        set => SetValue(HistogramProperty, value);
    }

    public bool UseLogarithmicScale
    {
        get => (bool)GetValue(UseLogarithmicScaleProperty);
        set => SetValue(UseLogarithmicScaleProperty, value);
    }

    public bool UseSmoothing
    {
        get => (bool)GetValue(UseSmoothingProperty);
        set => SetValue(UseSmoothingProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        double width = ActualWidth, height = ActualHeight;
        if (width <= 0 || height <= 0)
            return;
        drawingContext.DrawRectangle(BackgroundBrush, null, new Rect(0, 0, width, height));
        for (int i = 1; i < 4; i++)
        {
            drawingContext.DrawLine(GridPen, new Point(width * i / 4, 0), new Point(width * i / 4, height));
            drawingContext.DrawLine(GridPen, new Point(0, height * i / 4), new Point(width, height * i / 4));
        }
        if (Histogram is not { PeakCount: > 0 } histogram)
            return;
        drawingContext.PushClip(new RectangleGeometry(new Rect(0, 0, width, height)));
        double scale = UseLogarithmicScale ? Math.Log(1.0 + histogram.PeakCount) : histogram.PeakCount;
        DrawChannel(drawingContext, histogram.Blue, scale, UseLogarithmicScale, UseSmoothing, BlueFill, BluePen, width, height);
        DrawChannel(drawingContext, histogram.Green, scale, UseLogarithmicScale, UseSmoothing, GreenFill, GreenPen, width, height);
        DrawChannel(drawingContext, histogram.Red, scale, UseLogarithmicScale, UseSmoothing, RedFill, RedPen, width, height);
        drawingContext.Pop();
    }

    internal static double GetDisplayCount(IReadOnlyList<int> bins, int index, bool smoothing)
    {
        // Keep clipping endpoints exact; smooth only the displayed interior bins.
        if (!smoothing || index == 0 || index == bins.Count - 1)
            return bins[index];
        ReadOnlySpan<int> weights = [1, 4, 6, 4, 1];
        double total = 0;
        int weight = 0;
        for (int offset = -2; offset <= 2; offset++)
        {
            int neighbor = index + offset;
            if (neighbor < 0 || neighbor >= bins.Count)
                continue;
            int contribution = weights[offset + 2];
            total += (double)bins[neighbor] * contribution;
            weight += contribution;
        }
        return total / weight;
    }

    private static void DrawChannel(DrawingContext context, IReadOnlyList<int> bins, double scale, bool logarithmic, bool smoothing,
        Brush fill, Pen pen, double width, double height)
    {
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new Point(0, height), isFilled: true, isClosed: true);
            for (int i = 0; i < bins.Count; i++)
            {
                double count = GetDisplayCount(bins, i, smoothing);
                if (logarithmic)
                    count = Math.Log(1.0 + count);
                path.LineTo(new Point(i * width / 255, height - count / scale * (height - 2)),
                    isStroked: true, isSmoothJoin: false);
            }
            path.LineTo(new Point(width, height), isStroked: true, isSmoothJoin: false);
        }
        geometry.Freeze();
        context.DrawGeometry(fill, pen, geometry);
    }

    private static Brush MakeBrush(byte alpha, byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, red, green, blue));
        brush.Freeze();
        return brush;
    }

    private static Pen MakePen(byte alpha, byte red, byte green, byte blue, double thickness)
    {
        var pen = new Pen(MakeBrush(alpha, red, green, blue), thickness);
        pen.Freeze();
        return pen;
    }
}
