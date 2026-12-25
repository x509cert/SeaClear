using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DiveClear.App;
using DiveClear.Core;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task RunMetadataExportTests()
    {
        await TestAsync("A variable-rate clip exports its retained duration at the average rate", async () =>
        {
            string source = Path.Combine(TemporaryDirectory, "variable-rate.mp4");
            string output = Path.Combine(TemporaryDirectory, "variable-rate-trim.mp4");
            await RunVideoToolAsync("ffmpeg", ["-v", "error", "-f", "lavfi", "-i",
                "testsrc2=size=160x120:rate=30:duration=3", "-vf", "select='lt(t,1)+gte(t,1)*not(mod(n,3))'",
                "-fps_mode", "vfr", "-c:v", "libx264", source]);
            var video = await VideoService.ProbeAsync(source);
            var trimmed = video with { TrimStartSeconds = 10 / video.FrameRate };
            await VideoService.ExportAsync(trimmed, output, CorrectionSettings.Neutral, options: new(false, false));
            var result = await VideoService.ProbeAsync(output);
            Check(Math.Abs(result.DurationSeconds - trimmed.EditedDurationSeconds) <= 1 / video.FrameRate,
                "The variable-rate export did not preserve the selected duration.");
        });
        foreach (var (extension, videoOffset) in new[] { ("mp4", 0.0), ("mp4", 0.1), ("mp4", -0.3), ("mts", 0.0), ("mts", 0.1), ("mts", -0.3) })
            await TestAsync($"Exported sound stays with the picture for {extension} video starting {videoOffset:0.0} s after its audio", async () =>
            {
                string source = Path.Combine(TemporaryDirectory, $"sync-{videoOffset:0.0}.{extension}");
                // The picture turns white and the tone starts at the same moment in the source.
                await RunVideoToolAsync("ffmpeg", ["-v", "error",
                    "-itsoffset", FormattableString.Invariant($"{Math.Max(0, videoOffset)}"), "-f", "lavfi", "-i",
                    "color=black:size=64x48:rate=30:duration=2,drawbox=color=white:t=fill:enable='gte(t,0.99)'",
                    "-itsoffset", FormattableString.Invariant($"{Math.Max(0, -videoOffset)}"), "-f", "lavfi", "-i",
                    FormattableString.Invariant($"aevalsrc=if(gte(t\\,{1 + videoOffset})\\,0.5*sin(2*PI*1000*t)\\,0):s=48000:d={2 + videoOffset}"),
                    "-c:v", "libx264", "-g", "15", "-pix_fmt", "yuv420p", "-c:a", "aac", source]);
                var video = await VideoService.ProbeAsync(source);
                double beforeFlash = video.VideoOffsetSeconds + 0.9;
                Check((await VideoService.ReadFrameAsync(video, beforeFlash, true)).Pixels[0] < 64,
                    "The preview skipped ahead of the requested position.");
                await foreach (var (frame, _) in VideoService.ReadPlaybackAsync(video, beforeFlash))
                {
                    Check(frame.Pixels[0] < 64, "Playback skipped ahead of the requested position.");
                    break;
                }
                foreach (var format in new[] { VideoExportFormat.H264, VideoExportFormat.Lossless })
                    foreach (double trim in new[] { 0, 0.05, 0.5, 0.8 })
                    {
                        string output = Path.Combine(TemporaryDirectory, $"sync-{extension}-{videoOffset:0.0}-{format}-{trim:0.0}.mp4");
                        await VideoService.ExportAsync(video with { TrimStartSeconds = trim }, output, CorrectionSettings.Neutral,
                            options: new(false, false, format));
                        string pictures = output + ".gray", sound = output + ".pcm";
                        await RunVideoToolAsync("ffmpeg", ["-v", "error", "-i", output,
                            "-map", "0:v:0", "-vf", "scale=1:1", "-pix_fmt", "gray", "-f", "rawvideo", pictures,
                            "-map", "0:a:0", "-af", "aresample=async=1:first_pts=0", "-ac", "1", "-ar", "48000", "-f", "s16le", sound]);
                        double flash = Array.FindIndex(File.ReadAllBytes(pictures), level => level > 128) / 30.0;
                        byte[] samples = File.ReadAllBytes(sound);
                        double tone = Enumerable.Range(0, samples.Length / 2)
                            .First(i => Math.Abs((int)BitConverter.ToInt16(samples, i * 2)) > 3000) / 48000.0;
                        Check(flash > 0 && Math.Abs(flash - tone) < 0.034,
                            $"{format} trimmed at {trim}: the picture changed at {flash:0.000} s but its sound started at {tone:0.000} s.");
                    }
            });
        await TestAsync("A readable but truncated video cannot replace a complete export", async () =>
        {
            string source = Path.Combine(TemporaryDirectory, "short-decode.mkv");
            string output = Path.Combine(TemporaryDirectory, "short-decode.mp4");
            await RunVideoToolAsync("ffmpeg", ["-v", "error", "-f", "lavfi", "-i",
                "testsrc2=size=160x120:rate=25:duration=5", "-c:v", "ffv1", source]);
            using (var stream = File.OpenWrite(source))
                stream.SetLength(stream.Length / 2);
            var video = await VideoService.ProbeAsync(source);
            byte[] sentinel = [1, 2, 3];
            File.WriteAllBytes(output, sentinel);
            await ThrowsAsync<InvalidDataException>(() => VideoService.ExportAsync(video, output, CorrectionSettings.Neutral,
                options: new(false, false)));
            Check(File.ReadAllBytes(output).SequenceEqual(sentinel)
                && Directory.GetFiles(TemporaryDirectory, "short-decode.mp4.*.mp4").Length == 0,
                "The incomplete export replaced the destination or left temporary output.");
        });
        await TestAsync("Every video format checks metadata without decoding output pixels and rejects mismatched metadata", async () =>
        {
            string source = Path.Combine(TemporaryDirectory, "metadata-source.mp4");
            string wrongSize = Path.Combine(TemporaryDirectory, "metadata-wrong-size.mp4");
            foreach (var (path, size) in new[] { (source, "64x48"), (wrongSize, "32x24") })
                await RunVideoToolAsync("ffmpeg",
                    ["-v", "error", "-f", "lavfi", "-i", $"testsrc2=size={size}:rate=5:duration=1",
                        "-c:v", "libx264", "-pix_fmt", "yuv420p", path]);
            var video = await VideoService.ProbeAsync(source);
            byte[] original = File.ReadAllBytes(source);
            foreach (var format in Enum.GetValues<VideoExportFormat>())
                foreach (bool corruptPixels in new[] { false, true })
                {
                    string output = Path.Combine(TemporaryDirectory, $"metadata-{format}-{corruptPixels}.mp4");
                    byte[] sentinel = [3, 1, 4];
                    File.WriteAllBytes(output, sentinel);
                    bool injected = false;
                    var progress = new InlineExportProgress(value =>
                    {
                        if (value.Phase != VideoExportPhase.CheckingMetadata || value.Fraction != 0)
                            return;
                        injected = true;
                        string temporary = Directory.GetFiles(TemporaryDirectory, Path.GetFileName(output) + ".*.mp4").Single();
                        if (!corruptPixels)
                        {
                            File.Copy(wrongSize, temporary, true);
                            return;
                        }
                        byte[] bytes = File.ReadAllBytes(temporary);
                        for (int offset = 0; offset + 8 <= bytes.Length;)
                        {
                            int size = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(offset, 4));
                            Check(size >= 8 && offset + size <= bytes.Length, "Invalid MP4 corruption fixture.");
                            if (bytes.AsSpan(offset + 4, 4).SequenceEqual("mdat"u8))
                            {
                                Array.Clear(bytes, offset + 8, size - 8);
                                File.WriteAllBytes(temporary, bytes);
                                return;
                            }
                            offset += size;
                        }
                        throw new Exception("No MP4 payload found.");
                    });
                    Func<Task> export = () => VideoService.ExportAsync(video, output, CorrectionSettings.Neutral,
                        options: new(false, false, format), statusProgress: progress);
                    if (corruptPixels)
                    {
                        await export();
                        var damaged = await VideoService.ProbeAsync(output);
                        await ThrowsAsync<InvalidDataException>(() => VideoService.ReadFrameAsync(damaged, 0, false));
                    }
                    else
                    {
                        await ThrowsAsync<IOException>(export);
                        Check(File.ReadAllBytes(output).SequenceEqual(sentinel), "Invalid metadata replaced the destination.");
                    }
                    Check(injected && File.ReadAllBytes(source).SequenceEqual(original)
                        && Directory.GetFiles(TemporaryDirectory, Path.GetFileName(output) + ".*.mp4").Length == 0,
                        "Metadata checking changed the source or left temporary output.");
                }
        });
        await TestAsync("Export dialogs omit verification choices and the keyframe UI omits Analyze clip", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                Check(window.FindName("AnalyzeClipButton") is null, "Analyze clip is still in the keyframe controls.");
                foreach (Window dialog in new Window[]
                    {
                        new VideoExportOptionsWindow(),
                        new ExportNameWindow(Path.Combine(TemporaryDirectory, "metadata-dialog.mp4"), videoFormat: VideoExportFormat.H264)
                    })
                {
                    try
                    {
                        dialog.Show();
                        var options = FindVisuals<VideoExportOptionsControl>(dialog).Single();
                        Check(!FindVisuals<RadioButton>(options).Any(), "An export verification choice is still visible.");
                        ((CheckBox)options.FindName("CompressVideo")).IsChecked = false;
                        Check(options.SelectedFormat == VideoExportFormat.Lossless, "Removing verification broke lossless selection.");
                    }
                    finally { dialog.Close(); }
                }
            }
            finally { window.Close(); }
        });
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
                        : new VideoExportOptionsWindow(video: video);
                    try
                    {
                        var options = combined ? ((ExportNameWindow)dialog).VideoOptions! : ((VideoExportOptionsWindow)dialog).Options;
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
            options.Configure(VideoExportFormat.Hevc, VideoExportResolution.Uhd4K, large);
            Check(options.SelectedResolution == VideoExportResolution.Uhd4K, "A valid 4K choice was lost.");
            options.Configure(VideoExportFormat.Hevc, VideoExportResolution.Uhd4K, smaller);
            Check(options.SelectedResolution == VideoExportResolution.Original
                && options.SelectedFormat == VideoExportFormat.Hevc,
                "A stale 4K preference was offered on 1080p footage or changed unrelated options.");
            ((ComboBox)options.FindName("ResolutionChoice")).SelectedValue = VideoExportResolution.Uhd4K;
            Check(options.SelectedResolution == VideoExportResolution.Original, "A disabled oversized preset bypassed source-size restrictions.");
            options.Configure(resolution: VideoExportResolution.Uhd4K, video: large);
            Check(options.SelectedResolution == VideoExportResolution.Uhd4K, "A larger source did not restore valid export presets.");
        });
        Test("Both video dialogs offer fade in and fade out, on by default with 1 second durations", () =>
        {
            var video = new VideoInfo("not-read.mp4", 1920, 1080, 2, 24);
            foreach (bool combined in new[] { false, true })
            {
                Window dialog = combined
                    ? new ExportNameWindow(Path.Combine(TemporaryDirectory, "fade-choice.mp4"), videoFormat: VideoExportFormat.H264, video: video)
                    : new VideoExportOptionsWindow(video: video);
                dialog.Show();
                try
                {
                    var options = combined ? ((ExportNameWindow)dialog).VideoOptions! : ((VideoExportOptionsWindow)dialog).Options;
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
        await TestAsync("Video export fades picture and sound in and out in lossless and compressed formats", async () =>
        {
            const int frameBytes = 64 * 48 * 4;
            string fadeSource = Path.Combine(TemporaryDirectory, "fade-source.mkv");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "testsrc=size=64x48:rate=25:duration=2",
                    "-f", "lavfi", "-i", "sine=frequency=997:sample_rate=48000:duration=2",
                    "-c:v", "libx264rgb", "-crf", "0", "-c:a", "pcm_s16le", "-ac", "2", fadeSource]);
            var video = await VideoService.ProbeAsync(fadeSource);
            await ThrowsAsync<ArgumentOutOfRangeException>(() => VideoService.ExportAsync(video, Path.Combine(TemporaryDirectory, "fade-invalid.mp4"),
                new(), options: new(false, false, VideoExportFormat.Lossless) { FadeInSeconds = double.NaN }));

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
            await VideoService.ExportAsync(video, plainPath, new(), options: new(false, false, VideoExportFormat.Lossless));
            var plain = await Decode(plainPath);
            int count = plain.Frames.Length / frameBytes;
            double loud = Rms(plain.Samples, 0.9, 0.2);
            foreach (bool hardware in new[] { false, true })
            {
                string output = Path.Combine(TemporaryDirectory, $"fade-{hardware}.mp4");
                List<string> stages = [];
                await VideoService.ExportAsync(video, output, new(),
                    options: new(false, hardware, VideoExportFormat.Lossless) { FadeInSeconds = 0.4, FadeOutSeconds = 0.6 },
                    stage: new InlineExportStage(stages.Add));
                var faded = await Decode(output);
                Check(count == 50 && faded.Frames.Length == plain.Frames.Length && faded.Samples.Length == plain.Samples.Length,
                    $"Fading changed the {hardware} export length.");
                Check(Mean(faded.Frames, 0) == 0 && Mean(faded.Frames, count - 1) == 0,
                    $"The {hardware} export did not start and end on black frames.");
                Check(Math.Abs(Mean(faded.Frames, 5) / Mean(plain.Frames, 5) - 0.5) < 0.03
                    && Math.Abs(Mean(faded.Frames, count - 7) / Mean(plain.Frames, count - 7) - 0.4) < 0.03,
                    $"The {hardware} fade did not scale brightness over its duration: {Mean(faded.Frames, 5) / Mean(plain.Frames, 5)}, " +
                    $"{Mean(faded.Frames, count - 7) / Mean(plain.Frames, count - 7)}");
                Check(faded.Frames.AsSpan(25 * frameBytes, frameBytes).SequenceEqual(plain.Frames.AsSpan(25 * frameBytes, frameBytes))
                    && Math.Abs(Rms(faded.Samples, 0.9, 0.2) - loud) < 1,
                    $"The {hardware} fade changed the middle of the clip.");
                Check(Rms(faded.Samples, 0, 0.02) < loud * 0.06 && Rms(faded.Samples, 1.98, 0.02) < loud * 0.06
                    && Math.Abs(Rms(faded.Samples, 0.18, 0.04) / loud - 0.5) < 0.1,
                    $"The {hardware} export did not fade its audio in and out.");
                Check(stages[^1].Contains("metadata checks passed"), "The faded export did not pass metadata checks.");
            }

            using var editor = new EditorViewModel();
            await editor.LoadAsync(fadeSource);
            editor.PausePlayback();
            await WaitForPreview(editor);
            editor.ExportFormat = VideoExportFormat.H264;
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
