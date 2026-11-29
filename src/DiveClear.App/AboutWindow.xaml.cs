using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Input;

namespace DiveClear.App;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = $"Version {AppVersion}";
        BuildTimeText.Text = $"Built {BuildTimeDisplay}";
    }

    internal static string AppVersion => ReadMetadata("SeaClearVersion")
        ?? typeof(AboutWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(AboutWindow).Assembly.GetName().Version?.ToString()
        ?? "Unknown";

    internal static string BuildTimeDisplay
    {
        get
        {
            string? raw = ReadMetadata("BuildTimestampUtc");
            if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var built))
                return $"{built.ToLocalTime():yyyy-MM-dd HH:mm:ss} ({built.ToUniversalTime():HH:mm:ss} UTC)";
            return "Unknown";
        }
    }

    private static string? ReadMetadata(string key) => typeof(AboutWindow).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(attribute => string.Equals(attribute.Key, key, StringComparison.Ordinal))
        ?.Value;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
