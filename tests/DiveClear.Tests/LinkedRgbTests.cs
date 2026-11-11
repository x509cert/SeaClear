using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DiveClear.App;
using DiveClear.Core;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static Slider LinkedRgbSlider(MainWindow window, string label)
        => FindVisuals<Slider>(FindVisuals<AdjustmentControl>(window.FloatingAdjustmentsWindow ?? window)
            .Single(control => control.Label == label)).Single();

    private static CheckBox RgbLinkOption(MainWindow window, bool luminosity)
        => FindVisuals<CheckBox>(window.FloatingAdjustmentsWindow ?? window).Single(control =>
            System.Windows.Automation.AutomationProperties.GetAutomationId(control)
                == (luminosity ? "LinkRgbLuminosity" : "LinkRgbGains"));

    private static void CheckLinkedRgb(MainWindow window, bool luminosity, double red, double green, double blue)
    {
        var editor = window.Editor;
        double[] model = luminosity
            ? [editor.RedLuminosity, editor.GreenLuminosity, editor.BlueLuminosity]
            : [editor.RedGain, editor.GreenGain, editor.BlueGain];
        string[] labels = luminosity
            ? ["Red luminosity (%)", "Green luminosity (%)", "Blue luminosity (%)"]
            : ["Red (%)", "Green (%)", "Blue (%)"];
        double[] expected = [red, green, blue];
        for (int i = 0; i < 3; i++)
            Check(Math.Abs(model[i] - expected[i]) < 0.00000001
                && Math.Abs(LinkedRgbSlider(window, labels[i]).Value - expected[i]) < 0.00000001,
                $"{labels[i]} model/slider did not settle at {expected[i]}: model={model[i]}, slider={LinkedRgbSlider(window, labels[i]).Value}.");
    }

    private static async Task RunLinkedRgbTests()
    {
        string photo = CreateFixture("linked-rgb.png", 32, 24);
        await TestAsync("Independent Link RGB options shift all bound channels and update preview pixels and parade", async () =>
        {
            var window = new MainWindow();
            window.Show();
            try
            {
                var editor = window.Editor;
                await editor.LoadAsync(photo);
                void CheckLinkAlignment()
                {
                    var host = window.FloatingAdjustmentsWindow ?? window;
                    host.UpdateLayout();
                    var gain = RgbLinkOption(window, false);
                    var luminosity = RgbLinkOption(window, true);
                    var protect = FindVisuals<CheckBox>(host).Single(control =>
                        System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "ProtectHighlights");
                    Point gainRight = gain.TranslatePoint(new Point(gain.ActualWidth, gain.ActualHeight / 2), host);
                    Point luminosityRight = luminosity.TranslatePoint(new Point(luminosity.ActualWidth, 0), host);
                    Point protectRight = protect.TranslatePoint(new Point(protect.ActualWidth, protect.ActualHeight / 2), host);
                    Check(Math.Abs(gainRight.X - luminosityRight.X) < 0.5
                        && Math.Abs(gainRight.Y - protectRight.Y) < 0.5 && protectRight.X <= gainRight.X - gain.ActualWidth,
                        "Gain Link RGB is not right-aligned on the Protect highlights row.");
                }
                CheckLinkAlignment();
                void Set(string label, double value) => LinkedRgbSlider(window, label).SetCurrentValue(Slider.ValueProperty, value);
                Check(!editor.LinkRgbGains && !editor.LinkRgbLuminosity
                    && RgbLinkOption(window, false).IsChecked == false && RgbLinkOption(window, true).IsChecked == false,
                    "RGB linking was not opt-in.");
                Set("Red (%)", 102); Set("Green (%)", 104); Set("Blue (%)", 98);
                Set("Red luminosity (%)", -12); Set("Green luminosity (%)", 8); Set("Blue luminosity (%)", 2);
                await WaitForPreview(editor);
                long version = editor.PreviewVersion;
                RgbLinkOption(window, false).IsChecked = true;
                Check(editor.LinkRgbGains && !editor.LinkRgbLuminosity && editor.PreviewVersion == version && !editor.IsRendering,
                    "Enabling gain linking changed the image or enabled luminosity linking.");
                Set("Red (%)", 112);
                CheckLinkedRgb(window, false, 112, 114, 108);
                Set("Green (%)", 109);
                CheckLinkedRgb(window, false, 107, 109, 103);
                Set("Blue (%)", 118);
                CheckLinkedRgb(window, false, 122, 124, 118);
                CheckLinkedRgb(window, true, -12, 8, 2);
                RgbLinkOption(window, false).IsChecked = false;
                RgbLinkOption(window, true).IsChecked = true;
                Set("Green luminosity (%)", 18);
                CheckLinkedRgb(window, true, -2, 18, 12);
                Set("Red luminosity (%)", 3);
                CheckLinkedRgb(window, true, 3, 23, 17);
                Set("Blue luminosity (%)", 7);
                CheckLinkedRgb(window, true, -7, 13, 7);
                CheckLinkedRgb(window, false, 122, 124, 118);
                ((Button)window.FindName("FloatAdjustmentsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                CheckLinkAlignment();
                RgbLinkOption(window, false).IsChecked = true;
                Set("Red (%)", 127);
                Set("Blue luminosity (%)", 12);
                CheckLinkedRgb(window, false, 127, 129, 123);
                CheckLinkedRgb(window, true, -2, 18, 12);
                await WaitForPreview(editor);
                var expected = new CorrectionSettings
                {
                    RedGain = 1.27,
                    GreenGain = 1.29,
                    BlueGain = 1.23,
                    RedLuminosity = -0.02,
                    GreenLuminosity = 0.18,
                    BlueLuminosity = 0.12
                };
                var input = PhotoService.Load(photo, true);
                Check(ReadPixels(editor.EditedPreview!).SequenceEqual(PhotoService.Correct(input, expected).Pixels)
                    && ReadPixels(editor.OriginalPreview!).SequenceEqual(input.Pixels),
                    "Linked changes produced stale corrected pixels or modified the source.");
                await CheckParadeMatchesPreview((RgbParadeControl)window.FindName("ParadeChart"), editor);
            }
            finally { window.Close(); }
        });

        await TestAsync("Linked RGB groups stop at channel limits and restore clamped slider thumbs without losing bindings", async () =>
        {
            var window = new MainWindow();
            window.Show();
            try
            {
                var editor = window.Editor;
                await editor.LoadAsync(photo);
                void Set(string label, double value) => LinkedRgbSlider(window, label).SetCurrentValue(Slider.ValueProperty, value);
                Set("Red (%)", 190); Set("Green (%)", 50); Set("Blue (%)", 100);
                RgbLinkOption(window, false).IsChecked = true;
                Set("Green (%)", 80);
                CheckLinkedRgb(window, false, 200, 60, 110);
                Set("Blue (%)", 140);
                CheckLinkedRgb(window, false, 200, 60, 110);
                Set("Blue (%)", 0);
                CheckLinkedRgb(window, false, 140, 0, 50);
                Set("Red (%)", 100);
                CheckLinkedRgb(window, false, 140, 0, 50);
                Set("Green (%)", 10);
                CheckLinkedRgb(window, false, 150, 10, 60);
                Set("Red luminosity (%)", 90); Set("Green luminosity (%)", -80); Set("Blue luminosity (%)", 15);
                RgbLinkOption(window, true).IsChecked = true;
                Set("Green luminosity (%)", -50);
                CheckLinkedRgb(window, true, 100, -70, 25);
                Set("Blue luminosity (%)", 80);
                CheckLinkedRgb(window, true, 100, -70, 25);
                Set("Red luminosity (%)", -100);
                CheckLinkedRgb(window, true, 70, -100, -5);
                Set("Blue luminosity (%)", -50);
                CheckLinkedRgb(window, true, 70, -100, -5);
                CheckLinkedRgb(window, false, 150, 10, 60);
                window.UpdateLayout();
                var thumb = FindVisuals<System.Windows.Controls.Primitives.Thumb>(LinkedRgbSlider(window, "Red (%)")).Single();
                thumb.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                {
                    RoutedEvent = Control.PreviewMouseDoubleClickEvent
                });
                CheckLinkedRgb(window, false, 140, 0, 50);
                RgbLinkOption(window, false).IsChecked = false;
                Set("Blue (%)", 10);
                CheckLinkedRgb(window, false, 140, 0, 10);
                Throws<ArgumentOutOfRangeException>(() => editor.RedGain = 201);
                Throws<ArgumentOutOfRangeException>(() => editor.BlueLuminosity = double.NaN);
                await WaitForPreview(editor);
            }
            finally { window.Close(); }
        });

        await TestAsync("Auto RGB and Reset set each linked channel atomically while retaining link choices", async () =>
        {
            var window = new MainWindow();
            window.Show();
            try
            {
                var editor = window.Editor;
                await editor.LoadAsync(photo);
                editor.RedGain = 150; editor.GreenGain = 50; editor.BlueGain = 80;
                editor.RedLuminosity = -10; editor.GreenLuminosity = 20; editor.BlueLuminosity = 5;
                await WaitForPreview(editor);
                RgbLinkOption(window, false).IsChecked = true;
                RgbLinkOption(window, true).IsChecked = true;
                var input = PhotoService.Load(photo, true);
                var expected = ColorProcessor.AutoFitRgb(input.Pixels, input.Width, input.Height, new()
                {
                    RedGain = 1.5,
                    GreenGain = 0.5,
                    BlueGain = 0.8,
                    RedLuminosity = -0.1,
                    GreenLuminosity = 0.2,
                    BlueLuminosity = 0.05
                });
                await editor.AutoFitRgbAsync();
                await WaitForPreview(editor);
                CheckLinkedRgb(window, false, expected.RedGain * 100, expected.GreenGain * 100, expected.BlueGain * 100);
                CheckLinkedRgb(window, true, expected.RedLuminosity * 100, expected.GreenLuminosity * 100, expected.BlueLuminosity * 100);
                string output = Path.Combine(TemporaryDirectory, "linked-rgb-export.png");
                await editor.ExportAsync(output);
                Check(PhotoService.Load(output, false).Pixels.SequenceEqual(PhotoService.Correct(input, expected).Pixels),
                    "Linked options altered Auto RGB or exported different corrections.");
                editor.Reset();
                await WaitForPreview(editor);
                CheckLinkedRgb(window, false, 100, 100, 100);
                CheckLinkedRgb(window, true, 0, 0, 0);
                Check(editor.LinkRgbGains && editor.LinkRgbLuminosity,
                    "Reset unexpectedly changed the user's link choices.");
                editor.RedGain = 120;
                editor.BlueLuminosity = 5;
                await editor.LoadAsync(CreateFixture("linked-rgb-next.png", 16, 12));
                await WaitForPreview(editor);
                CheckLinkedRgb(window, false, 120, 120, 120);
                CheckLinkedRgb(window, true, 5, 5, 5);
                Check(editor.LinkRgbGains && editor.LinkRgbLuminosity,
                    "Opening the next media item lost linked editing.");
            }
            finally { window.Close(); }
        });

        await TestAsync("Linked RGB gain and luminosity changes reach live video without stopping playback", async () =>
        {
            string video = Path.Combine(TemporaryDirectory, "linked-rgb-video.mkv");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "color=c=0x304050:s=32x24:r=10:d=2",
                    "-c:v", "libx264rgb", "-crf", "0", video]);
            var window = new MainWindow();
            window.Show();
            try
            {
                var editor = window.Editor;
                await editor.LoadAsync(video);
                await WaitForPlaybackFrame(editor, 0.2);
                RgbLinkOption(window, false).IsChecked = true;
                RgbLinkOption(window, true).IsChecked = true;
                LinkedRgbSlider(window, "Red (%)").SetCurrentValue(Slider.ValueProperty, 110d);
                LinkedRgbSlider(window, "Green luminosity (%)").SetCurrentValue(Slider.ValueProperty, 5d);
                await WaitForPlaybackFrame(editor, 0.6);
                CheckLinkedRgb(window, false, 110, 110, 110);
                CheckLinkedRgb(window, true, 5, 5, 5);
                var input = editor.OriginalPreview!;
                byte[] expected = ColorProcessor.Process(ReadPixels(input), input.PixelWidth, input.PixelHeight, new()
                {
                    RedGain = 1.1,
                    GreenGain = 1.1,
                    BlueGain = 1.1,
                    RedLuminosity = 0.05,
                    GreenLuminosity = 0.05,
                    BlueLuminosity = 0.05
                });
                Check(editor.IsPlaying && ReadPixels(editor.EditedPreview!).SequenceEqual(expected),
                    "Linked changes paused video or did not reach all three channels in the live frame.");
            }
            finally { window.Close(); }
        });
    }
}
