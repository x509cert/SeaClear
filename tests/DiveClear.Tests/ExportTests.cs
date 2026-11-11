using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using DiveClear.App;
using DiveClear.Core;

namespace DiveClear.Tests;

internal static partial class Program
{
    private sealed class ExportGpuStub(Action<byte[], byte[]> process) : IExportGpuProcessor
    {
        internal int Calls { get; private set; }
        internal bool Disposed { get; private set; }
        public void ProcessInto(byte[] source, byte[] destination, CancellationToken token)
        {
            Calls++;
            process(source, destination);
        }
        public void Dispose() => Disposed = true;
    }

    private sealed class InlineExportStage(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    private sealed class InlineExportProgress(Action<VideoExportProgress> report) : IProgress<VideoExportProgress>
    {
        public void Report(VideoExportProgress value) => report(value);
    }

    private static void RunExportFrameTests()
    {
        Test("Export correction rejects a GPU mismatch or partial device failure and permanently falls back", () =>
        {
            byte[] source = new byte[33 * 4], destination = new byte[source.Length];
            new Random(702).NextBytes(source);
            var settings = new CorrectionSettings { ProtectHighlights = true, RedLuminosity = 0.03 };
            byte[] expected = ColorProcessor.Process(source, 33, 1, settings);
            foreach (bool failure in new[] { false, true })
            {
                var gpu = new ExportGpuStub((_, output) =>
                {
                    Array.Fill(output, (byte)17);
                    if (failure) throw new COMException("Simulated device removal.");
                });
                using var processor = new ExportFrameProcessor(33, 1, settings, true, (_, _, _) => gpu);
                for (int i = 0; i < 2; i++)
                {
                    processor.ProcessInto(source, destination, default);
                    Check(destination.SequenceEqual(expected), "GPU failure published partial or inaccurate pixels.");
                }
                Check(gpu.Calls == 1 && gpu.Disposed && processor.Backend.Contains("fallback"),
                    "A failed GPU was reused or leaked.");
            }
            using var unavailable = new ExportFrameProcessor(33, 1, settings, true, (_, _, _) => throw new NotSupportedException());
            unavailable.ProcessInto(source, destination, default);
            Check(destination.SequenceEqual(expected), "Unsupported hardware did not retain CPU fidelity.");
            int calls = 0;
            var laterFailure = new ExportGpuStub((input, output) =>
            {
                if (++calls == 2) throw new COMException("Device removed after successful verification.");
                ColorProcessor.ProcessInto(input, output, 33, 1, settings);
            });
            using var interrupted = new ExportFrameProcessor(33, 1, settings, true, (_, _, _) => laterFailure);
            for (int i = 0; i < 3; i++)
            {
                interrupted.ProcessInto(source, destination, default);
                Check(destination.SequenceEqual(expected), "A later GPU failure changed a frame.");
            }
            Check(laterFailure.Calls == 2 && laterFailure.Disposed, "A removed device was reused.");
        });
        Test("Export correction validates buffers, cancellation, disposal, and accepted GPU reuse", () =>
        {
            byte[] source = [31, 127, 243, 19], destination = new byte[4];
            var settings = new CorrectionSettings();
            var gpu = new ExportGpuStub((input, output) => ColorProcessor.ProcessInto(input, output, 1, 1, settings));
            using var processor = new ExportFrameProcessor(1, 1, settings, true, (_, _, _) => gpu);
            Throws<ArgumentException>(() => processor.ProcessInto(source, source, default));
            Throws<ArgumentException>(() => processor.ProcessInto(source, new byte[3], default));
            Throws<ArgumentException>(() => processor.ProcessInto(new byte[8], destination, default));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Throws<OperationCanceledException>(() => processor.ProcessInto(source, destination, cancellation.Token));
            Check(gpu.Calls == 0, "Invalid or canceled work reached the GPU.");
            processor.ProcessInto(source, destination, default);
            processor.ProcessInto(source, destination, default);
            Check(gpu.Calls == 2 && !gpu.Disposed && processor.Backend.Contains("CPU-verified")
                && destination.SequenceEqual(ColorProcessor.Process(source, 1, 1, settings)) && source[3] == destination[3],
                "Verified GPU output was not retained exactly.");
            processor.Dispose();
            Check(gpu.Disposed, "GPU resources were not released.");
            Throws<ObjectDisposedException>(() => processor.ProcessInto(source, destination, default));
            using var during = new CancellationTokenSource();
            var canceledGpu = new ExportGpuStub((_, _) => during.Cancel());
            using var canceling = new ExportFrameProcessor(1, 1, settings, true, (_, _, _) => canceledGpu);
            Throws<OperationCanceledException>(() => canceling.ProcessInto(source, destination, during.Token));
            Check(canceledGpu.Calls == 1 && !canceledGpu.Disposed, "Cancellation was incorrectly treated as device failure.");
        });
        try
        {
            using var capability = new DirectXColorProcessor(1, 1, new());
        }
        catch (Exception ex) when (ex is NotSupportedException or COMException or DllNotFoundException or EntryPointNotFoundException)
        {
            Console.WriteLine($"SKIP DirectX device tests: {ex.Message}");
            return;
        }
        if (Environment.GetCommandLineArgs().Contains("--export-exhaustive-gpu"))
            Test("Production FP64 shader preserves all 16777216 RGB colors at neutral, default, and extreme settings", () =>
            {
                const int width = 4096, height = 4096;
                byte[] source = new byte[width * height * 4], actual = new byte[source.Length];
                for (int i = 0; i < width * height; i++)
                {
                    source[i * 4] = (byte)i;
                    source[i * 4 + 1] = (byte)(i >> 8);
                    source[i * 4 + 2] = (byte)(i >> 16);
                    source[i * 4 + 3] = (byte)(i >> 4);
                }
                foreach (var settings in new[]
                {
                    CorrectionSettings.Neutral, new CorrectionSettings(),
                    new CorrectionSettings { DepthMeters = 60, Water = WaterType.Green, Exposure = 3, Contrast = 1,
                        Saturation = -1, Dehaze = 0.5, RedGain = 2, GreenGain = 0, BlueGain = 0.1,
                        RedLuminosity = -0.5, GreenLuminosity = 0.5, BlueLuminosity = -1, ProtectHighlights = true }
                })
                {
                    using var gpu = new DirectXColorProcessor(width, height, settings);
                    gpu.ProcessInto(source, actual, default);
                    Check(actual.SequenceEqual(ColorProcessor.Process(source, width, height, settings)), "Exhaustive RGB comparison failed.");
                }
            });
        Test("Production FP64 shader matches CPU across RGB colors, alpha, tail lengths, and grading settings", () =>
        {
            var random = new Random(2973);
            foreach (int count in new[] { 1, 511, 512, 513, 65537 })
            {
                byte[] source = new byte[count * 4], actual = new byte[source.Length];
                random.NextBytes(source);
                byte[] saved = (byte[])source.Clone();
                for (int i = 0; i < 12; i++)
                {
                    var settings = new CorrectionSettings
                    {
                        DepthMeters = random.NextDouble() * 60,
                        DistanceMeters = random.NextDouble() * 15,
                        Water = (WaterType)(i % 2),
                        Strength = random.NextDouble(),
                        ArtificialLight = random.NextDouble(),
                        Warmth = random.NextDouble() * 2 - 1,
                        Tint = random.NextDouble() * 2 - 1,
                        Exposure = random.NextDouble() * 6 - 3,
                        Contrast = random.NextDouble() * 2 - 1,
                        Saturation = random.NextDouble() * 2 - 1,
                        Dehaze = random.NextDouble() / 2,
                        RedGain = random.NextDouble() * 2,
                        GreenGain = random.NextDouble() * 2,
                        BlueGain = random.NextDouble() * 2,
                        RedLuminosity = random.NextDouble() * 2 - 1,
                        GreenLuminosity = random.NextDouble() * 2 - 1,
                        BlueLuminosity = random.NextDouble() * 2 - 1,
                        ProtectHighlights = i % 2 == 0
                    };
                    using var gpu = new DirectXColorProcessor(count, 1, settings);
                    gpu.ProcessInto(source, actual, default);
                    Check(actual.SequenceEqual(ColorProcessor.Process(source, count, 1, settings)), $"FP64 mismatch at {count} pixels, setting {i}.");
                }
                Check(source.SequenceEqual(saved), "GPU correction modified the source.");
            }
            byte[] black = new byte[255 * 4], boundary = new byte[black.Length];
            for (int i = 3; i < black.Length; i += 4) black[i] = (byte)(i / 4);
            int[] indices = Environment.GetCommandLineArgs().Contains("--export-exhaustive-gpu")
                ? Enumerable.Range(0, 255).ToArray() : [0, 9, 10, 127, 229, 249, 254];
            foreach (int index in indices)
            {
                double threshold = SrgbEncoding.RoundingThresholds[index];
                foreach (double value in new[] { Math.BitDecrement(threshold), threshold, Math.BitIncrement(threshold) })
                {
                    var settings = CorrectionSettings.Neutral with { RedLuminosity = value, GreenLuminosity = value, BlueLuminosity = value };
                    using var gpu = new DirectXColorProcessor(255, 1, settings);
                    gpu.ProcessInto(black, boundary, default);
                    Check(boundary.SequenceEqual(ColorProcessor.Process(black, 255, 1, settings)), "GPU sRGB rounding boundary changed a byte.");
                }
            }
        });
        if (Environment.GetCommandLineArgs().Contains("--export-large-gpu"))
            Test("Production FP64 shader dispatches beyond the 65535-group X limit without losing pixels", () =>
            {
                const int width = 65535, height = 513;
                byte[] source = new byte[width * height * 4], actual = new byte[source.Length];
                new Random(704).NextBytes(source);
                var settings = new CorrectionSettings { ProtectHighlights = true };
                using var gpu = new DirectXColorProcessor(width, height, settings);
                gpu.ProcessInto(source, actual, default);
                Check(actual.SequenceEqual(ColorProcessor.Process(source, width, height, settings)), "The second dispatch row or tail was incorrect.");
            });
    }

    private static async Task RunLosslessExportTests()
    {
        await TestAsync("Lossless exports preserve RGB and supported PCM samples and reject unrepresentable int64 audio", async () =>
        {
            foreach (string codec in new[] { "pcm_s16le", "pcm_s32le", "pcm_s64le", "pcm_f32le", "pcm_f64le" })
            {
                string source = Path.Combine(TemporaryDirectory, $"lossless-{codec}.mkv");
                List<string> audioInput = ["-f", "lavfi", "-i", "aevalsrc=0.123456789012345*sin(2*PI*440*t)|0.234567890123456*cos(2*PI*880*t):s=48000:d=1"];
                if (codec == "pcm_s64le")
                {
                    string raw = Path.Combine(TemporaryDirectory, "int64-audio.wav");
                    byte[] samples = new byte[48000 * 2 * sizeof(long)];
                    new Random(902).NextBytes(samples);
                    // FFmpeg has an s64 PCM codec but no raw s64le demuxer.
                    using (var wave = new BinaryWriter(File.Create(raw)))
                    {
                        wave.Write("RIFF"u8); wave.Write(samples.Length + 36); wave.Write("WAVEfmt "u8); wave.Write(16);
                        wave.Write((short)1); wave.Write((short)2); wave.Write(48000); wave.Write(48000 * 16);
                        wave.Write((short)16); wave.Write((short)64); wave.Write("data"u8); wave.Write(samples.Length);
                        wave.Write(samples);
                    }
                    audioInput = ["-i", raw];
                }
                await RunVideoToolAsync("ffmpeg",
                [
                    "-v", "error", "-f", "lavfi", "-i", "testsrc=size=512x320:rate=10:duration=1",
                    .. audioInput,
                    "-c:v", "libx264rgb", "-crf", "0", "-c:a", codec, "-shortest", source
                ]);
                var info = (await VideoService.ProbeAsync(source)) with { TrimStartSeconds = 0.2, TrimEndSeconds = 0.8 };
                if (codec == "pcm_s64le")
                {
                    string rejected = Path.Combine(TemporaryDirectory, "unsupported-int64.mp4");
                    byte[] existing = [1, 2, 3], original = await File.ReadAllBytesAsync(source);
                    await File.WriteAllBytesAsync(rejected, existing);
                    await ThrowsAsync<NotSupportedException>(() => VideoService.ExportAsync(info, rejected, new()));
                    byte[] afterOutput = await File.ReadAllBytesAsync(rejected), afterSource = await File.ReadAllBytesAsync(source);
                    Check(afterOutput.SequenceEqual(existing) && afterSource.SequenceEqual(original)
                        && Directory.GetFiles(TemporaryDirectory, "unsupported-int64.mp4.*.mp4").Length == 0,
                        "Unsupported 64-bit integer audio was narrowed, published, or left partial output.");
                    continue;
                }
                foreach (bool hardware in new[] { false, true })
                {
                    string output = Path.Combine(TemporaryDirectory, $"lossless-{codec}-{hardware}.mp4");
                    List<string> stages = [];
                    List<VideoExportProgress> phases = [];
                    List<double> overall = [];
                    var settings = new CorrectionSettings { RedGain = 0.5, GreenLuminosity = 0.013, ProtectHighlights = true };
                    await VideoService.ExportAsync(info, output, settings, new InlineProgress(overall.Add), rotationDegrees: 90,
                        options: new(false, hardware), stage: new InlineExportStage(stages.Add),
                        statusProgress: new InlineExportProgress(value =>
                        {
                            phases.Add(value);
                            if (value.Phase != VideoExportPhase.Rendering)
                                Check(overall.Count > 0 && overall[^1] < 1 && !File.Exists(output),
                                    "Finishing progress reported a saved export before verification.");
                        }));
                    int finalizing = phases.FindLastIndex(value => value.Phase == VideoExportPhase.Finalizing);
                    int verifying = phases.FindLastIndex(value => value.Phase == VideoExportPhase.Verifying);
                    Check(phases[0] == new VideoExportProgress(VideoExportPhase.Rendering, 0)
                        && finalizing > phases.FindLastIndex(value => value.Phase == VideoExportPhase.Rendering)
                        && verifying > finalizing && phases[^1].Phase == VideoExportPhase.Verifying
                        && phases.All(value => value.Phase == VideoExportPhase.Rendering
                            ? value.Fraction is >= 0 and <= 1 : value.Fraction is null)
                        && overall[^1] == 1, "Export phases, frame percentages, or completion ordering were incorrect.");
                    string backend = phases[verifying].Backend ?? "";
                    Check(backend.StartsWith("Correction: SW (CPU); encoding: ", StringComparison.Ordinal)
                        && (backend.Contains("HW (NVIDIA NVENC)") || backend.Contains("SW (software libx264rgb)"))
                        && (hardware || backend.Contains("SW (software libx264rgb)"))
                        && phases[finalizing].Backend == backend
                        && phases.Last(value => value.Phase == VideoExportPhase.Rendering).Backend == backend,
                        "Actual HW/SW backends were missing or changed across finishing phases.");
                    var exported = await VideoService.ProbeAsync(output);
                    byte[] expected = ReadPixels(PhotoService.Correct(await VideoService.ReadFrameAsync(info, 0.2, false), settings).ToBitmap(90));
                    Check((await VideoService.ReadFrameAsync(exported, 0, false)).Pixels.SequenceEqual(expected),
                        "Export altered corrected RGB pixels.");
                    string expectedAudio = await RunVideoToolAsync("ffmpeg",
                        ["-v", "error", "-ss", "0.2", "-i", source, "-t", "0.6", "-map", "0:a:0", "-c:a", codec, "-f", "hash", "-"]);
                    string actualAudio = await RunVideoToolAsync("ffmpeg",
                        ["-v", "error", "-i", output, "-map", "0:a:0", "-c:a", codec, "-f", "hash", "-"]);
                    Check(expectedAudio == actualAudio, "PCM export changed decoded sample values or trim boundaries.");
                    using var metadata = JsonDocument.Parse(await RunVideoToolAsync("ffprobe",
                        ["-v", "error", "-show_streams", "-of", "json", output]));
                    var audio = metadata.RootElement.GetProperty("streams").EnumerateArray().Single(s => s.GetProperty("codec_type").GetString() == "audio");
                    Check(audio.GetProperty("sample_rate").GetString() == "48000" && audio.GetProperty("channels").GetInt32() == 2,
                        "PCM export changed sample rate or channels.");
                    Check(stages.Last().Contains("decoded hashes verified")
                        && (hardware || stages.Last().Contains("software")), "Export did not finish with a verified backend.");
                    Console.WriteLine($"  {codec}, hardware={hardware}: {stages.Last()}");
                }
            }
        });
        await TestAsync("Lossless video verification rejects alpha loss without publishing or changing the source", async () =>
        {
            string source = Path.Combine(TemporaryDirectory, "alpha-video.mov");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "testsrc=size=64x48:rate=5:duration=0.4,format=argb,colorchannelmixer=aa=0.5",
                    "-c:v", "qtrle", source]);
            var info = await VideoService.ProbeAsync(source);
            Check((await VideoService.ReadFrameAsync(info, 0, false)).Pixels[3] < 255, "The alpha fixture was not transparent.");
            string output = Path.Combine(TemporaryDirectory, "alpha-rejected.mp4");
            byte[] existing = [1, 8, 3], original = await File.ReadAllBytesAsync(source);
            await File.WriteAllBytesAsync(output, existing);
            await ThrowsAsync<IOException>(() => VideoService.ExportAsync(info, output, new(), options: new(false, false)));
            byte[] afterOutput = await File.ReadAllBytesAsync(output), afterSource = await File.ReadAllBytesAsync(source);
            Check(afterOutput.SequenceEqual(existing) && afterSource.SequenceEqual(original)
                && Directory.GetFiles(TemporaryDirectory, "alpha-rejected.mp4.*.mp4").Length == 0,
                "Alpha loss was accepted or rejection changed a source/destination file.");
        });
        await TestAsync("Odd silent video retains every pixel and export options remain snapshotted in the editor", async () =>
        {
            string source = Path.Combine(TemporaryDirectory, "odd-lossless.mkv");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "testsrc=size=65x49:rate=5:duration=0.4", "-c:v", "libx264rgb", "-crf", "0", source]);
            using var editor = new EditorViewModel();
            Check(editor.UseDirectXExport && editor.UseHardwareEncoding, "Export acceleration did not default to enabled.");
            editor.UseDirectXExport = editor.UseHardwareEncoding = false;
            await editor.LoadAsync(source);
            editor.PausePlayback();
            await WaitForPreview(editor);
            string output = Path.Combine(TemporaryDirectory, "odd-lossless-export.mp4");
            Task exporting = editor.ExportAsync(output);
            editor.UseDirectXExport = editor.UseHardwareEncoding = true;
            Check(!editor.UseDirectXExport && !editor.UseHardwareEncoding, "Busy export options were changed.");
            await exporting;
            var info = await VideoService.ProbeAsync(output);
            Check(info.Width == 65 && info.Height == 49 && editor.Status.StartsWith("Saved", StringComparison.Ordinal)
                && editor.ExportDetails.Contains("software") && editor.ExportDetails.Contains("verified"),
                $"Odd dimensions or editor backend status changed: {editor.Status} / {editor.ExportDetails}");
            editor.Reset();
            Check(!editor.UseDirectXExport && !editor.UseHardwareEncoding, "Reset unexpectedly changed export preferences.");
        });
        await TestAsync("Canceling final verification preserves destination and source and removes temporary video", async () =>
        {
            string source = Path.Combine(TemporaryDirectory, "odd-lossless.mkv");
            var info = await VideoService.ProbeAsync(source);
            string output = Path.Combine(TemporaryDirectory, "verification-canceled.mp4");
            byte[] existing = [1, 7, 9], original = await File.ReadAllBytesAsync(source);
            await File.WriteAllBytesAsync(output, existing);
            using var cancellation = new CancellationTokenSource();
            var stage = new InlineExportStage(value => { if (value.StartsWith("Verifying", StringComparison.Ordinal)) cancellation.Cancel(); });
            await ThrowsAsync<OperationCanceledException>(() => VideoService.ExportAsync(info, output, new(), token: cancellation.Token,
                options: new(false, false), stage: stage));
            byte[] afterOutput = await File.ReadAllBytesAsync(output), afterSource = await File.ReadAllBytesAsync(source);
            Check(existing.SequenceEqual(afterOutput) && original.SequenceEqual(afterSource)
                && Directory.GetFiles(TemporaryDirectory, "verification-canceled.mp4.*.mp4").Length == 0,
                "Canceling verification published output, changed the source, or leaked temporary files.");
        });
        await TestAsync("Export and Save edited retain actual backends and elapsed time through all phases", async () =>
        {
            foreach (bool review in new[] { false, true })
            {
                string source = Path.Combine(TemporaryDirectory, $"phase-status-{review}.mkv");
                File.Copy(Path.Combine(TemporaryDirectory, "odd-lossless.mkv"), source);
                using var editor = new EditorViewModel { UseDirectXExport = false, UseHardwareEncoding = false };
                await editor.LoadAsync(source);
                editor.PausePlayback();
                await WaitForPreview(editor);
                List<string> statuses = [];
                List<string> elapsedUpdates = [];
                List<string> finishingBackends = [];
                editor.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(EditorViewModel.Status))
                    {
                        statuses.Add(editor.Status);
                        if (editor.Status.StartsWith("Finalizing", StringComparison.Ordinal)
                            || editor.Status.StartsWith("Verifying", StringComparison.Ordinal))
                            finishingBackends.Add(editor.ExportBackend);
                    }
                    if (args.PropertyName == nameof(EditorViewModel.ExportElapsed))
                        elapsedUpdates.Add(editor.ExportElapsed);
                };
                string output = Path.Combine(TemporaryDirectory, $"phase-status-{review}.mp4");
                var elapsed = Stopwatch.StartNew();
                if (review)
                    await editor.ReviewAsync(ReviewAction.KeepCorrected);
                else
                    await editor.ExportAsync(output);
                await Task.Yield();
                int rendering = statuses.FindLastIndex(value => value.StartsWith("Rendering", StringComparison.Ordinal));
                int finalizing = statuses.FindLastIndex(value => value.StartsWith("Finalizing", StringComparison.Ordinal));
                int verifying = statuses.FindLastIndex(value => value.StartsWith("Verifying", StringComparison.Ordinal));
                Check(rendering >= 0 && statuses[rendering].Contains('%') && finalizing > rendering && verifying > finalizing
                    && !statuses[finalizing].Contains('%') && !statuses[verifying].Contains('%')
                    && editor.Status.StartsWith("Saved", StringComparison.Ordinal) && !editor.IsBusy && !editor.IsExporting,
                    $"Finishing phases were missing, misleading, or overwrote completion (review={review}): {string.Join(" | ", statuses)}");
                Check(review ? File.Exists(Path.Combine(TemporaryDirectory, "original", Path.GetFileName(source)))
                    && File.Exists(Path.Combine(TemporaryDirectory, "color_corrected", $"phase-status-{review}.mp4"))
                    : File.Exists(source) && File.Exists(output), "Phase reporting changed export or review file handling.");
                Check(finishingBackends.Count >= 2 && finishingBackends.All(value =>
                        value == "Correction: SW (CPU); encoding: SW (software libx264rgb)")
                    && editor.ExportBackend == finishingBackends[^1],
                    "Editor lost actual software backend details during or after finishing.");
                Check(elapsedUpdates.Contains("Elapsed 00:00:00")
                    && TimeSpan.TryParse(editor.ExportElapsed["Elapsed ".Length..], out var displayed)
                    && Math.Abs(displayed.TotalSeconds - elapsed.Elapsed.TotalSeconds) < 2,
                    $"The elapsed timer did not cover the complete operation: {editor.ExportElapsed} / {elapsed.Elapsed}.");
                int updatesAtCompletion = elapsedUpdates.Count;
                await Task.Delay(1100);
                Check(elapsedUpdates.Count == updatesAtCompletion, "The elapsed timer kept updating after completion.");
            }
        });
        await TestAsync("Canceling finishing phases keeps the canceled status and preserves the original and destination", async () =>
        {
            foreach (string phase in new[] { "Finalizing", "Verifying" })
            {
                string source = Path.Combine(TemporaryDirectory, "odd-lossless.mkv");
                using var editor = new EditorViewModel { UseDirectXExport = false, UseHardwareEncoding = false };
                await editor.LoadAsync(source);
                editor.PausePlayback();
                await WaitForPreview(editor);
                string output = Path.Combine(TemporaryDirectory, $"cancel-phase-{phase}.mp4");
                byte[] existing = [9, 8, 1], original = await File.ReadAllBytesAsync(source);
                await File.WriteAllBytesAsync(output, existing);
                bool canceled = false;
                int elapsedUpdates = 0;
                editor.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(EditorViewModel.ExportElapsed))
                        elapsedUpdates++;
                    if (!canceled && args.PropertyName == nameof(EditorViewModel.Status)
                        && editor.Status.StartsWith(phase, StringComparison.Ordinal))
                    {
                        canceled = true;
                        editor.CancelExport();
                    }
                };
                await editor.ExportAsync(output);
                await Task.Yield();
                int updatesAtCancellation = elapsedUpdates;
                string canceledBackend = editor.ExportBackend, canceledElapsed = editor.ExportElapsed;
                await Task.Delay(1100);
                byte[] afterOutput = await File.ReadAllBytesAsync(output), afterSource = await File.ReadAllBytesAsync(source);
                Check(canceled && editor.Status.StartsWith("Video export canceled", StringComparison.Ordinal)
                    && !editor.IsBusy && !editor.IsExporting && existing.SequenceEqual(afterOutput) && original.SequenceEqual(afterSource)
                    && Directory.GetFiles(TemporaryDirectory, $"cancel-phase-{phase}.mp4.*.mp4").Length == 0,
                    $"Canceling {phase} changed files or allowed stale progress: {editor.Status}");
                Check(elapsedUpdates == updatesAtCancellation && canceledElapsed.StartsWith("Elapsed ", StringComparison.Ordinal)
                    && editor.ExportElapsed == canceledElapsed && editor.ExportBackend == canceledBackend,
                    "Canceled export timing or backend details were changed by late callbacks.");
            }
        });
    }

    private static async Task RunExportBenchmark()
    {
        string source = Path.Combine(TemporaryDirectory, "benchmark-4k.mkv");
        await RunVideoToolAsync("ffmpeg",
            ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=3840x2160:rate=30:duration=1", "-c:v", "libx264rgb", "-preset", "ultrafast", "-crf", "0", source]);
        var info = await VideoService.ProbeAsync(source);
        foreach (var options in new[] { new VideoExportOptions(false, false), new(true, false), new(false, true), new(true, true) })
        {
            List<double> timings = [];
            string backend = "";
            string output = Path.Combine(TemporaryDirectory, $"benchmark-{options.UseDirectX}-{options.UseHardwareEncoding}.mp4");
            for (int run = 0; run < 3; run++)
            {
                var watch = Stopwatch.StartNew();
                await Task.Run(() => VideoService.ExportAsync(info, output, new() { ProtectHighlights = true }, options: options,
                    stage: new InlineExportStage(value => backend = value)));
                timings.Add(watch.Elapsed.TotalSeconds);
            }
            Console.WriteLine($"4K/30-frame verified complete export; GPU={options.UseDirectX}, NVENC={options.UseHardwareEncoding}: " +
                $"median {timings.Order().ElementAt(1):F3}s; runs [{string.Join(", ", timings.Select(t => t.ToString("F3")))}]; " +
                $"{new FileInfo(output).Length:N0} bytes; {backend}");
        }
    }
}
