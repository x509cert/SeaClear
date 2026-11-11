using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DiveClear.App;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task RunVerificationModeTests()
    {
        await TestAsync("Quick verification preserves trimmed fractional-rate RGB and AAC/PCM audio with all rotations", async () =>
        {
            foreach (var (codec, duration, rotation, rate) in new[]
            {
                ("aac", "16", 90, "60000/1001"),
                ("pcm_s16le", "1.2", 0, "25"),
                ("pcm_s32le", "1.2", 180, "25"),
                ("pcm_f64le", "1.2", 270, "25")
            })
            {
                string source = Path.Combine(TemporaryDirectory, $"quick-{codec}.mkv");
                await RunVideoToolAsync("ffmpeg",
                    ["-v", "error", "-f", "lavfi", "-i", $"testsrc=size=64x48:rate={rate}:duration={duration}",
                        "-f", "lavfi", "-i", $"sine=frequency=997:sample_rate=48000:duration={duration}",
                        "-c:v", "libx264rgb", "-crf", "0", "-c:a", codec, "-ac", "2", source]);
                var video = (await VideoService.ProbeAsync(source)) with
                {
                    TrimStartSeconds = codec == "aac" ? 0.2002 : 0.2,
                    TrimEndSeconds = codec == "aac" ? 15.2152 : 0.8
                };
                string output = Path.Combine(TemporaryDirectory, $"quick-{codec}.mp4");
                List<string> stages = [];
                List<VideoExportProgress> phases = [];
                await VideoService.ExportAsync(video, output, new() { RedGain = 0.8, GreenLuminosity = 0.01 },
                    rotationDegrees: rotation, options: new(false, codec == "aac", VideoVerificationMode.Quick, VideoExportFormat.Lossless),
                    stage: new InlineExportStage(stages.Add), statusProgress: new InlineExportProgress(phases.Add));
                Check(File.Exists(output) && stages[^1].Contains("Quick verification passed")
                    && stages[^1].Contains("not fully verified") && !stages[^1].Contains("decoded CRC-64 verified")
                    && phases.All(value => value.VerificationIssue is null), $"Quick verification failed or overstated coverage: {codec}.");
                var fractions = phases.Where(value => value.Phase == VideoExportPhase.Verifying).Select(value => value.Fraction).ToArray();
                Check(fractions[0] == 0 && fractions[^1] == 1 && fractions.SequenceEqual(fractions.Order()),
                    "Quick verification progress was not monotonic.");
                string pcm = codec == "aac" ? "pcm_f32le" : codec;
                string expected = await RunVideoToolAsync("ffmpeg",
                    ["-v", "error", "-ss", video.TrimStartSeconds.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture),
                        "-i", source, "-t", video.EditedDurationSeconds.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture),
                        "-map", "0:a:0", "-c:a", pcm, "-f", "hash", "-"]);
                string actual = await RunVideoToolAsync("ffmpeg",
                    ["-v", "error", "-i", output, "-map", "0:a:0", "-c:a", pcm, "-f", "hash", "-"]);
                Check(expected == actual, "Quick mode changed the actual decoded audio, even though its sample checks passed.");
            }
        });
        await TestAsync("Quick handles a single odd-sized silent frame and rejects alpha loss without publishing", async () =>
        {
            string source = Path.Combine(TemporaryDirectory, "quick-single.mkv");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "testsrc=size=65x49:rate=30:duration=0.01",
                    "-c:v", "libx264rgb", "-crf", "0", source]);
            var video = await VideoService.ProbeAsync(source);
            string output = Path.Combine(TemporaryDirectory, "quick-single.mp4");
            await VideoService.ExportAsync(video, output, new(), options: new(false, false, VideoVerificationMode.Quick, VideoExportFormat.Lossless));
            Check((await VideoService.ProbeAsync(output)).FrameCount == 1, "Single-frame Quick export failed.");
            string alpha = Path.Combine(TemporaryDirectory, "quick-alpha.mov");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "testsrc=size=64x48:rate=5:duration=0.4,format=argb,colorchannelmixer=aa=0.5",
                    "-c:v", "qtrle", alpha]);
            byte[] original = await File.ReadAllBytesAsync(alpha), sentinel = [9, 8, 7];
            await File.WriteAllBytesAsync(output, sentinel);
            List<VideoExportProgress> phases = [];
            Task released = Task.CompletedTask;
            var alphaVideo = await VideoService.ProbeAsync(alpha);
            await ThrowsAsync<IOException>(() => VideoService.ExportAsync(alphaVideo, output, new(),
                options: new(false, false, VideoVerificationMode.Quick, VideoExportFormat.Lossless), statusProgress: new InlineExportProgress(value =>
                {
                    phases.Add(value);
                    if (value.VerificationIssue is not null)
                    {
                        string temporary = Directory.GetFiles(TemporaryDirectory, "quick-single.mp4.*.mp4").Single();
                        var reader = new FileStream(temporary, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        released = Task.Run(async () =>
                        {
                            await Task.Delay(120);
                            reader.Dispose();
                        });
                    }
                })));
            await released;
            Check(File.ReadAllBytes(alpha).SequenceEqual(original) && File.ReadAllBytes(output).SequenceEqual(sentinel)
                && phases.Last().VerificationIssue?.Contains("sampled frame") == true
                && Directory.GetFiles(TemporaryDirectory, "quick-single.mp4.*.mp4").Length == 0,
                $"A sampled mismatch changed source/output, left a partial file, or failed to report the issue. " +
                $"Source unchanged: {File.ReadAllBytes(alpha).SequenceEqual(original)}; destination unchanged: {File.ReadAllBytes(output).SequenceEqual(sentinel)}; " +
                $"temporary files: {Directory.GetFiles(TemporaryDirectory, "quick-single.mp4.*.mp4").Length}; issues: {string.Join(" | ", phases.Select(p => p.VerificationIssue))}");
        });
        await TestAsync("Quick reports sampled audio corruption without publishing and handles short audio streams", async () =>
        {
            string damaged = Path.Combine(TemporaryDirectory, "quick-muted.mp4");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-i", Path.Combine(TemporaryDirectory, "quick-pcm_s16le.mp4"), "-map", "0",
                    "-c:v", "copy", "-af", "volume=0", "-c:a", "pcm_s16le", damaged]);
            string output = Path.Combine(TemporaryDirectory, "quick-audio-rejected.mp4");
            byte[] sentinel = [9, 1, 2];
            await File.WriteAllBytesAsync(output, sentinel);
            var video = (await VideoService.ProbeAsync(Path.Combine(TemporaryDirectory, "quick-pcm_s16le.mkv")))
                with
            { TrimStartSeconds = 0.2, TrimEndSeconds = 0.8 };
            List<VideoExportProgress> phases = [];
            await ThrowsAsync<IOException>(() => VideoService.ExportAsync(video, output, new() { RedGain = 0.8, GreenLuminosity = 0.01 },
                options: new(false, false, VideoVerificationMode.Quick, VideoExportFormat.Lossless),
                statusProgress: new InlineExportProgress(value =>
                {
                    phases.Add(value);
                    if (value.Phase == VideoExportPhase.Verifying && value.Fraction == 0)
                    {
                        // Replace only the completed, unpublished test export, preserving its video frames.
                        string temporary = Directory.GetFiles(TemporaryDirectory, "quick-audio-rejected.mp4.*.mp4").Single();
                        File.Copy(damaged, temporary, overwrite: true);
                    }
                })));
            Check(File.ReadAllBytes(output).SequenceEqual(sentinel)
                && phases.Last().VerificationIssue?.Contains("audio samples") == true,
                "A sampled audio mismatch was accepted, changed the destination, or was not reported.");
            foreach (string duration in new[] { "0.01", "0.4" })
            {
                string source = Path.Combine(TemporaryDirectory, $"quick-short-audio-{duration}.mkv");
                await RunVideoToolAsync("ffmpeg",
                    ["-v", "error", "-f", "lavfi", "-i", "testsrc=size=64x48:rate=5:duration=1",
                        "-f", "lavfi", "-i", $"sine=frequency=997:sample_rate=48000:duration={duration}",
                        "-c:v", "libx264rgb", "-crf", "0", "-c:a", "pcm_s16le", source]);
                await VideoService.ExportAsync(await VideoService.ProbeAsync(source),
                    Path.Combine(TemporaryDirectory, $"quick-short-audio-{duration}.mp4"), new(), options: new(false, false, VideoVerificationMode.Quick, VideoExportFormat.Lossless));
            }
        });
        await TestAsync("Quick detects sampled frame and metadata damage but explicitly allows unsampled damage", async () =>
        {
            string source = Path.Combine(TemporaryDirectory, "quick-coverage.mp4");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "testsrc=size=64x48:rate=1:duration=15",
                    "-c:v", "libx264rgb", "-crf", "0", source]);
            string rawPath = Path.Combine(TemporaryDirectory, "quick-coverage.bgra");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-i", source, "-pix_fmt", "bgra", "-fps_mode", "passthrough", "-f", "rawvideo", rawPath]);
            byte[] original = File.ReadAllBytes(rawPath);
            const int frameBytes = 64 * 48 * 4;
            Dictionary<long, string> samples = new[] { 0L, 7, 14 }.ToDictionary(index => index,
                index => VideoService.QuickFrameHash(original.AsSpan((int)index * frameBytes, frameBytes)));
            var video = await VideoService.ProbeAsync(source);
            var fullReference = await VideoService.HashDecodedVideoAsync(source, 0, default);
            foreach (int changedFrame in new[] { 0, 7, 14, 3 })
            {
                byte[] damaged = (byte[])original.Clone();
                damaged[changedFrame * frameBytes + 2] ^= 1;
                await File.WriteAllBytesAsync(rawPath, damaged);
                string changed = Path.Combine(TemporaryDirectory, $"quick-changed-{changedFrame}.mp4");
                await RunVideoToolAsync("ffmpeg",
                    ["-v", "error", "-f", "rawvideo", "-pixel_format", "bgra", "-video_size", "64x48", "-framerate", "1",
                        "-i", rawPath, "-c:v", "libx264rgb", "-crf", "0", changed]);
                if (changedFrame == 3)
                {
                    await VideoService.VerifyQuickVideoAsync(video, changed, 0, 15, samples);
                    Check((await VideoService.HashDecodedVideoAsync(changed, 0, default)) != fullReference,
                        "Full-byte verification failed to distinguish the unsampled damage.");
                }
                else
                    await ThrowsAsync<IOException>(() => VideoService.VerifyQuickVideoAsync(video, changed, 0, 15, samples));
            }
            await ThrowsAsync<IOException>(() => VideoService.VerifyQuickVideoAsync(video with { Width = 66 }, source, 0, 15, samples));
            await ThrowsAsync<IOException>(() => VideoService.VerifyQuickVideoAsync(video, source, 0, 16,
                new Dictionary<long, string>(samples) { [15] = samples[14] }));
            using var cancellation = new CancellationTokenSource();
            await ThrowsAsync<OperationCanceledException>(() => VideoService.VerifyQuickVideoAsync(video, source, 0, 15, samples,
                _ => cancellation.Cancel(), cancellation.Token));
        });
        await TestAsync("Quick export cancellation retains existing files and editor verification options stay snapshotted", async () =>
        {
            string source = Path.Combine(TemporaryDirectory, "quick-coverage.mp4");
            var video = await VideoService.ProbeAsync(source);
            string output = Path.Combine(TemporaryDirectory, "quick-cancel.mp4");
            byte[] sentinel = [1, 2, 9];
            await File.WriteAllBytesAsync(output, sentinel);
            List<VideoExportProgress> phases = [];
            foreach (bool duringSamples in new[] { false, true })
            {
                using var cancellation = new CancellationTokenSource();
                phases.Clear();
                await ThrowsAsync<OperationCanceledException>(() => VideoService.ExportAsync(video, output, new(), token: cancellation.Token,
                    options: new(false, false, VideoVerificationMode.Quick, VideoExportFormat.Lossless), statusProgress: new InlineExportProgress(value =>
                    {
                        phases.Add(value);
                        if (value.Phase == VideoExportPhase.Verifying && (!duringSamples || value.Fraction > 0.15))
                            cancellation.Cancel();
                    })));
                Check(File.ReadAllBytes(output).SequenceEqual(sentinel) && phases.All(value => value.VerificationIssue is null)
                    && Directory.GetFiles(TemporaryDirectory, "quick-cancel.mp4.*.mp4").Length == 0,
                    "Cancellation published output, leaked partial files, or reported a verification failure.");
            }
            using var editor = new EditorViewModel { ExportFormat = VideoExportFormat.Lossless };
            Check(editor.VerificationMode == VideoVerificationMode.Full, "Direct-model exports no longer default to Full.");
            await editor.LoadAsync(source);
            editor.PausePlayback();
            await WaitForPreview(editor);
            editor.VerificationMode = VideoVerificationMode.Quick;
            editor.UseDirectXExport = editor.UseHardwareEncoding = false;
            Task exporting = editor.ExportAsync(output);
            editor.VerificationMode = VideoVerificationMode.Full;
            Check(editor.VerificationMode == VideoVerificationMode.Quick, "An active export's mode changed.");
            await exporting;
            editor.Reset();
            Check(editor.ExportDetails.Contains("Quick verification passed") && editor.VerificationMode == VideoVerificationMode.Quick,
                $"Quick snapshot, successful status, or reset retention failed: {editor.Status} / {editor.ExportDetails}");
        });
        await RunVerificationChoiceTests();
    }

    private static async Task RunVerificationChoiceTests()
    {
        Test("Verification choices display bold white labels when selected or unselected", () =>
        {
            var dialog = new VideoVerificationWindow(VideoVerificationMode.Quick);
            dialog.Show();
            try
            {
                foreach (string selected in new[] { "QuickChoice", "FullChoice" })
                {
                    ((RadioButton)dialog.FindName(selected)).IsChecked = true;
                    dialog.UpdateLayout();
                    foreach (string name in new[] { "QuickChoice", "FullChoice" })
                    {
                        var choice = (RadioButton)dialog.FindName(name);
                        var label = FindVisuals<TextBlock>(choice).Single(text => text.Text == choice.Content.ToString());
                        Check(label.Foreground is SolidColorBrush brush && brush.Color == Colors.White
                            && label.FontWeight == FontWeights.Bold, $"{name} does not render a bold white label.");
                    }
                }
            }
            finally { dialog.Close(); }
        });
        string settings = Path.Combine(TemporaryDirectory, "preferences", "verification.json");
        string folder = Path.Combine(TemporaryDirectory, "verification-choice");
        Directory.CreateDirectory(folder);
        string source = Path.Combine(folder, "video.mp4");
        File.Copy(Path.Combine(TemporaryDirectory, "quick-coverage.mp4"), source);
        Test("Verification preferences reject invalid values and persist both modes atomically", () =>
        {
            Check(VideoVerificationPreferences.Load(settings) is null, "A missing preference was treated as configured.");
            foreach (var mode in Enum.GetValues<VideoVerificationMode>())
            {
                VideoVerificationPreferences.Save(settings, mode);
                Check(VideoVerificationPreferences.Load(settings) == mode, "The selected verification mode was not remembered.");
            }
            foreach (string invalid in new[] { "{broken", "\"99\"", "null", "{\"Mode\":\"Quick\"}" })
            {
                File.WriteAllText(settings, invalid);
                Check(VideoVerificationPreferences.Load(settings) is null, "An invalid preference bypassed first-use configuration.");
            }
            Check(Directory.GetFiles(Path.GetDirectoryName(settings)!, "*.tmp").Length == 0, "Saving preferences leaked temporary files.");
            File.Delete(settings);
        });
        await TestAsync("Every video save prompts even with remembered settings; compression and size apply only on confirmation", async () =>
        {
            var window = new MainWindow { VerificationSettingsPath = settings };
            window.Show();
            try
            {
                string photo = CreateFixture("verification-photo.png", 32, 24);
                await window.Editor.LoadAsync(photo);
                Check(window.ConfigureVideoVerification() && !File.Exists(settings), "Photo export requested or saved video preferences.");
                await window.Editor.LoadAsync(source);
                window.Editor.PausePlayback();
                await WaitForPreview(window.Editor);
                byte[] original = File.ReadAllBytes(source);
                void Choose(MainWindow owner, VideoVerificationMode? mode, VideoVerificationMode expected,
                    VideoExportFormat? format = null, VideoExportResolution? resolution = null)
                {
                    owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                    {
                        var dialog = Application.Current.Windows.OfType<VideoVerificationWindow>().Single();
                        Check(dialog.SelectedMode == expected && dialog.SelectedFormat == owner.Editor.ExportFormat
                            && dialog.SelectedResolution == owner.Editor.ExportResolution,
                            "The dialog did not restore the expected verification, compression and size choices.");
                        if (mode is null)
                        {
                            ((CheckBox)dialog.FindName("CompressVideo")).IsChecked = false;
                            ((ComboBox)dialog.FindName("ResolutionChoice")).SelectedValue = VideoExportResolution.Hd720;
                            dialog.DialogResult = false;
                        }
                        else
                        {
                            ((RadioButton)dialog.FindName(mode == VideoVerificationMode.Quick ? "QuickChoice" : "FullChoice")).IsChecked = true;
                            if (format is { } selected)
                            {
                                ((CheckBox)dialog.FindName("CompressVideo")).IsChecked = selected != VideoExportFormat.Lossless;
                                if (selected != VideoExportFormat.Lossless)
                                    ((ComboBox)dialog.FindName("CompressionCodec")).SelectedValue = selected;
                            }
                            if (resolution.HasValue)
                                ((ComboBox)dialog.FindName("ResolutionChoice")).SelectedValue = resolution.Value;
                            ((Button)dialog.FindName("ConfirmChoice")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                    }));
                }
                Choose(window, null, VideoVerificationMode.Quick);
                var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), Environment.TickCount, Key.Enter)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                window.RaiseEvent(enter);
                Check(enter.Handled && !window.Editor.IsBusy && !File.Exists(settings) && File.ReadAllBytes(source).SequenceEqual(original)
                    && !Directory.Exists(Path.Combine(folder, "original")) && window.Editor.ExportFormat == VideoExportFormat.H264
                    && window.Editor.ExportResolution == VideoExportResolution.Original,
                    "Canceling first Save edited moved a source or saved a preference.");
                Choose(window, VideoVerificationMode.Quick, VideoVerificationMode.Quick, VideoExportFormat.Hevc, VideoExportResolution.Hd720);
                Check(window.ConfigureVideoVerification() && VideoVerificationPreferences.Load(settings) == VideoVerificationMode.Quick
                    && window.Editor.VerificationMode == VideoVerificationMode.Quick && window.Editor.ExportFormat == VideoExportFormat.Hevc
                    && window.Editor.ExportResolution == VideoExportResolution.Hd720, "First choices did not apply.");
                Choose(window, VideoVerificationMode.Full, VideoVerificationMode.Quick, VideoExportFormat.Lossless, VideoExportResolution.FullHd1080);
                Check(window.ConfigureVideoVerification() && window.Editor.VerificationMode == VideoVerificationMode.Full
                    && window.Editor.ExportFormat == VideoExportFormat.Lossless
                    && window.Editor.ExportResolution == VideoExportResolution.FullHd1080, "A configured session bypassed or ignored the next dialog.");
                Choose(window, VideoVerificationMode.Quick, VideoVerificationMode.Full, VideoExportFormat.H264, VideoExportResolution.Uhd4K);
                ((Button)window.FindName("VerificationOptions")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(window.Editor.VerificationMode == VideoVerificationMode.Quick && VideoVerificationPreferences.Load(settings) == VideoVerificationMode.Quick,
                    "The later configuration button did not update and remember the choice.");
                Choose(window, null, VideoVerificationMode.Quick);
                Check(!window.ConfigureVideoVerification() && window.Editor.VerificationMode == VideoVerificationMode.Quick
                    && VideoVerificationPreferences.Load(settings) == VideoVerificationMode.Quick
                    && window.Editor.ExportFormat == VideoExportFormat.H264 && window.Editor.ExportResolution == VideoExportResolution.Uhd4K,
                    "Canceling reconfiguration changed a choice.");
            }
            finally { window.Close(); }
            var reopened = new MainWindow { VerificationSettingsPath = settings };
            reopened.Show();
            try
            {
                await reopened.Editor.LoadAsync(source);
                reopened.Editor.PausePlayback();
                await WaitForPreview(reopened.Editor);
                _ = reopened.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    var dialog = Application.Current.Windows.OfType<VideoVerificationWindow>().Single();
                    Check(dialog.SelectedMode == VideoVerificationMode.Quick, "A saved preference was not preselected.");
                    ((RadioButton)dialog.FindName("FullChoice")).IsChecked = true;
                    ((Button)dialog.FindName("ConfirmChoice")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }));
                Check(reopened.ConfigureVideoVerification() && reopened.Editor.VerificationMode == VideoVerificationMode.Full,
                    "A saved preference bypassed the dialog in a new session.");
            }
            finally { reopened.Close(); }
        });
        await TestAsync("Save edited uses its selected Quick mode and archives the unchanged source only after verification", async () =>
        {
            string reviewFolder = Path.Combine(TemporaryDirectory, "verification-review");
            Directory.CreateDirectory(reviewFolder);
            string reviewSource = Path.Combine(reviewFolder, "video.mp4");
            File.Copy(source, reviewSource);
            byte[] original = File.ReadAllBytes(reviewSource);
            using var editor = new EditorViewModel { ExportFormat = VideoExportFormat.Lossless };
            await editor.LoadAsync(reviewSource);
            editor.PausePlayback();
            await WaitForPreview(editor);
            editor.VerificationMode = VideoVerificationMode.Quick;
            editor.UseDirectXExport = editor.UseHardwareEncoding = false;
            Task reviewing = editor.ReviewAsync(ReviewAction.KeepCorrected);
            editor.VerificationMode = VideoVerificationMode.Full;
            Check(editor.VerificationMode == VideoVerificationMode.Quick, "Save edited allowed its verification mode to change while busy.");
            await reviewing;
            Check(File.Exists(Path.Combine(reviewFolder, "color_corrected", "video.mp4"))
                && File.ReadAllBytes(Path.Combine(reviewFolder, "original", "video.mp4")).SequenceEqual(original)
                && !File.Exists(reviewSource) && editor.ExportDetails.Contains("Quick verification passed"),
                $"Quick Save edited failed, archived the wrong bytes, or lost its verification result: {editor.Status} / {editor.ExportDetails}");
        });
    }
}
