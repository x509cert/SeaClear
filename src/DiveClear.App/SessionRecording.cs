using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DiveClear.App;

internal sealed record RecordingPreset(string Label, VideoExportResolution Resolution, int Fps)
{
    internal static readonly RecordingPreset Smooth = new("Smooth: up to 720p, 30 fps", VideoExportResolution.Hd720, 30);
    internal static readonly RecordingPreset Balanced = new("Balanced: up to 1080p, 24 fps", VideoExportResolution.FullHd1080, 24);
    internal static readonly RecordingPreset Native = new("Full detail: screen resolution, 15 fps", VideoExportResolution.Original, 15);
}

internal sealed class SessionRecording
{
    private readonly record struct WindowLayer(Window Window, FrameworkElement Root, Rect Client, Rect Caption)
    {
        internal Rect Bounds => Rect.Union(Client, Caption);
    }

    private static readonly Geometry Pointer = CreatePointer();
    private readonly MainWindow editor;
    private readonly ConditionalWeakTable<Window, RecordingCaption> captions = new();
    internal string? Microphone { get; }
    internal RecordingPreset Preset { get; }
    internal bool IsCapturing => clock.IsRunning;
    private readonly RenderTargetBitmap bitmap;
    private readonly byte[] pixels;
    private readonly Stopwatch clock = new();
    private readonly TaskCompletionSource<TimeSpan> stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource cancellation = new();
    internal string TemporaryPath { get; } = Path.Combine(Path.GetTempPath(), $"SeaClear-session-{Guid.NewGuid():N}.mp4");
    internal Task Completion { get; }

    internal SessionRecording(MainWindow editor, Window initial, string? microphone = null, RecordingPreset? preset = null)
    {
        this.editor = editor;
        Microphone = microphone;
        Preset = preset ?? RecordingPreset.Smooth;
        var screen = MonitorInfo.PixelSize(new WindowInteropHelper(FramingWindow(initial)).Handle);
        var (width, height) = VideoService.FitDimensions(screen.Width, screen.Height, Preset.Resolution);
        bitmap = new(width, height, 96, 96, PixelFormats.Pbgra32);
        pixels = new byte[width * height * 4];
        try
        {
            Capture(initial);
            if (microphone is null) clock.Start();
            Completion = Task.Run(() => VideoService.RecordWindowAsync(TemporaryPath, width, height, Preset.Fps, WriteFramesAsync,
                microphone is null ? null : ["-f", "openal", "-channels", "1", "-sample_rate", "48000", "-i", microphone], cancellation.Token));
        }
        catch
        {
            cancellation.Dispose();
            throw;
        }
    }

    internal static MainWindow? EditorOf(Window? window)
    {
        while (window is not null && window is not MainWindow)
            window = window is RecordingWindow panel ? panel.WorkspaceOwner : window.Owner;
        return window as MainWindow;
    }

