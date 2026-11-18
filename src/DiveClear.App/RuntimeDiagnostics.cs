using System.ComponentModel;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;

namespace DiveClear.App;

internal readonly record struct RuntimeSample
{
    internal long Timestamp { get; init; }
    internal long? WorkingSetBytes { get; init; }
    internal long? PrivateBytes { get; init; }
    internal long ManagedBytes { get; init; }
    internal long? CommittedBytes { get; init; }
    internal long? LargeObjectBytes { get; init; }
    internal long? PinnedObjectBytes { get; init; }
    internal double? AllocationMiBPerSecond { get; init; }
    internal double? PauseMilliseconds { get; init; }
    internal int Gen0Collections { get; init; }
    internal int Gen1Collections { get; init; }
    internal int Gen2Collections { get; init; }
    internal GpuSnapshot? Gpu { get; init; }
}

internal sealed class DiagnosticsHistory
{
    internal const int DurationSeconds = 300;
    internal const int Capacity = DurationSeconds + 1;
    private readonly RuntimeSample[] samples = new RuntimeSample[Capacity];
    private int start;
    internal int Count { get; private set; }

    internal RuntimeSample this[int index]
        => index >= 0 && index < Count ? samples[(start + index) % Capacity] : throw new ArgumentOutOfRangeException(nameof(index));

    internal void Add(RuntimeSample sample)
    {
        if (Count > 0 && sample.Timestamp < this[Count - 1].Timestamp)
            throw new ArgumentException("Diagnostics samples must be chronological.", nameof(sample));
        while (Count > 0 && (Count == Capacity
            || Stopwatch.GetElapsedTime(this[0].Timestamp, sample.Timestamp).TotalSeconds > DurationSeconds))
        {
            start = (start + 1) % Capacity;
            Count--;
        }
        samples[(start + Count) % Capacity] = sample;
        Count++;
    }
}

internal sealed class RuntimeDiagnostics : IDisposable
{
    private readonly Process process = Process.GetCurrentProcess();
    private long previousTimestamp;
    private long previousAllocated;
    private TimeSpan previousPause;
    private int previousGen0, previousGen1, previousGen2;
    internal RuntimeSample Latest { get; private set; }

