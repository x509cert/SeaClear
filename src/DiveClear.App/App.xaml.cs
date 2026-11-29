using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DiveClear.App;

public partial class App : Application
{
    private bool errorNoticeOpen;

    /// <summary>
    /// True when SeaClear itself started the process. A test host leaves it false, so an unexpected error still ends the
    /// run instead of being absorbed, and no confirmation dialog can stall it.
    /// </summary>
    internal static bool IsInteractive { get; set; } = Assembly.GetEntryAssembly() == typeof(App).Assembly;

    internal static string ErrorLogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SeaClear", "errors.log");

    private void Application_Startup(object sender, StartupEventArgs e)
    {
        DispatcherUnhandledException += OnUnexpectedError;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            if (IsInteractive)
                LogUnexpectedError(args.Exception);
        };
        var window = new MainWindow();
        window.ApplyStartupLayout();
        window.Show();
    }

    // An error that reaches the dispatcher would otherwise end the process, and with it queued background exports, the
    // undo history, and unsaved keyframes. Errors before the main window exists still end it.
    private void OnUnexpectedError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (!IsInteractive || MainWindow is not { IsLoaded: true } window)
            return;
        e.Handled = true;
        string? log = LogUnexpectedError(e.Exception);
        if (errorNoticeOpen)
            return;
        errorNoticeOpen = true;
        try
        {
            MessageBox.Show(window,
                "SeaClear ran into an unexpected error and kept running, so queued exports and your edits are not lost.\n\n"
                + $"{e.Exception.GetType().Name}: {e.Exception.Message}\n\n"
                + "If controls stay unavailable, finish any exports and restart SeaClear."
                + (log is null ? "" : $"\n\nDetails were added to:\n{log}"),
                "SeaClear", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { errorNoticeOpen = false; }
    }

    /// <summary>Appends the error to the local log and returns its path, or null when the log cannot be written.</summary>
    internal static string? LogUnexpectedError(Exception exception, string? path = null)
    {
        path ??= ErrorLogPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            // Start over rather than let a repeating error grow the file without limit.
            if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024)
                File.Delete(path);
            string version = typeof(App).Assembly.GetName().Version?.ToString() ?? "unknown";
            File.AppendAllText(path, $"{DateTime.UtcNow:O} SeaClear {version}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
            or ArgumentException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private void SliderThumb_PreviewMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        for (DependencyObject? parent = (DependencyObject)sender; parent != null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not Slider slider)
                continue;

            if (slider.IsEnabled)
            {
                AdjustmentControl? adjustment = null;
                for (DependencyObject? owner = slider; owner != null; owner = VisualTreeHelper.GetParent(owner))
                    if (owner is AdjustmentControl control)
                    {
                        adjustment = control;
                        break;
                    }
                if (adjustment is not null)
                    adjustment.ResetToNeutral();
                else
                    slider.SetCurrentValue(Slider.ValueProperty, 0.0);
                e.Handled = true;
            }
            return;
        }
    }
}
