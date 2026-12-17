using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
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
        Test("Red source steers Apply Red Filter between green and blue, defaults to the water type, and blends across keyframes", () =>
        {
            byte[] pixels = [200, 60, 0, 255, 40, 180, 10, 255];
            var settings = CorrectionSettings.Neutral with { RedReconstruction = 1, DepthMeters = 30 };
            foreach (var water in Enum.GetValues<WaterType>())
            {
                var legacy = settings with { Water = water };
                var explicitSource = legacy with { RedSourceGreen = CorrectionSettings.DefaultRedSourceGreen(water) };
                Check(legacy.RedSourceGreen is null && legacy.EffectiveRedSourceGreen == (water == WaterType.Green ? 0.3 : 0.7)
                    && ColorProcessor.Process(pixels, 2, 1, explicitSource).SequenceEqual(ColorProcessor.Process(pixels, 2, 1, legacy))
                    && ColorProcessor.CreateExportConstants(legacy)[535] == legacy.EffectiveRedSourceGreen,
                    $"The default red source changed the existing {water} water reconstruction.");
            }
            byte[] green = ColorProcessor.Process(pixels, 2, 1, settings with { RedSourceGreen = 1 });
            byte[] blue = ColorProcessor.Process(pixels, 2, 1, settings with { RedSourceGreen = 0 });
            Check(green[2] < blue[2] && green[6] > blue[6] && green[0] == blue[0] && green[1] == blue[1],
                "Red source did not take the reconstructed red from the selected channel only.");
            Check(ColorProcessor.CreateExportConstants(settings with { RedSourceGreen = 0.25 })[535] == 0.25,
                "The GPU constants did not carry the red source.");
            var random = new Random(4417);
            byte[] noise = new byte[33 * 3 * 4];
            random.NextBytes(noise);
            foreach (double share in new[] { 0, 0.45, 1 })
            {
                var mixed = settings with { RedSourceGreen = share, Strength = 0.4, Saturation = 0.2 };
                Check(ColorProcessor.Process(noise, 33, 3, mixed).SequenceEqual(ScalarColorProcessor.Process(noise, 33, 3, mixed))
                    && ColorProcessor.AutoFitRgb(noise, 33, 3, mixed).RedSourceGreen == share,
                    $"Red source {share} broke the scalar contract or Auto RGB discarded it.");
            }
            Throws<ArgumentOutOfRangeException>(() => (settings with { RedSourceGreen = -0.1 }).Validate());
            Throws<ArgumentOutOfRangeException>(() => (settings with { RedSourceGreen = 1.1 }).Validate());
            Throws<ArgumentOutOfRangeException>(() => (settings with { RedSourceGreen = double.NaN }).Validate());
            var blended = new CorrectionTimeline([new(0, settings with { RedSourceGreen = 0.2 }), new(2, settings with { RedSourceGreen = 0.6 })]);
            var defaulted = new CorrectionTimeline([new(0, settings), new(2, settings with { RedSourceGreen = 0.1 })]);
            var untouched = new CorrectionTimeline([new(0, settings), new(2, settings with { Strength = 0.5 })]);
            Check(Math.Abs(blended.Evaluate(1, settings).RedSourceGreen!.Value - 0.4) < 1e-12
                && Math.Abs(defaulted.Evaluate(1, settings).RedSourceGreen!.Value - 0.4) < 1e-12
                && untouched.Evaluate(1, settings).RedSourceGreen is null,
                "Keyframes did not blend the red source from the effective values or invented one for legacy keyframes.");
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
                            DepthMeters = 35,
                            DistanceMeters = 4,
                            Water = water,
                            RedReconstruction = strength,
                            Strength = 0.25,
                            Exposure = 0.5,
                            Tint = -0.1,
                            ArtificialLight = 0.15,
                            RedGain = 1.2,
                            BlueLuminosity = -0.01,
                            ProtectHighlights = true,
                            KeepWaterBlue = strength == 0.35 || width % 2 == 1,
                            Amount = strength == 1 ? 0.65 : 1
                        };
                        byte[] expected = ScalarColorProcessor.Process(source, width, height, settings);
                        byte[] actual = ColorProcessor.Process(source, width, height, settings);
                        byte[] destination = new byte[source.Length];
                        ColorProcessor.ProcessInto(source, destination, width, height, settings);
                        Check(actual.SequenceEqual(expected) && destination.SequenceEqual(expected)
                            && source.SequenceEqual(original), $"Reconstruction changed the scalar contract at {width}x{height}.");
                        var fitted = ColorProcessor.AutoFitRgb(source, width, height, settings);
                        Check(fitted.RedReconstruction == strength && fitted.DepthMeters == settings.DepthMeters
                            && fitted.Water == water && fitted.KeepWaterBlue == settings.KeepWaterBlue && fitted.Amount == settings.Amount,
                            "Auto RGB overwrote the reconstruction controls.");
                    }
            }
        });
        Test("Keep water blue fades Apply Red Filter only where blue far exceeds green", () =>
        {
            // Deep open water, bright open water, a gray subject, and a cyan subject.
            byte[] pixels = [157, 88, 30, 255, 210, 150, 60, 255, 120, 120, 30, 255, 140, 160, 25, 128];
            var filter = CorrectionSettings.Neutral with { RedReconstruction = 1, DepthMeters = 30, DistanceMeters = 2 };
            byte[] plain = ColorProcessor.Process(pixels, 4, 1, filter);
            byte[] kept = ColorProcessor.Process(pixels, 4, 1, filter with { KeepWaterBlue = true });
            Check(kept[2] == pixels[2] && plain[2] > pixels[2] + 20,
                $"Deep water (blue {pixels[0]} > 2.5 x green {pixels[1]} in linear light) still gained red: {plain[2]} -> {kept[2]}.");
            Check(kept[6] > pixels[6] && kept[6] < plain[6],
                $"Bright water between 1.5x and 2.5x green did not get a partial lift: {pixels[6]} -> {kept[6]} (plain {plain[6]}).");
            Check(kept[10] == plain[10] && kept[14] == plain[14] && kept[10] > pixels[10],
                "Subjects where blue does not exceed 1.5 x green lost their reconstructed red.");
            for (int i = 0; i < pixels.Length; i += 4)
                Check(kept[i] == pixels[i] && kept[i + 1] == pixels[i + 1] && kept[i + 3] == pixels[i + 3],
                    "Keep water blue changed blue, green, or alpha.");
            Check(ColorProcessor.Process(pixels, 4, 1, CorrectionSettings.Neutral with { KeepWaterBlue = true }).SequenceEqual(pixels)
                && ColorProcessor.Process(pixels, 4, 1, filter with { KeepWaterBlue = true, RedReconstruction = 0, Strength = 0.5 })
                    .SequenceEqual(ColorProcessor.Process(pixels, 4, 1, filter with { RedReconstruction = 0, Strength = 0.5 })),
                "Keep water blue changed pixels without Apply Red Filter.");
            var constants = ColorProcessor.CreateExportConstants(filter with { KeepWaterBlue = true });
            Check(constants[537] == 1 && constants[538] == 1.5 && ColorProcessor.CreateExportConstants(filter)[537] == 0,
                "The GPU constants did not carry Keep water blue.");
            var timeline = new CorrectionTimeline([new(0, filter with { KeepWaterBlue = true }), new(2, filter)]);
            Check(timeline.Evaluate(1.99, filter).KeepWaterBlue && !timeline.Evaluate(2, filter).KeepWaterBlue,
                "Keep water blue did not hold the left keyframe's value until the next keyframe.");
        });
        Test("Correction amount blends the finished correction with the source in linear light", () =>
        {
            var random = new Random(2203);
            byte[] source = new byte[67 * 5 * 4];
            random.NextBytes(source);
            var full = new CorrectionSettings
            {
                DepthMeters = 20,
                Strength = 0.8,
                RedReconstruction = 0.5,
                KeepWaterBlue = true,
                Contrast = 0.2,
                Saturation = 0.15,
                Dehaze = 0.1,
                RedGain = 1.3,
                GreenLuminosity = 0.01,
                ProtectHighlights = true
            };
            byte[] none = ColorProcessor.Process(source, 67, 5, full with { Amount = 0 });
            Check(none.SequenceEqual(source) && ColorProcessor.IsNeutral(full with { Amount = 0 }),
                "Correction amount 0 did not return the source pixels exactly.");
            byte[] corrected = ColorProcessor.Process(source, 67, 5, full);
            byte[] half = ColorProcessor.Process(source, 67, 5, full with { Amount = 0.5 });
            Check(half.SequenceEqual(ScalarColorProcessor.Process(source, 67, 5, full with { Amount = 0.5 })),
                "Correction amount broke the scalar contract.");
            int between = 0, changed = 0;
            for (int i = 0; i < source.Length; i++)
            {
                if ((i & 3) == 3)
                {
                    Check(half[i] == source[i], "Correction amount changed alpha.");
                    continue;
                }
                if (corrected[i] == source[i])
                    continue;
                changed++;
                if (half[i] >= Math.Min(source[i], corrected[i]) && half[i] <= Math.Max(source[i], corrected[i]))
                    between++;
            }
            Check(changed > 0 && between == changed, $"Only {between} of {changed} half-amount channels fell between the source and full correction.");
            Throws<ArgumentOutOfRangeException>(() => (full with { Amount = -0.01 }).Validate());
            Throws<ArgumentOutOfRangeException>(() => (full with { Amount = 1.01 }).Validate());
            Throws<ArgumentOutOfRangeException>(() => (full with { Amount = double.NaN }).Validate());
            var timeline = new CorrectionTimeline([new(0, full with { Amount = 0.2 }), new(4, full with { Amount = 1 })]);
            Check(Math.Abs(timeline.Evaluate(1, full).Amount - 0.4) < 1e-12, "Keyframes did not blend Correction amount.");
        });
        Test("Scene presets validate, keep depth and amount, and the detector suggests plausible scenes", () =>
        {
            var current = CorrectionSettings.Neutral with
            {
                DepthMeters = 27,
                Amount = 0.7,
                Warmth = 0.3,
                RedSourceGreen = 0.2,
                BlueLuminosity = 0.02,
                Water = WaterType.Green
            };
            foreach (var scene in DiveScenes.All)
            {
                var preset = DiveScenes.Apply(current, scene);
                preset.Validate();
                Check(preset.DepthMeters == 27 && preset.Amount == 0.7 && preset.Warmth == 0 && preset.RedSourceGreen is null
                    && preset.BlueLuminosity == 0 && preset.ProtectHighlights && (preset.Strength > 0 || preset.RedReconstruction > 0)
                    && !string.IsNullOrWhiteSpace(DiveScenes.Name(scene)) && !string.IsNullOrWhiteSpace(DiveScenes.Description(scene)),
                    $"{scene} preset did not keep depth and amount or reset the creative controls.");
            }
            Check(DiveScenes.Apply(current, DiveScene.GreenWater).Water == WaterType.Green
                && DiveScenes.Apply(current, DiveScene.Reef).Water == WaterType.Blue
                && DiveScenes.Apply(current, DiveScene.CloseUp).Water == WaterType.Green,
                "Presets did not set or keep the water type.");
            // Dive light and subject distance have no sliders, so a Close-up must not leave them behind in the next preset.
            var closeUp = DiveScenes.Apply(current, DiveScene.CloseUp);
            var afterCloseUp = DiveScenes.Apply(closeUp, DiveScene.Reef);
            Check(closeUp.ArtificialLight == 0.8 && closeUp.DistanceMeters == 0.5
                && afterCloseUp.ArtificialLight == 0 && afterCloseUp.DistanceMeters == CorrectionSettings.Neutral.DistanceMeters,
                "Presets did not set the dive light and subject distance they have no sliders for.");

            byte[] Fill(int width, int height, Func<int, int, (int R, int G, int B)> color)
            {
                byte[] pixels = new byte[width * height * 4];
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                    {
                        var (r, g, b) = color(x, y);
                        int i = (y * width + x) * 4;
                        pixels[i] = (byte)Math.Clamp(b, 0, 255);
                        pixels[i + 1] = (byte)Math.Clamp(g, 0, 255);
                        pixels[i + 2] = (byte)Math.Clamp(r, 0, 255);
                        pixels[i + 3] = 255;
                    }
                return pixels;
            }
            DiveScene? Suggest(byte[] pixels) => DiveScenes.Suggest(pixels, 64, 48)?.Scene;
            var deep = Fill(64, 48, (x, y) => (8 + x % 6, 70 + y / 6, 150 + y / 4));
            var green = Fill(64, 48, (x, y) => (30 + x, 140 + y, 90 + x / 2));
            var night = Fill(64, 48, (x, y) => x < 24 && y < 20 ? (x * 4, 20 + y, 25 + y) : (0, 4, 6));
            var strobe = Fill(64, 48, (x, y) => x < 20 ? (220, 90, 60) : (10 + x, 100 + y, 170 + y));
            var natural = Fill(64, 48, (x, y) => (x * 4, y * 5, (x + y) * 2));
            var hazy = Fill(64, 48, (x, y) => (150 + x / 4, 160 + y / 3, 158 + x / 5));
            var reef = Fill(64, 48, (x, y) => (10 + x / 3, 90 + y * 2 + x, 140 + y * 2));
            Check(Suggest(deep) == DiveScene.DeepBlue && Suggest(green) == DiveScene.GreenWater && Suggest(night) == DiveScene.CloseUp
                && Suggest(strobe) == DiveScene.CloseUp && Suggest(natural) is null && Suggest(hazy) == DiveScene.Hazy
                && Suggest(reef) is DiveScene.Reef or DiveScene.BlueWater,
                $"Suggestions were deep {Suggest(deep)}, green {Suggest(green)}, night {Suggest(night)}, strobe {Suggest(strobe)}, "
                + $"natural {Suggest(natural)}, hazy {Suggest(hazy)}, reef {Suggest(reef)}.");
            Check(DiveScenes.Suggest(new byte[64 * 48 * 4], 64, 48) is null, "A fully transparent frame produced a suggestion.");
            Throws<ArgumentException>(() => DiveScenes.Suggest(new byte[10], 64, 48));
        });
    }

    private static async Task RunRedReconstructionEditorTests()
    {
        await TestAsync("Holding J only overlays the displayed edit and releasing it restores the view", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.LoadAsync(CreateFixture("clipping-overlay.png", 64, 48));
                editor.Reset();
                editor.Exposure = 3;
                editor.LiftShadows = 45;
                editor.RotateRight();
                await WaitForPreview(editor);
                var before = ReadPixels(editor.EditedPreview!);
                void KeyEvent(RoutedEvent routedEvent) => window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(window)!, Environment.TickCount, Key.J)
                { RoutedEvent = routedEvent });
                KeyEvent(Keyboard.PreviewKeyDownEvent);
                await WaitUntil(() => window.EditClipping.Mask.Source is not null, "J did not show clipping.");
                Check(window.EditClipping.Overlay.IsVisible && window.EditClipping.Mask.LayoutTransform.Value.M12 == 1
                    && ReadPixels((System.Windows.Media.Imaging.BitmapSource)window.EditClipping.Mask.Source)[3] > 0,
                    "Clipping did not follow the rotated, overexposed edit.");
                Check(before.SequenceEqual(ReadPixels(editor.EditedPreview!)), "The overlay changed edited pixels.");
                editor.ProtectHighlights = true;
                await WaitForPreview(editor);
                await WaitUntil(() => window.EditClipping.Overlay.IsVisible
                    && window.EditClipping.Mask.Source is System.Windows.Media.Imaging.BitmapSource mask
                    && ReadPixels(mask).AsSpan(0, 4).SequenceEqual(new byte[] { 0, 170, 255, 255 }),
                    "The clipping overlay did not switch from red to amber for protected highlights.");
                KeyEvent(Keyboard.PreviewKeyUpEvent);
                Check(!window.EditClipping.Overlay.IsVisible && window.EditClipping.Mask.Source is null,
                    "Releasing J left the overlay visible.");
                editor.PreviewViewIndex = 2;
                var toggle = (IToggleProvider)new ToggleButtonAutomationPeer(window.ShowClippingButton).GetPattern(PatternInterface.Toggle)!;
                toggle.Toggle();
                await WaitUntil(() => window.EditClipping.Overlay.IsVisible, "Show clipping did not reveal the corrected image.");
                KeyEvent(Keyboard.PreviewKeyDownEvent);
                KeyEvent(Keyboard.PreviewKeyUpEvent);
                Check(!editor.ShowOriginal && window.EditClipping.Overlay.IsVisible && window.ShowClippingButton.IsChecked == true,
                    "Releasing J dismissed a clipping overlay selected with the button.");
                toggle.Toggle();
                Check(!window.EditClipping.Overlay.IsVisible, "Clicking Show clipping twice left it on.");
                toggle.Toggle();
                editor.ShowOriginal = true;
                Check(window.ShowClippingButton.IsChecked == false && !window.EditClipping.Overlay.IsVisible,
                    "Switching to the original left clipping on.");
            }
            finally { window.Close(); }
        });
        await TestAsync("Missing-red notice is centered in the title strip without moving the preview, uses source colors, and excludes dark and transparent images", async () =>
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
                var toolbar = (StackPanel)window.FindName("MediaToolbar");
                var buttons = toolbar.Children.OfType<Button>().ToArray();
                var buttonSizes = buttons.Select(button => new Size(button.ActualWidth, button.ActualHeight)).ToArray();
                var preview = (Border)window.FindName("PreviewSurface");
                var info = (StackPanel)window.FindName("MediaInfoPanel");
                double PreviewTop() => preview.TranslatePoint(new Point(), window).Y;
                double previewTop = PreviewTop();
                void CheckToolbarSizes()
                {
                    window.UpdateLayout();
                    Check(buttons.Select((button, index) =>
                        Math.Abs(button.ActualWidth - buttonSizes[index].Width) < 0.01
                        && Math.Abs(button.ActualHeight - buttonSizes[index].Height) < 0.01).All(value => value),
                        "Showing or narrowing the missing-red notice resized the right-hand toolbar buttons.");
                    Check(Math.Abs(PreviewTop() - previewTop) < 0.5,
                        $"Showing the missing-red notice moved the preview from {previewTop:0.#} to {PreviewTop():0.#}.");
                }
                void CheckNoticePlacement()
                {
                    window.UpdateLayout();
                    double left = notice.TranslatePoint(new Point(), window).X;
                    double right = left + notice.ActualWidth;
                    double infoRight = info.TranslatePoint(new Point(info.ActualWidth, 0), window).X;
                    double toolbarLeft = toolbar.TranslatePoint(new Point(), window).X;
                    Check(notice.ActualWidth > 40 && left >= infoRight - 0.5 && right <= toolbarLeft + 0.5
                        && Math.Abs((left - infoRight - info.Margin.Right) - (toolbarLeft - right - notice.Margin.Right)) < 2
                        && notice.ActualHeight <= toolbar.ActualHeight + 0.5,
                        $"The missing-red notice was not centered between the file details ({infoRight:0}) and toolbar ({toolbarLeft:0}) "
                        + $"within the toolbar height: {left:0}-{right:0}, height {notice.ActualHeight:0.#} of {toolbar.ActualHeight:0.#}.");
                }
                await editor.LoadAsync(Source("missing-red", [160, 100, 0, 255, 160, 100, 0, 255, 0, 0, 255, 0]));
                await WaitForPreview(editor);
                Check(editor.HasMissingRed && notice.Visibility == Visibility.Visible,
                    "Zero source red did not show the notice or transparent red suppressed it.");
                window.UpdateLayout();
                var icon = (Grid)window.FindName("MissingRedIcon");
                var message = (TextBlock)window.FindName("MissingRedMessage");
                CheckToolbarSizes();
                CheckNoticePlacement();
                window.Width = window.MinWidth;
                window.UpdateLayout();
                previewTop = PreviewTop();
                CheckToolbarSizes();
                CheckNoticePlacement();
                var color = ((System.Windows.Media.SolidColorBrush)FindVisuals<System.Windows.Shapes.Path>(icon).Single().Stroke).Color;
                Check(icon.IsVisible && color.R > 200 && color.G < 120 && color.B < 120
                    && icon.TranslatePoint(new Point(icon.ActualWidth, 0), notice).X <= message.TranslatePoint(new Point(), notice).X
                    && message.Text == "The source has almost no red. Click to compare recovery options."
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
                await editor.LoadAsync(Source("low-red-underwater-photo", [150, 110, 10, 255]));
                Check(editor.HasMissingRed && notice.Visibility == Visibility.Visible,
                    "Severely low-red underwater photo (10/255 red vs 150/255 blue) did not show the warning.");
                foreach (var (name, pixels) in new (string, byte[])[]
                {
                    ("black-red-notice", [0, 0, 0, 255]),
                    ("dark-red-notice", [4, 3, 0, 255]),
                    ("dim-proportional-red-notice", [30, 20, 5, 255]),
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
                Check(!FindVisuals<ComboBox>(window).Any(value =>
                    System.Windows.Automation.AutomationProperties.GetName(value) == "Water type")
                    && window.FindName("WaterTypeRow") is null,
                    "Water type kept a control although only scene presets set it.");
                var depthUnit = FindVisuals<ComboBox>(window).Single(value =>
                    System.Windows.Automation.AutomationProperties.GetName(value) == "Depth unit");
                var panel = (FrameworkElement)window.FindName("AdjustmentsPanel");
                Check(!FindVisuals<TextBlock>(panel).Any(value => value.IsVisible && value.TextWrapping == TextWrapping.Wrap
                    && value.Foreground is System.Windows.Media.SolidColorBrush brush
                    && brush.Color == System.Windows.Media.Color.FromRgb(0x9E, 0xB2, 0xBE)),
                    "The adjustment pane retained light gray support paragraphs.");
                Check(!FindVisuals<TextBlock>(window).Any(value => value.Text is "APPLY RED FILTER" or "COLOR BALANCE" or "LIGHT & DETAIL"),
                    "The compact adjustment controls retained a removed section heading.");
                var groups = new[] { "RgbGainGroup", "RgbLuminosityGroup", "ColorCorrectionGroup" }
                    .Select(name => (Border)window.FindName(name)).ToArray();
                var advanced = (GroupBox)window.FindName("AdvancedAdjustmentsGroup");
                Check(groups.All(group => group.BorderThickness.Left > 0 && group.Background is not null)
                    && advanced.Header is ToggleButton { Content: "Advanced" } && !groups[0].IsDescendantOf(advanced)
                    && ((StackPanel)advanced.Content).Children.Cast<UIElement>().SequenceEqual(
                        new UIElement[] { window.QuickAdjustmentsGroup, groups[2], groups[1] }),
                    "Advanced should group Quick adjustments, Underwater recovery, and RGB channel luminosity in that order, without gain.");
                Check(window.FindName("DiveConditionsGroup") is null
                    && window.FindName("VideoExportGroup") is null
                    && FindVisuals<ComboBox>(groups[2]).Contains(depthUnit)
                    && FindVisuals<AdjustmentControl>(groups[0]).Select(value => value.Label)
                        .SequenceEqual(new[] { "Red (%)", "Green (%)", "Blue (%)" })
                    && FindVisuals<AdjustmentControl>(groups[1]).Select(value => value.Label)
                        .SequenceEqual(new[] { "Red luminosity (%)", "Green luminosity (%)", "Blue luminosity (%)" })
                    && FindVisuals<AdjustmentControl>(groups[2]).Select(value => value.Label)
                        .SequenceEqual(new[] { "Color recovery (%)", "Apply Red Filter (%)" })
                    && FindVisuals<AdjustmentControl>((Border)window.FindName("QuickAdjustmentsGroup")).Select(value => value.Label)
                        .SequenceEqual(new[] { "Exposure (EV)", "Lift shadows (%)", "Warmth", "Tint", "Saturation", "Contrast", "Haze reduction (%)" }),
                    "The adjustment groups separated related settings or included unrelated controls.");
                ((Button)window.FindName("FloatAdjustmentsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(groups.All(group => ReferenceEquals(Window.GetWindow(group), window.FloatingAdjustmentsWindow)),
                    "Floating adjustments did not preserve all three groups.");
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
                Check(editor.RedSourceGreen == 70, "Red source did not start at the blue-water default.");
                editor.WaterIndex = (int)WaterType.Green;
                await WaitForPreview(editor);
                Check(editor.RedSourceGreen == 30, "The default red source did not follow the water type.");
                editor.RedSourceGreen = 90;
                editor.WaterIndex = (int)WaterType.Blue;
                await WaitForPreview(editor);
                Check(editor.RedSourceGreen == 90 && ReadPixels(editor.EditedPreview!).SequenceEqual(ColorProcessor.Process(
                        frame.Pixels, frame.Width, frame.Height, settings with { RedSourceGreen = 0.9 })),
                    "A chosen red source did not reach the preview, or changing the water type replaced it.");
                editor.RedSourceGreen = 70;
                await WaitForPreview(editor);
                Check(ReadPixels(editor.EditedPreview!).SequenceEqual(ColorProcessor.Process(frame.Pixels, frame.Width, frame.Height, settings)),
                    "Returning the red source to the water-type default did not restore the preview.");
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
        await TestAsync("Scene presets show the suggestion, apply with Auto RGB as one undoable edit, and keep Correction amount", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "scene-presets");
            Directory.CreateDirectory(folder);
            string Save(string name, Func<int, int, (int R, int G, int B)> color)
            {
                const int width = 64, height = 48;
                byte[] pixels = new byte[width * height * 4];
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                    {
                        var (r, g, b) = color(x, y);
                        int i = (y * width + x) * 4;
                        (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)b, (byte)g, (byte)r, 255);
                    }
                string path = Path.Combine(folder, name + ".png");
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(new PhotoFrame(pixels, width, height, 96, 96).ToBitmap()));
                using var output = File.Create(path);
                encoder.Save(output);
                return path;
            }
            string deep = Save("a-deep", (x, y) => (8 + x % 6, 70 + y / 6, 150 + y / 4));
            Save("b-green", (x, y) => (30 + x, 140 + y, 90 + x / 2));
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.OpenFolderAsync(folder);
                await WaitForPreview(editor);
                await editor.ThumbnailsLoaded;
                window.UpdateLayout();
                var suggestion = (TextBlock)window.FindName("SceneSuggestionText");
                Button[] Presets() => FindVisuals<Button>((FrameworkElement)window.FindName("ScenePresets")).ToArray();
                static string Name(Button button) => System.Windows.Automation.AutomationProperties.GetName(button);
                var presets = Presets();
                var accent = (System.Windows.Media.Brush)window.FindResource("AccentBrush");
                Check(editor.SceneSuggestion?.Scene == DiveScene.DeepBlue && suggestion.IsVisible
                    && suggestion.Text.StartsWith("Suggested: Deep blue (", StringComparison.Ordinal)
                    && editor.Strength == 0 && editor.RedReconstruction == 0 && !editor.KeepWaterBlue && editor.Amount == 100,
                    $"Opening did not show the deep-blue suggestion or applied a preset by itself: {suggestion.Text}.");
                Check(presets.Select(button => (string)button.Content).SequenceEqual(DiveScenes.All.Select(DiveScenes.ShortName))
                    && presets.Select(Name).SequenceEqual(DiveScenes.All.Select(scene => DiveScenes.Name(scene) + " scene"
                        + (scene == DiveScene.DeepBlue ? " (suggested)" : "")))
                    && presets[0].Foreground == accent && presets.All(button => button.Background != accent),
                    "The scene buttons did not distinguish the suggestion from keyboard focus.");
                var badges = FindVisuals<TextBlock>(window).Where(text =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(text) == "ThumbnailScene" && text.IsVisible).Select(text => text.Text).ToArray();
                Check(editor.MediaItems.Select(item => item.SceneLabel).SequenceEqual(new[] { "Deep blue", "Green water" })
                    && badges.Contains("Deep blue") && badges.Contains("Green water"),
                    $"The ribbon did not badge each thumbnail with its scene: {string.Join(", ", badges)}.");

                var frame = PhotoService.Load(deep, true);
                editor.Warmth = 30;
                editor.Amount = 80;
                await WaitForPreview(editor);
                byte[] before = ReadPixels(editor.EditedPreview!);
                var expected = ColorProcessor.AutoFitRgb(frame.Pixels, frame.Width, frame.Height, DiveScenes.Apply(EditorSettings(editor), DiveScene.Reef));
                var reef = presets[(int)DiveScene.Reef];
                reef.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var timer = Stopwatch.StartNew();
                while (editor.IsBusy && timer.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(20);
                await WaitForPreview(editor);
                Check(reef.IsKeyboardFocused && reef.Background == accent
                    && presets.Where(button => button != reef).All(button => button.Background != reef.Background)
                    && suggestion.Text.StartsWith("Suggested: Deep blue (", StringComparison.Ordinal),
                    $"The pressed Reef preset did not retain the sole focus highlight: focus is on {Keyboard.FocusedElement}.");
                foreach (var key in new[] { Key.Space, Key.Enter })
                {
                    var press = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(reef)!, Environment.TickCount, key)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    reef.RaiseEvent(press);
                    Check(!press.Handled, $"{key} on the focused preset was intercepted by a window shortcut.");
                }
                Check(editor.Strength == 75 && editor.RedReconstruction == 50 && editor.KeepWaterBlue && editor.Warmth == 0 && editor.Amount == 80
                    && ((CheckBox)window.FindName("KeepWaterBlueCheck")).IsChecked == true
                    && ReadPixels(editor.EditedPreview!).SequenceEqual(ColorProcessor.Process(frame.Pixels, frame.Width, frame.Height, expected))
                    && editor.Status.StartsWith("Reef scene applied", StringComparison.Ordinal),
                    $"The Reef scene did not apply its preset, Auto RGB, and the kept Correction amount: {editor.Status}");
                editor.UndoEdit();
                await WaitForPreview(editor);
                Check(editor.Warmth == 30 && editor.Amount == 80 && editor.Strength == 0 && !editor.KeepWaterBlue
                    && ReadPixels(editor.EditedPreview!).SequenceEqual(before),
                    "One undo did not revert the whole scene preset and its Auto RGB fit.");
                editor.RedoEdit();
                await WaitForPreview(editor);
                var amount = FindVisuals<AdjustmentControl>(window).Single(control => control.Label == "Correction amount (%)");
                Check(editor.Strength == 75 && amount.Value == 80 && amount.NeutralValue == 100 && amount.Maximum == 100 && amount.Minimum == 0,
                    "Redo did not restore the scene or the Correction amount control had the wrong range.");
                FindVisuals<Slider>(amount).Single().SetCurrentValue(Slider.ValueProperty, 0d);
                await WaitForPreview(editor);
                Check(editor.Amount == 0 && ReadPixels(editor.EditedPreview!).SequenceEqual(frame.Pixels),
                    "Correction amount 0 did not show the original pixels.");
                amount.ResetToNeutral();
                editor.KeepWaterBlue = false;
                await WaitForPreview(editor);
                Check(editor.Amount == 100 && ReadPixels(editor.EditedPreview!).SequenceEqual(ColorProcessor.Process(
                        frame.Pixels, frame.Width, frame.Height, expected with { Amount = 1, KeepWaterBlue = false })),
                    "Resetting Correction amount or clearing Keep water blue did not reach the preview.");
                editor.Amount = 40;
                editor.KeepWaterBlue = true;
                editor.Reset();
                await WaitForPreview(editor);
                Check(editor.Amount == 100 && !editor.KeepWaterBlue, "Reset kept Correction amount or Keep water blue.");
                editor.Amount = 55;
                await editor.SelectMediaAsync(1);
                await WaitForPreview(editor);
                window.UpdateLayout();
                Check(editor.SceneSuggestion?.Scene == DiveScene.GreenWater && editor.Amount == 100
                    && Presets().Count(button => Name(button).EndsWith("(suggested)", StringComparison.Ordinal)) == 1
                    && Name(Presets()[(int)DiveScene.GreenWater]) == "Green water scene (suggested)",
                    "The next item kept the previous Correction amount or suggestion.");
            }
            finally { window.Close(); }
        });
        await TestAsync("Adjustment sections collapse to their headers, keep header tools and bindings, and work while floating", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                string[] names = ["RgbGain", "RgbLuminosity", "ColorCorrection"];
                var groups = names.Select(name => (Border)window.FindName(name + "Group")).ToArray();
                var toggles = names.Select(name => (ToggleButton)window.FindName(name + "Toggle")).ToArray();
                var contents = names.Select(name => (FrameworkElement)window.FindName(name + "Content")).ToArray();
                var sectionStyle = (Style)window.FindResource("SectionToggle");
                Check(FindVisuals<ToggleButton>((FrameworkElement)window.FindName("AdjustmentsPanel"))
                        .Where(toggle => toggle.Style == sectionStyle).ToHashSet().IsSupersetOf(toggles)
                    && toggles.Select((toggle, i) => FindVisuals<ToggleButton>(groups[i]).Contains(toggle)).All(inGroup => inGroup),
                    "Each technical adjustment group needs its own section toggle.");
                static void Toggle(ToggleButton toggle) => ((IToggleProvider)new ToggleButtonAutomationPeer(toggle)).Toggle();
                Check(toggles.All(toggle => toggle.IsEnabled && toggle.IsChecked == true)
                    && contents.All(content => content.IsVisible && !content.IsEnabled),
                    "Sections did not start expanded, or section headers were disabled before media opened.");
                Toggle(toggles[0]);
                window.UpdateLayout();
                Check(!contents[0].IsVisible, "A section could not collapse before media opened.");
                Toggle(toggles[0]);
                await editor.LoadAsync(CreateFixture("collapsible-sections.png", 32, 24));
                await WaitForPreview(editor);
                window.UpdateLayout();
                double[] expanded = groups.Select(group => group.ActualHeight).ToArray();
                foreach (var toggle in toggles)
                    Toggle(toggle);
                window.UpdateLayout();
                var tools = new[] { (FrameworkElement)window.FindName("PickNeutralButton"), (FrameworkElement)window.FindName("AutoRgbButton") };
                Check(contents.All(content => !content.IsVisible) && toggles.All(toggle => toggle.IsVisible && toggle.IsChecked == false)
                    && groups.Select((group, i) => group.ActualHeight < expanded[i] / 2).All(smaller => smaller)
                    && tools.All(tool => tool.IsVisible && tool.IsEnabled)
                    && ((FrameworkElement)window.FindName("ParadeChart")).IsVisible
                    && ((FrameworkElement)window.FindName("ScopeSelector")).IsVisible,
                    "Collapsed sections kept their settings visible, or hid header tools or the scope.");
                editor.Warmth = 25;
                await WaitForPreview(editor);
                Toggle(toggles[2]);
                window.UpdateLayout();
                Check(contents[2].IsVisible
                    && FindVisuals<AdjustmentControl>((FrameworkElement)window.FindName("QuickAdjustmentsContent")).Single(control => control.Label == "Warmth").Value == 25
                    && ((FrameworkElement)window.FindName("DepthRow")).IsVisible,
                    "A collapsed section lost a correction made while it was hidden.");
                ((Button)window.FindName("FloatAdjustmentsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var floating = window.FloatingAdjustmentsWindow!;
                floating.UpdateLayout();
                Check(ReferenceEquals(Window.GetWindow(toggles[0]), floating) && !contents[0].IsVisible && contents[2].IsVisible,
                    "Floating adjustments did not keep each section's collapsed state.");
                Toggle(toggles[0]);
                floating.UpdateLayout();
                Check(contents[0].IsVisible, "A section could not expand in floating adjustments.");
                floating.Close();
                window.UpdateLayout();
                Check(contents[0].IsVisible && !contents[1].IsVisible && contents[2].IsVisible,
                    "Docking the adjustments lost section states.");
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
            editor.Exposure = -2;
            await WaitForPreview(editor);
            var dark = ReadPixels(editor.EditedPreview!);
            editor.LiftShadows = 75;
            await WaitForPreview(editor);
            expected = ReadPixels(editor.EditedPreview!);
            Check(expected[1] > dark[1] && editor.GetUnsavedMediaChanges().Any(change => change.Label == "Lift shadows"),
                "Shadow lift did not brighten the paused video or appear in edit history.");
            editor.ExportFormat = VideoExportFormat.Lossless;
            editor.UseHardwareEncoding = false;
            editor.ExportFade = new VideoFadeSettings(FadeIn: false, FadeOut: false);
            string output = Path.Combine(TemporaryDirectory, "red-reconstruction-video.mp4");
            await editor.ExportAsync(output);
            var info = await VideoService.ProbeAsync(output);
            var saved = await VideoService.ReadFrameAsync(info, 0.5, false);
            Check(saved.Pixels.SequenceEqual(expected), "Lossless export did not preserve reconstructed red and shadow lift.");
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
