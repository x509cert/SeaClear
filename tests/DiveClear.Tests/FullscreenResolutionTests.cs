using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DiveClear.App;
using DiveClear.Core;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task WaitForVideoResolution(EditorViewModel editor, int width, int height, bool playing)
    {
        // Covered playback skips uploads of the hidden original preview; pausing refreshes it.
        bool Ready() => editor.OriginalFrame is { } frame && frame.Width == width && frame.Height == height
            && ((playing && editor.MainPreviewCovered)
                || (editor.OriginalPreview?.PixelWidth == width && editor.OriginalPreview.PixelHeight == height))
            && editor.EditedPreview?.PixelWidth == width && editor.EditedPreview.PixelHeight == height
            && editor.IsPlaying == playing && !editor.IsUpdating;
        var timeout = Stopwatch.StartNew();
        while (!Ready() && timeout.Elapsed < TimeSpan.FromSeconds(30))
            await Task.Delay(20);
        Check(Ready(), $"Video resolution did not become {width}x{height}, playing={playing}; {editor.Status}");
    }

    private static async Task WaitForFrameChange(EditorViewModel editor)
    {
        double frame = editor.FramePosition;
        var timeout = Stopwatch.StartNew();
        while (editor.FramePosition == frame && timeout.Elapsed < TimeSpan.FromSeconds(30))
            await Task.Delay(20);
        Check(editor.FramePosition != frame && editor.IsPlaying, "Playback stopped advancing.");
    }

    // Manual benchmark: native-resolution fullscreen playback over a maximized editor with docked scopes.
    private static async Task RunFullscreenPlaybackBenchmark()
    {
        string[] arguments = Environment.GetCommandLineArgs();
        int option = Array.IndexOf(arguments, "--fullscreen-playback-benchmark");
        string source;
        if (option + 1 < arguments.Length && !arguments[option + 1].StartsWith("--", StringComparison.Ordinal))
            source = Path.GetFullPath(arguments[option + 1]);
        else
        {
            source = Path.Combine(TemporaryDirectory, "fullscreen-benchmark-4k.mp4");
            await RunVideoToolAsync("ffmpeg",
            [
                "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=3840x2160:rate=30:duration=10,noise=alls=12:allf=t+u",
                "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", source
            ]);
        }
        var window = new MainWindow { WindowState = WindowState.Maximized };
        var editor = window.Editor;
        var gaps = new List<double>();
        long previous = 0;
        void ObserveFrame(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName != nameof(EditorViewModel.FramePosition) || !editor.IsPlaying)
                return;
            long now = Stopwatch.GetTimestamp();
            if (previous != 0)
                gaps.Add(PlaybackDiagnostics.Milliseconds(previous, now));
            previous = now;
        }
        try
        {
            await ShowLinkedRgbWindowAsync(window);
            await editor.LoadAsync(source);
            var video = editor.SourceVideo!;
            editor.Warmth = 20;
            editor.PropertyChanged += ObserveFrame;
            Console.WriteLine($"FULLSCREEN PLAYBACK: {video.Width}x{video.Height} {video.FrameRate:0.##} fps {Path.GetFileName(source)};"
                + $" {Environment.ProcessorCount} logical processors; CPU is this process only (FFmpeg excluded).");
            using var process = Process.GetCurrentProcess();
            foreach (int scope in (int[])[0, 1, 0, 1])
            {
                editor.ScopeIndex = scope;
                PresentationKey(window, Key.F12);
                var fullscreen = Application.Current.Windows.OfType<FullscreenWindow>().Single();
                var timeout = Stopwatch.StartNew();
                while ((editor.EditedPreview?.PixelWidth != video.Width || !editor.IsPlaying) && timeout.Elapsed < TimeSpan.FromSeconds(30))
                    await Task.Delay(20);
                Check(editor.EditedPreview?.PixelWidth == video.Width && editor.IsPlaying, "Fullscreen playback did not reach native resolution.");
                await Task.Delay(2000);
                gaps.Clear();
                previous = 0;
                int histograms = editor.HistogramCalculations;
                long slow = editor.PlaybackDiagnostics.SlowFrames;
                int paradeRenders = 0;
                long paradeVersion = window.ParadeChart.RenderedVersion;
                var gcPause = GC.GetTotalPauseDuration();
                int gen2 = GC.CollectionCount(2);
                process.Refresh();
                var cpu = process.TotalProcessorTime;
                var clock = Stopwatch.StartNew();
                while (clock.Elapsed < TimeSpan.FromSeconds(6))
                {
                    await Task.Delay(10);
                    if (window.ParadeChart.RenderedVersion != paradeVersion)
                    {
                        paradeVersion = window.ParadeChart.RenderedVersion;
                        paradeRenders++;
                    }
                }
                process.Refresh();
                double cores = (process.TotalProcessorTime - cpu).TotalSeconds / clock.Elapsed.TotalSeconds;
                Check(editor.IsPlaying && gaps.Count >= 10, "Fullscreen playback stopped during measurement.");
                double p95 = gaps.Order().ElementAt((int)((gaps.Count - 1) * 0.95));
                Console.WriteLine($"  {(scope == 0 ? "parade" : "histogram")} selected: {(gaps.Count + 1) / clock.Elapsed.TotalSeconds:F1} fps;"
                    + $" p95 gap {p95:F1} ms; max {gaps.Max():F1} ms; slow frames {editor.PlaybackDiagnostics.SlowFrames - slow};"
                    + $" CPU {cores:F2} cores; histograms {editor.HistogramCalculations - histograms}; parade renders {paradeRenders};"
                    + $" GC pause {(GC.GetTotalPauseDuration() - gcPause).TotalMilliseconds:F0} ms, gen2 {GC.CollectionCount(2) - gen2}");
                if (editor.PlaybackDiagnostics.SlowFrames != slow)
                    Console.WriteLine(editor.PlaybackDiagnostics.Describe());
                PresentationKey(fullscreen, Key.F12);
                timeout.Restart();
                while (editor.EditedPreview?.PixelWidth == video.Width && timeout.Elapsed < TimeSpan.FromSeconds(30))
                    await Task.Delay(20);
            }
        }
        finally
        {
            editor.PropertyChanged -= ObserveFrame;
            editor.PausePlayback();
            window.Close();
            await WaitForReleaseAsync(source);
        }
    }

    private static async Task RunFullscreenResolutionTests()
    {
        await TestAsync("Fullscreen video decodes native frames for playback, pause and seeking, then restores compact editor previews", async () =>
        {
            string source = Path.Combine(TemporaryDirectory, "native-fullscreen.mp4");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=2:duration=2",
                    "-c:v", "libx264", "-pix_fmt", "yuv420p", source]);
            byte[] unchanged = File.ReadAllBytes(source);
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.LoadAsync(source);
                await WaitForVideoResolution(editor, 640, 360, true);
                editor.Warmth = 20;
                editor.RotateRight();
                ((Button)FindVisuals<Button>(window).Single(button =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(button) == "Fullscreen"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var fullscreen = Application.Current.Windows.OfType<FullscreenWindow>().Single();
                await WaitForVideoResolution(editor, 1920, 1080, true);
                fullscreen.UpdateLayout();
                var image = (Image)fullscreen.FindName("FullscreenImage");
                Check(ReferenceEquals(image.Source, editor.EditedPreview)
                    && image.LayoutTransform is RotateTransform { Angle: 90 } && editor.Warmth == 20,
                    "Native fullscreen lost correction, source synchronization or rotation.");
                double frame = editor.FramePosition;
                var timeout = Stopwatch.StartNew();
                while (editor.FramePosition == frame && timeout.Elapsed < TimeSpan.FromSeconds(30))
                    await Task.Delay(20);
                Check(editor.FramePosition != frame && ((BitmapSource)image.Source).PixelWidth == 1920,
                    "Only the first fullscreen frame was full resolution.");
                timeout.Restart();
                while (!editor.MainPreviewCovered && timeout.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(20);
                Check(editor.MainPreviewCovered && !editor.ScopesVisible && window.ParadeChart.Suspended,
                    "Fullscreen did not detect that it covers the editor previews and docked scopes.");
                editor.ScopeIndex = 0;
                byte[] hiddenOriginal = ReadPixels(editor.OriginalPreview!);
                int imageChanges = editor.ImageChangeCalculations;
                long parade = window.ParadeChart.RenderedVersion;
                await WaitForFrameChange(editor);
                await Task.Delay(300);
                Check(ReadPixels(editor.OriginalPreview!).SequenceEqual(hiddenOriginal)
                    && editor.ImageChangeCalculations == imageChanges && window.ParadeChart.RenderedVersion == parade,
                    "Covered fullscreen playback kept uploading the hidden original or refreshing hidden readouts and parade.");
                editor.ScopeIndex = 1;
                int histograms = editor.HistogramCalculations;
                await WaitForFrameChange(editor);
                Check(editor.HistogramCalculations == histograms, "Covered fullscreen playback kept calculating the hidden histogram.");
                editor.ScopeIndex = 0;
                ((Button)fullscreen.FindName("FullscreenOriginalButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                byte[] shownOriginal = ReadPixels(editor.OriginalPreview!);
                Check(shownOriginal.SequenceEqual(editor.OriginalFrame!.Pixels)
                    && ColorProcessor.Process(shownOriginal, 1920, 1080, EditorSettings(editor)).SequenceEqual(ReadPixels(editor.EditedPreview!)),
                    "Showing the fullscreen original did not refresh it to the frame behind the edited preview.");
                fullscreen.UpdateLayout();
                Check(ReferenceEquals(image.Source, editor.OriginalPreview) && ((BitmapSource)image.Source).PixelHeight == 1080
                    && editor.IsPlaying && !editor.ShowOriginal, "Fullscreen original view lost native frames or changed the editor comparison.");
                await WaitForFrameChange(editor);
                Check(ReadPixels(editor.OriginalPreview!).SequenceEqual(editor.OriginalFrame!.Pixels),
                    "The fullscreen original stopped receiving live frames.");
                PresentationKey(fullscreen, Key.Space);
                await WaitForVideoResolution(editor, 1920, 1080, false);
                editor.VideoPosition = 1;
                await WaitForPreview(editor);
                await WaitForVideoResolution(editor, 1920, 1080, false);
                fullscreen.UpdateLayout();
                Check(fullscreen.PixelInspector.Inspect(image, InspectorPoint(fullscreen, image, 1919, 1079), false),
                    "The inspector could not reach a native-resolution pixel near the rotated frame edge.");
                var inspection = fullscreen.PixelInspector.Inspection!;
                CheckInspectorPixel(inspection.Current, editor.OriginalPreview!, 1919, 1079);
                CheckInspectorPixel(inspection.Other, editor.EditedPreview!, 1919, 1079);
                editor.Exposure = 0.5;
                editor.SetCorrectionKeyframe();
                editor.CutVideoAt(1, true);
                await WaitForPreview(editor);
                await WaitForVideoResolution(editor, 1920, 1080, false);
                var keyframes = editor.CorrectionKeyframes.ToArray();
                double paused = editor.FramePosition;
                PresentationKey(fullscreen, Key.Escape);
                await WaitForVideoResolution(editor, 1600, 900, false);
                Check(Math.Abs(editor.FramePosition - paused) < 0.000001 && editor.RotationDegrees == 90
                    && editor.Warmth == 20 && editor.IsVerticalSplit, "Leaving paused fullscreen changed position, grading or comparison.");
                PresentationKey(window, Key.F12);
                fullscreen = Application.Current.Windows.OfType<FullscreenWindow>().Single();
                await WaitForVideoResolution(editor, 1920, 1080, true);
                timeout.Restart();
                while (!editor.MainPreviewCovered && timeout.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(20);
                image = (Image)fullscreen.FindName("FullscreenImage");
                fullscreen.UpdateLayout();
                Check(editor.MainPreviewCovered && fullscreen.PixelInspector.Inspect(image, InspectorPoint(fullscreen, image, 960, 540), false),
                    "The inspector could not sample covered fullscreen playback.");
                inspection = fullscreen.PixelInspector.Inspection!;
                CheckInspectorPixel(inspection.Current, editor.EditedPreview!, 960, 540);
                CheckInspectorPixel(inspection.Other, editor.OriginalFrame!.ToBitmap(), 960, 540);
                window.FloatAdjustmentsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(editor.MainPreviewCovered && editor.ScopesVisible && !window.ParadeChart.Suspended,
                    "Floating scopes stopped while fullscreen covered the editor.");
                parade = window.ParadeChart.RenderedVersion;
                timeout.Restart();
                while (window.ParadeChart.RenderedVersion == parade && timeout.Elapsed < TimeSpan.FromSeconds(30))
                    await Task.Delay(20);
                Check(window.ParadeChart.RenderedVersion != parade, "The floating parade did not follow covered fullscreen playback.");
                window.FloatAdjustmentsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(window.FloatingAdjustmentsWindow is null && !editor.ScopesVisible && window.ParadeChart.Suspended,
                    "Docking scopes under fullscreen did not suspend them again.");
                PresentationKey(fullscreen, Key.F12);
                await WaitForVideoResolution(editor, 640, 360, true);
                Check(!editor.MainPreviewCovered && editor.ScopesVisible && !window.ParadeChart.Suspended,
                    "Leaving fullscreen did not resume the editor previews and scopes.");
                parade = window.ParadeChart.RenderedVersion;
                imageChanges = editor.ImageChangeCalculations;
                timeout.Restart();
                while ((window.ParadeChart.RenderedVersion == parade || editor.ImageChangeCalculations == imageChanges)
                    && timeout.Elapsed < TimeSpan.FromSeconds(30))
                    await Task.Delay(20);
                Check(window.ParadeChart.RenderedVersion != parade && editor.ImageChangeCalculations != imageChanges,
                    "The editor parade and RGB readouts did not resume after fullscreen.");
                Check(editor.RotationDegrees == 90 && editor.Warmth == 20 && File.ReadAllBytes(source).SequenceEqual(unchanged),
                    "Leaving playing fullscreen changed corrections, rotation or source bytes.");
                Check(editor.CorrectionKeyframes.SequenceEqual(keyframes) && editor.VideoMinimum == 1,
                    "Fullscreen resolution transitions changed keyframes or trims.");
                PresentationKey(window, Key.F12);
                Application.Current.Windows.OfType<FullscreenWindow>().Single().Close();
                PresentationKey(window, Key.F12);
                fullscreen = Application.Current.Windows.OfType<FullscreenWindow>().Single();
                await WaitForVideoResolution(editor, 1920, 1080, true);
                PresentationKey(fullscreen, Key.Space);
                await WaitForVideoResolution(editor, 1920, 1080, false);
                editor.RestoreLoadedCorrection();
                await WaitForPreview(editor);
                await WaitForVideoResolution(editor, 1920, 1080, false);
                Check(editor.CorrectionKeyframes.Count == 0 && editor.VideoMinimum == 1 && editor.RotationDegrees == 90,
                    "Restoring loaded correction after rapid fullscreen reentry changed trims, orientation or resolution.");
                fullscreen.Close();
                await WaitForVideoResolution(editor, 1600, 900, false);
                await editor.LoadAsync(CreateFixture("fullscreen-unchanged-photo.png", 80, 60));
                await WaitForPreview(editor);
                var photoPreview = editor.Preview;
                PresentationKey(window, Key.F12);
                fullscreen = Application.Current.Windows.OfType<FullscreenWindow>().Single();
                fullscreen.UpdateLayout();
                Check(!editor.IsVideo && ReferenceEquals(((Image)fullscreen.FindName("FullscreenImage")).Source, photoPreview),
                    "The video resolution change affected photo fullscreen.");
                fullscreen.Close();
            }
            finally { window.Close(); }
        });
    }
}
