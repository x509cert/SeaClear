using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace DiveClear.App;

public enum DiagnosticsGraphKind { CpuUtilization, Memory, Allocations, Collections, GpuMemory, GpuUtilization, GpuEngines }

public sealed class DiagnosticsGraph : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(DiagnosticsGraphKind), typeof(DiagnosticsGraph),
        new FrameworkPropertyMetadata(DiagnosticsGraphKind.Memory, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly Brush BackgroundBrush = MakeBrush("#14212A");
    private static readonly Brush LabelBrush = MakeBrush("#9EB2BE");
    private static readonly Pen GridPen = MakePen("#293C48");
    private static readonly Pen[] SeriesPens =
    [
        MakePen("#61A8FF"), MakePen("#B697FF"), MakePen("#55DD98"),
        MakePen("#F6C761"), MakePen("#FF6A75"), MakePen("#4DDCC3")
    ];
    private static readonly Typeface Typeface = new("Segoe UI");
    private static readonly string[] EngineTypes = ["3D", "Compute", "Copy", "VideoDecode", "VideoEncode"];
    internal DiagnosticsHistory? History { get; set; }

    public DiagnosticsGraphKind Kind
    {
        get => (DiagnosticsGraphKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        double width = ActualWidth, height = ActualHeight;
        if (width <= 0 || height <= 0)
            return;
        context.DrawRectangle(BackgroundBrush, null, new Rect(0, 0, width, height));
        var plot = new Rect(64, 8, Math.Max(0, width - 76), Math.Max(0, height - 30));
        if (plot.Width <= 0 || plot.Height <= 0 || History is not { Count: > 0 } history)
            return;
        bool percentage = Kind is DiagnosticsGraphKind.CpuUtilization or DiagnosticsGraphKind.GpuUtilization or DiagnosticsGraphKind.GpuEngines;
        double peak = percentage ? 100 : 1;
        int seriesCount = Kind switch
        {
            DiagnosticsGraphKind.Memory or DiagnosticsGraphKind.GpuEngines => 6,
            DiagnosticsGraphKind.GpuMemory => 4,
            DiagnosticsGraphKind.CpuUtilization or DiagnosticsGraphKind.GpuUtilization => 2,
            DiagnosticsGraphKind.Allocations => 1,
            _ => 3
        };
        bool hasData = false;
        for (int i = 0; i < history.Count; i++)
            for (int series = 0; series < seriesCount; series++)
                if (Value(history[i], series) is double value)
                {
                    hasData = true;
                    if (!percentage)
                        peak = Math.Max(peak, value);
                }
        if (!percentage)
            peak = Math.Ceiling(peak * 1.1);
        long latest = history[history.Count - 1].Timestamp;
        for (int i = 0; i <= 4; i++)
        {
            double y = plot.Top + plot.Height * i / 4;
            context.DrawLine(GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            if (Kind != DiagnosticsGraphKind.Collections)
                Label(context, (peak * (4 - i) / 4).ToString("0.#", CultureInfo.CurrentCulture), new Point(2, y - 7));
            double x = plot.Left + plot.Width * i / 4;
            context.DrawLine(GridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
        }
        Label(context, "-5 min", new Point(plot.Left, plot.Bottom + 2));
        Label(context, "-2.5 min", new Point(plot.Left + plot.Width / 2 - 22, plot.Bottom + 2));
        Label(context, "now", new Point(plot.Right - 24, plot.Bottom + 2));
        if (!hasData && Kind == DiagnosticsGraphKind.CpuUtilization)
            Label(context, "Collecting CPU baseline", new Point(plot.Left + 4, plot.Top + 8));
        else if (!hasData && Kind is DiagnosticsGraphKind.GpuMemory or DiagnosticsGraphKind.GpuUtilization or DiagnosticsGraphKind.GpuEngines)
            Label(context, "GPU data unavailable / collecting baseline", new Point(plot.Left + 4, plot.Top + 8));
        if (Kind == DiagnosticsGraphKind.Collections)
        {
            for (int generation = 0; generation < 3; generation++)
            {
                double laneHeight = plot.Height / 3, bottom = plot.Top + laneHeight * (generation + 1);
                var pen = SeriesPens[generation == 0 ? 0 : generation == 1 ? 3 : 4];
                Label(context, $"Gen {generation}", new Point(2, bottom - laneHeight / 2 - 7));
                for (int i = 0; i < history.Count; i++)
                {
                    double count = Value(history[i], generation) ?? 0;
                    if (count <= 0)
                        continue;
                    double barHeight = Math.Max(2, (laneHeight - 3) * count / peak);
                    context.DrawLine(pen, new Point(X(history[i]), bottom - 1), new Point(X(history[i]), bottom - barHeight));
                }
            }
            return;
        }
        for (int series = 0; series < seriesCount; series++)
        {
            var geometry = new StreamGeometry();
            using (var path = geometry.Open())
            {
                bool started = false;
                for (int i = 0; i < history.Count; i++)
                {
                    if (Value(history[i], series) is not double value)
                    {
                        started = false;
                        continue;
                    }
                    var point = new Point(X(history[i]), plot.Bottom - value / peak * plot.Height);
                    if (!started)
                    {
                        path.BeginFigure(point, isFilled: false, isClosed: false);
                        started = true;
                    }
                    else
                        path.LineTo(point, isStroked: true, isSmoothJoin: false);
                    if (i == history.Count - 1)
                        context.DrawEllipse(SeriesPens[series].Brush, null, point, 2, 2);
                }
            }
            geometry.Freeze();
            context.DrawGeometry(null, SeriesPens[series], geometry);
        }
        double X(RuntimeSample sample) => plot.Right - Stopwatch.GetElapsedTime(sample.Timestamp, latest).TotalSeconds
            / DiagnosticsHistory.DurationSeconds * plot.Width;
    }

    private double? Value(RuntimeSample sample, int series) => Kind switch
    {
        DiagnosticsGraphKind.CpuUtilization => series == 0 ? sample.ProcessCpuPercent : sample.SystemCpuPercent,
        DiagnosticsGraphKind.Allocations => sample.AllocationMiBPerSecond,
        DiagnosticsGraphKind.GpuMemory => (series switch
        {
            0 => sample.Gpu?.ProcessDedicatedBytes,
            1 => sample.Gpu?.ProcessSharedBytes,
            2 => sample.Gpu?.SystemDedicatedBytes,
            _ => sample.Gpu?.SystemSharedBytes
        }) / 1048576.0,
        DiagnosticsGraphKind.GpuUtilization => series == 0 ? sample.Gpu?.ProcessEngines?.BusiestPercent : sample.Gpu?.SystemEngines?.BusiestPercent,
        DiagnosticsGraphKind.GpuEngines => EngineValue(sample.Gpu, series),
        DiagnosticsGraphKind.Collections => series switch
        {
            0 => sample.Gen0Collections,
            1 => sample.Gen1Collections,
            _ => sample.Gen2Collections
        },
        _ => (series switch
        {
            0 => sample.WorkingSetBytes,
            1 => sample.PrivateBytes,
            2 => sample.ManagedBytes,
            3 => sample.CommittedBytes,
            4 => sample.LargeObjectBytes,
            _ => sample.PinnedObjectBytes
        }) / 1048576.0
    };

    private static double? EngineValue(GpuSnapshot? gpu, int series)
    {
        if (gpu?.SystemEngines is not { } engines)
            return null;
        return engines.ByType.Where(pair => series < EngineTypes.Length
                ? pair.Key.StartsWith(EngineTypes[series], StringComparison.OrdinalIgnoreCase)
                : !EngineTypes.Any(type => pair.Key.StartsWith(type, StringComparison.OrdinalIgnoreCase)))
            .Select(pair => pair.Value).DefaultIfEmpty().Max();
    }

    private void Label(DrawingContext context, string value, Point point)
        => context.DrawText(new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Typeface, 10, LabelBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip), point);

    private static Brush MakeBrush(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    private static Pen MakePen(string color)
    {
        var pen = new Pen(MakeBrush(color), 1.5);
        pen.Freeze();
        return pen;
    }
}
