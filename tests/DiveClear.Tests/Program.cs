using System.Diagnostics;
using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DiveClear.App;
using DiveClear.Core;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static int failures;
    private static int passed;
    private static readonly string TemporaryDirectory = Path.Combine(Path.GetTempPath(), "DiveClear.Tests-" + Guid.NewGuid().ToString("N"));

    [STAThread]
    private static int Main()
    {
        if (Environment.GetCommandLineArgs().Contains("--idle-child"))
        {
            Console.WriteLine("ready");
            Thread.Sleep(Timeout.Infinite);
            return 0;
        }
        Directory.CreateDirectory(TemporaryDirectory);
        var app = new DiveClear.App.App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            await Task.Yield();
            try
            {
                if (Environment.GetCommandLineArgs().Contains("--playback-benchmark"))
                {
                    RunBufferReuseTests();
                    await RunPlaybackBenchmark();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--playback-investigation"))
                {
                    if (Environment.GetCommandLineArgs().Contains("--expanded-worker-pool"))
                    {
                        ThreadPool.GetMinThreads(out int workers, out int completionPorts);
                        ThreadPool.SetMinThreads(Math.Max(32, workers), completionPorts);
                    }
                    await RunPlaybackInvestigation();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--folder-playback-only"))
                {
                    await RunFolderPlaybackTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--video-trim-only"))
                {
                    await RunVideoTrimTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--scrub-strip-only"))
                {
                    await RunScrubStripTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--fullscreen-playback-benchmark"))
                {
                    await RunFullscreenPlaybackBenchmark();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--fullscreen-only"))
                {
                    await RunFullscreenResolutionTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--presentation-only"))
                {
                    CreateFixture("source.png", 240, 160);
                    await RunVideoToolAsync("ffmpeg",
                    [
                        "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=64x48:rate=5:duration=2",
                        "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=2",
                        "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest",
                        Path.Combine(TemporaryDirectory, "underwater clip.mp4")
                    ]);
                    await RunPresentationTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--session-recording-only"))
                {
                    await RunSessionRecordingTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--file-activity-only"))
                {
                    await RunFileActivityTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--media-layout-only"))
                {
                    await RunMediaLayoutTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--pixel-inspector-only"))
                {
                    await RunPixelInspectorTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--photo-hover-only"))
                {
                    await RunPhotoHoverTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--workflow-only"))
                {
                    await RunWorkflowSpeedTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--starred-only"))
                {
                    await RunStarredTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--ai-photo-only"))
                {
                    await RunAiPhotoTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--identify-only"))
                {
                    await RunIdentifyTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--llm-connection-only"))
                {
                    await RunLlmConnectionTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--youtube-only"))
                {
                    await RunYouTubeTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--blurry-only"))
                {
                    await RunBlurryPhotosTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--fullscreen-photos-only"))
                {
                    await RunFullscreenPhotoTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--linked-rgb-only"))
                {
                    await RunLinkedRgbTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--workspace-only"))
                {
                    await RunWorkspaceTests();
                    await RunEditHistoryTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--correction-keyframes-only"))
                {
                    RunReferenceColorCoreTests();
                    await RunCorrectionKeyframeTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--llm-prompt-only"))
                {
                    await RunLlmPromptTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--red-reconstruction-only"))
                {
                    RunRedReconstructionCoreTests();
                    RunExportFrameTests();
                    await RunRedReconstructionEditorTests();
                    await RunCorrectionKeyframeTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--metadata-export-only"))
                {
                    await RunMetadataExportTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--compressed-only"))
                {
                    await RunCompressedExportTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--versioned-saves-only"))
                {
                    await RunVersionedExportTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--attribution-only"))
                {
                    await RunAttributionTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--playback-stall-only"))
                {
                    await RunPlaybackStallTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--diagnostics-only"))
                {
                    await RunDiagnosticsTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--allocation-only"))
                {
                    RunBufferReuseTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--export-pipeline-only"))
                {
                    await RunExportPipelineTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--export-only"))
                {
                    RunExportFrameTests();
                    await RunExportPipelineTests();
                    await RunLosslessExportTests();
                    await RunMetadataExportTests();
                    await RunCompressedExportTests();
                    await RunVersionedExportTests();
                    await RunVideoTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--lossless-only"))
                {
                    await RunLosslessExportTests();
                    await RunVideoTests();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--export-benchmark"))
                {
                    await RunExportBenchmark();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--export-pipeline-benchmark"))
                {
                    await RunExportPipelineBenchmark();
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--core-only"))
                    Console.WriteLine($"CPU: {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}; SIMD128: {System.Runtime.Intrinsics.Vector128.IsHardwareAccelerated}; AVX2: {System.Runtime.Intrinsics.X86.Avx2.IsSupported}");
                RunCoreTests();
                RunRedReconstructionCoreTests();
                if (Environment.GetCommandLineArgs().Contains("--core-only"))
                    return;
                RunBufferReuseTests();
                RunExportFrameTests();
                await RunExportPipelineTests();
                await RunLosslessExportTests();
                await RunMetadataExportTests();
                await RunCompressedExportTests();
                await RunVersionedExportTests();
                await RunDiagnosticsTests();
                RunPhotoTests();
                await RunAttributionTests();
                await RunVideoTests();
                await RunVideoTrimTests();
                await RunScrubStripTests();
                await RunFullscreenResolutionTests();
                await RunMediaLayoutTests();
                await RunFileActivityTests();
                await RunPlaybackStallTests();
                await RunPresentationTests();
                await RunSessionRecordingTests();
                await RunFullscreenPhotoTests();
                await RunPanelTests();
                await RunEditorTests();
                await RunWorkspaceTests();
                await RunEditHistoryTests();
                await RunLinkedRgbTests();
                await RunRedReconstructionEditorTests();
                await RunCorrectionKeyframeTests();
                await RunLlmPromptTests();
                await RunPixelInspectorTests();
                await RunPhotoHoverTests();
                await RunFolderTests();
                await RunFolderPlaybackTests();
                await RunReviewTests();
                await RunWorkflowSpeedTests();
                await RunStarredTests();
                await RunAiPhotoTests();
                await RunIdentifyTests();
                await RunLlmConnectionTests();
                await RunYouTubeTests();
                await RunBlurryPhotosTests();
            }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine($"FAIL Unexpected test failure: {ex}");
            }
            finally
            {
                Directory.Delete(TemporaryDirectory, recursive: true);
                Console.WriteLine($"\n{passed} passed; {failures} failed.");
                app.Shutdown(failures == 0 ? 0 : 1);
            }
        };
        return app.Run();
    }

    private static async Task RunDiagnosticsTests()
    {
        Test("GPU diagnostics separate process memory and aggregate utilization by physical engine across adapters", () =>
        {
            var sample = GpuSnapshot.FromCounters(42,
                [new("pid_42_luid_A", 3 * 1048576), new("pid_42_luid_B", 4 * 1048576), new("pid_420_luid_A", 100 * 1048576)],
                [new("pid_42_luid_A", 2 * 1048576)],
                [new("luid_A", 100 * 1048576), new("luid_B", 200 * 1048576)], null,
                [
                    new("pid_42_luid_A_phys_0_eng_0_engtype_3D", 20),
                    new("pid_7_luid_A_phys_0_eng_0_engtype_3D", 50),
                    new("pid_42_luid_A_phys_0_eng_1_engtype_Compute", 45),
                    new("pid_7_luid_A_phys_0_eng_1_engtype_Compute", 10),
                    new("pid_42_luid_B_phys_0_eng_0_engtype_3D", 40),
                    new("pid_420_luid_B_phys_0_eng_0_engtype_3D", 50),
                    new("pid_42_luid_A_phys_0_eng_2_engtype_Copy", 0),
                    new("pid_7_luid_A_phys_0_eng_3_engtype_VideoEncode", 80)
                ]);
            Check(sample.ProcessDedicatedBytes == 7 * 1048576 && sample.ProcessSharedBytes == 2 * 1048576
                && sample.SystemDedicatedBytes == 300 * 1048576 && sample.SystemSharedBytes is null,
                "GPU memory mixed process IDs, omitted an adapter or treated an unavailable counter as zero.");
            Check(sample.ProcessEngines is { BusiestPercent: 45, ActiveCount: 3 } process
                && process.ByType["3D"] == 40 && process.ByType["Compute"] == 45 && process.ByType["Copy"] == 0
                && sample.SystemEngines is { BusiestPercent: 90 } system
                && system.ByType["3D"] == 90 && system.ByType["Compute"] == 55 && system.ByType["VideoEncode"] == 80,
                "GPU utilization summed different engines or adapters, or omitted other applications on the same engine.");
            string text = sample.Describe();
            Check(text.Contains("GPU threads:") && text.Contains("Not exposed") && text.Contains("FFmpeg GPU work")
                && text.Contains("System shared:        Unavailable") && sample.Summary.Contains("MiB"),
                "GPU diagnostics hid thread-count limitations, process scope or missing counters.");
            var baseline = GpuSnapshot.FromCounters(42, null, null, null, null, null);
            Check(baseline.ProcessEngines is null && baseline.ProcessDedicatedBytes is null
                && baseline.Describe().Contains("collecting baseline") && baseline.Summary.Contains("Unavailable"),
                "Missing GPU data invented zero utilization or memory usage.");
            var idle = GpuSnapshot.FromCounters(99, [], [], [], [],
                [new("pid_42_luid_A_phys_0_eng_0_engtype_3D", 150)]);
            Check(idle.ProcessDedicatedBytes == 0 && idle.ProcessEngines is { BusiestPercent: 0, ActiveCount: 0 }
                && idle.SystemEngines?.BusiestPercent == 100,
                "An idle process was attributed another process's GPU activity or percentages exceeded 100.");
        });
        await TestAsync("Windows GPU telemetry samples off-thread and releases its query when stopped", async () =>
        {
            using var gpu = new GpuDiagnostics();
            await WaitUntil(() => gpu.Latest.Time != default, "GPU sampling did not publish data or an unavailable status.");
            await Task.Delay(1200);
            var sample = gpu.Latest;
            Console.WriteLine("GPU probe: " + sample.Summary.ReplaceLineEndings(" | "));
            Check(sample.ProcessDedicatedBytes is null or >= 0 && sample.ProcessSharedBytes is null or >= 0
                && sample.SystemDedicatedBytes is null or >= 0 && sample.SystemSharedBytes is null or >= 0
                && (sample.ProcessEngines is null || sample.ProcessEngines.BusiestPercent is >= 0 and <= 100)
                && (sample.SystemEngines is null || sample.SystemEngines.BusiestPercent is >= 0 and <= 100),
                "Windows GPU sampling returned invalid memory or utilization.");
            gpu.Dispose();
            await gpu.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            var stopped = gpu.Latest;
            await Task.Delay(100);
            Check(ReferenceEquals(stopped, gpu.Latest), "GPU counters kept refreshing after disposal.");
        });
        Test("Playback diagnostics bound slow history and exclude paused time and superseded playback", () =>
        {
            var diagnostics = new PlaybackDiagnostics();
            int run = diagnostics.Start(100);
            for (int i = 0; i < 40; i++)
                diagnostics.Add(run, (i + 1) * Stopwatch.Frequency, new PlaybackTiming { SourceSeconds = i, Bindings = 200 + i });
            Check(diagnostics.Frames == 40 && diagnostics.SlowFrames == 40
                && diagnostics.RecentSlowFrames.Count == 10
                && diagnostics.RecentSlowFrames.First().SourceSeconds == 30
                && diagnostics.RecentSlowFrames.Last().SourceSeconds == 39
                && diagnostics.Maximum.Bindings == 239,
                "Playback timings did not retain the most recent slow observations and overall maxima.");
            diagnostics.Stop(run);
            int resumed = diagnostics.Start(100);
            diagnostics.Stop(run);
            diagnostics.Add(run, 99 * Stopwatch.Frequency, new PlaybackTiming { Bindings = 5000 });
            diagnostics.Add(resumed, 100 * Stopwatch.Frequency, new PlaybackTiming());
            Check(diagnostics.Frames == 41 && diagnostics.SlowFrames == 40 && diagnostics.Maximum.FrameGap == 1000,
                "Paused time or an old playback continuation polluted the measurements.");
            diagnostics.Reset();
            diagnostics.Add(resumed, 101 * Stopwatch.Frequency, new PlaybackTiming { Bindings = 5000 });
            Check(diagnostics.Frames == 0 && diagnostics.RecentSlowFrames.Count == 0 && diagnostics.Maximum == default,
                "Opening new media retained old playback timings.");
        });
        await TestAsync("Decoded-frame readiness is timestamped independently of a blocked UI continuation", async () =>
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var observation = PlaybackDiagnostics.ObserveAsync(new ValueTask<bool>(completion.Task));
            var work = Task.Run(async () =>
            {
                await Task.Delay(50).ConfigureAwait(false);
                completion.SetResult(true);
            });
            Thread.Sleep(400);
            var (value, readyAt) = await observation;
            Check(value && PlaybackDiagnostics.Milliseconds(readyAt, Stopwatch.GetTimestamp()) >= 200,
                "The decoded-frame completion timestamp incorrectly included the blocked UI continuation.");
            await work;
        });
        await TestAsync("Access-denied process cleanup cannot escape a cancellation callback", async () =>
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            };
            if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(Program).Assembly.Location);
            start.ArgumentList.Add("--idle-child");
            using var child = Process.Start(start)!;
            try
            {
                Check(await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)) == "ready",
                    "The owned cleanup test process did not start.");
                using var cancellation = new CancellationTokenSource();
                using var registration = cancellation.Token.Register(() => VideoService.Stop(child,
                    _ => throw new System.ComponentModel.Win32Exception(5)));
                cancellation.Cancel();
                Check(cancellation.IsCancellationRequested && VideoService.LastCleanupWarning is not null,
                    "Denied termination did not complete cancellation or retain a diagnostic warning.");
                VideoService.Stop(child, static process => process.Kill());
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                VideoService.Stop(child, _ => throw new Exception("Exited processes must not be terminated again."));
                using var unstarted = new Process();
                VideoService.Stop(unstarted, _ => throw new Exception("Unstarted processes must not be terminated."));
            }
            finally
            {
                if (!child.HasExited)
                {
                    child.Kill();
                    await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                }
            }
        });
        Test("Diagnostics pressure classification handles missing data and the high-load threshold", () =>
        {
            Check(RuntimeDiagnostics.DescribePressure(0, 0) == "Unavailable", "Missing pressure data was treated as low pressure.");
            Check(RuntimeDiagnostics.DescribePressure(50, 100).StartsWith("Normal", StringComparison.Ordinal),
                "Pressure below the high-load threshold was reported as high.");
            Check(RuntimeDiagnostics.DescribePressure(100, 100).StartsWith("HIGH", StringComparison.Ordinal)
                && RuntimeDiagnostics.DescribePressure(120, 100).StartsWith("HIGH", StringComparison.Ordinal),
                "Pressure at or above the threshold was not reported as high.");
        });
        Test("Diagnostics history stays bounded, chronological, and expires samples after delayed ticks", () =>
        {
            var history = new DiagnosticsHistory();
            for (int i = 0; i <= 2 * DiagnosticsHistory.DurationSeconds; i++)
                history.Add(new RuntimeSample
                {
                    Timestamp = i * Stopwatch.Frequency,
                    ManagedBytes = i,
                    Gpu = new GpuSnapshot { ProcessDedicatedBytes = i }
                });
            Check(history.Count == DiagnosticsHistory.Capacity, "Diagnostics history grew without a bound or lost recent samples.");
            for (int i = 0; i < history.Count; i++)
                Check(history[i].ManagedBytes == DiagnosticsHistory.DurationSeconds + i
                    && history[i].Gpu?.ProcessDedicatedBytes == history[i].ManagedBytes, "Runtime/GPU history wrapped in the wrong order.");
            long resumed = (3 * DiagnosticsHistory.DurationSeconds + 1) * Stopwatch.Frequency;
            history.Add(new RuntimeSample { Timestamp = resumed });
            Check(history.Count == 1 && history[0].Timestamp == resumed, "Delayed sampling kept values outside the five-minute window.");
        });
        Test("Rendering hardware summary explains FP64 GPU, video-only GPU, and CPU-only core counts", () =>
        {
            var fullGpu = HardwareCapabilities.Describe(new HardwareProbeResult(
                "NVIDIA GeForce RTX 4080", 16UL * 1024 * 1024 * 1024, true, 16));
            Check(fullGpu.Mode == HardwareAccelerationMode.GpuFullFp64
                && fullGpu.Title == "GPU: NVIDIA GeForce RTX 4080 (16 GB VRAM)"
                && fullGpu.Details.Contains("HW (GPU DirectX 11 FP64") && fullGpu.Details.Contains("HW (GPU D3D11VA)")
                && fullGpu.Details.Contains("HW (GPU NVENC") && fullGpu.Details.Contains("SW (CPU, 16 cores)"),
                $"Unexpected full-GPU summary: {fullGpu.Title} | {fullGpu.Details}");

            var videoOnlyGpu = HardwareCapabilities.Describe(new HardwareProbeResult(
                "Qualcomm(R) Adreno(TM) X1-85 GPU", 128UL * 1024 * 1024, false, 12));
            Check(videoOnlyGpu.Mode == HardwareAccelerationMode.GpuVideoOnly
                && videoOnlyGpu.Title == "GPU: Qualcomm(R) Adreno(TM) X1-85 GPU"
                && !videoOnlyGpu.Title.Contains("VRAM")
                && videoOnlyGpu.Details.Contains("HW (GPU D3D11VA)") && videoOnlyGpu.Details.Contains("lacks strict FP64")
                && videoOnlyGpu.Details.Contains("SW (CPU, 12 cores)"),
                $"Unexpected video-only GPU summary: {videoOnlyGpu.Title} | {videoOnlyGpu.Details}");

            var cpuOnly = HardwareCapabilities.Describe(new HardwareProbeResult(null, 0, false, 8));
            Check(cpuOnly.Mode == HardwareAccelerationMode.CpuOnly
                && cpuOnly.Title == "CPU only (8 logical cores)"
                && cpuOnly.Details.Contains("no compatible hardware GPU") && cpuOnly.Details.Contains("SW (CPU, 8 cores)"),
                $"Unexpected CPU-only summary: {cpuOnly.Title} | {cpuOnly.Details}");

            var singleCore = HardwareCapabilities.Describe(new HardwareProbeResult(null, 0, false, 1));
            Check(singleCore.Title == "CPU only (1 logical core)" && singleCore.Details.Contains("SW (CPU, 1 core)"),
                $"Unexpected singular core wording: {singleCore.Title} | {singleCore.Details}");

            var live = HardwareCapabilities.Detect();
            Check(!string.IsNullOrWhiteSpace(live.Title) && !string.IsNullOrWhiteSpace(live.Details)
                && live.Probe.LogicalCores == Environment.ProcessorCount,
                $"Live hardware probe returned incomplete data: {live.Title} | {live.Details}");
            Console.WriteLine($"Live hardware probe: {live.Title} | {live.Details}");
        });
        Test("Diagnostics CPU calculations handle process core scaling, system idle subtraction, and edge cases", () =>
        {
            var (percent, cores) = RuntimeDiagnostics.ComputeProcessCpu(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(12), 1.0, 8);
            Check(Math.Abs(percent - 25.0) < 0.001 && Math.Abs(cores - 2.0) < 0.001,
                $"Unexpected process CPU calculation: {percent:F2}% / {cores:F2} cores.");
            var (clampedPercent, clampedCores) = RuntimeDiagnostics.ComputeProcessCpu(TimeSpan.Zero, TimeSpan.FromSeconds(20), 1.0, 4);
            Check(Math.Abs(clampedPercent - 100.0) < 0.001 && Math.Abs(clampedCores - 4.0) < 0.001,
                "Process CPU was not clamped to logical core count.");
            Check(RuntimeDiagnostics.ComputeProcessCpu(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(4), 1.0, 4) == (0, 0)
                && RuntimeDiagnostics.ComputeProcessCpu(TimeSpan.Zero, TimeSpan.FromSeconds(1), 0, 4) == (0, 0),
                "Negative delta or zero elapsed time did not clamp to zero.");

            // Kernel time from Win32 GetSystemTimes includes idle time: total = deltaKernel (700) + deltaUser (300) = 1000, busy = 1000 - 400 = 600 => 60%.
            double? systemPercent = RuntimeDiagnostics.ComputeSystemCpuPercent(1000, 2000, 500, 1400, 2700, 800);
            Check(systemPercent is double sys && Math.Abs(sys - 60.0) < 0.001,
                $"Unexpected system CPU calculation: {systemPercent}.");
            Check(RuntimeDiagnostics.ComputeSystemCpuPercent(100, 100, 100, 100, 100, 100) == 0,
                "Zero total system time did not produce 0%.");
            Check(RuntimeDiagnostics.ComputeSystemCpuPercent(200, 200, 200, 100, 200, 200) is null,
                "Regressing system time counters did not return null.");
        });
        Test("Diagnostics samples GC collection and CPU deltas without treating the first sample as an event", () =>
        {
            using var diagnostics = new RuntimeDiagnostics();
            string firstText = diagnostics.Sample();
            var first = diagnostics.Latest;
            Check(first.AllocationMiBPerSecond is null && first.PauseMilliseconds is null
                && first.ProcessCpuPercent is null && first.ProcessActiveCores is null && first.SystemCpuPercent is null
                && first.Gen0Collections == 0 && first.Gen1Collections == 0 && first.Gen2Collections == 0
                && firstText.Contains("SeaClear CPU:         Collecting baseline")
                && diagnostics.CpuSummary.Contains("collecting baseline"),
                "The first graph sample invented rates, CPU percentages, or historical GC events.");
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
            Thread.Sleep(25);
            string secondText = diagnostics.Sample();
            var second = diagnostics.Latest;
            Check(second.Timestamp > first.Timestamp && second.Gen2Collections >= 1
                && second.Gen0Collections >= second.Gen2Collections
                && second.AllocationMiBPerSecond >= 0 && second.PauseMilliseconds >= 0
                && second.ProcessCpuPercent is >= 0 and <= 100
                && second.ProcessActiveCores is >= 0
                && second.SystemCpuPercent is >= 0 and <= 100
                && secondText.Contains("Logical processors:") && secondText.Contains("Total CPU time:")
                && secondText.Contains("System CPU:") && !secondText.Contains("Collecting baseline")
                && second.CommittedBytes > 0 && second.LargeObjectBytes is not null && second.PinnedObjectBytes is not null,
                "The graph did not capture collection events, CPU percentages, interval rates, or available GC heap counters.");
        });
        Test("Diagnostics graphs render CPU, runtime and GPU memory, utilization, engine activity and GC events", () =>
        {
            var history = new DiagnosticsHistory();
            for (int i = 0; i < 2; i++)
                history.Add(new RuntimeSample
                {
                    Timestamp = i * Stopwatch.Frequency,
                    ProcessCpuPercent = 20,
                    SystemCpuPercent = 80,
                    WorkingSetBytes = 100 * 1048576,
                    PrivateBytes = 80 * 1048576,
                    ManagedBytes = 60 * 1048576,
                    CommittedBytes = 40 * 1048576,
                    LargeObjectBytes = 20 * 1048576,
                    PinnedObjectBytes = 10 * 1048576,
                    AllocationMiBPerSecond = i == 0 ? null : 10,
                    Gen0Collections = 3,
                    Gen1Collections = 2,
                    Gen2Collections = 1,
                    Gpu = new GpuSnapshot
                    {
                        ProcessDedicatedBytes = 10 * 1048576,
                        ProcessSharedBytes = 20 * 1048576,
                        SystemDedicatedBytes = 30 * 1048576,
                        SystemSharedBytes = 40 * 1048576,
                        ProcessEngines = new GpuEngineStatistics(20, 1, new Dictionary<string, double>()),
                        SystemEngines = new GpuEngineStatistics(80, 7, new Dictionary<string, double>
                        {
                            ["3D"] = 10,
                            ["Compute_0"] = 20,
                            ["Compute_1"] = 30,
                            ["Copy"] = 40,
                            ["VideoDecode"] = 50,
                            ["VideoEncode"] = 60,
                            ["VideoProcessing"] = 80
                        })
                    }
                });
            foreach (var kind in Enum.GetValues<DiagnosticsGraphKind>())
            {
                var graph = new DiagnosticsGraph { History = history, Kind = kind };
                graph.Measure(new Size(400, 140));
                graph.Arrange(new Rect(0, 0, 400, 140));
                var bitmap = new RenderTargetBitmap(400, 140, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(graph);
                byte[] pixels = new byte[400 * 140 * 4];
                bitmap.CopyPixels(pixels, 400 * 4, 0);
                bool hasSeries = false;
                for (int i = 0; i < pixels.Length; i += 4)
                    hasSeries |= pixels[i] > pixels[i + 1] + 40 && pixels[i + 1] > pixels[i + 2] + 40;
                Check(hasSeries, $"{kind} graph drew only its labels/background, not sample data.");
                int expectedSeries = kind switch
                {
                    DiagnosticsGraphKind.Memory or DiagnosticsGraphKind.GpuEngines => 6,
                    DiagnosticsGraphKind.GpuMemory => 4,
                    DiagnosticsGraphKind.CpuUtilization or DiagnosticsGraphKind.GpuUtilization => 2,
                    _ => 0
                };
                foreach (string color in new[] { "#61A8FF", "#B697FF", "#55DD98", "#F6C761", "#FF6A75", "#4DDCC3" }.Take(expectedSeries))
                {
                    var expected = (Color)ColorConverter.ConvertFromString(color);
                    bool found = false;
                    for (int i = 0; i < pixels.Length; i += 4)
                        found |= pixels[i] == expected.B && pixels[i + 1] == expected.G && pixels[i + 2] == expected.R;
                    Check(found, $"{kind} graph omitted the {color} series.");
                }
                if (kind is DiagnosticsGraphKind.CpuUtilization or DiagnosticsGraphKind.GpuUtilization or DiagnosticsGraphKind.GpuEngines)
                {
                    int y = kind is DiagnosticsGraphKind.CpuUtilization or DiagnosticsGraphKind.GpuUtilization ? 30 : 85;
                    var expected = (Color)ColorConverter.ConvertFromString("#B697FF");
                    var points = Enumerable.Range(0, pixels.Length / 4).Where(pixel =>
                    {
                        int offset = pixel * 4;
                        return pixels[offset] == expected.B && pixels[offset + 1] == expected.G && pixels[offset + 2] == expected.R;
                    }).Select(pixel => (X: pixel % 400, Y: pixel / 400)).ToArray();
                    Check(points.Any(point => point.X >= 385 && Math.Abs(point.Y - y) <= 2),
                        $"{kind} did not use a fixed 0-100% scale or the expected series value: {string.Join(", ", points.Take(8))}.");
                }
            }
        });
        Test("CPU and GPU graphs leave missing samples as gaps instead of connecting them or drawing zero usage", () =>
        {
            foreach (var kind in new[] { DiagnosticsGraphKind.CpuUtilization, DiagnosticsGraphKind.GpuMemory, DiagnosticsGraphKind.GpuUtilization, DiagnosticsGraphKind.GpuEngines })
            {
                var history = new DiagnosticsHistory();
                for (int i = 0; i < 5; i++)
                    history.Add(new RuntimeSample
                    {
                        Timestamp = i * 60 * Stopwatch.Frequency,
                        ProcessCpuPercent = i == 2 ? null : 20,
                        SystemCpuPercent = i == 2 ? null : 80,
                        Gpu = i == 2 ? null : new GpuSnapshot
                        {
                            ProcessDedicatedBytes = 20 * 1048576,
                            ProcessEngines = new GpuEngineStatistics(20, 1, new Dictionary<string, double>()),
                            SystemEngines = new GpuEngineStatistics(80, 1, new Dictionary<string, double> { ["3D"] = 20 })
                        }
                    });
                byte[] Render(DiagnosticsHistory samples)
                {
                    var graph = new DiagnosticsGraph { History = samples, Kind = kind };
                    graph.Measure(new Size(400, 140));
                    graph.Arrange(new Rect(0, 0, 400, 140));
                    var bitmap = new RenderTargetBitmap(400, 140, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(graph);
                    return ReadPixels(bitmap);
                }
                bool Colored(byte[] pixels, int x) => Enumerable.Range(8, 112).Any(y =>
                {
                    int offset = (y * 400 + x) * 4;
                    return pixels[offset] > pixels[offset + 1] + 40 && pixels[offset + 1] > pixels[offset + 2] + 40;
                });
                var rendered = Render(history);
                Check(Colored(rendered, 160) && !Colored(rendered, 258) && Colored(rendered, 350),
                    $"{kind} bridged a missing sample or failed to resume after it.");
                var unavailable = new DiagnosticsHistory();
                unavailable.Add(new RuntimeSample { Timestamp = Stopwatch.Frequency });
                rendered = Render(unavailable);
                Check(!Enumerable.Range(64, 325).Any(x => Colored(rendered, x)),
                    $"{kind} drew unavailable counters as a zero-usage line.");
            }
        });
        await TestAsync("Alt+D diagnostics routes from editing controls, refreshes, and stops when closed", async () =>
        {
            var window = new MainWindow();
            window.Show();
            try
            {
                await window.Editor.LoadAsync(CreateFixture("diagnostics.png", 16, 16));
                await WaitForPreview(window.Editor);
                var adjustment = FindVisuals<AdjustmentControl>(window).Single(control => control.Label == "Warmth");
                var field = FindVisuals<Slider>(adjustment).Single();
                field.Focus();
                var binding = window.InputBindings.OfType<System.Windows.Input.KeyBinding>().Single(key =>
                    key.Key == System.Windows.Input.Key.D && key.Modifiers == System.Windows.Input.ModifierKeys.Alt);
                var command = (System.Windows.Input.RoutedCommand)binding.Command;
                Check(command.CanExecute(null, field), "Diagnostics cannot open from an editing control.");
                command.Execute(null, field);
                var diagnostics = Application.Current.Windows.OfType<DiagnosticsWindow>().Single();
                Check(diagnostics.Owner == window && window.IsEnabled && diagnostics.IsSampling,
                    "Diagnostics is not a live modeless owned window.");
                await diagnostics.HardwareDetectionTask.WaitAsync(TimeSpan.FromSeconds(5));
                var hardware = await HardwareCapabilities.DetectAsync();
                var hardwarePanel = (Border)diagnostics.FindName("RenderingDetailsPanel");
                var hardwareTitle = (TextBlock)diagnostics.FindName("RenderingHardwareTitle");
                var hardwareDetails = (TextBlock)diagnostics.FindName("RenderingHardwareDetails");
                Check(hardwarePanel.IsVisible && hardwareTitle.Text == hardware.Title && hardwareDetails.Text == hardware.Details
                    && window.FindName("StartupHardwareTrigger") is null && window.FindName("StartupHardwarePopup") is null,
                    "Technical rendering details did not move from the welcome screen into Alt+D diagnostics.");
                var measuredChanges = (Border)diagnostics.FindName("MeasuredChangesPanel");
                Check(measuredChanges.IsVisible
                    && !FindVisuals<Expander>(window).Any(control => Equals(control.Header, "Measured changes (0-255)")),
                    "Measured changes should be available only in diagnostics, not the adjustment pane.");
                foreach (double exposure in new[] { 0.0, -1.0 })
                {
                    window.Editor.Exposure = exposure;
                    await WaitForPreview(window.Editor);
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    Check(((TextBlock)diagnostics.FindName("RedChangeSummary")).Text == window.Editor.ImageChange.Red.Summary
                        && ((TextBlock)diagnostics.FindName("GreenChangeSummary")).Text == window.Editor.ImageChange.Green.Summary
                        && ((TextBlock)diagnostics.FindName("BlueChangeSummary")).Text == window.Editor.ImageChange.Blue.Summary,
                        "Diagnostics did not keep measured channel changes synchronized with the edited preview.");
                }
                var text = (TextBox)diagnostics.FindName("DiagnosticsText");
                var cpuGraph = (DiagnosticsGraph)diagnostics.FindName("CpuUtilizationGraph");
                var memoryGraph = (DiagnosticsGraph)diagnostics.FindName("MemoryGraph");
                var allocationGraph = (DiagnosticsGraph)diagnostics.FindName("AllocationGraph");
                var collectionGraph = (DiagnosticsGraph)diagnostics.FindName("CollectionGraph");
                var gpuGraphs = new[] { "GpuMemoryGraph", "GpuUtilizationGraph", "GpuEnginesGraph" }
                    .Select(name => (DiagnosticsGraph)diagnostics.FindName(name)).ToArray();
                Check(ReferenceEquals(cpuGraph.History, diagnostics.History)
                    && ReferenceEquals(memoryGraph.History, diagnostics.History)
                    && ReferenceEquals(allocationGraph.History, diagnostics.History)
                    && ReferenceEquals(collectionGraph.History, diagnostics.History)
                    && gpuGraphs.All(graph => ReferenceEquals(graph.History, diagnostics.History)) && diagnostics.History.Count == 1,
                    "Diagnostics graphs are not sharing the initial sample.");
                var cpuSummary = (TextBlock)diagnostics.FindName("CpuSummary");
                Check(text.IsReadOnly && !text.IsUndoEnabled && text.Text.Contains("CPU")
                    && text.Text.Contains("Logical processors:") && text.Text.Contains("SeaClear CPU:")
                    && text.Text.Contains("System CPU:") && text.Text.Contains("Total CPU time:")
                    && text.Text.Contains("PROCESS MEMORY")
                    && text.Text.Contains("Managed heap estimate") && text.Text.Contains("MEMORY PRESSURE")
                    && text.Text.Contains("Collections Gen 0/1/2") && text.Text.Contains("Total GC pause")
                    && text.Text.Contains("PLAYBACK STAGE TIMINGS") && text.Text.Contains("GPU (ALL ADAPTERS)")
                    && text.Text.Contains("GPU threads:") && text.Text.Contains("Process threads:")
                    && cpuSummary.Text.Contains("CPU | SeaClear:")
                    && ((TextBlock)diagnostics.FindName("GpuSummary")).Text.Contains("SeaClear:"),
                    "The diagnostics panel is missing CPU, memory, pressure, GC or GPU counters.");
                string first = text.Text;
                text.Select(0, 7);
                var timer = Stopwatch.StartNew();
                while (text.Text == first && timer.Elapsed < TimeSpan.FromSeconds(5))
                    await Task.Delay(30);
                Check(text.Text != first && text.Text.Contains("MiB/s") && !text.Text.Contains("Collecting baseline")
                    && cpuSummary.Text.Contains("%") && text.SelectionStart == 0 && text.SelectionLength == 7,
                    "Diagnostics did not refresh its CPU/allocation rates or preserve text selection.");
                Check(diagnostics.History.Count >= 2 && diagnostics.History[diagnostics.History.Count - 1].ProcessCpuPercent is >= 0 and <= 100
                    && diagnostics.History[diagnostics.History.Count - 1].SystemCpuPercent is >= 0 and <= 100
                    && ((TextBlock)diagnostics.FindName("CollectionSummary")).Text.Contains("Gen 2"),
                    "The live graphs did not advance CPU and GC samples alongside the text counters.");
                await WaitUntil(() => Enumerable.Range(0, diagnostics.History.Count).Any(index => diagnostics.History[index].Gpu is not null),
                    "GPU samples were not included in the live history.");
                diagnostics.Width = diagnostics.MinWidth;
                diagnostics.Height = diagnostics.MinHeight;
                diagnostics.UpdateLayout();
                var graphScroller = (ScrollViewer)diagnostics.FindName("GraphScroller");
                Check(hardwarePanel.IsVisible && hardwareDetails.TextWrapping == TextWrapping.Wrap
                    && hardwarePanel.ActualWidth <= graphScroller.ViewportWidth
                    && hardwarePanel.TranslatePoint(new Point(), diagnostics).Y < cpuGraph.TranslatePoint(new Point(), diagnostics).Y,
                    "Technical rendering details were clipped horizontally or not above the diagnostics graphs.");
                graphScroller.ScrollToEnd();
                diagnostics.UpdateLayout();
                Check(graphScroller.ScrollableHeight > 0 && graphScroller.ViewportWidth >= graphScroller.ExtentWidth
                    && gpuGraphs.All(graph => graph.ActualWidth >= 200 && graph.ActualHeight >= 40)
                    && gpuGraphs[0].TranslatePoint(new Point(), diagnostics).X > memoryGraph.TranslatePoint(new Point(), diagnostics).X,
                    "The GPU graphs were clipped or unreadable at the dialog's minimum size.");
                var closeBinding = diagnostics.InputBindings.OfType<System.Windows.Input.KeyBinding>().Single(key =>
                    key.Key == System.Windows.Input.Key.D && key.Modifiers == System.Windows.Input.ModifierKeys.Alt);
                ((System.Windows.Input.RoutedCommand)closeBinding.Command).Execute(null, text);
                Check(!diagnostics.IsVisible && !diagnostics.IsSampling, "Closing diagnostics left its sampling timer running.");
                await diagnostics.GpuSamplingCompletion.WaitAsync(TimeSpan.FromSeconds(10));
                string closed = text.Text;
                int closedSamples = diagnostics.History.Count;
                await Task.Delay(1100);
                Check(text.Text == closed && diagnostics.History.Count == closedSamples, "A closed diagnostics panel continued sampling.");
                command.Execute(null, field);
                var reopened = Application.Current.Windows.OfType<DiagnosticsWindow>().Single();
                Check(!ReferenceEquals(reopened, diagnostics) && reopened.IsSampling && reopened.History.Count == 1,
                    "Diagnostics could not reopen with a fresh bounded history.");
                var escape = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(reopened), Environment.TickCount, System.Windows.Input.Key.Escape)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
                reopened.RaiseEvent(escape);
                Check(escape.Handled && !reopened.IsVisible && !reopened.IsSampling, "Escape did not close and stop diagnostics.");
                await reopened.GpuSamplingCompletion.WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally { window.Close(); }
        });
        await TestAsync("Closing the editor also closes diagnostics and releases its sampler", async () =>
        {
            var window = new MainWindow();
            window.Show();
            try
            {
                MainWindow.DiagnosticsCommand.Execute(null, window);
                var diagnostics = Application.Current.Windows.OfType<DiagnosticsWindow>().Single();
                window.Close();
                await Task.Delay(30);
                Check(!diagnostics.IsVisible && !diagnostics.IsSampling,
                    "Closing the diagnostics owner left a window or sampling timer alive.");
                await diagnostics.GpuSamplingCompletion.WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                if (window.IsVisible)
                    window.Close();
            }
        });
    }

    private static void RunCoreTests()
    {
        RunReferenceColorCoreTests();
        Test("Lift shadows smooths dark color speckles without lifting black, highlights or transparent neighbors", () =>
        {
            var lift = CorrectionSettings.Neutral with { LiftShadows = 1 };
            byte[] input = [0, 0, 0, 255, 40, 40, 40, 255, 40, 40, 50, 83, 40, 40, 40, 255, 230, 190, 160, 255];
            var output = ColorProcessor.Process(input, 5, 1, lift);
            Check(output[4] > 40 && output[8] > 40 && output[10] - output[8] < 10 && output[11] == 83
                && output.AsSpan(0, 4).SequenceEqual(input.AsSpan(0, 4)) && output.AsSpan(16).SequenceEqual(input.AsSpan(16)),
                "Shadow smoothing lost alpha, dark detail or highlight protection.");
            var transparent = ColorProcessor.Process([40, 40, 50, 0, 40, 40, 40, 255], 1, 2, lift);
            Check(transparent[4] == transparent[6] && transparent[3] == 0, "Invisible color bled into a shadow.");
            Check(ColorProcessor.Process(input, 5, 1, lift with { Amount = 0 }).SequenceEqual(input),
                "Correction amount zero failed to bypass shadow lift.");
            var bright = CorrectionSettings.Neutral with { Exposure = 1, Amount = 0.25 };
            var originalBlend = ColorProcessor.Process(input, 5, 1, bright);
            var liftedBlend = ColorProcessor.Process(input, 5, 1, bright with { LiftShadows = 1 });
            Check(liftedBlend[4] > originalBlend[4] && originalBlend.AsSpan(16).SequenceEqual(liftedBlend.AsSpan(16)),
                "Lifting shadows at a reduced Correction amount changed highlights or lost shadow detail.");
            var timeline = new CorrectionTimeline([new(0, CorrectionSettings.Neutral), new(2, lift)]);
            var middle = timeline.Evaluate(1, lift);
            var partial = ColorProcessor.Process(input, 5, 1, middle);
            Check(middle.LiftShadows == 0.5 && partial[4] > 40 && partial[4] < output[4], "Shadow keyframes did not blend.");
            Throws<ArgumentOutOfRangeException>(() => (lift with { LiftShadows = double.NaN }).Validate());
        });
        Test("New clipping is channel-specific and excludes source limits and transparent pixels", () =>
        {
            byte[] source = [255, 0, 25, 255, 255, 120, 30, 255, 22, 20, 0, 255, 42, 25, 33, 127, 15, 44, 75, 0];
            byte[] edited = [255, 0, 40, 255, 255, 255, 30, 255, 0, 20, 0, 255, 0, 255, 33, 127, 0, 255, 75, 0];
            byte[] mask = new byte[source.Length];
            ClippingOverlay.Mark(source, edited, mask, protectHighlights: false);
            Check(mask[3] == 0 && mask[6] == 255 && mask[4] == 0 && mask[8] == 255 && mask[10] == 0
                && mask[12] == 0 && mask[13] == 0 && mask[14] == 255 && mask[15] == 127 && mask[19] == 0,
                "Clipping overlay did not distinguish highlights and shadows or prioritize highlights at mixed limits.");
        });
        Test("High exposure warns before hard clipping and respects the protected white level", () =>
        {
            byte[] source = [100, 120, 130, 127, 200, 200, 200, 255, 250, 255, 170, 255, 10, 20, 30, 0];
            byte[] edited = [238, 247, 250, 127, 238, 246, 249, 255, 250, 248, 170, 255, 250, 250, 250, 0];
            byte[] mask = new byte[source.Length];
            ClippingOverlay.Mark(source, edited, mask, protectHighlights: true);
            Check(mask.AsSpan(0, 8).SequenceEqual(new byte[] { 0, 170, 255, 127, 0, 170, 255, 255 })
                && mask[11] == 0 && mask[15] == 0, "Protected highlights were missed or unchanged or invisible highlights warned.");
            ClippingOverlay.Mark(source, edited, mask, protectHighlights: false);
            Check(mask[3] == 127 && mask[7] == 0, "Unprotected highlights did not warn at 250.");
            var settings = CorrectionSettings.Neutral with { ProtectHighlights = true };
            byte[] white = ColorProcessor.Process([255, 255, 255, 255], 1, 1, settings);
            ClippingOverlay.Mark([200, 200, 200, 255], white, mask, protectHighlights: true);
            Check(mask[3] == 0, "Normally protected white warned about excess exposure.");
        });
        Test("Neutral correction is byte-exact and non-mutating", () =>
        {
            var bytes = Enumerable.Range(0, 256).SelectMany(i => new byte[] { (byte)i, (byte)(255 - i), (byte)((i * 3) % 256), (byte)i }).ToArray();
            byte[] copy = (byte[])bytes.Clone();
            var output = ColorProcessor.Process(bytes, 256, 1, CorrectionSettings.Neutral);
            Check(output.SequenceEqual(bytes), "Neutral settings changed pixels.");
            Check(bytes.SequenceEqual(copy) && !ReferenceEquals(output, bytes), "Source was modified or reused.");
        });
        Test("Depth restores warm-channel balance with bounded output", () =>
        {
            byte[] input = [170, 140, 65, 255];
            var shallow = ColorProcessor.Process(input, 1, 1, CorrectionSettings.Neutral with { Strength = 1, DepthMeters = 0, DistanceMeters = 0 });
            var deep = ColorProcessor.Process(input, 1, 1, CorrectionSettings.Neutral with { Strength = 1, DepthMeters = 30 });
            Check(deep[2] > shallow[2] && deep[0] < shallow[0], "Depth did not warm the image.");
        });
        Test("Strobe reduces depth correction", () =>
        {
            byte[] input = [170, 140, 65, 255];
            var settings = CorrectionSettings.Neutral with { Strength = 1, DepthMeters = 30, DistanceMeters = 0 };
            var natural = ColorProcessor.Process(input, 1, 1, settings);
            var lit = ColorProcessor.Process(input, 1, 1, settings with { ArtificialLight = 1 });
            Check(natural[2] > lit[2] && lit.SequenceEqual(input), "Strobe mix did not suppress depth compensation.");
        });
        Test("Subject distance contributes with strobe", () =>
        {
            byte[] input = [170, 140, 65, 255];
            var settings = CorrectionSettings.Neutral with { Strength = 1, ArtificialLight = 1, DistanceMeters = 0 };
            var close = ColorProcessor.Process(input, 1, 1, settings);
            var distant = ColorProcessor.Process(input, 1, 1, settings with { DistanceMeters = 10 });
            Check(distant[2] > close[2], "Subject distance did not affect correction.");
        });
        Test("Green water removes more green than blue-water mode", () =>
        {
            byte[] input = [140, 170, 65, 255];
            var settings = CorrectionSettings.Neutral with { Strength = 1, DepthMeters = 25 };
            var blue = ColorProcessor.Process(input, 1, 1, settings);
            var green = ColorProcessor.Process(input, 1, 1, settings with { Water = WaterType.Green });
            Check((double)green[1] / green[2] < (double)blue[1] / blue[2], "Green cast was not reduced.");
        });
        Test("Alpha survives correction and black stays black", () =>
        {
            byte[] input = [0, 0, 0, 37, 255, 255, 255, 198];
            var output = ColorProcessor.Process(input, 2, 1, new());
            Check(output[3] == 37 && output[7] == 198, "Alpha was changed.");
            Check(output[0] == 0 && output[1] == 0 && output[2] == 0, "Black gained fabricated color.");
        });
        Test("Exposure and desaturation operate in linear light", () =>
        {
            byte[] input = [90, 120, 60, 255];
            var bright = ColorProcessor.Process(input, 1, 1, CorrectionSettings.Neutral with { Exposure = 1 });
            Check(bright[0] > input[0] && bright[1] > input[1] && bright[2] > input[2], "Exposure did not brighten all channels.");
            var gray = ColorProcessor.Process(input, 1, 1, CorrectionSettings.Neutral with { Saturation = -1 });
            Check(gray[0] == gray[1] && gray[1] == gray[2], "Desaturation is not gray.");
        });
        Test("RGB gains change only their own channel, preserve alpha, and use linear light", () =>
        {
            byte[] input = Enumerable.Range(0, 256)
                .SelectMany(i => new byte[] { (byte)i, (byte)(255 - i), (byte)((i * 3) % 256), (byte)i }).ToArray();
            byte[] original = (byte[])input.Clone();
            for (int channel = 0; channel < 3; channel++)
                foreach (double gain in new[] { 0, 0.5, 2.0 })
                {
                    var settings = channel switch
                    {
                        0 => CorrectionSettings.Neutral with { RedGain = gain },
                        1 => CorrectionSettings.Neutral with { GreenGain = gain },
                        _ => CorrectionSettings.Neutral with { BlueGain = gain }
                    };
                    byte[] output = ColorProcessor.Process(input, 256, 1, settings);
                    for (int i = 0; i < input.Length; i++)
                    {
                        if (i % 4 != 2 - channel)
                            Check(output[i] == input[i], "A channel gain changed another channel or alpha.");
                        else
                            Check(gain == 0 ? output[i] == 0 : gain < 1 ? output[i] <= input[i] : output[i] >= input[i],
                                "Channel gain was ignored or changed in the wrong direction.");
                    }
                }
            Check(input.SequenceEqual(original), "Channel adjustments modified the source.");
            Check(ColorProcessor.Process([128, 128, 128, 37], 1, 1,
                CorrectionSettings.Neutral with { RedGain = 0.5 }).SequenceEqual(new byte[] { 128, 128, 92, 37 }),
                "The gain was not applied in linear light.");
            var graded = new CorrectionSettings { Exposure = 1, Contrast = -0.5, Saturation = 0.7 };
            byte[] before = ColorProcessor.Process(input, 256, 1, graded);
            byte[] after = ColorProcessor.Process(input, 256, 1, graded with { GreenGain = 0 });
            Check(Enumerable.Range(0, input.Length).All(i => i % 4 == 1 ? after[i] == 0 : before[i] == after[i]),
                "Grading renormalized a channel gain or prevented zero from removing a channel.");
        });
        Test("RGB luminosity independently lifts and lowers channels without changing source or alpha", () =>
        {
            byte[] input = Enumerable.Range(0, 256)
                .SelectMany(i => new byte[] { (byte)i, (byte)(255 - i), (byte)((i * 3) % 256), (byte)i }).ToArray();
            byte[] original = (byte[])input.Clone();
            for (int channel = 0; channel < 3; channel++)
                foreach (double offset in new[] { -1, -0.1, 0.1, 1.0 })
                {
                    var settings = channel switch
                    {
                        0 => CorrectionSettings.Neutral with { RedLuminosity = offset },
                        1 => CorrectionSettings.Neutral with { GreenLuminosity = offset },
                        _ => CorrectionSettings.Neutral with { BlueLuminosity = offset }
                    };
                    byte[] output = ColorProcessor.Process(input, 256, 1, settings);
                    for (int i = 0; i < input.Length; i++)
                        Check(i % 4 != 2 - channel ? output[i] == input[i]
                            : offset < 0 ? output[i] <= input[i] : output[i] >= input[i],
                            "Luminosity changed another channel, alpha, or brightness in the wrong direction.");
                }
            Check(input.SequenceEqual(original), "Luminosity modified the source.");
            Check(ColorProcessor.Process([0, 0, 0, 37, 255, 255, 255, 198], 2, 1,
                CorrectionSettings.Neutral with { RedLuminosity = 0.25, GreenLuminosity = -1, BlueLuminosity = 1 })
                .SequenceEqual(new byte[] { 255, 0, 137, 37, 255, 0, 255, 198 }),
                "Luminosity did not lift black in linear light or clamp its endpoints.");
            Check(ColorProcessor.Process([0, 0, 0, 37], 1, 1,
                CorrectionSettings.Neutral with { RedGain = 0, RedLuminosity = 0.25 })
                .SequenceEqual(new byte[] { 0, 0, 137, 37 }), "Luminosity was applied before gain.");
            var graded = new CorrectionSettings { Exposure = 1, Contrast = -0.5, Saturation = 0.7 };
            byte[] before = ColorProcessor.Process(input, 256, 1, graded);
            byte[] after = ColorProcessor.Process(input, 256, 1, graded with { GreenLuminosity = -1 });
            Check(Enumerable.Range(0, input.Length).All(i => i % 4 == 1 ? after[i] <= before[i] : before[i] == after[i]),
                "Grading renormalized a channel luminosity adjustment.");
        });
        Test("Auto RGB restores graded highlight detail and aligns unclipped channel peaks", () =>
        {
            byte[] input = Enumerable.Range(0, 256).SelectMany(i => new byte[]
            {
                (byte)(80 + i / 2), (byte)(100 + i / 3), (byte)(70 + i / 2), (byte)(i % 2 == 0 ? 37 : 255)
            }).ToArray();
            byte[] original = (byte[])input.Clone();
            var settings = new CorrectionSettings
            {
                DepthMeters = 30,
                DistanceMeters = 8,
                Strength = 0.9,
                Exposure = 3,
                Contrast = 0.4,
                Warmth = 0.25,
                Tint = -0.2,
                Saturation = 0.4,
                Dehaze = 0.2,
                RedGain = 1.8,
                GreenGain = 0.7,
                BlueGain = 2,
                RedLuminosity = 0.25,
                GreenLuminosity = -0.1,
                BlueLuminosity = 1
            };
            byte[] clipped = ColorProcessor.Process(input, 256, 1, settings);
            Check(Enumerable.Range(0, 256).All(i => clipped[i * 4] == 255),
                "The highlight fixture did not exercise a completely clipped channel.");
            var fitted = ColorProcessor.AutoFitRgb(input, 256, 1, settings);
            fitted.Validate();
            byte[] output = ColorProcessor.Process(input, 256, 1, fitted);
            Check(fitted with
            {
                RedGain = settings.RedGain,
                GreenGain = settings.GreenGain,
                BlueGain = settings.BlueGain,
                RedLuminosity = settings.RedLuminosity,
                GreenLuminosity = settings.GreenLuminosity,
                BlueLuminosity = settings.BlueLuminosity,
                ProtectHighlights = settings.ProtectHighlights
            } == settings, "Auto RGB changed adjustments outside the channel controls.");
            for (int channel = 0; channel < 3; channel++)
            {
                var values = Enumerable.Range(0, 256).Select(i => output[i * 4 + channel]).ToArray();
                byte highlight = values.Order().ElementAt((int)Math.Ceiling(values.Length * 0.995) - 1);
                Check(highlight is >= 240 and <= 242 && values.Max() <= 242 && values.Distinct().Count() > 30,
                    "Auto RGB did not align highlights with headroom and recover their tonal differences.");
            }
            Check(input.SequenceEqual(original) && Enumerable.Range(0, 256).All(i => output[i * 4 + 3] == input[i * 4 + 3]),
                "Auto RGB modified the original or alpha.");
            var repeated = ColorProcessor.AutoFitRgb(input, 256, 1, fitted);
            Check(ColorProcessor.Process(input, 256, 1, repeated).SequenceEqual(output),
                "Repeating Auto RGB changed an already-fitted image.");
        });
        Test("Auto RGB aligns populated highlights despite bright outliers without dimming other channels to a gain-limited channel", () =>
        {
            byte[] pixels = Enumerable.Range(0, 4096)
                .SelectMany(i => i == 4095 ? new byte[] { 255, 255, 255, 255 } : new byte[] { 210, 180, 100, 255 }).ToArray();
            var settings = CorrectionSettings.Neutral with { Exposure = 2 };
            var fitted = ColorProcessor.AutoFitRgb(pixels, 64, 64, settings);
            byte[] output = ColorProcessor.Process(pixels, 64, 64, fitted);
            Check(fitted.ProtectHighlights && output[..3].Max() - output[..3].Min() <= 1
                && output[..3].Min() > 0 && output[^4..^1].Max() == 242,
                "Isolated bright pixels exceeded the peak ceiling or left populated highlights unaligned.");
            pixels = Enumerable.Repeat(new byte[] { 210, 180, 30, 255 }, 4096).SelectMany(pixel => pixel).ToArray();
            fitted = ColorProcessor.AutoFitRgb(pixels, 64, 64, settings);
            output = ColorProcessor.Process(pixels, 64, 64, fitted);
            Check(fitted.RedGain == 2 && output[0] == 242 && output[1] == 242 && output[2] is > 8 and < 242,
                "A weak red channel dimmed the other channels instead of respecting its own gain limit.");
        });
        Test("Auto RGB fits both ends, recovers crushed channel offsets, and preserves shadow detail and brightness", () =>
        {
            byte[] pixels = Enumerable.Range(0, 256).SelectMany(i => new byte[]
            {
                (byte)i, (byte)(i * 3 / 4), (byte)(i / 4), (byte)(i % 2 == 0 ? 37 : 255)
            }).ToArray();
            byte[] original = (byte[])pixels.Clone();
            var settings = CorrectionSettings.Neutral with
            {
                RedGain = 0.6,
                GreenGain = 1.4,
                BlueGain = 1.8,
                RedLuminosity = -0.2,
                GreenLuminosity = -0.15,
                BlueLuminosity = -0.1
            };
            byte[] before = ColorProcessor.Process(pixels, 256, 1, settings);
            Check(Enumerable.Range(0, 256).All(i => before[i * 4 + 2] == 0),
                "The shadow fixture did not exercise a completely crushed red channel.");
            var fitted = ColorProcessor.AutoFitRgb(pixels, 256, 1, settings);
            fitted.Validate();
            byte[] output = ColorProcessor.Process(pixels, 256, 1, fitted);
            for (int channel = 0; channel < 3; channel++)
            {
                byte[] values = Enumerable.Range(0, 256).Select(i => output[i * 4 + channel]).ToArray();
                Check(values.Min() == 8 && values.Max() <= 242 && values.Distinct().Count() > 40,
                    "Auto RGB left a channel on the black floor, clipped a highlight, or flattened recoverable shadow detail.");
            }
            Check(output[^4] == 242 && output[^3] == 242 && output[^2] > 50 && fitted.RedGain == 2,
                "The weak red channel still darkened the whole image or was not recovered within its gain limit.");
            Check(pixels.SequenceEqual(original) && Enumerable.Range(0, 256).All(i => output[i * 4 + 3] == pixels[i * 4 + 3]),
                "Shadow fitting modified the source or alpha.");
            Check(ColorProcessor.Process(pixels, 256, 1, ColorProcessor.AutoFitRgb(pixels, 256, 1, fitted)).SequenceEqual(output),
                "Repeating a shadow-protected fit drifted the image.");
        });
        Test("Auto RGB preserves cyan underwater footage when nearly all red samples are black", () =>
        {
            byte[] pixels = Enumerable.Range(0, 4096).SelectMany(i => new byte[]
            {
                (byte)(110 + i % 111), (byte)(90 + i % 101), (byte)(i == 4095 ? 20 : 0), 255
            }).ToArray();
            byte[] original = (byte[])pixels.Clone();
            var fitted = ColorProcessor.AutoFitRgb(pixels, 64, 64, CorrectionSettings.Neutral);
            byte[] output = ColorProcessor.Process(pixels, 64, 64, fitted);
            Check(fitted.RedGain == 2 && output[0] > 110 && output[1] > 90
                && Enumerable.Range(0, 4096).Average(i => (output[i * 4] + output[i * 4 + 1]) / 2.0) > 100,
                "A nearly absent red channel collapsed the populated green and blue channels to black.");
            Check(Enumerable.Range(0, 4096).All(i => output[i * 4] <= 242 && output[i * 4 + 1] <= 242
                && output[i * 4 + 2] <= 242 && output[i * 4 + 3] == 255) && pixels.SequenceEqual(original),
                "Underwater fitting clipped highlights or changed the original.");
        });
        Test("Auto RGB retains blue water without tinting neutral midtones or clipping bubbles", () =>
        {
            // Change the water, not the bright sand, white bubble, or black point used by the endpoint fit.
            static byte[] Scene(byte b, byte g, byte r) => Enumerable.Range(0, 1000).SelectMany(i => i switch
            {
                0 => new byte[] { 0, 0, 0, 255 },
                1 => new byte[] { 255, 255, 255, 255 },
                < 100 => new byte[] { 230, 220, 175, 255 },
                _ => new byte[] { b, g, r, 128 }
            }).ToArray();
            static CorrectionSettings Fit(byte[] pixels) => ColorProcessor.AutoFitRgb(pixels, 100, 10, CorrectionSettings.Neutral);
            var neutral = Fit(Scene(105, 105, 105));
            Check(Fit(Scene(105, 145, 55)) == neutral, "Green water picked up an unwanted blue bias.");
            var water = Scene(140, 105, 55);
            var fitted = Fit(water);
            Check(neutral.BlueGain < 0.7 && fitted.BlueGain is > 0.8 and < 0.9
                && fitted with { BlueGain = neutral.BlueGain, BlueLuminosity = neutral.BlueLuminosity } == neutral,
                "Blue water did not retain its blue midtones independently of the red and green fit.");
            var pixels = ColorProcessor.Process(water, 100, 10, fitted);
            var baseline = ColorProcessor.Process(water, 100, 10, neutral);
            Check(pixels[^4] > baseline[^4] && pixels[^3..].SequenceEqual(baseline[^3..])
                && pixels[0] == 8 && pixels[4] <= 242 && pixels[^1] == 128
                && ColorProcessor.AutoFitRgb(water, 100, 10, fitted) == fitted,
                "Blue retention lost headroom, changed another channel or alpha, or drifted on a second fit.");
        });
        Test("Auto RGB keeps cyan footage bright when sparse bubbles are the only red highlights", () =>
        {
            foreach (bool dimRed in new[] { false, true })
            {
                // 16 of 4096 pixels (under the 0.5% above the highlight percentile) are bright bubbles.
                byte[] pixels = Enumerable.Range(0, 4096).SelectMany(i => i % 256 == 0
                    ? new byte[] { 255, 255, 230, 255 }
                    : new byte[] { (byte)(110 + i % 111), (byte)(90 + i % 101), (byte)(dimRed ? 18 + i % 23 : 0), 255 }).ToArray();
                byte[] original = (byte[])pixels.Clone();
                var fitted = ColorProcessor.AutoFitRgb(pixels, 64, 64, CorrectionSettings.Neutral);
                byte[] output = ColorProcessor.Process(pixels, 64, 64, fitted);
                Check(Enumerable.Range(0, 4096).Average(i => (output[i * 4] + output[i * 4 + 1]) / 2.0) > 100,
                    "Sparse red bubbles collapsed the populated green and blue channels to black.");
                Check(output[2] == 242 && Enumerable.Range(0, 4096).All(i => output[i * 4] <= 242 && output[i * 4 + 1] <= 242
                    && output[i * 4 + 2] <= 242 && output[i * 4 + 3] == 255) && pixels.SequenceEqual(original),
                    "Bubble fitting exceeded or missed the red peak ceiling, clipped highlights, or changed the original.");
                Check(ColorProcessor.Process(pixels, 64, 64, ColorProcessor.AutoFitRgb(pixels, 64, 64, fitted)).SequenceEqual(output),
                    "Repeating a bubble-limited fit changed the image.");
            }
        });
        Test("Auto RGB does not pull positive shadows down to black or include transparent shadow extrema", () =>
        {
            byte[] visible = Enumerable.Range(80, 141).SelectMany(i => new byte[] { (byte)i, (byte)i, (byte)i, 255 }).ToArray();
            byte[] pixels = [.. visible, 0, 0, 0, 0, 255, 255, 255, 0];
            var fitted = ColorProcessor.AutoFitRgb(pixels, pixels.Length / 4, 1, CorrectionSettings.Neutral);
            byte[] output = ColorProcessor.Process(pixels, pixels.Length / 4, 1, fitted);
            Check(fitted == ColorProcessor.AutoFitRgb(visible, 141, 1, CorrectionSettings.Neutral)
                && fitted.RedLuminosity == 0 && fitted.GreenLuminosity == 0 && fitted.BlueLuminosity == 0
                && output[0] > 80 && output[1] > 80 && output[2] > 80,
                "Auto RGB stretched already-positive shadows down to black or included invisible pixels in its endpoint fit.");
        });
        Test("Auto RGB keeps sparse peaks below 95% even when channel percentiles are black", () =>
        {
            byte[] pixels = new byte[4096 * 4];
            for (int i = 0; i < pixels.Length; i += 4)
                pixels[i + 3] = 255;
            pixels[^4] = 255;
            pixels[^3] = 220;
            pixels[^2] = 180;
            foreach (double offset in new[] { 0.0, -0.1 })
            {
                var settings = CorrectionSettings.Neutral with
                {
                    Exposure = 3,
                    RedGain = 2,
                    GreenGain = 1.5,
                    BlueGain = 0.7,
                    RedLuminosity = offset,
                    GreenLuminosity = offset,
                    BlueLuminosity = offset
                };
                var fitted = ColorProcessor.AutoFitRgb(pixels, 64, 64, settings);
                byte[] output = ColorProcessor.Process(pixels, 64, 64, fitted);
                Check(fitted.ProtectHighlights && output[^4..^1].All(value => value == 242),
                    "A sparse channel peak was skipped because its populated highlights were black.");
                Check(Enumerable.Range(0, 4095).All(i => output[i * 4] == 8 && output[i * 4 + 1] == 8
                    && output[i * 4 + 2] == 8 && output[i * 4 + 3] == 255),
                    "Fitting sparse highlights did not retain the protected shadow floor and alpha.");
                Check(ColorProcessor.Process(pixels, 64, 64, ColorProcessor.AutoFitRgb(pixels, 64, 64, fitted)).SequenceEqual(output),
                    "Repeating a peak-limited fit changed the image.");
            }
        });
        Test("Highlight protection preserves shadows and rolls highlights off without a clipped plateau", () =>
        {
            byte[] pixels = Enumerable.Range(0, 256).SelectMany(i => new byte[] { (byte)i, (byte)i, (byte)i, 255 }).ToArray();
            var settings = CorrectionSettings.Neutral with { ProtectHighlights = true };
            byte[] protectedPixels = ColorProcessor.Process(pixels, 256, 1, settings);
            Check(pixels[..(230 * 4)].SequenceEqual(protectedPixels[..(230 * 4)]),
                "Highlight protection altered shadows or midtones below its knee.");
            Check(protectedPixels[^4] < 250 && Enumerable.Range(230, 26).Select(i => protectedPixels[i * 4]).Distinct().Count() > 8,
                "Highlight protection created a flat clipped highlight band.");
            Check(Enumerable.Range(1, 255).All(i => protectedPixels[i * 4] >= protectedPixels[(i - 1) * 4]),
                "The highlight shoulder reversed tonal order.");
            Check(ColorProcessor.Process(pixels, 256, 1, CorrectionSettings.Neutral).SequenceEqual(pixels),
                "Highlight protection changed processing when disabled.");
        });
        Test("Auto RGB ignores transparent peaks and leaves empty or black channels unchanged", () =>
        {
            byte[] input = [255, 255, 255, 0, 180, 150, 100, 255];
            var settings = CorrectionSettings.Neutral with { Exposure = 3 };
            var fitted = ColorProcessor.AutoFitRgb(input, 2, 1, settings);
            byte[] output = ColorProcessor.Process(input, 2, 1, fitted);
            Check(output[4] == 242 && output[5] == 242 && output[6] == 242 && output[3] == 0 && output[7] == 255,
                "Invisible pixels affected the highlight fitting.");
            Check(ColorProcessor.AutoFitRgb([255, 255, 255, 0], 1, 1, settings) == settings,
                "An entirely transparent frame changed channel settings.");
            Check(ColorProcessor.AutoFitRgb([0, 0, 0, 255], 1, 1, CorrectionSettings.Neutral) == CorrectionSettings.Neutral,
                "A black frame was divided by zero or lifted artificially.");
            var liftedBlack = ColorProcessor.AutoFitRgb([0, 0, 0, 255], 1, 1,
                CorrectionSettings.Neutral with { RedLuminosity = 1, GreenLuminosity = 1, BlueLuminosity = 1 });
            Check(ColorProcessor.Process([0, 0, 0, 255], 1, 1, liftedBlack)[..3].All(value => value <= 242),
                "A constant luminosity offset bypassed the peak ceiling on an otherwise empty channel.");
        });
        Test("Auto RGB respects channel limits, rejects invalid input, and observes cancellation", () =>
        {
            byte[] dark = [1, 1, 1, 255];
            var limited = ColorProcessor.AutoFitRgb(dark, 1, 1, CorrectionSettings.Neutral);
            Check(limited.RedGain == 2 && limited.GreenGain == 2 && limited.BlueGain == 2,
                "Auto RGB exceeded the gain limits while trying to lift a nearly empty channel.");
            ColorProcessor.AutoFitRgb([0, 0, 0, 255], 1, 1,
                CorrectionSettings.Neutral with { RedGain = 0, RedLuminosity = double.Epsilon }).Validate();
            byte[] pixels = new byte[16384];
            new Random(903).NextBytes(pixels);
            var extremes = CorrectionSettings.Neutral with
            {
                Exposure = 3,
                RedGain = 2,
                GreenGain = 0,
                BlueGain = 1.5,
                RedLuminosity = 1,
                GreenLuminosity = 1,
                BlueLuminosity = -1
            };
            var fitted = ColorProcessor.AutoFitRgb(pixels, 64, 64, extremes);
            fitted.Validate();
            byte[] output = ColorProcessor.Process(pixels, 64, 64, fitted);
            Check(Enumerable.Range(0, pixels.Length / 4).Where(i => pixels[i * 4 + 3] != 0)
                .All(i => output[i * 4] <= 242 && output[i * 4 + 1] <= 242 && output[i * 4 + 2] <= 242),
                "Extreme gains or luminosity offsets left highlights clipped.");
            Throws<ArgumentException>(() => ColorProcessor.AutoFitRgb([], 1, 1, new()));
            Throws<ArgumentOutOfRangeException>(() => ColorProcessor.AutoFitRgb(dark, 1, 1, new() { RedGain = double.NaN }));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Throws<OperationCanceledException>(() => ColorProcessor.AutoFitRgb(dark, 1, 1, new(), cancellation.Token));
        });
        Test("Pick neutral grays the sampled area within its channel range, keeps other settings, and flags gain limits", () =>
        {
            var settings = CorrectionSettings.Neutral with
            {
                DepthMeters = 20,
                Strength = 0.4,
                Exposure = 0.3,
                Contrast = 0.1,
                Saturation = 0.2,
                RedLuminosity = 0.01,
                BlueLuminosity = -0.005,
                ProtectHighlights = true
            };
            byte[] source = new byte[5 * 5 * 4];
            for (int i = 0; i < source.Length; i += 4)
            {
                source[i] = 175; source[i + 1] = 150; source[i + 2] = 110; source[i + 3] = 255;
            }
            byte[] original = (byte[])source.Clone();
            var fit = ColorProcessor.FitNeutral(source, 5, 5, settings, 2, 2)!;
            byte[] before = ColorProcessor.Process(source, 5, 5, settings);
            byte[] after = ColorProcessor.Process(source, 5, 5, fit.Settings);
            Check(!fit.IsLimited && source.SequenceEqual(original)
                && fit.Settings with { RedGain = 1, GreenGain = 1, BlueGain = 1 } == settings,
                "Pick neutral changed the source or non-gain settings, or flagged an ordinary area.");
            Check(before[..3].Max() - before[..3].Min() > 4
                && Math.Abs(after[2] - after[1]) <= 1 && Math.Abs(after[0] - after[1]) <= 1
                && after[1] >= before[..3].Min() - 1 && after[1] <= before[..3].Max() + 1,
                "Pick neutral did not render the area as gray at its current brightness.");
            var corner = ColorProcessor.FitNeutral(source, 5, 5, settings, 0, 4)!;
            Check(!corner.IsLimited && Math.Abs(corner.Settings.RedGain - fit.Settings.RedGain) < 1e-12
                && Math.Abs(corner.Settings.GreenGain - fit.Settings.GreenGain) < 1e-12
                && Math.Abs(corner.Settings.BlueGain - fit.Settings.BlueGain) < 1e-12,
                "A uniform area clipped at the frame edge fitted differently.");
            byte[] cyan = [200, 150, 2, 255];
            var weak = ColorProcessor.FitNeutral(cyan, 1, 1, CorrectionSettings.Neutral, 0, 0)!;
            var rebuilt = ColorProcessor.FitNeutral(cyan, 1, 1, CorrectionSettings.Neutral with { RedReconstruction = 1, DepthMeters = 30 }, 0, 0)!;
            byte[] rebuiltPixel = ColorProcessor.Process(cyan, 1, 1, rebuilt.Settings);
            Check(weak.IsLimited && weak.Settings.RedGain == 2 && !rebuilt.IsLimited
                && Math.Abs(rebuiltPixel[2] - rebuiltPixel[1]) <= 1 && Math.Abs(rebuiltPixel[0] - rebuiltPixel[1]) <= 1,
                "Pick neutral did not flag missing red, or failed once Apply Red Filter supplied it.");
            byte[] edge = [185, 150, 95, 255, 20, 240, 250, 0];
            Check(ColorProcessor.FitNeutral([90, 120, 160, 0], 1, 1, settings, 0, 0) is null
                && ColorProcessor.FitNeutral([2, 2, 2, 255], 1, 1, CorrectionSettings.Neutral, 0, 0) is null
                && ColorProcessor.FitNeutral(edge, 2, 1, settings, 0, 0, 1) == ColorProcessor.FitNeutral(edge, 2, 1, settings, 0, 0, 0),
                "Pick neutral fitted a transparent or black area, or averaged in transparent neighbors.");
            Throws<ArgumentOutOfRangeException>(() => ColorProcessor.FitNeutral(source, 5, 5, settings, 5, 0));
            Throws<ArgumentOutOfRangeException>(() => ColorProcessor.FitNeutral(source, 5, 5, settings, 0, -1));
            Throws<ArgumentOutOfRangeException>(() => ColorProcessor.FitNeutral(source, 5, 5, settings, 0, 0, -1));
            Throws<ArgumentException>(() => ColorProcessor.FitNeutral(source, 4, 5, settings, 0, 0));
        });
        Test("Parallel Auto RGB row scans match a single-row scan of the same pixels", () =>
        {
            byte[] pixels = new byte[256 * 256 * 4];
            new Random(1907).NextBytes(pixels);
            for (int i = 3; i < pixels.Length; i += 28)
                pixels[i] = 0;
            var settings = CorrectionSettings.Neutral with { Strength = 0.6, RedReconstruction = 0.5, Dehaze = 0.2, Exposure = 0.4 };
            var fitted = ColorProcessor.AutoFitRgb(pixels, 256, 256, settings);
            Check(fitted.ProtectHighlights && fitted == ColorProcessor.AutoFitRgb(pixels, pixels.Length / 4, 1, settings),
                "Splitting Auto RGB statistics across rows changed the fitted correction.");

            byte[] opaque = new byte[1025 * 3 * 4];
            new Random(1911).NextBytes(opaque);
            for (int i = 3; i < opaque.Length; i += 4)
            {
                if (opaque[i] == 0) opaque[i] = 1;
                opaque[i - 1] = 0;
            }
            var opaqueFitted = ColorProcessor.AutoFitRgb(opaque, 1025, 3, settings);
            Check(opaqueFitted == ColorProcessor.AutoFitRgb(opaque, 1025 * 3, 1, settings),
                "Opaque odd-width Auto RGB differed between multi-row and single-row scans.");
        });
        Test("All slider extremes produce valid pixels", () =>
        {
            var input = new byte[4000];
            new Random(14).NextBytes(input);
            foreach (double sign in new[] { -1.0, 1.0 })
            {
                var output = ColorProcessor.Process(input, 100, 10, new()
                {
                    DepthMeters = 60,
                    DistanceMeters = 15,
                    Strength = 1,
                    Warmth = sign,
                    Tint = sign,
                    Exposure = 3 * sign,
                    Contrast = sign,
                    Saturation = sign,
                    Dehaze = 0.5,
                    RedGain = sign < 0 ? 0 : 2,
                    GreenGain = sign < 0 ? 2 : 0,
                    BlueGain = sign < 0 ? 0 : 2,
                    RedLuminosity = sign,
                    GreenLuminosity = -sign,
                    BlueLuminosity = sign
                });
                Check(output.Length == input.Length, "Output has wrong size.");
                for (int i = 3; i < input.Length; i += 4)
                    Check(output[i] == input[i], "Alpha changed at an extreme.");
            }

        });
        Test("Invalid settings and buffers are rejected", () =>
        {
            Throws<ArgumentException>(() => ColorProcessor.Process([0], 1, 1, new()));
            Throws<ArgumentException>(() => ColorProcessor.Process([], -1, 1, new()));
            Throws<ArgumentOutOfRangeException>(() => ColorProcessor.Process([0, 0, 0, 255], 1, 1, new() { DepthMeters = double.NaN }));
            Throws<ArgumentOutOfRangeException>(() => ColorProcessor.Process([0, 0, 0, 255], 1, 1, new() { Water = (WaterType)42 }));
            foreach (double gain in new[] { double.NaN, double.PositiveInfinity, -0.01, 2.01 })
                foreach (var settings in new CorrectionSettings[]
                {
                    new() { RedGain = gain }, new() { GreenGain = gain }, new() { BlueGain = gain }
                })
                    Throws<ArgumentOutOfRangeException>(() => settings.Validate());
            foreach (double luminosity in new[] { double.NaN, double.NegativeInfinity, double.PositiveInfinity, -1.01, 1.01 })
                foreach (var settings in new CorrectionSettings[]
                {
                    new() { RedLuminosity = luminosity }, new() { GreenLuminosity = luminosity }, new() { BlueLuminosity = luminosity }
                })
                    Throws<ArgumentOutOfRangeException>(() => settings.Validate());
        });
        Test("Processing observes cancellation", () =>
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Throws<OperationCanceledException>(() => ColorProcessor.Process([0, 0, 0, 255], 1, 1, new(), cancellation.Token));
        });
        Test("Optimized processing and reusable buffers match the scalar contract at SIMD and row boundaries", () =>
        {
            var random = new Random(731);
            var settings = new List<CorrectionSettings>
            {
                new(), CorrectionSettings.Neutral,
                new() { Warmth = 1, Tint = -1, Exposure = 3, Contrast = 1, Saturation = 1, Dehaze = 0.5 },
                new() { Water = WaterType.Green, Warmth = -1, Tint = 1, Exposure = -3, Contrast = -1, Saturation = -1 },
                CorrectionSettings.Neutral with { RedGain = 0, GreenGain = 2, BlueGain = 0.5 },
                CorrectionSettings.Neutral with { RedLuminosity = 1, GreenLuminosity = -1, BlueLuminosity = 0.02 },
                CorrectionSettings.Neutral with { ProtectHighlights = true },
                new() { ProtectHighlights = true, Exposure = 3, RedGain = 2, GreenLuminosity = 0.8, BlueLuminosity = -0.5 },
                new() { RedReconstruction = 1, DepthMeters = 40, KeepWaterBlue = true, Amount = 0.5, Saturation = 0.3 },
                new() { Water = WaterType.Green, RedReconstruction = 0.6, KeepWaterBlue = true, ArtificialLight = 0.3 },
                CorrectionSettings.Neutral with { Amount = 0 },
                new() { Amount = 0.001, Contrast = 0.5, RedLuminosity = -0.2 }
            };
            for (int i = 0; i < 6; i++)
                settings.Add(new()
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
                    Dehaze = random.NextDouble() * 0.5,
                    RedGain = random.NextDouble() * 2,
                    GreenGain = random.NextDouble() * 2,
                    BlueGain = random.NextDouble() * 2,
                    RedLuminosity = random.NextDouble() * 0.4 - 0.2,
                    GreenLuminosity = random.NextDouble() * 0.4 - 0.2,
                    BlueLuminosity = random.NextDouble() * 0.4 - 0.2,
                    KeepWaterBlue = i % 3 != 0,
                    Amount = i % 2 == 0 ? 1 : random.NextDouble()
                });
            foreach (int width in new[] { 1, 2, 3, 7, 8, 15, 16, 17, 31, 32, 33, 4095, 4096, 4097 })
                foreach (int height in new[] { 1, 3 })
                {
                    var source = new byte[width * height * 4];
                    random.NextBytes(source);
                    source.AsSpan(0, 4).Clear();
                    var original = (byte[])source.Clone();
                    var destination = new byte[source.Length];
                    foreach (var correction in settings)
                    {
                        var expected = ScalarColorProcessor.Process(source, width, height, correction);
                        var actual = ColorProcessor.Process(source, width, height, correction);
                        destination.AsSpan().Fill(0xCD);
                        ColorProcessor.ProcessInto(source, destination, width, height, correction);
                        Check(actual.SequenceEqual(expected) && destination.SequenceEqual(expected),
                            $"Optimized pixels differ from scalar at {width} x {height}: {correction}.");
                        Check(source.SequenceEqual(original), "Optimized processing changed its source.");
                    }
                }
        });
        Test("Channel-table correction matches scalar pixels, including gains that land on rounding thresholds", () =>
        {
            var random = new Random(4713);
            // Every red level beside every green level, so each table entry meets many companion channels.
            byte[] source = new byte[256 * 256 * 4];
            for (int red = 0; red < 256; red++)
                for (int green = 0; green < 256; green++)
                {
                    int i = (red * 256 + green) * 4;
                    source[i] = (byte)random.Next(256);
                    source[i + 1] = (byte)green;
                    source[i + 2] = (byte)red;
                    source[i + 3] = (byte)random.Next(256);
                }
            var neutral = CorrectionSettings.Neutral;
            var corrections = new List<CorrectionSettings>
            {
                // 110% and 90% place level 5 exactly between two encoded bytes, where only the full pipeline is exact.
                neutral with { RedGain = 1.8, GreenGain = 1.1, BlueGain = 0.9, ProtectHighlights = true },
                neutral with { RedGain = 1.5, GreenGain = 1.25, BlueGain = 0.5 },
                neutral with { Exposure = 3, Contrast = 1, RedGain = 2, GreenLuminosity = -1, BlueLuminosity = 1 },
                neutral with { Exposure = -3, Contrast = -1, ProtectHighlights = true },
                neutral with { RedGain = 1.4, Contrast = 0.3, Amount = 0.35, ProtectHighlights = true },
                neutral with { Exposure = 1, BlueLuminosity = -0.1, Amount = 0.999 }
            };
            for (int i = 0; i < 40; i++)
                corrections.Add(neutral with
                {
                    RedGain = random.NextDouble() * 2,
                    GreenGain = random.NextDouble() * 2,
                    BlueGain = random.NextDouble() * 2,
                    RedLuminosity = random.NextDouble() * 0.4 - 0.2,
                    GreenLuminosity = random.NextDouble() * 0.4 - 0.2,
                    BlueLuminosity = random.NextDouble() * 0.4 - 0.2,
                    Exposure = i % 2 == 0 ? 0 : random.NextDouble() * 6 - 3,
                    Contrast = i % 3 == 0 ? 0 : random.NextDouble() * 2 - 1,
                    ProtectHighlights = i % 4 < 2,
                    Amount = i % 5 == 4 ? random.NextDouble() : 1
                });
            foreach (var correction in corrections)
            {
                Check(ColorProcessor.UsesChannelTables(correction), $"Channel-only settings did not use tables: {correction}.");
                Check(ColorProcessor.Process(source, 256, 256, correction).SequenceEqual(ScalarColorProcessor.Process(source, 256, 256, correction)),
                    $"Channel-table pixels differ from scalar: {correction}.");
            }
            Check(!ColorProcessor.UsesChannelTables(neutral) && !ColorProcessor.UsesChannelTables(neutral with { Saturation = 0.1 })
                && !ColorProcessor.UsesChannelTables(neutral with { Warmth = 0.1 }) && !ColorProcessor.UsesChannelTables(neutral with { Tint = 0.1 })
                && !ColorProcessor.UsesChannelTables(neutral with { Dehaze = 0.1 }) && !ColorProcessor.UsesChannelTables(neutral with { Strength = 0.5 })
                && !ColorProcessor.UsesChannelTables(neutral with { RedReconstruction = 0.5 })
                && !ColorProcessor.UsesChannelTables(neutral with { Amount = 0 })
                && !ColorProcessor.UsesChannelTables(neutral with { RedReconstruction = 0.5, KeepWaterBlue = true, Amount = 0.5 }),
                "Neutral settings or a stage that mixes channels used channel tables.");
        });
        Test("Fast sRGB encoding preserves exact rounding at byte transitions and lookup boundaries", () =>
        {
            void Compare(double value) => Check(SrgbEncoding.Encode(value) == ScalarColorProcessor.Encode(value),
                $"Fast sRGB encoding differs at {value:R}.");
            foreach (double value in new[] { double.NaN, double.NegativeInfinity, -1, -0.0, 0, 1, 2, double.PositiveInfinity, 0.0031308 })
                Compare(value);
            for (int i = 0; i <= 4096; i++)
            {
                double value = i / 4096.0;
                Compare(Math.BitDecrement(value));
                Compare(value);
                Compare(Math.BitIncrement(value));
            }
            for (int i = 0; i < 255; i++)
            {
                double srgb = (i + 0.5) / 255;
                double value = srgb <= 0.04045 ? srgb / 12.92 : Math.Pow((srgb + 0.055) / 1.055, 2.4);
                for (int j = 0; j < 32; j++)
                    value = Math.BitDecrement(value);
                for (int j = 0; j <= 64; j++, value = Math.BitIncrement(value))
                    Compare(value);
            }
            var random = new Random(839);
            for (int i = 0; i < 100000; i++)
                Compare(random.NextDouble());
        });
        Test("Reusable processing rejects overlapping or incomplete buffers and observes cancellation", () =>
        {
            byte[] source = [0, 0, 0, 255];
            Throws<ArgumentException>(() => ColorProcessor.ProcessInto(source, source, 1, 1, new()));
            Throws<ArgumentException>(() => ColorProcessor.ProcessInto(source, new byte[3], 1, 1, new()));
            Throws<ArgumentException>(() => ColorProcessor.ProcessInto(source, new byte[4], 2, 1, new()));
            Throws<ArgumentNullException>(() => ColorProcessor.ProcessInto(source, null!, 1, 1, new()));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            byte[] destination = [1, 2, 3, 4];
            Throws<OperationCanceledException>(() => ColorProcessor.ProcessInto(source, destination, 1, 1,
                CorrectionSettings.Neutral, cancellation.Token));
            Check(destination.SequenceEqual(new byte[] { 1, 2, 3, 4 }), "Canceled processing wrote its destination.");
        });
        Test("Feet and meters round-trip accurately", () =>
        {
            Check(Math.Abs(DepthUnits.ToMeters(100) - 30.48) < 1e-10, "100 ft conversion is wrong.");
            Check(Math.Abs(DepthUnits.ToMeters(DepthUnits.ToFeet(60)) - 60) < 1e-10, "Unit conversion drifted.");
        });
        Test("RGB parade preserves channel levels, horizontal position, and density", () =>
        {
            byte[] pixels = [5, 15, 25, 255, 45, 55, 65, 255, 5, 15, 25, 128, 255, 255, 255, 0];
            byte[] original = (byte[])pixels.Clone();
            var parade = RgbParade.Calculate(pixels, 2, 2);
            Check(parade.SampleCount == 3 && parade.PeakCount == 2, "Parade sample count or density is incorrect.");
            Check(parade[0, 0, 25] == 2 && parade[0, 48, 65] == 1
                && parade[1, 0, 15] == 2 && parade[1, 48, 55] == 1
                && parade[2, 0, 5] == 2 && parade[2, 48, 45] == 1,
                "The parade confused channel level, frequency, or image position.");
            for (int channel = 0; channel < 3; channel++)
            {
                int sum = 0;
                for (int column = 0; column < RgbParade.Columns; column++)
                    for (int level = 0; level < 256; level++)
                        sum += parade[channel, column, level];
                Check(sum == 3, "The parade included transparent pixels or lost samples.");
            }
            Check(pixels.SequenceEqual(original), "The parade modified the image.");
            var right = RgbParade.Calculate(pixels, 2, 2, 90);
            var upsideDown = RgbParade.Calculate(pixels, 2, 2, 180);
            var left = RgbParade.Calculate(pixels, 2, 2, 270);
            Check(right[0, 48, 25] == 1 && right[0, 48, 65] == 1 && right[0, 0, 25] == 1
                && upsideDown[0, 48, 25] == 2 && upsideDown[0, 0, 65] == 1
                && left[0, 0, 25] == 1 && left[0, 0, 65] == 1 && left[0, 48, 25] == 1,
                "Parade positions do not follow the displayed rotation.");
        });
        Test("RGB parade handles black, white, transparency, cancellation, and invalid input", () =>
        {
            var endpoints = RgbParade.Calculate([0, 0, 0, 255, 255, 255, 255, 255], 2, 1);
            Check(endpoints[0, 0, 0] == 1 && endpoints[2, 48, 255] == 1, "Parade endpoints were lost.");
            var transparent = RgbParade.Calculate([255, 255, 255, 0], 1, 1);
            Check(transparent.SampleCount == 0 && transparent.PeakCount == 0, "Transparent input produced a waveform.");
            Throws<ArgumentException>(() => RgbParade.Calculate([], 0, 0));
            Throws<ArgumentException>(() => RgbParade.Calculate([0, 0, 0], 1, 1));
            Throws<ArgumentException>(() => RgbParade.Calculate([0, 0, 0, 255], int.MaxValue, int.MaxValue));
            Throws<ArgumentOutOfRangeException>(() => RgbParade.Calculate([0, 0, 0, 255], 1, 1, 45));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Throws<OperationCanceledException>(() => RgbParade.Calculate([0, 0, 0, 255], 1, 1, token: cancellation.Token));
        });
        Test("RGB histogram counts channels and ignores fully transparent pixels", () =>
        {
            byte[] pixels = [10, 20, 30, 255, 255, 0, 30, 128, 100, 100, 100, 0, 0, 255, 255, 255];
            byte[] original = (byte[])pixels.Clone();
            var histogram = RgbHistogram.Calculate(pixels);
            Check(histogram.SampleCount == 3 && histogram.PeakCount == 2, "Histogram sample count or shared peak is incorrect.");
            Check(histogram.Red[30] == 2 && histogram.Red[255] == 1, "Red channel bins are wrong.");
            Check(histogram.Green[20] == 1 && histogram.Green[0] == 1 && histogram.Green[255] == 1, "Green channel bins are wrong.");
            Check(histogram.Blue[10] == 1 && histogram.Blue[255] == 1 && histogram.Blue[0] == 1, "Blue channel bins are wrong.");
            Check(histogram.Red.Sum() == 3 && histogram.Green.Sum() == 3 && histogram.Blue.Sum() == 3, "Channels counted different pixels.");
            Check(pixels.SequenceEqual(original), "Histogram modified its source.");
        });
        Test("RGB histogram handles empty, black, and white images", () =>
        {
            var empty = RgbHistogram.Calculate([]);
            var transparent = RgbHistogram.Calculate([255, 255, 255, 0]);
            Check(empty.PeakCount == 0 && transparent.SampleCount == 0, "Empty images should have no histogram peaks.");
            var endpoints = RgbHistogram.Calculate([0, 0, 0, 255, 255, 255, 255, 255]);
            foreach (var channel in new[] { endpoints.Red, endpoints.Green, endpoints.Blue })
                Check(channel[0] == 1 && channel[255] == 1 && channel.Sum() == 2, "Black/white endpoint bins are wrong.");
            Throws<ArgumentException>(() => RgbHistogram.Calculate([0, 0, 0]));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Throws<OperationCanceledException>(() => RgbHistogram.Calculate([], cancellation.Token));
        });
        Test("Parallel histograms match scalar bins across partition boundaries and transparency", () =>
        {
            var random = new Random(927);
            foreach (int length in new[] { 0, 4, 65532, 65536, 65540, 1048572, 1048576, 1048580, 5760000 })
            {
                var pixels = new byte[length];
                random.NextBytes(pixels);
                for (int i = 3; i < pixels.Length; i += 28)
                    pixels[i] = 0;
                var original = (byte[])pixels.Clone();
                var expected = ScalarRgbHistogram.Calculate(pixels);
                var actual = RgbHistogram.Calculate(pixels);
                Check(actual.Red.SequenceEqual(expected.Red) && actual.Green.SequenceEqual(expected.Green)
                    && actual.Blue.SequenceEqual(expected.Blue) && actual.SampleCount == expected.SampleCount
                    && actual.PeakCount == expected.PeakCount, $"Parallel histogram differs at {length} bytes.");
                Check(pixels.SequenceEqual(original), "Histogram counting changed its input.");
            }
        });
    }

    private static async Task RunPlaybackBenchmark()
    {
        string path = Path.Combine(TemporaryDirectory, "playback-benchmark.mp4");
        await RunVideoToolAsync("ffmpeg",
        [
            "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=30:duration=5",
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", path
        ]);
        var window = (MainWindow)Application.Current.MainWindow;
        RestoreNormalLayout(window);
        var editor = window.Editor;
        await editor.LoadAsync(path);
        editor.PausePlayback();
        await WaitForPreview(editor);
        var fullFrame = PhotoService.Load(CreateFixture("processing-benchmark.png", 1600, 900), true);
        Console.WriteLine($"PIPELINE 1600x900: original {await MeasureFramePipeline(fullFrame, scalar: true):F2}"
            + $" -> optimized {await MeasureFramePipeline(fullFrame):F2}"
            + $" -> reused {await MeasureFramePipeline(fullFrame, reuse: true):F2} ms/frame");
        var smallFrame = PhotoService.Load(Path.Combine(TemporaryDirectory, "processing-benchmark.png"), true, 640);
        Console.WriteLine($"PIPELINE 640x360: original {await MeasureFramePipeline(smallFrame, scalar: true):F2}"
            + $" -> optimized {await MeasureFramePipeline(smallFrame):F2}"
            + $" -> reused {await MeasureFramePipeline(smallFrame, reuse: true):F2} ms/frame");
        int frames = 0;
        double firstPosition = -1;
        int playbackWidth = 0, playbackHeight = 0;
        var clock = new Stopwatch();
        long allocatedAtFirst = 0;
        int initialGen2 = 0;
        TimeSpan initialPause = default;
        editor.PropertyChanged += (_, e) =>
        {
            if (editor.IsPlaying && e.PropertyName == nameof(EditorViewModel.FramePosition))
            {
                if (!clock.IsRunning)
                {
                    clock.Start();
                    firstPosition = editor.FramePosition;
                    allocatedAtFirst = GC.GetTotalAllocatedBytes(true);
                    initialGen2 = GC.CollectionCount(2);
                    initialPause = GC.GetTotalPauseDuration();
                }

                playbackWidth = editor.OriginalPreview!.PixelWidth;
                playbackHeight = editor.OriginalPreview.PixelHeight;
                frames++;
            }
        };
        editor.TogglePlayback();
        var timeout = Stopwatch.StartNew();
        while (editor.IsPlaying && timeout.Elapsed < TimeSpan.FromSeconds(20))
            await Task.Delay(20);
        clock.Stop();
        long allocated = GC.GetTotalAllocatedBytes(true) - allocatedAtFirst;
        int gen2 = GC.CollectionCount(2) - initialGen2;
        TimeSpan pauses = GC.GetTotalPauseDuration() - initialPause;
        double last = editor.FramePosition;
        editor.PausePlayback();
        await WaitForPreview(editor);
        Console.WriteLine($"PLAYBACK 1080p/30: {frames} displayed frames in {clock.Elapsed.TotalSeconds:F2}s"
            + $" = {frames / clock.Elapsed.TotalSeconds:F2} fps; media advanced {last - firstPosition:F2}s;"
            + $" playback size {playbackWidth}x{playbackHeight}; paused size"
            + $" {editor.OriginalPreview!.PixelWidth}x{editor.OriginalPreview.PixelHeight}");
        Console.WriteLine($"PLAYBACK GC: {allocated / 1048576.0 / clock.Elapsed.TotalSeconds:F2} MiB/s allocated;"
            + $" {gen2} Gen 2 collections; {pauses.TotalMilliseconds:F1} ms GC pause");
    }

    private static async Task RunPlaybackInvestigation()
    {
        ThreadPool.GetMinThreads(out int minimumWorkers, out _);
        Console.WriteLine($"PLAYBACK INVESTIGATION: {Environment.ProcessorCount} logical processors;"
            + $" WPF render tier {RenderCapability.Tier >> 16}; minimum worker threads {minimumWorkers};"
            + " generated local media; no injected stalls.");
        foreach (var (codec, size, rate) in new[] { ("libx264", "1920x1080", 60), ("libx265", "3840x2160", 30) })
            await TestAsync($"Investigate {codec} {size}/{rate} with thumbnails, split view, parade and histogram", async () =>
            {
                string folder = Path.Combine(TemporaryDirectory, "investigate-" + codec);
                Directory.CreateDirectory(folder);
                string source = Path.Combine(folder, "00-video.mp4");
                var arguments = new List<string>
                {
                    "-v", "error", "-f", "lavfi", "-i", $"testsrc2=size={size}:rate={rate}:duration=4",
                    "-c:v", codec, "-preset", "veryfast", "-threads", "4", "-pix_fmt", "yuv420p"
                };
                if (codec == "libx265")
                    arguments.AddRange(["-x265-params", "pools=4:frame-threads=2:log-level=error:keyint=60"]);
                arguments.Add(source);
                await RunVideoToolAsync("ffmpeg", arguments);
                for (int i = 1; i < 12; i++)
                    File.Copy(source, Path.Combine(folder, $"{i:00}-video.mp4"));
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
                window.Show();
                editor.PropertyChanged += ObserveFrame;
                try
                {
                    await editor.OpenFolderAsync(folder);
                    for (int scope = 0; scope < 2; scope++)
                    {
                        editor.ScopeIndex = scope;
                        gaps.Clear();
                        previous = 0;
                        var clock = Stopwatch.StartNew();
                        await Task.Delay(6000);
                        Check(editor.IsPlaying && gaps.Count >= 30, "The representative playback workload failed to keep playing.");
                        double p95 = gaps.Order().ElementAt((int)((gaps.Count - 1) * 0.95));
                        Console.WriteLine($"{codec} {size}/{rate}, {(scope == 0 ? "parade" : "histogram")}:"
                            + $" {gaps.Count + 1} frames / {clock.Elapsed.TotalSeconds:F2}s;"
                            + $" p95 {p95:F1} ms; max {gaps.Max():F1} ms; thumbnails complete {editor.ThumbnailsLoaded.IsCompleted}");
                        Console.WriteLine(editor.PlaybackDiagnostics.Describe());
                    }
                }
                finally
                {
                    editor.PropertyChanged -= ObserveFrame;
                    window.Close();
                    await editor.ThumbnailsLoaded;
                    await WaitForReleaseAsync(source);
                }
            });
    }

    private static Task<double> MeasureFramePipeline(PhotoFrame frame, bool scalar = false, bool reuse = false) => Task.Run(() =>
    {
        var settings = new CorrectionSettings();
        byte[] destination = new byte[frame.Pixels.Length];
        WriteableBitmap? originalBitmap = null, correctedBitmap = null;
        void ProcessFrame()
        {
            var corrected = scalar
                ? frame with { Pixels = ScalarColorProcessor.Process(frame.Pixels, frame.Width, frame.Height, settings) }
                : reuse ? PhotoService.CorrectInto(frame, destination, settings) : PhotoService.Correct(frame, settings);
            if (scalar)
            {
                ScalarRgbHistogram.Calculate(frame.Pixels);
                ScalarRgbHistogram.Calculate(corrected.Pixels);
            }
            else
            {
                RgbHistogram.Calculate(frame.Pixels);
                RgbHistogram.Calculate(corrected.Pixels);
            }
            if (reuse)
            {
                originalBitmap = frame.UpdateBitmap(originalBitmap);
                correctedBitmap = corrected.UpdateBitmap(correctedBitmap);
            }
            else
            {
                frame.ToBitmap();
                corrected.ToBitmap();
            }
        }
        for (int i = 0; i < 20; i++)
            ProcessFrame();
        var timer = Stopwatch.StartNew();
        for (int i = 0; i < 100; i++)
            ProcessFrame();
        return timer.Elapsed.TotalMilliseconds / 100;
    });

    private static void RunBufferReuseTests()
    {
        Test("Reusable preview processing preserves pixels and removes large per-frame allocations", () =>
        {
            const int width = 640, height = 360, iterations = 40;
            var source = new byte[width * height * 4];
            new Random(578).NextBytes(source);
            byte[] unchanged = (byte[])source.Clone();
            var frame = new PhotoFrame(source, width, height, 96, 96);
            var settings = new CorrectionSettings { Warmth = -0.3, RedGain = 1.2, BlueLuminosity = 0.02 };
            byte[] destination = new byte[source.Length];
            WriteableBitmap? bitmap = null;
            void Allocating()
            {
                var corrected = PhotoService.Correct(frame, settings);
                GC.KeepAlive(corrected.ToBitmap());
            }
            void Reusing()
            {
                var corrected = PhotoService.CorrectInto(frame, destination, settings);
                bitmap = corrected.UpdateBitmap(bitmap);
            }
            for (int i = 0; i < 10; i++)
            {
                Allocating();
                Reusing();
            }
            var surface = bitmap;
            long allocated = GC.GetTotalAllocatedBytes(true);
            for (int i = 0; i < iterations; i++)
                Allocating();
            long baseline = GC.GetTotalAllocatedBytes(true) - allocated;
            allocated = GC.GetTotalAllocatedBytes(true);
            for (int i = 0; i < iterations; i++)
                Reusing();
            long reused = GC.GetTotalAllocatedBytes(true) - allocated;
            Check(reused < baseline / 5, "Reusable processing did not eliminate large per-frame allocations.");
            Check(ReferenceEquals(bitmap, surface)
                && ReadPixels(bitmap!).SequenceEqual(PhotoService.Correct(frame, settings).Pixels)
                && source.SequenceEqual(unchanged), "Reusing the display surface changed pixels or the source.");
            var resized = new PhotoFrame([1, 2, 3, 127], 1, 1, 120, 120).UpdateBitmap(bitmap);
            Check(!ReferenceEquals(resized, bitmap) && resized.DpiX == 120
                && ReadPixels(resized).SequenceEqual(new byte[] { 1, 2, 3, 127 }),
                "A resolution/DPI change reused an incompatible display surface.");
            Console.WriteLine($"PREVIEW ALLOCATIONS 640x360: {baseline / iterations:N0} -> {reused / iterations:N0} bytes/frame"
                + $" ({(1 - reused / (double)baseline):P1} reduction)");
        });
        Test("Reusable parade bins match snapshots, clear old data, and avoid large allocations", () =>
        {
            byte[] pixels = new byte[640 * 360 * 4];
            new Random(579).NextBytes(pixels);
            int[] bins = new int[3 * RgbParade.Columns * 256];
            foreach (int rotation in new[] { 0, 90, 180, 270 })
            {
                var expected = RgbParade.Calculate(pixels, 640, 360, rotation);
                var actual = RgbParade.CalculateInto(pixels, 640, 360, bins, rotation);
                Check(actual.SampleCount == expected.SampleCount && actual.PeakCount == expected.PeakCount,
                    "Reusable parade counts changed.");
                for (int channel = 0; channel < 3; channel++)
                    for (int column = 0; column < RgbParade.Columns; column++)
                        for (int level = 0; level < 256; level++)
                            Check(actual[channel, column, level] == expected[channel, column, level],
                                "Reusable parade bins differ from the snapshot API.");
            }
            long allocated = GC.GetTotalAllocatedBytes(true);
            for (int i = 0; i < 20; i++)
                RgbParade.CalculateInto(pixels, 640, 360, bins);
            long reused = GC.GetTotalAllocatedBytes(true) - allocated;
            Check(reused < bins.Length * sizeof(int), "The reusable parade still allocated a bin array per sample.");
            var empty = RgbParade.CalculateInto([255, 255, 255, 0], 1, 1, bins);
            Check(empty.SampleCount == 0 && empty.PeakCount == 0, "Reusable parade bins retained the previous image.");
            Throws<ArgumentException>(() => RgbParade.CalculateInto(pixels, 640, 360, new int[10]));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Throws<OperationCanceledException>(() => RgbParade.CalculateInto(pixels, 640, 360, bins, token: cancellation.Token));
        });
        Test("RGB image change calculation matches scalar across SIMD boundaries, semi-transparency, and cancellation", () =>
        {
            var random = new Random(1729);
            foreach (int pixelCount in new[] { 0, 1, 3, 4, 5, 17, 511, 512, 513, 4097 })
                foreach (bool includeTransparent in new[] { false, true })
                {
                    byte[] original = new byte[pixelCount * 4];
                    byte[] edited = new byte[pixelCount * 4];
                    random.NextBytes(original);
                    random.NextBytes(edited);
                    for (int i = 3; i < original.Length; i += 4)
                    {
                        if (!includeTransparent && original[i] == 0)
                            original[i] = 1;
                        else if (includeTransparent && i % 28 == 3)
                            original[i] = 0;
                    }
                    long sr = 0, sg = 0, sb = 0, er = 0, eg = 0, eb = 0, n = 0;
                    for (int i = 0; i < original.Length; i += 4)
                    {
                        if (original[i + 3] == 0)
                            continue;
                        sb += original[i]; sg += original[i + 1]; sr += original[i + 2];
                        eb += edited[i]; eg += edited[i + 1]; er += edited[i + 2];
                        n++;
                    }
                    var actual = RgbImageChange.Calculate(original, edited, CancellationToken.None);
                    if (n == 0)
                        Check(actual == RgbImageChange.Empty, "Empty/transparent RgbImageChange was not Empty.");
                    else
                        Check(Math.Abs(actual.Red.Original - sr / (double)n) < 1e-12
                            && Math.Abs(actual.Green.Original - sg / (double)n) < 1e-12
                            && Math.Abs(actual.Blue.Original - sb / (double)n) < 1e-12
                            && Math.Abs(actual.Red.Edited - er / (double)n) < 1e-12
                            && Math.Abs(actual.Green.Edited - eg / (double)n) < 1e-12
                            && Math.Abs(actual.Blue.Edited - eb / (double)n) < 1e-12,
                            $"RgbImageChange mismatch at {pixelCount} pixels (transparent={includeTransparent}).");
                }
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            Throws<OperationCanceledException>(() => RgbImageChange.Calculate(new byte[16], new byte[16], canceled.Token));
        });
    }

    private static void RunPhotoTests()
    {
        Test("Quarter-turn photo exports preserve oriented pixels, alpha, and source bytes", () =>
        {
            byte[] pixels =
            [
                10,20,30,255, 40,50,60,128, 70,80,90,255,
                100,110,120,255, 130,140,150,255, 160,170,180,255
            ];
            string source = Path.Combine(TemporaryDirectory, "rotation-source.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(new PhotoFrame(pixels, 3, 2, 96, 96).ToBitmap()));
            using (var stream = File.Create(source))
                encoder.Save(stream);
            byte[] original = File.ReadAllBytes(source);
            foreach (var (angle, order) in new (int, int[])[]
            {
                (90, [3,0,4,1,5,2]), (180, [5,4,3,2,1,0]), (270, [2,5,1,4,0,3])
            })
            {
                string destination = Path.Combine(TemporaryDirectory, $"rotation-{angle}.png");
                PhotoService.Export(source, destination, CorrectionSettings.Neutral, rotationDegrees: angle);
                var result = PhotoService.Load(destination, false);
                byte[] expected = order.SelectMany(index => pixels.Skip(index * 4).Take(4)).ToArray();
                Check(result.Width == (angle == 180 ? 3 : 2) && result.Height == (angle == 180 ? 2 : 3)
                    && result.Pixels.SequenceEqual(expected), $"Rotation {angle} changed pixels or orientation.");
            }
            Check(File.ReadAllBytes(source).SequenceEqual(original), "Rotation overwrote the source photo.");
        });
        Test("PNG decode and neutral export preserve pixels and original", () =>
        {
            string source = CreateFixture("source.png", 240, 160);
            byte[] originalFile = File.ReadAllBytes(source);
            var frame = PhotoService.Load(source, preview: false);
            string output = Path.Combine(TemporaryDirectory, "corrected.png");
            DateTime exportStarted = DateTime.UtcNow;
            PhotoService.Export(source, output, CorrectionSettings.Neutral);
            CheckPhotoAttribution(output, exportStarted);
            var exported = PhotoService.Load(output, preview: false);
            Check(frame.Pixels.SequenceEqual(exported.Pixels), "Lossless neutral export changed pixels.");
            Check(File.ReadAllBytes(source).SequenceEqual(originalFile), "Original file changed.");
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            Throws<OperationCanceledException>(() => PhotoService.Export(source, output, new(), canceled.Token));
            Check(PhotoService.Load(output, false).Pixels.SequenceEqual(frame.Pixels), "Canceled export replaced its destination.");
            Throws<IOException>(() => PhotoService.Export(source, source, new()));
            Throws<NotSupportedException>(() => PhotoService.Export(source, Path.Combine(TemporaryDirectory, "wrong.bmp"), new()));
        });
        Test("JPEG export is full-resolution and applies correction", () =>
        {
            string source = Path.Combine(TemporaryDirectory, "source.png");
            string output = Path.Combine(TemporaryDirectory, "corrected.jpg");
            DateTime exportStarted = DateTime.UtcNow;
            PhotoService.Export(source, output, new());
            CheckPhotoAttribution(output, exportStarted);
            var frame = PhotoService.Load(output, preview: false);
            Check(frame.Width == 240 && frame.Height == 160, "JPEG export resized the photo.");
            var original = PhotoService.Load(source, preview: false);
            Check(frame.Pixels[2] > original.Pixels[2], "JPEG export did not apply warm correction.");
        });
        Test("Lossless photo export applies independent RGB gains and luminosity", () =>
        {
            string source = Path.Combine(TemporaryDirectory, "source.png");
            string output = Path.Combine(TemporaryDirectory, "rgb-gains.png");
            var settings = CorrectionSettings.Neutral with
            {
                RedGain = 1.5,
                GreenGain = 0.5,
                BlueGain = 0,
                RedLuminosity = 0.05,
                GreenLuminosity = -0.02
            };
            var frame = PhotoService.Load(source, false);
            PhotoService.Export(source, output, settings);
            var actual = PhotoService.Load(output, false);
            Check(actual.Pixels.SequenceEqual(ColorProcessor.Process(frame.Pixels, frame.Width, frame.Height, settings))
                && Enumerable.Range(0, actual.Pixels.Length / 4).All(i => actual.Pixels[i * 4] == 0),
                "Photo export ignored the RGB gains or luminosity.");
        });
        Test("Tagged sRGB photos decode consistently and export a color profile", () =>
        {
            string source = Path.Combine(TemporaryDirectory, "tagged.png");
            var input = PhotoService.Load(Path.Combine(TemporaryDirectory, "source.png"), false);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(input.ToBitmap(), null, null,
                new ReadOnlyCollection<ColorContext>([new ColorContext(PixelFormats.Bgra32)])));
            using (var stream = File.Create(source))
                encoder.Save(stream);
            var loaded = PhotoService.Load(source, true);
            for (int channel = 0; channel < 3; channel++)
                Check(Math.Abs(loaded.Pixels[channel] - input.Pixels[channel]) <= 1, "sRGB profile conversion changed colors.");
            using var exported = File.OpenRead(Path.Combine(TemporaryDirectory, "corrected.jpg"));
            var decoder = BitmapDecoder.Create(exported, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Check(decoder.Frames[0].ColorContexts is { Count: > 0 }, "Export is missing its sRGB color profile.");
        });
        Test("PNG export preserves transparency through color management", () =>
        {
            string source = Path.Combine(TemporaryDirectory, "alpha.png");
            var bitmap = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null,
                new byte[] { 170, 140, 65, 37, 100, 120, 50, 198 }, 8);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(source))
                encoder.Save(stream);
            string output = Path.Combine(TemporaryDirectory, "alpha-export.png");
            PhotoService.Export(source, output, new());
            var exported = PhotoService.Load(output, false);
            Check(exported.Pixels[3] == 37 && exported.Pixels[7] == 198, "PNG export lost alpha.");
        });
        Test("Preview is bounded but export keeps original dimensions", () =>
        {
            string source = CreateFixture("large.png", 2000, 1000);
            var preview = PhotoService.Load(source, preview: true);
            Check(preview.Width == PhotoService.PreviewSize && preview.Height == 800, "Preview was not scaled proportionally.");
            string output = Path.Combine(TemporaryDirectory, "large-export.png");
            PhotoService.Export(source, output, new());
            var full = PhotoService.Load(output, preview: false);
            Check(full.Width == 2000 && full.Height == 1000, "Full-resolution export used the preview.");
        });
        Test("EXIF rotations and mirrors normalize pixels before export", () =>
        {
            foreach (ushort orientation in Enumerable.Range(1, 8).Select(i => (ushort)i))
            {
                var metadata = new BitmapMetadata("tiff");
                metadata.SetQuery("/ifd/{ushort=274}", orientation);
                var bitmap = BitmapSource.Create(2, 3, 96, 96, PixelFormats.Bgra32, null,
                    new byte[] { 10, 0, 0, 255, 20, 0, 0, 255, 30, 0, 0, 255, 40, 0, 0, 255, 50, 0, 0, 255, 60, 0, 0, 255 }, 8);
                var encoder = new TiffBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap, null, metadata, null));
                string path = Path.Combine(TemporaryDirectory, $"orientation-{orientation}.tif");
                using (var stream = File.Create(path))
                    encoder.Save(stream);
                var frame = PhotoService.Load(path, preview: false);
                byte[][] expected =
                [
                    [10, 20, 30, 40, 50, 60], [20, 10, 40, 30, 60, 50],
                    [60, 50, 40, 30, 20, 10], [50, 60, 30, 40, 10, 20],
                    [10, 30, 50, 20, 40, 60], [50, 30, 10, 60, 40, 20],
                    [60, 40, 20, 50, 30, 10], [20, 40, 60, 10, 30, 50]
                ];
                var actual = Enumerable.Range(0, 6).Select(i => frame.Pixels[i * 4]);
                Check(actual.SequenceEqual(expected[orientation - 1]), $"EXIF orientation {orientation} is wrong.");
                Check(frame.Width == (orientation >= 5 ? 3 : 2), "Oriented width is wrong.");
            }
        });
        Test("Photo metadata reads camera, capture date, exposure, and oriented source dimensions", () =>
        {
            var metadata = new BitmapMetadata("tiff")
            {
                CameraManufacturer = "Test Camera",
                CameraModel = "Underwater",
                DateTaken = "2026-11-08 12:34:56"
            };
            metadata.SetQuery("/ifd/{ushort=274}", (ushort)6);
            metadata.SetQuery("/ifd/exif/{ushort=33434}", ((ulong)125 << 32) | 1);
            metadata.SetQuery("/ifd/exif/{ushort=33437}", ((ulong)10 << 32) | 28);
            metadata.SetQuery("/ifd/exif/{ushort=34855}", (ushort)400);
            metadata.SetQuery("/ifd/exif/{ushort=37386}", ((ulong)1 << 32) | 35);
            var bitmap = BitmapSource.Create(2, 3, 96, 96, PixelFormats.Bgra32, null, new byte[24], 8);
            var encoder = new TiffBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap, null, metadata, null));
            string path = Path.Combine(TemporaryDirectory, "metadata.tif");
            using (var stream = File.Create(path))
                encoder.Save(stream);
            string details = PhotoService.ReadMetadata(path);
            Check(details.Contains("3 x 2") && details.Contains("Test Camera Underwater") && details.Contains("2026")
                && details.Contains("1/125 s") && details.Contains("f/2.8") && details.Contains("ISO 400") && details.Contains("35 mm"),
                $"EXIF metadata was missing or decoded incorrectly: {details}");
        });
        Test("Photo info converts EXIF capture time to UTC when an offset is recorded, else marks it as probable UTC", () =>
        {
            string Write(string name, Action<BitmapMetadata>? tag)
            {
                var metadata = new BitmapMetadata("tiff");
                tag?.Invoke(metadata);
                var encoder = new TiffBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, new byte[16], 8),
                    null, tag is null ? null : metadata, null));
                string path = Path.Combine(TemporaryDirectory, name);
                using (var stream = File.Create(path))
                    encoder.Save(stream);
                return PhotoService.ReadMetadata(path);
            }
            string offset = Write("date-offset.tif", metadata =>
            {
                metadata.SetQuery("/ifd/exif/{ushort=36867}", "2024:05:06 07:08:09");
                metadata.SetQuery("/ifd/exif/{ushort=36881}", "-05:30");
            });
            string local = Write("date-local.tif", metadata => metadata.SetQuery("/ifd/exif/{ushort=36867}", "2024:05:06 07:08:09"));
            string none = Write("date-none.tif", null);
            Check(offset.Contains("| Taken 2024-05-06 12:38:09 UTC", StringComparison.Ordinal),
                $"An EXIF time with an offset was not converted to UTC: {offset}");
            Check(local.Contains("| Taken 2024-05-06 07:08:09 UTC (probable)", StringComparison.Ordinal),
                $"An EXIF time without an offset was mislabeled: {local}");
            Check(none.Contains("| Date unknown", StringComparison.Ordinal) && !none.Contains("Taken", StringComparison.Ordinal),
                $"A photo without a capture time did not say the date is unknown: {none}");
        });
    }

    private static void PresentationKey(UIElement target, System.Windows.Input.Key key, bool isRepeat = false)
    {
        var args = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(target), Environment.TickCount, key)
        { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
        if (isRepeat)
            typeof(System.Windows.Input.KeyEventArgs).GetMethod("SetRepeat",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(args, [true]);
        target.RaiseEvent(args);
        Check(args.Handled, $"{key} did not route to the presentation handler.");
    }

    private static async Task RunPresentationTests()
    {
        string photo = Path.Combine(TemporaryDirectory, "source.png");
        string video = Path.Combine(TemporaryDirectory, "underwater clip.mp4");
        await TestAsync("Video quarter-turn exports rotate pixels and dimensions while retaining duration and audio", async () =>
        {
            var info = await VideoService.ProbeAsync(video);
            var source = await VideoService.ReadFrameAsync(info, 0, false);
            byte[] original = File.ReadAllBytes(video);
            foreach (int angle in new[] { 90, 180, 270 })
            {
                string destination = Path.Combine(TemporaryDirectory, $"video-rotation-{angle}.mp4");
                await VideoService.ExportAsync(info, destination, CorrectionSettings.Neutral, rotationDegrees: angle);
                var result = await VideoService.ProbeAsync(destination);
                int width = angle == 180 ? source.Width : source.Height;
                int height = angle == 180 ? source.Height : source.Width;
                Check(result.Width == width && result.Height == height
                    && Math.Abs(result.DurationSeconds - info.DurationSeconds) < 0.1, "Rotated export has incorrect dimensions or duration.");
                var frame = await VideoService.ReadFrameAsync(result, 0, false);
                byte[] expected = new byte[source.Pixels.Length];
                for (int y = 0; y < source.Height; y++)
                    for (int x = 0; x < source.Width; x++)
                    {
                        int targetX = angle == 90 ? source.Height - 1 - y : angle == 180 ? source.Width - 1 - x : y;
                        int targetY = angle == 90 ? x : angle == 180 ? source.Height - 1 - y : source.Width - 1 - x;
                        Array.Copy(source.Pixels, (y * source.Width + x) * 4, expected, (targetY * width + targetX) * 4, 4);
                    }
                double error = Enumerable.Range(0, expected.Length).Where(i => i % 4 != 3)
                    .Average(i => Math.Abs(frame.Pixels[i] - expected[i]));
                Check(error < 12, $"Video rotation {angle} is incorrect (mean channel error {error:F2}).");
                string metadata = await RunVideoToolAsync("ffprobe", ["-v", "error", "-show_streams", "-of", "json", destination]);
                using var json = JsonDocument.Parse(metadata);
                Check(json.RootElement.GetProperty("streams").EnumerateArray().Any(stream =>
                    stream.GetProperty("codec_type").GetString() == "audio"), "Rotation discarded the audio track.");
            }
            Check(File.ReadAllBytes(video).SequenceEqual(original), "Rotation overwrote the source video.");
        });
        var window = new MainWindow();
        window.Show();
        var editor = window.Editor;
        try
        {
            await TestAsync("Photo rotation controls and F12 fullscreen preserve edits and reset orientation per media", async () =>
            {
                await editor.LoadAsync(photo);
                await WaitForPreview(editor);
                var left = FindVisuals<Button>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "RotateLeft");
                var right = FindVisuals<Button>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "RotateRight");
                left.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(editor.RotationDegrees == 270, "Rotate left did not turn counterclockwise.");
                right.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(editor.RotationDegrees == 0, "Opposite rotations did not cancel.");
                for (int i = 0; i < 5; i++)
                    right.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(30);
                Check(editor.RotationDegrees == 90 && editor.ImageInfo.StartsWith("160 x 240", StringComparison.Ordinal),
                    "Repeated quarter turns did not wrap or swap the displayed dimensions.");
                foreach (string id in new[] { "PhotoPreview", "OriginalPreview" })
                {
                    var image = FindVisuals<Image>(window).Single(control =>
                        System.Windows.Automation.AutomationProperties.GetAutomationId(control) == id);
                    Check(image.LayoutTransform is RotateTransform { Angle: 90 }, "Comparison panes have different orientations.");
                }
                var field = FindVisuals<Slider>(FindVisuals<AdjustmentControl>(window).Single(control => control.Label == "Warmth")).Single();
                field.Focus();
                PresentationKey(field, System.Windows.Input.Key.F12);
                var fullscreen = Application.Current.Windows.OfType<FullscreenWindow>().Single();
                var preview = (Image)fullscreen.FindName("FullscreenImage");
                Check(fullscreen.IsVisible && fullscreen.Owner == window && fullscreen.WindowStyle == WindowStyle.None
                    && fullscreen.WindowState == WindowState.Maximized && ReferenceEquals(preview.Source, editor.Preview)
                    && preview.LayoutTransform is RotateTransform { Angle: 90 }, "Photo fullscreen lost its preview, rotation, or borderless presentation.");
                var comparison = (Button)fullscreen.FindName("FullscreenOriginalButton");
                var comparisonLabel = (TextBlock)fullscreen.FindName("FullscreenOriginalLabel");
                Check(comparison.IsVisible && comparison.IsEnabled && comparisonLabel.Text == "Edited → Original",
                    "Fullscreen comparison is not available over the photo or does not label the switch.");
                Check(!((FrameworkElement)fullscreen.FindName("FullscreenTransport")).IsVisible
                    && !((FrameworkElement)fullscreen.FindName("FullscreenTimelinePanel")).IsVisible,
                    "Video transport or timeline controls appeared over a fullscreen photo.");
                comparison.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(30);
                var viewBadge = (FrameworkElement)fullscreen.FindName("FullscreenViewBadge");
                var viewLabel = (TextBlock)fullscreen.FindName("FullscreenViewLabel");
                var badgeBounds = viewBadge.TransformToAncestor(fullscreen).TransformBounds(new Rect(viewBadge.RenderSize));
                Check(fullscreen.ShowOriginal && ReferenceEquals(preview.Source, editor.OriginalPreview)
                    && editor.IsVerticalSplit && !editor.ShowOriginal,
                    "Fullscreen did not show the original photo independently of the editor layout.");
                Check(viewBadge.IsVisible && viewLabel.Text == "Original" && !viewBadge.IsHitTestVisible
                    && badgeBounds.Left < fullscreen.ActualWidth / 4 && badgeBounds.Top < fullscreen.ActualHeight / 4
                    && comparisonLabel.Text == "Original → Edited",
                    "Fullscreen did not label the original view at the top left and beside its switch.");
                comparison.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(30);
                Check(!fullscreen.ShowOriginal && ReferenceEquals(preview.Source, editor.EditedPreview) && viewLabel.Text == "Edited",
                    "Fullscreen comparison did not return to the edited photo.");
                PresentationKey(fullscreen, System.Windows.Input.Key.Escape);
                Check(!fullscreen.IsVisible && window.IsVisible && editor.IsVerticalSplit && editor.RotationDegrees == 90,
                    "Escape did not return to the unchanged editor view.");
                editor.Comparison = ComparisonMode.Single;
                editor.ShowOriginal = true;
                PresentationKey(window, System.Windows.Input.Key.F12);
                fullscreen = Application.Current.Windows.OfType<FullscreenWindow>().Single();
                Check(fullscreen.ShowOriginal
                    && ReferenceEquals(((Image)fullscreen.FindName("FullscreenImage")).Source, editor.OriginalPreview),
                    "Fullscreen did not inherit an original-only editor view.");
                ((Button)fullscreen.FindName("FullscreenOriginalButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(30);
                Check(!fullscreen.ShowOriginal
                    && ReferenceEquals(((Image)fullscreen.FindName("FullscreenImage")).Source, editor.EditedPreview),
                    "Fullscreen did not switch an original-only entry view to edited.");
                PresentationKey(fullscreen, System.Windows.Input.Key.F12);
                Check(!fullscreen.IsVisible && editor.Comparison == ComparisonMode.Single && editor.ShowOriginal,
                    "F12 did not close fullscreen without changing the editor comparison.");
                PresentationKey(window, System.Windows.Input.Key.F12);
                fullscreen = Application.Current.Windows.OfType<FullscreenWindow>().Single();
                var returnButton = (Button)fullscreen.FindName("FullscreenReturnButton");
                var returnBounds = returnButton.TransformToAncestor(fullscreen).TransformBounds(new Rect(returnButton.RenderSize));
                Check(returnButton.IsVisible && returnBounds.Left > fullscreen.ActualWidth / 2,
                    "Fullscreen did not show a separate Return button at the bottom right.");
                returnButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(30);
                Check(!fullscreen.IsVisible && window.IsVisible && editor.Comparison == ComparisonMode.Single,
                    "Clicking Return did not close fullscreen.");
                editor.Comparison = ComparisonMode.Vertical;
                string output = Path.Combine(TemporaryDirectory, "editor-rotated.png");
                await editor.ExportAsync(output);
                var result = PhotoService.Load(output, false);
                Check(result.Width == 160 && result.Height == 240, "Editor export did not include rotation.");
                await editor.LoadAsync(photo + ".missing");
                Check(editor.RotationDegrees == 90, "Failed loading discarded the current rotation.");
                editor.Reset();
                Check(editor.RotationDegrees == 0, "Reset did not clear rotation.");
                editor.RotateRight();
                await editor.LoadAsync(photo);
                Check(editor.RotationDegrees == 0, "A new media load inherited the previous rotation.");
            });
            await TestAsync("Video fullscreen starts paused video, preserves rotation, and supports pause and F12 exit", async () =>
            {
                await editor.LoadAsync(video);
                await WaitForPlaybackFrame(editor, 0.2);
                editor.RotateLeft();
                await WaitForPlaybackFrame(editor, 0.4);
                Check(editor.RotationDegrees == 270 && editor.IsPlaying, "Rotating a playing video stopped playback.");
                editor.PausePlayback();
                await WaitForPreview(editor);
                PresentationKey(window, System.Windows.Input.Key.F12);
                var fullscreen = Application.Current.Windows.OfType<FullscreenWindow>().Single();
                await WaitForPlaybackFrame(editor, 0.6);
                var preview = (Image)fullscreen.FindName("FullscreenImage");
                Check(ReferenceEquals(preview.Source, editor.Preview) && preview.LayoutTransform is RotateTransform { Angle: 270 },
                    "Fullscreen video lost synchronization or orientation.");
                var comparison = (Button)fullscreen.FindName("FullscreenOriginalButton");
                Check(comparison.IsVisible && comparison.IsEnabled, "Fullscreen comparison is not available during playback.");
                comparison.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(30);
                Check(fullscreen.ShowOriginal && ReferenceEquals(preview.Source, editor.OriginalPreview)
                    && editor.IsPlaying && editor.IsVerticalSplit && !editor.ShowOriginal,
                    "Fullscreen original comparison stopped playback or changed the main editor.");
                await WaitForPlaybackFrame(editor, 0.8);
                Check(ReferenceEquals(preview.Source, editor.OriginalPreview), "Original comparison stopped receiving live video frames.");
                comparison.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(30);
                Check(!fullscreen.ShowOriginal && ReferenceEquals(preview.Source, editor.EditedPreview) && editor.IsPlaying,
                    "Fullscreen did not return to the live edited video.");
                PresentationKey(fullscreen, System.Windows.Input.Key.Space);
                await WaitForPreview(editor);
                Check(!editor.IsPlaying, "Fullscreen Space did not pause playback.");
                double paused = editor.FramePosition;
                comparison.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(30);
                Check(ReferenceEquals(preview.Source, editor.OriginalPreview) && !editor.IsPlaying
                    && editor.FramePosition == paused, "Paused fullscreen comparison resumed or sought the video.");
                var transport = (VideoTransportBar)fullscreen.FindName("FullscreenTransport");
                fullscreen.UpdateLayout();
                Button Transport(string id) => transport.Children.OfType<Button>()
                    .Single(button => System.Windows.Automation.AutomationProperties.GetAutomationId(button) == id);
                var transportBounds = transport.TransformToAncestor(fullscreen).TransformBounds(new Rect(transport.RenderSize));
                Check(transport.IsVisible && transport.IsEnabled
                    && transport.Children.OfType<Button>().Select(System.Windows.Automation.AutomationProperties.GetAutomationId)
                        .SequenceEqual(["VideoStart", "VideoBack10", "VideoBack5", "VideoPlaybackToggle", "VideoForward5", "VideoForward10"])
                    && Math.Abs(transportBounds.Left + transportBounds.Width / 2 - fullscreen.ActualWidth / 2) < 2
                    && transportBounds.Top > fullscreen.ActualHeight / 2
                    && !FindVisuals<Button>(fullscreen).Any(button => Equals(button.Content, editor.PlaybackLabel)),
                    "Fullscreen video lacks bottom-centered transport controls, or kept the old left play button.");
                Transport("VideoForward5").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitForPreview(editor);
                Check(!editor.IsPlaying && Math.Abs(editor.FramePosition - Math.Min(paused + 5, editor.VideoMaximum)) < 0.001,
                    "Fullscreen +5s did not seek while paused.");
                var timelinePanel = (FrameworkElement)fullscreen.FindName("FullscreenTimelinePanel");
                var fullscreenTimeline = (Slider)fullscreen.FindName("FullscreenTimeline");
                var fullscreenTime = (TextBlock)fullscreen.FindName("FullscreenVideoTime");
                var fullscreenMetadata = (TextBlock)fullscreen.FindName("FullscreenMetadata");
                fullscreen.UpdateLayout();
                var timelineBounds = timelinePanel.TransformToAncestor(fullscreen).TransformBounds(new Rect(timelinePanel.RenderSize));
                Check(timelinePanel.IsVisible && fullscreenTimeline.IsEnabled && !fullscreenTimeline.Focusable
                    && fullscreenTimeline.Maximum == editor.VideoSourceMaximum
                    && Math.Abs(fullscreenTimeline.Value - editor.VideoPosition) < 0.000001
                    && fullscreenTime.Text == editor.VideoTimeLabel && fullscreenTime.Text.Contains(" / ", StringComparison.Ordinal)
                    && fullscreenMetadata.Text == editor.Metadata && !string.IsNullOrEmpty(fullscreenMetadata.Text)
                    && timelineBounds.Width > fullscreen.ActualWidth * 0.9 && timelineBounds.Bottom <= transportBounds.Top + 0.5,
                    "Fullscreen video lacks a full-width timeline with position, metadata, and time above the transport controls.");
                double scrubTarget = editor.VideoMinimum + (editor.VideoMaximum - editor.VideoMinimum) / 2;
                fullscreenTimeline.Value = scrubTarget;
                await WaitForPreview(editor);
                Check(!editor.IsPlaying && Math.Abs(editor.VideoPosition - fullscreenTimeline.Value) < 0.000001
                    && Math.Abs(editor.VideoPosition - scrubTarget) <= editor.VideoFrameStep && fullscreenTime.Text == editor.VideoTimeLabel,
                    "Scrubbing the fullscreen timeline did not seek the video or update its time.");
                Transport("VideoStart").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitForPreview(editor);
                Check(!editor.IsPlaying && editor.FramePosition == editor.VideoMinimum, "Fullscreen Start did not return to the clip start.");
                Transport("VideoPlaybackToggle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(editor.IsPlaying, "Fullscreen Play did not start playback.");
                Transport("VideoPlaybackToggle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitForPreview(editor);
                Check(!editor.IsPlaying, "Fullscreen Stop did not pause playback.");
                PresentationKey(fullscreen, System.Windows.Input.Key.F12);
                Check(!fullscreen.IsVisible && !editor.IsPlaying && editor.RotationDegrees == 270,
                    "Returning to the editor resumed a paused video or lost rotation.");
                PresentationKey(window, System.Windows.Input.Key.F12);
                fullscreen = Application.Current.Windows.OfType<FullscreenWindow>().Single();
                Check(editor.IsPlaying && !fullscreen.ShowOriginal,
                    "Reentering fullscreen did not start playback using the unchanged editor comparison.");
                PresentationKey(fullscreen, System.Windows.Input.Key.Escape);
                Check(editor.IsPlaying && !fullscreen.IsVisible, "Leaving fullscreen unexpectedly stopped playback.");
                editor.PausePlayback();
                await WaitForPreview(editor);
                string output = Path.Combine(TemporaryDirectory, "editor-rotated.mp4");
                await editor.ExportAsync(output);
                var result = await VideoService.ProbeAsync(output);
                Check(result.Width == 48 && result.Height == 64, "Editor video export ignored rotation.");
            });
        }
        finally { window.Close(); }
        await TestAsync("Edited review applies rotation before archiving the unchanged original", async () =>
        {
            string source = Path.Combine(TemporaryDirectory, "rotated-review.png");
            string archived = Path.Combine(TemporaryDirectory, "rotated-review.original.png");
            File.Copy(photo, source);
            using var review = new EditorViewModel(_ => throw new InvalidOperationException("Saving edits must not recycle the original."));
            await review.LoadAsync(source);
            review.RotateLeft();
            await review.ReviewAsync(ReviewAction.KeepCorrected);
            var result = PhotoService.Load(Path.Combine(TemporaryDirectory, "rotated-review.corrected.png"), false);
            Check(result.Width == 160 && result.Height == 240 && !File.Exists(source)
                && File.ReadAllBytes(archived).SequenceEqual(File.ReadAllBytes(photo)),
                "Edited review omitted rotation or failed to archive the original unchanged.");
        });
        await TestAsync("Closing the owner closes fullscreen and stops its video playback", async () =>
        {
            var owner = new MainWindow();
            owner.Show();
            try
            {
                await owner.Editor.LoadAsync(video);
                PresentationKey(owner, System.Windows.Input.Key.F12);
                var fullscreen = Application.Current.Windows.OfType<FullscreenWindow>().Single();
                owner.Close();
                await Task.Delay(30);
                Check(!fullscreen.IsVisible && !owner.Editor.IsPlaying, "Closing the owner retained fullscreen playback.");
            }
            finally
            {
                if (owner.IsVisible)
                    owner.Close();
            }
        });
    }

    private static async Task WaitForFullscreenPhoto(EditorViewModel editor, string name)
    {
        var timer = Stopwatch.StartNew();
        while ((editor.IsBusy || editor.FileName != name) && timer.Elapsed < TimeSpan.FromSeconds(10))
            await Task.Delay(20);
        Check(!editor.IsBusy && editor.FileName == name, $"Fullscreen review did not settle on {name}: {editor.Status}");
    }

    private static async Task RunFullscreenPhotoTests()
    {
        await TestAsync("Fullscreen photo arrows navigate without wrapping and Delete safely recycles and advances through the queue", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "fullscreen-photo-review");
            string recycled = Path.Combine(folder, "recycled");
            Directory.CreateDirectory(recycled);
            string fixture = CreateFixture("fullscreen-photo-review.png", 48, 32);
            byte[] original = File.ReadAllBytes(fixture);
            foreach (string name in new[] { "01-first.png", "02-second.png", "03-last.png" })
                File.Copy(fixture, Path.Combine(folder, name));
            int recycleCalls = 0;
            var deleting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishDelete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var editor = new EditorViewModel(async path =>
            {
                recycleCalls++;
                deleting.TrySetResult();
                await finishDelete.Task;
                File.Move(path, Path.Combine(recycled, Path.GetFileName(path)));
            });
            var owner = new MainWindow(editor);
            try
            {
                await ShowLinkedRgbWindowAsync(owner);
                await editor.OpenFolderAsync(folder);
                await editor.ThumbnailsLoaded;
                PresentationKey(owner, System.Windows.Input.Key.F12);
                var fullscreen = Application.Current.Windows.OfType<FullscreenWindow>().Single();
                var preview = (Image)fullscreen.FindName("FullscreenImage");
                var comparison = (Button)fullscreen.FindName("FullscreenOriginalButton");
                comparison.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                comparison.Focus();
                PresentationKey(comparison, System.Windows.Input.Key.Left);
                Check(editor.FileName == "01-first.png" && !editor.IsBusy,
                    "Left at the first photo wrapped or changed selection.");
                PresentationKey(comparison, System.Windows.Input.Key.Right);
                await WaitForFullscreenPhoto(editor, "02-second.png");
                fullscreen.UpdateLayout();
                Check(fullscreen.IsVisible && fullscreen.ShowOriginal && editor.SelectedMediaIndex == 1
                    && ReferenceEquals(preview.Source, editor.OriginalPreview),
                    "Right exited fullscreen, lost the source-view choice, or failed to update the shared selection.");
                PresentationKey(fullscreen, System.Windows.Input.Key.Left);
                await WaitForFullscreenPhoto(editor, "01-first.png");
                PresentationKey(fullscreen, System.Windows.Input.Key.Right);
                await WaitForFullscreenPhoto(editor, "02-second.png");
                Check(Directory.GetFiles(folder).All(path => File.ReadAllBytes(path).SequenceEqual(original)),
                    "Browsing fullscreen photos modified an original.");
                PresentationKey(fullscreen, System.Windows.Input.Key.Delete, isRepeat: true);
                Check(!editor.IsBusy && recycleCalls == 0, "A repeated Delete started a recycle operation.");
                PresentationKey(fullscreen, System.Windows.Input.Key.Delete);
                await deleting.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Check(editor.IsBusy && recycleCalls == 1, "Delete did not start the existing review/recycle operation.");
                PresentationKey(fullscreen, System.Windows.Input.Key.Left);
                PresentationKey(fullscreen, System.Windows.Input.Key.Right);
                PresentationKey(fullscreen, System.Windows.Input.Key.Delete);
                Check(editor.SelectedMediaIndex == 1 && recycleCalls == 1,
                    "Keys during a pending delete navigated away or started another deletion.");
                finishDelete.TrySetResult();
                await WaitForFullscreenPhoto(editor, "03-last.png");
                Check(fullscreen.IsVisible && fullscreen.ShowOriginal && editor.MediaItems.Count == 2
                    && editor.SelectedMediaIndex == 1 && File.ReadAllBytes(Path.Combine(recycled, "02-second.png")).SequenceEqual(original),
                    "Delete did not recycle exactly the selected original and advance in fullscreen.");
                PresentationKey(fullscreen, System.Windows.Input.Key.Delete, isRepeat: true);
                Check(!editor.IsBusy && recycleCalls == 1 && editor.FileName == "03-last.png",
                    "Holding Delete recycled the next photo after advancing.");
                PresentationKey(fullscreen, System.Windows.Input.Key.Right);
                Check(editor.FileName == "03-last.png" && !editor.IsBusy, "Right at the final photo wrapped.");
                PresentationKey(fullscreen, System.Windows.Input.Key.Delete);
                await WaitForFullscreenPhoto(editor, "01-first.png");
                PresentationKey(fullscreen, System.Windows.Input.Key.Delete);
                var timer = Stopwatch.StartNew();
                while ((editor.IsBusy || fullscreen.IsVisible) && timer.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(20);
                Check(!fullscreen.IsVisible && owner.IsVisible && !editor.HasImage && editor.MediaItems.Count == 0
                    && recycleCalls == 3 && Directory.GetFiles(recycled).Length == 3
                    && Directory.GetFiles(recycled).All(path => File.ReadAllBytes(path).SequenceEqual(original))
                    && !Directory.Exists(Path.Combine(folder, "Original")) && !Directory.Exists(Path.Combine(folder, "Corrected")),
                    "Deleting the final photo left an empty fullscreen window or used an unsafe review action.");
                owner.UpdateLayout();
                Check(!((Grid)owner.FindName("ComparisonSurface")).IsVisible
                    && !((Border)owner.FindName("EditedPane")).IsVisible,
                    "The comparison divider or labels remained visible after deleting the last image.");
            }
            finally { finishDelete.TrySetResult(); owner.Close(); }
        });
        await TestAsync("Fullscreen standalone photo arrows are safe and a failed Delete retains the image, edits and fullscreen", async () =>
        {
            string photo = CreateFixture("fullscreen-photo-failed-delete.png", 48, 32);
            byte[] original = File.ReadAllBytes(photo);
            int attempts = 0;
            var editor = new EditorViewModel(_ =>
            {
                attempts++;
                throw new IOException("Test recycle failure");
            });
            var owner = new MainWindow(editor);
            try
            {
                await ShowLinkedRgbWindowAsync(owner);
                await editor.LoadAsync(photo);
                editor.RedGain = 120;
                editor.RotateRight();
                await WaitForPreview(editor);
                var settings = EditorSettings(editor);
                PresentationKey(owner, System.Windows.Input.Key.F12);
                var fullscreen = Application.Current.Windows.OfType<FullscreenWindow>().Single();
                PresentationKey(fullscreen, System.Windows.Input.Key.Left);
                PresentationKey(fullscreen, System.Windows.Input.Key.Right);
                Check(editor.SelectedMediaIndex == -1 && editor.FileName == Path.GetFileName(photo) && !editor.IsBusy,
                    "Standalone arrows attempted to navigate outside a queue.");
                PresentationKey(fullscreen, System.Windows.Input.Key.Delete);
                var timer = Stopwatch.StartNew();
                while (editor.IsBusy && timer.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(20);
                Check(attempts == 1 && !editor.IsBusy && editor.Status.Contains("Test recycle failure")
                    && editor.HasImage && fullscreen.IsVisible && editor.FileName == Path.GetFileName(photo)
                    && EditorSettings(editor) == settings && editor.RotationDegrees == 90
                    && File.ReadAllBytes(photo).SequenceEqual(original),
                    "A failed fullscreen Delete discarded the current photo, settings, source, or error.");
                PresentationKey(fullscreen, System.Windows.Input.Key.Escape);
                Check(!fullscreen.IsVisible && owner.IsVisible, "Escape did not still return from fullscreen.");
            }
            finally { owner.Close(); }
        });
    }

    private static async Task RunPanelTests()
    {
        using var errors = new StringWriter();
        var listener = new TextWriterTraceListener(errors);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        var window = new MainWindow();
        window.Show();
        var editor = window.Editor;
        Button Control(DependencyObject root, string id) => (Button)window.FindName(id + "Button");
        try
        {
            await editor.LoadAsync(Path.Combine(TemporaryDirectory, "source.png"));
            editor.Warmth = 23;
            editor.ScopeIndex = 1;
            await WaitForPreview(editor);
            await TestAsync("Adjustments collapse and restore without losing edits or running hidden scopes", async () =>
            {
                window.UpdateLayout();
                var surface = (Border)window.FindName("PreviewSurface");
                double width = surface.ActualWidth;
                Control(window, "ToggleAdjustments").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                Check(!((Border)window.FindName("AdjustmentsHost")).IsVisible && surface.ActualWidth >= width + 340,
                    "Hiding adjustments did not release its preview space.");
                var toggle = (Button)window.FindName("ToggleAdjustmentsButton");
                var group = (Border)window.FindName("AdjustmentsGroup");
                Check(((FrameworkElement)window.FindName("PanelToolsButton")).IsVisible
                    && Equals(toggle.Content, "Show") && toggle.IsDescendantOf(group)
                    && FindVisuals<Button>(group).Select(button => button.Content)
                        .SequenceEqual(new object[] { "Float", "Show" }),
                    "The Panels menu did not retain Float and Show while the pane was hidden.");
                int calculations = editor.HistogramCalculations;
                editor.Tint = 17;
                await WaitForPreview(editor);
                Check(!editor.ScopesVisible && editor.HistogramCalculations == calculations,
                    "Collapsed adjustments continued calculating scopes.");
                Control(window, "ToggleAdjustments").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                await Task.Delay(30);
                Check(editor.ScopesVisible && editor.Warmth == 23 && editor.Tint == 17
                    && Equals(toggle.Content, "Hide")
                    && Math.Abs(surface.ActualWidth - width) < 1
                    && ReferenceEquals(((RgbHistogramControl)window.FindName("HistogramChart")).Histogram, editor.Histogram),
                    "Restoring adjustments lost its edits, dimensions, or histogram.");
            });
            await TestAsync("Floating adjustments retain live bindings and can hide, restore, dock, and close", async () =>
            {
                editor.ScopeIndex = 0;
                var panel = (DockPanel)window.FindName("AdjustmentsPanel");
                var host = (Border)window.FindName("AdjustmentsHost");
                var warmth = FindVisuals<AdjustmentControl>(window).Single(control => control.Label == "Warmth");
                Control(window, "FloatAdjustments").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var floating = window.FloatingAdjustmentsWindow!;
                Check(floating.IsVisible && floating.Owner == window && ReferenceEquals(floating.Content, panel)
                    && ReferenceEquals(floating.DataContext, editor) && host.Child is null && !host.IsVisible,
                    "Floating adjustments duplicated the editor or failed to release the dock.");
                floating.Left = window.Left - 100;
                Check(floating.Left < window.Left, "The floating window could not move outside the main window.");
                FindVisuals<Slider>(warmth).Single().SetCurrentValue(Slider.ValueProperty, -30.0);
                await WaitForPreview(editor);
                Check(editor.Warmth == -30 && FindVisuals<AdjustmentControl>(floating).Contains(warmth),
                    "The floating slider lost its shared correction binding.");
                await CheckParadeMatchesPreview((RgbParadeControl)window.FindName("ParadeChart"), editor);
                SelectScope(window, 1);
                await Task.Delay(30);
                var histogram = (RgbHistogramControl)window.FindName("HistogramChart");
                var log = FindVisuals<CheckBox>(floating).Single(control => Equals(control.Content, "Log scale"));
                log.IsChecked = false;
                Check(histogram.IsVisible && !histogram.UseLogarithmicScale
                    && ReferenceEquals(histogram.Histogram, editor.Histogram),
                    "Floating broke element-name bindings or the scope selector.");
                log.IsChecked = true;
                Control(window, "ToggleAdjustments").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!floating.IsVisible && !editor.ScopesVisible, "Minimizing floating adjustments did not stop scopes.");
                var toggle = (Button)window.FindName("ToggleAdjustmentsButton");
                Check(Equals(toggle.Content, "Show"), "Hiding floating adjustments did not offer Show.");
                Control(window, "ToggleAdjustments").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(floating.IsVisible && ReferenceEquals(window.FloatingAdjustmentsWindow, floating)
                    && Equals(toggle.Content, "Hide") && Equals(((Button)window.FindName("FloatAdjustmentsButton")).Content, "Dock"),
                    "The header Adjustments box did not restore the same floating pane.");
                Control(window, "FloatAdjustments").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                Check(window.FloatingAdjustmentsWindow is null && !floating.IsVisible
                    && ReferenceEquals(host.Child, panel) && host.IsVisible && editor.Warmth == -30,
                    "Docking lost the shared controls or left a floating window open.");
                Control(window, "FloatAdjustments").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                floating = window.FloatingAdjustmentsWindow!;
                floating.Close();
                window.UpdateLayout();
                Check(window.FloatingAdjustmentsWindow is null && ReferenceEquals(host.Child, panel) && host.IsVisible,
                    "Closing the floating window did not restore the dock.");
            });
            await TestAsync("Closing the owner closes floating adjustments and stops playback", async () =>
            {
                await editor.LoadAsync(Path.Combine(TemporaryDirectory, "underwater clip.mp4"));
                await WaitForPlaybackFrame(editor, 0.2);
                Control(window, "FloatAdjustments").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var floating = window.FloatingAdjustmentsWindow!;
                window.Close();
                double position = editor.FramePosition;
                await Task.Delay(250);
                Check(!floating.IsVisible && !editor.IsPlaying && editor.FramePosition == position,
                    "Closing the owner retained the floating pane or its playback.");
                listener.Flush();
                Check(string.IsNullOrWhiteSpace(errors.ToString()), errors.ToString());
            });
        }
        finally
        {
            if (window.IsVisible)
                window.Close();
            PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
        }
    }

    private static readonly string[] AdjustmentSections = ["RgbGain", "AdvancedAdjustments", "QuickAdjustments", "ColorCorrection", "RgbLuminosity"];

    // The app's startup window opens maximized with most sections collapsed; tests that reuse it expect the normal layout.
    private static void RestoreNormalLayout(MainWindow window)
    {
        window.WindowState = WindowState.Normal;
        foreach (string section in AdjustmentSections)
            ((System.Windows.Controls.Primitives.ToggleButton)window.FindName(section + "Toggle")).IsChecked = true;
        window.UpdateLayout();
    }

    private static async Task RunEditorTests()
    {
        using var errors = new StringWriter();
        var listener = new TextWriterTraceListener(errors);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        var window = (MainWindow)Application.Current.MainWindow;
        try
        {
            var editor = window.Editor;
            Test("SeaClear opens maximized with adjustment sections collapsed", () =>
                Check(window.WindowState == WindowState.Maximized && AdjustmentSections.All(section =>
                        ((System.Windows.Controls.Primitives.ToggleButton)window.FindName(section + "Toggle")).IsChecked == false
                        && !((FrameworkElement)window.FindName(section + "Content")).IsVisible),
                    "SeaClear did not open maximized with all adjustment sections collapsed."));
            RestoreNormalLayout(window);
            await TestAsync("Desktop opens with disabled image actions", async () =>
            {
                await Task.Delay(100);
                Check(editor.IsEmpty && !editor.CanExport && editor.Preview is null && editor.Histogram is null, "Empty state is wrong.");
                Check(!FindVisuals<Button>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "AutoRgb").IsEnabled,
                    "Auto RGB was enabled without a source image.");
                var appIcon = FindVisuals<Image>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "AppIcon");
                Check(window.Icon is BitmapSource { PixelWidth: > 0 } && appIcon.Source is BitmapSource { PixelWidth: > 0 },
                    "The application or window icon could not load from the embedded resources.");
                var emptyIcon = FindVisuals<Image>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "EmptyStateIcon");
                Check(emptyIcon.IsVisible && emptyIcon.ActualWidth > 0
                    && emptyIcon.Source is BitmapSource logo && ReadPixels(logo).SequenceEqual(ReadPixels((BitmapSource)appIcon.Source)),
                    "The welcome screen did not display the SeaClear logo.");
                var helpButton = (Button)window.FindName("HelpButton");
                var chooseFolderButton = (Button)window.FindName("ChooseFolderButton");
                window.UpdateLayout();
                Check(window.FindName("StartupHardwareTrigger") is null && window.FindName("StartupHardwarePopup") is null
                    && Math.Abs(chooseFolderButton.TranslatePoint(new Point(), emptyIcon).X) < 1
                    && Math.Abs(helpButton.TranslatePoint(new Point(), emptyIcon).X) < 1
                    && helpButton.TranslatePoint(new Point(), chooseFolderButton).Y >= chooseFolderButton.ActualHeight,
                    "Choose a folder should align with the welcome heading, with Help below it and no technical hover popup.");
                double height = window.Height;
                try
                {
                    window.Height = window.MinHeight;
                    window.UpdateLayout();
                    var surface = (Border)window.FindName("PreviewSurface");
                    foreach (var element in new FrameworkElement[] { window.WelcomeView, emptyIcon, helpButton, chooseFolderButton })
                    {
                        var elementBounds = element.TransformToAncestor(surface).TransformBounds(new Rect(element.RenderSize));
                        Check(!elementBounds.IsEmpty && elementBounds.Width > 0 && elementBounds.Left >= 0 && elementBounds.Top >= 0
                            && elementBounds.Right <= surface.ActualWidth && elementBounds.Bottom <= surface.ActualHeight,
                            "The welcome card or one of its actions is clipped at the minimum window height.");
                    }
                }
                finally
                {
                    window.Height = height;
                    window.UpdateLayout();
                }
                Check(!FindVisuals<System.Windows.Shapes.Path>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "PhotoFileIcon").IsVisible
                    && !FindVisuals<System.Windows.Shapes.Path>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "VideoFileIcon").IsVisible,
                    "Empty state shows a media type icon.");
                Check(editor.ScopeIndex == 0
                    && ((RadioButton)window.FindName("ParadeScopeButton")).IsChecked == true
                    && ((RadioButton)window.FindName("HistogramScopeButton")).IsChecked == false
                    && ((RgbParadeControl)window.FindName("ParadeChart")).IsVisible
                    && !((RgbHistogramControl)window.FindName("HistogramChart")).IsVisible,
                    "The RGB parade is not the default scope.");
            });
            await TestAsync("Loading and rapid edits render the latest settings", async () =>
            {
                int histogramCalculations = editor.HistogramCalculations;
                await editor.LoadAsync(Path.Combine(TemporaryDirectory, "source.png"));
                Check(editor.HasImage && editor.CanExport && !editor.IsBusy, "Loading did not enable editing.");
                Check(editor.IsVerticalSplit && !editor.ShowOriginal, "Photo did not open in vertical split.");
                await Task.Delay(30);
                window.UpdateLayout();
                Check(!FindVisuals<Image>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "EmptyStateIcon").IsVisible,
                    "The empty-state icon covered the loaded photo.");
                Check(FindVisuals<Slider>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "DepthSlider").IsEnabled
                    && FindVisuals<AdjustmentControl>(window).Single(control => control.Label == "Haze reduction (%)").IsEnabled,
                    "Normal dive and haze adjustments were disabled.");
                var photoIcon = FindVisuals<System.Windows.Shapes.Path>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "PhotoFileIcon");
                var videoIcon = FindVisuals<System.Windows.Shapes.Path>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "VideoFileIcon");
                var fileName = FindVisuals<TextBlock>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "LoadedFileName");
                Check(photoIcon.IsVisible && !videoIcon.IsVisible
                    && photoIcon.TranslatePoint(new Point(), window).X >= fileName.TranslatePoint(new Point(fileName.ActualWidth, 0), window).X,
                    "Loaded photo does not show its icon to the right of the filename.");
                for (int i = 0; i < 10; i++)
                    editor.DepthMeters = i * 5;
                await WaitForPreview(editor);
                var expected = PhotoService.Correct(PhotoService.Load(Path.Combine(TemporaryDirectory, "source.png"), true), EditorSettings(editor));
                Check(ReadPixels(editor.Preview!).SequenceEqual(expected.Pixels), "A stale preview replaced the latest result.");
                Check(editor.HistogramCalculations == histogramCalculations,
                    "Hidden histograms were calculated while displaying the parade.");
                CheckHistogramMatchesPreview(editor);
                var chart = FindVisuals<RgbHistogramControl>(window).Single();
                Check(chart.Histogram is null, "The hidden histogram retained a live binding.");
            });
            await TestAsync("RGB controls update previews and parade; rotation and original comparison stay synchronized", async () =>
            {
                var chart = (RgbParadeControl)window.FindName("ParadeChart");
                foreach (var (label, value) in new[]
                {
                    ("Red (%)", 150.0), ("Green (%)", 50.0), ("Blue (%)", 0.0),
                    ("Red luminosity (%)", 5.0), ("Green luminosity (%)", -2.0), ("Blue luminosity (%)", 3.0)
                })
                {
                    var adjustment = FindVisuals<AdjustmentControl>(window).Single(control => control.Label == label);
                    FindVisuals<Slider>(adjustment).Single().SetCurrentValue(Slider.ValueProperty, value);
                }
                await WaitForPreview(editor);
                Check(editor.RedGain == 150 && editor.GreenGain == 50 && editor.BlueGain == 0
                    && editor.RedLuminosity == 5 && editor.GreenLuminosity == -2 && editor.BlueLuminosity == 3,
                    "The channel sliders did not update their bindings.");
                var input = PhotoService.Load(Path.Combine(TemporaryDirectory, "source.png"), true);
                var settings = EditorSettings(editor) with
                {
                    DepthMeters = 45,
                    RedGain = 1.5,
                    GreenGain = 0.5,
                    BlueGain = 0,
                    RedLuminosity = 0.05,
                    GreenLuminosity = -0.02,
                    BlueLuminosity = 0.03
                };
                Check(ReadPixels(editor.Preview!).SequenceEqual(PhotoService.Correct(input, settings).Pixels),
                    "The preview ignored the RGB sliders.");
                await CheckParadeMatchesPreview(chart, editor);
                editor.RotateRight();
                await CheckParadeMatchesPreview(chart, editor);
                editor.Comparison = ComparisonMode.Single;
                editor.ShowOriginal = true;
                await CheckParadeMatchesPreview(chart, editor);
                Check(ReadPixels(editor.Preview!).SequenceEqual(input.Pixels), "RGB adjustments affected original comparison.");
                editor.Reset();
                editor.ShowOriginal = false;
                editor.Comparison = ComparisonMode.Vertical;
                await WaitForPreview(editor);
                await CheckParadeMatchesPreview(chart, editor);
                Check(editor.RedGain == 100 && editor.GreenGain == 100 && editor.BlueGain == 100
                    && FindVisuals<AdjustmentControl>(window).Where(control =>
                        control.Label is "Red (%)" or "Green (%)" or "Blue (%)").All(control => control.Value == 100),
                    "Reset did not restore neutral channel gains.");
                Check(editor.RedLuminosity == 0 && editor.GreenLuminosity == 0 && editor.BlueLuminosity == 0
                    && FindVisuals<AdjustmentControl>(window).Where(control =>
                        control.Label is "Red luminosity (%)" or "Green luminosity (%)" or "Blue luminosity (%)")
                        .All(control => control.Value == 0),
                    "Reset did not restore neutral channel luminosity.");
                window.UpdateLayout();
                var bitmap = new RenderTargetBitmap((int)chart.ActualWidth, (int)chart.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(chart);
                byte[] rendered = ReadPixels(bitmap);
                for (int channel = 0; channel < 3; channel++)
                {
                    int colored = 0;
                    for (int i = 0; i < rendered.Length; i += 4)
                        if (rendered[i + 2 - channel] > 1.5 * rendered[i + (3 - channel) % 3]
                            && rendered[i + 2 - channel] > 1.5 * rendered[i + (4 - channel) % 3])
                            colored++;
                    Check(colored > 10, "A parade channel did not render.");
                }
            });
            await TestAsync("Auto RGB updates bound controls, parade, and export without altering the source", async () =>
            {
                editor.Exposure = 3;
                editor.RedGain = 200;
                editor.GreenGain = 170;
                editor.BlueGain = 200;
                editor.RedLuminosity = 15;
                editor.GreenLuminosity = 10;
                editor.BlueLuminosity = 20;
                editor.RotateRight();
                await WaitForPreview(editor);
                var source = ReadPixels(editor.OriginalPreview!);
                var expectedFit = ColorProcessor.AutoFitRgb(source, editor.OriginalPreview!.PixelWidth,
                    editor.OriginalPreview.PixelHeight, EditorSettings(editor));
                editor.ShowOriginal = true;
                var button = FindVisuals<Button>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "AutoRgb");
                Check(button.IsEnabled, "Auto RGB was disabled for an editable photo.");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(editor.IsBusy && !button.IsEnabled, "Auto RGB did not disable conflicting actions during analysis.");
                var timer = Stopwatch.StartNew();
                while (editor.IsBusy && timer.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(20);
                Check(!editor.IsBusy && button.IsEnabled, "Auto RGB did not finish and restore editor controls.");
                var protection = FindVisuals<CheckBox>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "ProtectHighlights");
                Check(editor.ProtectHighlights && protection.IsChecked == true,
                    "Auto RGB did not enable the visible highlight-protection option.");
                await WaitForPreview(editor);
                byte[] output = ReadPixels(editor.Preview!);
                Check(output.SequenceEqual(ColorProcessor.Process(source, editor.OriginalPreview!.PixelWidth,
                    editor.OriginalPreview.PixelHeight, expectedFit)), "The fitted preview did not match Auto RGB.");
                Check(!editor.ShowOriginal && editor.Exposure == 3 && editor.RotationDegrees == 90
                    && source.SequenceEqual(ReadPixels(editor.OriginalPreview!)),
                    "Auto RGB changed the source, exposure, or rotation, or left the corrected result hidden.");
                foreach (var (label, value) in new[]
                {
                    ("Red (%)", editor.RedGain), ("Green (%)", editor.GreenGain), ("Blue (%)", editor.BlueGain),
                    ("Red luminosity (%)", editor.RedLuminosity), ("Green luminosity (%)", editor.GreenLuminosity),
                    ("Blue luminosity (%)", editor.BlueLuminosity)
                })
                    Check(FindVisuals<AdjustmentControl>(window).Single(control => control.Label == label).Value == value,
                        "Auto RGB left a channel control out of sync.");
                await CheckParadeMatchesPreview((RgbParadeControl)window.FindName("ParadeChart"), editor);
                string destination = Path.Combine(TemporaryDirectory, "auto-rgb-export.png");
                await editor.ExportAsync(destination);
                var exported = PhotoService.Load(destination, preview: false);
                Check(exported.Width == editor.Preview!.PixelHeight && exported.Height == editor.Preview.PixelWidth
                    && exported.Pixels.SequenceEqual(output),
                    "Export did not retain the fitted channel settings and rotation.");
                protection.IsChecked = false;
                await WaitForPreview(editor);
                byte[] unprotected = ReadPixels(editor.Preview!);
                Check(!editor.ProtectHighlights && Enumerable.Range(0, output.Length / 4).Any(i =>
                    unprotected[i * 4] == 255),
                    "Disabling highlight protection did not restore the original channel clipping behavior.");
                editor.Reset();
                await WaitForPreview(editor);
            });
            await TestAsync("Closing during Auto RGB cancels analysis without applying stale channel settings", async () =>
            {
                using var closing = new EditorViewModel();
                await closing.LoadAsync(CreateFixture("auto-rgb-close.png", 1600, 900));
                var before = EditorSettings(closing);
                Task fitting = closing.AutoFitRgbAsync();
                closing.Dispose();
                await fitting;
                Check(EditorSettings(closing) == before,
                    "A closed editor received an Auto RGB result.");
            });
            await TestAsync("Parade coalesces continuous frames and clears pending work on clear or close", async () =>
            {
                var chart = new RgbParadeControl { Height = 180 };
                var scopeWindow = new Window
                {
                    Owner = window,
                    Content = chart,
                    Width = 350,
                    Height = 220,
                    ShowInTaskbar = false,
                    ShowActivated = false
                };
                try
                {
                    scopeWindow.Show();
                    BitmapSource? previous = null;
                    int updates = 0;
                    for (int i = 0; i < 60; i++)
                    {
                        chart.Source = new PhotoFrame([0, 0, (byte)i, 255], 1, 1, 96, 96).ToBitmap();
                        await Task.Delay(8);
                        if (chart.RenderedSource is not null && !ReferenceEquals(chart.RenderedSource, previous))
                        {
                            previous = chart.RenderedSource;
                            updates++;
                        }
                    }
                    Check(updates >= 2 && chart.LastError is null, "Continuous frames starved or failed the parade.");
                    var timer = Stopwatch.StartNew();
                    while (!ReferenceEquals(chart.RenderedSource, chart.Source) && timer.Elapsed < TimeSpan.FromSeconds(10))
                        await Task.Delay(20);
                    Check(ReferenceEquals(chart.RenderedSource, chart.Source) && chart.Parade![0, 0, 59] == 1,
                        "Coalescing did not settle on the newest frame.");
                    WriteableBitmap? live = null;
                    for (int i = 0; i < 30; i++)
                    {
                        live = new PhotoFrame([0, (byte)i, 0, 255], 1, 1, 96, 96).UpdateBitmap(live);
                        chart.Source = live;
                        chart.FrameVersion = i + 1;
                        await Task.Delay(8);
                    }
                    timer.Restart();
                    while (chart.RenderedVersion != chart.FrameVersion && timer.Elapsed < TimeSpan.FromSeconds(10))
                        await Task.Delay(20);
                    Check(chart.LastError is null && chart.RenderedVersion == chart.FrameVersion
                        && chart.Parade![1, 0, 29] == 1 && chart.Parade[0, 0, 59] == 0,
                        "A reused mutable display surface produced a stale or unsafe scope snapshot.");
                    chart.Source = new PhotoFrame(Enumerable.Range(0, 96)
                        .SelectMany(_ => new byte[] { 23, 87, 173, 255 }).ToArray(), 96, 1, 96, 96).ToBitmap();
                    timer.Restart();
                    while (!ReferenceEquals(chart.RenderedSource, chart.Source) && timer.Elapsed < TimeSpan.FromSeconds(10))
                        await Task.Delay(20);
                    Check(ReferenceEquals(chart.RenderedSource, chart.Source), "Flat-color scope did not update.");
                    scopeWindow.UpdateLayout();
                    var bitmap = new RenderTargetBitmap((int)chart.ActualWidth, 180, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(chart);
                    byte[] rendered = ReadPixels(bitmap);
                    for (int channel = 0; channel < 3; channel++)
                    {
                        int colored = 0;
                        for (int i = 0; i < rendered.Length; i += 4)
                            if (rendered[i + 2 - channel] > 1.5 * rendered[i + (3 - channel) % 3]
                                && rendered[i + 2 - channel] > 1.5 * rendered[i + (4 - channel) % 3])
                                colored++;
                        Check(colored > 20, "Downscaling dropped a thin constant-level waveform.");
                    }
                    chart.Source = editor.Preview;
                    chart.Source = null;
                    timer.Restart();
                    while (chart.IsUpdating && timer.Elapsed < TimeSpan.FromSeconds(10))
                        await Task.Delay(20);
                    Check(chart.Parade is null && chart.RenderedSource is null && !chart.IsUpdating,
                        "Pending sampling repopulated a cleared source.");
                    chart.Source = editor.Preview;
                    scopeWindow.Close();
                    timer.Restart();
                    while (chart.IsUpdating && timer.Elapsed < TimeSpan.FromSeconds(10))
                        await Task.Delay(20);
                    Check(chart.Parade is null && chart.RenderedSource is null && !chart.IsUpdating,
                        "Sampling continued after the scope window closed.");
                }
                finally
                {
                    scopeWindow.Close();
                }
            });
            await TestAsync("Scope toggle retains histogram and stops hidden parade work", async () =>
            {
                var paradeButton = (RadioButton)window.FindName("ParadeScopeButton");
                var histogramButton = (RadioButton)window.FindName("HistogramScopeButton");
                var parade = (RgbParadeControl)window.FindName("ParadeChart");
                var histogram = (RgbHistogramControl)window.FindName("HistogramChart");
                SelectScope(window, 1);
                await Task.Delay(150);
                Check(editor.ScopeIndex == 1 && histogramButton.IsChecked == true && paradeButton.IsChecked == false,
                    "Choosing Histogram did not switch the scope toggle.");
                editor.RedGain = 120;
                await WaitForPreview(editor);
                await Task.Delay(150);
                Check(histogram.IsVisible && !parade.IsVisible && parade.Parade is null && !parade.IsUpdating,
                    "Selecting histogram did not release and stop the hidden parade.");
                Check(ReferenceEquals(histogram.Histogram, editor.Histogram),
                    "The visible histogram did not receive current bins.");
                SelectScope(window, 0);
                Check(editor.ScopeIndex == 0 && paradeButton.IsChecked == true && histogramButton.IsChecked == false,
                    "Choosing RGB parade did not switch the scope toggle back.");
                await CheckParadeMatchesPreview(parade, editor);
                int calculations = editor.HistogramCalculations;
                editor.RedGain = 110;
                await WaitForPreview(editor);
                Check(editor.HistogramCalculations == calculations && histogram.Histogram is null,
                    $"Hiding the histogram did not stop its calculation and release its binding: "
                    + $"scope {editor.ScopeIndex}, calculations {calculations} -> {editor.HistogramCalculations}, "
                    + $"histogram {(histogram.Histogram is null ? "null" : "retained")}.");
                editor.Reset();
                await WaitForPreview(editor);
                SelectScope(window, 1);
                await Task.Delay(30);
            });
            await TestAsync("Depth unit switching preserves physical depth in bound UI", async () =>
            {
                editor.DepthMeters = 60;
                editor.UnitIndex = 1;
                await Task.Delay(30);
                editor.UnitIndex = 0;
                await Task.Delay(30);
                Check(Math.Abs(editor.DepthMeters - 60) < 1e-10, "Bound depth was clamped by switching units.");
                Check(Math.Abs(editor.Depth - DepthUnits.ToFeet(60)) < 1e-10, "Feet label is incorrect.");
                editor.Depth = 100;
                Check(Math.Abs(editor.DepthMeters - 30.48) < 1e-10, "Setting feet did not update meters.");
            });
            await TestAsync("Original comparison and reset work", async () =>
            {
                editor.ShowOriginal = true;
                var input = PhotoService.Load(Path.Combine(TemporaryDirectory, "source.png"), true);
                Check(ReadPixels(editor.Preview!).SequenceEqual(input.Pixels), "Original comparison is not the source.");
                CheckHistogramMatchesPreview(editor);
                editor.Reset();
                editor.ShowOriginal = false;
                await WaitForPreview(editor);
                Check(Math.Abs(editor.DepthMeters - 15) < 1e-10, "Reset did not restore depth.");
                Check(ReadPixels(editor.Preview!).SequenceEqual(PhotoService.Correct(input, CorrectionSettings.Neutral).Pixels), "Reset did not restore correction.");
                CheckHistogramMatchesPreview(editor);
            });
            await TestAsync("Opening photos restores vertical split without changing layout on failure", async () =>
            {
                foreach (var mode in Enum.GetValues<ComparisonMode>())
                {
                    editor.Comparison = mode;
                    editor.ShowOriginal = true;
                    await editor.LoadAsync(Path.Combine(TemporaryDirectory, "source.png"));
                    Check(editor.IsVerticalSplit && !editor.ShowOriginal,
                        "Opening another photo did not restore vertical split.");
                }
                editor.Comparison = ComparisonMode.Single;
                await editor.LoadAsync(Path.Combine(TemporaryDirectory, "missing.png"));
                Check(!editor.IsSplit, "A failed open changed the comparison layout.");
            });
            await TestAsync("View button selects synchronized side-by-side and single-image views", async () =>
            {
                Image ImageControl(string id) => FindVisuals<Image>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == id);
                var originalImage = ImageControl("OriginalPreview");
                var editedImage = ImageControl("PhotoPreview");
                SelectPreviewView(window, "Side by side");
                await Task.Delay(40);
                window.UpdateLayout();
                Check(editor.IsVerticalSplit && originalImage.IsVisible && editedImage.IsVisible
                    && originalImage.TranslatePoint(new Point(), window).X < editedImage.TranslatePoint(new Point(), window).X,
                    "Original is not left of edited in the vertical layout.");
                Check(Math.Abs(originalImage.TranslatePoint(new Point(), window).Y
                    - editedImage.TranslatePoint(new Point(), window).Y) < 1
                    && ReferenceEquals(originalImage.Source, editor.OriginalPreview)
                    && ReferenceEquals(editedImage.Source, editor.EditedPreview),
                    "Side-by-side panes are misaligned or use the wrong images.");
                SelectPreviewView(window, "Original");
                await Task.Delay(40);
                Check(!editor.IsSplit && editor.ShowOriginal && !originalImage.IsVisible
                    && ReferenceEquals(editedImage.Source, editor.OriginalPreview), "Toggle did not show full-frame original.");
                SelectPreviewView(window, "Color corrected");
                await Task.Delay(40);
                Check(!editor.ShowOriginal && ReferenceEquals(editedImage.Source, editor.EditedPreview),
                    "Toggle did not return to full-frame edited.");
                Throws<ArgumentOutOfRangeException>(() => editor.Comparison = (ComparisonMode)99);
            });
            await TestAsync("Actual sliders update the bound correction in both directions", async () =>
            {
                var warmth = FindVisuals<AdjustmentControl>(window).Single(control => control.Label == "Warmth");
                var slider = FindVisuals<Slider>(warmth).Single();
                slider.Value = -40;
                await Task.Delay(20);
                Check(Math.Abs(editor.Warmth + 40) < 1e-10, "Dragging the slider did not update correction settings.");
                editor.Warmth = 25;
                await Task.Delay(20);
                Check(Math.Abs(slider.Value - 25) < 1e-10, "Settings did not update the slider.");
                editor.Reset();
                await WaitForPreview(editor);
            });
            await TestAsync("Double-clicking slider handles restores only their neutral setting and preserves bindings", async () =>
            {
                var adjustments = FindVisuals<AdjustmentControl>(window).ToArray();
                var depth = FindVisuals<Slider>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "DepthSlider");
                var sliders = adjustments.Select(control => FindVisuals<Slider>(control).Single()).Append(depth).ToArray();
                foreach (var slider in sliders)
                    slider.SetCurrentValue(Slider.ValueProperty, 1.0);

                foreach (var slider in sliders)
                {
                    var thumb = FindVisuals<System.Windows.Controls.Primitives.Thumb>(slider).Single();
                    var rightClick = new System.Windows.Input.MouseButtonEventArgs(
                        System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Right)
                    { RoutedEvent = Control.PreviewMouseDoubleClickEvent };
                    thumb.RaiseEvent(rightClick);
                    Check(slider.Value == 1 && !rightClick.Handled, "A right double-click reset a slider.");
                    var doubleClick = new System.Windows.Input.MouseButtonEventArgs(
                        System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                    { RoutedEvent = Control.PreviewMouseDoubleClickEvent };
                    var adjustment = adjustments.SingleOrDefault(control => FindVisuals<Slider>(control).Single() == slider);
                    double neutral = adjustment?.NeutralValue ?? 0;
                    thumb.RaiseEvent(doubleClick);
                    Check(doubleClick.Handled && slider.Value == neutral, "A handle double-click did not restore its slider's neutral value.");
                    Check(sliders.Where(other => other != slider).All(other => other.Value == 1),
                        "A handle double-click changed another setting.");
                    Check(adjustment != null ? adjustment.Value == neutral : editor.DepthMeters == 0,
                        "A handle double-click did not update the bound setting.");
                    Check(BindingOperations.IsDataBound(slider, Slider.ValueProperty),
                        "A handle double-click replaced the slider binding.");
                    if (adjustment != null)
                        adjustment.SetCurrentValue(AdjustmentControl.ValueProperty, 1.0);
                    else
                        editor.DepthMeters = 1;
                    Check(slider.Value == 1, "The slider stopped following its setting after a double-click.");
                }
                editor.Reset();
                await WaitForPreview(editor);
            });
            await TestAsync("Histogram updates throughout continuous slider editing", async () =>
            {
                int updates = 0;
                void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                {
                    if (args.PropertyName == nameof(EditorViewModel.Histogram))
                    {
                        updates++;
                    }
                }
                editor.PropertyChanged += OnChanged;
                try
                {
                    for (int i = 0; i < 15; i++)
                    {
                        editor.Warmth = -70 + i * 10;
                        await Task.Delay(40);
                        CheckHistogramMatchesPreview(editor);
                    }
                    Check(updates >= 2, "Histogram did not update until editing stopped.");
                    await WaitForPreview(editor);
                    CheckHistogramMatchesPreview(editor);
                    var expected = PhotoService.Correct(PhotoService.Load(Path.Combine(TemporaryDirectory, "source.png"), true), EditorSettings(editor));
                    Check(ReadPixels(editor.Preview!).SequenceEqual(expected.Pixels), "Continuous edits did not finish on the latest settings.");
                }
                finally { editor.PropertyChanged -= OnChanged; }
                editor.Reset();
                await WaitForPreview(editor);
            });
            await TestAsync("Loading another photo replaces both original and corrected histograms", async () =>
            {
                editor.Warmth = 60;
                await editor.LoadAsync(Path.Combine(TemporaryDirectory, "alpha.png"));
                editor.ShowOriginal = true;
                CheckHistogramMatchesPreview(editor);
                Check(editor.Histogram!.SampleCount == 2, "New source histogram retained the previous image's pixels.");
                await WaitForPreview(editor);
                CheckHistogramMatchesPreview(editor);
                editor.ShowOriginal = false;
                CheckHistogramMatchesPreview(editor);
                editor.Reset();
                await editor.LoadAsync(Path.Combine(TemporaryDirectory, "source.png"));
                await WaitForPreview(editor);
            });
            await TestAsync("Failed loads retain the previous photo and report an error", async () =>
            {
                string filename = editor.FileName;
                await editor.LoadAsync(Path.Combine(TemporaryDirectory, "missing.png"));
                Check(editor.HasImage && editor.FileName == filename && !editor.IsBusy, "Failed load lost the current photo.");
                Check(editor.Status.StartsWith("Could not open photo:"), "Load error was hidden.");
                string corrupt = Path.Combine(TemporaryDirectory, "corrupt.jpg");
                await File.WriteAllTextAsync(corrupt, "not a photo");
                await editor.LoadAsync(corrupt);
                Check(editor.HasImage && editor.Status.StartsWith("Could not open photo:"), "Corrupt photo errors were not handled.");
                CheckHistogramMatchesPreview(editor);
            });
            await TestAsync("Export snapshots settings even while showing original", async () =>
            {
                editor.ShowOriginal = true;
                string output = Path.Combine(TemporaryDirectory, "editor-export.png");
                await editor.ExportAsync(output);
                var result = PhotoService.Load(output, false);
                var expected = PhotoService.Correct(PhotoService.Load(Path.Combine(TemporaryDirectory, "source.png"), false), EditorSettings(editor));
                Check(result.Pixels.SequenceEqual(expected.Pixels), "Export used original or stale preview.");
                Check(editor.Status.StartsWith("Saved ") && editor.CanExport, "Export did not finish cleanly.");
                await editor.ExportAsync(Path.Combine(TemporaryDirectory, "source.png"));
                Check(editor.Status.StartsWith("Could not export photo:"), "Original overwrite error was hidden.");
            });
            Test("XAML bindings resolve without errors", () =>
            {
                listener.Flush();
                Check(string.IsNullOrWhiteSpace(errors.ToString()), errors.ToString());
                Check(FindVisuals<Slider>(window).Count(control => control.IsHitTestVisible) == 19,
                    "Not all interactive adjustment, comparison, and timeline sliders were rendered.");
            });
            Test("RGB chart renders all three channels and handles an empty histogram", () =>
            {
                var chart = FindVisuals<RgbHistogramControl>(window).Single();
                var bitmap = new RenderTargetBitmap((int)chart.ActualWidth, (int)chart.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(chart);
                var pixels = ReadPixels(bitmap);
                bool red = false, green = false, blue = false;
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    red |= pixels[i + 2] > 100 && pixels[i + 2] > pixels[i + 1] * 1.3;
                    green |= pixels[i + 1] > 100 && pixels[i + 1] > pixels[i + 2] * 1.3;
                    blue |= pixels[i] > 100 && pixels[i] > pixels[i + 1] * 1.3;
                }
                Check(red && green && blue, "Chart is missing a rendered RGB channel.");
                var empty = new RgbHistogramControl { Width = 256, Height = 100, Histogram = RgbHistogram.Calculate([]) };
                empty.Measure(new Size(256, 100));
                empty.Arrange(new Rect(0, 0, 256, 100));
                new RenderTargetBitmap(256, 100, 96, 96, PixelFormats.Pbgra32).Render(empty);
            });
            Test("Histogram smoothing reduces comb patterns without changing counts or clipping endpoints", () =>
            {
                int[] bins = Enumerable.Range(0, 256).Select(i => i % 2 == 0 ? 100 : 0).ToArray();
                var original = (int[])bins.Clone();
                double rawVariation = 0, smoothVariation = 0;
                for (int i = 3; i < 254; i++)
                {
                    rawVariation += Math.Abs(bins[i] - bins[i - 1]);
                    smoothVariation += Math.Abs(RgbHistogramControl.GetDisplayCount(bins, i, true)
                        - RgbHistogramControl.GetDisplayCount(bins, i - 1, true));
                    Check(RgbHistogramControl.GetDisplayCount(bins, i, false) == bins[i],
                        "Disabling smoothing did not restore exact counts.");
                }
                Check(smoothVariation < rawVariation / 4, "Smoothing did not suppress the alternating-bin comb.");
                Check(RgbHistogramControl.GetDisplayCount(bins, 0, true) == bins[0]
                    && RgbHistogramControl.GetDisplayCount(bins, 255, true) == bins[255],
                    "Smoothing hid an endpoint clipping spike.");
                Check(bins.SequenceEqual(original), "Smoothing changed the original histogram.");
                Array.Fill(bins, 37);
                Check(Enumerable.Range(0, 256).All(i => RgbHistogramControl.GetDisplayCount(bins, i, true) == 37),
                    "Smoothing changed a flat distribution, including its boundary bins.");
            });
            Test("A bright histogram remains readable despite an isolated black spike", () =>
            {
                var pixels = new byte[64_000 * 4];
                for (int i = 0; i < 64_000; i++)
                {
                    byte value = i < 10_000 ? (byte)0 : (byte)(160 + (i - 10_000) % 96);
                    pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = value;
                    pixels[i * 4 + 3] = 255;
                }
                var histogram = RgbHistogram.Calculate(pixels);
                Check(histogram.Red[0] == 10_000 && histogram.Red.Skip(160).Sum() == 54_000,
                    "The mostly bright fixture was incorrectly counted as dark.");
                var chart = new RgbHistogramControl { Width = 256, Height = 100, Histogram = histogram };
                int CurveTop()
                {
                    chart.Measure(new Size(256, 100));
                    chart.Arrange(new Rect(0, 0, 256, 100));
                    var bitmap = new RenderTargetBitmap(256, 100, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(chart);
                    var rendered = ReadPixels(bitmap);
                    return Enumerable.Range(0, 100).First(y =>
                        rendered[(y * 256 + 200) * 4 + 2] > 100);
                }
                int top = CurveTop();
                Check(top < 60, $"The bright distribution was flattened to the baseline (curve starts at y={top}/100).");
                chart.UseLogarithmicScale = false;
                Check(CurveTop() > 85, "Linear counts did not retain the proportional frequency scale.");
                Check(ReferenceEquals(chart.Histogram, histogram) && histogram.Red[0] == 10_000
                    && histogram.Red.Skip(160).Sum() == 54_000, "Display scaling modified the actual bins.");
                chart.Histogram = RgbHistogram.Calculate([0, 0, 0, 255]);
                chart.UseLogarithmicScale = true;
                var black = new RenderTargetBitmap(256, 100, 96, 96, PixelFormats.Pbgra32);
                black.Render(chart);
            });
            await TestAsync("Histogram scale toggle redraws without changing the displayed photo", async () =>
            {
                var chart = FindVisuals<RgbHistogramControl>(window).Single();
                var toggle = FindVisuals<CheckBox>(window).Single(control => Equals(control.Content, "Log scale"));
                var preview = editor.Preview;
                var histogram = editor.Histogram;
                Check(chart.UseLogarithmicScale && toggle.IsChecked == true, "The default scale is not clearly selected.");
                toggle.IsChecked = false;
                await Task.Delay(20);
                Check(!chart.UseLogarithmicScale, "Scale toggle did not update the chart.");
                toggle.IsChecked = true;
                await Task.Delay(20);
                Check(chart.UseLogarithmicScale, "Scale toggle did not restore logarithmic counts.");
                Check(ReferenceEquals(editor.Preview, preview) && ReferenceEquals(editor.Histogram, histogram),
                    "Changing the scale reprocessed the photo or changed its histogram.");
            });
            await TestAsync("Histogram smoothing toggle defaults on without changing the displayed photo", async () =>
            {
                var chart = FindVisuals<RgbHistogramControl>(window).Single();
                var toggle = FindVisuals<CheckBox>(window).Single(control => Equals(control.Content, "Smooth"));
                var preview = editor.Preview;
                var histogram = editor.Histogram;
                Check(chart.UseSmoothing && toggle.IsChecked == true, "Histogram smoothing was not enabled by default.");
                foreach (bool enabled in new[] { false, true })
                {
                    toggle.IsChecked = enabled;
                    await Task.Delay(20);
                    Check(chart.UseSmoothing == enabled, "Smoothing toggle did not update the chart.");
                }
                Check(ReferenceEquals(editor.Preview, preview) && ReferenceEquals(editor.Histogram, histogram),
                    "Changing smoothing reprocessed the photo or changed its histogram.");
            });
            await TestAsync("Dive conditions dim with a hint until Color recovery or Apply Red Filter uses them", async () =>
            {
                double strength = editor.Strength, red = editor.RedReconstruction, depth = editor.DepthMeters;
                var hint = (TextBlock)window.FindName("DiveConditionsHint");
                var inputs = new[] { "DepthRow" }
                    .Select(name => (FrameworkElement)window.FindName(name)).ToArray();
                var recovery = FindVisuals<AdjustmentControl>(window).Single(control => control.Label == "Color recovery (%)");
                try
                {
                    editor.Strength = 0;
                    editor.RedReconstruction = 0;
                    await Task.Delay(20);
                    Check(!editor.DiveConditionsActive && hint.Visibility == Visibility.Visible,
                        "The hint is hidden while Color recovery and Apply Red Filter are both 0.");
                    Check(inputs.All(input => input.Opacity < 0.6 && input.IsEnabled) && recovery.Opacity == 1,
                        "Unused dive-condition inputs are not dimmed, are locked, or dimmed the wrong control.");
                    editor.DepthMeters = depth == 20 ? 25 : 20;
                    Check(editor.DepthMeters is 20 or 25 && !editor.DiveConditionsActive,
                        "Depth could not be preset while dive conditions are inactive.");
                    foreach (var (recoveryValue, redValue) in new[] { (50.0, 0.0), (0.0, 50.0) })
                    {
                        editor.Strength = recoveryValue;
                        editor.RedReconstruction = redValue;
                        await Task.Delay(20);
                        Check(editor.DiveConditionsActive && hint.Visibility == Visibility.Collapsed
                            && inputs.All(input => input.Opacity == 1),
                            "Dive conditions stayed dimmed while a depth-aware correction was active.");
                    }
                }
                finally
                {
                    editor.Strength = strength;
                    editor.RedReconstruction = red;
                    editor.DepthMeters = depth;
                }
            });
            await TestAsync("Adjustment pane scrolls and dropdown labels have readable contrast", async () =>
            {
                var viewer = FindVisuals<ScrollViewer>(window).Single(control => control.ScrollableHeight > 0);
                viewer.ScrollToEnd();
                await Task.Delay(40);
                Check(viewer.VerticalOffset > 0, "Lower adjustment controls cannot be reached.");
                viewer.ScrollToHome();
                await Task.Delay(40);
                window.UpdateLayout();
                var depthRow = (FrameworkElement)window.FindName("DepthRow");
                var recovery = FindVisuals<AdjustmentControl>(window).Single(control => control.Label == "Color recovery (%)");
                var gains = new[] { "Red (%)", "Green (%)", "Blue (%)" }
                    .Select(label => FindVisuals<AdjustmentControl>(window).Single(control => control.Label == label)).ToArray();
                double previousBottom = double.NegativeInfinity;
                foreach (var gain in gains)
                {
                    double top = gain.TranslatePoint(new Point(), window).Y;
                    Check(top >= previousBottom && top < depthRow.TranslatePoint(new Point(), window).Y,
                        "Channel controls are not ordered before Underwater recovery.");
                    previousBottom = top + gain.ActualHeight;
                }
                Check(recovery.TranslatePoint(new Point(), window).Y < depthRow.TranslatePoint(new Point(), window).Y,
                    "Color recovery should precede the depth it enables.");
                var rgb = FindVisuals<AdjustmentControl>(window).Where(control =>
                    control.Label is "Red (%)" or "Green (%)" or "Blue (%)"
                    or "Red luminosity (%)" or "Green luminosity (%)" or "Blue luminosity (%)").ToArray();
                Check(rgb.Length == 6 && rgb.All(control => control.IsCompact && control.ActualHeight <= 22),
                    "RGB controls did not use compact single-row layouts.");
                var quick = FindVisuals<AdjustmentControl>((FrameworkElement)window.FindName("QuickAdjustmentsContent")).ToArray();
                Check(quick.Length == 7 && quick.All(control => control.IsCompact && control.CompactLabel == control.Label
                    && control.ActualHeight is > 0 and <= 22),
                    "Quick adjustments did not show each setting on one row.");
                foreach (var control in rgb)
                {
                    var slider = FindVisuals<Slider>(control).Single();
                    Check(slider.ActualWidth >= 150 && slider.ActualHeight >= 14
                        && System.Windows.Automation.AutomationProperties.GetName(slider) == control.Label,
                        "A compact RGB slider is too narrow, clipped, or lost its accessible name.");
                    Check(FindVisuals<TextBlock>(control).Any(label => label.Text == control.CompactLabel),
                        "A compact RGB slider lost its visible channel label.");
                }
                var adjustments = FindVisuals<AdjustmentControl>(window).ToArray();
                foreach (var control in adjustments)
                {
                    var slider = FindVisuals<Slider>(control).Single();
                    var label = FindVisuals<TextBlock>(control).Single(block => block.Text == (control.IsCompact ? control.CompactLabel : control.Label));
                    Check(slider.ActualWidth >= 80,
                        $"The {control.Label} slider is too narrow.");
                    var text = new FormattedText(label.Text, System.Globalization.CultureInfo.CurrentCulture,
                        label.FlowDirection, new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch),
                        label.FontSize, label.Foreground, VisualTreeHelper.GetDpi(label).PixelsPerDip);
                    Check(label.ActualWidth >= text.Width
                        && (!control.IsCompact || Math.Abs(label.TranslatePoint(new Point(0, label.ActualHeight / 2), control).Y
                            - slider.TranslatePoint(new Point(0, slider.ActualHeight / 2), control).Y) < 1),
                        $"The {control.Label} label is clipped or misplaced.");
                    Check(System.Windows.Automation.AutomationProperties.GetName(slider) == control.Label,
                        $"The {control.Label} slider lost its accessible name.");
                }
                var luminosities = new[] { "Red luminosity (%)", "Green luminosity (%)", "Blue luminosity (%)" }
                    .Select(label => adjustments.Single(control => control.Label == label)).ToArray();
                previousBottom = gains[^1].TranslatePoint(new Point(0, gains[^1].ActualHeight), window).Y;
                foreach (var luminosity in luminosities)
                {
                    double top = luminosity.TranslatePoint(new Point(), window).Y;
                    Check(top >= previousBottom,
                        "RGB luminosity is not below RGB gain.");
                    previousBottom = top + luminosity.ActualHeight;
                }
                var depth = FindVisuals<Slider>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "DepthSlider");
                Check(depth.ActualHeight <= 22 && depth.ActualWidth >= 80,
                    "Depth did not use a usable compact slider.");
                foreach (var combo in FindVisuals<ComboBox>(window).Where(control => control.SelectedItem is not null))
                {
                    var label = FindVisuals<TextBlock>(combo).First(block => !string.IsNullOrEmpty(block.Text));
                    Check(label.Foreground is SolidColorBrush brush && brush.Color.R < 100,
                        "A dropdown label has light text on a light background.");
                }
            });
            await RunVideoEditorTests(editor, window);
            Test("Video UI bindings resolve without errors", () =>
            {
                listener.Flush();
                Check(string.IsNullOrWhiteSpace(errors.ToString()), errors.ToString());
            });
            string? screenshot = Environment.GetEnvironmentVariable("DIVECLEAR_TEST_SCREENSHOT");
            if (!string.IsNullOrEmpty(screenshot))
            {
                await Task.Delay(150);
                var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(window);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(screenshot);
                encoder.Save(stream);
            }
        }
        finally
        {
            window.Close();
            PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
            listener.Dispose();
        }
    }

    private static IEnumerable<T> FindVisuals<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T result)
                yield return result;
            foreach (var nested in FindVisuals<T>(child))
                yield return nested;
        }
    }

    // Chooses a scope as a click on its toggle segment does, keeping the segment's two-way binding.
    private static void SelectScope(FrameworkElement window, int index) =>
        ((RadioButton)window.FindName(index == 0 ? "ParadeScopeButton" : "HistogramScopeButton"))
            .SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, true);

    private static async Task RunPlaybackStallTests()
    {
        string source = Path.Combine(TemporaryDirectory, "playback-stall.mp4");
        await RunVideoToolAsync("ffmpeg",
        [
            "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=128x72:rate=10:duration=3",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", source
        ]);
        foreach (var (trimmed, atEnd) in new[] { (false, false), (false, true), (true, true) })
            await TestAsync($"{(trimmed ? "Trimmed" : "Full")} playback resumes with the next frame after a long UI stall {(atEnd ? "at the loop boundary" : "mid-clip")}", async () =>
            {
                var window = new MainWindow();
                var editor = window.Editor;
                bool stalled = false;
                double stallAt = 0.8;
                var resumed = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
                void ObserveFrame(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                {
                    if (args.PropertyName != nameof(EditorViewModel.FramePosition) || !editor.IsPlaying)
                        return;
                    if (!stalled && Math.Abs(editor.FramePosition - stallAt) < 0.000001)
                    {
                        stalled = true;
                        Thread.Sleep(1400);
                    }
                    else if (stalled)
                        resumed.TrySetResult(editor.FramePosition);
                }
                window.Show();
                try
                {
                    await editor.LoadAsync(source);
                    editor.PausePlayback();
                    await WaitForPreview(editor);
                    if (trimmed)
                    {
                        editor.CutVideoAt(0.4, true);
                        await WaitForPreview(editor);
                        editor.CutVideoAt(2.6, false);
                        await WaitForPreview(editor);
                    }
                    if (atEnd)
                        stallAt = editor.VideoMaximum;
                    editor.VideoPosition = stallAt - 0.2;
                    await WaitForPreview(editor);
                    editor.PropertyChanged += ObserveFrame;
                    editor.StartPlayback();
                    double firstAfterStall = await resumed.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    double expected = atEnd ? editor.VideoMinimum : stallAt + editor.VideoFrameStep;
                    Check(Math.Abs(firstAfterStall - expected) < 0.000001,
                        $"Playback jumped to {firstAfterStall:F3}s after the stall instead of showing the next frame at {expected:F3}s.");
                    Check(editor.PlaybackDiagnostics.RecentSlowFrames.Any(timing => timing.Bindings >= 1300
                        && timing.DecodedFrameWait < 500 && timing.LargestStage.Stage == "UI updates/bindings"),
                        "The deliberately blocked UI callback was misattributed to decoder readiness or another playback stage.");
                }
                finally
                {
                    editor.PropertyChanged -= ObserveFrame;
                    window.Close();
                }
            });
        await TestAsync("Read-ahead playback propagates decoder errors, validates buffers, and cancels during startup", async () =>
        {
            var info = await VideoService.ProbeAsync(source);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await ThrowsAsync<ArgumentException>(async () =>
            {
                await foreach (var _ in VideoService.ReadPlaybackBufferedAsync(info, 0, () => new byte[4], timeout.Token, loop: true)) { }
            });
            byte[] pixels = new byte[128 * 72 * 4];
            await ThrowsAsync<InvalidDataException>(async () =>
            {
                await foreach (var _ in VideoService.ReadPlaybackBufferedAsync(info with { Path = source + ".missing" },
                    0, () => pixels, timeout.Token, loop: true)) { }
            });
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await ThrowsAsync<OperationCanceledException>(async () =>
            {
                await foreach (var _ in VideoService.ReadPlaybackBufferedAsync(info, 0, () => pixels, cancellation.Token, loop: true)) { }
            });
        });
    }

    private static async Task RunVideoTrimTests()
    {
        await TestAsync("Timeline transport buttons seek within the playable range and preserve playback mode", async () =>
        {
            string source = Path.Combine(TemporaryDirectory, "timeline-transport.mp4");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=64x48:rate=5:duration=30",
                    "-c:v", "libx264", "-pix_fmt", "yuv420p", source]);
            var window = new MainWindow();
            var editor = window.Editor;
            window.Show();
            try
            {
                await editor.LoadAsync(source);
                Button TransportButton(string name) => FindVisuals<Button>(window).Single(button =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(button) == name);
                void Click(string name) => TransportButton(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Click("VideoPlaybackToggle");
                await WaitForPreview(editor);
                var transport = (WrapPanel)window.FindName("VideoTransportControls");
                string[] expectedButtons = ["VideoStart", "VideoBack10", "VideoBack5", "VideoPlaybackToggle", "VideoForward5", "VideoForward10"];
                Check(transport.Children.OfType<Button>().Select(System.Windows.Automation.AutomationProperties.GetAutomationId)
                    .SequenceEqual(expectedButtons), "The timeline transport controls are missing or out of order.");
                Check(!FindVisuals<Button>(window).Any(button =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(button) == "VideoPlayback"),
                    "The old left-side play/pause button is still present.");
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                window.UpdateLayout();
                var timeline = (Slider)window.FindName("VideoTimeline");
                var toggle = TransportButton("VideoPlaybackToggle");
                var playIcon = ((System.Windows.Shapes.Path)toggle.Content).Data;
                void CheckToggle(string label)
                {
                    Check(System.Windows.Automation.AutomationProperties.GetName(toggle) == label
                        && !FindVisuals<TextBlock>(toggle).Any()
                        && ReferenceEquals(((System.Windows.Shapes.Path)toggle.Content).Data, playIcon) == (label == "Play"),
                        "The icon-only playback toggle did not update its symbol and accessible name together.");
                }
                CheckToggle("Play");
                Check(timeline.ActualHeight >= 32, "The timeline's click target was not enlarged.");
                var thinTrack = (Border)timeline.Template.FindName("VideoPlayableTrack", timeline);
                Check(thinTrack.ActualHeight == 4, "Enlarging the hit target also thickened the visible timeline.");
                foreach (double x in new[] { timeline.ActualWidth * 0.1, timeline.ActualWidth * 0.5, timeline.ActualWidth * 0.9 })
                    foreach (double y in new[] { 2d, timeline.ActualHeight - 2 })
                        Check(timeline.InputHitTest(new Point(x, y)) is Visual hit && timeline.IsAncestorOf(hit),
                            "The enlarged timeline contains an unclickable area above or below the visible line.");
                var preview = (FrameworkElement)window.FindName("PreviewSurface");
                double timelineBottom = timeline.TranslatePoint(new Point(0, timeline.ActualHeight), window).Y;
                double previewLeft = preview.TranslatePoint(new Point(), window).X;
                foreach (string name in expectedButtons)
                {
                    var button = TransportButton(name);
                    var point = button.TranslatePoint(new Point(), window);
                    Check(button.IsVisible && button.IsEnabled && FindVisuals<System.Windows.Shapes.Path>(button).Any()
                        && point.Y >= timelineBottom && point.X >= previewLeft
                        && point.X + button.ActualWidth <= previewLeft + preview.ActualWidth,
                        $"{name} lacks an icon or is clipped/misplaced at the minimum window size.");
                }
                editor.VideoPosition = 15;
                await WaitForPreview(editor);
                foreach (var (name, expected) in new[]
                {
                    ("VideoBack10", 5d), ("VideoForward10", 15d), ("VideoBack5", 10d),
                    ("VideoForward5", 15d), ("VideoStart", 0d), ("VideoBack10", 0d)
                })
                {
                    Click(name);
                    await WaitForPreview(editor);
                    Check(!editor.IsPlaying && Math.Abs(editor.FramePosition - expected) < 0.001,
                        $"{name} sought to {editor.FramePosition} instead of {expected}, or started playback.");
                }
                editor.VideoPosition = 26;
                await WaitForPreview(editor);
                Click("VideoForward10");
                await WaitForPreview(editor);
                Check(!editor.IsPlaying && Math.Abs(editor.FramePosition - editor.VideoMaximum) < 0.001,
                    "Skipping beyond the full video did not stop at its last frame.");
                editor.CutVideoAt(8, true);
                await WaitForPreview(editor);
                editor.CutVideoAt(22, false);
                await WaitForPreview(editor);
                editor.VideoPosition = 12;
                await WaitForPreview(editor);
                Click("VideoBack10");
                await WaitForPreview(editor);
                Check(!editor.IsPlaying && editor.FramePosition == 8,
                    "Skipping left of a trimmed clip restarted playback instead of clamping to its start.");
                Click("VideoForward10");
                await WaitForPreview(editor);
                Click("VideoForward5");
                await WaitForPreview(editor);
                Check(!editor.IsPlaying && Math.Abs(editor.FramePosition - editor.VideoMaximum) < 0.001,
                    "Skipping right of a trimmed clip restarted it instead of clamping to its last frame.");
                Click("VideoStart");
                await WaitForPreview(editor);
                Check(!editor.IsPlaying && editor.FramePosition == 8, "Start did not seek to the retained clip's start.");
                Click("VideoPlaybackToggle");
                await WaitForPlaybackFrame(editor, 8.2);
                CheckToggle("Stop");
                double target = editor.VideoPosition + 5;
                Click("VideoForward5");
                await WaitForPreview(editor);
                Check(editor.IsPlaying && Math.Abs(editor.FramePosition - target) < 0.21,
                    "Skipping while playing failed to seek five seconds ahead and resume.");
                Click("VideoBack10");
                Click("VideoForward5");
                await WaitForPreview(editor);
                Check(editor.IsPlaying && Math.Abs(editor.FramePosition - 13) < 0.21,
                    "Rapid skip clicks did not coalesce or preserve playback mode.");
                Click("VideoForward10");
                Click("VideoPlaybackToggle");
                await WaitForPreview(editor);
                CheckToggle("Play");
                Check(!editor.IsPlaying && Math.Abs(editor.FramePosition - editor.VideoMaximum) < 0.001,
                    "Pause during a pending skip resumed playback or discarded the seek.");
                await editor.LoadAsync(CreateFixture("timeline-transport-photo.png", 4, 4));
                await WaitForPreview(editor);
                Check(!transport.IsVisible && expectedButtons.All(name => !TransportButton(name).IsEnabled),
                    "Video transport buttons remained visible or enabled for a photo.");
            }
            finally { window.Close(); }
        });
        await TestAsync("Right-clicking the timeline thumb cuts at its source time, not its local pixel position", async () =>
        {
            string timelineSource = Path.Combine(TemporaryDirectory, "timeline-cut-coordinates.mp4");
            await RunVideoToolAsync("ffmpeg",
            [
                "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=64x48:rate=60000/1001:duration=16",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", timelineSource
            ]);
            byte[] originalBytes = await File.ReadAllBytesAsync(timelineSource);
            var window = new MainWindow();
            var editor = window.Editor;
            window.Show();
            try
            {
                await editor.LoadAsync(timelineSource);
                editor.PausePlayback();
                await WaitForPreview(editor);
                editor.VideoPosition = 13;
                await WaitForPreview(editor);
                window.UpdateLayout();
                var timeline = (Slider)window.FindName("VideoTimeline");
                var track = (System.Windows.Controls.Primitives.Track)timeline.Template.FindName("PART_Track", timeline);
                var constructor = typeof(ContextMenuEventArgs).GetConstructors(
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Single(candidate => candidate.GetParameters().Length == 4);
                void RaiseOpening(UIElement origin, Point point)
                {
                    // WPF supplies context-menu coordinates relative to the original hit-tested element.
                    var args = (ContextMenuEventArgs)constructor.Invoke([origin, true, point.X, point.Y]);
                    origin.RaiseEvent(args);
                }
                Point thumbCenter = new(track.Thumb.ActualWidth / 2, track.Thumb.ActualHeight / 2);
                var thumbChild = FindVisuals<FrameworkElement>(track.Thumb).Last();
                foreach (UIElement origin in new UIElement[] { timeline, track, track.Thumb, thumbChild })
                {
                    RaiseOpening(origin, track.Thumb.TranslatePoint(thumbCenter, origin));
                    string header = ((MenuItem)window.FindName("VideoCutPoint")).Header.ToString()!;
                    Check(header.Contains("00:00:12.996"),
                        $"A menu opened from {origin.GetType().Name} mapped 13 seconds to '{header}'.");
                }
                foreach (double y in new[] { 2d, timeline.ActualHeight - 2 })
                {
                    double x = track.Thumb.TranslatePoint(thumbCenter, timeline).X;
                    var point = new Point(x - track.Thumb.ActualWidth, y);
                    var origin = (UIElement)timeline.InputHitTest(point);
                    RaiseOpening(origin, timeline.TranslatePoint(point, origin));
                    double expected = editor.SnapVideoCutPosition(track.ValueFromPoint(timeline.TranslatePoint(point, track)));
                    Check(((MenuItem)window.FindName("VideoCutPoint")).Header.ToString()!
                        .Contains(TimeSpan.FromSeconds(expected).ToString("hh\\:mm\\:ss\\.fff")),
                        "Right-clicking the expanded timeline hit area used the wrong timestamp.");
                }
                RaiseOpening(track.Thumb, thumbCenter);
                ((MenuItem)window.FindName("CutVideoRight")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await WaitForPreview(editor);
                Check(editor.VideoDuration is > 12.98 and < 13.02,
                    $"Cutting right at 13 seconds retained {editor.VideoDuration:F3}s instead of about 13s.");
                string output = Path.Combine(TemporaryDirectory, "timeline-cut-export.mp4");
                await editor.ExportAsync(output);
                Check((await VideoService.ProbeAsync(output)).DurationSeconds is > 12.95 and < 13.05,
                    "The exported edited video did not retain the correctly positioned cut.");
                editor.RestoreVideoCuts();
                await WaitForPreview(editor);
                editor.VideoPosition = 13;
                await WaitForPreview(editor);
                window.UpdateLayout();
                RaiseOpening(track.Thumb, thumbCenter);
                ((MenuItem)window.FindName("CutVideoLeft")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await WaitForPreview(editor);
                Check(editor.VideoMinimum is > 12.98 and < 13.02 && editor.VideoDuration is > 2.98 and < 3.05,
                    "Cutting left from the thumb did not retain the final three seconds.");
                editor.RestoreVideoCuts();
                await WaitForPreview(editor);
                editor.VideoPosition = 7;
                await WaitForPreview(editor);
                RaiseOpening(timeline, new Point(-1, -1));
                Check(((MenuItem)window.FindName("VideoCutPoint")).Header.ToString()!.Contains("00:00:07.007"),
                    "Keyboard context-menu opening stopped using the playhead.");
                Check((await File.ReadAllBytesAsync(timelineSource)).SequenceEqual(originalBytes),
                    "A timeline cut or export changed the original video.");
            }
            finally { window.Close(); }
        });
        string source = Path.Combine(TemporaryDirectory, "video cuts.mp4");
        await RunVideoToolAsync("ffmpeg",
        [
            "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=64x48:rate=5:duration=2",
            "-f", "lavfi", "-i", "aevalsrc=sin(2*PI*if(lt(t\\,1)\\,440\\,880)*t):s=48000:d=2",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", source
        ]);
        byte[] sourceBytes = await File.ReadAllBytesAsync(source);
        var info = await VideoService.ProbeAsync(source);
        var trimmed = info with { TrimStartSeconds = 1, TrimEndSeconds = 1.8 };
        await TestAsync("Edited video export trims frames and matching audio without modifying the source", async () =>
        {
            string output = Path.Combine(TemporaryDirectory, "trimmed-export.mp4");
            var settings = CorrectionSettings.Neutral with { Warmth = 0.3 };
            await VideoService.ExportAsync(trimmed, output, settings, rotationDegrees: 90);
            var exported = await VideoService.ProbeAsync(output);
            Check(exported.Width == 48 && exported.Height == 64 && Math.Abs(exported.DurationSeconds - 0.8) < 0.05,
                "The trimmed export retained discarded frames, lost rotation, or changed the retained duration.");
            var expected = PhotoService.Correct(await VideoService.ReadFrameAsync(info, 1, false), settings).ToBitmap(90);
            var actual = await VideoService.ReadFrameAsync(exported, 0, false);
            byte[] expectedPixels = ReadPixels(expected);
            double error = Enumerable.Range(0, actual.Pixels.Length).Where(i => i % 4 != 3)
                .Average(i => Math.Abs(actual.Pixels[i] - expectedPixels[i]));
            Check(error < 12, $"Trimmed export did not start at the cut frame with the current corrections ({error:F2}).");
            string audio = Path.Combine(TemporaryDirectory, "trimmed-audio.raw");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-i", output, "-map", "0:a:0", "-t", "0.4", "-ac", "1", "-ar", "8000", "-f", "s16le", audio]);
            byte[] samples = await File.ReadAllBytesAsync(audio);
            int crossings = 0;
            for (int i = 2; i < samples.Length; i += 2)
                if ((BitConverter.ToInt16(samples, i) >= 0) != (BitConverter.ToInt16(samples, i - 2) >= 0))
                    crossings++;
            double frequency = crossings * 8000.0 / samples.Length;
            Check(frequency is > 800 and < 950, $"The audio was not cut at the matching source time ({frequency:F1} Hz).");
            Check((await File.ReadAllBytesAsync(source)).SequenceEqual(sourceBytes), "Trimming overwrote the source video.");
            await ThrowsAsync<IOException>(() => VideoService.ExportAsync(trimmed, source, settings));
            foreach (var invalid in new[]
            {
                info with { TrimStartSeconds = -1 }, info with { TrimEndSeconds = 3 },
                info with { TrimStartSeconds = 1, TrimEndSeconds = 1 },
                info with { TrimEndSeconds = double.NaN }
            })
                await ThrowsAsync<ArgumentOutOfRangeException>(() => VideoService.ExportAsync(invalid, output, settings));
        });
        await TestAsync("Trimmed playback loops only retained frames, protects buffers, and cancels prefetched decoding", async () =>
        {
            var expected = new List<byte[]>();
            await foreach (var (frame, position) in VideoService.ReadPlaybackAsync(trimmed, 1))
            {
                Check(position >= 1 && position < 1.8, "Trimmed decoding emitted a discarded timestamp.");
                expected.Add(frame.Pixels);
            }
            Check(expected.Count == 4, "Trimmed decoding emitted the wrong number of frames.");
            byte[] first = new byte[64 * 48 * 4], second = new byte[first.Length];
            byte[]? retained = null, snapshot = null;
            int count = 0;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await foreach (var (frame, position) in VideoService.ReadPlaybackBufferedAsync(
                trimmed, 1.2, () => ReferenceEquals(retained, first) ? second : first, timeout.Token, loop: true))
            {
                Check(retained is null || retained.SequenceEqual(snapshot!),
                    "Prefetching the next trimmed loop overwrote a displayed frame.");
                int index = (count + 1) % expected.Count;
                Check(frame.Pixels.SequenceEqual(expected[index]) && Math.Abs(position - (1 + index * 0.2)) < 0.000001,
                    $"A trimmed loop emitted discarded or misordered frames at index {count}.");
                retained = frame.Pixels;
                snapshot = (byte[])retained.Clone();
                if (++count == 11)
                    break;
            }
            Check(count == 11, "Trimmed playback stopped instead of looping.");
            using var cancellation = new CancellationTokenSource();
            await ThrowsAsync<OperationCanceledException>(async () =>
            {
                await foreach (var _ in VideoService.ReadPlaybackBufferedAsync(trimmed, 1, () => first, cancellation.Token, loop: true))
                    cancellation.Cancel();
            });
        });
        await TestAsync("Trimmed silent exports, canceled exports, and corrected review preserve the expected files", async () =>
        {
            string silent = Path.Combine(TemporaryDirectory, "silent-trim-source.mp4");
            await RunVideoToolAsync("ffmpeg", ["-v", "error", "-i", source, "-c:v", "copy", "-an", silent]);
            var silentInfo = await VideoService.ProbeAsync(silent);
            string output = Path.Combine(TemporaryDirectory, "silent-trim-export.mp4");
            await VideoService.ExportAsync(silentInfo with { TrimStartSeconds = 0.4, TrimEndSeconds = 1.4 }, output, CorrectionSettings.Neutral);
            Check(Math.Abs((await VideoService.ProbeAsync(output)).DurationSeconds - 1) < 0.05, "Cutting a silent video lost its retained range.");
            using var metadata = JsonDocument.Parse(await RunVideoToolAsync("ffprobe", ["-v", "error", "-show_streams", "-of", "json", output]));
            Check(metadata.RootElement.GetProperty("streams").EnumerateArray().All(stream => stream.GetProperty("codec_type").GetString() != "audio"),
                "A silent trimmed export gained an audio stream.");
            using var cancellation = new CancellationTokenSource();
            string canceled = Path.Combine(TemporaryDirectory, "canceled-trim.mp4");
            await ThrowsAsync<OperationCanceledException>(() => VideoService.ExportAsync(trimmed, canceled, CorrectionSettings.Neutral,
                new InlineProgress(_ => cancellation.Cancel()), cancellation.Token));
            Check(!File.Exists(canceled) && Directory.GetFiles(TemporaryDirectory, "canceled-trim.mp4.*.mp4").Length == 0,
                "Canceling a trimmed export left partial output.");
            bool recycled = false;
            using var editor = new EditorViewModel(_ =>
            {
                recycled = true;
                return Task.CompletedTask;
            });
            string reviewSource = Path.Combine(TemporaryDirectory, "review video cuts.mp4");
            File.Copy(source, reviewSource);
            await editor.LoadAsync(reviewSource);
            editor.PausePlayback();
            await WaitForPreview(editor);
            editor.CutVideoAt(1, true);
            await WaitForPreview(editor);
            editor.CutVideoAt(1.8, false);
            await WaitForPreview(editor);
            DateTime reviewStarted = DateTime.UtcNow;
            await editor.ReviewAsync(ReviewAction.KeepCorrected);
            string reviewed = Path.Combine(TemporaryDirectory, "review video cuts.48p.corrected.mp4");
            string archived = Path.Combine(TemporaryDirectory, "review video cuts.48p.original.mp4");
            Check(!recycled && !File.Exists(reviewSource) && File.ReadAllBytes(archived).SequenceEqual(sourceBytes)
                && Math.Abs((await VideoService.ProbeAsync(reviewed)).DurationSeconds - 0.8) < 0.05,
                "Edited review ignored the cut range or failed to archive the unchanged full source.");
            using var attribution = JsonDocument.Parse(await RunVideoToolAsync("ffprobe",
                ["-v", "error", "-show_entries", "format_tags=comment", "-of", "json", reviewed]));
            CheckExportComment(attribution.RootElement.GetProperty("format").GetProperty("tags").GetProperty("comment").GetString(), reviewStarted);
            string reviewedAudio = Path.Combine(TemporaryDirectory, "reviewed-clip-audio.raw");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-i", reviewed, "-map", "0:a:0", "-t", "0.4", "-ac", "1", "-ar", "8000", "-f", "s16le", reviewedAudio]);
            byte[] samples = await File.ReadAllBytesAsync(reviewedAudio);
            int crossings = 0;
            for (int i = 2; i < samples.Length; i += 2)
                if ((BitConverter.ToInt16(samples, i) >= 0) != (BitConverter.ToInt16(samples, i - 2) >= 0))
                    crossings++;
            double frequency = crossings * 8000.0 / samples.Length;
            Check(frequency is > 800 and < 950, "Keep corrected retained audio from the discarded beginning of the source.");
        });
        await TestAsync("Full-source timeline seeks outside the clip restart playback while in-range seeks stay paused", async () =>
        {
            var window = new MainWindow();
            var editor = window.Editor;
            window.Show();
            try
            {
                await editor.LoadAsync(source);
                editor.PausePlayback();
                await WaitForPreview(editor);
                editor.CutVideoAt(0.4, true);
                await WaitForPreview(editor);
                editor.CutVideoAt(1.6, false);
                await WaitForPreview(editor);
                var timeline = (Slider)window.FindName("VideoTimeline");
                foreach (var (outside, initialPosition, playing, doubleClick) in new[]
                {
                    (0.0, 1.0, false, false), (1.8, 0.4, false, false), (0.0, 1.0, true, false), (0.0, 1.0, false, true)
                })
                {
                    editor.VideoPosition = initialPosition;
                    await WaitForPreview(editor);
                    if (playing)
                    {
                        editor.StartPlayback();
                        await WaitForPlaybackFrame(editor, initialPosition);
                    }
                    var firstFrame = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
                    void ObserveFrame(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                    {
                        if (args.PropertyName == nameof(EditorViewModel.FramePosition) && editor.IsPlaying)
                            firstFrame.TrySetResult(editor.FramePosition);
                    }
                    editor.PropertyChanged += ObserveFrame;
                    try
                    {
                        if (doubleClick)
                        {
                            var track = (System.Windows.Controls.Primitives.Track)timeline.Template.FindName("PART_Track", timeline);
                            var click = new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
                                Environment.TickCount, System.Windows.Input.MouseButton.Left)
                            { RoutedEvent = Control.PreviewMouseDoubleClickEvent };
                            track.Thumb.RaiseEvent(click);
                            Check(click.Handled, "The video timeline thumb lost its double-click reset behavior.");
                        }
                        else
                            timeline.SetCurrentValue(Slider.ValueProperty, outside);
                        double position = await firstFrame.Task.WaitAsync(TimeSpan.FromSeconds(10));
                        Check(Math.Abs(position - 0.4) < 0.000001 && Math.Abs(timeline.Value - 0.4) < 0.000001,
                            "An excluded timeline position did not snap both playback and the thumb to the clip start.");
                    }
                    finally
                    {
                        editor.PropertyChanged -= ObserveFrame;
                        editor.PausePlayback();
                        await WaitForPreview(editor);
                    }
                }
                timeline.SetCurrentValue(Slider.ValueProperty, 1.0);
                await WaitForPreview(editor);
                Check(!editor.IsPlaying && Math.Abs(editor.FramePosition - 1) < 0.000001
                    && editor.VideoTimeLabel == "00:00:01.000 / 00:00:02.000",
                    "In-range seeking restarted paused playback or displayed clip-relative source timestamps.");
                timeline.SetCurrentValue(Slider.ValueProperty, 1.6);
                await WaitForPreview(editor);
                Check(!editor.IsPlaying && Math.Abs(editor.FramePosition - 1.4) < 0.000001,
                    "Clicking the clip's end marker restarted playback instead of selecting its last frame.");
            }
            finally { window.Close(); }
        });
        await TestAsync("Cursor cuts trim only the edited video, retain one frame safely, and can be restored", async () =>
        {
            var window = new MainWindow();
            var editor = window.Editor;
            window.Show();
            try
            {
                await editor.LoadAsync(source);
                editor.PausePlayback();
                await WaitForPreview(editor);
                editor.Warmth = 30;
                editor.VideoPosition = 1;
                await WaitForPreview(editor);
                editor.ShowOriginal = true;
                byte[] originalFrame = ReadPixels(editor.OriginalPreview!);
                var timeline = (Slider)window.FindName("VideoTimeline");
                window.UpdateLayout();
                var track = (System.Windows.Controls.Primitives.Track)timeline.Template.FindName("PART_Track", timeline);
                double sourceMaximum = timeline.Maximum;
                var markers = (Canvas)window.FindName("VideoTrimMarkers");
                var startMarker = (System.Windows.Shapes.Line)window.FindName("VideoTrimStartMarker");
                var endMarker = (System.Windows.Shapes.Line)window.FindName("VideoTrimEndMarker");
                var trimLine = (System.Windows.Shapes.Line)window.FindName("VideoTrimLine");
                var cutRegions = (Canvas)timeline.Template.FindName("VideoCutRegions", timeline);
                var leftCut = (System.Windows.Shapes.Rectangle)timeline.Template.FindName("VideoCutLeftRegion", timeline);
                var rightCut = (System.Windows.Shapes.Rectangle)timeline.Template.FindName("VideoCutRightRegion", timeline);
                var playableTrack = (Border)timeline.Template.FindName("VideoPlayableTrack", timeline);
                void CheckTrackRendering()
                {
                    window.UpdateLayout();
                    int width = (int)Math.Ceiling(timeline.ActualWidth), height = (int)Math.Ceiling(timeline.ActualHeight);
                    var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(timeline);
                    byte[] pixels = ReadPixels(bitmap);
                    int CountRed(double from, double to)
                    {
                        int count = 0;
                        for (int x = Math.Max(0, (int)Math.Ceiling(from)); x < Math.Min(width, (int)Math.Floor(to)); x++)
                            for (int y = 0; y < height; y++)
                            {
                                int offset = (y * width + x) * 4;
                                if (pixels[offset + 2] > pixels[offset + 1] + 60 && pixels[offset + 2] > pixels[offset] + 60)
                                    count++;
                            }
                        return count;
                    }
                    double start = editor.IsVideoTrimmed ? markers.TranslatePoint(new Point(startMarker.X1, 0), timeline).X : 5;
                    double end = editor.IsVideoTrimmed ? markers.TranslatePoint(new Point(endMarker.X1, 0), timeline).X : width - 5;
                    var center = playableTrack.TranslatePoint(new Point(0, playableTrack.ActualHeight / 2), timeline);
                    int sample = ((int)center.Y * width + (int)((start + end) / 2)) * 4;
                    Check(pixels[sample + 1] > pixels[sample + 2] + 80 && pixels[sample] > pixels[sample + 2] + 60
                        && CountRed(start + 2, end - 2) == 0,
                        "The playable track is not turquoise ahead of the playhead, or has red hatching inside the retained range.");
                    if (!editor.IsVideoTrimmed)
                    {
                        Check(!cutRegions.IsVisible && CountRed(0, width) == 0, "Restoring the clip left cut hatching on the source timeline.");
                        return;
                    }
                    Check(!cutRegions.IsHitTestVisible, "Cut hatching intercepts timeline input.");
                    foreach (var (region, discarded, boundary) in new[]
                    {
                        (leftCut, editor.VideoMinimum > 0, start), (rightCut, editor.VideoTrimEnd < editor.VideoSourceDuration, end)
                    })
                    {
                        double x = region.TranslatePoint(new Point(), timeline).X;
                        Check(discarded ? region.ActualWidth > 0 && CountRed(x, x + region.ActualWidth) > 10 : region.Width == 0,
                            "A discarded timeline section lacks visible red cross-hatching, or an uncut side is marked as discarded.");
                        if (discarded)
                            Check(Math.Abs((ReferenceEquals(region, leftCut) ? x + region.ActualWidth : x) - boundary) < 0.001,
                                "Cut hatching does not end at its frame-aligned trim boundary.");
                    }
                }
                void CheckMarkers()
                {
                    window.UpdateLayout();
                    Check(timeline.Minimum == 0 && timeline.Maximum == sourceMaximum && markers.IsVisible && !markers.IsHitTestVisible,
                        "A cut rescaled the source timeline or the markers block timeline input.");
                    foreach (var (marker, seconds) in new[] { (startMarker, editor.VideoMinimum), (endMarker, Math.Min(editor.VideoTrimEnd, sourceMaximum)) })
                    {
                        var point = markers.TranslatePoint(new Point(marker.X1, marker.Y1), track);
                        Check(Math.Abs(track.ValueFromPoint(point) - seconds) < 0.000001 && marker.X1 == marker.X2,
                            "A trim boundary marker is not aligned with its source timestamp.");
                    }
                    double trackCenter = track.TranslatePoint(new Point(0, track.ActualHeight / 2), markers).Y;
                    Check(trimLine.X1 == startMarker.X1 && trimLine.X2 == endMarker.X1
                        && trimLine.Y1 == trimLine.Y2 && trimLine.Y1 < trackCenter && trimLine.StrokeThickness == 1
                        && trimLine.StrokeDashArray.Count > 0,
                        "The trim range is not a single thin dashed line above the original timeline.");
                    CheckTrackRendering();
                }
                void PrepareAt(double seconds)
                {
                    double x = track.Thumb.ActualWidth / 2 + (seconds - timeline.Minimum) / (timeline.Maximum - timeline.Minimum)
                        * (track.ActualWidth - track.Thumb.ActualWidth);
                    window.PrepareVideoCutMenu(track.TranslatePoint(new Point(x, track.ActualHeight / 2), timeline));
                }
                PrepareAt(0.8);
                var left = (MenuItem)window.FindName("CutVideoLeft");
                var right = (MenuItem)window.FindName("CutVideoRight");
                Check(((MenuItem)window.FindName("VideoCutPoint")).Header.ToString()!.Contains("00:00:00.800"),
                    "The split point followed the playhead instead of the cursor.");
                left.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await WaitForPreview(editor);
                Check(Math.Abs(editor.VideoMinimum - 0.8) < 0.000001 && editor.IsVideoTrimmed && editor.Warmth == 30
                    && ReadPixels(editor.OriginalPreview!).SequenceEqual(originalFrame),
                    "Cutting left changed original pixels, lost color corrections, or failed to update the timeline.");
                CheckMarkers();
                timeline.ContextMenu.IsOpen = true;
                var menuKey = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(window), Environment.TickCount, System.Windows.Input.Key.Enter)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
                window.RaiseEvent(menuKey);
                Check(!menuKey.Handled && !editor.IsBusy, "The cut menu's Enter key triggered a source review action.");
                timeline.ContextMenu.IsOpen = false;
                PrepareAt(1.6);
                right.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await WaitForPreview(editor);
                Check(Math.Abs(editor.VideoDuration - 0.8) < 0.000001 && Math.Abs(editor.VideoMaximum - 1.4) < 0.000001,
                    "Cutting right did not retain the range between the two cursor cuts.");
                CheckMarkers();
                window.Width += 160;
                window.UpdateLayout();
                CheckMarkers();
                editor.VideoPosition = 0.8;
                await WaitForPreview(editor);
                Check(Math.Abs(editor.FramePosition - 0.8) < 0.000001, "Seeking escaped the retained range.");
                double previousPosition = 0, loopGap = double.NaN;
                long previousStamp = 0;
                void ObserveLoop(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                {
                    if (args.PropertyName != nameof(EditorViewModel.FramePosition) || !editor.IsPlaying)
                        return;
                    long now = Stopwatch.GetTimestamp();
                    if (previousStamp != 0 && editor.FramePosition < previousPosition)
                        loopGap = Stopwatch.GetElapsedTime(previousStamp, now).TotalMilliseconds;
                    previousStamp = now;
                    previousPosition = editor.FramePosition;
                }
                editor.PropertyChanged += ObserveLoop;
                editor.StartPlayback();
                var timer = Stopwatch.StartNew();
                try
                {
                    while (double.IsNaN(loopGap) && timer.Elapsed < TimeSpan.FromSeconds(5))
                        await Task.Delay(20);
                    Check(double.IsFinite(loopGap) && loopGap < 400, $"Edited playback did not loop promptly inside its cut range ({loopGap:F1} ms).");
                }
                finally
                {
                    editor.PropertyChanged -= ObserveLoop;
                    editor.PausePlayback();
                    await WaitForPreview(editor);
                }
                string output = Path.Combine(TemporaryDirectory, "editor-trimmed.mp4");
                await editor.ExportAsync(output);
                Check(Math.Abs((await VideoService.ProbeAsync(output)).DurationSeconds - 0.8) < 0.05,
                    "Exporting while comparing the original ignored the edited cuts.");
                editor.CutVideoAt(1.4, cutLeft: true);
                await WaitForPreview(editor);
                Check(!editor.CanCutVideoAt(1.4, true) && !editor.CanCutVideoAt(1.6, false),
                    "Cuts allowed an empty edited video.");
                string singleFrame = Path.Combine(TemporaryDirectory, "single-frame-trim.mp4");
                await editor.ExportAsync(singleFrame);
                Check(Math.Abs((await VideoService.ProbeAsync(singleFrame)).DurationSeconds - 0.2) < 0.05,
                    "A valid one-frame retained range could not be exported.");
                editor.StartPlayback();
                await Task.Delay(500);
                editor.PausePlayback();
                await WaitForPreview(editor);
                Check(Math.Abs(editor.FramePosition - 1.4) < 0.000001, "A one-frame edited video failed to loop safely.");
                window.PrepareVideoCutMenu(null);
                ((MenuItem)window.FindName("RestoreVideoCuts")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await WaitForPreview(editor);
                Check(!editor.IsVideoTrimmed && editor.VideoMinimum == 0 && editor.VideoDuration == 2,
                    "Restore full edited video did not undo both cuts.");
                Check(!markers.IsVisible && timeline.Maximum == sourceMaximum,
                    "Restoring the clip retained its trim overlay or changed the source timeline.");
                CheckTrackRendering();
                editor.CutVideoAt(1.6, false);
                await WaitForPreview(editor);
                CheckMarkers();
                editor.RestoreVideoCuts();
                await WaitForPreview(editor);
                editor.CutVideoAt(0.4, true);
                await WaitForPreview(editor);
                editor.Reset();
                await WaitForPreview(editor);
                Check(!editor.IsVideoTrimmed, "Reset retained the video cuts.");
                editor.CutVideoAt(0.4, true);
                await WaitForPreview(editor);
                await editor.LoadAsync(source + ".missing");
                Check(editor.IsVideoTrimmed, "A failed media open discarded existing cuts.");
                await editor.LoadAsync(CreateFixture("trim-photo.png", 16, 16));
                Check(!editor.IsVideoTrimmed && !editor.CanCutVideoAt(0.4, true), "Video cuts leaked into a photo.");
                await editor.LoadAsync(source);
                Check(editor.IsPlaying && !editor.IsVideoTrimmed && editor.VideoMinimum == 0,
                    "A successful media open carried video-specific cuts into the next video.");
                Check((await File.ReadAllBytesAsync(source)).SequenceEqual(sourceBytes), "Editing video cuts changed the source bytes.");
            }
            finally { window.Close(); }
        });
    }

    private static async Task RunFolderPlaybackTests()
    {
        await TestAsync("Folder thumbnails load without starving automatically started video playback", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "folder playback");
            Directory.CreateDirectory(folder);
            string source = Path.Combine(folder, "00-video.mp4");
            await RunVideoToolAsync("ffmpeg",
            [
                "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=3840x2160:rate=30:duration=2",
                "-c:v", "libx264", "-threads", "2", "-preset", "veryfast", "-pix_fmt", "yuv420p", source
            ]);
            for (int i = 1; i < 12; i++)
                File.Copy(source, Path.Combine(folder, $"{i:00}-video.mp4"));
            var window = new MainWindow();
            var editor = window.Editor;
            var gaps = new List<double>();
            long previous = 0;
            void ObserveFrame(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName != nameof(EditorViewModel.FramePosition) || !editor.IsPlaying)
                    return;
                long now = Stopwatch.GetTimestamp();
                if (previous != 0 && !editor.ThumbnailsLoaded.IsCompleted)
                    gaps.Add(Stopwatch.GetElapsedTime(previous, now).TotalMilliseconds);
                previous = now;
            }
            window.Show();
            editor.PropertyChanged += ObserveFrame;
            try
            {
                await editor.OpenFolderAsync(folder);
                Check(editor.IsPlaying && editor.SelectedMediaIndex == 0,
                    "Folder opening no longer automatically plays the first video.");
                await editor.ThumbnailsLoaded.WaitAsync(TimeSpan.FromSeconds(45));
                Check(editor.IsPlaying && editor.MediaItems.All(item => item.Thumbnail is { PixelWidth: <= 160, PixelHeight: <= 160 }),
                    "Background thumbnail generation stopped playback or left valid thumbnails unloaded.");
                Check(gaps.Count >= 15, "Not enough video frames were presented while thumbnails were loading.");
                double p95 = gaps.Order().ElementAt((int)((gaps.Count - 1) * 0.95));
                Console.WriteLine($"FOLDER PLAYBACK: {gaps.Count} frames during thumbnails; p95 {p95:F1} ms; maximum {gaps.Max():F1} ms");
                Check(p95 < 100 && gaps.Max() < 350,
                    $"Thumbnail loading starved 30 fps playback: p95 {p95:F1} ms, maximum {gaps.Max():F1} ms.");
            }
            finally
            {
                editor.PropertyChanged -= ObserveFrame;
                window.Close();
                await editor.ThumbnailsLoaded;
            }
        });
        await TestAsync("Background video thumbnails preserve pixels, bound dimensions, and observe cancellation", async () =>
        {
            string source = Path.Combine(TemporaryDirectory, "folder playback", "00-video.mp4");
            var thumbnail = await VideoService.ReadThumbnailAsync(source);
            Check(thumbnail.Width == 160 && thumbnail.Height == 90 && thumbnail.Pixels.Length == 160 * 90 * 4,
                "The background thumbnail decoder returned full-resolution pixels or distorted the aspect ratio.");
            var info = await VideoService.ProbeAsync(source);
            var expected = await VideoService.ReadFrameAsync(info with { Width = 160, Height = 90 }, 0, true);
            Check(thumbnail.Pixels.SequenceEqual(expected.Pixels),
                "Limiting thumbnail decoder resources changed the decoded first frame.");
            using var cancellation = new CancellationTokenSource();
            cancellation.CancelAfter(1);
            await ThrowsAsync<OperationCanceledException>(() => VideoService.ReadThumbnailAsync(source, cancellation.Token));
            string corrupt = Path.Combine(TemporaryDirectory, "broken-thumbnail.mp4");
            await File.WriteAllTextAsync(corrupt, "not a video");
            await ThrowsAsync<InvalidDataException>(() => VideoService.ReadThumbnailAsync(corrupt));
        });
    }

    private static async Task RunFolderTests()
    {
        string folder = Path.Combine(TemporaryDirectory, "folder workflow");
        Directory.CreateDirectory(folder);
        File.Copy(Path.Combine(TemporaryDirectory, "large.png"), Path.Combine(folder, "01-photo.PNG"));
        File.Copy(Path.Combine(TemporaryDirectory, "underwater clip.mp4"), Path.Combine(folder, "02-video.mp4"));
        File.WriteAllText(Path.Combine(folder, "03-broken.jpg"), "Not an image");
        File.Copy(Path.Combine(TemporaryDirectory, "source.png"), Path.Combine(folder, "04-photo.png"));
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "Not media");
        Directory.CreateDirectory(Path.Combine(folder, "nested"));
        File.Copy(Path.Combine(TemporaryDirectory, "source.png"), Path.Combine(folder, "nested", "hidden.png"));
        var window = new MainWindow();
        window.Show();
        var editor = window.Editor;
        var carried = new CorrectionSettings
        {
            DepthMeters = 27,
            DistanceMeters = 4,
            Water = WaterType.Green,
            Strength = 0.55,
            ArtificialLight = 0.3,
            Warmth = 0.4,
            Tint = -0.2,
            Exposure = 0.5,
            Contrast = 0.22,
            Saturation = 0.3,
            Dehaze = 0.15,
            RedLuminosity = 0.03,
            GreenLuminosity = -0.02,
            BlueLuminosity = 0.01
        };
        try
        {
            await TestAsync("Opening a folder replaces prior color corrections with Auto RGB only while retaining depth units", async () =>
            {
                editor.DepthMeters = carried.DepthMeters;
                editor.Distance = carried.DistanceMeters;
                editor.WaterIndex = (int)carried.Water;
                editor.Strength = carried.Strength * 100;
                editor.ArtificialLight = carried.ArtificialLight * 100;
                editor.Warmth = carried.Warmth * 100;
                editor.Tint = carried.Tint * 100;
                editor.Exposure = carried.Exposure;
                editor.Contrast = carried.Contrast * 100;
                editor.Saturation = carried.Saturation * 100;
                editor.Dehaze = carried.Dehaze * 100;
                editor.RedLuminosity = carried.RedLuminosity * 100;
                editor.GreenLuminosity = carried.GreenLuminosity * 100;
                editor.BlueLuminosity = carried.BlueLuminosity * 100;
                editor.UnitIndex = 1;
                await editor.LoadAsync(folder);
                Check(editor.HasFolder && editor.MediaItems.Count == 4 && editor.SelectedMediaIndex == 0,
                    "Folder filtering, sorting, or initial selection failed.");
                Check(editor.FileName == "01-photo.PNG" && !editor.ShowOriginal && !editor.CanPrevious && editor.CanNext,
                    "Initial folder navigation state is incorrect.");
                var input = PhotoService.Load(Path.Combine(folder, "01-photo.PNG"), true);
                var expected = PhotoService.Correct(input, AutoRgbSettings(input));
                Check(ReadPixels(editor.Preview!).SequenceEqual(expected.Pixels) && editor.UnitIndex == 1
                    && editor.Strength == 0 && editor.Exposure == 0 && editor.Warmth == 0,
                    "Opening a folder retained old grading or reset depth units.");
                Check(editor.Metadata.Contains("2,000 x 1,000") && editor.Metadata.Contains("PNG") && editor.Metadata.Contains("MB"),
                    "Source metadata used preview dimensions or omitted file details.");
                await editor.ThumbnailsLoaded;
                Check(editor.MediaItems[0].Thumbnail is { PixelWidth: <= 160 }
                    && editor.MediaItems[1].Thumbnail is not null && editor.MediaItems[2].Thumbnail is null,
                    "Photo/video thumbnails or unreadable thumbnail handling failed.");
                await Task.Delay(50);
                var ribbon = (ListBox)window.FindName("MediaRibbon");
                Check(ribbon.Items.Count == 4 && ribbon.SelectedIndex == 0, "Bound ribbon did not select the first item.");
                var details = FindVisuals<TextBlock>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "MediaMetadata");
                Check(details.Text == editor.Metadata, "Metadata was not displayed beneath the preview.");
            });
            await TestAsync("Photo and video filters preserve previews, cached thumbnails, and filtered navigation", async () =>
            {
                var photos = FindVisuals<CheckBox>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "FilterPhotos");
                var videos = FindVisuals<CheckBox>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "FilterVideos");
                var ribbon = (ListBox)window.FindName("MediaRibbon");
                var all = editor.MediaItems.ToArray();
                var thumbnails = all.Select(item => item.Thumbnail).ToArray();
                Check(photos.IsChecked == true && videos.IsChecked == true, "Media filters do not default to both types.");
                try
                {
                    var preview = editor.Preview;
                    string filename = editor.FileName;
                    photos.IsChecked = false;
                    await Task.Delay(30);
                    Check(editor.MediaItems.Count == 1 && editor.MediaItems.All(item => item.IsVideo)
                        && editor.SelectedMediaIndex == -1 && ribbon.SelectedIndex == -1 && editor.MediaPositionLabel == "0 / 1"
                        && editor.CanNext && !editor.CanPrevious && editor.FileName == filename
                        && ReferenceEquals(preview, editor.Preview),
                        "Filtering to videos lost the open preview or selected a wrong filtered index.");
                    await editor.MoveMediaAsync(1);
                    editor.PausePlayback();
                    await WaitForPreview(editor);
                    Check(editor.IsVideo && editor.SelectedMediaIndex == 0 && !editor.CanNext && !editor.CanPrevious,
                        "Filtered navigation did not open only the matching video.");
                    preview = editor.Preview;
                    videos.IsChecked = false;
                    await Task.Delay(30);
                    Check(editor.MediaItems.Count == 0 && editor.SelectedMediaIndex == -1 && ribbon.Items.Count == 0
                        && !editor.CanNext && !editor.CanPrevious && editor.MediaPositionLabel == "0 / 0"
                        && ReferenceEquals(preview, editor.Preview) && editor.Status.Contains("No media match"),
                        "Disabling both filters did not produce a safe empty list.");
                    photos.IsChecked = true;
                    await Task.Delay(30);
                    Check(editor.MediaItems.Count == 3 && editor.MediaItems.All(item => !item.IsVideo)
                        && editor.SelectedMediaIndex == -1 && ReferenceEquals(preview, editor.Preview),
                        "The Photos filter included videos or replaced the open preview.");
                    await editor.SelectMediaAsync(2);
                    Check(editor.FileName == "04-photo.png" && editor.SelectedMediaIndex == 2 && !editor.CanNext,
                        "Photo-only navigation used unfiltered indices.");
                    videos.IsChecked = true;
                    await Task.Delay(30);
                    Check(editor.MediaItems.SequenceEqual(all) && editor.SelectedMediaIndex == 3 && ribbon.SelectedIndex == 3
                        && all.Select((item, index) => ReferenceEquals(item.Thumbnail, thumbnails[index])).All(same => same),
                        "Restoring both filters lost selection or discarded cached media/thumbnails.");
                }
                finally
                {
                    photos.IsChecked = true;
                    videos.IsChecked = true;
                    await editor.SelectMediaAsync(0);
                    await editor.ThumbnailsLoaded;
                }
            });
            await TestAsync("Opening folders honors active media filters and safely restores an empty result", async () =>
            {
                using var filtered = new EditorViewModel();
                filtered.ShowPhotos = false;
                await filtered.OpenFolderAsync(folder);
                filtered.PausePlayback();
                await WaitForPreview(filtered);
                Check(filtered.MediaItems.Count == 1 && filtered.IsVideo && filtered.SelectedMediaIndex == 0,
                    "Opening a folder ignored the active Videos-only filter.");
                filtered.ShowVideos = false;
                await filtered.OpenFolderAsync(folder);
                Check(filtered.HasFolder && filtered.MediaItems.Count == 0 && filtered.SelectedMediaIndex == -1
                    && filtered.Status.Contains("No media match") && !filtered.CanNext,
                    "Opening a folder with both types disabled loaded excluded media.");
                filtered.ShowPhotos = true;
                await filtered.MoveMediaAsync(1);
                Check(!filtered.IsVideo && filtered.FileName == "01-photo.PNG" && filtered.SelectedMediaIndex == 0,
                    "Restoring a filter could not navigate an initially empty result.");
                filtered.Dispose();
                await filtered.ThumbnailsLoaded;
            });
            await TestAsync("The file ribbon hides while preserving navigation, selection, and restoration", async () =>
            {
                var ribbon = (ListBox)window.FindName("MediaRibbon");
                var panel = (Border)window.FindName("MediaRibbonPanel");
                var surface = (Border)window.FindName("PreviewSurface");
                var toggle = (Button)window.FindName("ToggleMediaRibbonButton");
                window.UpdateLayout();
                double height = panel.ActualHeight, previewHeight = surface.ActualHeight;
                var first = ribbon.Items[0];
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                Check(!ribbon.IsVisible && !panel.IsVisible
                    && surface.ActualHeight >= previewHeight + 100,
                    "Hiding the file ribbon did not release vertical preview space.");
                Check(((FrameworkElement)window.FindName("PanelToolsButton")).IsVisible && Equals(toggle.Content, "Show"),
                    "Hiding the ribbon also hid its restore control.");
                await editor.MoveMediaAsync(1);
                editor.PausePlayback();
                await WaitForPreview(editor);
                await editor.MoveMediaAsync(-1);
                await WaitForPreview(editor);
                Check(editor.SelectedMediaIndex == 0 && !ribbon.IsVisible && ReferenceEquals(ribbon.Items[0], first),
                    "Navigation expanded the strip or discarded its media.");
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                Check(ribbon.IsVisible && ribbon.SelectedIndex == 0 && Math.Abs(panel.ActualHeight - height) < 1,
                    "Restoring thumbnails lost selection or changed the strip height.");
            });
            await TestAsync("Ribbon background stays dark while disabled for media loading", async () =>
            {
                var ribbon = (ListBox)window.FindName("MediaRibbon");
                try
                {
                    ribbon.SetCurrentValue(UIElement.IsEnabledProperty, false);
                    await Task.Delay(20);
                    window.UpdateLayout();
                    var bitmap = new RenderTargetBitmap((int)ribbon.ActualWidth, (int)ribbon.ActualHeight,
                        96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(ribbon);
                    byte[] pixels = ReadPixels(bitmap);
                    int sample = ((bitmap.PixelHeight / 2) * bitmap.PixelWidth + bitmap.PixelWidth - 5) * 4;
                    Check(pixels[sample] < 100 && pixels[sample + 1] < 100 && pixels[sample + 2] < 100,
                        $"Disabled ribbon flashed a light background: RGB {pixels[sample + 2]}, {pixels[sample + 1]}, {pixels[sample]}.");
                }
                finally { ribbon.SetCurrentValue(UIElement.IsEnabledProperty, true); }
            });
            await TestAsync("Ribbon scrollbar fills the horizontal area and scrolls in the correct direction", async () =>
            {
                var ribbon = (ListBox)window.FindName("MediaRibbon");
                try
                {
                    ribbon.Width = 400;
                    window.UpdateLayout();
                    await Task.Delay(20);
                    var viewer = FindVisuals<ScrollViewer>(ribbon).Single();
                    var bar = FindVisuals<System.Windows.Controls.Primitives.ScrollBar>(ribbon)
                        .Single(control => control.Orientation == Orientation.Horizontal);
                    Check(bar.IsVisible && bar.ActualWidth > 300 && bar.ActualHeight is > 0 and <= 24,
                        $"Horizontal ribbon scrollbar is incorrectly sized: {bar.ActualWidth} x {bar.ActualHeight}, visible {bar.IsVisible}, scrollable width {viewer.ScrollableWidth}.");
                    var track = FindVisuals<System.Windows.Controls.Primitives.Track>(bar).Single();
                    Check(!track.IsDirectionReversed, "Horizontal scrolling runs in the wrong direction.");
                    viewer.ScrollToRightEnd();
                    await Task.Delay(30);
                    double offset = viewer.HorizontalOffset;
                    Check(offset > 0, "The ribbon cannot scroll to later media.");
                    ((System.Windows.Input.RoutedCommand)track.DecreaseRepeatButton.Command).Execute(null, track.DecreaseRepeatButton);
                    await Task.Delay(30);
                    Check(viewer.HorizontalOffset < offset, "Clicking left on the ribbon scrollbar does not move toward earlier media.");
                }
                finally { ribbon.ClearValue(FrameworkElement.WidthProperty); }
            });
            await TestAsync("Folder navigation opens videos on frame zero and preserves the current item on failure", async () =>
            {
                editor.Exposure = 2;
                await editor.MoveMediaAsync(1);
                Check(editor.SelectedMediaIndex == 1 && editor.IsVideo && editor.IsPlaying && editor.FramePosition == 0 && editor.Exposure == 0,
                    "Next item inherited exposure or did not automatically play from the first video frame.");
                editor.PausePlayback();
                await WaitForPreview(editor);
                var info = await VideoService.ProbeAsync(Path.Combine(folder, "02-video.mp4"));
                var first = await VideoService.ReadFrameAsync(info, 0, true);
                var expected = PhotoService.Correct(first, AutoRgbSettings(first));
                Check(ReadPixels(editor.Preview!).SequenceEqual(expected.Pixels) && editor.Metadata.Contains("fps"),
                    "Video correction or metadata is missing.");
                window.Activate();
                var surface = (Border)window.FindName("PreviewSurface");
                var panel = (Border)window.FindName("MediaRibbonPanel");
                surface.Focus();
                window.UpdateLayout();
                var bounds = surface.TransformToAncestor(window).TransformBounds(new Rect(surface.RenderSize));
                double stripHeight = panel.ActualHeight;
                foreach (string id in new[] { "PreviousMedia", "NextMedia" })
                {
                    var button = FindVisuals<Button>(window).Single(control =>
                        System.Windows.Automation.AutomationProperties.GetAutomationId(control) == id);
                    Size size = button.RenderSize;
                    Check(button.Focus(), "A navigation button could not receive keyboard focus.");
                    window.UpdateLayout();
                    var focusedBounds = surface.TransformToAncestor(window).TransformBounds(new Rect(surface.RenderSize));
                    var ring = (Border)button.Template.FindName("FocusRing", button);
                    Check(button.RenderSize == size && panel.ActualHeight == stripHeight && bounds == focusedBounds
                        && ring.BorderBrush is SolidColorBrush { Color.A: > 0 },
                        "A navigation focus highlight resized the button or moved the preview.");
                }
                editor.TogglePlayback();
                await WaitForPlaybackFrame(editor, 0.2);
                await editor.SelectMediaAsync(3);
                Check(!editor.IsPlaying && !editor.IsVideo && !editor.CanNext && editor.CanPrevious,
                    "Moving to a photo did not stop playback or update boundary controls.");
                Check(ReadPixels(editor.Preview!).SequenceEqual(PhotoService.Correct(
                    PhotoService.Load(Path.Combine(folder, "04-photo.png"), true),
                    AutoRgbSettings(PhotoService.Load(Path.Combine(folder, "04-photo.png"), true))).Pixels),
                    "Switching from video to photo did not apply that photo's Auto RGB.");
                var preview = editor.Preview;
                string metadata = editor.Metadata;
                await editor.MoveMediaAsync(-1);
                Check(editor.SelectedMediaIndex == 3 && ReferenceEquals(editor.Preview, preview)
                    && editor.Metadata == metadata && editor.Status.StartsWith("Could not open"),
                    "Unreadable item replaced the current selection, metadata, or preview.");
                await editor.MoveMediaAsync(1);
                Check(editor.SelectedMediaIndex == 3, "Next navigation ran past the last item.");
                var ribbon = (ListBox)window.FindName("MediaRibbon");
                ribbon.SelectedIndex = 0;
                var timer = Stopwatch.StartNew();
                while ((editor.IsBusy || editor.SelectedMediaIndex != 0) && timer.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(20);
                Check(editor.SelectedMediaIndex == 0 && ribbon.SelectedIndex == 0, "Clicking a ribbon item did not open it.");
                await editor.MoveMediaAsync(-1);
                Check(editor.SelectedMediaIndex == 0, "Previous navigation ran before the first item.");
                ((Border)window.FindName("PreviewSurface")).Focus();
                var key = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(window), Environment.TickCount, System.Windows.Input.Key.Right)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
                window.RaiseEvent(key);
                timer.Restart();
                while ((editor.IsBusy || editor.SelectedMediaIndex != 1) && timer.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(20);
                Check(key.Handled && editor.SelectedMediaIndex == 1, "Right arrow did not navigate from the preview to the next media.");
                var timeline = FindVisuals<Slider>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "VideoTimeline");
                timeline.Focus();
                editor.PausePlayback();
                await WaitForPreview(editor);
                double position = editor.FramePosition;
                var timelineKey = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(window), Environment.TickCount, System.Windows.Input.Key.Right)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
                window.RaiseEvent(timelineKey);
                timer.Restart();
                while (editor.IsBusy && timer.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(20);
                Check(timelineKey.Handled && editor.SelectedMediaIndex == 1 && editor.FramePosition == position,
                    "Right arrow changed the timeline instead of attempting shuttle navigation.");
            });
            await TestAsync("Left arrow and horizontal mouse gestures navigate one ribbon item at a time", async () =>
            {
                var warmth = FindVisuals<AdjustmentControl>(window).Single(control => control.Label == "Warmth");
                var slider = FindVisuals<Slider>(warmth).Single();
                slider.Focus();
                double value = slider.Value;
                var left = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(window), Environment.TickCount, System.Windows.Input.Key.Left)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
                window.RaiseEvent(left);
                var timer = Stopwatch.StartNew();
                while ((editor.IsBusy || editor.SelectedMediaIndex != 0) && timer.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(20);
                Check(left.Handled && editor.SelectedMediaIndex == 0 && slider.Value == value,
                    "Left arrow did not navigate the shuttle without changing the focused adjustment.");
                var preview = editor.Preview;
                await editor.MoveMediaFromDragAsync(20);
                Check(editor.SelectedMediaIndex == 0 && ReferenceEquals(editor.Preview, preview),
                    "A small mouse movement accidentally changed media.");
                await editor.MoveMediaFromDragAsync(80);
                Check(editor.SelectedMediaIndex == 1 && editor.IsVideo && editor.IsPlaying && editor.FramePosition == 0,
                    "Rightward mouse navigation did not select and automatically play the next video.");
                await editor.MoveMediaFromDragAsync(-80);
                Check(editor.SelectedMediaIndex == 0 && !editor.IsVideo, "Leftward mouse navigation did not select the previous photo.");
                await editor.MoveMediaFromDragAsync(-1000);
                Check(editor.SelectedMediaIndex == 0, "Mouse navigation moved before the first ribbon item.");
                await editor.MoveMediaFromDragAsync(1000);
                Check(editor.SelectedMediaIndex == 1, "A single large mouse gesture skipped multiple ribbon items.");
                Throws<ArgumentOutOfRangeException>(() => editor.MoveMediaFromDragAsync(double.NaN));
            });
            await TestAsync("Empty and missing folders are handled and single-file opening exits folder browsing", async () =>
            {
                await editor.OpenFolderAsync(Path.Combine(folder, "missing"));
                Check(editor.MediaItems.Count == 4 && editor.SelectedMediaIndex == 1, "Failed enumeration replaced the folder.");
                await editor.OpenFolderAsync(Path.Combine(folder, "nested"));
                await editor.ThumbnailsLoaded;
                Check(editor.MediaItems.Count == 1 && !editor.CanPrevious && !editor.CanNext, "One-item boundaries failed.");
                string empty = Path.Combine(folder, "empty");
                Directory.CreateDirectory(empty);
                await editor.OpenFolderAsync(empty);
                Check(editor.HasFolder && editor.MediaItems.Count == 0 && editor.SelectedMediaIndex == -1
                    && !editor.CanNext && !editor.CanPrevious && editor.Status.Contains("no supported"),
                    "Empty-folder state is incorrect.");
                await editor.LoadAsync(Path.Combine(TemporaryDirectory, "source.png"));
                Check(!editor.HasFolder && editor.MediaItems.Count == 0 && editor.HasImage,
                    "Single-file opening retained an unrelated folder ribbon.");
                Check(ReadPixels(editor.Preview!).SequenceEqual(PhotoService.Correct(
                    PhotoService.Load(Path.Combine(TemporaryDirectory, "source.png"), true),
                    AutoRgbSettings(PhotoService.Load(Path.Combine(TemporaryDirectory, "source.png"), true))).Pixels),
                    "Opening a single file did not apply its own Auto RGB.");
                var warmth = FindVisuals<AdjustmentControl>(window).Single(control => control.Label == "Warmth");
                foreach (var control in FindVisuals<Slider>(warmth).Cast<Control>()
                    .Concat(FindVisuals<TextBox>(warmth)).Concat(FindVisuals<ComboBox>(window)))
                {
                    control.Focus();
                    foreach (var direction in new[] { System.Windows.Input.Key.Left, System.Windows.Input.Key.Right })
                    {
                        var key = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                            PresentationSource.FromVisual(window), Environment.TickCount, direction)
                        { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
                        window.RaiseEvent(key);
                        Check(key.Handled && !editor.IsBusy && !editor.HasFolder,
                            "Left / Right was passed to an editing control without an open shuttle.");
                    }
                }
                ((Border)window.FindName("PreviewSurface")).Focus();
                editor.Reset();
                await WaitForPreview(editor);
                Check(ReadPixels(editor.Preview!).SequenceEqual(PhotoService.Correct(
                    PhotoService.Load(Path.Combine(TemporaryDirectory, "source.png"), true), CorrectionSettings.Neutral).Pixels),
                    "Explicit reset no longer restores default correction.");
            });
        }
        finally
        {
            window.Close();
            await editor.ThumbnailsLoaded;
        }
    }

    private static async Task RunReviewTests()
    {
        string folder = Path.Combine(TemporaryDirectory, "review workflow");
        Directory.CreateDirectory(folder);
        string recycled = Path.Combine(folder, "test-recycled");
        Directory.CreateDirectory(recycled);
        string approved = Path.Combine(folder, "01-keep.approved.png");
        string originalVideo = Path.Combine(folder, "04-video.48p.original.mp4");
        foreach (string name in new[] { "01-keep.png", "02-delete.png", "03-correct.png" })
            File.Copy(Path.Combine(TemporaryDirectory, "source.png"), Path.Combine(folder, name));
        File.Copy(Path.Combine(TemporaryDirectory, "underwater clip.mp4"), Path.Combine(folder, "04-video.mp4"));
        var recycledPaths = new List<string>();
        bool failRecycle = false;
        var editor = new EditorViewModel(path =>
        {
            if (failRecycle)
                throw new IOException("Test recycle failure");
            recycledPaths.Add(path);
            File.Move(path, Path.Combine(recycled, Path.GetFileName(path)));
            return Task.CompletedTask;
        });
        var window = new MainWindow(editor);
        window.Show();
        try
        {
            await TestAsync("Space moves the original unchanged and advances; Delete alone recycles and advances", async () =>
            {
                await editor.OpenFolderAsync(folder);
                await editor.ThumbnailsLoaded;
                editor.Warmth = -20;
                byte[] original = File.ReadAllBytes(Path.Combine(folder, "01-keep.png"));
                ((Border)window.FindName("PreviewSurface")).Focus();
                var key = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(window), Environment.TickCount, System.Windows.Input.Key.Space)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
                window.RaiseEvent(key);
                var timer = Stopwatch.StartNew();
                while ((editor.IsBusy || editor.FileName != "02-delete.png" || editor.SelectedMediaIndex != 0)
                    && timer.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(20);
                Check(key.Handled && editor.FileName == "02-delete.png" && editor.MediaItems.Count == 3
                    && recycledPaths.Count == 0 && !File.Exists(Path.Combine(folder, "01-keep.png"))
                    && File.ReadAllBytes(approved).SequenceEqual(original)
                    && !Directory.Exists(Path.Combine(folder, "Unchanged")),
                    "Keep original changed or recycled the source, created an archive copy, or failed to advance.");
                await editor.ThumbnailsLoaded;
                var deleteKey = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(window), Environment.TickCount, System.Windows.Input.Key.Delete)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
                window.RaiseEvent(deleteKey);
                timer.Restart();
                while ((editor.IsBusy || editor.FileName != "03-correct.png" || editor.SelectedMediaIndex != 0)
                    && timer.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(20);
                Check(deleteKey.Handled && editor.FileName == "03-correct.png" && editor.MediaItems.Count == 2
                    && recycledPaths.Count == 1 && !File.Exists(Path.Combine(folder, "02-delete.png")) && editor.Warmth == 0,
                    $"Delete did not recycle only the selected item or advance: handled {deleteKey.Handled}, file {editor.FileName}, items {editor.MediaItems.Count}, recycled {recycledPaths.Count}, warmth {editor.Warmth}, status {editor.Status}.");
            });
            await TestAsync("Changing filters does not resurrect reviewed files or lose the current selection", async () =>
            {
                var preview = editor.Preview;
                editor.ShowPhotos = false;
                Check(editor.MediaItems.Count == 1 && editor.MediaItems[0].IsVideo && editor.SelectedMediaIndex == -1,
                    "Review workflow did not filter the remaining queue.");
                editor.ShowPhotos = true;
                Check(editor.MediaItems.Count == 2 && editor.SelectedMediaIndex == 0
                    && editor.MediaItems.All(item => item.FileName is not ("01-keep.png" or "02-delete.png"))
                    && ReferenceEquals(preview, editor.Preview) && File.Exists(approved),
                    "Changing filters resurrected reviewed originals or discarded the displayed item.");
                var toggle = (CheckBox)window.FindName("ShowProcessedToggle");
                Check(toggle.IsVisible && toggle.IsChecked == false, "The processed filter was missing or on by default.");
                toggle.IsChecked = true;
                Check(editor.MediaItems.Count == 3 && editor.MediaItems[0].Path == approved && editor.SelectedMediaIndex == 1
                    && ReferenceEquals(preview, editor.Preview), "Showing processed files changed the preview or lost the selection.");
                toggle.IsChecked = false;
                await editor.ThumbnailsLoaded;
            });
            await TestAsync("Enter saves full-resolution edits and archives the source without overwriting either destination", async () =>
            {
                string existing = Path.Combine(folder, "03-correct.corrected.png");
                byte[] sentinel = [12, 34, 56];
                File.WriteAllBytes(existing, sentinel);
                string existingOriginal = Path.Combine(folder, "03-correct.original.png");
                File.WriteAllBytes(existingOriginal, sentinel);
                byte[] original = File.ReadAllBytes(Path.Combine(folder, "03-correct.png"));
                editor.Warmth = 40;
                var savedSettings = EditorSettings(editor);
                editor.ShowOriginal = true;
                await editor.ThumbnailsLoaded;
                var enter = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(window), Environment.TickCount, System.Windows.Input.Key.Enter)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
                DateTime reviewStarted = DateTime.UtcNow;
                string output = Path.Combine(folder, "03-correct (1).corrected.png");
                ChooseExportName(window, archive: true);
                window.RaiseEvent(enter);
                var timer = Stopwatch.StartNew();
                while ((editor.IsBusy || !editor.IsVideo || editor.SelectedMediaIndex != 0) && timer.Elapsed < TimeSpan.FromSeconds(15))
                    await Task.Delay(20);
                CheckPhotoAttribution(output, reviewStarted);
                var actual = PhotoService.Load(output, false);
                string archivedSource = Path.Combine(folder, "03-correct (1).original.png");
                var expected = PhotoService.Correct(PhotoService.Load(archivedSource, false),
                    savedSettings);
                Check(enter.Handled && actual.Pixels.SequenceEqual(expected.Pixels) && actual.Width == 240
                    && File.ReadAllBytes(existing).SequenceEqual(sentinel) && editor.IsVideo && recycledPaths.Count == 1
                    && File.ReadAllBytes(existingOriginal).SequenceEqual(sentinel)
                    && File.ReadAllBytes(archivedSource).SequenceEqual(original),
                    "Saving edits lost changes, overwrote a destination, recycled the source, or failed to archive/advance.");
                Check(!File.Exists(Path.Combine(folder, "03-correct.png")), "Uncorrected photo remained after a successful corrected keep.");
                Check(editor.Warmth == 0 && editor.Strength == 0,
                    "Advancing after a corrected keep inherited old grading.");
            });
            await TestAsync("Corrected video review stops playback and saves a playable full clip with audio", async () =>
            {
                byte[] original = File.ReadAllBytes(Path.Combine(folder, "04-video.mp4"));
                await editor.ThumbnailsLoaded;
                if (!editor.IsPlaying)
                    editor.TogglePlayback();
                await WaitForPlaybackFrame(editor, 0.2);
                DateTime reviewStarted = DateTime.UtcNow;
                await editor.ReviewAsync(ReviewAction.KeepCorrected);
                string output = Path.Combine(folder, "04-video.48p.corrected.mp4");
                var info = await VideoService.ProbeAsync(output);
                string json = await RunVideoToolAsync("ffprobe", ["-v", "error", "-show_streams", "-show_format", "-of", "json", output]);
                using var document = JsonDocument.Parse(json);
                CheckExportComment(document.RootElement.GetProperty("format").GetProperty("tags").GetProperty("comment").GetString(), reviewStarted);
                Check(info.Width == 64 && info.Height == 48 && Math.Abs(info.DurationSeconds - 2) < 0.1
                    && document.RootElement.GetProperty("streams").EnumerateArray().Any(stream =>
                        stream.GetProperty("codec_type").GetString() == "audio"),
                    "Corrected review video was truncated, resized, or lost audio.");
                Check(!editor.IsPlaying && editor.IsEmpty && editor.MediaItems.Count == 0 && !editor.CanReview
                    && recycledPaths.Count == 1 && !File.Exists(Path.Combine(folder, "04-video.mp4"))
                    && File.ReadAllBytes(originalVideo).SequenceEqual(original),
                    "Final review retained playback or stale review actions, or failed to archive the full original unchanged.");
                await editor.OpenFolderAsync(folder);
                Check(editor.MediaItems.Count == 0 && editor.IsEmpty, "Reopening the source folder resurrected reviewed media.");
                editor.ShowProcessed = true;
                editor.ShowPhotos = false;
                Check(editor.MediaItems.Select(item => item.Path).SequenceEqual([output, originalVideo]),
                    "The processed filter did not combine with the video filter after reopening.");
                editor.ShowPhotos = true;
                editor.ShowProcessed = false;
            });
            await TestAsync("Failed saves, archive moves, deletes, and cancellation retain originals and completed edits", async () =>
            {
                string source = approved;
                Directory.CreateDirectory(Path.Combine(folder, "blocked"));
                string blockedSource = Path.Combine(folder, "blocked", "source.png");
                File.Copy(source, blockedSource);
                await editor.LoadAsync(blockedSource);
                using (File.Open(blockedSource, FileMode.Open, FileAccess.Read, FileShare.None))
                    await editor.ReviewAsync(ReviewAction.KeepCorrected);
                Check(File.Exists(blockedSource) && recycledPaths.Count == 1 && editor.HasImage
                    && editor.Status.Contains("Original kept"), "Export failure recycled the source or cleared the preview.");
                string blockedArchiveFolder = Path.Combine(folder, "blocked archive");
                Directory.CreateDirectory(blockedArchiveFolder);
                string archiveSource = Path.Combine(blockedArchiveFolder, "source.png");
                File.Copy(source, archiveSource);
                await editor.LoadAsync(archiveSource);
                using (File.Open(archiveSource, FileMode.Open, FileAccess.Read, FileShare.Read))
                    await editor.ReviewAsync(ReviewAction.KeepCorrected);
                string destination = Path.Combine(blockedArchiveFolder, "source.corrected.png");
                Check(File.ReadAllBytes(archiveSource).SequenceEqual(File.ReadAllBytes(source))
                    && File.Exists(destination) && editor.HasImage && editor.CanReview && recycledPaths.Count == 1
                    && editor.Status.Contains("could not be renamed"),
                    "Archive failure lost the source, completed edit, or current review item.");
                failRecycle = true;
                await editor.ReviewAsync(ReviewAction.Delete);
                Check(File.Exists(archiveSource) && File.Exists(destination) && editor.HasImage && recycledPaths.Count == 1
                    && editor.Status.Contains("Original kept"), "Recycle failure lost the original or successful edit.");
                await editor.LoadAsync(originalVideo);
                var pending = editor.ReviewAsync(ReviewAction.KeepCorrected);
                editor.CancelExport();
                await pending;
                Check(File.Exists(originalVideo) && recycledPaths.Count == 1 && editor.CanReview
                    && Directory.GetFiles(folder, "*.mp4").Length == 2,
                    "Canceled corrected review removed its source or left partial output.");
            });
        }
        finally
        {
            window.Close();
            await editor.ThumbnailsLoaded;
        }
        await TestAsync("Keep original moves photos and videos byte-exact without overwriting or making archive copies", async () =>
        {
            string keepFolder = Path.Combine(TemporaryDirectory, "keep originals");
            Directory.CreateDirectory(keepFolder);
            using var keepEditor = new EditorViewModel(_ => throw new InvalidOperationException("Keeping originals must not recycle files."));
            foreach (var (fixture, name) in new[]
            {
                ("source.png", "photo.png"), ("underwater clip.mp4", "video.mp4")
            })
            {
                string source = Path.Combine(keepFolder, name);
                File.Copy(Path.Combine(TemporaryDirectory, fixture), source);
                byte[] bytes = File.ReadAllBytes(source);
                string suffix = name == "video.mp4" ? ".48p.approved.mp4" : ".approved.png";
                string existing = Path.Combine(keepFolder, Path.GetFileNameWithoutExtension(name) + suffix);
                byte[] sentinel = [12, 34, 56];
                File.WriteAllBytes(existing, sentinel);
                await keepEditor.LoadAsync(source);
                keepEditor.PausePlayback();
                await WaitForPreview(keepEditor);
                keepEditor.Warmth = 80;
                keepEditor.RotateRight();
                if (keepEditor.IsVideo)
                {
                    keepEditor.CutVideoAt(0.5, true);
                    await WaitForPreview(keepEditor);
                }
                await keepEditor.ReviewAsync(ReviewAction.KeepAsIs);
                string destination = Path.Combine(keepFolder, Path.GetFileNameWithoutExtension(name) + " (1)" + suffix);
                Check(!File.Exists(source) && File.ReadAllBytes(destination).SequenceEqual(bytes)
                    && File.ReadAllBytes(existing).SequenceEqual(sentinel) && keepEditor.IsEmpty
                    && !Directory.Exists(Path.Combine(keepFolder, "Original"))
                    && !Directory.Exists(Path.Combine(keepFolder, "Corrected")),
                    "Keeping an original applied edits, lost bytes, overwrote a file, or created an unnecessary copy.");
            }
            await keepEditor.OpenFolderAsync(keepFolder);
            Check(keepEditor.MediaItems.Count == 0, "Kept originals reappeared when reopening the source folder.");
        });
        await TestAsync("A failed keep-original move preserves the selected source and review queue", async () =>
        {
            string keepFolder = Path.Combine(TemporaryDirectory, "blocked keep");
            Directory.CreateDirectory(keepFolder);
            string source = Path.Combine(keepFolder, "source.png");
            File.Copy(Path.Combine(TemporaryDirectory, "source.png"), source);
            byte[] bytes = File.ReadAllBytes(source);
            using var keepEditor = new EditorViewModel(_ => throw new InvalidOperationException("Keeping originals must not recycle files."));
            await keepEditor.OpenFolderAsync(keepFolder);
            await keepEditor.ThumbnailsLoaded;
            using (File.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                await keepEditor.ReviewAsync(ReviewAction.KeepAsIs);
            Check(File.ReadAllBytes(source).SequenceEqual(bytes) && keepEditor.CanReview && keepEditor.HasImage
                && keepEditor.SelectedMediaIndex == 0 && keepEditor.MediaItems.Single().Path == source
                && keepEditor.Status.Contains("Original kept") && !Directory.Exists(Path.Combine(keepFolder, "Original"))
                && !Directory.Exists(Path.Combine(keepFolder, "Corrected")),
                "A failed move changed the source, advanced the queue, or created an unnecessary copy.");
        });
        await TestAsync("Windows recycle operation preserves recoverable bytes rather than permanently deleting", async () =>
        {
            string source = Path.Combine(TemporaryDirectory, "recycle-test-" + Guid.NewGuid().ToString("N") + ".png");
            File.Copy(Path.Combine(TemporaryDirectory, "source.png"), source);
            byte[] bytes = File.ReadAllBytes(source);
            string bin = Path.Combine(Path.GetPathRoot(source)!, "$Recycle.Bin",
                System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value);
            await RecycleBinService.MoveAsync(source);
            Check(!File.Exists(source), "Recycle operation left the selected file in place.");
            string? infoPath = Directory.EnumerateFiles(bin, "$I*").FirstOrDefault(path =>
                System.Text.Encoding.Unicode.GetString(File.ReadAllBytes(path)).Contains(source, StringComparison.Ordinal));
            Check(infoPath is not null, "No recoverable Recycle Bin entry exists for the test file.");
            string dataPath = Path.Combine(bin, "$R" + Path.GetFileName(infoPath!)[2..]);
            try
            {
                Check(File.ReadAllBytes(dataPath).SequenceEqual(bytes), "Recycling did not preserve the original bytes.");
            }
            finally
            {
                File.Move(dataPath, source);
                File.Delete(infoPath!);
            }
            await ThrowsAsync<FileNotFoundException>(() => RecycleBinService.MoveAsync(source + ".missing"));
        });
    }

    private static async Task RunAttributionTests()
    {
        string source = CreateFixture("Edited by SeaClear.png", 16, 16);
        string taggedPng = Path.Combine(TemporaryDirectory, "previously-edited.png");
        string taggedJpeg = Path.Combine(TemporaryDirectory, "previously-edited.jpg");
        PhotoService.Export(source, taggedPng, CorrectionSettings.Neutral);
        PhotoService.Export(source, taggedJpeg, CorrectionSettings.Neutral);
        Test("Photo attribution reads all PNG text chunks and JPEG software without matching unrelated editor names", () =>
        {
            foreach (var (software, comment, expected) in new[]
            {
                ("Other editor", "Edited by SeaClear 1.0.0; invalid optional export date", true),
                ("SeaClear 1.0.0", "Other comment", true),
                ("SeaClearwater", "Edited by SeaClearwater", false),
                ("Other editor", "A caption mentioning Edited by SeaClear", false)
            })
                foreach (bool png in new[] { false, true })
                {
                    BitmapMetadata metadata;
                    BitmapEncoder encoder;
                    if (png)
                    {
                        metadata = new BitmapMetadata("png");
                        metadata.SetQuery("/[0]tEXt/{str=Title}", "Unrelated text");
                        metadata.SetQuery("/[1]tEXt/{str=Comment}", comment);
                        metadata.SetQuery("/[2]tEXt/{str=Software}", software);
                        encoder = new PngBitmapEncoder();
                    }
                    else
                    {
                        metadata = new BitmapMetadata("jpg") { ApplicationName = software, Comment = comment };
                        encoder = new JpegBitmapEncoder();
                    }
                    encoder.Frames.Add(BitmapFrame.Create(PhotoService.Load(source, false).ToBitmap(), null, metadata, null));
                    string path = Path.Combine(TemporaryDirectory, "attribution-fields." + (png ? "png" : "jpg"));
                    using (var stream = File.Create(path))
                        encoder.Save(stream);
                    Check(PhotoService.ReadDetails(path).PreviouslyEditedBySeaClear == expected,
                        $"Attribution was incorrectly detected for {metadata.Format}: software '{software}', comment '{comment}'.");
                }
        });
        await TestAsync("Opening attributed photos and videos displays the source badge and clears it on untagged media or review", async () =>
        {
            string video = Path.Combine(TemporaryDirectory, "attribution-source.mp4");
            string taggedVideo = Path.Combine(TemporaryDirectory, "previously-edited.mp4");
            string remuxedVideo = Path.Combine(TemporaryDirectory, "previously-edited.mkv");
            await RunVideoToolAsync("ffmpeg",
            [
                "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=64x48:rate=5:duration=2",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", video
            ]);
            await VideoService.ExportAsync(await VideoService.ProbeAsync(video), taggedVideo, CorrectionSettings.Neutral);
            await RunVideoToolAsync("ffmpeg", ["-v", "error", "-i", taggedVideo, "-c", "copy", remuxedVideo]);
            var window = new MainWindow();
            var editor = window.Editor;
            window.Show();
            try
            {
                var badge = (Border)window.FindName("SeaClearEditIndicator");
                void CheckBadge(bool expected)
                {
                    window.UpdateLayout();
                    Check(editor.PreviouslyEditedBySeaClear == expected && badge.IsVisible == expected,
                        "The metadata-backed SeaClear indicator does not match the currently opened source.");
                }
                async Task WaitForSourcePreview(string context)
                {
                    try { await WaitForPreview(editor); }
                    catch (Exception ex)
                    {
                        throw new Exception($"{context}: {ex.Message} Rendering={editor.IsRendering}, seeking={editor.IsSeeking}, playing={editor.IsPlaying}; {editor.Status}", ex);
                    }
                }
                CheckBadge(false);
                foreach (var (path, expected) in new[]
                {
                    (taggedPng, true), (source, false), (taggedJpeg, true),
                    (video, false), (taggedVideo, true), (remuxedVideo, true), (source, false)
                })
                {
                    byte[] bytes = await File.ReadAllBytesAsync(path);
                    await editor.LoadAsync(path);
                    editor.PausePlayback();
                    await WaitForSourcePreview(Path.GetFileName(path));
                    Check(editor.HasImage, "An otherwise supported file failed to load while reading optional attribution.");
                    CheckBadge(expected);
                    Check((await File.ReadAllBytesAsync(path)).SequenceEqual(bytes), "Opening media rewrote the source's metadata.");
                }
                editor.Warmth = 25;
                await WaitForSourcePreview("Unsaved adjustment");
                CheckBadge(false);
                await editor.LoadAsync(taggedPng);
                await editor.LoadAsync(taggedPng + ".missing");
                CheckBadge(true);
                editor.Reset();
                await WaitForSourcePreview("Reset attributed source");
                CheckBadge(true);
                byte[] originalBytes = await File.ReadAllBytesAsync(taggedPng);
                await editor.ReviewAsync(ReviewAction.KeepAsIs);
                CheckBadge(false);
                string kept = Path.ChangeExtension(taggedPng, ".approved.png");
                Check(editor.IsEmpty && !File.Exists(taggedPng) && (await File.ReadAllBytesAsync(kept)).SequenceEqual(originalBytes),
                    "Clearing the reviewed source retained its badge or changed the kept original.");
            }
            finally { window.Close(); }
        });
    }

    private static void CheckPhotoAttribution(string path, DateTime exportStarted)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var metadata = (BitmapMetadata)decoder.Frames[0].Metadata;
        bool jpeg = decoder is JpegBitmapDecoder;
        string? software = jpeg ? metadata.ApplicationName : metadata.GetQuery("/tEXt/{str=Software}") as string;
        string? comment = jpeg ? metadata.Comment : metadata.GetQuery("/[1]tEXt/{str=Comment}") as string;
        Check(software?.StartsWith("SeaClear ", StringComparison.Ordinal) == true
            && comment?.StartsWith($"Edited by {software};", StringComparison.Ordinal) == true,
            "The exported photo is missing its SeaClear software or attribution metadata.");
        CheckExportComment(comment, exportStarted);
    }

    private static void CheckExportComment(string? comment, DateTime exportStarted)
    {
        const string prefix = "Edited by SeaClear ";
        const string separator = "; exported UTC ";
        int split = comment?.IndexOf(separator, StringComparison.Ordinal) ?? -1;
        Check(comment?.StartsWith(prefix, StringComparison.Ordinal) == true && split > prefix.Length,
            "The exported media is missing its SeaClear attribution comment.");
        Check(Version.TryParse(comment![prefix.Length..split], out _)
            && DateTime.TryParseExact(comment[(split + separator.Length)..], "O",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var exported)
            && exported.Kind == DateTimeKind.Utc && exported >= exportStarted && exported <= DateTime.UtcNow,
            "The SeaClear attribution is missing a valid application version or UTC export timestamp.");
    }

    private static async Task WaitForPlaybackFrame(EditorViewModel editor, double position)
    {
        var timer = Stopwatch.StartNew();
        while (editor.IsPlaying && editor.FramePosition < position - 0.001 && timer.Elapsed < TimeSpan.FromSeconds(10))
            await Task.Delay(20);
        Check(editor.IsPlaying && editor.FramePosition >= position - 0.001,
            $"Playback did not reach {position:0.###} seconds: {editor.Status}");
    }

    private static void SelectPreviewView(MainWindow window, string view)
    {
        for (int i = 0; i < 4 && (string)window.PreviewViewButton.Content != view; i++)
            window.PreviewViewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check((string)window.PreviewViewButton.Content == view, $"The View button did not reach {view}.");
    }

    private static async Task WaitForPreview(EditorViewModel editor)
    {
        var timer = Stopwatch.StartNew();
        while (editor.IsUpdating && timer.Elapsed < TimeSpan.FromSeconds(30))
            await Task.Delay(20);
        Check(!editor.IsUpdating && editor.Preview is not null, "Preview timed out.");
    }

    private static async Task CheckParadeMatchesPreview(RgbParadeControl chart, EditorViewModel editor)
    {
        var source = editor.Preview!;
        var timer = Stopwatch.StartNew();
        while ((chart.Parade is null || !ReferenceEquals(chart.RenderedSource, source)
            || chart.RenderedVersion != editor.PreviewVersion
            || chart.RotationDegrees != editor.RotationDegrees) && timer.Elapsed < TimeSpan.FromSeconds(10))
            await Task.Delay(20);
        Check(chart.Parade is not null && ReferenceEquals(chart.RenderedSource, source)
            && chart.RenderedVersion == editor.PreviewVersion
            && chart.RotationDegrees == editor.RotationDegrees && chart.LastError is null,
            $"The parade did not update to the displayed frame: {chart.LastError}");
        var expected = RgbParade.Calculate(ReadPixels(source), source.PixelWidth, source.PixelHeight, editor.RotationDegrees);
        Check(chart.Parade!.SampleCount == expected.SampleCount, "The parade retained another image's samples.");
        for (int channel = 0; channel < 3; channel++)
            for (int column = 0; column < RgbParade.Columns; column++)
                for (int level = 0; level < 256; level++)
                    Check(chart.Parade[channel, column, level] == expected[channel, column, level],
                        "The displayed parade does not match the preview.");
    }

    private static async Task RunVideoTests()
    {
        string source = Path.Combine(TemporaryDirectory, "underwater clip.mp4");
        await RunVideoToolAsync("ffmpeg",
        [
            "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=64x48:rate=5:duration=2",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=2",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", source
        ]);
        await TestAsync("Video probe, first-frame decode, and seeking use real frames", async () =>
        {
            var video = await VideoService.ProbeAsync(source);
            Check(video.Width == 64 && video.Height == 48 && Math.Abs(video.FrameRate - 5) < 0.01,
                "Video metadata is incorrect.");
            Check(Math.Abs(video.DurationSeconds - 2) < 0.1, "Video duration is incorrect.");
            var first = await VideoService.ReadFrameAsync(video, 0, true);
            var later = await VideoService.ReadFrameAsync(video, 1.4, true);
            Check(first.Width == 64 && first.Height == 48 && !first.Pixels.SequenceEqual(later.Pixels),
                "Seeking did not change the decoded frame.");
            var last = await VideoService.ReadFrameAsync(video, 999, true);
            var expectedLast = await VideoService.ReadFrameAsync(video, video.LastFrameSeconds, true);
            Check(last.Pixels.SequenceEqual(expectedLast.Pixels),
                "End-of-video seek did not clamp to a decodable frame.");
        });
        await TestAsync("Full video export applies the C# correction and retains audio", async () =>
        {
            var info = await VideoService.ProbeAsync(source);
            byte[] originalFile = await File.ReadAllBytesAsync(source);
            string output = Path.Combine(TemporaryDirectory, "corrected video.mp4");
            var settings = new CorrectionSettings
            {
                RedGain = 0.5,
                GreenGain = 1.5,
                BlueGain = 0,
                RedLuminosity = 0.05,
                GreenLuminosity = -0.02,
                BlueLuminosity = 0.03
            };
            DateTime exportStarted = DateTime.UtcNow;
            await Task.Run(() => VideoService.ExportAsync(info, output, settings));
            var exportedInfo = await VideoService.ProbeAsync(output);
            Check(exportedInfo.Width == 64 && exportedInfo.Height == 48
                && Math.Abs(exportedInfo.DurationSeconds - info.DurationSeconds) < 0.25,
                "Export changed video dimensions or timing.");
            var first = await VideoService.ReadFrameAsync(info, 0, false);
            var expected = PhotoService.Correct(first, settings);
            var actual = await VideoService.ReadFrameAsync(exportedInfo, 0, false);
            double meanError = Enumerable.Range(0, actual.Pixels.Length).Where(i => i % 4 != 3)
                .Average(i => Math.Abs(actual.Pixels[i] - expected.Pixels[i]));
            Check(meanError < 12, $"Compressed export did not retain the C# correction (mean channel error {meanError:F2}).");
            string metadata = await RunVideoToolAsync("ffprobe", ["-v", "error", "-show_streams", "-show_format", "-of", "json", output]);
            using var json = JsonDocument.Parse(metadata);
            CheckExportComment(json.RootElement.GetProperty("format").GetProperty("tags").GetProperty("comment").GetString(), exportStarted);
            Check(json.RootElement.GetProperty("streams").EnumerateArray().Any(stream =>
                stream.GetProperty("codec_type").GetString() == "audio" && stream.GetProperty("codec_name").GetString() == "aac"),
                "The default compressed export lost its AAC audio track.");
            Check((await File.ReadAllBytesAsync(source)).SequenceEqual(originalFile), "Video export modified the original.");
            await ThrowsAsync<IOException>(() => VideoService.ExportAsync(info, source, new()));
            await ThrowsAsync<NotSupportedException>(() => VideoService.ExportAsync(info, output + ".avi", new()));
        });
        await TestAsync("Video export cancellation preserves existing files and removes partial output", async () =>
        {
            var info = await VideoService.ProbeAsync(source);
            string output = Path.Combine(TemporaryDirectory, "canceled.mp4");
            byte[] existing = [1, 2, 3, 4];
            await File.WriteAllBytesAsync(output, existing);
            using var cancellation = new CancellationTokenSource();
            var progress = new InlineProgress(value => { if (value > 0) cancellation.Cancel(); });
            await ThrowsAsync<OperationCanceledException>(() => Task.Run(() =>
                VideoService.ExportAsync(info, output, new(), progress, cancellation.Token)));
            Check((await File.ReadAllBytesAsync(output)).SequenceEqual(existing), "Canceled export replaced an existing file.");
            Check(Directory.GetFiles(TemporaryDirectory, "canceled.mp4.*.mp4").Length == 0,
                "Canceled export left a partial output.");
        });
        await TestAsync("Portrait videos normalize rotation and silent videos export without audio", async () =>
        {
            string portrait = Path.Combine(TemporaryDirectory, "portrait.mov");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-display_rotation", "90", "-i", source, "-c", "copy", "-an", portrait]);
            var info = await VideoService.ProbeAsync(portrait);
            Check(info.Width == 48 && info.Height == 64, "Portrait display dimensions were not rotated.");
            var first = await VideoService.ReadFrameAsync(info, 0, true);
            Check(first.Width == 48 && first.Height == 64, "Portrait preview was not upright.");
            string output = Path.Combine(TemporaryDirectory, "portrait-export.mp4");
            await Task.Run(() => VideoService.ExportAsync(info, output, new()));
            var exported = await VideoService.ProbeAsync(output);
            Check(exported.Width == 48 && exported.Height == 64, "Portrait export applied rotation twice.");
        });
        await TestAsync("Invalid videos and canceled frame reads report errors", async () =>
        {
            string corrupt = Path.Combine(TemporaryDirectory, "corrupt.mp4");
            await File.WriteAllTextAsync(corrupt, "not a video");
            await ThrowsAsync<InvalidDataException>(() => VideoService.ProbeAsync(corrupt));
            var info = await VideoService.ProbeAsync(source);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await ThrowsAsync<OperationCanceledException>(() => VideoService.ReadFrameAsync(info, 0, true, cancellation.Token));
        });
        await TestAsync("Large video previews stay bounded while export retains full resolution", async () =>
        {
            string large = Path.Combine(TemporaryDirectory, "large-video.mp4");
            await RunVideoToolAsync("ffmpeg",
            [
                "-v", "error", "-f", "lavfi", "-i", "color=c=0x428caa:size=1920x1080:rate=1:duration=1",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", large
            ]);
            var info = await VideoService.ProbeAsync(large);
            var preview = await VideoService.ReadFrameAsync(info, 0, true);
            Check(preview.Width == 1600 && preview.Height == 900, "Video preview was not scaled proportionally.");
            string output = Path.Combine(TemporaryDirectory, "large-video-export.mp4");
            await Task.Run(() => VideoService.ExportAsync(info, output, new()));
            var exported = await VideoService.ProbeAsync(output);
            Check(exported.Width == 1920 && exported.Height == 1080, "Video export used preview resolution.");
        });
        await TestAsync("HDR input is rejected rather than processed as SDR", async () =>
        {
            string hdr = Path.Combine(TemporaryDirectory, "hdr-tagged.mp4");
            await RunVideoToolAsync("ffmpeg",
            [
                "-v", "error", "-f", "lavfi", "-i", "color=size=64x48:rate=5:duration=0.2",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", "-color_primaries", "bt2020",
                "-colorspace", "bt2020nc", "-color_trc", "smpte2084",
                "-x264-params", "transfer=smpte2084:colorprim=bt2020:colormatrix=bt2020nc", hdr
            ]);
            await ThrowsAsync<NotSupportedException>(() => VideoService.ProbeAsync(hdr));
        });
    }

    private static async Task RunPlaybackTests(EditorViewModel editor, MainWindow window, string source)
    {
        await TestAsync("Auto RGB fits live and paused video safely and keeps channel settings fixed during playback", async () =>
        {
            editor.Reset();
            await editor.LoadAsync(source);
            editor.Exposure = 3;
            Check(editor.IsPlaying && editor.CanAutoFitRgb, "Live video did not enable Auto RGB.");
            var button = FindVisuals<Button>(window).Single(control =>
                System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "AutoRgb");
            Check(button.IsEnabled, "The Auto RGB button remained disabled during playback.");
            byte[] pixels = ReadPixels(editor.OriginalPreview!);
            var expected = ColorProcessor.AutoFitRgb(pixels, editor.OriginalPreview!.PixelWidth,
                editor.OriginalPreview.PixelHeight, EditorSettings(editor));
            await editor.AutoFitRgbAsync();
            Check(editor.IsPlaying && editor.ProtectHighlights
                && Math.Abs(editor.RedGain - expected.RedGain * 100) < 1e-8
                && Math.Abs(editor.GreenGain - expected.GreenGain * 100) < 1e-8
                && Math.Abs(editor.BlueGain - expected.BlueGain * 100) < 1e-8,
                "Live fitting stopped playback or analyzed a recycled frame instead of its snapshot.");
            double[] channels = [editor.RedGain, editor.GreenGain, editor.BlueGain,
                editor.RedLuminosity, editor.GreenLuminosity, editor.BlueLuminosity];
            long version = editor.PreviewVersion;
            var timer = Stopwatch.StartNew();
            while (editor.PreviewVersion < version + 3 && timer.Elapsed < TimeSpan.FromSeconds(10))
                await Task.Delay(20);
            Check(editor.IsPlaying && editor.PreviewVersion >= version + 3
                && channels.SequenceEqual(new double[] { editor.RedGain, editor.GreenGain, editor.BlueGain,
                    editor.RedLuminosity, editor.GreenLuminosity, editor.BlueLuminosity }),
                "Playback recomputed Auto RGB and changed the channel settings.");
            editor.PausePlayback();
            await WaitForPreview(editor);
            await editor.AutoFitRgbAsync();
            await WaitForPreview(editor);
            byte[] output = ReadPixels(editor.Preview!);
            Check(!editor.IsPlaying && editor.CanExport && Enumerable.Range(0, output.Length / 4).All(i =>
                output[i * 4] <= 250 && output[i * 4 + 1] <= 250 && output[i * 4 + 2] <= 250),
                "Fitting a paused video restarted playback or left clipped highlights.");
            string destination = Path.Combine(TemporaryDirectory, "auto-rgb-video.mp4");
            await editor.ExportAsync(destination);
            var exported = await VideoService.ProbeAsync(destination);
            var original = await VideoService.ProbeAsync(source);
            using var metadata = JsonDocument.Parse(await RunVideoToolAsync("ffprobe",
                ["-v", "error", "-show_streams", "-of", "json", destination]));
            Check(exported.Width == original.Width && exported.Height == original.Height
                && Math.Abs(exported.DurationSeconds - original.DurationSeconds) < 0.2
                && metadata.RootElement.GetProperty("streams").EnumerateArray().Any(stream =>
                    stream.GetProperty("codec_type").GetString() == "audio"),
                "Video export with fitted channels lost full resolution, duration, or audio.");
            editor.Reset();
        });
        await TestAsync("High-rate playback reduces frames before processing and pause restores preview detail", async () =>
        {
            string fast = Path.Combine(TemporaryDirectory, "high-rate-playback.mp4");
            await RunVideoToolAsync("ffmpeg",
            [
                "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=60:duration=2",
                "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", fast
            ]);
            var info = await VideoService.ProbeAsync(fast);
            int count = 0;
            double previous = -1;
            await foreach (var (frame, position) in VideoService.ReadPlaybackAsync(info, 0))
            {
                Check(frame.Width == 640 && frame.Height == 360 && position > previous,
                    "Playback did not bound resolution or preserve monotonic timestamps.");
                if (count > 0)
                    Check(Math.Abs(position - previous - 1.0 / 30) < 0.000001, "Playback timestamps ignored the capped rate.");
                previous = position;
                count++;
            }
            Check(count == 60, "Excess source frames were not discarded before transfer/processing.");
            await editor.LoadAsync(fast);
            Check(editor.OriginalPreview!.PixelWidth == 1280, "Initial preview lost detail.");
            Check(editor.IsPlaying, "Loaded video did not start playback automatically.");
            SelectScope(window, 0);
            var parade = (RgbParadeControl)window.FindName("ParadeChart");
            await WaitForPlaybackFrame(editor, 0.1);
            Check(editor.OriginalPreview!.PixelWidth == 640, "Live playback did not use bounded frames.");
            SelectScope(window, 1);
            int samples = editor.HistogramCalculations;
            int changes = editor.ImageChangeCalculations;
            long firstVersion = editor.PreviewVersion;
            var sampling = Stopwatch.StartNew();
            await WaitForPlaybackFrame(editor, 1.2);
            int sampled = editor.HistogramCalculations - samples;
            int changed = editor.ImageChangeCalculations - changes;
            long displayed = editor.PreviewVersion - firstVersion;
            Check(sampled > 0 && sampled <= Math.Ceiling(sampling.Elapsed.TotalSeconds * 10) + 2
                && (displayed < 15 || sampled < displayed),
                "Visible playback histograms were not throttled independently of display frames.");
            Check(changed > 0 && changed <= Math.Ceiling(sampling.Elapsed.TotalSeconds * 10) + 2
                && (displayed < 15 || changed < displayed),
                "Playback RGB change readouts were not throttled independently of display frames.");
            SelectScope(window, 0);
            editor.PausePlayback();
            double paused = editor.FramePosition;
            await WaitForPreview(editor);
            var expected = await VideoService.ReadFrameAsync(info, paused, true);
            Check(editor.OriginalPreview!.PixelWidth == 1280 && editor.FramePosition == paused
                && ReadPixels(editor.OriginalPreview).SequenceEqual(expected.Pixels),
                "Pausing did not restore the same selected frame at normal preview resolution.");
            await CheckParadeMatchesPreview(parade, editor);
            SelectScope(window, 1);
            editor.VideoPosition = info.LastFrameSeconds - 0.2;
            await WaitForPreview(editor);
            long previousStamp = 0;
            double previousPosition = -1;
            double loopGap = double.NaN;
            void ObserveLoop(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (!editor.IsPlaying || args.PropertyName != nameof(EditorViewModel.FramePosition))
                    return;
                long now = Stopwatch.GetTimestamp();
                if (previousStamp != 0 && editor.FramePosition < previousPosition)
                    loopGap = Stopwatch.GetElapsedTime(previousStamp, now).TotalMilliseconds;
                previousStamp = now;
                previousPosition = editor.FramePosition;
            }
            editor.PropertyChanged += ObserveLoop;
            editor.TogglePlayback();
            var timer = Stopwatch.StartNew();
            try
            {
                while (editor.FramePosition > 0.5 && timer.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(20);
                Check(editor.IsPlaying && editor.FramePosition <= 0.5, "Rate-capped playback did not loop.");
                Check(double.IsFinite(loopGap) && loopGap < 500,
                    $"A continuous playback loop stalled for {loopGap:F1} ms.");
                Console.WriteLine($"PLAYBACK LOOP GAP 30 fps: {loopGap:F1} ms");
            }
            finally { editor.PropertyChanged -= ObserveLoop; }
            editor.PausePlayback();
            paused = editor.FramePosition;
            await WaitForPreview(editor);
            Check(!editor.IsPlaying && editor.FramePosition == paused && editor.OriginalPreview!.PixelWidth == 1280,
                "Pausing looped playback did not restore the selected frame at normal preview resolution.");
        });
        await TestAsync("Streaming playback decodes ordered frames from the requested position and cancels", async () =>
        {
            var info = await VideoService.ProbeAsync(source);
            var expected = await VideoService.ReadFrameAsync(info, 0.8, true);
            int count = 0;
            double previous = -1;
            await foreach (var (frame, position) in VideoService.ReadPlaybackAsync(info, 0.8))
            {
                Check(position > previous && position <= info.LastFrameSeconds, "Playback frame timestamps are invalid.");
                if (count == 0)
                    Check(frame.Pixels.SequenceEqual(expected.Pixels), "Playback did not start at the requested frame.");
                previous = position;
                count++;
            }
            Check(count == 6 && Math.Abs(previous - 1.8) < 0.001, "Playback did not decode the rest of the clip.");
            using var cancellation = new CancellationTokenSource();
            await ThrowsAsync<OperationCanceledException>(async () =>
            {
                await foreach (var item in VideoService.ReadPlaybackAsync(info, 0, cancellation.Token))
                    cancellation.Cancel();
            });
        });
        await TestAsync("Buffered decoding protects retained frames even when intermediate frames are dropped", async () =>
        {
            var info = await VideoService.ProbeAsync(source);
            var expected = new List<byte[]>();
            await foreach (var (frame, _) in VideoService.ReadPlaybackAsync(info, 0))
                expected.Add(frame.Pixels);
            var (width, height) = info.PlaybackSize;
            byte[] first = new byte[width * height * 4], second = new byte[first.Length];
            byte[]? retained = null, snapshot = null;
            int index = 0;
            await foreach (var (frame, _) in VideoService.ReadPlaybackBufferedAsync(info, 0,
                () => ReferenceEquals(retained, first) ? second : first))
            {
                Check(retained is null || retained.SequenceEqual(snapshot!),
                    "Decoding or dropping a frame overwrote the displayed source.");
                Check(frame.Pixels.SequenceEqual(expected[index]),
                    "Buffered playback differs from immutable frame decoding.");
                if (index++ % 3 == 0)
                {
                    retained = frame.Pixels;
                    snapshot = (byte[])retained.Clone();
                }
            }
            Check(index == expected.Count && retained!.SequenceEqual(snapshot!),
                "Buffered decoding lost frames or changed a retained frame on completion.");
            var read = await VideoService.ReadFrameIntoAsync(info, 0, first);
            Check(ReferenceEquals(read.Pixels, first) && first.SequenceEqual(expected[0]),
                "Seeking did not fill the supplied source buffer.");
            await ThrowsAsync<ArgumentException>(() => VideoService.ReadFrameIntoAsync(info, 0, new byte[4]));
        });
        await TestAsync("Continuous looping preserves frame order after a seek and cancels across loop boundaries", async () =>
        {
            var info = await VideoService.ProbeAsync(source);
            var expected = new List<byte[]>();
            await foreach (var (frame, _) in VideoService.ReadPlaybackAsync(info, 0))
                expected.Add(frame.Pixels);
            var (width, height) = info.PlaybackSize;
            byte[] pixels = new byte[width * height * 4];
            using var cancellation = new CancellationTokenSource();
            int count = 0;
            await ThrowsAsync<OperationCanceledException>(async () =>
            {
                await foreach (var (frame, position) in VideoService.ReadPlaybackBufferedAsync(
                    info, 0.8, () => pixels, cancellation.Token, loop: true))
                {
                    int index = (count + 4) % expected.Count;
                    Check(frame.Pixels.SequenceEqual(expected[index]),
                        $"Continuous looping changed frame order at frame {count}.");
                    Check(Math.Abs(position - index / info.PlaybackRate) < 0.000001,
                        "The looped timeline did not wrap to match the decoded frame.");
                    if (++count == 26)
                        cancellation.Cancel();
                }
            });
            Check(count == 26, "Looping ended prematurely or ignored cancellation.");
        });
        editor.Comparison = ComparisonMode.Single;
        await editor.LoadAsync(source);
        Check(editor.IsVerticalSplit && !editor.ShowOriginal, "Video did not open in vertical split.");
        editor.PausePlayback();
        editor.Reset();
        await WaitForPreview(editor);
        await TestAsync("Play/Stop toggles synchronized video playback and resumes after seeking", async () =>
        {
            var play = FindVisuals<Button>(window).Single(control =>
                System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "VideoPlaybackToggle");
            editor.Comparison = ComparisonMode.Vertical;
            var originalSurface = editor.OriginalPreview;
            var correctedSurface = editor.EditedPreview;
            play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(editor.IsPlaying && !editor.CanExport, "Play did not start or allowed conflicting export.");
            play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitForPreview(editor);
            Check(!editor.IsPlaying && editor.PlaybackLabel == "Play", "Stop did not pause playback and restore Play.");
            play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitForPlaybackFrame(editor, 0.4);
            SelectPreviewView(window, "Split slider");
            window.SplitPosition.Value = 0.3;
            Check(editor.IsSliderSplit && editor.IsPlaying && !editor.IsSeeking,
                "Using the comparison slider interrupted playback or started a seek.");
            editor.Warmth = 35;
            await WaitForPlaybackFrame(editor, 0.8);
            Check(ReferenceEquals(originalSurface, editor.OriginalPreview)
                && ReferenceEquals(correctedSurface, editor.EditedPreview),
                "Same-size playback frames recreated display surfaces.");
            play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            double paused = editor.FramePosition;
            await WaitForPreview(editor);
            await Task.Delay(250);
            Check(!editor.IsPlaying && editor.FramePosition == paused && editor.VideoPosition == paused && editor.CanExport,
                "Pause did not keep the displayed frame or restore export.");
            var originalPixels = ReadPixels(editor.OriginalPreview!);
            var expected = ColorProcessor.Process(originalPixels, editor.OriginalPreview!.PixelWidth,
                editor.OriginalPreview.PixelHeight, EditorSettings(editor));
            Check(ReadPixels(editor.EditedPreview!).SequenceEqual(expected), "Playback panes used different frames or stale edits.");
            CheckHistogramMatchesPreview(editor);
            editor.TogglePlayback();
            await WaitForPlaybackFrame(editor, paused + 0.2);
            editor.VideoPosition = 0.2;
            await WaitForPreview(editor);
            Check(editor.IsPlaying && Math.Abs(editor.FramePosition - 0.2) < 0.001,
                "Seeking during playback did not resume at the requested frame.");
            await WaitForPlaybackFrame(editor, 0.4);
            editor.PausePlayback();
            await WaitForPreview(editor);
            editor.ToggleOriginal();
            Check(editor.ShowOriginal && !editor.IsSplit && ReferenceEquals(editor.Preview, editor.OriginalPreview),
                "Video toggle did not select full-frame original.");
            editor.ToggleOriginal();
            editor.Reset();
            editor.VideoPosition = 0;
            await WaitForPreview(editor);
        });
        await TestAsync("Timeline seeks preserve play state, coalesce positions, and honor an explicit pause", async () =>
        {
            var timeline = FindVisuals<Slider>(window).Single(control =>
                System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "VideoTimeline");
            timeline.Value = 0.6;
            await WaitForPreview(editor);
            Check(!editor.IsPlaying && Math.Abs(editor.FramePosition - 0.6) < 0.001,
                "Clicking the timeline while paused started playback.");
            editor.TogglePlayback();
            await WaitForPlaybackFrame(editor, 0.8);
            timeline.Value = 1.4;
            timeline.Value = 0.2;
            timeline.Value = 0.4;
            Check(editor.IsPlaying && editor.PlaybackLabel == "Stop" && editor.IsSeeking,
                "Timeline seeking lost the active Play mode.");
            await WaitForPreview(editor);
            Check(editor.IsPlaying && Math.Abs(editor.FramePosition - 0.4) < 0.001,
                "Rapid timeline changes did not settle at the latest position in Play mode.");
            await WaitForPlaybackFrame(editor, 0.6);
            timeline.Value = 1.2;
            editor.PausePlayback();
            await WaitForPreview(editor);
            await Task.Delay(250);
            Check(!editor.IsPlaying && Math.Abs(editor.FramePosition - 1.2) < 0.001 && editor.CanExport,
                "Pausing a pending seek resumed playback or discarded the clicked position.");
            editor.VideoPosition = 0;
            await WaitForPreview(editor);
        });
        await TestAsync("Playback loops at the end until explicitly paused and play at the end restarts", async () =>
        {
            editor.VideoPosition = 1.4;
            await WaitForPreview(editor);
            editor.TogglePlayback();
            var timer = Stopwatch.StartNew();
            while (editor.FramePosition > 0.4 && timer.Elapsed < TimeSpan.FromSeconds(10))
                await Task.Delay(20);
            Check(editor.IsPlaying && editor.FramePosition <= 0.4, "Playback did not loop from the end.");
            editor.PausePlayback();
            await WaitForPreview(editor);
            double paused = editor.FramePosition;
            await Task.Delay(TimeSpan.FromSeconds(editor.VideoDuration + 0.2));
            Check(!editor.IsPlaying && editor.FramePosition == paused, "Paused playback restarted on its own.");
            editor.VideoPosition = editor.VideoMaximum;
            await WaitForPreview(editor);
            editor.TogglePlayback();
            timer.Restart();
            while (editor.FramePosition > 0.4 && timer.Elapsed < TimeSpan.FromSeconds(10))
                await Task.Delay(20);
            Check(editor.IsPlaying && editor.FramePosition <= 0.4, "Play at the end did not restart.");
            editor.PausePlayback();
            editor.VideoPosition = 0;
            await WaitForPreview(editor);
        });
        await TestAsync("Switching media and closing cancel playback without stale frames", async () =>
        {
            await editor.LoadAsync(source);
            await WaitForPreview(editor);
            Check(editor.IsPlaying, "Switching to a video did not start playback automatically.");
            await WaitForPlaybackFrame(editor, 0.2);
            await editor.LoadAsync(Path.Combine(TemporaryDirectory, "source.png"));
            await WaitForPreview(editor);
            await Task.Delay(250);
            Check(!editor.IsPlaying && !editor.CanPlay && !editor.IsVideo && editor.CanExport,
                "Photo retained active video playback.");
            Check(FindVisuals<System.Windows.Shapes.Path>(window).Single(control =>
                System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "PhotoFileIcon").IsVisible
                && !FindVisuals<System.Windows.Shapes.Path>(window).Single(control =>
                System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "VideoFileIcon").IsVisible,
                "Switching from video to photo did not update the filename icon.");
            Check(ReadPixels(editor.Preview!).SequenceEqual(PhotoService.Correct(
                PhotoService.Load(Path.Combine(TemporaryDirectory, "source.png"), true), EditorSettings(editor)).Pixels),
                "A playback frame overwrote the photo.");
            using var closing = new EditorViewModel();
            await closing.LoadAsync(source);
            await WaitForPreview(closing);
            Check(closing.IsPlaying, "A newly loaded video did not start playback automatically.");
            await WaitForPlaybackFrame(closing, 0.2);
            closing.Dispose();
            double position = closing.FramePosition;
            await Task.Delay(250);
            Check(!closing.IsPlaying && closing.FramePosition == position, "Disposed editor retained playback.");
        });
        await TestAsync("Rapid video navigation remains responsive while diagnostics samples", async () =>
        {
            MainWindow.DiagnosticsCommand.Execute(null, window);
            var diagnostics = Application.Current.Windows.OfType<DiagnosticsWindow>().Single();
            int ticks = 0;
            var heartbeat = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
            { Interval = TimeSpan.FromMilliseconds(20) };
            heartbeat.Tick += (_, _) => ticks++;
            heartbeat.Start();
            try
            {
                for (int i = 0; i < 5; i++)
                {
                    await editor.LoadAsync(source);
                    await WaitForPlaybackFrame(editor, 0.2);
                    editor.VideoPosition = 0.4;
                    await editor.LoadAsync(Path.Combine(TemporaryDirectory, "source.png"));
                    await WaitForPreview(editor);
                    Check(!editor.IsPlaying && !editor.IsVideo && !editor.IsSeeking && editor.CanExport,
                        "Switching away during playback and seeking retained stale video state.");
                }
                Check(ticks > 0 && diagnostics.IsSampling, "Playback cancellation blocked dispatcher work or stopped diagnostics.");
            }
            finally
            {
                heartbeat.Stop();
                diagnostics.Close();
            }
        });
    }

    private static async Task RunVideoEditorTests(EditorViewModel editor, MainWindow window)
    {
        string source = Path.Combine(TemporaryDirectory, "underwater clip.mp4");
        await RunPlaybackTests(editor, window, source);
        await TestAsync("Video editor automatically plays from frame zero with a working timeline", async () =>
        {
            editor.Reset();
            await editor.LoadAsync(source);
            Check(editor.IsPlaying && !editor.CanExport && editor.FramePosition == 0,
                "Loaded video did not automatically play from frame zero.");
            await WaitForPlaybackFrame(editor, 0.2);
            editor.PausePlayback();
            await WaitForPreview(editor);
            Check(editor.IsVideo && editor.CanScrub && editor.CanExport,
                "Pausing the loaded video did not restore timeline and export controls.");
            editor.VideoPosition = 0;
            await WaitForPreview(editor);
            await Task.Delay(30);
            window.UpdateLayout();
            var videoIcon = FindVisuals<System.Windows.Shapes.Path>(window).Single(control =>
                System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "VideoFileIcon");
            var fileName = FindVisuals<TextBlock>(window).Single(control =>
                System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "LoadedFileName");
            Check(videoIcon.IsVisible
                && !FindVisuals<System.Windows.Shapes.Path>(window).Single(control =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "PhotoFileIcon").IsVisible
                && videoIcon.TranslatePoint(new Point(), window).X >= fileName.TranslatePoint(new Point(fileName.ActualWidth, 0), window).X,
                "Loaded video does not show its icon to the right of the filename.");
            var info = await VideoService.ProbeAsync(source);
            var first = await VideoService.ReadFrameAsync(info, 0, true);
            editor.ShowOriginal = true;
            Check(ReadPixels(editor.Preview!).SequenceEqual(first.Pixels), "Initial video preview is not frame zero.");
            CheckHistogramMatchesPreview(editor);
            editor.ShowOriginal = false;
            Check(ReadPixels(editor.Preview!).SequenceEqual(PhotoService.Correct(first, AutoRgbSettings(first)).Pixels),
                "First video frame was not color corrected.");
        });
        await TestAsync("Horizontal dragging seeks both comparison views to the same frame", async () =>
        {
            editor.ScrubFromDrag(0, 0.6);
            await WaitForPreview(editor);
            Check(Math.Abs(editor.FramePosition - 1.2) < 0.001, "Horizontal drag did not move through the video.");
            var info = await VideoService.ProbeAsync(source);
            var frame = await VideoService.ReadFrameAsync(info, 1.2, true);
            editor.ShowOriginal = true;
            Check(ReadPixels(editor.Preview!).SequenceEqual(frame.Pixels), "Original comparison shows a different timestamp.");
            CheckHistogramMatchesPreview(editor);
            editor.ShowOriginal = false;
            Check(ReadPixels(editor.Preview!).SequenceEqual(PhotoService.Correct(frame, EditorSettings(editor)).Pixels),
                "Corrected comparison shows a different timestamp.");
            CheckHistogramMatchesPreview(editor);
            editor.ScrubFromDrag(1.2, -2);
            await WaitForPreview(editor);
            Check(editor.FramePosition == 0, "Backward dragging did not clamp to the beginning.");
        });
        await TestAsync("Timeline and rapid scrubs settle on the latest frame and settings", async () =>
        {
            var timeline = FindVisuals<Slider>(window).Single(control =>
                System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "VideoTimeline");
            timeline.Value = 1.6;
            await WaitForPreview(editor);
            Check(Math.Abs(editor.FramePosition - 1.6) < 0.001, "Timeline did not seek the video.");
            for (int i = 0; i < 9; i++)
            {
                editor.VideoPosition = i * 0.2;
                await Task.Delay(15);
            }
            editor.Warmth = 50;
            await WaitForPreview(editor);
            Check(Math.Abs(editor.FramePosition - 1.6) < 0.001, "A stale scrub replaced the requested frame.");
            var info = await VideoService.ProbeAsync(source);
            var expected = PhotoService.Correct(await VideoService.ReadFrameAsync(info, 1.6, true), EditorSettings(editor));
            Check(ReadPixels(editor.Preview!).SequenceEqual(expected.Pixels), "Scrubbing applied stale color settings.");
            CheckHistogramMatchesPreview(editor);
            editor.Reset();
            await WaitForPreview(editor);
        });
        await TestAsync("Switching to a photo cancels pending video frames", async () =>
        {
            editor.VideoPosition = 0.4;
            await Task.Delay(60);
            await editor.LoadAsync(Path.Combine(TemporaryDirectory, "source.png"));
            await WaitForPreview(editor);
            await Task.Delay(200);
            Check(!editor.IsVideo && !editor.CanScrub && editor.CanExport, "Photo retained video-only actions.");
            var expected = PhotoService.Correct(PhotoService.Load(Path.Combine(TemporaryDirectory, "source.png"), true), EditorSettings(editor));
            Check(ReadPixels(editor.Preview!).SequenceEqual(expected.Pixels), "A stale video frame overwrote the new photo.");
            CheckHistogramMatchesPreview(editor);
        });
        await TestAsync("Editor exports the entire corrected video while comparing the original", async () =>
        {
            await editor.LoadAsync(source);
            editor.PausePlayback();
            await WaitForPreview(editor);
            editor.ShowOriginal = true;
            string output = Path.Combine(TemporaryDirectory, "editor-video.mp4");
            await editor.ExportAsync(output);
            var info = await VideoService.ProbeAsync(output);
            Check(Math.Abs(info.DurationSeconds - 2) < 0.25 && editor.CanExport && !editor.IsExporting,
                "Editor export did not include the full clip or failed to restore its controls.");
            Check(editor.Status.StartsWith("Saved "), "Video export did not report success.");
            editor.ShowOriginal = false;
            editor.VideoPosition = 1;
            await WaitForPreview(editor);
            CheckHistogramMatchesPreview(editor);
        });
        await TestAsync("Canceling a video export restores editor controls without saving partial media", async () =>
        {
            string output = Path.Combine(TemporaryDirectory, "editor-canceled.mp4");
            Task export = editor.ExportAsync(output);
            Check(editor.IsExporting && !editor.CanOpen && !editor.CanScrub, "Export did not lock conflicting media actions.");
            editor.CancelExport();
            await export;
            Check(!editor.IsExporting && editor.CanOpen && editor.CanScrub && editor.CanExport
                && !File.Exists(output), "Canceling did not restore the editor or left a partial video.");
            Check(editor.Status.StartsWith("Video export canceled."), "Canceled export was reported as success or an error.");
        });
    }

    private static async Task<string> RunVideoToolAsync(string name, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(VideoService.FindTool(name))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start video test tool.");
        var errors = process.StandardError.ReadToEndAsync();
        string output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Check(process.ExitCode == 0, await errors);
        return output;
    }

    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    private static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static byte[] ReadPixels(BitmapSource bitmap)
    {
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return pixels;
    }

    private static void CheckHistogramMatchesPreview(EditorViewModel editor)
    {
        var expected = RgbHistogram.Calculate(ReadPixels(editor.Preview!));
        Check(editor.Histogram is { } actual && actual.Red.SequenceEqual(expected.Red)
            && actual.Green.SequenceEqual(expected.Green) && actual.Blue.SequenceEqual(expected.Blue),
            "Histogram does not match the currently displayed preview.");
    }

    private static string CreateFixture(string name, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 170; pixels[i + 1] = 140; pixels[i + 2] = 65; pixels[i + 3] = 255;
        }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4)));
        string path = Path.Combine(TemporaryDirectory, name);
        using var stream = File.Create(path);
        encoder.Save(stream);
        return path;
    }

    private static void Test(string name, Action test)
    {
        try { test(); passed++; Console.WriteLine($"PASS {name}"); }
        catch (Exception ex) { failures++; Console.WriteLine($"FAIL {name}: {ex.Message}"); }
    }

    private static async Task TestAsync(string name, Func<Task> test)
    {
        try { await test(); passed++; Console.WriteLine($"PASS {name}"); }
        catch (Exception ex) { failures++; Console.WriteLine($"FAIL {name}: {ex.Message}"); }
    }

    // Closing the editor stops playback without waiting for FFmpeg to exit; wait until a fixture can be deleted.
    private static async Task WaitForReleaseAsync(string path)
    {
        var released = Stopwatch.StartNew();
        while (released.Elapsed < TimeSpan.FromSeconds(10))
        {
            try
            {
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                return;
            }
            catch (IOException)
            {
                await Task.Delay(20);
            }
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
