using System.Windows;
using System.Windows.Media.Imaging;
using DiveClear.Core;

namespace DiveClear.App;

public partial class RecoveryWindow : Window
{
    internal sealed record Choice(string Name, CorrectionSettings Settings, BitmapSource Preview);
    internal Choice? Selection { get; private set; }

    internal RecoveryWindow(PhotoFrame frame, CorrectionSettings current, int rotation)
    {
        InitializeComponent();
        var cancellation = new CancellationTokenSource();
        Closed += (_, _) =>
        {
            cancellation.Cancel();
            cancellation.Dispose();
        };
        Loaded += async (_, _) =>
        {
            var token = cancellation.Token;
            try
            {
                var options = await Task.Run(() => Compare(frame, current, rotation, token), token);
                if (!token.IsCancellationRequested)
                {
                    Progress.Visibility = Visibility.Collapsed;
                    Choices.ItemsSource = options;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or OutOfMemoryException)
            {
                Progress.Text = $"Could not compare corrections: {ex.Message}";
            }
        };
    }

    internal static Choice[] Compare(PhotoFrame frame, CorrectionSettings current, int rotation, CancellationToken token)
    {
        var start = CorrectionSettings.Neutral with { DepthMeters = current.DepthMeters, Water = current.Water };
        return
        [
            Render("Auto RGB", start),
            Render("Gentle red", start with { RedReconstruction = 0.35 }),
            Render("Stronger red · Keep water blue", start with { RedReconstruction = 0.8, KeepWaterBlue = true }),
            Render("Black and white", start with { Saturation = -1 })
        ];

        Choice Render(string name, CorrectionSettings preset)
        {
            var fitted = ColorProcessor.AutoFitRgb(frame.Pixels, frame.Width, frame.Height, preset, token);
            return new(name, fitted, PhotoService.Correct(frame, fitted, token).ToBitmap(rotation));
        }
    }

    private void Choose_Click(object sender, RoutedEventArgs e)
    {
        Selection = (Choice)((FrameworkElement)sender).DataContext;
        DialogResult = true;
    }
}
