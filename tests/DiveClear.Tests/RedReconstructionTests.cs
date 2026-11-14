using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using DiveClear.App;
using DiveClear.Core;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static void RunRedReconstructionCoreTests()
    {
        Test("Apply Red Filter is opt-in, preserves other channels and alpha, and adds scene detail instead of a flat tint", () =>
        {
            byte[] input = [80, 120, 0, 255, 160, 200, 0, 37, 0, 0, 0, 255, 20, 40, 220, 0];
            var neutral = CorrectionSettings.Neutral;
            Check(ColorProcessor.Process(input, 4, 1, neutral).SequenceEqual(input), "Default-off reconstruction changed pixels.");
            var reconstructed = ColorProcessor.Process(input, 4, 1, neutral with { RedReconstruction = 1 });
            Check(reconstructed[2] > 0 && reconstructed[6] > reconstructed[2]
                && reconstructed[10] == 0 && reconstructed[14] == input[14],
                "Apply Red Filter missed scene detail, tinted black, or reduced a populated red channel.");
            for (int i = 0; i < input.Length; i += 4)
                Check(reconstructed[i] == input[i] && reconstructed[i + 1] == input[i + 1]
                    && reconstructed[i + 3] == input[i + 3], "Reconstruction changed green, blue, or alpha at neutral grading.");
            Throws<ArgumentOutOfRangeException>(() => (neutral with { RedReconstruction = -0.1 }).Validate());
            Throws<ArgumentOutOfRangeException>(() => (neutral with { RedReconstruction = 1.1 }).Validate());
            Throws<ArgumentOutOfRangeException>(() => (neutral with { RedReconstruction = double.NaN }).Validate());
        });
        Test("Apply Red Filter responds to depth, distance, water, strength, and artificial light", () =>
        {
            byte[] cyan = [60, 180, 0, 255];
            var settings = CorrectionSettings.Neutral with { RedReconstruction = 1, DistanceMeters = 0 };
            int Red(CorrectionSettings value) => ColorProcessor.Process(cyan, 1, 1, value)[2];
            Check(Red(settings with { DepthMeters = 0 }) == 0
                && Red(settings with { DepthMeters = 5 }) < Red(settings with { DepthMeters = 15 })
                && Red(settings with { DepthMeters = 15 }) < Red(settings with { DepthMeters = 40 }),
                "Reconstruction did not grow smoothly with depth or remain off at zero water path.");
            Check(Red(settings with { RedReconstruction = 0.25 }) < Red(settings with { RedReconstruction = 0.75 })
                && Red(settings with { DepthMeters = 0, DistanceMeters = 10 }) > 0
                && Red(settings with { ArtificialLight = 1, DistanceMeters = 15 }) == 0,
                "Strength, subject distance, or artificial light did not affect reconstruction.");
            Check(Red(settings with { DepthMeters = 60, Water = WaterType.Blue })
                != Red(settings with { DepthMeters = 60, Water = WaterType.Green }),
                "The two water types used the same reconstruction.");
        });
        Test("Apply Red Filter and Auto RGB retain settings and match the scalar contract at SIMD and parallel boundaries", () =>
        {
            var random = new Random(8319);
            foreach (int width in new[] { 1, 2, 3, 15, 31, 32, 33, 63, 64, 65, 129, 513, 1024 })
            {
                int height = width == 1024 ? 128 : 3;
                byte[] source = new byte[width * height * 4];
                random.NextBytes(source);
                byte[] original = (byte[])source.Clone();
                foreach (var water in Enum.GetValues<WaterType>())
                    foreach (double strength in new[] { 0.0, 0.35, 1.0 })
                    {
                        var settings = new CorrectionSettings
                        {
                            DepthMeters = 35, DistanceMeters = 4, Water = water, RedReconstruction = strength,
                            Strength = 0.25, Exposure = 0.5, Tint = -0.1, ArtificialLight = 0.15,
                            RedGain = 1.2, BlueLuminosity = -0.01, ProtectHighlights = true
                        };
                        byte[] expected = ScalarColorProcessor.Process(source, width, height, settings);
                        byte[] actual = ColorProcessor.Process(source, width, height, settings);
                        byte[] destination = new byte[source.Length];
                        ColorProcessor.ProcessInto(source, destination, width, height, settings);
                        Check(actual.SequenceEqual(expected) && destination.SequenceEqual(expected)
                            && source.SequenceEqual(original), $"Reconstruction changed the scalar contract at {width}x{height}.");
                        var fitted = ColorProcessor.AutoFitRgb(source, width, height, settings);
                        Check(fitted.RedReconstruction == strength && fitted.DepthMeters == settings.DepthMeters
                            && fitted.Water == water, "Auto RGB overwrote the reconstruction controls.");
                    }
            }
        });
    }

    private static async Task RunRedReconstructionEditorTests()
    {
        await TestAsync("Missing-red notice shows a red warning icon and advice, uses source colors, and excludes dark and transparent images", async () =>
        {
            string Source(string name, byte[] pixels)
            {
                string path = Path.Combine(TemporaryDirectory, name + ".png");
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(
                    new PhotoFrame(pixels, pixels.Length / 4, 1, 96, 96).ToBitmap()));
                using var output = File.Create(path);
                encoder.Save(output);
                return path;
            }
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                var notice = (Border)window.FindName("MissingRedNotice");
                Check(notice.Visibility == Visibility.Collapsed, "The empty editor warned about missing red.");
                await editor.LoadAsync(Source("toolbar-normal-red", [160, 100, 40, 255]));
                await WaitForPreview(editor);
                window.UpdateLayout();
                var toolbar = (StackPanel)((Button)window.FindName("ToggleAdjustmentsButton")).Parent;
                var buttons = toolbar.Children.OfType<Button>().ToArray();
                var buttonSizes = buttons.Select(button => new Size(button.ActualWidth, button.ActualHeight)).ToArray();
                void CheckToolbarSizes()
                {
                    window.UpdateLayout();
                    Check(buttons.Select((button, index) =>
                        Math.Abs(button.ActualWidth - buttonSizes[index].Width) < 0.01
                        && Math.Abs(button.ActualHeight - buttonSizes[index].Height) < 0.01).All(value => value),
                        "Showing or wrapping the missing-red notice resized the right-hand toolbar buttons.");
                }
                await editor.LoadAsync(Source("missing-red", [160, 100, 0, 255, 160, 100, 0, 255, 0, 0, 255, 0]));
                await WaitForPreview(editor);
                Check(editor.HasMissingRed && notice.Visibility == Visibility.Visible,
                    "Zero source red did not show the notice or transparent red suppressed it.");
                window.UpdateLayout();
                var icon = (Grid)window.FindName("MissingRedIcon");
                var message = (TextBlock)window.FindName("MissingRedMessage");
                CheckToolbarSizes();
                window.Width = window.MinWidth;
                CheckToolbarSizes();
                Check(message.ActualHeight > message.FontSize * 1.5, "The narrow-window test did not wrap the missing-red notice.");
                var color = ((System.Windows.Media.SolidColorBrush)FindVisuals<System.Windows.Shapes.Path>(icon).Single().Stroke).Color;
                Check(icon.IsVisible && color.R > 200 && color.G < 120 && color.B < 120
                    && icon.TranslatePoint(new Point(icon.ActualWidth, 0), notice).X <= message.TranslatePoint(new Point(), notice).X
                    && message.Text == "The source has almost no red. Consider using the Apply Red Filter option in the Adjustments menu"
                    && !FindVisuals<Button>(notice).Any() && editor.RedReconstruction == 0,
                    "The notice did not show a red exclamation icon to the left of the requested advice, retained a button, or enabled reconstruction.");
                editor.RedReconstruction = 80;
                await WaitForPreview(editor);
                Check(editor.HasMissingRed && editor.ImageChange.Red.Edited > 10,
                    "The notice used reconstructed output instead of the original source.");
                await editor.LoadAsync(Path.Combine(TemporaryDirectory, "missing-red-does-not-exist.png"));
                Check(editor.HasMissingRed && notice.Visibility == Visibility.Visible, "A failed open cleared the current notice.");
                await editor.LoadAsync(Source("almost-missing-red", [160, 100, 1, 255]));
                Check(editor.HasMissingRed, "Almost-zero source red was not detected.");
                foreach (var (name, pixels) in new (string, byte[])[]
                {
                    ("black-red-notice", [0, 0, 0, 255]),
                    ("dark-red-notice", [4, 3, 0, 255]),
                    ("transparent-red-notice", [160, 100, 0, 0]),
                    ("normal-red-notice", [160, 100, 40, 255])
                })
                {
                    await editor.LoadAsync(Source(name, pixels));
                    Check(!editor.HasMissingRed && notice.Visibility == Visibility.Collapsed,
                        $"Missing-red notice was stale or incorrectly shown for {name}.");
                    CheckToolbarSizes();
                }
                editor.RedGain = 0;
                editor.RedLuminosity = -100;
                await WaitForPreview(editor);
                Check(!editor.HasMissingRed && editor.ImageChange.Red.Edited == 0,
                    "Removing red with manual corrections incorrectly flagged the original source.");
            }
            finally { window.Close(); }
        });
        await TestAsync("Apply Red Filter reaches bound photo previews and saves, then clears on restore, reset, and navigation", async () =>
        {
            string source = CreateFixture("red-reconstruction-photo.png", 64, 48);
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.LoadAsync(source);
                await WaitForPreview(editor);
                Check(editor.RedReconstruction == 0, "New photos enabled Apply Red Filter by default.");
                window.UpdateLayout();
                var waterLabel = FindVisuals<TextBlock>(window).Single(value => value.Text == "Water type");
                var waterChoice = FindVisuals<ComboBox>(window).Single(value =>
                    System.Windows.Automation.AutomationProperties.GetName(value) == "Water type");
                var labelCenter = waterLabel.TranslatePoint(new Point(waterLabel.ActualWidth, waterLabel.ActualHeight / 2), window);
                var choiceCenter = waterChoice.TranslatePoint(new Point(0, waterChoice.ActualHeight / 2), window);
                Check(labelCenter.X < choiceCenter.X && Math.Abs(labelCenter.Y - choiceCenter.Y) < 1
                    && waterChoice.ActualWidth > 120,
                    "Water type and its dropdown do not share a usable single row.");
                var depthUnit = FindVisuals<ComboBox>(window).Single(value =>
                    System.Windows.Automation.AutomationProperties.GetName(value) == "Depth unit");
                Check(Math.Abs(waterChoice.ActualHeight - depthUnit.ActualHeight) < 0.5
                    && waterChoice.FontSize == depthUnit.FontSize && waterChoice.Padding == depthUnit.Padding,
                    "Water type did not use the same compact height and text spacing as the Depth dropdown.");
                var panel = (FrameworkElement)window.FindName("AdjustmentsPanel");
                Check(!FindVisuals<TextBlock>(panel).Any(value => value.TextWrapping == TextWrapping.Wrap
                    && value.Foreground is System.Windows.Media.SolidColorBrush brush
                    && brush.Color == System.Windows.Media.Color.FromRgb(0x9E, 0xB2, 0xBE)),
                    "The adjustment pane retained light gray support paragraphs.");
                Check(!FindVisuals<TextBlock>(window).Any(value => value.Text is "APPLY RED FILTER" or "COLOR BALANCE" or "LIGHT & DETAIL"),
                    "The compact adjustment controls retained a removed section heading.");
                var groups = new[] { "DiveConditionsGroup", "RgbGainGroup", "RgbLuminosityGroup", "ColorCorrectionGroup", "VideoExportGroup" }
                    .Select(name => (Border)window.FindName(name)).ToArray();
                Check(groups.All(group => group.BorderThickness.Left > 0 && group.Background is not null)
                    && ((StackPanel)groups[0].Parent).Children.Cast<UIElement>().SequenceEqual(groups),
                    "Related settings were not presented as five separate, ordered visual groups.");
                Check(FindVisuals<ComboBox>(groups[0]).Contains(waterChoice)
                    && FindVisuals<ComboBox>(groups[0]).Contains(depthUnit)
                    && FindVisuals<AdjustmentControl>(groups[1]).Select(value => value.Label)
                        .SequenceEqual(new[] { "Red (%)", "Green (%)", "Blue (%)" })
                    && FindVisuals<AdjustmentControl>(groups[2]).Select(value => value.Label)
                        .SequenceEqual(new[] { "Red luminosity (%)", "Green luminosity (%)", "Blue luminosity (%)" })
                    && FindVisuals<AdjustmentControl>(groups[3]).Select(value => value.Label)
                        .SequenceEqual(new[] { "Color recovery (%)", editor.DistanceLabel, "Dive light / strobe (%)",
                            "Apply Red Filter (%)", "Warmth", "Tint", "Saturation", "Exposure (EV)", "Contrast", "Haze reduction (%)" })
                    && FindVisuals<ComboBox>(groups[4]).Contains((ComboBox)window.FindName("VideoExportFormat"))
                    && FindVisuals<Button>(groups[4]).Contains((Button)window.FindName("VerificationOptions")),
                    "The adjustment groups separated related settings or included unrelated controls.");
                ((Button)window.FindName("FloatAdjustmentsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(groups.All(group => ReferenceEquals(Window.GetWindow(group), window.FloatingAdjustmentsWindow)),
                    "Floating adjustments did not preserve all five groups.");
                window.FloatingAdjustmentsWindow!.Close();
                var control = FindVisuals<AdjustmentControl>(window).Single(value => value.Label == "Apply Red Filter (%)");
                var slider = FindVisuals<Slider>(control).Single();
                slider.SetCurrentValue(Slider.ValueProperty, 70d);
                await WaitForPreview(editor);
                var settings = EditorSettings(editor);
                var frame = PhotoService.Load(source, true);
                Check(editor.RedReconstruction == 70
                    && ReadPixels(editor.EditedPreview!).SequenceEqual(ColorProcessor.Process(frame.Pixels, frame.Width, frame.Height, settings)),
                    "The reconstruction slider did not update the bound photo preview.");
                string output = Path.Combine(TemporaryDirectory, "red-reconstruction-photo-export.png");
                await editor.ExportAsync(output);
                Check(PhotoService.Load(output, false).Pixels.SequenceEqual(ColorProcessor.Process(frame.Pixels, frame.Width, frame.Height, settings)),
                    "Photo export lost the reconstruction setting.");
                MainWindow.RestoreCorrectionCommand.Execute(null, window);
                await WaitForPreview(editor);
                Check(editor.RedReconstruction == 0 && slider.Value == 0, "Ctrl+Z retained Apply Red Filter.");
                editor.RedReconstruction = 60;
                editor.Reset();
                await WaitForPreview(editor);
                Check(editor.RedReconstruction == 0, "Reset retained Apply Red Filter.");
                editor.RedReconstruction = 50;
                await editor.LoadAsync(CreateFixture("red-reconstruction-next.png", 32, 24));
                await WaitForPreview(editor);
                Check(editor.RedReconstruction == 0, "Apply Red Filter carried to the next asset.");
            }
            finally { window.Close(); }
        });
        await TestAsync("Apply Red Filter updates video playback and exports the same correction without changing the original", async () =>
        {
            string source = Path.Combine(TemporaryDirectory, "red-reconstruction-video.mkv");
            await RunVideoToolAsync("ffmpeg", ["-v", "error", "-f", "lavfi", "-i",
                "color=c=0x0080a0:s=64x48:r=10:d=2", "-c:v", "ffv1", source]);
            byte[] original = await File.ReadAllBytesAsync(source);
            using var editor = new EditorViewModel();
            await editor.LoadAsync(source);
            await WaitForPlaybackFrame(editor, 0.2);
            Check(editor.RedReconstruction == 0 && editor.HasMissingRed,
                "New cyan videos enabled reconstruction by default or did not flag missing source red.");
            editor.RedReconstruction = 80;
            await WaitForPlaybackFrame(editor, 0.6);
            byte[] expected = ColorProcessor.Process(ReadPixels(editor.OriginalPreview!),
                editor.OriginalPreview!.PixelWidth, editor.OriginalPreview.PixelHeight, EditorSettings(editor));
            Check(editor.IsPlaying && editor.HasMissingRed && ReadPixels(editor.EditedPreview!).SequenceEqual(expected)
                && Enumerable.Range(0, expected.Length / 4).Average(i => expected[i * 4 + 2]) > 30,
                "Live reconstruction stopped playback or failed to estimate visible red.");
            editor.PausePlayback();
            await WaitForPreview(editor);
            editor.ExportFormat = VideoExportFormat.Lossless;
            editor.VerificationMode = VideoVerificationMode.Full;
            editor.UseHardwareEncoding = false;
            string output = Path.Combine(TemporaryDirectory, "red-reconstruction-video.mp4");
            await editor.ExportAsync(output);
            var info = await VideoService.ProbeAsync(output);
            var saved = await VideoService.ReadFrameAsync(info, 0.5, false);
            Check(saved.Pixels.SequenceEqual(expected), "Lossless export did not preserve reconstructed red.");
            byte[] after = await File.ReadAllBytesAsync(source);
            Check(after.SequenceEqual(original), "Reconstruction changed the original video.");
        });
        if (Environment.GetCommandLineArgs().Contains("--red-reconstruction-only"))
        {
            var frame = new PhotoFrame(new byte[640 * 360 * 4], 640, 360, 96, 96);
            new Random(307).NextBytes(frame.Pixels);
            var settings = CorrectionSettings.Neutral with { RedReconstruction = 0.7 };
            byte[] destination = new byte[frame.Pixels.Length];
            for (int i = 0; i < 10; i++)
                ColorProcessor.ProcessInto(frame.Pixels, destination, frame.Width, frame.Height, settings);
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < 50; i++)
                ColorProcessor.ProcessInto(frame.Pixels, destination, frame.Width, frame.Height, settings);
            Console.WriteLine($"Apply Red Filter 640x360: {clock.Elapsed.TotalMilliseconds / 50:0.00} ms/frame; SIMD128={System.Runtime.Intrinsics.Vector128.IsHardwareAccelerated}.");
        }
    }
}
