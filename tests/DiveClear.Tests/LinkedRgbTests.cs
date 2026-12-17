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
    private static async Task ShowLinkedRgbWindowAsync(MainWindow window)
    {
        var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.ContentRendered += (_, _) => rendered.TrySetResult();
        window.Show();
        await rendered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        // Let startup filename handling finish before loading this test's fixture.
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (window.Editor.IsBusy && timer.Elapsed < TimeSpan.FromSeconds(10))
            await Task.Delay(20);
        Check(!window.Editor.IsBusy, "Window startup did not finish.");
    }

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
                $"{labels[i]} model/slider did not settle at {expected[i]}: model={model[i]}, slider={LinkedRgbSlider(window, labels[i]).Value}; {editor.Status}");
    }

    private static void CheckImageChange(EditorViewModel editor)
    {
        byte[] source = ReadPixels(editor.OriginalPreview!);
        byte[] edited = ReadPixels(editor.EditedPreview!);
        int[] visible = Enumerable.Range(0, source.Length / 4).Where(i => source[i * 4 + 3] != 0).ToArray();
        foreach (var (channel, offset) in new[] { (editor.ImageChange.Red, 2), (editor.ImageChange.Green, 1), (editor.ImageChange.Blue, 0) })
        {
            double originalMean = visible.Length == 0 ? 0 : visible.Average(i => source[i * 4 + offset]);
            double editedMean = visible.Length == 0 ? 0 : visible.Average(i => edited[i * 4 + offset]);
            Check(Math.Abs(channel.Original - originalMean) < 1e-8
                && Math.Abs(channel.Edited - editedMean) < 1e-8
                && Math.Abs(channel.Delta - (editedMean - originalMean)) < 1e-8,
                "Applied image RGB changes do not describe the actual original/corrected pixels.");
        }
    }

    private static CorrectionSettings EditorSettings(EditorViewModel editor) => new()
    {
        DepthMeters = editor.DepthMeters,
        DistanceMeters = editor.Distance,
        Water = (WaterType)editor.WaterIndex,
        Strength = editor.Strength / 100,
        RedReconstruction = editor.RedReconstruction / 100,
        ArtificialLight = editor.ArtificialLight / 100,
        Warmth = editor.Warmth / 100,
        Tint = editor.Tint / 100,
        Exposure = editor.Exposure,
        Contrast = editor.Contrast / 100,
        Saturation = editor.Saturation / 100,
        Dehaze = editor.Dehaze / 100,
        LiftShadows = editor.LiftShadows / 100,
        RedGain = editor.RedGain / 100,
        GreenGain = editor.GreenGain / 100,
        BlueGain = editor.BlueGain / 100,
        RedLuminosity = editor.RedLuminosity / 100,
        GreenLuminosity = editor.GreenLuminosity / 100,
        BlueLuminosity = editor.BlueLuminosity / 100,
        ProtectHighlights = editor.ProtectHighlights,
        KeepWaterBlue = editor.KeepWaterBlue,
        Amount = editor.Amount / 100
    };

    private static CorrectionSettings AutoRgbSettings(PhotoFrame frame)
        => ColorProcessor.AutoFitRgb(frame.Pixels, frame.Width, frame.Height, CorrectionSettings.Neutral);

    private static async Task RunLinkedRgbTests()
    {
        string photo = CreateFixture("linked-rgb.png", 32, 24);
        await TestAsync("Every successful load applies Auto RGB only and flashes the button once, including floating adjustments and video", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                int activations = 0;
                editor.AutoRgbApplied += (_, _) => activations++;
                editor.Strength = 90; editor.Exposure = 2; editor.Contrast = 35; editor.Saturation = 60; editor.Dehaze = 30;
                await editor.LoadAsync(photo);
                var frame = PhotoService.Load(photo, true);
                var expected = AutoRgbSettings(frame);
                Check(EditorSettings(editor) == expected
                    && ReadPixels(editor.EditedPreview!).SequenceEqual(PhotoService.Correct(frame, expected).Pixels)
                    && activations == 1, "The image inherited old/hidden grading or did not run Auto RGB exactly once.");
                var glow = (System.Windows.Controls.Border)window.FindName("AutoRgbGlow");
                var scale = (System.Windows.Media.ScaleTransform)window.FindName("AutoRgbPressScale");
                await Task.Delay(60);
                Check(glow.Opacity > 0 && scale.ScaleX < 1 && scale.ScaleY < 1,
                    "Automatic RGB did not show a short pressed/glowing effect.");
                await Task.Delay(350);
                Check(glow.Opacity == 0 && scale.ScaleX == 1 && scale.ScaleY == 1,
                    "The automatic RGB effect did not finish and restore the button.");
                ((Button)window.FindName("FloatAdjustmentsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                editor.Warmth = 40;
                await WaitForPreview(editor);
                await editor.LoadAsync(photo);
                Check(EditorSettings(editor) == expected && activations == 2,
                    "Reloading with floating controls retained manual color correction.");
                await editor.AutoFitRgbAsync();
                Check(activations == 3 && glow.HasAnimatedProperties, "Manual Auto RGB did not use the same feedback.");
                var retained = EditorSettings(editor);
                await editor.LoadAsync(Path.Combine(TemporaryDirectory, "missing-auto.png"));
                Check(EditorSettings(editor) == retained && activations == 3 && editor.HasImage,
                    "An unsuccessful load replaced correction settings or flashed Auto RGB.");
                string video = Path.Combine(TemporaryDirectory, "auto-only-load.mp4");
                await RunVideoToolAsync("ffmpeg",
                    ["-v", "error", "-f", "lavfi", "-i", "color=c=0x304050:s=32x24:r=10:d=2",
                        "-c:v", "libx264", "-pix_fmt", "yuv420p", video]);
                editor.Exposure = -1;
                await editor.LoadAsync(video);
                var info = await VideoService.ProbeAsync(video);
                expected = AutoRgbSettings(await VideoService.ReadFrameAsync(info, 0, true));
                Check(EditorSettings(editor) == expected && editor.IsPlaying && activations == 4,
                    "Video loading did not start playback using only its first-frame Auto RGB fit.");
                await WaitForPlaybackFrame(editor, 0.3);
                Check(EditorSettings(editor) == expected && activations == 4,
                    "Video playback repeatedly fitted RGB or changed its load-time correction.");
                editor.PausePlayback();
                editor.Reset();
                await WaitForPreview(editor);
                Check(EditorSettings(editor) == CorrectionSettings.Neutral,
                    "Reset restored hidden default grading rather than neutral controls.");
            }
            finally { window.Close(); }
        });
        await TestAsync("Gain rows always show editable percentages and keep measured changes separate", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.LoadAsync(photo);
                await WaitForPreview(editor);
                Check(EditorSettings(editor) == AutoRgbSettings(PhotoService.Load(photo, true)),
                    "Automatic RGB values did not reach the image and controls.");
                CheckImageChange(editor);
                foreach (bool floating in new[] { false, true })
                {
                    if (floating)
                        ((Button)window.FindName("FloatAdjustmentsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var host = window.FloatingAdjustmentsWindow ?? window;
                    foreach (var (label, change) in new[]
                    {
                        ("Red (%)", editor.ImageChange.Red),
                        ("Green (%)", editor.ImageChange.Green),
                        ("Blue (%)", editor.ImageChange.Blue)
                    })
                    {
                        var control = FindVisuals<AdjustmentControl>(host).Single(control => control.Label == label);
                        var slider = FindVisuals<Slider>(control).Single();
                        var readout = (TextBox)control.FindName("NumericValue");
                        host.UpdateLayout();
                        string expectedChange = $"{change.Delta:+0.#;-0.#;0}";
                        Check(slider.IsHitTestVisible && slider.Focusable && readout.Text == control.Value.ToString("0.###", readout.Language.GetEquivalentCulture())
                            && control.ValueText == expectedChange && control.ActualHeight <= 22,
                            "An editable gain row did not consistently display its applied percentage.");
                        var text = new System.Windows.Media.FormattedText(readout.Text,
                            readout.Language.GetEquivalentCulture(), FlowDirection.LeftToRight,
                            new System.Windows.Media.Typeface(readout.FontFamily, readout.FontStyle, readout.FontWeight, readout.FontStretch),
                            readout.FontSize, System.Windows.Media.Brushes.White,
                            System.Windows.Media.VisualTreeHelper.GetDpi(readout).PixelsPerDip);
                        Check(text.WidthIncludingTrailingWhitespace <= readout.ActualWidth - 2,
                            "A gain row clipped its editable percentage.");
                    }
                    var red = FindVisuals<AdjustmentControl>(host).Single(control => control.Label == "Red (%)");
                    var number = (TextBox)red.FindName("NumericValue");
                    number.Focus();
                    Check(number.Text == editor.RedGain.ToString("0.###", number.Language.GetEquivalentCulture()),
                        "Focusing an image-change readout did not expose the editable gain.");
                    number.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice,
                        new TextComposition(InputManager.Current, number, "125.125"))
                    { RoutedEvent = TextCompositionManager.PreviewTextInputEvent });
                    number.SetCurrentValue(TextBox.TextProperty, "125.125");
                    FindVisuals<Slider>(red).Single().Focus();
                    Check(Math.Abs(editor.RedGain - 125.125) < 1e-8,
                        "Leaving the gain editor committed the summary instead of the typed percentage.");
                    await WaitForPreview(editor);
                    Check(number.Text == editor.RedGain.ToString("0.###", number.Language.GetEquivalentCulture()),
                        "The gain editor changed meaning after editing.");
                    CheckImageChange(editor);
                    var before = editor.ImageChange;
                    editor.DepthMeters = floating ? 5 : 35;
                    editor.RedLuminosity = floating ? -1 : 2;
                    await WaitForPreview(editor);
                    Check(editor.ImageChange != before, "Depth and channel changes did not refresh applied RGB feedback.");
                    CheckImageChange(editor);
                    await editor.AutoFitRgbAsync();
                    await WaitForPreview(editor);
                    CheckImageChange(editor);
                    editor.ShowOriginal = true;
                    CheckImageChange(editor);
                    editor.ShowOriginal = false;
                }
                editor.Reset();
                await WaitForPreview(editor);
                CheckImageChange(editor);
                Check(new RgbChannelChange(10, 25).Summary == "+15"
                    && new RgbChannelChange(25, 10).Summary == "-15"
                    && RgbImageChange.Empty.Red.Summary == "0",
                    "RGB change readouts did not distinguish increases, decreases, and unchanged channels.");
                byte[] original = [0, 0, 0, 255, 0, 0, 255, 0];
                byte[] corrected = [10, 20, 30, 255, 255, 255, 255, 0];
                var black = RgbImageChange.Calculate(original, corrected, CancellationToken.None);
                Check(black.Red.Original == 0 && black.Red.Edited == 30 && black.Red.Delta == 30,
                    "Black pixels or transparent samples produced invalid image-change feedback.");
                Check(RgbImageChange.Calculate([0, 0, 0, 0], [255, 255, 255, 0], CancellationToken.None)
                    == RgbImageChange.Empty, "Transparent-only images did not have empty RGB changes.");
            }
            finally { window.Close(); }
        });
        await TestAsync("RGB controls show applied values and thumb positions, drag normally, and use Shift for fine adjustment", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.LoadAsync(photo);
                foreach (bool floating in new[] { false, true })
                {
                    if (floating)
                        ((Button)window.FindName("FloatAdjustmentsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    editor.LinkRgbGains = editor.LinkRgbLuminosity = false;
                    var host = window.FloatingAdjustmentsWindow ?? window;
                    AdjustmentControl Adjustment(string label) => FindVisuals<AdjustmentControl>(host).Single(c => c.Label == label);
                    editor.Exposure = 1;
                    editor.RedGain = 170;
                    editor.GreenGain = 130;
                    editor.BlueGain = 190;
                    editor.RedLuminosity = 5;
                    editor.GreenLuminosity = 7;
                    editor.BlueLuminosity = 3;
                    await WaitForPreview(editor);
                    await editor.AutoFitRgbAsync();
                    await WaitForPreview(editor);
                    host.UpdateLayout();
                    Check(editor.Status.StartsWith("Auto RGB: gain R ") && editor.Status.Contains("luminosity R "),
                        $"Auto RGB did not report fitted channel values (floating={floating}): {editor.Status}");
                    foreach (var (label, expected) in new[]
                    {
                        ("Red (%)", editor.RedGain), ("Green (%)", editor.GreenGain), ("Blue (%)", editor.BlueGain),
                        ("Red luminosity (%)", editor.RedLuminosity), ("Green luminosity (%)", editor.GreenLuminosity),
                        ("Blue luminosity (%)", editor.BlueLuminosity)
                    })
                    {
                        var control = Adjustment(label);
                        var readout = (TextBox)control.FindName("NumericValue");
                        var channelSlider = FindVisuals<Slider>(control).Single();
                        var track = (Track)channelSlider.Template.FindName("PART_Track", channelSlider);
                        double expectedThumb = (expected - channelSlider.Minimum) / (channelSlider.Maximum - channelSlider.Minimum)
                            * (track.ActualWidth - track.Thumb.ActualWidth);
                        Check(control.FineControl && readout.IsVisible && Math.Abs(control.Value - expected) < 1e-8
                            && Math.Abs(channelSlider.Value - expected) < 1e-8
                            && Math.Abs(track.Value - expected) < 1e-8
                            && Math.Abs(track.Thumb.TranslatePoint(new Point(), track).X - expectedThumb) < 1
                            && readout.Text == expected.ToString("0.###", readout.Language.GetEquivalentCulture()),
                            $"Auto RGB left the visible {label} number/slider stale (floating={floating}): {readout.Text} / {channelSlider.Value} / {expected}.");
                    }
                    editor.Reset();
                    await WaitForPreview(editor);
                    var gain = Adjustment("Red (%)");
                    var luminosity = Adjustment("Green luminosity (%)");
                    foreach (var control in new[] { gain, luminosity })
                    {
                        var dragSlider = FindVisuals<Slider>(control).Single();
                        var track = (Track)dragSlider.Template.FindName("PART_Track", dragSlider);
                        host.UpdateLayout();
                        double left = track.Thumb.TranslatePoint(new Point(), track).X;
                        control.ApplyDragDelta(12, false);
                        host.UpdateLayout();
                        Check(Math.Abs(track.Thumb.TranslatePoint(new Point(), track).X - left - 12) < 1,
                            "Normal dragging did not move the RGB thumb with the pointer.");
                        double normal = control.Value;
                        control.ApplyDragDelta(12, true);
                        Check(Math.Abs(control.Value - normal - 12 * control.Step) < 1e-8,
                            "Holding Shift did not use fine relative movement.");
                        host.UpdateLayout();
                        left = track.Thumb.TranslatePoint(new Point(), track).X;
                        control.ApplyDragDelta(-12, false);
                        host.UpdateLayout();
                        Check(Math.Abs(track.Thumb.TranslatePoint(new Point(), track).X - left + 12) < 1,
                            "Releasing Shift did not restore normal dragging.");
                        var readout = (TextBox)control.FindName("NumericValue");
                        Check(readout.Text == control.Value.ToString("0.###", readout.Language.GetEquivalentCulture()),
                            "Dragging updated the image without updating its numeric readout.");
                        control.ResetToNeutral();
                    }
                    gain.ApplyStepDelta(1, false);
                    luminosity.ApplyStepDelta(1, false);
                    Check(Math.Abs(editor.RedGain - 101) < 1e-8 && Math.Abs(editor.GreenLuminosity - 1) < 1e-8,
                        "Unmodified RGB keyboard steps were not normal steps.");
                    gain.ApplyStepDelta(1, true);
                    luminosity.ApplyStepDelta(1, true);
                    Check(Math.Abs(editor.RedGain - 101.1) < 1e-8 && Math.Abs(editor.GreenLuminosity - 1.01) < 1e-8,
                        "Shift did not provide fine RGB keyboard steps.");
                    var slider = FindVisuals<Slider>(luminosity).Single();
                    slider.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(host), Environment.TickCount, Key.Up)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    Check(Math.Abs(editor.GreenLuminosity - 2.01) < 1e-8, "An unmodified Up key did not apply the normal luminosity step.");
                    var number = (TextBox)luminosity.FindName("NumericValue");
                    number.Focus();
                    number.SetCurrentValue(TextBox.TextProperty, "0.025");
                    number.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(host), Environment.TickCount, Key.Enter)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    Check(Math.Abs(editor.GreenLuminosity - 0.025) < 1e-8,
                        $"An exact numeric luminosity was not applied: {editor.GreenLuminosity} / {number.Text} / {editor.Status}.");
                    number.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice,
                        new TextComposition(InputManager.Current, number, "0.035"))
                    { RoutedEvent = TextCompositionManager.PreviewTextInputEvent });
                    number.SetCurrentValue(TextBox.TextProperty, "0.035");
                    slider.Focus();
                    Check(Math.Abs(editor.GreenLuminosity - 0.035) < 1e-8,
                        "Leaving an edited numeric field did not apply its value.");
                    number.Focus();
                    editor.GreenLuminosity = 0.02512345;
                    slider.Focus();
                    Check(Math.Abs(editor.GreenLuminosity - 0.02512345) < 1e-10,
                        "Leaving an unchanged readout rounded or overwrote the current model value.");
                    number.SetCurrentValue(TextBox.TextProperty, "0.025");
                    Check(luminosity.CommitNumericValue(), "Could not restore the precise test value.");
                    foreach (string invalid in new[] { "NaN", "Infinity", "101", "-101", "not a number" })
                    {
                        number.SetCurrentValue(TextBox.TextProperty, invalid);
                        Check(!luminosity.CommitNumericValue() && Math.Abs(editor.GreenLuminosity - 0.025) < 1e-8
                            && number.Text == "0.025", "Invalid numeric input escaped its range or left a stale displayed value.");
                    }
                    var input = PhotoService.Load(photo, true);
                    await WaitForPreview(editor);
                    Check(ReadPixels(editor.EditedPreview!).SequenceEqual(ColorProcessor.Process(input.Pixels, input.Width, input.Height,
                        CorrectionSettings.Neutral with { RedGain = 1.011, GreenLuminosity = 0.00025 })),
                        "Fine controls changed the processing scale or failed to update the corrected image.");
                    editor.LinkRgbGains = editor.LinkRgbLuminosity = true;
                    gain.ResetToNeutral();
                    luminosity.ResetToNeutral();
                    CheckLinkedRgb(window, false, 100, 100, 100);
                    CheckLinkedRgb(window, true, 0, 0, 0);
                    Check(editor.LinkRgbGains && editor.LinkRgbLuminosity,
                        "A neutral reset disabled the user's linking options.");
                }
                await WaitForPreview(editor);
            }
            finally { window.Close(); }
        });
        await TestAsync("Independent Link RGB options shift all bound channels and update preview pixels and parade", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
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
                    Check(Math.Abs(gainRight.X - luminosityRight.X) < 0.5 && Math.Abs(gain.ActualWidth - luminosity.ActualWidth) < 0.5,
                        "Luminosity Link RGB is not flush right like the gain Link RGB.");
                    Check(Math.Abs(gainRight.Y - protectRight.Y) < 0.5 && protectRight.X <= gainRight.X - gain.ActualWidth,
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
                var expected = EditorSettings(editor) with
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
            try
            {
                await ShowLinkedRgbWindowAsync(window);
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
                CheckLinkedRgb(window, false, 100, 10, 60);
                RgbLinkOption(window, false).IsChecked = false;
                Set("Blue (%)", 10);
                CheckLinkedRgb(window, false, 100, 10, 10);
                Throws<ArgumentOutOfRangeException>(() => editor.RedGain = 201);
                Throws<ArgumentOutOfRangeException>(() => editor.BlueLuminosity = double.NaN);
                await WaitForPreview(editor);
            }
            finally { window.Close(); }
        });

        await TestAsync("Auto RGB and Reset set each linked channel atomically while retaining link choices", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.LoadAsync(photo);
                editor.RedGain = 150; editor.GreenGain = 50; editor.BlueGain = 80;
                editor.RedLuminosity = -10; editor.GreenLuminosity = 20; editor.BlueLuminosity = 5;
                await WaitForPreview(editor);
                RgbLinkOption(window, false).IsChecked = true;
                RgbLinkOption(window, true).IsChecked = true;
                var input = PhotoService.Load(photo, true);
                var expected = ColorProcessor.AutoFitRgb(input.Pixels, input.Width, input.Height, EditorSettings(editor) with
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
                string next = CreateFixture("linked-rgb-next.png", 16, 12);
                await editor.LoadAsync(next);
                await WaitForPreview(editor);
                var nextFit = AutoRgbSettings(PhotoService.Load(next, true));
                CheckLinkedRgb(window, false, nextFit.RedGain * 100, nextFit.GreenGain * 100, nextFit.BlueGain * 100);
                CheckLinkedRgb(window, true, nextFit.RedLuminosity * 100, nextFit.GreenLuminosity * 100, nextFit.BlueLuminosity * 100);
                Check(editor.LinkRgbGains && editor.LinkRgbLuminosity,
                    "Opening the next media item lost linked editing.");
            }
            finally { window.Close(); }
        });

        await TestAsync("Pick neutral grays the clicked spot with a sight cursor and cancels with Esc, the toggle, or a media change", async () =>
        {
            // Left half has a moderate cast; the right half is black and cannot be balanced.
            var pixels = new byte[40 * 30 * 4];
            for (int i = 0; i < 40 * 30; i++)
            {
                if (i % 40 < 20)
                    (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2]) = ((byte)175, (byte)150, (byte)110);
                pixels[i * 4 + 3] = 255;
            }
            string path = Path.Combine(TemporaryDirectory, "pick-neutral.png");
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(new PhotoFrame(pixels, 40, 30, 96, 96).ToBitmap()));
            using (var output = File.Create(path))
                encoder.Save(output);
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.LoadAsync(path);
                // Auto RGB on load already pushes red toward its limit; pick from neutral gains instead.
                editor.Reset();
                await WaitForPreview(editor);
                window.UpdateLayout();
                var toggle = (ToggleButton)window.FindName("PickNeutralButton");
                var surface = (Border)window.FindName("PreviewSurface");
                var edited = (Image)window.FindName("EditedPreviewImage");
                var original = (Image)window.FindName("OriginalPreviewImage");
                Point At(Image image, double u, double v)
                    => image.TranslatePoint(new Point(image.ActualWidth * u, image.ActualHeight * v), window);
                void Toggle() => ((IToggleProvider)new ToggleButtonAutomationPeer(toggle)).Toggle();
                bool Escape(Window target)
                {
                    var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target)!, 0, Key.Escape)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    target.RaiseEvent(key);
                    return key.Handled;
                }
                bool CursorCleared() => !surface.ForceCursor
                    && surface.ReadLocalValue(FrameworkElement.CursorProperty) == DependencyProperty.UnsetValue;
                var gray = At(edited, 10.5 / 40, 15.5 / 30);
                Check(editor.IsVerticalSplit && original.IsVisible && edited.IsVisible && !window.PickNeutralAt(gray),
                    "A preview click picked a neutral point outside pick mode.");
                var frame = PhotoService.Load(path, true);
                var before = EditorSettings(editor);
                var expected = ColorProcessor.FitNeutral(frame.Pixels, frame.Width, frame.Height, before, 10, 15);
                Check(expected is { IsLimited: false }, "The pick-neutral fixture needs gains outside the slider range.");
                Toggle();
                Check(editor.IsPickingNeutral && toggle.IsChecked == true && editor.Status.StartsWith("Pick neutral: click")
                    && surface.ReadLocalValue(FrameworkElement.CursorProperty) is Cursor && surface.ForceCursor,
                    "Pick neutral did not enter pick mode with a forced sight cursor.");
                Check(!window.PickNeutralAt(new Point(1, 1)) && editor.IsPickingNeutral,
                    "A click outside the preview images left pick mode.");
                Check(!window.PickNeutralAt(At(original, 30.5 / 40, 15.5 / 30)) && editor.IsPickingNeutral
                    && editor.Status.Contains("too dark") && EditorSettings(editor) == before,
                    "Picking a black spot changed the gains or left pick mode.");
                Check(window.PickNeutralAt(gray) && !editor.IsPickingNeutral && toggle.IsChecked == false && CursorCleared()
                    && Math.Abs(editor.RedGain - expected!.Settings.RedGain * 100) < 1e-8
                    && Math.Abs(editor.GreenGain - expected.Settings.GreenGain * 100) < 1e-8
                    && Math.Abs(editor.BlueGain - expected.Settings.BlueGain * 100) < 1e-8
                    && editor.Status.Contains("now neutral"),
                    $"Picking a neutral spot did not apply the fitted gains and leave pick mode; {editor.Status}");
                await WaitForPreview(editor);
                var preview = editor.EditedPreview!;
                byte[] result = ReadPixels(preview);
                int index = ((int)(preview.PixelHeight * 15.5 / 30) * preview.PixelWidth + (int)(preview.PixelWidth * 10.5 / 40)) * 4;
                Check(Math.Abs(result[index + 2] - result[index + 1]) <= 1 && Math.Abs(result[index] - result[index + 1]) <= 1,
                    $"The picked spot did not render neutral: B{result[index]} G{result[index + 1]} R{result[index + 2]}.");
                var picked = EditorSettings(editor);
                Toggle();
                Check(Escape(window) && !editor.IsPickingNeutral && toggle.IsChecked == false && CursorCleared()
                    && editor.Status == "Pick neutral cancelled; gains unchanged." && EditorSettings(editor) == picked,
                    "Esc did not cancel pick mode without changing gains.");
                Toggle();
                Toggle();
                Check(!editor.IsPickingNeutral && CursorCleared(), "Clicking Pick neutral again did not cancel it.");
                Toggle();
                var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent };
                surface.RaiseEvent(click);
                Check(click.Handled, "A pick-mode click on the preview could also start a scrub.");
                ((Button)window.FindName("FloatAdjustmentsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var floating = window.FloatingAdjustmentsWindow!;
                editor.IsPickingNeutral = true;
                Check(ReferenceEquals(Window.GetWindow(toggle), floating) && toggle.IsChecked == true
                    && Escape(floating) && !editor.IsPickingNeutral,
                    "Esc in floating adjustments did not cancel pick mode.");
                Toggle();
                window.UpdateLayout();
                Check(window.PickNeutralAt(At(edited, 10.5 / 40, 15.5 / 30)) && !editor.IsPickingNeutral,
                    "Pick neutral from floating adjustments could not use the main preview.");
                floating.Close();
                Toggle();
                await editor.LoadAsync(path);
                await WaitForPreview(editor);
                Check(!editor.IsPickingNeutral && toggle.IsChecked == false && CursorCleared(),
                    "Opening media left pick mode active.");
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
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.LoadAsync(video);
                editor.Reset();
                await WaitForPlaybackFrame(editor, 0.2);
                RgbLinkOption(window, false).IsChecked = true;
                RgbLinkOption(window, true).IsChecked = true;
                LinkedRgbSlider(window, "Red (%)").SetCurrentValue(Slider.ValueProperty, 110d);
                LinkedRgbSlider(window, "Green luminosity (%)").SetCurrentValue(Slider.ValueProperty, 5d);
                await WaitForPlaybackFrame(editor, 0.6);
                CheckLinkedRgb(window, false, 110, 110, 110);
                CheckLinkedRgb(window, true, 5, 5, 5);
                var input = editor.OriginalPreview!;
                byte[] expected = ColorProcessor.Process(ReadPixels(input), input.PixelWidth, input.PixelHeight, CorrectionSettings.Neutral with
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
                CheckImageChange(editor);
                editor.PausePlayback();
                editor.VideoPosition = 1.5;
                await WaitForPreview(editor);
                CheckImageChange(editor);
            }
            finally { window.Close(); }
        });
        await TestAsync("Folder videos with nearly absent red retain visible corrections during playback, navigation, and export", async () =>
        {
            byte[] pixels = Enumerable.Range(0, 4096).SelectMany(i => new byte[]
            {
                (byte)(110 + i % 111), (byte)(90 + i % 101), (byte)(i == 4095 ? 20 : 0), 255
            }).ToArray();
            string photoSource = Path.Combine(TemporaryDirectory, "cyan-video-source.png");
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(new PhotoFrame(pixels, 64, 64, 96, 96).ToBitmap()));
            using (var file = File.Create(photoSource))
                encoder.Save(file);
            string folder = Path.Combine(TemporaryDirectory, "cyan-video-folder");
            Directory.CreateDirectory(folder);
            string first = Path.Combine(folder, "01-cyan.mkv");
            await RunVideoToolAsync("ffmpeg", ["-v", "error", "-loop", "1", "-i", photoSource,
                "-t", "1", "-r", "10", "-c:v", "ffv1", first]);
            string second = Path.Combine(folder, "02-cyan.mkv");
            File.Copy(first, second);
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.OpenFolderAsync(folder);
                await editor.ThumbnailsLoaded;
                foreach (string source in new[] { first, second })
                {
                    await WaitForPlaybackFrame(editor, 0.3);
                    byte[] visible = ReadPixels(editor.EditedPreview!);
                    Check(editor.IsPlaying && MeanPopulatedChannels(visible) > 100,
                        "Opening or advancing folder videos left the edited playback black.");
                    editor.PausePlayback();
                    await WaitForPreview(editor);
                    var settings = EditorSettings(editor);
                    Check(settings.RedGain == 2
                        && MeanPopulatedChannels(ReadPixels(editor.EditedPreview!)) > 100,
                        "Paused folder video retained black Auto RGB settings.");
                    byte[] original = await File.ReadAllBytesAsync(source);
                    string output = Path.Combine(TemporaryDirectory, Path.GetFileNameWithoutExtension(source) + "-corrected.mp4");
                    editor.UseHardwareEncoding = false;
                    editor.ExportFade = new VideoFadeSettings(FadeIn: false, FadeOut: false);
                    await editor.ExportAsync(output);
                    var saved = await VideoService.ProbeAsync(output);
                    var exported = await VideoService.ReadFrameAsync(saved, 0.3, false);
                    Check(MeanPopulatedChannels(exported.Pixels) > 100, "A visible folder correction exported as black video.");
                    byte[] after = await File.ReadAllBytesAsync(source);
                    Check(original.SequenceEqual(after), "Correcting a folder video changed the original.");
                    if (source == first)
                    {
                        editor.Exposure = -3;
                        await editor.MoveMediaAsync(1);
                    }
                }
            }
            finally { window.Close(); }

            static double MeanPopulatedChannels(byte[] bytes)
                => Enumerable.Range(0, bytes.Length / 4).Average(i => (bytes[i * 4] + bytes[i * 4 + 1]) / 2.0);
        });
    }
}