    internal string Sample()
    {
        long timestamp = Stopwatch.GetTimestamp();
        long allocated = GC.GetTotalAllocatedBytes(precise: false);
        TimeSpan pause = GC.GetTotalPauseDuration();
        var info = GC.GetGCMemoryInfo();
        long managed = GC.GetTotalMemory(forceFullCollection: false);
        int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2);
        double seconds = previousTimestamp == 0 ? 0 : Stopwatch.GetElapsedTime(previousTimestamp, timestamp).TotalSeconds;
        double? allocationRate = seconds > 0 ? Math.Max(0, allocated - previousAllocated) / 1048576.0 / seconds : null;
        double? pauseMilliseconds = seconds > 0 ? Math.Max(0, (pause - previousPause).TotalMilliseconds) : null;
        long? workingSet = null, privateBytes = null;
        var text = new StringBuilder();
        text.AppendLine($"Updated: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
        text.AppendLine($"{RuntimeInformation.FrameworkDescription} / {RuntimeInformation.ProcessArchitecture}");
        text.AppendLine();
        text.AppendLine("PROCESS MEMORY");
        try
        {
            process.Refresh();
            workingSet = process.WorkingSet64;
            privateBytes = process.PrivateMemorySize64;
            text.AppendLine($"Working set:          {MiB(workingSet.Value)}");
            text.AppendLine($"Private committed:    {MiB(privateBytes.Value)}");
            text.AppendLine($"Process threads:      {process.Threads.Count}");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            text.AppendLine($"Process counters unavailable: {ex.Message}");
        }
        text.AppendLine($"Managed heap estimate:{MiB(managed),14}");
        text.AppendLine($"Allocated since start:{MiB(allocated),14}");
        if (seconds > 0)
        {
            double pausePercent = Math.Clamp((pause - previousPause).TotalSeconds / seconds * 100, 0, 100);
            text.AppendLine($"Allocation rate:      {allocationRate:F2} MiB/s");
            text.AppendLine($"GC pause in interval: {pauseMilliseconds:F2} ms ({pausePercent:F2}%)");
            text.AppendLine($"Sampling delay:       {Math.Max(0, seconds - 1):F2} s");
        }
        else
        {
            text.AppendLine("Allocation / pause rates: collecting baseline");
        }
        text.AppendLine();
        text.AppendLine("MEMORY PRESSURE (LAST COMPLETED GC)");
        if (info.Index == 0)
        {
            text.AppendLine("No collection has completed yet.");
        }
        else
        {
            text.AppendLine($"Pressure:             {DescribePressure(info.MemoryLoadBytes, info.HighMemoryLoadThresholdBytes)}");
            text.AppendLine($"System memory load:   {MiB(info.MemoryLoadBytes)}");
            text.AppendLine($"High-load threshold:  {MiB(info.HighMemoryLoadThresholdBytes)}");
            text.AppendLine($"GC memory budget:     {MiB(info.TotalAvailableMemoryBytes)}");
            text.AppendLine();
            text.AppendLine("GC HEAPS (LAST COMPLETED GC)");
            text.AppendLine($"Heap size:            {MiB(info.HeapSizeBytes)}");
            text.AppendLine($"Committed:            {MiB(info.TotalCommittedBytes)}");
            text.AppendLine($"Fragmented:           {MiB(info.FragmentedBytes)}");
            var generations = info.GenerationInfo;
            if (generations.Length > 3)
                text.AppendLine($"Large object heap:    {MiB(generations[3].SizeAfterBytes)}");
            if (generations.Length > 4)
                text.AppendLine($"Pinned object heap:   {MiB(generations[4].SizeAfterBytes)}");
            text.AppendLine($"Last GC:              #{info.Index}, generation {info.Generation}, {(info.Concurrent ? "background" : "blocking")}");
        }
        text.AppendLine();
        text.AppendLine("GARBAGE COLLECTION");
        text.AppendLine($"Collections Gen 0/1/2: {gen0} / {gen1} / {gen2}");
        text.AppendLine($"Total GC pause:       {pause.TotalMilliseconds:F1} ms");
        text.AppendLine($"GC mode:              {(GCSettings.IsServerGC ? "Server" : "Workstation")} / {GCSettings.LatencyMode}");
        text.AppendLine($"Thread-pool threads:  {ThreadPool.ThreadCount}");
        text.AppendLine($"Queued work items:    {ThreadPool.PendingWorkItemCount}");
        text.AppendLine();
        text.AppendLine("LAST VIDEO CLEANUP WARNING");
        text.AppendLine(VideoService.LastCleanupWarning ?? "None");
        var generationInfo = info.GenerationInfo;
        Latest = new RuntimeSample
        {
            Timestamp = timestamp,
            WorkingSetBytes = workingSet,
            PrivateBytes = privateBytes,
            ManagedBytes = managed,
            CommittedBytes = info.Index > 0 ? info.TotalCommittedBytes : null,
            LargeObjectBytes = info.Index > 0 && generationInfo.Length > 3 ? generationInfo[3].SizeAfterBytes : null,
            PinnedObjectBytes = info.Index > 0 && generationInfo.Length > 4 ? generationInfo[4].SizeAfterBytes : null,
            AllocationMiBPerSecond = allocationRate,
            PauseMilliseconds = pauseMilliseconds,
            Gen0Collections = previousTimestamp == 0 ? 0 : Math.Max(0, gen0 - previousGen0),
            Gen1Collections = previousTimestamp == 0 ? 0 : Math.Max(0, gen1 - previousGen1),
            Gen2Collections = previousTimestamp == 0 ? 0 : Math.Max(0, gen2 - previousGen2)
        };
        previousTimestamp = timestamp;
        previousAllocated = allocated;
        previousPause = pause;
        previousGen0 = gen0; previousGen1 = gen1; previousGen2 = gen2;
        return text.ToString();
    }

    internal static string DescribePressure(long load, long highThreshold)
        => highThreshold <= 0 ? "Unavailable"
            : $"{(load >= highThreshold ? "HIGH" : "Normal")} ({load / (double)highThreshold:P1} of high-load threshold)";

    private static string MiB(long bytes) => $"{bytes / 1048576.0:F2} MiB";

    public void Dispose() => process.Dispose();
}
