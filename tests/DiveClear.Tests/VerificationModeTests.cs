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
            Check(editor.VerificationMode == VideoVerificationMode.Quick, "Lossless model exports did not default to Quick.");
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
        Test("Both video dialogs offer only source-size or smaller presets across orientations and aspect ratios", () =>
        {
            foreach (var (width, height, expected) in new[]
            {
                (1920, 1080, new[] { VideoExportResolution.Original, VideoExportResolution.FullHd1080, VideoExportResolution.Hd720 }),
                (1080, 1920, new[] { VideoExportResolution.Original, VideoExportResolution.FullHd1080, VideoExportResolution.Hd720 }),
                (3840, 2160, Enum.GetValues<VideoExportResolution>()),
                (1280, 720, new[] { VideoExportResolution.Original, VideoExportResolution.Hd720 }),
                (639, 359, new[] { VideoExportResolution.Original }),
                (1000, 1000, new[] { VideoExportResolution.Original, VideoExportResolution.Hd720 }),
                (4000, 1000, Enum.GetValues<VideoExportResolution>())
            })
            {
                var video = new VideoInfo("not-read.mp4", width, height, 2, 24);
                foreach (bool combined in new[] { false, true })
                {
                    Window dialog = combined
                        ? new ExportNameWindow(Path.Combine(TemporaryDirectory, "size-choice.mp4"),
                            videoFormat: VideoExportFormat.H264, video: video)
                        : new VideoVerificationWindow(video: video);
                    try
                    {
                        var options = combined ? ((ExportNameWindow)dialog).VideoOptions! : ((VideoVerificationWindow)dialog).Options;
                        var combo = (ComboBox)options.FindName("ResolutionChoice");
                        var offered = combo.Items.Cast<ComboBoxItem>()
                            .Where(item => item.IsEnabled && item.Visibility == Visibility.Visible)
                            .Select(item => (VideoExportResolution)item.Tag);
                        Check(offered.SequenceEqual(expected), $"The {(combined ? "save" : "options")} dialog offered an oversized preset for {width}x{height}.");
                    }
                    finally { dialog.Close(); }
                }
            }
        });
        Test("An oversized remembered export choice falls back to original size when switching to a smaller source", () =>
        {
            var options = new VideoExportOptionsControl();
            var large = new VideoInfo("not-read.mp4", 3840, 2160, 2, 24);
            var smaller = large with { Width = 1920, Height = 1080 };
            options.Configure(VideoVerificationMode.Full, VideoExportFormat.Hevc, VideoExportResolution.Uhd4K, large);
            Check(options.SelectedResolution == VideoExportResolution.Uhd4K, "A valid 4K choice was lost.");
            options.Configure(VideoVerificationMode.Full, VideoExportFormat.Hevc, VideoExportResolution.Uhd4K, smaller);
            Check(options.SelectedResolution == VideoExportResolution.Original
                && options.SelectedFormat == VideoExportFormat.Hevc && options.SelectedMode == VideoVerificationMode.Full,
                "A stale 4K preference was offered on 1080p footage or changed unrelated options.");
            ((ComboBox)options.FindName("ResolutionChoice")).SelectedValue = VideoExportResolution.Uhd4K;
            Check(options.SelectedResolution == VideoExportResolution.Original, "A disabled oversized preset bypassed source-size restrictions.");
            options.Configure(resolution: VideoExportResolution.Uhd4K, video: large);
            Check(options.SelectedResolution == VideoExportResolution.Uhd4K, "A larger source did not restore valid export presets.");
        });
        Test("Verification defaults follow the selected format while explicit overrides remain available", () =>
        {
            using var editor = new EditorViewModel();
            Check(editor.VerificationMode == VideoVerificationMode.MetadataOnly, "Fresh lossy editor did not default to metadata-only.");
            foreach (var format in new[] { VideoExportFormat.H264, VideoExportFormat.Lossless, VideoExportFormat.Hevc })
            {
                var expected = format == VideoExportFormat.Lossless ? VideoVerificationMode.Quick : VideoVerificationMode.MetadataOnly;
                Check(new VideoExportOptions(Format: format).Verification == expected,
                    "Programmatic export defaults did not follow the format.");
                Check(new VideoExportOptions(Verification: VideoVerificationMode.Full, Format: format).Verification == VideoVerificationMode.Full,
                    "An explicit Full override was ignored.");
                editor.ExportFormat = format;
                Check(editor.VerificationMode == expected, "Changing the sidebar format did not select its default.");
                editor.VerificationMode = VideoVerificationMode.Full;
                Check(editor.VerificationMode == VideoVerificationMode.Full, "The editor rejected an explicit Full choice.");
                var dialog = new VideoVerificationWindow(format: format);
                dialog.Show();
                try
                {
                    Check(dialog.SelectedMode == expected, "A fresh export dialog did not use its format's default.");
                    var compress = (CheckBox)dialog.Options.FindName("CompressVideo");
                    compress.IsChecked = false;
                    Check(dialog.SelectedMode == VideoVerificationMode.Quick, "Lossless checkbox did not default to Quick.");
                    compress.IsChecked = true;
                    Check(dialog.SelectedMode == VideoVerificationMode.MetadataOnly, "Lossy checkbox did not default to metadata-only.");
                    ((RadioButton)dialog.Options.FindName("FullChoice")).IsChecked = true;
                    Check(dialog.SelectedMode == VideoVerificationMode.Full, "The dialog rejected an explicit Full choice.");
                }
                finally { dialog.Close(); }
            }
        });
        Test("Verification choices display bold white labels when selected or unselected", () =>
        {
            var dialog = new VideoVerificationWindow(VideoVerificationMode.Quick);
            dialog.Show();
            try
            {
                foreach (string selected in new[] { "MetadataChoice", "QuickChoice", "FullChoice" })
                {
                    ((RadioButton)dialog.Options.FindName(selected)).IsChecked = true;
                    dialog.UpdateLayout();
                    foreach (string name in new[] { "MetadataChoice", "QuickChoice", "FullChoice" })
                    {
                        var choice = (RadioButton)dialog.Options.FindName(name);
                        var label = FindVisuals<TextBlock>(choice).Single(text => text.Text == choice.Content.ToString());
                        Check(label.Foreground is SolidColorBrush brush && brush.Color == Colors.White
                            && label.FontWeight == FontWeights.Bold, $"{name} does not render a bold white label.");
                    }
                }
            }
            finally { dialog.Close(); }
        });
        Test("Metadata-only is available for lossy formats and resets to Quick for lossless archival", () =>
        {
            foreach (var format in new[] { VideoExportFormat.H264, VideoExportFormat.Hevc, VideoExportFormat.Lossless })
            {
                var dialog = new VideoVerificationWindow(VideoVerificationMode.MetadataOnly, format);
                dialog.Show();
                try
                {
                    var metadata = (RadioButton)dialog.Options.FindName("MetadataChoice");
                    Check(metadata.IsEnabled == (format != VideoExportFormat.Lossless)
                        && dialog.SelectedMode == (format == VideoExportFormat.Lossless
                            ? VideoVerificationMode.Quick : VideoVerificationMode.MetadataOnly),
                        "The metadata-only choice was unavailable for compression or accepted for lossless archival.");
                    ((CheckBox)dialog.Options.FindName("CompressVideo")).IsChecked = false;
                    Check(dialog.SelectedMode == VideoVerificationMode.Quick && !metadata.IsEnabled,
                        "Switching to lossless retained metadata-only verification.");
                }
                finally { dialog.Close(); }
            }
            using var editor = new EditorViewModel { VerificationMode = VideoVerificationMode.MetadataOnly };
            editor.ExportFormat = VideoExportFormat.Lossless;
            Check(editor.VerificationMode == VideoVerificationMode.Quick, "The sidebar format switch retained an invalid mode.");
            Throws<NotSupportedException>(() => editor.VerificationMode = VideoVerificationMode.MetadataOnly);
        });
        string settings = Path.Combine(TemporaryDirectory, "preferences", "verification.json");
        string folder = Path.Combine(TemporaryDirectory, "verification-choice");
        Directory.CreateDirectory(folder);
        string source = Path.Combine(folder, "video.mp4");
        File.Copy(Path.Combine(TemporaryDirectory, "quick-coverage.mp4"), source);
        Test("Verification preferences reject invalid values and persist every mode atomically", () =>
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
                            ((CheckBox)dialog.Options.FindName("CompressVideo")).IsChecked = false;
                            ((ComboBox)dialog.Options.FindName("ResolutionChoice")).SelectedValue = VideoExportResolution.Hd720;
                            dialog.DialogResult = false;
                        }
                        else
                        {
                            if (format is { } selected)
                            {
                                ((CheckBox)dialog.Options.FindName("CompressVideo")).IsChecked = selected != VideoExportFormat.Lossless;
                                if (selected != VideoExportFormat.Lossless)
                                    ((ComboBox)dialog.Options.FindName("CompressionCodec")).SelectedValue = selected;
                            }
                            ((RadioButton)dialog.Options.FindName(mode switch
                            {
                                VideoVerificationMode.MetadataOnly => "MetadataChoice",
                                VideoVerificationMode.Quick => "QuickChoice",
                                _ => "FullChoice"
                            })).IsChecked = true;
                            if (resolution.HasValue)
                                ((ComboBox)dialog.Options.FindName("ResolutionChoice")).SelectedValue = resolution.Value;
                            ((Button)dialog.FindName("ConfirmChoice")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                    }));
                }
                ((Border)window.FindName("PreviewSurface")).Focus();
                ChooseExportName(window, cancel: true, inspect: dialog =>
                {
                    var options = dialog.VideoOptions!;
                    Check(options.SelectedMode == VideoVerificationMode.MetadataOnly
                        && !window.OwnedWindows.OfType<VideoVerificationWindow>().Any(),
                        "Save edited did not show video options in its single filename dialog.");
                    ((CheckBox)options.FindName("CompressVideo")).IsChecked = false;
                    ((ComboBox)options.FindName("ResolutionChoice")).SelectedValue = VideoExportResolution.Hd720;
                });
                var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), Environment.TickCount, Key.Enter)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                window.RaiseEvent(enter);
                Check(enter.Handled && !window.Editor.IsBusy && !File.Exists(settings) && File.ReadAllBytes(source).SequenceEqual(original)
                    && !Directory.Exists(Path.Combine(folder, "original")) && window.Editor.ExportFormat == VideoExportFormat.H264
                    && window.Editor.ExportResolution == VideoExportResolution.Original,
                    "Canceling first Save edited moved a source or saved a preference.");
                Choose(window, VideoVerificationMode.Quick, VideoVerificationMode.MetadataOnly, VideoExportFormat.Hevc, VideoExportResolution.Hd720);
                Check(window.ConfigureVideoVerification() && VideoVerificationPreferences.Load(settings) == VideoVerificationMode.Quick
                    && window.Editor.VerificationMode == VideoVerificationMode.Quick && window.Editor.ExportFormat == VideoExportFormat.Hevc
                    && window.Editor.ExportResolution == VideoExportResolution.Original, "First choices did not apply or a smaller source accepted an oversized preset.");
                Choose(window, VideoVerificationMode.Full, VideoVerificationMode.Quick, VideoExportFormat.Lossless, VideoExportResolution.FullHd1080);
                Check(window.ConfigureVideoVerification() && window.Editor.VerificationMode == VideoVerificationMode.Full
                    && window.Editor.ExportFormat == VideoExportFormat.Lossless
                    && window.Editor.ExportResolution == VideoExportResolution.Original, "A configured session bypassed or ignored the next dialog.");
                Choose(window, VideoVerificationMode.Quick, VideoVerificationMode.Full, VideoExportFormat.H264, VideoExportResolution.Uhd4K);
                ((Button)window.FindName("VerificationOptions")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(window.Editor.VerificationMode == VideoVerificationMode.Quick && VideoVerificationPreferences.Load(settings) == VideoVerificationMode.Quick,
                    "The later configuration button did not update and remember the choice.");
                Choose(window, VideoVerificationMode.MetadataOnly, VideoVerificationMode.Quick);
                Check(window.ConfigureVideoVerification() && window.Editor.VerificationMode == VideoVerificationMode.MetadataOnly
                    && VideoVerificationPreferences.Load(settings) == VideoVerificationMode.MetadataOnly,
                    "Metadata-only was not applied and remembered.");
                Choose(window, VideoVerificationMode.Quick, VideoVerificationMode.MetadataOnly);
                Check(window.ConfigureVideoVerification(), "Could not restore Quick after metadata-only.");
                Choose(window, null, VideoVerificationMode.Quick);
                Check(!window.ConfigureVideoVerification() && window.Editor.VerificationMode == VideoVerificationMode.Quick
                    && VideoVerificationPreferences.Load(settings) == VideoVerificationMode.Quick
                    && window.Editor.ExportFormat == VideoExportFormat.H264 && window.Editor.ExportResolution == VideoExportResolution.Original,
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
                    ((RadioButton)dialog.Options.FindName("FullChoice")).IsChecked = true;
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
        Test("Both video dialogs offer fade in and fade out, on by default with 1 second durations", () =>
        {
            var video = new VideoInfo("not-read.mp4", 1920, 1080, 2, 24);
            foreach (bool combined in new[] { false, true })
            {
                Window dialog = combined
                    ? new ExportNameWindow(Path.Combine(TemporaryDirectory, "fade-choice.mp4"), videoFormat: VideoExportFormat.H264, video: video)
                    : new VideoVerificationWindow(video: video);
                dialog.Show();
                try
                {
                    var options = combined ? ((ExportNameWindow)dialog).VideoOptions! : ((VideoVerificationWindow)dialog).Options;
                    var fadeIn = (CheckBox)options.FindName("FadeInChoice");
                    var fadeOut = (CheckBox)options.FindName("FadeOutChoice");
                    var inSeconds = (TextBox)options.FindName("FadeInSeconds");
                    var outSeconds = (TextBox)options.FindName("FadeOutSeconds");
                    var error = (TextBlock)options.FindName("FadeError");
                    Check(fadeIn.IsChecked == true && fadeOut.IsChecked == true && inSeconds.Text == "1" && outSeconds.Text == "1"
                        && inSeconds.IsEnabled && outSeconds.IsEnabled && options.SelectedFade == new VideoFadeSettings()
                        && options.SelectedFade.InSeconds == 1 && options.SelectedFade.OutSeconds == 1 && fadeIn.IsVisible && inSeconds.IsVisible,
                        "Fades were not offered on by default with 1 second durations.");
                    inSeconds.Text = 1.5.ToString(System.Globalization.CultureInfo.CurrentCulture);
                    Check(options.ValidateFades()
                        && options.SelectedFade == new VideoFadeSettings(true, 1.5, true, 1) && error.Visibility == Visibility.Collapsed,
                        "Enabled fades did not report their durations.");
                    foreach (string invalid in new[] { "abc", "0", "-1", "11" })
                    {
                        outSeconds.Text = invalid;
                        Check(!options.ValidateFades() && error.Visibility == Visibility.Visible && error.Text.Contains("fade-out"),
                            $"An invalid fade-out duration was accepted: {invalid}");
                    }
                    fadeOut.IsChecked = false;
                    Check(options.ValidateFades() && error.Visibility == Visibility.Collapsed && options.SelectedFade.OutSeconds == 0,
                        "An unused invalid fade-out duration blocked the dialog.");
                    options.Configure(fade: new VideoFadeSettings(false, 2, true, 0.5));
                    Check(options.SelectedFade == new VideoFadeSettings(false, 2, true, 0.5), "The dialog did not restore remembered fades.");
                }
                finally { dialog.Close(); }
            }
            using var editor = new EditorViewModel();
            Check(editor.ExportFade is { FadeIn: true, FadeInSeconds: 1, FadeOut: true, FadeOutSeconds: 1 },
                "The editor did not start with 1 second fades enabled.");
            Throws<ArgumentOutOfRangeException>(() => editor.ExportFade = new VideoFadeSettings(true, 0));
            Throws<ArgumentOutOfRangeException>(() => editor.ExportFade = new VideoFadeSettings(FadeOut: true, FadeOutSeconds: double.NaN));
        });
        await TestAsync("Video export fades picture and sound in and out, and lossless verification checks the faded result", async () =>
        {
            const int frameBytes = 64 * 48 * 4;
            string fadeSource = Path.Combine(TemporaryDirectory, "fade-source.mkv");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "testsrc=size=64x48:rate=25:duration=2",
                    "-f", "lavfi", "-i", "sine=frequency=997:sample_rate=48000:duration=2",
                    "-c:v", "libx264rgb", "-crf", "0", "-c:a", "pcm_s16le", "-ac", "2", fadeSource]);
            var video = await VideoService.ProbeAsync(fadeSource);
            await ThrowsAsync<ArgumentOutOfRangeException>(() => VideoService.ExportAsync(video, Path.Combine(TemporaryDirectory, "fade-invalid.mp4"),
                new(), options: new(false, false, VideoVerificationMode.Quick, VideoExportFormat.Lossless) { FadeInSeconds = double.NaN }));

            async Task<(byte[] Frames, short[] Samples)> Decode(string path)
            {
                string frames = path + ".bgra", samples = path + ".s16";
                await RunVideoToolAsync("ffmpeg", ["-v", "error", "-y", "-i", path, "-map", "0:v:0", "-pix_fmt", "bgra", "-f", "rawvideo", frames]);
                await RunVideoToolAsync("ffmpeg", ["-v", "error", "-y", "-i", path, "-map", "0:a:0", "-c:a", "pcm_s16le", "-ac", "2", "-f", "s16le", samples]);
                return (File.ReadAllBytes(frames), System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(File.ReadAllBytes(samples)).ToArray());
            }
            static double Mean(byte[] frames, int index)
            {
                long sum = 0;
                for (int i = index * frameBytes; i < (index + 1) * frameBytes; i += 4)
                    sum += frames[i] + frames[i + 1] + frames[i + 2];
                return sum / (frameBytes / 4 * 3.0);
            }
            static double Rms(short[] samples, double startSeconds, double seconds)
            {
                int start = (int)(startSeconds * 48000) * 2, count = (int)(seconds * 48000) * 2;
                double sum = 0;
                for (int i = start; i < start + count; i++)
                    sum += (double)samples[i] * samples[i];
                return Math.Sqrt(sum / count);
            }

            string plainPath = Path.Combine(TemporaryDirectory, "fade-plain.mp4");
            await VideoService.ExportAsync(video, plainPath, new(), options: new(false, false, VideoVerificationMode.Quick, VideoExportFormat.Lossless));
            var plain = await Decode(plainPath);
            int count = plain.Frames.Length / frameBytes;
            double loud = Rms(plain.Samples, 0.9, 0.2);
            foreach (var mode in new[] { VideoVerificationMode.Full, VideoVerificationMode.Quick })
            {
                string output = Path.Combine(TemporaryDirectory, $"fade-{mode}.mp4");
                List<string> stages = [];
                await VideoService.ExportAsync(video, output, new(),
                    options: new(false, false, mode, VideoExportFormat.Lossless) { FadeInSeconds = 0.4, FadeOutSeconds = 0.6 },
                    stage: new InlineExportStage(stages.Add));
                var faded = await Decode(output);
                Check(count == 50 && faded.Frames.Length == plain.Frames.Length && faded.Samples.Length == plain.Samples.Length,
                    $"Fading changed the {mode} export length.");
                Check(Mean(faded.Frames, 0) == 0 && Mean(faded.Frames, count - 1) == 0,
                    $"The {mode} export did not start and end on black frames.");
                Check(Math.Abs(Mean(faded.Frames, 5) / Mean(plain.Frames, 5) - 0.5) < 0.03
                    && Math.Abs(Mean(faded.Frames, count - 7) / Mean(plain.Frames, count - 7) - 0.4) < 0.03,
                    $"The {mode} fade did not scale brightness over its duration: {Mean(faded.Frames, 5) / Mean(plain.Frames, 5)}, " +
                    $"{Mean(faded.Frames, count - 7) / Mean(plain.Frames, count - 7)}");
                Check(faded.Frames.AsSpan(25 * frameBytes, frameBytes).SequenceEqual(plain.Frames.AsSpan(25 * frameBytes, frameBytes))
                    && Math.Abs(Rms(faded.Samples, 0.9, 0.2) - loud) < 1,
                    $"The {mode} fade changed the middle of the clip.");
                Check(Rms(faded.Samples, 0, 0.02) < loud * 0.06 && Rms(faded.Samples, 1.98, 0.02) < loud * 0.06
                    && Math.Abs(Rms(faded.Samples, 0.18, 0.04) / loud - 0.5) < 0.1,
                    $"The {mode} export did not fade its audio in and out.");
                Check(stages[^1].Contains(mode == VideoVerificationMode.Full ? "decoded CRC-64 verified" : "Quick verification passed"),
                    $"The {mode} verification did not check the faded output: {stages[^1]}");
            }

            using var editor = new EditorViewModel();
            await editor.LoadAsync(fadeSource);
            editor.PausePlayback();
            await WaitForPreview(editor);
            editor.ExportFormat = VideoExportFormat.H264;
            editor.VerificationMode = VideoVerificationMode.MetadataOnly;
            editor.UseDirectXExport = editor.UseHardwareEncoding = false;
            editor.ExportFade = new VideoFadeSettings(true, VideoFadeSettings.DefaultSeconds, true, VideoFadeSettings.DefaultSeconds);
            string compressed = Path.Combine(TemporaryDirectory, "fade-compressed.mp4");
            await editor.ExportAsync(compressed);
            var lossy = await Decode(compressed);
            int lossyCount = lossy.Frames.Length / frameBytes;
            Check(lossyCount == 50 && Mean(lossy.Frames, 0) < 4 && Mean(lossy.Frames, lossyCount - 1) < 4 && Mean(lossy.Frames, 25) > 40
                && Rms(lossy.Samples, 0.9, 0.2) > loud * 0.5,
                $"The editor's compressed export did not apply its fades: {editor.Status} / {editor.ExportDetails}");
        });
    }
}
