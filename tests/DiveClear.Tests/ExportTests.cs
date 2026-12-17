using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using DiveClear.App;
using DiveClear.Core;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task<(string Hash, long Bytes)> HashDecodedVideoAsync(string path, int rotationDegrees, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string raw = Path.Combine(TemporaryDirectory, Guid.NewGuid().ToString("N") + ".bgra");
        string inverse = rotationDegrees switch
        {
            90 => "transpose=cclock",
            180 => "hflip,vflip",
            270 => "transpose=clock",
            _ => "null"
        };
        try
        {
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-noautorotate", "-i", path, "-map", "0:v:0", "-an",
                    "-vf", inverse, "-pix_fmt", "bgra", "-fps_mode", "passthrough", "-f", "rawvideo", raw]);
            using var stream = File.OpenRead(raw);
            byte[] hash = await System.Security.Cryptography.SHA256.HashDataAsync(stream, token);
            return (Convert.ToHexString(hash), stream.Length);
        }
        finally { if (File.Exists(raw)) File.Delete(raw); }
    }


    private sealed class ExportGpuStub(Action<byte[], byte[], CorrectionSettings> process) : IExportGpuProcessor
    {
        internal ExportGpuStub(Action<byte[], byte[]> processPixels) : this((source, destination, _) => processPixels(source, destination)) { }
        internal int Calls { get; private set; }
        internal bool Disposed { get; private set; }
        public void ProcessInto(byte[] source, byte[] destination, CorrectionSettings settings, CancellationToken token)
        {
            Calls++;
            process(source, destination, settings);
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
        Test("Hardware encoder choices keep archival and odd-sized exports exact and skip encoders that never worked", () =>
        {
            VideoService.ResetHardwareEncoders();
            try
            {
                var all = new[] { VideoService.VideoEncoder.Nvenc, VideoService.VideoEncoder.QuickSync, VideoService.VideoEncoder.Amf,
                    VideoService.VideoEncoder.MediaFoundation };
                Check(VideoService.HardwareEncoderCandidates(VideoExportFormat.H264, false).SequenceEqual(all)
                    && VideoService.HardwareEncoderCandidates(VideoExportFormat.Hevc, false).SequenceEqual(all)
                    && VideoService.HardwareEncoderCandidates(VideoExportFormat.Hevc, true).SequenceEqual([VideoService.VideoEncoder.Nvenc])
                    && VideoService.HardwareEncoderCandidates(VideoExportFormat.Lossless, false).SequenceEqual([VideoService.VideoEncoder.Nvenc]),
                    "Lossless or 4:4:4 exports were offered an encoder that cannot keep them exact, or an encoder was missing.");
                VideoService.RecordHardwareEncoder(VideoService.VideoEncoder.Nvenc, VideoExportFormat.H264, worked: false);
                VideoService.RecordHardwareEncoder(VideoService.VideoEncoder.QuickSync, VideoExportFormat.H264, worked: true);
                VideoService.RecordHardwareEncoder(VideoService.VideoEncoder.QuickSync, VideoExportFormat.H264, worked: false);
                Check(VideoService.HardwareEncoderCandidates(VideoExportFormat.H264, false).SequenceEqual(all.Skip(1))
                    && VideoService.HardwareEncoderCandidates(VideoExportFormat.Hevc, false).SequenceEqual(all),
                    "A failed start was retried, a working encoder was dropped after one failure, or another format was affected.");
                foreach (var format in new[] { VideoExportFormat.H264, VideoExportFormat.Hevc })
                    foreach (var encoder in all.Append(VideoService.VideoEncoder.Software))
                    {
                        string[] arguments = VideoService.EncoderArguments(format, encoder, false);
                        string codec = arguments[Array.IndexOf(arguments, "-c:v") + 1];
                        Check((codec.Contains(format == VideoExportFormat.Hevc ? "hevc" : "264") || codec == "libx265")
                            && arguments.Contains("-pix_fmt") && VideoService.EncoderLabel(encoder, format).Length > 0,
                            $"{encoder} arguments do not encode {format}.");
                    }
                Check(VideoService.EncoderLabel(VideoService.VideoEncoder.Nvenc, VideoExportFormat.Lossless) == "NVIDIA NVENC"
                    && VideoService.EncoderLabel(VideoService.VideoEncoder.Software, VideoExportFormat.Lossless) == "software libx264rgb"
                    && VideoService.EncoderArguments(VideoExportFormat.Lossless, VideoService.VideoEncoder.Software, false).Contains("libx264rgb"),
                    "Archival encoder labels or arguments changed.");
            }
            finally { VideoService.ResetHardwareEncoders(); }
        });
        Test("Export remaining-time estimates require five seconds of usable phase progress and clear when stopped", () =>
        {
            string Format(double elapsed, double phaseSeconds, VideoExportPhase? phase, double fraction, bool running = true)
                => EditorViewModel.FormatExportElapsed(TimeSpan.FromSeconds(elapsed), TimeSpan.FromSeconds(phaseSeconds), phase, fraction, running);
            Check(Format(4.999, 4.999, VideoExportPhase.Rendering, 0.25) == "Elapsed 00:00:04"
                && Format(30, 4, VideoExportPhase.Rendering, 0.25) == "Elapsed 00:00:30",
                "The estimate appeared before five seconds of encoding, or reused a previous stage's timing.");
            Check(Format(5, 5, VideoExportPhase.Rendering, 0.25) == "Elapsed 00:00:05 | Encoding remaining ~00:00:15"
                && Format(120, 10, VideoExportPhase.CheckingMetadata, 0.5) == "Elapsed 00:02:00",
                "Remaining time did not use measured progress within the current stage.");
            foreach (double fraction in new[] { 0, 1, -0.5, double.NaN, double.PositiveInfinity, double.Epsilon })
                Check(Format(10, 10, VideoExportPhase.Rendering, fraction) == "Elapsed 00:00:10",
                    "Unusable or completed progress produced a misleading or overflowing estimate.");
            Check(Format(10, 10, VideoExportPhase.Finalizing, 0.5) == "Elapsed 00:00:10"
                && Format(10, 10, null, 0.5) == "Elapsed 00:00:10"
                && Format(10, 10, VideoExportPhase.Rendering, 0.5, false) == "Elapsed 00:00:10"
                && Format(25 * 3600, 10, VideoExportPhase.Rendering, 0.5, false) == "Elapsed 25:00:00",
                "Unknown, finalizing, completed, or long-running exports displayed incorrect timing.");
        });
        Test("A fullscreen preview cap scales larger videos to the display and leaves other sizes alone", () =>
        {
            var video = new VideoInfo("clip.mp4", 3840, 2160, 10, 30) { FullResolutionPreview = true };
            Check(video.PreviewSize == (3840, 2160) && video.PlaybackSize == (3840, 2160),
                "An uncapped fullscreen preview was not decoded at source size.");
            var capped = video with { PreviewEdgeLimit = 1920 };
            Check(capped.PreviewSize == (1920, 1080) && capped.PlaybackSize == (1920, 1080),
                "A capped fullscreen preview did not fit the display's long edge.");
            var portrait = video with { Width = 2160, Height = 3840, PreviewEdgeLimit = 2560 };
            Check(portrait.PreviewSize == (1440, 2560) && portrait.PlaybackSize == (1440, 2560),
                "A capped portrait preview lost its aspect ratio.");
            var small = video with { Width = 1280, Height = 720, PreviewEdgeLimit = 1920 };
            Check(small.PreviewSize == (1280, 720) && small.PlaybackSize == (1280, 720), "A cap enlarged a smaller video.");
            var editor = video with { FullResolutionPreview = false, PreviewEdgeLimit = 100 };
            Check(editor.PreviewSize == (1600, 900) && editor.PlaybackSize == (640, 360), "The cap changed the editor's own preview sizes.");
        });
        Test("Export correction rejects a GPU mismatch or partial device failure and permanently falls back", () =>
        {
            byte[] source = new byte[33 * 4], destination = new byte[source.Length];
            new Random(702).NextBytes(source);
            var settings = new CorrectionSettings { ProtectHighlights = true, RedLuminosity = 0.03, RedReconstruction = 0.8 };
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
                Check(gpu.Calls == 1 && gpu.Disposed && processor.Backend.Contains("fallback")
                    && (failure ? processor.VerificationIssue is null : processor.VerificationIssue?.Contains("GPU pixels") == true),
                    "A failed GPU was reused, leaked, or its verification mismatch was not distinguished from device failure.");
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
        Test("Embedded photo previews are used only when they show the whole photo at tile size", () =>
        {
            Check(PhotoService.IsUsableThumbnail(4000, 3000, 160, 120, 160) && PhotoService.IsUsableThumbnail(3000, 4000, 120, 160, 160)
                && PhotoService.IsUsableThumbnail(4000, 3000, 320, 240, 160),
                "A camera preview with the photo's aspect ratio was rejected.");
            Check(!PhotoService.IsUsableThumbnail(6000, 4000, 160, 120, 160) && !PhotoService.IsUsableThumbnail(3840, 2160, 160, 120, 160),
                "A preview padded with black bars to another aspect ratio was accepted.");
            Check(!PhotoService.IsUsableThumbnail(4000, 3000, 96, 72, 160) && !PhotoService.IsUsableThumbnail(4000, 3000, 0, 0, 160)
                && !PhotoService.IsUsableThumbnail(0, 0, 160, 120, 160),
                "A preview too small for the tile, or without dimensions, was accepted.");
        });
        Test("Video thumbnails read FFmpeg's bottom-up 32-bit bitmaps as top-down BGRA and reject other data", () =>
        {
            static byte[] Bitmap(int width, int height, bool bottomUp, int bits = 32)
            {
                byte[] file = new byte[54 + width * height * 4];
                file[0] = (byte)'B';
                file[1] = (byte)'M';
                BitConverter.TryWriteBytes(file.AsSpan(10), 54);
                BitConverter.TryWriteBytes(file.AsSpan(14), 40);
                BitConverter.TryWriteBytes(file.AsSpan(18), width);
                BitConverter.TryWriteBytes(file.AsSpan(22), bottomUp ? height : -height);
                BitConverter.TryWriteBytes(file.AsSpan(26), (ushort)1);
                BitConverter.TryWriteBytes(file.AsSpan(28), (ushort)bits);
                // Each stored row is filled with its index in the file.
                for (int row = 0; row < height; row++)
                    file.AsSpan(54 + row * width * 4, width * 4).Fill((byte)(row + 1));
                return file;
            }
            PhotoFrame? Read(byte[] file, int maximumEdge = 160)
                => VideoService.ReadBitmapAsync(new MemoryStream(file), maximumEdge, default).GetAwaiter().GetResult();
            var flipped = Read(Bitmap(3, 4, bottomUp: true))!;
            Check(flipped.Width == 3 && flipped.Height == 4 && flipped.Pixels.Length == 48
                && Enumerable.Range(0, 4).All(row => flipped.Pixels.AsSpan(row * 12, 12).IndexOfAnyExcept((byte)(4 - row)) < 0),
                "A bottom-up bitmap was not flipped to top-down rows.");
            var kept = Read(Bitmap(3, 4, bottomUp: false))!;
            Check(Enumerable.Range(0, 4).All(row => kept.Pixels.AsSpan(row * 12, 12).IndexOfAnyExcept((byte)(row + 1)) < 0),
                "A top-down bitmap was reordered.");
            Check(Read([]) is null && Read(Bitmap(3, 4, true)[..60]) is null, "A truncated bitmap was not reported as missing.");
            Throws<InvalidDataException>(() => Read(Bitmap(3, 4, true, bits: 24)));
            Throws<InvalidDataException>(() => Read(Bitmap(200, 4, true)));
            Throws<InvalidDataException>(() => Read(new byte[54]));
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
        Test("Keyframed GPU correction uses each frame's settings, copies neutral frames, and verifies newly reached paths", () =>
        {
            const int width = 33;
            byte[] source = new byte[width * 4], destination = new byte[source.Length];
            new Random(705).NextBytes(source);
            var plain = new CorrectionSettings();
            var brighter = plain with { Exposure = 0.4 };
            var reconstructed = plain with { RedReconstruction = 0.8 };
            var highlights = plain with { ProtectHighlights = true };
            var neutral = CorrectionSettings.Neutral;
            CorrectionSettings? initial = null;
            List<CorrectionSettings> received = [];
            var gpu = new ExportGpuStub((input, output, frameSettings) =>
            {
                received.Add(frameSettings);
                ColorProcessor.ProcessInto(input, output, width, 1, frameSettings);
            });
            using var processor = new ExportFrameProcessor(width, 1, neutral, true, (_, _, settings) =>
            {
                initial = settings;
                return gpu;
            });
            CorrectionSettings[] frames = [neutral, brighter, plain, neutral, reconstructed, highlights, brighter];
            foreach (var frameSettings in frames)
            {
                processor.ProcessInto(source, destination, frameSettings, default);
                Check(destination.SequenceEqual(ColorProcessor.Process(source, width, 1, frameSettings))
                    && processor.Backend == (initial is null ? "SW (CPU)" : "HW (DirectX FP64; CPU-verified)"),
                    "A keyframed frame was not corrected with its own settings or reported the wrong backend.");
            }
            Check(initial == brighter && received.SequenceEqual(frames.Where(settings => settings != neutral)) && !gpu.Disposed,
                "The GPU started before the first graded frame, received stale settings, or processed a neutral frame.");
            // The faulty path is reached only after another path was verified, as when a keyframe adds red reconstruction.
            var faulty = new ExportGpuStub((input, output, frameSettings) =>
            {
                ColorProcessor.ProcessInto(input, output, width, 1, frameSettings);
                if (frameSettings.RedReconstruction > 0)
                    output[0] ^= 1;
            });
            using var checking = new ExportFrameProcessor(width, 1, plain, true, (_, _, _) => faulty);
            foreach (var frameSettings in new[] { plain, brighter, reconstructed, plain })
            {
                checking.ProcessInto(source, destination, frameSettings, default);
                Check(destination.SequenceEqual(ColorProcessor.Process(source, width, 1, frameSettings)),
                    "A shader path first reached by a keyframe published unverified pixels.");
            }
            Check(faulty.Calls == 3 && faulty.Disposed && checking.Backend == "SW (CPU; DirectX fallback)"
                && checking.VerificationIssue?.Contains("GPU pixels") == true,
                "A mismatch in a newly reached shader path did not fall back permanently with a verification issue.");
        });
        Test("Export correction keeps channel-table frames on the CPU and starts the GPU only for frames that need it", () =>
        {
            const int width = 33;
            byte[] source = new byte[width * 4], destination = new byte[source.Length];
            new Random(707).NextBytes(source);
            var tables = CorrectionSettings.Neutral with { RedGain = 1.7, GreenGain = 1.1, BlueLuminosity = 0.02, ProtectHighlights = true };
            var mixed = tables with { Saturation = 0.2 };
            int started = 0;
            var gpu = new ExportGpuStub((input, output, frameSettings) => ColorProcessor.ProcessInto(input, output, width, 1, frameSettings));
            using var processor = new ExportFrameProcessor(width, 1, tables, true, (_, _, _) =>
            {
                started++;
                return gpu;
            });
            foreach (var frameSettings in new[] { tables, tables with { Exposure = 0.5 }, mixed, tables })
            {
                processor.ProcessInto(source, destination, frameSettings, default);
                Check(destination.SequenceEqual(ColorProcessor.Process(source, width, 1, frameSettings))
                    && started == (gpu.Calls > 0 ? 1 : 0),
                    "A channel-table frame started the GPU, or a frame was corrected with other settings.");
            }
            Check(gpu.Calls == 1 && !gpu.Disposed, "Channel-table frames reached the GPU, or a mixed frame did not.");
        });
        Test("Lossy export transparency detection matches a scalar alpha scan at every length and pixel position", () =>
        {
            static bool ScalarHasTransparency(ReadOnlySpan<byte> pixels)
            {
                for (int alpha = 3; alpha < pixels.Length; alpha += 4)
                    if (pixels[alpha] != 255)
                        return true;
                return false;
            }
            var random = new Random(706);
            for (int count = 0; count <= 40; count++)
            {
                // Opaque black and white (0xFF000000, 0xFFFFFFFF) and translucent white (0xFEFFFFFF) bracket the packed-pixel range test.
                byte[] opaque = new byte[count * 4];
                for (int pixel = 0; pixel < count; pixel++)
                {
                    opaque.AsSpan(pixel * 4, 3).Fill(pixel % 2 == 0 ? (byte)0 : (byte)255);
                    opaque[pixel * 4 + 3] = 255;
                }
                Check(!VideoService.HasTransparency(opaque) && !VideoService.HasTransparency([.. opaque, 0, 0, 0]),
                    $"Opaque pixels or an incomplete trailing pixel were reported as transparent at {count} pixels.");
                for (int pixel = 0; pixel < count; pixel++)
                    foreach (var (color, alpha) in new (byte, byte)[] { (255, 254), (0, 0), (128, 127) })
                    {
                        byte[] pixels = (byte[])opaque.Clone();
                        pixels.AsSpan(pixel * 4, 3).Fill(color);
                        pixels[pixel * 4 + 3] = alpha;
                        Check(VideoService.HasTransparency(pixels), $"Alpha {alpha} at pixel {pixel} of {count} was missed.");
                    }
                for (int trial = 0; trial < 20; trial++)
                {
                    byte[] pixels = new byte[count * 4];
                    random.NextBytes(pixels);
                    for (int alpha = 3; alpha < pixels.Length; alpha += 4)
                        if (random.Next(4 * Math.Max(1, count)) != 0)
                            pixels[alpha] = 255;
                    Check(VideoService.HasTransparency(pixels) == ScalarHasTransparency(pixels),
                        $"Random pixels disagreed with the scalar alpha scan at {count} pixels.");
                }
            }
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
                        RedReconstruction = random.NextDouble(),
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
                        ProtectHighlights = i % 2 == 0,
                        KeepWaterBlue = i % 3 != 0,
                        Amount = i % 4 == 1 ? random.NextDouble() : 1
                    };
                    using var gpu = new DirectXColorProcessor(count, 1, settings);
                    gpu.ProcessInto(source, actual, default);
                    Check(actual.SequenceEqual(ColorProcessor.Process(source, count, 1, settings)), $"FP64 mismatch at {count} pixels, setting {i}.");
                }
                Check(source.SequenceEqual(saved), "GPU correction modified the source.");
            }
            // Channels corrected to exactly 0 blend to fractions of the source that land on sRGB rounding thresholds in the linear segment.
            byte[] levels = new byte[256 * 4], blended = new byte[levels.Length];
            for (int i = 0; i < 256; i++)
                (levels[i * 4], levels[i * 4 + 1], levels[i * 4 + 2], levels[i * 4 + 3]) = ((byte)i, (byte)i, (byte)i, 255);
            foreach (double amount in new[] { 0.1, 0.25, 0.5, 0.75, 0.9 })
                foreach (var crushed in new[]
                {
                    CorrectionSettings.Neutral with { RedGain = 0, GreenGain = 0, BlueGain = 0, Amount = amount },
                    new CorrectionSettings { Dehaze = 0.5, Contrast = 1, Exposure = -3, Amount = amount }
                })
                {
                    using var gpu = new DirectXColorProcessor(256, 1, crushed);
                    gpu.ProcessInto(levels, blended, default);
                    Check(blended.SequenceEqual(ColorProcessor.Process(levels, 256, 1, crushed)),
                        $"The GPU blended crushed channels differently at Correction amount {amount}: {crushed}.");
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
        Test("Production FP64 shader matches CPU when keyframed settings change between frames on one device", () =>
        {
            const int count = 513;
            byte[] source = new byte[count * 4], actual = new byte[source.Length];
            new Random(2974).NextBytes(source);
            var first = new CorrectionSettings { RedReconstruction = 0.6, ProtectHighlights = true };
            CorrectionSettings[] frames =
            [
                first, new CorrectionSettings(), first with { Exposure = -1.5, Warmth = 0.4 },
                CorrectionSettings.Neutral with { Contrast = 0.5, Water = WaterType.Green }, first with { KeepWaterBlue = true, Amount = 0.4 },
                first with { LiftShadows = 0.75, Exposure = -1.5, Amount = 0.6 }, first with { LiftShadows = 1 },
                first, new CorrectionSettings { Dehaze = 0.3, Amount = 0.75 }
            ];
            using var gpu = new DirectXColorProcessor(count, 1, first);
            foreach (var settings in frames)
            {
                gpu.ProcessInto(source, actual, settings, default);
                byte[] expected = ColorProcessor.Process(source, count, 1, settings);
                int mismatch = actual.AsSpan().CommonPrefixLength(expected);
                Check(mismatch == expected.Length,
                    $"A per-frame settings change was not uploaded exactly to the GPU: byte {mismatch} was "
                    + $"{(mismatch < expected.Length ? actual[mismatch] : 0)}, not {(mismatch < expected.Length ? expected[mismatch] : 0)}, for {settings}.");
            }
            gpu.ProcessInto(source, actual, default);
            Check(actual.SequenceEqual(ColorProcessor.Process(source, count, 1, first)),
                "The settings-free overload did not use the device's construction settings.");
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

    private static async Task RunCompressedExportTests()
    {
        string source = Path.Combine(TemporaryDirectory, "compressed-source.mkv");
        var correction = CorrectionSettings.Neutral with { Warmth = 0.12, RedGain = 1.1 };
        await RunVideoToolAsync("ffmpeg",
        [
            "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30000/1001:duration=1.1,noise=alls=8:allf=t+u",
            "-f", "lavfi", "-i", "sine=frequency=880:sample_rate=48000:duration=1.1",
            "-c:v", "libx264rgb", "-crf", "0", "-c:a", "pcm_s16le", source
        ]);
        var original = await File.ReadAllBytesAsync(source);
        var info = await VideoService.ProbeAsync(source);
        var clip = info with { TrimStartSeconds = 2 / info.FrameRate, TrimEndSeconds = 24 / info.FrameRate };
        await TestAsync("Default H.264 and optional HEVC are smaller than archival, retain timing, rotation, correction and AAC audio", async () =>
        {
            string archive = Path.Combine(TemporaryDirectory, "compressed-archive.mp4");
            await VideoService.ExportAsync(clip, archive, correction, rotationDegrees: 90,
                options: new(false, false, VideoExportFormat.Lossless));
            var expected = ReadPixels(PhotoService.Correct(await VideoService.ReadFrameAsync(info, clip.TrimStartSeconds, false), correction).ToBitmap(90));
            foreach (var format in new[] { VideoExportFormat.H264, VideoExportFormat.Hevc })
                foreach (bool hardware in new[] { false, true })
                {
                    string output = Path.Combine(TemporaryDirectory, $"compressed-{format}-{hardware}.mp4");
                    List<string> stages = [];
                    List<VideoExportProgress> phases = [];
                    await VideoService.ExportAsync(clip, output, correction, rotationDegrees: 90,
                        options: new(false, hardware, format),
                        stage: new InlineExportStage(stages.Add), statusProgress: new InlineExportProgress(phases.Add));
                    var actual = await VideoService.ProbeAsync(output);
                    Check(actual.Width == 180 && actual.Height == 320 && actual.FrameCount == 22
                        && Math.Abs(actual.FrameRate - info.FrameRate) < 0.0001
                        && Math.Abs(actual.DurationSeconds - clip.EditedDurationSeconds) < 1 / info.FrameRate
                        && actual.Codec == (format == VideoExportFormat.Hevc ? "hevc" : "h264") && actual.PreviouslyEditedBySeaClear,
                        $"Compressed {format}/{hardware} changed dimensions, timing, codec or attribution.");
                    using var metadata = JsonDocument.Parse(await RunVideoToolAsync("ffprobe",
                        ["-v", "error", "-show_streams", "-of", "json", output]));
                    Check(metadata.RootElement.GetProperty("streams").EnumerateArray().Any(stream =>
                        stream.GetProperty("codec_type").GetString() == "audio" && stream.GetProperty("codec_name").GetString() == "aac"
                        && stream.GetProperty("channels").GetInt32() == 1 && stream.GetProperty("sample_rate").GetString() == "48000"),
                        "Compressed export did not retain the audio as AAC with the expected rate/channels.");
                    var frame = await VideoService.ReadFrameAsync(actual, 0, false);
                    double error = Enumerable.Range(0, expected.Length).Where(i => i % 4 != 3)
                        .Average(i => Math.Abs(frame.Pixels[i] - expected[i]));
                    double sizeRatio = (double)new FileInfo(output).Length / new FileInfo(archive).Length;
                    Check(error < 8 && sizeRatio < 0.7,
                        $"Compressed {format}/{hardware} lost quality or remained archival-sized (mean error {error:F2}, size ratio {sizeRatio:F3}).");
                    Check(stages.Last().Contains("metadata checks passed"), "Export metadata checks did not complete.");
                    Console.WriteLine($"  {format}/{hardware}: {sizeRatio:P1} of archival size; mean channel error {error:F2}/255.");
                }
            Check(File.ReadAllBytes(source).SequenceEqual(original), "Compressed export changed the source.");
        });
        await TestAsync("Compressed exports preserve odd dimensions and fractional rates with silent or short high-rate audio", async () =>
        {
            foreach (var format in new[] { VideoExportFormat.H264, VideoExportFormat.Hevc })
            {
                string odd = Path.Combine(TemporaryDirectory, $"compressed-odd-{format}.mkv");
                List<string> inputs = ["-v", "error", "-f", "lavfi", "-i", "testsrc=size=65x49:rate=60000/1001:duration=0.25"];
                if (format == VideoExportFormat.Hevc)
                    inputs.AddRange(["-f", "lavfi", "-i", "sine=sample_rate=96000:duration=0.05", "-c:a", "pcm_s32le"]);
                await RunVideoToolAsync("ffmpeg", [.. inputs, "-c:v", "libx264rgb", "-crf", "0", odd]);
                string output = Path.Combine(TemporaryDirectory, $"compressed-odd-{format}.mp4");
                await VideoService.ExportAsync(await VideoService.ProbeAsync(odd), output, CorrectionSettings.Neutral, rotationDegrees: 90,
                    options: new(false, false, format));
                var actual = await VideoService.ProbeAsync(output);
                Check(actual.Width == 49 && actual.Height == 65 && actual.FrameCount == 15
                    && Math.Abs(actual.FrameRate - 60000.0 / 1001) < 0.0001, "Odd/fractional video was resized or retimed.");
                using var metadata = JsonDocument.Parse(await RunVideoToolAsync("ffprobe", ["-v", "error", "-show_streams", "-of", "json", output]));
                var audio = metadata.RootElement.GetProperty("streams").EnumerateArray()
                    .Where(s => s.GetProperty("codec_type").GetString() == "audio").ToArray();
                Check(format == VideoExportFormat.H264 ? audio.Length == 0
                    : audio.Length == 1 && audio[0].GetProperty("sample_rate").GetString() == "48000",
                    "Silent export gained audio or high-rate audio was not converted to supported AAC.");
            }
        });
        await TestAsync("Lossy exports reject translucent video without replacing the destination or leaving a partial file", async () =>
        {
            string alpha = Path.Combine(TemporaryDirectory, "compressed-alpha.mov");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "testsrc=size=64x48:rate=5:duration=0.4,format=argb,colorchannelmixer=aa=0.5",
                    "-c:v", "qtrle", alpha]);
            var video = await VideoService.ProbeAsync(alpha);
            string output = Path.Combine(TemporaryDirectory, "compressed-alpha.mp4");
            byte[] sentinel = [5, 4, 3];
            await File.WriteAllBytesAsync(output, sentinel);
            foreach (var settings in new[] { CorrectionSettings.Neutral, new CorrectionSettings() })
                await ThrowsAsync<NotSupportedException>(() => VideoService.ExportAsync(video, output, settings, options: new(false, false)));
            Check(File.ReadAllBytes(output).SequenceEqual(sentinel)
                && Directory.GetFiles(TemporaryDirectory, "compressed-alpha.mp4.*.mp4").Length == 0,
                "A translucent video replaced the destination or left a partial lossy export.");
        });
        await TestAsync("The format selector defaults to H.264 and snapshots the selection for Export and Save edited", async () =>
        {
            foreach (bool review in new[] { false, true })
            {
                var window = new MainWindow();
                window.Show();
                try
                {
                    var editor = window.Editor;
                    Check(editor.ExportFormat == VideoExportFormat.H264 && window.FindName("VideoExportGroup") is null,
                        "The editor did not default to H.264 or still showed the removed VideoExportGroup.");
                    if (!review)
                        editor.ExportFormat = VideoExportFormat.Hevc;
                    var selected = editor.ExportFormat;
                    editor.UseDirectXExport = editor.UseHardwareEncoding = false;
                    string input = Path.Combine(TemporaryDirectory, $"compressed-ui-{review}.mkv");
                    File.Copy(source, input);
                    await editor.LoadAsync(input);
                    editor.PausePlayback();
                    await WaitForPreview(editor);
                    string output = Path.Combine(TemporaryDirectory, $"compressed-ui-{review}.mp4");
                    Task exporting = review ? editor.ReviewAsync(ReviewAction.KeepCorrected) : editor.ExportAsync(output);
                    editor.ExportFormat = VideoExportFormat.Lossless;
                    Check(editor.ExportFormat == selected, "An active export's format changed.");
                    await exporting;
                    if (review)
                        output = Path.ChangeExtension(input, ".180p.corrected.mp4");
                    Check(File.Exists(output) && (await VideoService.ProbeAsync(output)).Codec == (review ? "h264" : "hevc")
                        && editor.ExportDetails.Contains("metadata checks passed") && editor.Status.StartsWith("Saved"),
                        $"The format snapshot or metadata check status was lost: {editor.Status} / {editor.ExportDetails}");
                    Check(review ? !File.Exists(input) && File.ReadAllBytes(Path.ChangeExtension(input, ".180p.original.mkv")).SequenceEqual(original)
                        : File.ReadAllBytes(input).SequenceEqual(original), "Compressed review/export failed source handling.");
                    editor.Reset();
                    Check(editor.ExportFormat == selected, "Reset changed the selected export format.");
                }
                finally { window.Close(); }
            }
        });




        await RunVideoResolutionTests();
    }

    private static async Task RunVideoResolutionTests()
    {
        Test("Export size presets fit landscape, portrait and other aspect ratios without upscaling", () =>
        {
            foreach (var (resolution, width, height) in new[]
            {
                (VideoExportResolution.Original, 7680, 4320), (VideoExportResolution.Uhd4K, 3840, 2160),
                (VideoExportResolution.FullHd1080, 1920, 1080), (VideoExportResolution.Hd720, 1280, 720)
            })
                foreach (bool portrait in new[] { false, true })
                {
                    var input = new VideoInfo("not-read.mp4", portrait ? 4320 : 7680, portrait ? 7680 : 4320, 2, 30000.0 / 1001);
                    var output = VideoService.SizeForExport(input, resolution);
                    Check(output.Width == (portrait ? height : width) && output.Height == (portrait ? width : height)
                        && output.FrameRate == input.FrameRate && output.DurationSeconds == input.DurationSeconds,
                        "A resolution preset changed orientation, aspect ratio or timing.");
                }
            foreach (var resolution in Enum.GetValues<VideoExportResolution>())
            {
                var small = new VideoInfo("not-read.mp4", 639, 359, 2, 24);
                Check(VideoService.SizeForExport(small, resolution) == small, "An export preset enlarged a smaller source.");
            }
            var wide = VideoService.SizeForExport(new("not-read.mp4", 7680, 3200, 2, 24), VideoExportResolution.Uhd4K);
            var square = VideoService.SizeForExport(new("not-read.mp4", 4000, 4000, 2, 24), VideoExportResolution.Uhd4K);
            Check(wide.Width == 3840 && wide.Height == 1600 && square.Width == 2160 && square.Height == 2160,
                "Non-16:9 footage was stretched or exceeded the selected size.");
            foreach (var (width, height) in new[] { (1921, 1079), (1079, 1921), (1281, 719), (1921, 3), (3, 1921) })
                foreach (var resolution in Enum.GetValues<VideoExportResolution>())
                {
                    var output = VideoService.SizeForExport(new("not-read.mp4", width, height, 2, 24), resolution);
                    Check(output.Width > 0 && output.Height > 0 && output.Width <= width && output.Height <= height,
                        "Codec-friendly rounding enlarged an odd source dimension.");
                }
        });
        string source = Path.Combine(TemporaryDirectory, "resolution-source.mp4");
        await TestAsync("Real 4K, 1080p and 720p exports retain frames, audio and rotation in compressed and archival modes", async () =>
        {
            await RunVideoToolAsync("ffmpeg",
            [
                "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=4096x2304:rate=30000/1001:duration=0.08",
                "-f", "lavfi", "-i", "sine=sample_rate=48000:duration=0.1",
                "-c:v", "libx264", "-preset", "ultrafast", "-crf", "18", "-pix_fmt", "yuv420p", "-c:a", "aac", source
            ]);
            var input = await VideoService.ProbeAsync(source);
            foreach (var (resolution, format, angle, width, height) in new[]
            {
                (VideoExportResolution.Uhd4K, VideoExportFormat.H264, 0, 3840, 2160),
                (VideoExportResolution.FullHd1080, VideoExportFormat.Hevc, 90, 1080, 1920),
                (VideoExportResolution.Hd720, VideoExportFormat.Lossless, 270, 720, 1280)
            })
            {
                string output = Path.Combine(TemporaryDirectory, $"resolution-{resolution}.mp4");
                await VideoService.ExportAsync(input, output, CorrectionSettings.Neutral with { RedGain = 0.9 },
                    rotationDegrees: angle, options: new(false, false, format, resolution));
                var actual = await VideoService.ProbeAsync(output);
                Check(actual.Width == width && actual.Height == height && actual.FrameCount == input.FrameCount
                    && Math.Abs(actual.FrameRate - input.FrameRate) < 0.0001
                    && Math.Abs(actual.DurationSeconds - input.DurationSeconds) < 0.01,
                    $"A real {resolution} export lost size, rotation, frames or timing.");
                using var metadata = JsonDocument.Parse(await RunVideoToolAsync("ffprobe",
                    ["-v", "error", "-show_streams", "-of", "json", output]));
                Check(metadata.RootElement.GetProperty("streams").EnumerateArray().Any(s => s.GetProperty("codec_type").GetString() == "audio"),
                    "Resizing lost the audio stream.");
            }
        });
        await TestAsync("Export and Save edited snapshot the selected output size and preserve it across Reset", async () =>
        {
            byte[] original = File.ReadAllBytes(source);
            foreach (bool review in new[] { false, true })
            {
                string input = Path.Combine(TemporaryDirectory, $"resolution-editor-{review}.mp4");
                File.Copy(source, input);
                using var editor = new EditorViewModel
                {
                    UseDirectXExport = false,
                    UseHardwareEncoding = false,
                    ExportResolution = VideoExportResolution.Hd720
                };
                await editor.LoadAsync(input);
                editor.PausePlayback();
                await WaitForPreview(editor);
                string output = Path.Combine(TemporaryDirectory, $"resolution-editor-output-{review}.mp4");
                Task export = review ? editor.ReviewAsync(ReviewAction.KeepCorrected) : editor.ExportAsync(output);
                editor.ExportResolution = VideoExportResolution.Uhd4K;
                Check(editor.ExportResolution == VideoExportResolution.Hd720, "An active save's resolution changed.");
                await export;
                if (review)
                    output = Path.ChangeExtension(input, ".720p.corrected.mp4");
                var actual = await VideoService.ProbeAsync(output);
                Check(actual.Width == 1280 && actual.Height == 720 && editor.Status.StartsWith("Saved"),
                    $"The selected resolution was not included in the save snapshot: {editor.Status}");
                Check(File.ReadAllBytes(review ? Path.ChangeExtension(input, ".2304p.original.mp4") : input).SequenceEqual(original),
                    "A resized export changed the original file.");
                editor.Reset();
                Check(editor.ExportResolution == VideoExportResolution.Hd720, "Reset discarded the selected output size.");
            }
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
                    await ThrowsAsync<NotSupportedException>(() => VideoService.ExportAsync(info, rejected, new(),
                        options: new(Format: VideoExportFormat.Lossless)));
                    byte[] afterOutput = await File.ReadAllBytesAsync(rejected), afterSource = await File.ReadAllBytesAsync(source);
                    Check(afterOutput.SequenceEqual(existing) && afterSource.SequenceEqual(original)
                        && Directory.GetFiles(TemporaryDirectory, "unsupported-int64.mp4.*.mp4").Length == 0,
                        "Unsupported 64-bit integer audio was narrowed, published, or left partial output.");
                    string compressed = Path.Combine(TemporaryDirectory, "compressed-int64.mp4");
                    await VideoService.ExportAsync(info, compressed, CorrectionSettings.Neutral, options: new(false, false));
                    using var metadata = JsonDocument.Parse(await RunVideoToolAsync("ffprobe",
                        ["-v", "error", "-select_streams", "a:0", "-show_entries", "stream=codec_name", "-of", "json", compressed]));
                    Check(metadata.RootElement.GetProperty("streams")[0].GetProperty("codec_name").GetString() == "aac",
                        "Compressed export did not allow intentional int64-to-AAC conversion.");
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
                        options: new(false, hardware, VideoExportFormat.Lossless), stage: new InlineExportStage(stages.Add),
                        statusProgress: new InlineExportProgress(value =>
                        {
                            phases.Add(value);
                            if (value.Phase != VideoExportPhase.Rendering)
                                Check(overall.Count > 0 && overall[^1] < 1 && !File.Exists(output),
                                    "Finishing progress reported a saved export before metadata checks.");
                        }));
                    int finalizing = phases.FindLastIndex(value => value.Phase == VideoExportPhase.Finalizing);
                    int verifying = phases.FindLastIndex(value => value.Phase == VideoExportPhase.CheckingMetadata);
                    Check(phases[0] == new VideoExportProgress(VideoExportPhase.Rendering, 0)
                        && finalizing > phases.FindLastIndex(value => value.Phase == VideoExportPhase.Rendering)
                        && verifying > finalizing && phases[^1].Phase == VideoExportPhase.CheckingMetadata
                        && phases.All(value => value.Phase == VideoExportPhase.Finalizing
                            ? value.Fraction is null : value.Fraction is >= 0 and <= 1)
                        && phases[finalizing + 1].Fraction == 0 && phases[^1].Fraction == 1
                        && phases.Skip(finalizing + 1).Select(value => value.Fraction)
                            .SequenceEqual(phases.Skip(finalizing + 1).Select(value => value.Fraction).Order())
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
                    Check(stages.Last().Contains("metadata checks passed")
                        && (hardware || stages.Last().Contains("software")), "Export did not finish with a verified backend.");
                    Console.WriteLine($"  {codec}, hardware={hardware}: {stages.Last()}");
                }
            }
        });
        await TestAsync("Lossless video export rejects alpha loss without publishing or changing the source", async () =>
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
            List<VideoExportProgress> phases = [];
            await ThrowsAsync<NotSupportedException>(() => VideoService.ExportAsync(info, output, new(), options: new(false, false, VideoExportFormat.Lossless),
                statusProgress: new InlineExportProgress(phases.Add)));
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
            using var editor = new EditorViewModel { ExportFormat = VideoExportFormat.Lossless };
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
                && editor.ExportDetails.Contains("software") && editor.ExportDetails.Contains("metadata checks passed"),
                $"Odd dimensions or editor backend status changed: {editor.Status} / {editor.ExportDetails}");
            editor.Reset();
            Check(!editor.UseDirectXExport && !editor.UseHardwareEncoding, "Reset unexpectedly changed export preferences.");
        });

        await TestAsync("Canceling metadata checks preserves destination and source and removes temporary video", async () =>
        {
            string source = Path.Combine(TemporaryDirectory, "odd-lossless.mkv");
            var info = await VideoService.ProbeAsync(source);
            string output = Path.Combine(TemporaryDirectory, "metadata-canceled.mp4");
            byte[] existing = [1, 7, 9], original = await File.ReadAllBytesAsync(source);
            await File.WriteAllBytesAsync(output, existing);
            using var cancellation = new CancellationTokenSource();
            var stage = new InlineExportStage(value => { if (value.StartsWith("Checking exported", StringComparison.Ordinal)) cancellation.Cancel(); });
            await ThrowsAsync<OperationCanceledException>(() => VideoService.ExportAsync(info, output, new(), token: cancellation.Token,
                options: new(false, false, VideoExportFormat.Lossless), stage: stage));
            byte[] afterOutput = await File.ReadAllBytesAsync(output), afterSource = await File.ReadAllBytesAsync(source);
            Check(existing.SequenceEqual(afterOutput) && original.SequenceEqual(afterSource)
                && Directory.GetFiles(TemporaryDirectory, "metadata-canceled.mp4.*.mp4").Length == 0,
                "Canceling metadata checks published output, changed the source, or leaked temporary files.");
        });


        await TestAsync("Photo and video headers show their full source folder below the filename at the elapsed-time font size", async () =>
        {
            var window = new MainWindow();
            window.Show();
            try
            {
                window.Width = window.MinWidth;
                var folder = (System.Windows.Controls.TextBlock)window.FindName("LoadedWorkingFolder");
                var pathText = (System.Windows.Documents.Run)window.WorkingFolderLink.Inlines.Single();
                var preview = (System.Windows.Controls.Border)window.FindName("PreviewSurface");
                var elapsed = FindVisuals<System.Windows.Controls.TextBlock>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "ExportElapsed");
                Check(pathText.Text == "", "The empty editor displayed a stale working folder.");
                string directory = Path.Combine(TemporaryDirectory, "full working folder with spaces");
                Directory.CreateDirectory(directory);
                string video = Path.Combine(directory, "video.mkv");
                File.Copy(Path.Combine(TemporaryDirectory, "odd-lossless.mkv"), video);
                string photo = CreateFixture("working-folder-photo.png", 16, 16);
                foreach (string source in new[] { video, photo })
                {
                    await window.Editor.LoadAsync(source);
                    window.Editor.PausePlayback();
                    await WaitForPreview(window.Editor);
                    window.UpdateLayout();
                    var name = FindVisuals<System.Windows.Controls.TextBlock>(window).Single(control =>
                        System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "LoadedFileName");
                    Check(folder.IsVisible && pathText.Text == Path.GetDirectoryName(Path.GetFullPath(source))
                        && folder.FontSize == elapsed.FontSize && folder.TextWrapping == System.Windows.TextWrapping.Wrap
                        && folder.TranslatePoint(new System.Windows.Point(), window).Y
                            >= name.TranslatePoint(new System.Windows.Point(0, name.ActualHeight), window).Y
                        && folder.TranslatePoint(new System.Windows.Point(0, folder.ActualHeight), window).Y
                            <= preview.TranslatePoint(new System.Windows.Point(), window).Y,
                        "The header folder was missing, overlapped the preview, was above the filename, or used a different font size.");
                    await window.Editor.LoadAsync(source + ".missing");
                    Check(pathText.Text == Path.GetDirectoryName(Path.GetFullPath(source)), "A failed open changed the displayed source folder.");
                }
            }
            finally { window.Close(); }
        });
        await TestAsync("Video export shows left-aligned quarter-width progress with centered, fill-aware status text", async () =>
        {
            foreach (bool review in new[] { false, true })
            {
                var window = new MainWindow();
                var editor = window.Editor;
                Task? pending = null;
                window.Show();
                try
                {
                    var progress = (Grid)window.FindName("VideoExportProgress");
                    var bar = (ProgressBar)window.FindName("VideoExportProgressBar");
                    bar.ApplyTemplate();
                    var label = (TextBlock)bar.Template.FindName("ProgressText", bar);
                    var status = FindVisuals<TextBlock>(window).Single(control =>
                        System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "Status");
                    Check(progress.Visibility == Visibility.Collapsed, "An idle editor showed export progress.");
                    string source = Path.Combine(TemporaryDirectory, $"progress-bar-{review}.mkv");
                    File.Copy(Path.Combine(TemporaryDirectory, "odd-lossless.mkv"), source);
                    await editor.LoadAsync(source);
                    editor.PausePlayback();
                    await WaitForPreview(editor);
                    Check(progress.Visibility == Visibility.Collapsed, "Opening a video showed export progress before exporting.");
                    pending = review ? editor.ReviewAsync(ReviewAction.KeepCorrected)
                        : editor.ExportAsync(Path.Combine(TemporaryDirectory, "progress-bar.mp4"));
                    editor.ApplyExportProgress(new(VideoExportPhase.Rendering, 0.375));
                    foreach (double width in new[] { 1280d, 980d })
                    {
                        window.Width = width;
                        window.UpdateLayout();
                        double center = label.TranslatePoint(new Point(label.ActualWidth / 2, label.ActualHeight / 2), bar).X;
                        Check(editor.IsVideoExporting && progress.IsVisible && !bar.IsIndeterminate
                            && Math.Abs(bar.Value - 37.5) < 0.001 && label.Text == $"Rendering corrected video... {0.375:P0}",
                            "Rendering progress did not update the visible bar and percentage.");
                        Check(bar.ActualWidth / window.ActualWidth is > 0.21 and < 0.26
                            && Math.Abs(center - bar.ActualWidth / 2) < 1
                            && bar.TranslatePoint(new Point(), window).X < 40
                            && label.DesiredSize.Width < bar.ActualWidth && status.Visibility == Visibility.Collapsed,
                            $"The progress bar was not quarter-width or its percentage was not centered at window width {width}.");
                    }
                    int pixelWidth = (int)Math.Ceiling(bar.ActualWidth);
                    int pixelHeight = (int)Math.Ceiling(bar.ActualHeight);
                    byte[] CaptureProgress(double percent)
                    {
                        bar.SetCurrentValue(System.Windows.Controls.Primitives.RangeBase.ValueProperty, percent);
                        window.UpdateLayout();
                        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96,
                            System.Windows.Media.PixelFormats.Pbgra32);
                        bitmap.Render(bar);
                        byte[] pixels = new byte[pixelWidth * pixelHeight * 4];
                        bitmap.CopyPixels(pixels, pixelWidth * 4, 0);
                        return pixels;
                    }
                    byte[] empty = CaptureProgress(0), filled = CaptureProgress(100), half = CaptureProgress(50);
                    var indicator = (Border)bar.Template.FindName("PART_Indicator", bar);
                    double edge = indicator.TranslatePoint(new Point(indicator.ActualWidth, 0), bar).X;
                    int whiteLetters = 0, blackLetters = 0;
                    for (int i = 0; i < empty.Length; i += 4)
                    {
                        if (empty[i] < 245 || empty[i + 1] < 245 || empty[i + 2] < 245)
                            continue;
                        Check(filled[i] < 40 && filled[i + 1] < 40 && filled[i + 2] < 40,
                            "Filled progress did not turn white text pixels black.");
                        double x = i / 4 % pixelWidth + 0.5;
                        if (x < edge - 1)
                        {
                            Check(half[i] < 40 && half[i + 1] < 40 && half[i + 2] < 40,
                                "Text behind the fill edge was not black.");
                            blackLetters++;
                        }
                        else if (x > edge + 1)
                        {
                            Check(half[i] > 240 && half[i + 1] > 240 && half[i + 2] > 240,
                                "Text ahead of the fill edge did not stay white.");
                            whiteLetters++;
                        }
                    }
                    Check(blackLetters > 10 && whiteLetters > 10, "The fill did not split the centered status into black and white text.");
                    editor.ApplyExportProgress(new(VideoExportPhase.Finalizing));
                    window.UpdateLayout();
                    Check(bar.IsIndeterminate && label.Text == "Finalizing video...",
                        "Finalization displayed a misleading measured percentage.");
                    editor.ApplyExportProgress(new(VideoExportPhase.CheckingMetadata));
                    window.UpdateLayout();
                    Check(bar.IsIndeterminate && label.Text == "Checking exported metadata...",
                        "Metadata checks without measured progress displayed a misleading percentage.");
                    editor.ApplyExportProgress(new(VideoExportPhase.CheckingMetadata, 0.61));
                    window.UpdateLayout();
                    Check(!bar.IsIndeterminate && Math.Abs(bar.Value - 61) < 0.001 && label.Text == "Checking exported metadata...",
                        "Measured metadata progress did not replace the indeterminate display.");
                    foreach (double fraction in new[] { -0.5, 2d })
                    {
                        editor.ApplyExportProgress(new(VideoExportPhase.Rendering, fraction));
                        window.UpdateLayout();
                        Check(bar.Value == Math.Clamp(fraction, 0, 1) * 100,
                            "Out-of-range progress overflowed the progress bar.");
                    }
                    editor.ApplyExportProgress(new(VideoExportPhase.Rendering, double.NaN));
                    window.UpdateLayout();
                    Check(bar.IsIndeterminate && label.Text == "Rendering corrected video...", "Nonfinite progress was displayed as a percentage.");
                    editor.CancelExport();
                    await pending;
                    window.UpdateLayout();
                    Check(!editor.IsVideoExporting && progress.Visibility == Visibility.Collapsed,
                        "Canceling an export left its progress bar visible.");
                    pending = review ? editor.ReviewAsync(ReviewAction.KeepCorrected)
                        : editor.ExportAsync(Path.Combine(TemporaryDirectory, "progress-bar.mp4"));
                    window.UpdateLayout();
                    Check(progress.IsVisible && bar.Value == 0 && !bar.IsIndeterminate && label.Text == $"Rendering corrected video... {0:P0}",
                        "A new export retained the previous export's progress.");
                    await pending;
                    window.UpdateLayout();
                    Check(!editor.IsVideoExporting && progress.Visibility == Visibility.Collapsed,
                        "Completing a video export left its progress bar visible.");
                    await editor.LoadAsync(CreateFixture($"progress-photo-{review}.png", 16, 16));
                    await WaitForPreview(editor);
                    pending = editor.ExportAsync(Path.Combine(TemporaryDirectory, $"progress-photo-export-{review}.png"));
                    window.UpdateLayout();
                    Check(editor.IsExporting && !editor.IsVideoExporting && progress.Visibility == Visibility.Collapsed,
                        "Photo export displayed the video-only progress bar.");
                    await pending;
                    window.UpdateLayout();
                    Check(progress.Visibility == Visibility.Collapsed, "Completing an export left its progress bar visible.");
                }
                finally
                {
                    editor.CancelExport();
                    if (pending is not null)
                        await pending;
                    window.Close();
                }
            }
        });
        await TestAsync("Export and Save edited retain actual backends and elapsed time through all phases", async () =>
        {
            foreach (bool review in new[] { false, true })
            {
                string source = Path.Combine(TemporaryDirectory, $"phase-status-{review}.mkv");
                File.Copy(Path.Combine(TemporaryDirectory, "odd-lossless.mkv"), source);
                using var editor = new EditorViewModel { UseDirectXExport = false, UseHardwareEncoding = false, ExportFormat = VideoExportFormat.Lossless };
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
                            || editor.Status.StartsWith("Checking exported", StringComparison.Ordinal))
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
                int verifying = statuses.FindLastIndex(value => value.StartsWith("Checking exported", StringComparison.Ordinal));
                Check(rendering >= 0 && statuses[rendering].Contains('%') && finalizing > rendering && verifying > finalizing
                    && !statuses[finalizing].Contains('%') && !statuses[verifying].Contains('%')
                    && editor.Status.StartsWith("Saved", StringComparison.Ordinal) && !editor.IsBusy && !editor.IsExporting,
                    $"Finishing phases were missing, misleading, or overwrote completion (review={review}): {string.Join(" | ", statuses)}");
                Check(review ? File.Exists(Path.ChangeExtension(source, ".49p.original.mkv"))
                    && File.Exists(Path.ChangeExtension(source, ".49p.corrected.mp4"))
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
            foreach (string phase in new[] { "Finalizing", "Checking exported" })
            {
                string source = Path.Combine(TemporaryDirectory, "odd-lossless.mkv");
                using var editor = new EditorViewModel { UseDirectXExport = false, UseHardwareEncoding = false, ExportFormat = VideoExportFormat.Lossless };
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

    private static async Task RunExportPipelineTests()
    {
        await TestAsync("The export pipeline keeps frame order, overlaps stages, and cycles two buffers per side", async () =>
        {
            const int count = 200;
            int read = 0, written = 0;
            HashSet<byte[]> sources = new(ReferenceEqualityComparer.Instance), targets = new(ReferenceEqualityComparer.Instance);
            var secondCorrected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await VideoService.RunFramePipelineAsync(8,
                (buffer, _) =>
                {
                    if (read == count)
                        return Task.FromResult(false);
                    sources.Add(buffer);
                    BitConverter.TryWriteBytes(buffer, read++);
                    return Task.FromResult(true);
                },
                (source, target, _) =>
                {
                    targets.Add(target);
                    source.CopyTo(target, 0);
                    int index = BitConverter.ToInt32(source);
                    if (index == 1)
                        secondCorrected.TrySetResult();
                    return index;
                },
                async (pixels, index, token) =>
                {
                    Check(index == written && BitConverter.ToInt32(pixels) == index, $"Frame {written} was written out of order or with another frame's pixels.");
                    // A serial loop cannot correct the second frame while the first is still being written.
                    if (index == 0)
                        await secondCorrected.Task.WaitAsync(token);
                    else if (index % 16 == 0)
                        await Task.Delay(1, token);
                    written++;
                }, default).WaitAsync(TimeSpan.FromSeconds(30));
            Check(written == count && sources.Count == 2 && targets.Count == 2,
                "The pipeline dropped frames or did not cycle exactly two decoded and two corrected buffers.");
        });
        await TestAsync("A failing export pipeline stage stops the other stages and its exception is rethrown unchanged", async () =>
        {
            foreach (string failing in new[] { "read", "correct", "write" })
            {
                var thrown = new InvalidDataException(failing);
                int reads = 0, corrections = 0, writes = 0;
                Exception? caught = null;
                try
                {
                    await VideoService.RunFramePipelineAsync(8,
                        async (_, token) =>
                        {
                            if (++reads == 3 && failing == "read")
                                throw thrown;
                            // A later failure must also cancel a reader that is waiting for more input.
                            if (reads > 3)
                                await Task.Delay(Timeout.Infinite, token);
                            return true;
                        },
                        (_, _, _) => ++corrections == 3 && failing == "correct" ? throw thrown : 0,
                        async (_, _, _) =>
                        {
                            if (++writes == 3 && failing == "write")
                                throw thrown;
                            await Task.Yield();
                        }, default).WaitAsync(TimeSpan.FromSeconds(20));
                }
                catch (Exception ex) { caught = ex; }
                Check(ReferenceEquals(caught, thrown),
                    $"A {failing} failure surfaced as {caught?.GetType().Name ?? "success"} instead of the original exception.");
            }
        });
        await TestAsync("Canceling the export pipeline interrupts a blocked stage and reports the caller's cancellation", async () =>
        {
            using var cancellation = new CancellationTokenSource();
            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var run = VideoService.RunFramePipelineAsync(8,
                async (_, token) =>
                {
                    waiting.TrySetResult();
                    await Task.Delay(Timeout.Infinite, token);
                    return true;
                },
                (_, _, _) => 0, (_, _, _) => Task.CompletedTask, cancellation.Token);
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(20));
            cancellation.Cancel();
            OperationCanceledException? canceled = null;
            try { await run.WaitAsync(TimeSpan.FromSeconds(20)); }
            catch (OperationCanceledException ex) { canceled = ex; }
            Check(canceled?.CancellationToken == cancellation.Token, "Cancellation did not stop the pipeline with the caller's token.");
        });

        string directory = Path.Combine(TemporaryDirectory, "hardware-decoding");
        Directory.CreateDirectory(directory);
        const string noisy = "testsrc2=size=640x360:rate=30:duration=1,noise=alls=12:allf=t+u";
        async Task<VideoInfo> FixtureAsync(string name, params string[] arguments)
        {
            string path = Path.Combine(directory, name);
            if (!File.Exists(path))
                await RunVideoToolAsync("ffmpeg", ["-v", "error", .. arguments, path]);
            return await VideoService.ProbeAsync(path);
        }
        Task<VideoInfo> FastFixtureAsync() => FixtureAsync("fast.mp4", "-f", "lavfi", "-i",
            "testsrc2=size=1920x1080:rate=120:duration=0.25,noise=alls=12:allf=t+u",
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-movflags", "+faststart");
        // Returns the decoded output hash and the number of decode attempts (2 when hardware decoding was retried in software).
        async Task<((string Hash, long Bytes) Video, int Attempts)> ExportLosslessAsync(VideoInfo video, string name, bool hardware)
        {
            VideoService.UseHardwareDecoding = hardware;
            int attempts = 0;
            string output = Path.Combine(directory, name);
            await VideoService.ExportAsync(video, output, new CorrectionSettings(),
                options: new(false, false, VideoExportFormat.Lossless),
                statusProgress: new InlineExportProgress(status =>
                {
                    if (status.Backend == "Detecting HW / SW...")
                        attempts++;
                }));
            return (await HashDecodedVideoAsync(output, 0, default), attempts);
        }
        async Task<List<(byte[] Pixels, double Position)>> PlaybackAsync(VideoInfo video, bool hardware)
        {
            VideoService.UseHardwareDecoding = hardware;
            List<(byte[] Pixels, double Position)> frames = [];
            await foreach (var (frame, position) in VideoService.ReadPlaybackAsync(video, 0.05))
                frames.Add((frame.Pixels, position));
            return frames;
        }
        static bool SameFrames(List<(byte[] Pixels, double Position)> actual, List<(byte[] Pixels, double Position)> expected)
            => actual.Count == expected.Count && actual.Zip(expected).All(pair =>
                pair.First.Position == pair.Second.Position && pair.First.Pixels.AsSpan().SequenceEqual(pair.Second.Pixels));

        await TestAsync("Hardware-decoded exports match software decoding exactly for H.264, trimmed 10-bit HEVC, and rotated video", async () =>
        {
            var h264 = await FixtureAsync("h264.mp4", "-f", "lavfi", "-i", noisy, "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p");
            var hevc = await FixtureAsync("hevc10.mp4", "-f", "lavfi", "-i", noisy, "-c:v", "libx265", "-preset", "ultrafast",
                "-pix_fmt", "yuv420p10le", "-x265-params", "log-level=error");
            var rotated = await FixtureAsync("rotated.mov", "-display_rotation", "90", "-i", h264.Path, "-c", "copy");
            Check(h264.PixelFormat == "yuv420p" && hevc.Codec == "hevc" && hevc.PixelFormat == "yuv420p10le"
                && rotated.Width == 360 && rotated.Height == 640,
                "The fixtures were not eligible H.264, 10-bit HEVC, and display-rotated sources.");
            VideoService.HardwareDecodingFailed = false;
            try
            {
                foreach (var video in new[] { h264, hevc with { TrimStartSeconds = 0.3, TrimEndSeconds = 0.8 }, rotated })
                {
                    var software = await ExportLosslessAsync(video, "software.mp4", hardware: false);
                    var hardware = await ExportLosslessAsync(video, "hardware.mp4", hardware: true);
                    Check(software.Attempts == 1 && hardware == software && !VideoService.HardwareDecodingFailed,
                        $"Hardware decoding changed the exported pixels of {Path.GetFileName(video.Path)} or fell back to software.");
                }
            }
            finally
            {
                VideoService.UseHardwareDecoding = true;
                VideoService.HardwareDecodingFailed = false;
            }
        });
        await TestAsync("Hardware-decoded playback above 1080p60 matches software frames and positions exactly, scaled and fullscreen", async () =>
        {
            var fast = await FastFixtureAsync();
            VideoService.HardwareDecodingFailed = false;
            try
            {
                // Fullscreen playback is unscaled, where FFmpeg converts NV12 and planar YUV to BGRA differently.
                foreach (var video in new[] { fast, fast with { FullResolutionPreview = true } })
                {
                    var software = await PlaybackAsync(video, hardware: false);
                    var hardware = await PlaybackAsync(video, hardware: true);
                    Check(software.Count > 3 && SameFrames(hardware, software) && !VideoService.HardwareDecodingFailed,
                        $"Hardware playback decoding at {video.PlaybackSize} changed frames or positions, or fell back to software.");
                }
            }
            finally
            {
                VideoService.UseHardwareDecoding = true;
                VideoService.HardwareDecodingFailed = false;
            }
        });
        await TestAsync("Stopping hardware- or software-decoded playback mid-stream releases the source before disposal returns", async () =>
        {
            var fast = await FastFixtureAsync();
            VideoService.HardwareDecodingFailed = false;
            try
            {
                foreach (bool hardware in new[] { true, false })
                {
                    VideoService.UseHardwareDecoding = hardware;
                    string source = Path.Combine(directory, $"release-{(hardware ? "hardware" : "software")}.mp4");
                    File.Copy(fast.Path, source, overwrite: true);
                    // The decoder is still running, blocked on the full pipe, so disposal must stop it.
                    await using (var reader = VideoService.ReadPlaybackAsync(fast with { Path = source }, 0).GetAsyncEnumerator())
                        Check(await reader.MoveNextAsync(), "Playback produced no frame.");
                    // Review moves or recycles the original as soon as playback stops.
                    File.Move(source, source + ".moved");
                    File.Delete(source + ".moved");
                }
                Check(!VideoService.HardwareDecodingFailed, "Hardware playback decoding fell back to software.");
            }
            finally
            {
                VideoService.UseHardwareDecoding = true;
                VideoService.HardwareDecodingFailed = false;
            }
        });
        await TestAsync("Failed or incomplete hardware decoding falls back to identical software output for the session", async () =>
        {
            var h264 = await VideoService.ProbeAsync(Path.Combine(directory, "h264.mp4"));
            var fast = await FastFixtureAsync();
            var arguments = VideoService.HardwareDecodingArguments;
            try
            {
                var software = await ExportLosslessAsync(h264, "software.mp4", hardware: false);
                var softwarePlayback = await PlaybackAsync(fast, hardware: false);
                // Limit only the first decoder's input so it exits successfully with half the clip.
                VideoService.HardwareDecodingArguments = ["-t", "0.5"];
                VideoService.HardwareDecodingFailed = false;
                var partial = await ExportLosslessAsync(h264, "partial.mp4", hardware: true);
                Check(partial == (software.Video, 2) && VideoService.HardwareDecodingFailed,
                    "A short hardware decode did not retry the entire video in software.");
                // An unknown accelerator fails before FFmpeg opens its output; GPU-resident frames fail in the filters after it connects.
                string[][] seams = [["-hwaccel", "bogus"], ["-hwaccel", "d3d11va", "-hwaccel_output_format", "d3d11"]];
                foreach (string[] seam in seams)
                {
                    VideoService.HardwareDecodingArguments = seam;
                    VideoService.HardwareDecodingFailed = false;
                    var retried = await ExportLosslessAsync(h264, "fallback.mp4", hardware: true);
                    Check(retried == (software.Video, 2) && VideoService.HardwareDecodingFailed,
                        $"Export with {string.Join(' ', seam)} did not retry once in software with identical pixels.");
                    var later = await ExportLosslessAsync(h264, "fallback.mp4", hardware: true);
                    Check(later == software, "Hardware decoding was attempted again after it failed earlier in the session.");
                    VideoService.HardwareDecodingFailed = false;
                    var playback = await PlaybackAsync(fast, hardware: true);
                    Check(SameFrames(playback, softwarePlayback) && VideoService.HardwareDecodingFailed,
                        $"Playback with {string.Join(' ', seam)} did not fall back to identical software frames.");
                }
            }
            finally
            {
                VideoService.UseHardwareDecoding = true;
                VideoService.HardwareDecodingArguments = arguments;
                VideoService.HardwareDecodingFailed = false;
            }
        });
        await TestAsync("A source that software decoding also cannot read does not disable hardware decoding", async () =>
        {
            static int MediaDataOffset(byte[] file)
            {
                for (int offset = 0; offset + 8 <= file.Length;)
                {
                    if (file.AsSpan(offset + 4, 4).SequenceEqual("mdat"u8))
                        return offset;
                    uint size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(offset));
                    if (size < 8)
                        break;
                    offset = checked(offset + (int)size);
                }
                throw new InvalidDataException("The MP4 fixture has no media data box.");
            }
            var fast = await FastFixtureAsync();
            byte[] file = File.ReadAllBytes(fast.Path);
            // Keep the metadata, so the clip still qualifies for hardware decoding, but drop every coded frame.
            string truncated = Path.Combine(directory, "truncated.mp4");
            File.WriteAllBytes(truncated, file[..(MediaDataOffset(file) + 8)]);
            var broken = fast with { Path = truncated };
            int attempts = 0;
            VideoService.HardwareDecodingFailed = false;
            try
            {
                await ThrowsAsync<InvalidDataException>(() => VideoService.ExportAsync(broken, Path.Combine(directory, "broken.mp4"),
                    new CorrectionSettings(), options: new(false, false, VideoExportFormat.Lossless),
                    statusProgress: new InlineExportProgress(status =>
                    {
                        if (status.Backend == "Detecting HW / SW...")
                            attempts++;
                    })));
                await ThrowsAsync<InvalidDataException>(async () =>
                {
                    await foreach (var _ in VideoService.ReadPlaybackAsync(broken, 0)) { }
                });
                Check(attempts == 2 && !VideoService.HardwareDecodingFailed,
                    "A source error was blamed on the hardware decoder, or the export did not try both decoders.");
            }
            finally { VideoService.HardwareDecodingFailed = false; }
        });
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobAccounting
    {
        public long TotalUserTime, TotalKernelTime, ThisPeriodTotalUserTime, ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true)]
    private static extern nint CreateJobObject(nint attributes, nint name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(nint job, nint process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(nint job, int informationClass, out JobAccounting information, int length, nint returnLength);

    // Usage: --export-pipeline-benchmark [video]. Without a video, a noisy 4K H.264 clip is generated; flat
    // synthetic patterns decode unrealistically fast in software.
    private static async Task RunExportPipelineBenchmark()
    {
        string[] arguments = Environment.GetCommandLineArgs();
        int option = Array.IndexOf(arguments, "--export-pipeline-benchmark");
        string source;
        if (option + 1 < arguments.Length && !arguments[option + 1].StartsWith("--", StringComparison.Ordinal))
            source = Path.GetFullPath(arguments[option + 1]);
        else
        {
            source = Path.Combine(TemporaryDirectory, "pipeline-benchmark-4k.mp4");
            await RunVideoToolAsync("ffmpeg",
            [
                "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=3840x2160:rate=30:duration=2,noise=alls=12:allf=t+u",
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-pix_fmt", "yuv420p", source
            ]);
        }
        var info = await VideoService.ProbeAsync(source);
        var settings = new CorrectionSettings { ProtectHighlights = true };
        var timeline = new CorrectionTimeline(
        [
            new(0, new CorrectionSettings { DepthMeters = 5 }),
            new(info.DurationSeconds, new CorrectionSettings { DepthMeters = 25, RedReconstruction = 0.5, ProtectHighlights = true })
        ]);
        List<(string Name, VideoExportOptions Options, bool Decode)> cases = [];
        foreach (bool decode in new[] { false, true })
        {
            cases.Add(("GPU correction", new VideoExportOptions(true, true), decode));
            cases.Add(("GPU + keyframes", new VideoExportOptions(true, true) { Corrections = timeline }, decode));
            cases.Add(("CPU correction", new VideoExportOptions(false, true), decode));
        }
        var timings = cases.Select(_ => new List<double>()).ToArray();
        var processorSeconds = cases.Select(_ => new List<double>()).ToArray();
        var totalProcessorSeconds = cases.Select(_ => new List<double>()).ToArray();
        string[] backends = new string[cases.Count];
        string output = Path.Combine(TemporaryDirectory, "pipeline-benchmark.mp4");
        using var self = Process.GetCurrentProcess();
        // FFmpeg child processes inherit the job, so its accounting includes decoding and encoding CPU time.
        nint job = CreateJobObject(0, 0);
        bool jobAccounting = job != 0 && AssignProcessToJobObject(job, self.Handle);
        double JobProcessorSeconds() => jobAccounting
            && QueryInformationJobObject(job, 1, out var accounting, Marshal.SizeOf<JobAccounting>(), 0)
            ? TimeSpan.FromTicks(accounting.TotalUserTime + accounting.TotalKernelTime).TotalSeconds : double.NaN;
        try
        {
            for (int run = -1; run < 3; run++)
                for (int i = 0; i < (run < 0 ? 1 : cases.Count); i++)
                {
                    int index = i;
                    var (_, options, decode) = cases[index];
                    VideoService.UseHardwareDecoding = decode;
                    self.Refresh();
                    var started = self.TotalProcessorTime;
                    double jobStarted = JobProcessorSeconds();
                    var watch = Stopwatch.StartNew();
                    await Task.Run(() => VideoService.ExportAsync(info, output, settings, options: options,
                        stage: new InlineExportStage(stage => backends[index] = stage)));
                    double elapsed = watch.Elapsed.TotalSeconds;
                    self.Refresh();
                    if (run < 0)
                        continue;
                    timings[index].Add(elapsed);
                    processorSeconds[index].Add((self.TotalProcessorTime - started).TotalSeconds);
                    totalProcessorSeconds[index].Add(JobProcessorSeconds() - jobStarted);
                }
        }
        finally { VideoService.UseHardwareDecoding = true; }
        double frames = Math.Round(info.DurationSeconds * info.FrameRate);
        Console.WriteLine($"Export pipeline: {info.Width}x{info.Height} {info.Codec} {info.RateText} fps, {frames} frames, H.264 NVENC request; " +
            "one warm-up, then three interleaved runs. CPU is SeaClear process time; total adds FFmpeg (NaN if job accounting is unavailable).");
        for (int i = 0; i < cases.Count; i++)
        {
            double median = timings[i].Order().ElementAt(1);
            string decode = cases[i].Decode ? "HW-eligible" : "SW";
            Console.WriteLine($"  {cases[i].Name}; decode {decode}: median {median:F3}s ({frames / median:F1} fps); " +
                $"CPU {processorSeconds[i].Order().ElementAt(1):F1}s, total {totalProcessorSeconds[i].Order().ElementAt(1):F1}s; " +
                $"runs [{string.Join(", ", timings[i].Select(t => t.ToString("F3")))}]; {backends[i]}");
        }
    }
}