    private void Capture(Window? window)
    {
        if (window is RecordingWindow panel) window = panel.WorkspaceOwner;
        var frame = new DrawingVisual();
        using (var drawing = frame.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.Black, null, new Rect(0, 0, bitmap.PixelWidth, bitmap.PixelHeight));
            if (window is not null && !IsConfigurationWindow(window))
                DrawWorkspace(drawing, window);
        }
        bitmap.Render(frame);
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
    }

    private Window FramingWindow(Window active)
    {
        for (Window? owner = active; owner is not null; owner = owner.Owner)
            if (owner is FullscreenWindow) return owner;
        return editor;
    }

    private void DrawWorkspace(DrawingContext drawing, Window active)
    {
        Window surface = FramingWindow(active);
        if (ClientRoot(surface) is not { } root)
            return;

        // Window positions must use the same physical screen coordinates, including on mixed-DPI monitors.
        Rect screen = ScreenBounds(root);
        if (screen.Width <= 0 || screen.Height <= 0)
            return;
        Rect workspace = screen;
        List<WindowLayer>? visible = null;
        if (editor.OwnedWindows.Count > 0)
        {
            var layers = new Dictionary<nint, WindowLayer>();
            foreach (Window other in Application.Current.Windows)
            {
                if (other == editor || other == surface || other is RecordingWindow || EditorOf(other) != editor || ClientRoot(other) is not { } client)
                    continue;
                Rect bounds = ScreenBounds(client);
                var layer = new WindowLayer(other, client, bounds, RecordingCaption.Bounds(other, bounds));
                if (other == active || screen.IntersectsWith(layer.Bounds))
                    layers.Add(new WindowInteropHelper(other).Handle, layer);
            }
            // Walk toward the front so a floating panel or a nested dialog occludes the windows beneath it.
            // Only handles in our own window list ever contribute pixels.
            nint hwnd = new WindowInteropHelper(surface).Handle;
            for (var seen = new HashSet<nint>(); layers.Count > 0 && (hwnd = GetWindow(hwnd, 3 /* GW_HWNDPREV */)) != 0 && seen.Add(hwnd);)
                if (layers.Remove(hwnd, out var layer))
                {
                    (visible ??= []).Add(layer);
                    workspace.Union(layer.Bounds);
                }
        }

        double scale = Math.Min(1, Math.Min(bitmap.PixelWidth / workspace.Width, bitmap.PixelHeight / workspace.Height));
        var viewport = new Rect((bitmap.PixelWidth - workspace.Width * scale) / 2, (bitmap.PixelHeight - workspace.Height * scale) / 2,
            workspace.Width * scale, workspace.Height * scale);
        Rect InFrame(Rect r) => new(viewport.X + (r.X - workspace.X) * scale, viewport.Y + (r.Y - workspace.Y) * scale,
            r.Width * scale, r.Height * scale);

        drawing.PushClip(new RectangleGeometry(viewport));
        DrawWindow(new(surface, root, screen, Rect.Empty));
        if (visible is not null)
            foreach (var layer in visible)
                DrawWindow(layer);
        drawing.Pop();

        void DrawWindow(WindowLayer layer)
        {
            if (IsConfigurationWindow(layer.Window))
            {
                drawing.DrawRectangle(Brushes.Black, null, InFrame(layer.Bounds));
                return;
            }
            if (!layer.Caption.IsEmpty && captions.GetOrCreateValue(layer.Window).Image(layer.Window, layer.Caption) is { } titleBar)
                drawing.DrawImage(titleBar, InFrame(layer.Caption));
            drawing.DrawRectangle(layer.Window.Background, null, InFrame(layer.Client));
            // Render the client root once; rendering Content separately reapplies its layout margin inside the viewbox.
            var view = layer.Root;
            var brush = new VisualBrush(view)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(view.RenderSize),
                Stretch = Stretch.Fill,
                AutoLayoutContent = false
            };
            drawing.DrawRectangle(brush, null, InFrame(layer.Client));
            if (Mouse.DirectlyOver is Visual hit && Window.GetWindow(hit) == layer.Window)
            {
                Point p = Mouse.GetPosition(view);
                if (!new Rect(view.RenderSize).Contains(p)) return;
                var cursor = view.PointToScreen(p);
                drawing.PushTransform(new TranslateTransform(viewport.X + (cursor.X - workspace.X) * scale,
                    viewport.Y + (cursor.Y - workspace.Y) * scale));
                drawing.DrawGeometry(Brushes.White, new Pen(Brushes.Black, 1), Pointer);
                drawing.Pop();
            }
        }
    }

    private static FrameworkElement? ClientRoot(Window window) =>
        window.IsVisible && window.WindowState != WindowState.Minimized && VisualTreeHelper.GetChildrenCount(window) > 0
            ? VisualTreeHelper.GetChild(window, 0) as FrameworkElement : null;

    private static Rect ScreenBounds(FrameworkElement view) =>
        new(view.PointToScreen(new Point()), view.PointToScreen(new Point(view.ActualWidth, view.ActualHeight)));

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetWindow(nint window, uint command);

    private static bool IsConfigurationWindow(Window? window)
    {
        for (; window is not null; window = window.Owner)
            if (window is LlmConnectionWindow)
                return true;
        return false;
    }

    private static Geometry CreatePointer()
    {
        var pointer = Geometry.Parse("M0,0 L0,14 L4,10 L7,16 L10,14 L7,9 L13,9 Z");
        pointer.Freeze();
        return pointer;
    }

    private async Task WriteFramesAsync(Stream output, CancellationToken token)
    {
        if (Microphone is not null)
            await editor.Dispatcher.InvokeAsync(() =>
            {
                if (stopped.Task.IsCompleted) return;
                clock.Start();
                Capture(ActiveWindow());
                editor.ReportRecordingStatus("Recording with microphone. Ctrl+Shift+F9: stop and save.");
            }, DispatcherPriority.Normal, token).Task.ConfigureAwait(false);
        long written = 0;
        while (true)
        {
            bool done = stopped.Task.IsCompleted;
            var elapsed = done ? await stopped.Task.ConfigureAwait(false) : clock.Elapsed;
            // Repeat the last snapshot for any missed ticks. UI stalls must not shorten the recording.
            long due = Math.Max(1, (long)Math.Ceiling(elapsed.TotalSeconds * Preset.Fps));
            while (written < due)
            {
                await output.WriteAsync(pixels, token).ConfigureAwait(false);
                written++;
            }
            if (done)
                return;
            var delay = TimeSpan.FromSeconds((double)written / Preset.Fps) - clock.Elapsed;
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, token).ConfigureAwait(false);
            if (!stopped.Task.IsCompleted)
                await editor.Dispatcher.InvokeAsync(() =>
                {
                    if (!stopped.Task.IsCompleted)
                        Capture(ActiveWindow());
                }, DispatcherPriority.Background, token).Task.ConfigureAwait(false);
        }
    }

    private Window? ActiveWindow() => Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && EditorOf(w) == editor);

    internal void Stop(bool discard)
    {
        stopped.TrySetResult(clock.Elapsed);
        if (discard)
            cancellation.Cancel();
    }

    internal void CleanUp()
    {
        cancellation.Dispose();
        File.Delete(TemporaryPath);
    }

    internal async Task SaveAsync(string destination)
    {
        if (!string.Equals(Path.GetExtension(destination), ".mp4", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose an MP4 filename.");
        // The destination can be on a different drive. Publish only a finished copy and never replace an original.
        string staging = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, $".SeaClear-{Guid.NewGuid():N}.tmp");
        await using var source = File.OpenRead(TemporaryPath);
        var target = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        try
        {
            await using (target)
                await source.CopyToAsync(target).ConfigureAwait(false);
            File.Move(staging, destination);
        }
        finally { File.Delete(staging); }
    }

}

