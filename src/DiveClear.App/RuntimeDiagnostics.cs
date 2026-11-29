using System.ComponentModel;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;

namespace DiveClear.App;

internal readonly record struct RuntimeSample
{
    internal long Timestamp { get; init; }
    internal double? ProcessCpuPercent { get; init; }
    internal double? ProcessActiveCores { get; init; }
    internal double? SystemCpuPercent { get; init; }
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
    private bool hasPreviousProcessCpu;
    private TimeSpan previousProcessCpu;
    private TimeSpan previousProcessUserCpu;
    private TimeSpan previousProcessKernelCpu;
    private bool hasPreviousSystemCpu;
    private ulong previousSystemIdle;
    private ulong previousSystemKernel;
    private ulong previousSystemUser;
    private int previousGen0, previousGen1, previousGen2;
    internal RuntimeSample Latest { get; private set; }
    internal string CpuSummary { get; private set; } = $"CPU | SeaClear: collecting baseline | System: collecting baseline | {Environment.ProcessorCount} logical cores";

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
        int? processThreads = null;
        TimeSpan? totalProcessCpu = null, userProcessCpu = null, kernelProcessCpu = null;
        double? processCpuPercent = null, processUserCpuPercent = null, processKernelCpuPercent = null, processActiveCores = null;
        string? processError = null;
        int logicalCores = Math.Max(1, Environment.ProcessorCount);
        try
        {
            process.Refresh();
            workingSet = process.WorkingSet64;
            privateBytes = process.PrivateMemorySize64;
            processThreads = process.Threads.Count;
            totalProcessCpu = process.TotalProcessorTime;
            userProcessCpu = process.UserProcessorTime;
            kernelProcessCpu = process.PrivilegedProcessorTime;
            if (seconds > 0 && hasPreviousProcessCpu)
            {
                (processCpuPercent, processActiveCores) = ComputeProcessCpu(previousProcessCpu, totalProcessCpu.Value, seconds, logicalCores);
                (processUserCpuPercent, _) = ComputeProcessCpu(previousProcessUserCpu, userProcessCpu.Value, seconds, logicalCores);
                (processKernelCpuPercent, _) = ComputeProcessCpu(previousProcessKernelCpu, kernelProcessCpu.Value, seconds, logicalCores);
            }
            previousProcessCpu = totalProcessCpu.Value;
            previousProcessUserCpu = userProcessCpu.Value;
            previousProcessKernelCpu = kernelProcessCpu.Value;
            hasPreviousProcessCpu = true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            processError = ex.Message;
            hasPreviousProcessCpu = false;
        }

        double? systemCpuPercent = null;
        bool systemCpuAvailable = TryReadSystemTimes(out ulong systemIdle, out ulong systemKernel, out ulong systemUser);
        if (systemCpuAvailable)
        {
            if (seconds > 0 && hasPreviousSystemCpu)
                systemCpuPercent = ComputeSystemCpuPercent(previousSystemIdle, previousSystemKernel, previousSystemUser, systemIdle, systemKernel, systemUser);
            previousSystemIdle = systemIdle;
            previousSystemKernel = systemKernel;
            previousSystemUser = systemUser;
            hasPreviousSystemCpu = true;
        }
        else
        {
            hasPreviousSystemCpu = false;
        }

        var text = new StringBuilder();
        text.AppendLine($"Updated: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
        text.AppendLine($"{RuntimeInformation.FrameworkDescription} / {RuntimeInformation.ProcessArchitecture}");
        text.AppendLine();
        text.AppendLine("CPU");
        text.AppendLine($"Logical processors:   {logicalCores}");
        if (processCpuPercent is double procCpu && processActiveCores is double activeCores)
        {
            text.AppendLine($"SeaClear CPU:         {procCpu:F1}% ({activeCores:F2} / {logicalCores} cores; user {processUserCpuPercent:F1}%, kernel {processKernelCpuPercent:F1}%)");
        }
        else if (processError is not null)
        {
            text.AppendLine($"SeaClear CPU:         Unavailable ({processError})");
        }
        else
        {
            text.AppendLine("SeaClear CPU:         Collecting baseline");
        }
        if (systemCpuPercent is double sysCpu)
            text.AppendLine($"System CPU:           {sysCpu:F1}% (includes FFmpeg and other processes)");
        else if (!systemCpuAvailable)
            text.AppendLine("System CPU:           Unavailable");
        else
            text.AppendLine("System CPU:           Collecting baseline");
        if (totalProcessCpu is TimeSpan totalCpu && userProcessCpu is TimeSpan userCpu && kernelProcessCpu is TimeSpan kernelCpu)
            text.AppendLine($"Total CPU time:       {totalCpu.TotalSeconds:F2} s (user {userCpu.TotalSeconds:F2} s, kernel {kernelCpu.TotalSeconds:F2} s)");
        if (processThreads is int threads)
            text.AppendLine($"Process threads:      {threads}");
        text.AppendLine($"Thread-pool threads:  {ThreadPool.ThreadCount}");
        text.AppendLine($"Queued work items:    {ThreadPool.PendingWorkItemCount}");
        text.AppendLine();
        text.AppendLine("PROCESS MEMORY");
        if (workingSet is long ws && privateBytes is long priv)
        {
            text.AppendLine($"Working set:          {MiB(ws)}");
            text.AppendLine($"Private committed:    {MiB(priv)}");
        }
        else
        {
            text.AppendLine($"Process counters unavailable: {processError}");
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
        text.AppendLine();
        text.AppendLine("LAST VIDEO CLEANUP WARNING");
        text.AppendLine(VideoService.LastCleanupWarning ?? "None");
        var generationInfo = info.GenerationInfo;
        Latest = new RuntimeSample
        {
            Timestamp = timestamp,
            ProcessCpuPercent = processCpuPercent,
            ProcessActiveCores = processActiveCores,
            SystemCpuPercent = systemCpuPercent,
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
        CpuSummary = FormatCpuSummary(processCpuPercent, processActiveCores, systemCpuPercent, logicalCores, processThreads,
            seconds > 0, processError is not null, systemCpuAvailable);
        previousTimestamp = timestamp;
        previousAllocated = allocated;
        previousPause = pause;
        previousGen0 = gen0; previousGen1 = gen1; previousGen2 = gen2;
        return text.ToString();
    }

    internal static (double Percent, double ActiveCores) ComputeProcessCpu(
        TimeSpan previousCpu, TimeSpan currentCpu, double elapsedSeconds, int logicalProcessors)
    {
        if (elapsedSeconds <= 0 || logicalProcessors <= 0)
            return (0, 0);
        double deltaSeconds = Math.Max(0, (currentCpu - previousCpu).TotalSeconds);
        double activeCores = Math.Clamp(deltaSeconds / elapsedSeconds, 0, logicalProcessors);
        double percent = Math.Clamp(activeCores / logicalProcessors * 100.0, 0, 100);
        return (percent, activeCores);
    }

    internal static double? ComputeSystemCpuPercent(
        ulong previousIdle, ulong previousKernel, ulong previousUser,
        ulong currentIdle, ulong currentKernel, ulong currentUser)
    {
        if (currentIdle < previousIdle || currentKernel < previousKernel || currentUser < previousUser)
            return null;
        ulong deltaIdle = currentIdle - previousIdle;
        ulong deltaKernel = currentKernel - previousKernel;
        ulong deltaUser = currentUser - previousUser;
        // Win32 GetSystemTimes includes idle time inside kernel time.
        ulong total = deltaKernel + deltaUser;
        if (total == 0)
            return 0;
        ulong busy = total > deltaIdle ? total - deltaIdle : 0;
        return Math.Clamp(busy / (double)total * 100.0, 0, 100);
    }

    private static string FormatCpuSummary(double? processPercent, double? activeCores, double? systemPercent,
        int logicalCores, int? processThreads, bool hasBaseline, bool processUnavailable, bool systemAvailable)
    {
        string seaClear = processPercent is double proc && activeCores is double cores
            ? $"{proc:F1}% ({cores:F2} / {logicalCores} cores)"
            : processUnavailable ? "Unavailable" : hasBaseline ? "Unavailable" : "collecting baseline";
        string system = systemPercent is double sys
            ? $"{sys:F1}%"
            : !systemAvailable ? "Unavailable" : hasBaseline ? "Unavailable" : "collecting baseline";
        string threads = processThreads is int count ? $" | Threads: {count} (pool {ThreadPool.ThreadCount}, queued {ThreadPool.PendingWorkItemCount})" : "";
        return $"CPU | SeaClear: {seaClear} | System: {system}{threads}";
    }

    private static bool TryReadSystemTimes(out ulong idle, out ulong kernel, out ulong user)
    {
        if (!GetSystemTimes(out var idleTime, out var kernelTime, out var userTime))
        {
            idle = kernel = user = 0;
            return false;
        }
        idle = ToUInt64(idleTime);
        kernel = ToUInt64(kernelTime);
        user = ToUInt64(userTime);
        return true;
    }

    private static ulong ToUInt64(FileTime time) => ((ulong)time.High << 32) | time.Low;

    internal static string DescribePressure(long load, long highThreshold)
        => highThreshold <= 0 ? "Unavailable"
            : $"{(load >= highThreshold ? "HIGH" : "Normal")} ({load / (double)highThreshold:P1} of high-load threshold)";

    private static string MiB(long bytes) => $"{bytes / 1048576.0:F2} MiB";

    public void Dispose() => process.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);
}
