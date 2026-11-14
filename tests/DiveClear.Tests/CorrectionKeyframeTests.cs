using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DiveClear.App;
using DiveClear.Core;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task RunCorrectionKeyframeTests()
    {
        Test("Correction keyframes interpolate grading and RGB, hold endpoints, and snapshot their input", () =>
        {
            var first = CorrectionSettings.Neutral with { RedGain = 0.8, BlueLuminosity = -0.2 };
            var last = first with { Exposure = 2, RedGain = 1.6, BlueLuminosity = 0.4, Water = WaterType.Green, ProtectHighlights = true,
                RedReconstruction = 1 };
            var keys = new List<CorrectionKeyframe> { new(3, last), new(1, first) };
            var timeline = new CorrectionTimeline(keys);
            keys.Clear();
            Check(timeline.Evaluate(0, last) == first && timeline.Evaluate(4, first) == last,
                "Endpoint holding or immutable timeline snapshot changed.");
            var midpoint = timeline.Evaluate(2, first);
            Check(midpoint.Exposure == 1 && midpoint.RedReconstruction == 0.5 && Math.Abs(midpoint.RedGain - 1.2) < 1e-10
                && Math.Abs(midpoint.BlueLuminosity - 0.1) < 1e-10
                && midpoint.Water == WaterType.Blue && !midpoint.ProtectHighlights
                && timeline.Evaluate(3, first) == last,
                "Numeric interpolation or discrete transitions changed.");
            Check(new CorrectionTimeline([]).Evaluate(2, first) == first
                && new CorrectionTimeline([new(1, last)]).Evaluate(0, first) == last,
                "Empty or single-keyframe correction changed.");
            Throws<ArgumentException>(() => new CorrectionTimeline([new(1, first), new(1, last)]));
            Throws<ArgumentException>(() => new CorrectionTimeline([new(double.NaN, first)]));
            Throws<ArgumentException>(() => new CorrectionTimeline([new(-1, first)]));
            Throws<ArgumentOutOfRangeException>(() => new CorrectionTimeline([new(0, first with { Exposure = 4 })]));
        });

        await TestAsync("Restore loaded correction recovers each photo's original Auto RGB without resetting rotation or preferences", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                string first = CreateFixture("correction-restore-first.png", 32, 24);
                string second = CreateFixture("correction-restore-second.png", 48, 32);
                await editor.LoadAsync(first);
                await WaitForPreview(editor);
                var loaded = EditorSettings(editor);
                byte[] preview = ReadPixels(editor.EditedPreview!);
                editor.Exposure = 2;
                editor.RedGain = 150;
                editor.RotateRight();
                editor.LinkRgbGains = true;
                MainWindow.RestoreCorrectionCommand.Execute(null, window);
                await WaitForPreview(editor);
                Check(EditorSettings(editor) == loaded && editor.RotationDegrees == 90 && editor.LinkRgbGains
                    && preview.SequenceEqual(ReadPixels(editor.EditedPreview!)),
                    "Restore did not recover the initial correction or changed unrelated edits.");
                editor.Reset();
                MainWindow.RestoreCorrectionCommand.Execute(null, window);
                await WaitForPreview(editor);
                Check(EditorSettings(editor) == loaded, "Reset overwrote the saved load-time correction.");
                var red = FindVisuals<AdjustmentControl>(window).Single(control => control.Label == "Red (%)");
                var numeric = FindVisuals<TextBox>(red).Single();
                numeric.Focus();
                numeric.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice,
                    new TextComposition(InputManager.Current, numeric, "9"))
                {
                    RoutedEvent = TextCompositionManager.PreviewTextInputEvent
                });
                numeric.SetCurrentValue(TextBox.TextProperty, "199");
                MainWindow.RestoreCorrectionCommand.Execute(null, window);
                LinkedRgbSlider(window, "Red (%)").Focus();
                await WaitForPreview(editor);
                Check(EditorSettings(editor) == loaded, "An uncommitted correction field overwrote Restore on losing focus.");
                await editor.LoadAsync(second);
                await WaitForPreview(editor);
                var nextLoaded = EditorSettings(editor);
                editor.BlueLuminosity = 30;
                editor.RestoreLoadedCorrection();
                await WaitForPreview(editor);
                Check(EditorSettings(editor) == nextLoaded, "Restore used the previous asset's correction.");
            }
            finally { window.Close(); }
        });

        string source = Path.Combine(TemporaryDirectory, "correction-keyframes.mkv");
        await RunVideoToolAsync("ffmpeg", ["-v", "error", "-f", "lavfi", "-i",
            "color=c=0x406080:size=64x48:rate=10:duration=2", "-c:v", "ffv1", source]);
        await TestAsync("Video keyframes update paused previews, replace/remove frames, and restore the loaded correction", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                var markers = (Canvas)window.FindName("VideoKeyframeMarkers");
                void CheckMarkers()
                {
                    window.UpdateLayout();
                    var timeline = (Slider)window.FindName("VideoTimeline");
                    var track = (System.Windows.Controls.Primitives.Track)timeline.Template.FindName("PART_Track", timeline);
                    Check(markers.Children.Count == editor.CorrectionKeyframes.Count, "Timeline keyframe marker count is stale.");
                    for (int i = 0; i < markers.Children.Count; i++)
                    {
                        var marker = (System.Windows.Shapes.Polygon)markers.Children[i];
                        var key = editor.CorrectionKeyframes[i];
                        double x = track.TranslatePoint(new Point(track.Thumb.ActualWidth / 2
                            + key.Seconds / editor.VideoSourceMaximum * (track.ActualWidth - track.Thumb.ActualWidth), 0), markers).X;
                        Check(Equals(marker.Tag, key) && Math.Abs(Canvas.GetLeft(marker) + 5 - x) < 0.01,
                            "A keyframe marker no longer matches its source time or track position.");
                        Check(marker.Opacity == (key.Seconds < editor.VideoMinimum || key.Seconds > editor.VideoMaximum ? 0.4 : 1),
                            "A cut keyframe marker was hidden or not dimmed.");
                    }
                }
                await editor.LoadAsync(source);
                editor.PausePlayback();
                await WaitForPreview(editor);
                var loaded = EditorSettings(editor);
                editor.VideoPosition = 1;
                await WaitForPreview(editor);
                editor.Exposure = 1;
                ((Button)window.FindName("SetCorrectionKeyframe")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(editor.CorrectionKeyframes.Count == 2 && editor.CorrectionKeyframes[0].Seconds == 0,
                    "The initial loaded correction was not anchored at frame zero.");
                CheckMarkers();
                double oldMarkerX = Canvas.GetLeft(markers.Children[1]);
                window.Width += 100;
                window.UpdateLayout();
                CheckMarkers();
                Check(Canvas.GetLeft(markers.Children[1]) > oldMarkerX, "Resizing did not reposition keyframe markers.");
                editor.VideoPosition = 0.5;
                await WaitForPreview(editor);
                Check(Math.Abs(editor.Exposure - 0.5) < 1e-10, "Seek preview did not interpolate the correction.");
                var frame = await VideoService.ReadFrameAsync(await VideoService.ProbeAsync(source), 0.5, true);
                var expected = PhotoService.Correct(frame, loaded with { Exposure = 0.5 });
                Check(ReadPixels(editor.EditedPreview!).SequenceEqual(expected.Pixels), "Paused preview pixels did not match the keyframed correction.");
                editor.Exposure = -1;
                editor.SetCorrectionKeyframe();
                var chooser = (ComboBox)window.FindName("CorrectionKeyframeChoice");
                chooser.SelectedItem = editor.CorrectionKeyframes[1];
                await WaitForPreview(editor);
                editor.Exposure = -0.5;
                editor.SetCorrectionKeyframe();
                Check(editor.CorrectionKeyframes.Count == 3 && editor.CorrectionKeyframes[1].Settings.Exposure == -0.5
                    && editor.Exposure == -0.5, "Replacing a selected keyframe discarded the new settings.");
                CheckMarkers();
                editor.RemoveCorrectionKeyframe();
                await WaitForPreview(editor);
                Check(editor.CorrectionKeyframes.Count == 2 && Math.Abs(editor.Exposure - 0.5) < 1e-10,
                    "Removing a middle keyframe did not restore interpolation.");
                CheckMarkers();
                editor.VideoPosition = 0.2;
                await WaitForPreview(editor);
                editor.StartPlayback();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (editor.FramePosition < 0.8 && clock.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(20);
                editor.PausePlayback();
                await WaitForPreview(editor);
                Check(editor.FramePosition >= 0.8 && Math.Abs(editor.Exposure - Math.Min(1, editor.FramePosition)) < 1e-10,
                    "Playback did not use the correction at the displayed source time.");
                editor.CutVideoAt(0.2, true);
                await WaitForPreview(editor);
                editor.CutVideoAt(1.8, false);
                await WaitForPreview(editor);
                CheckMarkers();
                editor.RotateRight();
                editor.RestoreLoadedCorrection();
                await WaitForPreview(editor);
                Check(editor.CorrectionKeyframes.Count == 0 && EditorSettings(editor) == loaded
                    && editor.RotationDegrees == 90 && Math.Abs(editor.VideoMinimum - 0.2) < 1e-10
                    && Math.Abs(editor.VideoTrimEnd - 1.8) < 1e-10,
                    "Restore left keyframes behind or changed rotation/cuts.");
                Check(markers.Children.Count == 0, "Restoring the loaded correction retained timeline markers.");
                editor.SetCorrectionKeyframe();
                editor.Reset();
                Check(editor.CorrectionKeyframes.Count == 0 && EditorSettings(editor) == CorrectionSettings.Neutral,
                    "Neutral Reset retained keyframes.");
                Check(markers.Children.Count == 0, "Reset retained timeline markers.");
                editor.SetCorrectionKeyframe();
                await editor.LoadAsync(CreateFixture("keyframe-marker-next-photo.png", 4, 4));
                Check(markers.Children.Count == 0, "Navigating to a photo retained video keyframe markers.");
            }
            finally { window.Close(); }
        });

        await TestAsync("Keyframed lossless exports match every corrected frame at source time after trimming and rotation", async () =>
        {
            var info = await VideoService.ProbeAsync(source);
            var frame = await VideoService.ReadFrameAsync(info, 0, false);
            var first = CorrectionSettings.Neutral with { RedGain = 0.8 };
            var last = first with { RedGain = 1.4, Exposure = 1, BlueLuminosity = -0.1,
                RedReconstruction = 1, DepthMeters = 40, ArtificialLight = 0.2 };
            var timeline = new CorrectionTimeline([new(0, first), new(1.8, last)]);
            var clip = info with { TrimStartSeconds = 0.4, TrimEndSeconds = 1.4 };
            byte[] original = await File.ReadAllBytesAsync(source);
            foreach (var mode in new[] { VideoVerificationMode.Full, VideoVerificationMode.Quick })
            {
                string output = Path.Combine(TemporaryDirectory, $"keyframed-{mode}.mp4");
                await VideoService.ExportAsync(clip, output, first, rotationDegrees: 90,
                    options: new(true, false, mode, VideoExportFormat.Lossless) { Corrections = timeline });
                string raw = Path.Combine(TemporaryDirectory, $"keyframed-{mode}.bgra");
                await RunVideoToolAsync("ffmpeg", ["-v", "error", "-i", output, "-map", "0:v:0", "-pix_fmt", "bgra", "-f", "rawvideo", raw]);
                byte[] actual = await File.ReadAllBytesAsync(raw);
                int frameBytes = frame.Pixels.Length;
                Check(actual.Length == 10 * frameBytes, "Keyframed trim changed the exported frame count.");
                for (int i = 0; i < 10; i++)
                {
                    byte[] expected = ReadPixels(PhotoService.Correct(frame, timeline.Evaluate(0.4 + i / 10.0, first)).ToBitmap(90));
                    Check(actual.AsSpan(i * frameBytes, frameBytes).SequenceEqual(expected),
                        $"Exported keyframe correction differed at source time {0.4 + i / 10.0} s ({mode}).");
                }
            }
            byte[] after = await File.ReadAllBytesAsync(source);
            Check(original.SequenceEqual(after), "Keyframed export changed the original.");
        });

        await TestAsync("Versioned video saves snapshot keyframes and canceled exports retain the source and destination", async () =>
        {
            using var editor = new EditorViewModel();
            await editor.LoadAsync(source);
            editor.PausePlayback();
            await WaitForPreview(editor);
            editor.VideoPosition = 0;
            await WaitForPreview(editor);
            editor.SetCorrectionKeyframe();
            editor.VideoPosition = 1;
            await WaitForPreview(editor);
            editor.Exposure = 1;
            editor.SetCorrectionKeyframe();
            editor.ExportFormat = VideoExportFormat.Lossless;
            editor.VerificationMode = VideoVerificationMode.Full;
            editor.UseHardwareEncoding = false;
            var saved = await editor.ExportVersionedAsync(Path.Combine(TemporaryDirectory, "keyframed-versioned.mp4"));
            Check(saved is not null && File.Exists(saved.Path) && editor.ExportDetails.Contains("correction keyframes")
                && editor.CorrectionKeyframes.Count == 2, $"Versioned save lost keyframes: {editor.Status}");
            var info = await VideoService.ProbeAsync(source);
            var timeline = new CorrectionTimeline(editor.CorrectionKeyframes);
            string canceled = Path.Combine(TemporaryDirectory, "keyframed-canceled.mp4");
            byte[] existing = [4, 3, 2, 1];
            byte[] original = await File.ReadAllBytesAsync(source);
            await File.WriteAllBytesAsync(canceled, existing);
            using var cancellation = new CancellationTokenSource();
            var progress = new InlineExportProgress(value =>
            {
                if (value.Phase == VideoExportPhase.Rendering && value.Fraction > 0)
                    cancellation.Cancel();
            });
            await ThrowsAsync<OperationCanceledException>(() => VideoService.ExportAsync(info, canceled, CorrectionSettings.Neutral,
                token: cancellation.Token, options: new(false, false) { Corrections = timeline }, statusProgress: progress));
            byte[] afterDestination = await File.ReadAllBytesAsync(canceled);
            byte[] afterSource = await File.ReadAllBytesAsync(source);
            Check(existing.SequenceEqual(afterDestination)
                && original.SequenceEqual(afterSource)
                && Directory.GetFiles(TemporaryDirectory, "keyframed-canceled.mp4.*.mp4").Length == 0,
                "Canceled keyframed export changed files or leaked temporary output.");
        });
    }
}
