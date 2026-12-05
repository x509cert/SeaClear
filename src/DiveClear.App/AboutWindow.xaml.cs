using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace DiveClear.App;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = $"Version {AppVersion}";
        BuildTimeText.Text = $"Built {BuildTimeDisplay}";
        DiveSupportText.Text = DiveSupportTitles[DateTime.Now.Second % DiveSupportTitles.Length];
        DummyVenmoQr.Source = CreateDummyQr();
    }

    private static readonly string[] DiveSupportTitles =
    [
        "Help pay for my Nitrox",
        "Keep my tanks topped up",
        "Buy me a surface-interval snack",
        "Keep the bubbles coming",
        "Fuel the next dive",
        "Sponsor a little bottom time"
    ];

    private static DrawingImage CreateDummyQr()
    {
        const int size = 25, quietZone = 4;
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            context.DrawRectangle(Brushes.White, null, new Rect(0, 0, size + quietZone * 2, size + quietZone * 2));
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int finderX = x >= size - 8 ? x - (size - 7) : x;
                    int finderY = y >= size - 8 ? y - (size - 7) : y;
                    bool finder = (x < 8 && y < 8) || (x >= size - 8 && y < 8) || (x < 8 && y >= size - 8);
                    bool dark = finder
                        ? finderX is >= 0 and < 7 && finderY is >= 0 and < 7
                            && (finderX is 0 or 6 || finderY is 0 or 6 || (finderX is >= 2 and <= 4 && finderY is >= 2 and <= 4))
                        : ((x * 17 + y * 31 + x * y * 7) % 11) < 5;
                    if (dark)
                        context.DrawRectangle(Brushes.Black, null, new Rect(x + quietZone, y + quietZone, 1, 1));
                }
            }
        }
        drawing.Freeze();
        return new DrawingImage(drawing);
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
