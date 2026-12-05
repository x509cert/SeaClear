using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DiveClear.App;

public partial class DiagnosticsWindow : Window
{
    private readonly RuntimeDiagnostics diagnostics = new();
    private readonly GpuDiagnostics gpu = new();
    private readonly DispatcherTimer timer;
    private readonly EditorViewModel? editor;
    private bool closed;
    internal bool IsSampling => timer.IsEnabled;
    internal Task GpuSamplingCompletion => gpu.Completion;
    internal Task HardwareDetectionTask { get; }
    internal DiagnosticsHistory History { get; } = new();

    public DiagnosticsWindow() : this(null) { }

    public DiagnosticsWindow(EditorViewModel? editor)
    {
        this.editor = editor;
        InitializeComponent();
        MeasuredChangesPanel.DataContext = editor;
        MeasuredChangesPanel.Visibility = editor is null ? Visibility.Collapsed : Visibility.Visible;
        CpuUtilizationGraph.History = MemoryGraph.History = AllocationGraph.History = CollectionGraph.History
            = GpuMemoryGraph.History = GpuUtilizationGraph.History = GpuEnginesGraph.History = History;
        CommandBindings.Add(new CommandBinding(MainWindow.DiagnosticsCommand, (_, _) => Close()));
        timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += Refresh;
        Closed += (_, _) =>
        {
            closed = true;
            timer.Stop();
            timer.Tick -= Refresh;
            diagnostics.Dispose();
            gpu.Dispose();
        };
        Sample();
        timer.Start();
        HardwareDetectionTask = PopulateHardwareAsync();
    }

    private async Task PopulateHardwareAsync()
    {
        var summary = await HardwareCapabilities.DetectAsync();
        if (closed)
            return;
        RenderingHardwareTitle.Text = summary.Title;
        RenderingHardwareDetails.Text = summary.Details;
        var brush = new SolidColorBrush(summary.Mode switch
        {
            HardwareAccelerationMode.GpuFullFp64 => Color.FromRgb(0x4D, 0xDC, 0xC3),
            HardwareAccelerationMode.GpuVideoOnly => Color.FromRgb(0x7F, 0xD4, 0xFF),
            _ => Color.FromRgb(0xF6, 0xC7, 0x61)
        });
        brush.Freeze();
        RenderingHardwareTitle.Foreground = brush;
    }

    private void Refresh(object? sender, EventArgs e)
    {
        int selectionStart = DiagnosticsText.SelectionStart;
        int selectionLength = DiagnosticsText.SelectionLength;
        double verticalOffset = DiagnosticsText.VerticalOffset;
        double horizontalOffset = DiagnosticsText.HorizontalOffset;
        Sample();
        selectionStart = Math.Min(selectionStart, DiagnosticsText.Text.Length);
        DiagnosticsText.Select(selectionStart, Math.Min(selectionLength, DiagnosticsText.Text.Length - selectionStart));
        DiagnosticsText.ScrollToVerticalOffset(verticalOffset);
        DiagnosticsText.ScrollToHorizontalOffset(horizontalOffset);
    }

    private void Sample()
    {
        var gpuSample = gpu.Latest;
        GpuSummary.Text = gpuSample.Summary;
        DiagnosticsText.Text = diagnostics.Sample() + Environment.NewLine + gpuSample.Describe()
            + (editor is null ? "" : Environment.NewLine + editor.PlaybackDiagnostics.Describe());
        CpuSummary.Text = diagnostics.CpuSummary;
        var sample = diagnostics.Latest with
        {
            Gpu = gpuSample.Timestamp != 0 && Stopwatch.GetElapsedTime(gpuSample.Timestamp).TotalSeconds <= 3 ? gpuSample : null
        };
        History.Add(sample);
        CollectionSummary.Text = $"GC collections since last sample: Gen 0 +{sample.Gen0Collections} / Gen 1 +{sample.Gen1Collections} / Gen 2 +{sample.Gen2Collections}"
            + (sample.PauseMilliseconds is double pause ? $" | pause {pause:F1} ms" : " | collecting baseline");
        CpuUtilizationGraph.InvalidateVisual();
        MemoryGraph.InvalidateVisual();
        AllocationGraph.InvalidateVisual();
        CollectionGraph.InvalidateVisual();
        GpuMemoryGraph.InvalidateVisual();
        GpuUtilizationGraph.InvalidateVisual();
        GpuEnginesGraph.InvalidateVisual();
    }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (e.IsRepeat && Keyboard.Modifiers == ModifierKeys.Alt && (e.Key == Key.D || e.SystemKey == Key.D))
            e.Handled = true;
    }
}