public static partial class VideoService
{
    internal static async Task<IReadOnlyList<string>> ListRecordingMicrophonesAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var process = Start("ffmpeg", ["-hide_banner", "-nostdin", "-f", "openal", "-list_devices", "true", "-i", ""],
            errorEncoding: System.Text.Encoding.UTF8);
        using var registration = token.Register(() => Stop(process));
        var output = ReadToEndOffPoolAsync(process.StandardError);
        try
        {
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            string log = await output.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (ParseRecordingMicrophones(log) is { } devices) return devices;
            CheckExit(process, log, token);
            throw new IOException("FFmpeg did not return a microphone list.");
        }
        finally { await StopAsync(process).ConfigureAwait(false); }
    }

    // OpenAL lists devices on stderr, then intentionally exits without opening an input.
    internal static IReadOnlyList<string>? ParseRecordingMicrophones(string log)
    {
        const string header = "List of OpenAL capture devices on this system:";
        int list = log.IndexOf(header, StringComparison.Ordinal);
        if (list < 0) return null;
        using var reader = new StringReader(log[(list + header.Length)..]);
        List<string> devices = [];
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0) continue;
            int prefix = line.IndexOf("]   ", StringComparison.Ordinal);
            if (prefix < 0) break;
            devices.Add(line[(prefix + 4)..]);
        }
        return devices;
    }

    internal static async Task RecordWindowAsync(string path, int width, int height, int fps,
        Func<Stream, CancellationToken, Task> write, IReadOnlyList<string>? audioInput, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var pipe = new ExportPipe(PipeDirection.Out);
        List<string> args = ["-v", "error", "-xerror", "-nostdin", "-n"];
        if (audioInput is not null)
        {
            // Open the microphone before the video clock starts. Do not fall back to a silent recording.
            args.AddRange(["-thread_queue_size", "256", "-probesize", "32", .. audioInput]);
        }
        args.AddRange(["-f", "rawvideo", "-pixel_format", "bgra",
            "-video_size", $"{width}x{height}", "-framerate", fps.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-i", pipe.Url, "-map", audioInput is null ? "0:v:0" : "1:v:0"]);
        if (audioInput is null)
            args.Add("-an");
        else
            args.AddRange(["-map", "0:a:0", "-af", "asetpts=N/SR/TB", "-c:a", "aac", "-b:a", "96k", "-shortest"]);
        args.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-tune", "zerolatency", "-crf", "18",
            "-pix_fmt", ((width | height) & 1) == 0 ? "yuv420p" : "yuv444p",
            "-vf", "scale=in_range=pc:out_range=tv:out_color_matrix=bt709,setsar=1", "-colorspace", "bt709",
            "-color_primaries", "bt709", "-color_trc", "iec61966-2-1", "-movflags", "+faststart", path]);
        using var process = Start("ffmpeg", args, background: true);
        using var registration = token.Register(() => Stop(process));
        var errors = ReadToEndOffPoolAsync(process.StandardError);
        try
        {
            using (var opening = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                if (audioInput is not null) opening.CancelAfter(TimeSpan.FromSeconds(15));
                try { await pipe.ConnectAsync(process, errors, encoder: true, opening.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw new IOException("Timed out opening the microphone for recording.");
                }
            }
            await write(pipe.Stream, token).ConfigureAwait(false);
            pipe.Dispose();
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            CheckExit(process, await errors.ConfigureAwait(false), token);
        }
        finally { await StopAsync(process).ConfigureAwait(false); }
    }
}
