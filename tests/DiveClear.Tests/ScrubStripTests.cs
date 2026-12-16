using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using DiveClear.App;
using DiveClear.Core;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task RunScrubStripTests()
    {
        // Red encodes the frame number (4 levels per frame), and one keyframe covers the whole clip, so the keyframe
        // fallback cannot show intermediate frames.
        string source = Path.Combine(TemporaryDirectory, "scrub strip.mp4");
        await RunVideoToolAsync("ffmpeg",
        [
            "-v", "error", "-f", "lavfi",
            "-i", "color=c=black:s=160x90:r=20:d=3,format=gbrp,geq=r='N*4':g='128':b='128'",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-crf", "12", "-g", "600", source
        ]);
        var info = await VideoService.ProbeAsync(source);
        static int FrameNumber(System.Windows.Media.Imaging.BitmapSource bitmap)
        {
            var pixel = new byte[4];
            bitmap.CopyPixels(new System.Windows.Int32Rect(bitmap.PixelWidth / 2, bitmap.PixelHeight / 2, 1, 1), pixel, 4, 0);
            return (int)Math.Round(pixel[2] / 4.0);
        }

        await TestAsync("Reverse shuttle crosses chunk boundaries and fast forward keeps source times", async () =>
        {
            async Task<List<int>> Read(int speed)
            {
                var frames = new List<int>();
                byte[]? previous = null;
                await foreach (var (frame, position) in VideoService.ReadPlaybackLeasedAsync(info, speed < 0 ? info.LastFrameSeconds : 0,
                    () => previous, speed: speed))
                {
                    previous = frame.Pixels;
                    int index = (int)Math.Round(position * info.FrameRate);
                    Check(Math.Abs(FrameNumber(frame.ToBitmap()) - index) <= 1, $"Displayed the wrong frame at {position}.");
                    frames.Add(index);
                }
                return frames;
            }
            var reverse = await Read(-1);
            var forward = await Read(4);
            var fastReverse = await Read(-4);
            Check(reverse.SequenceEqual(Enumerable.Range(0, 60).Reverse()) && forward.First() == 0 && forward.Last() == 59
                && fastReverse.First() == 59 && fastReverse.Last() == 0 && fastReverse.SequenceEqual(fastReverse.OrderDescending())
                && forward.Count < 30 && forward.SequenceEqual(forward.Order()), "Reverse or accelerated frame order was incorrect.");
        });

        await TestAsync("JKL, frame stepping and cut preview respect the trim and export fades", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.LoadAsync(source);
                editor.PausePlayback();
                await WaitForPreview(editor);
                void Press(Key key)
                {
                    var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, key)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    window.RaiseEvent(e);
                    Check(e.Handled, $"{key} was not handled.");
                }
                editor.CutVideoAt(0.5, true);
                await WaitForPreview(editor);
                Press(Key.OemComma);
                Check(!editor.IsPlaying && editor.VideoPosition == 0.5, "Frame step wrapped at the trim.");
                Press(Key.OemPeriod);
                Press(Key.OemPeriod);
                await WaitForPreview(editor);
                Check(Math.Abs(editor.FramePosition - 0.6) < 1e-6 && FrameNumber(editor.OriginalPreview!) == 12,
                    "Stepping twice did not advance two source frames.");
                Press(Key.L);
                Press(Key.L);
                Press(Key.L);
                Check(editor.ShuttleLabel == "Forward 4x", "Repeated L did not advance through the speeds.");
                Press(Key.J);
                Check(editor.ShuttleLabel == "Reverse 1x", "Changing direction did not reset the speed.");
                Press(Key.K);
                await WaitForPreview(editor);
                Check(!editor.IsPlaying, "K did not stop the shuttle.");
                editor.ExportFade = new(true, 0.5, true, 0.5);
                var shown = new List<(double Time, byte Green)>();
                editor.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(editor.PreviewVersion) && editor.IsPreviewingCut)
                        shown.Add((editor.FramePosition, ReadPixels(editor.EditedPreview!)[1]));
                };
                editor.ToggleCutPreview();
                await WaitUntil(() => !editor.IsPlaying, "The cut preview did not finish.", 12);
                await WaitForPreview(editor);
                Check(shown.Count == 50 && shown.First() == (0.5, 0) && shown.Last() == (2.95, 0)
                    && shown[20].Green > 0 && ReadPixels(editor.EditedPreview!)[1] > 0,
                    $"The short cut overlapped or left a fade on the edit: {shown.Count} frames, {editor.Status}.");
            }
            finally { window.Close(); }
        });

        await TestAsync("Cut preview skips the middle and a stationary oval renders in a lossless video", async () =>
        {
            string clip = Path.Combine(TemporaryDirectory, "review-cut.mp4");
            await RunVideoToolAsync("ffmpeg", ["-v", "error", "-f", "lavfi", "-i", "color=gray:s=96x64:r=5:d=8",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", clip]);
            var video = await VideoService.ProbeAsync(clip);
            var times = new List<int>();
            byte[]? previous = null;
            await foreach (var (frame, position) in VideoService.ReadPlaybackLeasedAsync(video, 0, () => previous, previewCut: true))
            {
                previous = frame.Pixels;
                times.Add((int)Math.Round(position * 5));
            }
            Check(times.SequenceEqual(Enumerable.Range(0, 10).Concat(Enumerable.Range(30, 10))), "The middle of the cut was not skipped.");
            using var editor = new EditorViewModel
            {
                ExportFormat = VideoExportFormat.Lossless,
                UseHardwareEncoding = false,
                ExportFade = new(false, FadeOut: false)
            };
            await editor.LoadAsync(clip);
            editor.PausePlayback();
            editor.Reset();
            editor.SetSubject(new SubjectAdjustment(0, 0, 0.5, 1, Warmth: 1));
            await WaitForPreview(editor);
            var expected = ReadPixels(editor.EditedPreview!);
            string output = Path.Combine(TemporaryDirectory, "review-oval.mp4");
            await editor.ExportAsync(output);
            var actual = await VideoService.ReadFrameAsync(await VideoService.ProbeAsync(output), 4, false);
            Check(actual.Pixels.SequenceEqual(expected) && expected[(32 * 96 + 24) * 4 + 2] > expected[(32 * 96 + 72) * 4 + 2],
                "The local video grade differed between preview and export.");
        });

        await TestAsync("Scrub strips decode every sampled frame once, match exact frames, and stay within their memory budget", async () =>
        {
            var strip = new ScrubStrip(info);
            await VideoService.BuildScrubStripAsync(info, strip);
            Check(strip.IsComplete && strip.Count == 60 && strip.Capacity == 60 && Math.Abs(strip.Interval - 0.05) < 1e-9
                && (strip.Width, strip.Height) == (160, 90),
                $"A short clip did not keep every frame: {strip.Count} of {strip.Capacity}, every {strip.Interval:0.###} s.");
            foreach (int frame in new[] { 0, 17, 59 })
            {
                var exact = await VideoService.ReadFrameAsync(info, frame / 20.0, true);
                Check(strip.Find(frame / 20.0 + 0.02) is { Index: var index, Pixels: var pixels }
                    && index == frame && pixels.AsSpan().SequenceEqual(exact.Pixels),
                    $"Strip frame {frame} differs from the exact frame at its time.");
            }
            Check(strip.Find(10)?.Index == 59, "Positions past the decoded end did not use the last frame.");

            var long4K = new ScrubStrip(info with { Width = 3840, Height = 2160, DurationSeconds = 600, FrameRate = 59.94 });
            Check((long)long4K.Capacity * long4K.FrameLength <= ScrubStrip.MaximumBytes
                && (long4K.Width, long4K.Height) == (640, 360)
                && long4K.Capacity * long4K.Interval >= 600 - long4K.Interval
                && long4K.Find(10) is null,
                "A long 4K strip exceeded its memory budget, missed part of the video, or offered undecoded frames.");
        });

        await TestAsync("Scrubbing shows decoded frames for the moving position and settles on the exact frame", async () =>
        {
            using var editor = new EditorViewModel();
            await editor.LoadAsync(source);
            editor.PausePlayback();
            await WaitForPreview(editor);
            await editor.ScrubStripTask;
            Check(editor.ScrubStrip is { IsComplete: true, Count: 60 }, "Loading the video did not decode its scrub strip.");

            editor.VideoPosition = 1;
            var timer = Stopwatch.StartNew();
            bool approximate = false;
            while (editor.IsSeeking && timer.Elapsed < TimeSpan.FromSeconds(10))
            {
                approximate |= editor.IsApproximateFrame;
                await Task.Delay(5);
            }
            Check(!approximate && !editor.IsApproximateFrame && Math.Abs(editor.FramePosition - 1) < 0.001
                && FrameNumber(editor.OriginalPreview!) == 20,
                "A single seek showed a scrub frame instead of going straight to the exact frame.");

            var shown = new HashSet<int>();
            double last = 0;
            for (int i = 0; i < 24; i++)
            {
                last = 0.5 + i * 0.08;
                editor.VideoPosition = last;
                await Task.Delay(25);
                if (editor.IsApproximateFrame)
                    shown.Add(FrameNumber(editor.OriginalPreview!));
            }
            Check(shown.Count >= 3 && shown.All(frame => frame is >= 9 and <= 50),
                $"Scrubbing did not follow the position with decoded frames: [{string.Join(", ", shown.Order())}].");
            await WaitForPreview(editor);
            double snapped = Math.Round(last * info.FrameRate) / info.FrameRate;
            var exact = await VideoService.ReadFrameAsync(info, snapped, true);
            Check(!editor.IsApproximateFrame && Math.Abs(editor.FramePosition - snapped) < 0.001
                && ReadPixels(editor.OriginalPreview!).SequenceEqual(exact.Pixels),
                "The exact frame did not replace the scrub frame once the position rested.");
        });

        await TestAsync("Fractional seeks, keyframe replacement and trims agree on the displayed source frame", async () =>
        {
            using var editor = new EditorViewModel();
            await editor.LoadAsync(source);
            editor.PausePlayback();
            await WaitForPreview(editor);
            editor.VideoPosition = 0.51;
            await WaitForPreview(editor);
            Check(editor.VideoPosition == 0.5 && editor.FramePosition == 0.5 && FrameNumber(editor.OriginalPreview!) == 10,
                "The nearest frame was not used for both the seek and the displayed timestamp.");
            editor.VideoPosition = 0.05;
            await WaitForPreview(editor);
            editor.SetCorrectionKeyframe();
            editor.VideoPosition = 0;
            await WaitForPreview(editor);
            editor.VideoPosition = 0.025;
            await WaitForPreview(editor);
            editor.Exposure = 1;
            editor.SetCorrectionKeyframe();
            Check(editor.CanRemoveCorrectionKeyframe && editor.CorrectionKeyframes.Count == 2
                && editor.CorrectionKeyframes[1].Seconds == 0.05 && editor.CorrectionKeyframes[1].Settings.Exposure == 1,
                "Half-frame seek failed to replace the existing keyframe.");
            editor.TrimVideoLeft();
            await WaitForPreview(editor);
            Check(editor.VideoMinimum == 0.05 && editor.FramePosition == 0.05, "Trim did not retain the displayed frame.");
        });

        await TestAsync("Undo moves a reopened video back while its scrub strip is still decoding", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "scrub strip undo");
            Directory.CreateDirectory(folder);
            string clip = Path.Combine(folder, "clip.mp4");
            File.Copy(source, clip);
            var arguments = VideoService.HardwareDecodingArguments;
            bool hardware = VideoService.UseHardwareDecoding;
            using var editor = new EditorViewModel();
            try
            {
                await editor.OpenFolderAsync(folder);
                await editor.ReviewAsync(ReviewAction.KeepAsIs);
                string kept = Path.Combine(folder, "clip.90p.approved.mp4");
                Check(File.Exists(kept) && !File.Exists(clip), "Keep original did not move the video.");
                // Reading at the native rate keeps the strip's decoder on the reopened file for the clip's 3 seconds.
                VideoService.UseHardwareDecoding = true;
                VideoService.HardwareDecodingFailed = false;
                VideoService.HardwareDecodingArguments = ["-re"];
                await editor.LoadAsync(kept);
                // A decoded frame proves FFmpeg has the file open.
                await WaitUntil(() => editor.ScrubStrip is { Count: > 0 }, "The scrub strip did not start decoding.", 10);
                Check(editor.ScrubStrip is { IsComplete: false }, "The scrub strip finished before the undo could overlap it.");
                await editor.UndoReviewAsync();
                Check(File.Exists(clip) && !File.Exists(kept), $"Undo could not move the open video back: {editor.Status}");
            }
            finally
            {
                VideoService.HardwareDecodingArguments = arguments;
                VideoService.UseHardwareDecoding = hardware;
                VideoService.HardwareDecodingFailed = false;
            }
        });
    }
}
