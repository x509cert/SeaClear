using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
                    && ColorProcessor.CreateExportConstants(legacy)[^1] == legacy.EffectiveRedSourceGreen,
                    $"The default red source changed the existing {water} water reconstruction.");
            }
            byte[] green = ColorProcessor.Process(pixels, 2, 1, settings with { RedSourceGreen = 1 });
            byte[] blue = ColorProcessor.Process(pixels, 2, 1, settings with { RedSourceGreen = 0 });
            Check(green[2] < blue[2] && green[6] > blue[6] && green[0] == blue[0] && green[1] == blue[1],
                "Red source did not take the reconstructed red from the selected channel only.");
            Check(ColorProcessor.CreateExportConstants(settings with { RedSourceGreen = 0.25 })[^1] == 0.25,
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
                    && message.Text == "The source has almost no red. Consider using the Apply Red Filter option in the Adjustments menu — click here to start making updates"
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
                        new UIElement[] { (Border)window.FindName("QuickAdjustmentsGroup"), groups[2], groups[1] }),
                    "Advanced should group Quick adjustments, Underwater recovery, and RGB channel luminosity in that order, without gain.");
                Check(window.FindName("DiveConditionsGroup") is null
                    && window.FindName("VideoExportGroup") is null
                    && FindVisuals<ComboBox>(groups[2]).Contains(waterChoice)
                    && FindVisuals<ComboBox>(groups[2]).Contains(depthUnit)
                    && FindVisuals<AdjustmentControl>(groups[0]).Select(value => value.Label)
                        .SequenceEqual(new[] { "Red (%)", "Green (%)", "Blue (%)" })
                    && FindVisuals<AdjustmentControl>(groups[1]).Select(value => value.Label)
                        .SequenceEqual(new[] { "Red luminosity (%)", "Green luminosity (%)", "Blue luminosity (%)" })
                    && FindVisuals<AdjustmentControl>(groups[2]).Select(value => value.Label)
                        .SequenceEqual(new[] { "Color recovery (%)", "Apply Red Filter (%)", editor.DistanceLabel,
                            "Dive light / strobe (%)", "Red source: green (%)" })
                    && FindVisuals<AdjustmentControl>((Border)window.FindName("QuickAdjustmentsGroup")).Select(value => value.Label)
                        .SequenceEqual(new[] { "Exposure (EV)", "Warmth", "Tint", "Saturation", "Contrast", "Haze reduction (%)" }),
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
                var sourceControl = FindVisuals<AdjustmentControl>(window).Single(value => value.Label == "Red source: green (%)");
                Check(editor.RedSourceGreen == 70 && sourceControl.Value == 70 && sourceControl.NeutralValue == 70,
                    "Red source did not start at the blue-water default.");
                editor.WaterIndex = (int)WaterType.Green;
                await WaitForPreview(editor);
                Check(editor.RedSourceGreen == 30 && sourceControl.Value == 30 && sourceControl.NeutralValue == 30,
                    "The default red source did not follow the water type.");
                FindVisuals<Slider>(sourceControl).Single().SetCurrentValue(Slider.ValueProperty, 90d);
                editor.WaterIndex = (int)WaterType.Blue;
                await WaitForPreview(editor);
                Check(editor.RedSourceGreen == 90 && sourceControl.NeutralValue == 70 && ReadPixels(editor.EditedPreview!).SequenceEqual(ColorProcessor.Process(
                        frame.Pixels, frame.Width, frame.Height, settings with { RedSourceGreen = 0.9 })),
                    "A chosen red source did not reach the preview, changing the water type replaced it, or its default stopped following the water type.");
                sourceControl.ResetToNeutral();
                await WaitForPreview(editor);
                Check(editor.RedSourceGreen == 70 && sourceControl.Value == 70
                    && ReadPixels(editor.EditedPreview!).SequenceEqual(ColorProcessor.Process(frame.Pixels, frame.Width, frame.Height, settings)),
                    "Resetting the red source did not return it to the water-type default.");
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
                    && ((FrameworkElement)window.FindName("DepthRow")).IsVisible
                    && ((FrameworkElement)window.FindName("WaterTypeRow")).IsVisible,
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
            editor.ExportFormat = VideoExportFormat.Lossless;
            editor.UseHardwareEncoding = false;
            editor.ExportFade = new VideoFadeSettings(FadeIn: false, FadeOut: false);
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
