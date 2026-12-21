using System.Windows;
using DiveClear.Core;

namespace DiveClear.App;

public partial class RestorationReviewWindow : Window
{
    private sealed record Row(string Label, string Value);

    internal RestorationReviewWindow(string fileName, RestorationPlan plan)
    {
        InitializeComponent();
        MediaName.Text = fileName;
        bool video = plan.Source.Video is not null;
        Summary.Text = video
            ? "OK replaces correction keyframes in the trimmed range. Rotation and trims stay unchanged."
            : "OK replaces the current photo correction. Rotation stays unchanged.";
        if (plan.Steps.Length == 0)
            StepsHeading.Visibility = Visibility.Collapsed;
        StepsList.ItemsSource = plan.Steps.Select((step, index) => new { Number = index + 1, Text = step.Trim() });
        SettingsList.ItemsSource = plan.Frames.Select(frame => new
        {
            Title = (video ? $"Source time  {TimeSpan.FromSeconds(frame.Seconds):hh\\:mm\\:ss\\.fff}" : "Photo")
                + (frame.Preset is null ? "" : $"  |  {frame.Preset}")
                + (frame.AutoRgb ? "  |  Auto RGB fitted" : ""),
            Rows = Describe(frame)
        });
    }

    private static IEnumerable<Row> Describe(RestorationFrame frame)
    {
        static string Percent(double value) => $"{value * 100:0.###}%";
        static string Toggle(bool value) => value ? "On" : "Off";
        static string Channels(double r, double g, double b) => $"R  {Percent(r)}     G  {Percent(g)}     B  {Percent(b)}";
        var s = frame.Settings;
        yield return new("Correction amount", Percent(s.Amount));
        yield return new("Color recovery", $"{Percent(s.Strength)}   |   {s.Water} water   |   Depth {s.DepthMeters:0.###} m ({DepthUnits.ToFeet(s.DepthMeters):0.#} ft)");
        yield return new("Dive light", $"{Percent(s.ArtificialLight)}   |   Subject distance {s.DistanceMeters:0.###} m");
        yield return new("Apply Red Filter", $"{Percent(s.RedReconstruction)}   |   Green share {Percent(s.EffectiveRedSourceGreen)}   |   Keep water blue: {Toggle(s.KeepWaterBlue)}");
        yield return new("Color", $"Warmth {Percent(s.Warmth)}   |   Tint {Percent(s.Tint)}   |   Saturation {Percent(s.Saturation)}");
        yield return new("Tone", $"{s.Exposure:0.###} EV   |   Contrast {Percent(s.Contrast)}   |   Haze reduction {Percent(s.Dehaze)}");
        yield return new("Lift shadows", Percent(s.LiftShadows));
        yield return new("RGB gain", Channels(s.RedGain, s.GreenGain, s.BlueGain));
        yield return new("RGB luminosity", Channels(s.RedLuminosity, s.GreenLuminosity, s.BlueLuminosity));
        yield return new("Protect highlights", Toggle(s.ProtectHighlights));
        if (!string.IsNullOrWhiteSpace(frame.NeutralTarget))
            yield return new("Manual step", $"Pick neutral: {frame.NeutralTarget}. OK uses the suggested gains without picking a point.");
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
