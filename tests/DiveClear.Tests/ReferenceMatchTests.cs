using System.IO;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DiveClear.App;
using DiveClear.Core;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static void RunReferenceColorCoreTests()
    {
        Test("Reference matching keeps a chosen blue cast, respects strength, and does not change other grading or alpha", () =>
        {
            byte[] referencePixels = [150, 110, 80, 255, 255, 0, 0, 0];
            byte[] greenPixels = [90, 150, 80, 73, 0, 255, 255, 0];
            var before = CorrectionSettings.Neutral with { Exposure = -0.2, RedLuminosity = 0.001 };
            var reference = ColorProcessor.CaptureColorReference(referencePixels, 2, 1, before);
            var self = ColorProcessor.MatchColorReference(referencePixels, 2, 1, before, reference);
            Check(Math.Abs(self.Settings.RedGain - before.RedGain) < 1e-10
                && Math.Abs(self.Settings.GreenGain - before.GreenGain) < 1e-10
                && Math.Abs(self.Settings.BlueGain - before.BlueGain) < 1e-10,
                "The reference frame changed its own correction.");
            var full = ColorProcessor.MatchColorReference(greenPixels, 2, 1, before, reference);
            var half = ColorProcessor.MatchColorReference(greenPixels, 2, 1, before, reference, 0.5);
            Check(full.Settings with { RedGain = before.RedGain, GreenGain = before.GreenGain, BlueGain = before.BlueGain } == before
                && Math.Abs(half.Settings.GreenGain - (before.GreenGain + full.Settings.GreenGain) / 2) < 1e-10
                && ColorProcessor.MatchColorReference(greenPixels, 2, 1, before, reference, 0).Settings == before,
                "Matching changed other grading, or strength did not blend from the original correction.");
            byte[] matched = ColorProcessor.Process(greenPixels, 2, 1, full.Settings);
            byte[] target = ColorProcessor.Process(referencePixels, 2, 1, before);
            static double LinearLevel(byte level)
            {
                double value = level / 255.0;
                return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            }
            Check(matched[0] > matched[1] && matched[3] == 73
                && Math.Abs(LinearLevel(matched[0]) / LinearLevel(matched[1])
                    - LinearLevel(target[0]) / LinearLevel(target[1])) < 0.08,
                "The green frame did not acquire the reference's blue cast, or alpha changed.");
            var opaqueOnly = ColorProcessor.CaptureColorReference(referencePixels[..4], 1, 1, before);
            Check(ColorProcessor.MatchColorReference(greenPixels[..4], 1, 1, before, opaqueOnly).Settings == full.Settings,
                "Transparent outliers affected reference matching.");
        });

        Test("Reference matching handles gain limits, missing channels, black frames, invalid input, and cancellation", () =>
        {
            var neutral = CorrectionSettings.Neutral;
            var reference = ColorProcessor.CaptureColorReference([150, 110, 80, 255], 1, 1, neutral);
            var limited = ColorProcessor.MatchColorReference([10, 140, 80, 255], 1, 1, neutral, reference);
            Check(limited.IsLimited && limited.Settings.BlueGain <= 2 && limited.Settings.GreenGain is >= 0 and <= 2,
                "Matching did not bound gains or report the limit.");
            Check(ColorProcessor.MatchColorReference([0, 0, 0, 255], 1, 1, neutral, reference).Settings == neutral
                && ColorProcessor.MatchColorReference([255, 255, 255, 0], 1, 1, neutral, reference).Settings == neutral,
                "Black or transparent frames acquired a fabricated color.");
            var missing = ColorProcessor.MatchColorReference([0, 120, 80, 255], 1, 1, neutral, reference);
            Check(missing.IsLimited && double.IsFinite(missing.Settings.BlueGain), "A missing channel caused an invalid fit.");
            Throws<InvalidOperationException>(() => ColorProcessor.CaptureColorReference([0, 0, 0, 255], 1, 1, neutral));
            Throws<InvalidOperationException>(() => ColorProcessor.CaptureColorReference([255, 255, 255, 0], 1, 1,
                neutral with { BlueLuminosity = 0.5 }));
            Throws<ArgumentException>(() => ColorProcessor.CaptureColorReference(new byte[3], 1, 1, neutral));
            Throws<ArgumentOutOfRangeException>(() => ColorProcessor.MatchColorReference(new byte[4], 1, 1, neutral, reference, double.NaN));
            Throws<OperationCanceledException>(() => ColorProcessor.CaptureColorReference(new byte[4], 1, 1, neutral, new(true)));
            Throws<OperationCanceledException>(() => ColorProcessor.MatchColorReference(new byte[4], 1, 1, neutral, reference, token: new(true)));
            ClipSample[] samples = [new(0, false), new(1, true), new(2, false)];
            CorrectionSettings[] fits = [neutral, neutral with { BlueGain = 1.8 }, neutral];
            Check(ClipAnalysis.BuildKeyframes(samples, fits, preserveRequiredFits: true)[1].Settings == fits[1],
                "Smoothing changed the required reference look.");
        });
    }

    private static async Task RunReferenceMatchEditorTests()
    {
        string source = Path.Combine(TemporaryDirectory, "reference-match.mkv");
        await RunVideoToolAsync("ffmpeg", ["-v", "error", "-filter_complex",
            "color=c=0x50965A:size=64x48:rate=10:duration=3[a];color=c=0x506E96:size=64x48:rate=10:duration=5[b];[a][b]concat=n=2:v=1:a=0[v]",
            "-map", "[v]", "-c:v", "ffv1", source]);
        byte[] originalBytes = await File.ReadAllBytesAsync(source);
        await TestAsync("Reference match UI captures a look, creates editable keyframes, and updates strength without compounding", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.LoadAsync(source);
                editor.PausePlayback();
                editor.Reset();
                editor.VideoPosition = 6;
                await WaitForPreview(editor);
                var matchButton = (Button)window.FindName("MatchVideoColorButton");
                var commands = (WrapPanel)window.FindName("ReviewControls");
                var save = (Button)window.FindName("SaveEditedButton");
                var undo = (Button)window.FindName("UndoReviewButton");
                foreach (double width in new[] { window.Width, window.MinWidth })
                {
                    window.Width = width;
                    window.UpdateLayout();
                    Rect Bounds(FrameworkElement element) =>
                        element.TransformToAncestor(commands).TransformBounds(new Rect(element.RenderSize));
                    Check(matchButton.IsVisible && matchButton.IsEnabled && matchButton.IsDescendantOf(commands)
                        && !matchButton.IsDescendantOf((Border)window.FindName("AdjustmentsGroup"))
                        && Math.Abs(matchButton.ActualHeight - save.ActualHeight) < 1
                        && matchButton.Background is System.Windows.Media.SolidColorBrush { Color.A: > 0 }
                        && matchButton.FontWeight == save.FontWeight
                        && new Rect(commands.RenderSize).Contains(Bounds(matchButton))
                        && (Bounds(matchButton).Left >= Bounds(undo).Right || Bounds(matchButton).Top >= Bounds(undo).Bottom),
                        "Match color was not a visible, unclipped button styled like the main commands.");
                }
                matchButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var dialog = window.ColorMatchWindow!;
                Check(dialog.IsVisible && !dialog.MatchClipButton.IsEnabled, "Matching was enabled before choosing a reference.");
                Check(dialog.ReferenceFramePlaceholder.IsVisible, "The empty reference thumbnail had no placeholder.");
                dialog.CaptureReferenceButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(dialog.MatchProgressBar.IsIndeterminate && dialog.MatchProgressLabel.Text == "",
                    "Reference capture displayed a clip-matching percentage.");
                await dialog.Operation;
                dialog.UpdateLayout();
                Check(editor.ColorReferencePreview is not null && editor.ColorReferenceLabel.Contains("00:00:06.000")
                    && editor.CanMatchColorReference && dialog.MatchClipButton.IsEnabled, "The selected reference was not captured.");
                Check(!dialog.ReferenceFramePlaceholder.IsVisible, "The placeholder covered the captured reference thumbnail.");
                Check(!editor.IsColorMatchComplete && !dialog.MatchCompleteBanner.IsVisible,
                    "Capturing a reference incorrectly showed matching as complete.");
                Check(dialog.ActualHeight < dialog.Height - 1 || dialog.ReferenceMatchContent.ScrollableHeight < 1,
                    "The reference-match instructions required scrolling at the default dialog size.");
                byte[] referencePreview = ReadPixels(editor.EditedPreview!);
                var changes = new List<NotifyCollectionChangedAction>();
                ((INotifyCollectionChanged)editor.CorrectionKeyframes).CollectionChanged += (_, e) => changes.Add(e.Action);
                var percentages = new List<int>();
                editor.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(editor.ReferenceMatchProgressPercent) && editor.ReferenceMatchProgressPercent is int percent)
                        percentages.Add(percent);
                };
                dialog.MatchClipButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(dialog.MatchProgressBar.IsVisible && !dialog.MatchProgressBar.IsIndeterminate
                    && dialog.MatchProgressLabel.Text == "0%", "Match clip did not start with a visible percentage.");
                await dialog.Operation;
                await WaitForPreview(editor);
                var keys = editor.CorrectionKeyframes.ToArray();
                Check(changes.SequenceEqual([NotifyCollectionChangedAction.Reset]),
                    "Reference matching published intermediate timelines.");
                dialog.UpdateLayout();
                Check(editor.IsColorMatchComplete && dialog.MatchCompleteBanner.IsVisible && !editor.IsMatchingColor,
                    "Successful matching did not show its completion banner.");
                Check(percentages.First() == 0 && percentages.Last() == 100 && percentages.SequenceEqual(percentages.Order())
                    && percentages.Any(p => p is > 0 and < 50) && percentages.Any(p => p is > 50 and < 100)
                    && dialog.MatchProgressBar.Value == 100 && dialog.MatchProgressLabel.Text == "100%",
                    $"Match progress did not advance through sampling and refinement: {string.Join(", ", percentages)}.");
                Check(dialog.ActualHeight < dialog.Height - 1 || dialog.ReferenceMatchContent.ScrollableHeight < 1,
                    "The completed reference-match dialog required scrolling at its default size.");
                Check(keys.Length >= 3 && keys.Any(key => key.Seconds == 6 && key.Settings == CorrectionSettings.Neutral)
                    && referencePreview.SequenceEqual(ReadPixels(editor.EditedPreview!))
                    && !editor.IsBusy, $"Matching changed the reference look or failed to create keyframes: {editor.ReferenceMatchStatus}");
                var options = (Border)window.FindName("VideoKeyframeControls");
                var markers = (Canvas)window.FindName("VideoKeyframeMarkers");
                window.UpdateLayout();
                Check(!editor.ShowKeyframeOptions && !options.IsVisible && markers.IsVisible && markers.Children.Count == keys.Length,
                    "Hidden keyframe options hid automatically generated keyframe markers.");
                editor.ShowKeyframeOptions = true;
                window.UpdateLayout();
                Check(options.IsVisible && editor.CorrectionKeyframes.SequenceEqual(keys),
                    "Showing the manual options changed the generated keyframes.");
                editor.ShowKeyframeOptions = false;
                window.UpdateLayout();
                Check(!options.IsVisible && markers.IsVisible && editor.CorrectionKeyframes.SequenceEqual(keys)
                    && referencePreview.SequenceEqual(ReadPixels(editor.EditedPreview!)),
                    "Hiding the manual options changed the keyframe data, markers, or preview.");
                Check(keys.Any(key => Math.Abs(key.Seconds - 2.9) < 1e-8) && keys.Any(key => key.Seconds == 3),
                    "An abrupt color shift did not receive adjacent-frame correction points.");
                editor.VideoPosition = 0;
                await WaitForPreview(editor);
                byte[] greenMatched = ReadPixels(editor.EditedPreview!);
                Check(greenMatched[0] > greenMatched[1], "The green section did not match the blue reference.");
                var full = keys[0].Settings;
                dialog.MatchStrength.SetCurrentValue(Slider.ValueProperty, 0d);
                await WaitForPreview(editor);
                Check(editor.ReferenceMatchStrength == 0 && editor.CorrectionKeyframes.Count == 0
                    && EditorSettings(editor) == CorrectionSettings.Neutral,
                    "Zero strength did not restore the pre-match edits exactly.");
                dialog.MatchStrength.SetCurrentValue(Slider.ValueProperty, 50d);
                await WaitForPreview(editor);
                Check(Math.Abs(editor.CorrectionKeyframes[0].Settings.GreenGain - (1 + full.GreenGain) / 2) < 1e-10,
                    "Strength did not use the saved original fit.");
                dialog.MatchStrength.SetCurrentValue(Slider.ValueProperty, 100d);
                Check(editor.CorrectionKeyframes.SequenceEqual(keys), "Changing strength compounded the match.");
                editor.ExportFormat = VideoExportFormat.Lossless;
                editor.UseDirectXExport = editor.UseHardwareEncoding = false;
                editor.ExportFade = new(false, FadeOut: false);
                string destination = Path.Combine(TemporaryDirectory, "reference-matched.mp4");
                await editor.ExportAsync(destination);
                var exported = await VideoService.ProbeAsync(destination);
                foreach (double seconds in new[] { 0d, 2.9, 3, 6 })
                {
                    var sourceInfo = await VideoService.ProbeAsync(source);
                    var input = await VideoService.ReadFrameAsync(sourceInfo, seconds, false);
                    var actual = await VideoService.ReadFrameAsync(exported, seconds, false);
                    var expected = ColorProcessor.Process(input.Pixels, input.Width, input.Height,
                        new CorrectionTimeline(keys).Evaluate(seconds, CorrectionSettings.Neutral));
                    Check(actual.Pixels.SequenceEqual(expected), $"Export did not retain reference matching at {seconds} s.");
                }
                dialog.MatchStrength.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseDownEvent });
                dialog.MatchStrength.SetCurrentValue(Slider.ValueProperty, 75d);
                dialog.MatchStrength.SetCurrentValue(Slider.ValueProperty, 25d);
                dialog.MatchStrength.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseUpEvent });
                var quarterKeys = editor.CorrectionKeyframes.ToArray();
                editor.UndoEdit();
                Check(editor.CorrectionKeyframes.SequenceEqual(keys), "A match-strength drag took more than one Undo.");
                editor.RedoEdit();
                Check(editor.CorrectionKeyframes.SequenceEqual(quarterKeys), "Redo lost the complete match-strength gesture.");
                editor.UndoEdit();
                editor.Exposure = 0.25;
                dialog.UpdateLayout();
                Check(!editor.IsColorMatchComplete && !dialog.MatchCompleteBanner.IsVisible,
                    "Manual edits left a stale matching-complete banner visible.");
                editor.ReferenceMatchStrength = 75;
                Check(editor.Exposure == 0.25 && editor.CorrectionKeyframes.SequenceEqual(keys),
                    "Changing strength discarded a subsequent manual edit.");
                await editor.LoadAsync(Path.Combine(TemporaryDirectory, "missing-reference-video.mkv"));
                Check(editor.ColorReferencePreview is not null, "A failed open discarded the reference.");
                await editor.LoadAsync(CreateFixture("reference-next-photo.png", 16, 16));
                Check(editor.ColorReferencePreview is null && !editor.CanMatchColorReference
                    && editor.CorrectionKeyframes.Count == 0, "A reference leaked into the next media item.");
                window.UpdateLayout();
                Check(!matchButton.IsVisible, "The video-only Match color action remained visible for a photo.");
                Check((await File.ReadAllBytesAsync(source)).SequenceEqual(originalBytes), "Matching modified the source file.");
            }
            finally { window.Close(); }
        });

        await TestAsync("Reference matching cancels atomically, respects trims and prior grading, and cannot publish after Reset", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.LoadAsync(source);
                editor.PausePlayback();
                editor.Reset();
                editor.SetCorrectionKeyframe();
                editor.VideoPosition = 2;
                await WaitForPreview(editor);
                editor.Exposure = 0.2;
                editor.SetCorrectionKeyframe();
                editor.VideoPosition = 7;
                await WaitForPreview(editor);
                editor.SetCorrectionKeyframe();
                editor.VideoPosition = 6;
                await WaitForPreview(editor);
                await editor.CaptureColorReferenceAsync();
                editor.CutVideoAt(1, true);
                await WaitForPreview(editor);
                editor.CutVideoAt(7, false);
                await WaitForPreview(editor);
                var before = editor.CorrectionKeyframes.ToArray();
                var match = editor.MatchColorReferenceAsync();
                Check(editor.IsMatchingColor && editor.IsBusy && !editor.CanSetCorrectionKeyframe,
                    "Matching did not block conflicting editing.");
                var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                window.RaiseEvent(escape);
                await match;
                Check(escape.Handled && !editor.IsBusy && editor.ReferenceMatchProgressPercent is null && editor.CorrectionKeyframes.SequenceEqual(before)
                    && editor.ReferenceMatchStatus.Contains("cancelled"), "Cancel published partial reference-match edits.");
                await editor.MatchColorReferenceAsync();
                Check(editor.CorrectionKeyframes[0] == before[0] && editor.CorrectionKeyframes[^1] == before[^1]
                    && editor.CorrectionKeyframes.Single(key => key.Seconds == 2).Settings.Exposure == before[1].Settings.Exposure,
                    "Matching changed out-of-range keyframes or discarded existing grading.");
                editor.ReferenceMatchStrength = 0;
                Check(editor.CorrectionKeyframes.SequenceEqual(before), "Zero strength did not restore the original keyframe timeline.");
                match = editor.MatchColorReferenceAsync();
                editor.Reset();
                await match;
                Check(editor.CorrectionKeyframes.Count == 0 && editor.ColorReferencePreview is null && !editor.IsBusy,
                    "An old matching operation replaced Reset.");
            }
            finally { window.Close(); }
        });
    }
}
