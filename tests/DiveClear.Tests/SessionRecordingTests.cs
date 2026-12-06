using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DiveClear.App;

namespace DiveClear.Tests;

internal static partial class Program
{
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendRecordingMessage(nint hwnd, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out NativeRect bounds);

    private static async Task RunSessionRecordingTests()
    {
        static RecordingWindow OpenControls(Window owner)
        {
            Check(MainWindow.HandleRecordingKey(owner, Key.F9, ModifierKeys.Control | ModifierKeys.Shift, false),
                "Ctrl+Shift+F9 did not open the recorder.");
            return owner.OwnedWindows.OfType<RecordingWindow>().Single();
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        await TestAsync("Recording controls pass the exact selected input only after Start", async () =>
        {
            const string named = "OpenAL Soft on Headset (USB [2])";
            const string second = "OpenAL Soft on Microphone intégré";
            string log = $"[in#0 @ 123] List of OpenAL capture devices on this system:\r\n[in#0 @ 123]   {named}\r\n[in#0 @ 123]   {second}\r\nError opening input file .";
            Check(VideoService.ParseRecordingMicrophones(log)?.SequenceEqual([named, second]) == true,
                "Microphone discovery lost or altered a device name, or listed a diagnostic as a device.");
            List<string?> inputs = [];
            var panel = new RecordingWindow(named, RecordingPreset.Smooth, (input, _) => inputs.Add(input), _ => { });
            try
            {
                panel.Show();
                await WaitUntil(() => panel.DeviceNotice.Text != "Looking for microphones...", "Device discovery did not finish.");
                Check(inputs.Count == 0 && ((RecordingWindow.Input)panel.InputDevice.SelectedItem).Label == "Headset (USB [2])",
                    "Device discovery started a recording or changed the selected named input.");
                Click(panel.StartRecording);
                panel.InputDevice.SelectedIndex = 1;
                Click(panel.StartRecording);
                panel.InputDevice.SelectedIndex = 0;
                Click(panel.StartRecording);
                Check(inputs.SequenceEqual(new string?[] { named, "", null }), "Named, default and silent inputs did not reach Start distinctly.");
            }
            finally { panel.Close(); }
        });
        await TestAsync("Ctrl+Shift+F9 starts and stops capture with the indicator pinned while switching windows", async () =>
        {
            var editor = new MainWindow();
            var blue = new Border { Background = Brushes.Blue };
            var dialog = new Window { Content = blue, WindowStartupLocation = WindowStartupLocation.CenterOwner, WindowStyle = WindowStyle.None };
            var unrelated = new Window { Content = new Border { Background = Brushes.Red }, Width = 360, Height = 240 };
            string path = Path.Combine(TemporaryDirectory, "my session.mp4");
            int prompts = 0;
            editor.ChooseRecordingFile = owner => { prompts++; Check(owner == dialog, "Wrong save dialog owner."); return path; };
            try
            {
                await ShowLinkedRgbWindowAsync(editor);
                editor.WindowState = WindowState.Maximized;
                var backdrop = new Border { Background = Brushes.Lime, IsHitTestVisible = false };
                var layout = (Grid)editor.Content;
                Grid.SetRowSpan(backdrop, layout.RowDefinitions.Count);
                layout.Children.Add(backdrop);
                editor.UpdateLayout();
                dialog.Width = editor.ActualWidth / 5;
                dialog.Height = editor.ActualHeight / 3;
                foreach (var modifiers in new[] { ModifierKeys.None, ModifierKeys.Control, ModifierKeys.Shift, ModifierKeys.Control | ModifierKeys.Alt, ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt })
                    Check(!MainWindow.HandleRecordingKey(editor, Key.F9, modifiers, false), "An unintended shortcut triggered the recorder.");
                var panel = OpenControls(editor);
                NativeRect work = MonitorInfo.ForWindow(new WindowInteropHelper(editor).Handle).Work;
                bool InCorner() => GetWindowRect(new WindowInteropHelper(panel).Handle, out var bounds)
                    && bounds.Left == work.Left && bounds.Top == work.Top;
                Check(InCorner(), "Recording setup did not open at the monitor's top-left work-area corner.");
                Check(panel.InputDevice.SelectedIndex == 0 && Equals(panel.Quality.SelectedItem, RecordingPreset.Smooth)
                    && panel.StartRecording.IsVisible && !panel.StopRecording.IsVisible, "The default was not smooth, silent recording.");
                Size setup = panel.RenderSize;
                MainWindow.HandleRecordingKey(editor, Key.F9, ModifierKeys.Control | ModifierKeys.Shift, true);
                MainWindow.HandleRecordingKey(panel, Key.F9, ModifierKeys.Control | ModifierKeys.Shift, false);
                await WaitUntil(() => panel.ActualWidth < setup.Width && panel.ActualHeight < setup.Height / 2,
                    "The recording indicator did not shrink after Start.");
                Check(!panel.InputDevice.IsVisible && !panel.Quality.IsVisible && !panel.StartRecording.IsVisible && panel.StopRecording.IsVisible
                    && Equals(panel.StopRecording.Content, panel.HasGlobalShortcut ? "REC   Ctrl+Shift+F9: stop" : "REC   Click to stop"),
                    "The pinned REC badge did not replace the setup controls.");
                await WaitUntil(InCorner, "The recording indicator was not at the monitor's top-left work-area corner.");
                panel.Background = Brushes.Red;
                await Task.Delay(350);
                panel.Close();
                Check(panel.IsVisible && panel.Topmost && panel.Owner is null, "The pinned indicator could be closed or hidden by its owner.");
                editor.WindowState = WindowState.Minimized;
                await Task.Delay(120);
                Check(panel.IsVisible && InCorner(), "Minimizing SeaClear hid or moved the recording indicator.");
                editor.WindowState = WindowState.Maximized;
                dialog.Owner = editor;
                dialog.Show();
                dialog.Activate();
                await WaitUntil(() => dialog.IsActive, "The owned dialog did not activate.");
                await Task.Delay(300);
                Check(AdornerLayer.GetAdornerLayer(blue)?.GetAdorners(blue) is not { Length: > 0 } && panel.StopRecording.IsVisible,
                    "The active dialog must not add a second recording badge.");
                dialog.Left += editor.ActualWidth / 4;
                await Task.Delay(300);
                unrelated.Show();
                unrelated.Activate();
                await WaitUntil(() => unrelated.IsActive, "The unrelated window did not activate.");
                await Task.Delay(300);
                Check(prompts == 0 && !File.Exists(path), "Opening the controls published a recording.");
                unrelated.Close();
                dialog.Activate();
                await WaitUntil(() => dialog.IsActive, "Focus did not return to the SeaClear dialog.");
                Check(panel.IsVisible && InCorner() && prompts == 0, "The indicator did not stay pinned while switching windows.");
                Check(!MainWindow.HandleRecordingKey(dialog, Key.F9, ModifierKeys.Control | ModifierKeys.Alt, false)
                    && MainWindow.HandleRecordingKey(dialog, Key.F9, ModifierKeys.Control | ModifierKeys.Shift, false),
                    "Only Ctrl+Shift+F9 should stop the session from an owned dialog.");
                await editor.RecordingOperation.WaitAsync(TimeSpan.FromSeconds(15));
                Check(prompts == 1 && !panel.IsVisible && File.Exists(path), $"Recording was not saved: {editor.Editor.Status}");
                using var metadata = JsonDocument.Parse(await VideoService.ReadAllMetadataJsonAsync(path));
                var streams = metadata.RootElement.GetProperty("streams");
                Check(streams.GetArrayLength() == 1 && streams[0].GetProperty("codec_name").GetString() == "h264",
                    "The recording was not silent H.264.");
                int width = streams[0].GetProperty("width").GetInt32(), height = streams[0].GetProperty("height").GetInt32();
                Check(Math.Max(width, height) <= 1280 && Math.Min(width, height) <= 720 && streams[0].GetProperty("avg_frame_rate").GetString() == "30/1",
                    $"The default recording did not stay within the 720p30 budget: {width} x {height}.");
                string raw = Path.Combine(TemporaryDirectory, "recorded-workspace.rgb");
                await RunVideoToolAsync("ffmpeg", ["-v", "error", "-i", path, "-vf", "scale=64:36:flags=area", "-pix_fmt", "rgb24", "-f", "rawvideo", raw]);
                var frames = (await File.ReadAllBytesAsync(raw)).Chunk(64 * 36 * 3).ToArray();
                static bool HasColor(byte[] f, int x, int y, int channel) => f[(y * 64 + x) * 3 + channel] > 220;
                bool HasDialog(int center, int uncovered) => frames.Any(f =>
                    HasColor(f, center, 18, 2) && HasColor(f, center - 10, 18, 1) && HasColor(f, center, 6, 1)
                    && HasColor(f, uncovered, 18, 1) && HasColor(f, 3, 3, 1) && HasColor(f, 60, 32, 1));
                Check(HasDialog(32, 48) && HasDialog(48, 32),
                    "The dialog did not move across the fixed, visible editor at its on-screen size.");
                Check(frames.Any(f => f.Max() < 8) && frames.All(f => !HasColor(f, 32, 18, 0)),
                    "Switching to another app did not blank the frame or captured the unrelated red window.");
            }
            finally
            {
                editor.ChooseRecordingFile = _ => null;
                if (unrelated.IsVisible) unrelated.Close();
                if (dialog.IsVisible) dialog.Close();
                editor.Close();
            }
        });
        await TestAsync("Match video color records its title and the bottom-right corner of its Close button", async () =>
        {
            var editor = new MainWindow();
            var dialog = new ReferenceMatchWindow(editor.Editor);
            try
            {
                await ShowLinkedRgbWindowAsync(editor);
                editor.WindowState = WindowState.Normal;
                editor.Width = editor.MinWidth;
                editor.Height = editor.MinHeight;
                var layout = (Grid)editor.Content;
                var backdrop = new Border { Background = Brushes.Lime };
                Grid.SetRowSpan(backdrop, layout.RowDefinitions.Count);
                layout.Children.Add(backdrop);
                editor.UpdateLayout();
                dialog.Owner = editor;
                dialog.Show();
                dialog.Activate();
                dialog.Left = editor.Left + editor.ActualWidth - dialog.ActualWidth + 80;
                dialog.Top = editor.Top + editor.ActualHeight - dialog.ActualHeight + 80;
                var close = FindVisuals<Button>(dialog).Single(b => Equals(b.Content, "Close"));
                close.Background = Brushes.Magenta;
                dialog.UpdateLayout();
                await Task.Delay(200);

                var session = new SessionRecording(editor, dialog);
                try
                {
                    session.Stop(false);
                    await session.Completion.WaitAsync(TimeSpan.FromSeconds(15));
                    using var metadata = JsonDocument.Parse(await VideoService.ReadAllMetadataJsonAsync(session.TemporaryPath));
                    var stream = metadata.RootElement.GetProperty("streams")[0];
                    int w = stream.GetProperty("width").GetInt32(), h = stream.GetProperty("height").GetInt32();
                    string raw = Path.Combine(TemporaryDirectory, "match-dialog.rgb");
                    await RunVideoToolAsync("ffmpeg", ["-v", "error", "-i", session.TemporaryPath, "-frames:v", "1", "-pix_fmt", "rgb24", "-f", "rawvideo", raw]);
                    byte[] pixels = await File.ReadAllBytesAsync(raw);
                    var root = (FrameworkElement)VisualTreeHelper.GetChild(editor, 0);
                    Rect screen = new(root.PointToScreen(new Point()), root.PointToScreen(new Point(root.ActualWidth, root.ActualHeight)));
                    var client = (FrameworkElement)VisualTreeHelper.GetChild(dialog, 0);
                    var clientTop = client.PointToScreen(new Point());
                    var clientEnd = client.PointToScreen(new Point(client.ActualWidth, client.ActualHeight));
                    Check(clientEnd.X > screen.Right && clientEnd.Y > screen.Bottom, "The test dialog must overhang both edges of the editor.");
                    Check(GetWindowRect(new WindowInteropHelper(dialog).Handle, out var bounds), "Could not locate the native title bar.");
                    screen.Union(new Rect(new Point(bounds.Left, bounds.Top), new Point(bounds.Right, clientEnd.Y)));
                    double scale = Math.Min(1, Math.Min(w / screen.Width, h / screen.Height));
                    (int X, int Y) Project(Point p) => ((int)((w - screen.Width * scale) / 2 + (p.X - screen.Left) * scale),
                        (int)((h - screen.Height * scale) / 2 + (p.Y - screen.Top) * scale));
                    bool ButtonAt(Point local)
                    {
                        var p = Project(close.PointToScreen(local));
                        int i = (p.Y * w + p.X) * 3;
                        return pixels[i] > 170 && pixels[i + 1] < 70 && pixels[i + 2] > 170;
                    }
                    bool wholeButton = ButtonAt(new Point(8, 8)) && ButtonAt(new Point(close.ActualWidth - 8, close.ActualHeight - 8));

                    double dpi = VisualTreeHelper.GetDpi(dialog).DpiScaleX;
                    var from = Project(new Point(clientTop.X + 30 * dpi, bounds.Top + (clientTop.Y - bounds.Top) * 0.25));
                    var to = Project(new Point(clientTop.X + 190 * dpi, clientTop.Y - 3 * dpi));
                    int min = 255, max = 0;
                    for (int y = from.Y; y < to.Y; y++)
                        for (int x = from.X; x < to.X; x++)
                        {
                            int value = pixels[(y * w + x) * 3];
                            min = Math.Min(min, value);
                            max = Math.Max(max, value);
                        }
                    Check(wholeButton && max - min > 70,
                        $"Match dialog lost its button edges or title text: whole Close button {wholeButton}; caption contrast {max - min}.");
                }
                finally { session.CleanUp(); }
            }
            finally { if (dialog.IsVisible) dialog.Close(); editor.Close(); }
        });
        await TestAsync("Each quality setting records changing editor content at the selected dimensions and frame rate", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                window.WindowState = WindowState.Maximized;
                var gray = new SolidColorBrush(Colors.Gray);
                var marker = new Border { Width = 120, Height = 120, Background = gray };
                var layout = (Grid)window.Content;
                Grid.SetRowSpan(marker, layout.RowDefinitions.Count);
                layout.Children.Add(marker);
                window.UpdateLayout();
                var screen = MonitorInfo.PixelSize(new WindowInteropHelper(window).Handle);
                foreach (var preset in new[] { RecordingPreset.Native, RecordingPreset.Balanced, RecordingPreset.Smooth })
                {
                    string path = Path.Combine(TemporaryDirectory, $"recording-{preset.Fps}.mp4");
                    window.ChooseRecordingFile = _ => path;
                    var panel = OpenControls(window);
                    panel.Quality.SelectedItem = preset;
                    Click(panel.StartRecording);
                    window.Activate();
                    var clock = Stopwatch.StartNew();
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(12) };
                    timer.Tick += (_, _) =>
                    {
                        byte value = (byte)(16 + 2 * ((clock.ElapsedMilliseconds / 12) % 112));
                        gray.Color = Color.FromRgb(value, value, value);
                    };
                    timer.Start();
                    try { await Task.Delay(2400); }
                    finally { timer.Stop(); }
                    Click(panel.StopRecording);
                    await window.RecordingOperation.WaitAsync(TimeSpan.FromSeconds(20));
                    using var metadata = JsonDocument.Parse(await VideoService.ReadAllMetadataJsonAsync(path));
                    var stream = metadata.RootElement.GetProperty("streams")[0];
                    int w = stream.GetProperty("width").GetInt32(), h = stream.GetProperty("height").GetInt32();
                    Check(stream.GetProperty("avg_frame_rate").GetString() == $"{preset.Fps}/1" && (w, h) == VideoService.FitDimensions(screen.Width, screen.Height, preset.Resolution),
                        "The selected recording dimensions or rate were not used.");
                    string samples = Path.ChangeExtension(path, ".gray");
                    await RunVideoToolAsync("ffmpeg", ["-v", "error", "-i", path, "-vf", "crop=8:8,scale=1:1", "-pix_fmt", "gray", "-f", "rawvideo", samples]);
                    var levels = await File.ReadAllBytesAsync(samples);
                    int changes = levels.Zip(levels.Skip(1)).Count(pair => Math.Abs(pair.First - pair.Second) > 1);
                    double seconds = double.Parse(stream.GetProperty("duration").GetString()!, CultureInfo.InvariantCulture);
                    Console.WriteLine($"  {w} x {h} at {preset.Fps} fps: {changes / seconds:F1} visible changes/s");
                    Check(changes >= 2, "Only a frozen frame was recorded while the editor was changing.");
                }
            }
            finally { window.ChooseRecordingFile = _ => null; window.Close(); }
        });
        await TestAsync("Narration saves audible AAC synchronized to the video and stops at the final frame", async () =>
        {
            string path = Path.Combine(TemporaryDirectory, "narrated session.mp4");
            // Substitute a paced tone for the live microphone. Tests must never capture room audio.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await VideoService.RecordWindowAsync(path, 65, 49, 15, async (stream, token) =>
            {
                byte[] frame = new byte[65 * 49 * 4];
                for (int i = 0; i < 15; i++)
                    await stream.WriteAsync(frame, token);
            }, ["-re", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000"], timeout.Token);
            using var metadata = JsonDocument.Parse(await VideoService.ReadAllMetadataJsonAsync(path));
            var streams = metadata.RootElement.GetProperty("streams").EnumerateArray().ToArray();
            var video = streams.Single(s => s.GetProperty("codec_type").GetString() == "video");
            var audio = streams.Single(s => s.GetProperty("codec_type").GetString() == "audio");
            static double Seconds(JsonElement stream, string field) => double.Parse(stream.GetProperty(field).GetString()!, CultureInfo.InvariantCulture);
            Check(video.GetProperty("width").GetInt32() == 65 && video.GetProperty("height").GetInt32() == 49
                && audio.GetProperty("codec_name").GetString() == "aac" && audio.GetProperty("channels").GetInt32() == 1
                && Math.Abs(Seconds(audio, "start_time") - Seconds(video, "start_time")) < 0.05
                && Math.Abs(Seconds(audio, "duration") - Seconds(video, "duration")) < 0.07,
                "The voice-over did not retain the screen dimensions or match the video timeline.");
            string samples = Path.Combine(TemporaryDirectory, "voice-over.pcm");
            await RunVideoToolAsync("ffmpeg", ["-v", "error", "-i", path, "-map", "0:a:0", "-f", "s16le", samples]);
            byte[] pcm = await File.ReadAllBytesAsync(samples);
            Check(Enumerable.Range(0, pcm.Length / 2).Any(i => BitConverter.ToInt16(pcm, i * 2) > 1500),
                "The saved voice-over was silent.");
        });
        await TestAsync("An unavailable voice input fails before capture instead of publishing silent video", async () =>
        {
            string path = Path.Combine(TemporaryDirectory, "missing microphone.mp4");
            bool wrote = false;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                await VideoService.RecordWindowAsync(path, 64, 48, 15, (_, _) => { wrote = true; return Task.CompletedTask; },
                    ["-f", "lavfi", "-i", "missing_capture_device"], timeout.Token);
                throw new InvalidOperationException("The recorder accepted a missing audio input.");
            }
            catch (IOException ex) when (ex.Message.Contains("missing_capture_device")) { }
            Check(!wrote && !File.Exists(path), "An audio failure started the video or left a partial recording.");
        });
        await TestAsync("Cancel after stopping or closing discards the session without publishing a file", async () =>
        {
            var editor = new MainWindow();
            int prompts = 0;
            editor.ChooseRecordingFile = _ => { prompts++; return null; };
            try
            {
                await ShowLinkedRgbWindowAsync(editor);
                var idle = OpenControls(editor);
                idle.Close();
                Check(prompts == 0, "Closing the idle recorder prompted to save a file.");
                var panel = OpenControls(editor);
                Click(panel.StartRecording);
                MainWindow.HandleRecordingKey(panel, Key.F9, ModifierKeys.Control | ModifierKeys.Shift, true);
                Check(panel.IsVisible && prompts == 0, "A repeating stop key ended the recording.");
                // Dispatch the Windows hotkey notification to our test window, not physical keys to the user's desktop.
                if (panel.HasGlobalShortcut)
                    SendRecordingMessage(new WindowInteropHelper(panel).Handle, 0x0312, 1, (0x78 << 16) | 6);
                else
                    Click(panel.StopRecording);
                await editor.RecordingOperation.WaitAsync(TimeSpan.FromSeconds(15));
                Check(prompts == 1 && editor.Editor.Status.Contains("discarded"), "Cancel did not discard the recording.");
                Click(OpenControls(editor).StartRecording);
                editor.Close();
                await WaitUntil(() => !editor.IsVisible, "Closing while recording did not finish.");
                Check(prompts == 2, "Closing the editor lost the recording without a save/discard choice.");
            }
            finally { if (editor.IsVisible) editor.Close(); }
        });
        await TestAsync("Aborting a recording releases its temporary MP4 and a failed save preserves an existing file", async () =>
        {
            var editor = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(editor);
                var canceled = new SessionRecording(editor, editor);
                try
                {
                    await WaitUntil(() => File.Exists(canceled.TemporaryPath), "The session encoder did not open its output.");
                    canceled.Stop(discard: true);
                    try { await canceled.Completion.WaitAsync(TimeSpan.FromSeconds(10)); }
                    catch (Exception ex) when (ex is OperationCanceledException or IOException) { }
                }
                finally { canceled.CleanUp(); }
                Check(!File.Exists(canceled.TemporaryPath), "Discard left the recording on disk.");

                string existing = Path.Combine(TemporaryDirectory, "existing-session.mp4");
                await File.WriteAllTextAsync(existing, "original");
                var finished = new SessionRecording(editor, editor);
                try
                {
                    finished.Stop(discard: false);
                    await finished.Completion;
                    try { await finished.SaveAsync(existing); }
                    catch (IOException) { }
                    Check(await File.ReadAllTextAsync(existing) == "original" && File.Exists(finished.TemporaryPath),
                        "A failed save replaced an existing file or lost the recording before retry.");
                }
                finally { finished.CleanUp(); }
            }
            finally { editor.Close(); }
        });
    }
}
