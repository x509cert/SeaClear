using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace DiveClear.App;

public partial class DiagnosticsWindow : Window
{
    private readonly RuntimeDiagnostics diagnostics = new();
    private readonly DispatcherTimer timer;
    internal bool IsSampling => timer.IsEnabled;

    public DiagnosticsWindow()
    {
        InitializeComponent();
        CommandBindings.Add(new CommandBinding(MainWindow.DiagnosticsCommand, (_, _) => Close()));
        timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += Refresh;
        Closed += (_, _) =>
        {
            timer.Stop();
            timer.Tick -= Refresh;
            diagnostics.Dispose();
        };
        DiagnosticsText.Text = diagnostics.Sample();
        timer.Start();
    }

    private void Refresh(object? sender, EventArgs e)
    {
        int selectionStart = DiagnosticsText.SelectionStart;
        int selectionLength = DiagnosticsText.SelectionLength;
        double verticalOffset = DiagnosticsText.VerticalOffset;
        double horizontalOffset = DiagnosticsText.HorizontalOffset;
        DiagnosticsText.Text = diagnostics.Sample();
        selectionStart = Math.Min(selectionStart, DiagnosticsText.Text.Length);
        DiagnosticsText.Select(selectionStart, Math.Min(selectionLength, DiagnosticsText.Text.Length - selectionStart));
        DiagnosticsText.ScrollToVerticalOffset(verticalOffset);
        DiagnosticsText.ScrollToHorizontalOffset(horizontalOffset);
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
