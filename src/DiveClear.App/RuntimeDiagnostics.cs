using System.ComponentModel;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;

namespace DiveClear.App;

internal sealed class RuntimeDiagnostics : IDisposable
{
    private readonly Process process = Process.GetCurrentProcess();
    private long previousTimestamp;
    private long previousAllocated;
    private TimeSpan previousPause;

    internal string Sample()
    {
        long timestamp = Stopwatch.GetTimestamp();
        long allocated = GC.GetTotalAllocatedBytes(precise: false);
        TimeSpan pause = GC.GetTotalPauseDuration();
        var info = GC.GetGCMemoryInfo();
        var text = new StringBuilder();
        text.AppendLine($"Updated: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
        text.AppendLine($"{RuntimeInformation.FrameworkDescription} / {RuntimeInformation.ProcessArchitecture}");
        text.AppendLine();
        text.AppendLine("PROCESS MEMORY");
        try
        {
            process.Refresh();
            text.AppendLine($"Working set:          {MiB(process.WorkingSet64)}");
            text.AppendLine($"Private committed:    {MiB(process.PrivateMemorySize64)}");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            text.AppendLine($"Process counters unavailable: {ex.Message}");
        }
        text.AppendLine($"Managed heap estimate:{MiB(GC.GetTotalMemory(forceFullCollection: false)),14}");
        text.AppendLine($"Allocated since start:{MiB(allocated),14}");
        if (previousTimestamp != 0)
        {
            double seconds = Stopwatch.GetElapsedTime(previousTimestamp, timestamp).TotalSeconds;
            if (seconds > 0)
            {
                text.AppendLine($"Allocation rate:      {Math.Max(0, allocated - previousAllocated) / 1048576.0 / seconds:F2} MiB/s");
                text.AppendLine($"GC pause in interval: {Math.Clamp((pause - previousPause).TotalSeconds / seconds * 100, 0, 100):F2}%");
                text.AppendLine($"Sampling delay:       {Math.Max(0, seconds - 1):F2} s");
            }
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
        text.AppendLine($"Collections Gen 0/1/2: {GC.CollectionCount(0)} / {GC.CollectionCount(1)} / {GC.CollectionCount(2)}");
        text.AppendLine($"Total GC pause:       {pause.TotalMilliseconds:F1} ms");
        text.AppendLine($"GC mode:              {(GCSettings.IsServerGC ? "Server" : "Workstation")} / {GCSettings.LatencyMode}");
        text.AppendLine($"Thread-pool threads:  {ThreadPool.ThreadCount}");
        text.AppendLine($"Queued work items:    {ThreadPool.PendingWorkItemCount}");
        text.AppendLine();
        text.AppendLine("LAST VIDEO CLEANUP WARNING");
        text.AppendLine(VideoService.LastCleanupWarning ?? "None");
        previousTimestamp = timestamp;
        previousAllocated = allocated;
        previousPause = pause;
        return text.ToString();
    }

    internal static string DescribePressure(long load, long highThreshold)
        => highThreshold <= 0 ? "Unavailable"
            : $"{(load >= highThreshold ? "HIGH" : "Normal")} ({load / (double)highThreshold:P1} of high-load threshold)";

    private static string MiB(long bytes) => $"{bytes / 1048576.0:F2} MiB";

    public void Dispose() => process.Dispose();
}
