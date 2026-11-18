using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace DiveClear.App;

internal readonly record struct GpuCounterValue(string Instance, double Value);

internal sealed record GpuEngineStatistics(double BusiestPercent, int ActiveCount, IReadOnlyDictionary<string, double> ByType);

internal sealed record GpuSnapshot
{
    internal DateTime Time { get; init; }
    internal long Timestamp { get; init; }
    internal double? ProcessDedicatedBytes { get; init; }
    internal double? ProcessSharedBytes { get; init; }
    internal double? SystemDedicatedBytes { get; init; }
    internal double? SystemSharedBytes { get; init; }
    internal GpuEngineStatistics? ProcessEngines { get; init; }
    internal GpuEngineStatistics? SystemEngines { get; init; }
    internal string? Status { get; init; }

    internal string Summary => $"GPU | SeaClear: dedicated {Memory(ProcessDedicatedBytes)}, shared {Memory(ProcessSharedBytes)}, busy {Percent(ProcessEngines?.BusiestPercent)}"
        + $"\nSystem: dedicated {Memory(SystemDedicatedBytes)}, shared {Memory(SystemSharedBytes)}, busy {Percent(SystemEngines?.BusiestPercent)}";

    internal string Describe()
    {
        var text = new StringBuilder();
        text.AppendLine("GPU (ALL ADAPTERS)");
        if (Time != default)
            text.AppendLine($"GPU sampled:          {Time:yyyy-MM-dd HH:mm:ss.fff}");
        if (Status is not null)
            text.AppendLine(Status);
        text.AppendLine($"SeaClear dedicated:   {Memory(ProcessDedicatedBytes)}");
        text.AppendLine($"SeaClear shared:      {Memory(ProcessSharedBytes)}");
        text.AppendLine($"System dedicated:     {Memory(SystemDedicatedBytes)}");
        text.AppendLine($"System shared:        {Memory(SystemSharedBytes)}");
        text.AppendLine($"SeaClear GPU busy:    {Percent(ProcessEngines?.BusiestPercent)}");
        text.AppendLine($"System GPU busy:      {Percent(SystemEngines?.BusiestPercent)}");
        text.AppendLine($"SeaClear active engines (>0.1%): {ProcessEngines?.ActiveCount.ToString(CultureInfo.CurrentCulture) ?? "Unavailable"}");
        text.AppendLine($"SeaClear engines:     {Engines(ProcessEngines)}");
        text.AppendLine($"System engines:       {Engines(SystemEngines)}");
        text.AppendLine("GPU threads:          Not exposed by Windows GPU counters.");
        text.AppendLine("Busy = busiest physical engine, not a sum of engine percentages.");
        text.AppendLine($"SeaClear = PID {Environment.ProcessId}; FFmpeg GPU work appears only in system totals.");
        text.AppendLine("Windows GPU performance counters; rates need two samples. Missing counters are unavailable, not zero.");
        return text.ToString();
    }

    internal static GpuSnapshot FromCounters(int processId, GpuCounterValue[]? processDedicated, GpuCounterValue[]? processShared,
        GpuCounterValue[]? systemDedicated, GpuCounterValue[]? systemShared, GpuCounterValue[]? engines)
    {
        string prefix = $"pid_{processId}_";
        return new GpuSnapshot
        {
            Time = DateTime.Now,
            Timestamp = Stopwatch.GetTimestamp(),
            ProcessDedicatedBytes = Total(processDedicated, prefix),
            ProcessSharedBytes = Total(processShared, prefix),
            SystemDedicatedBytes = Total(systemDedicated),
            SystemSharedBytes = Total(systemShared),
            ProcessEngines = EngineUsage(engines, prefix),
            SystemEngines = EngineUsage(engines),
            Status = engines is null ? "GPU engine rates unavailable or collecting baseline." : null
        };
    }

    private static double? Total(GpuCounterValue[]? counters, string? prefix = null) =>
        counters?.Where(value => prefix is null || value.Instance.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Sum(value => value.Value);

    private static GpuEngineStatistics? EngineUsage(GpuCounterValue[]? counters, string? prefix = null)
    {
        if (counters is null)
            return null;
        var physical = counters
            .Where(value => (prefix is null || value.Instance.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                && value.Instance.IndexOf("_luid_", StringComparison.OrdinalIgnoreCase) >= 0
                && value.Instance.Contains("_engtype_", StringComparison.OrdinalIgnoreCase))
            .GroupBy(value => value.Instance[(value.Instance.IndexOf("_luid_", StringComparison.OrdinalIgnoreCase) + 1)..],
                StringComparer.OrdinalIgnoreCase)
            .Select(group => (Type: group.Key[(group.Key.IndexOf("_engtype_", StringComparison.OrdinalIgnoreCase) + 9)..],
                Percent: Math.Clamp(group.Sum(value => value.Value), 0, 100)))
            .ToArray();
        return new GpuEngineStatistics(physical.Select(engine => engine.Percent).DefaultIfEmpty().Max(),
            physical.Count(engine => engine.Percent > 0.1),
            physical.GroupBy(engine => engine.Type, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Max(engine => engine.Percent), StringComparer.OrdinalIgnoreCase));
    }

    private static string Memory(double? bytes) => bytes is double value ? $"{value / 1048576:F1} MiB" : "Unavailable";
    private static string Percent(double? value) => value is double percent ? $"{percent:F1}%" : "Unavailable";
    private static string Engines(GpuEngineStatistics? engines) => engines is null ? "Unavailable"
        : engines.ByType.Count == 0 ? "No engine instances"
        : string.Join(", ", engines.ByType.OrderBy(pair => pair.Key).Select(pair => $"{pair.Key} {pair.Value:F1}%"));
}

internal sealed class GpuDiagnostics : IDisposable
{
    private readonly CancellationTokenSource cancellation = new();
    private GpuSnapshot latest = new() { Status = "Collecting GPU counters..." };
    private int disposed;
    internal GpuSnapshot Latest => Volatile.Read(ref latest);
    internal Task Completion { get; }

    internal GpuDiagnostics() => Completion = Task.Run(() => SampleAsync(cancellation.Token));

    private async Task SampleAsync(CancellationToken token)
    {
        try
        {
            using var query = new CounterQuery();
            while (!token.IsCancellationRequested)
            {
                Volatile.Write(ref latest, query.Sample());
                await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            Volatile.Write(ref latest, new GpuSnapshot { Time = DateTime.Now, Timestamp = Stopwatch.GetTimestamp(), Status = $"GPU counters unavailable: {error.Message}" });
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        cancellation.Cancel();
        _ = Completion.ContinueWith(_ => cancellation.Dispose(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private sealed class CounterQuery : IDisposable
    {
        private readonly nint query;
        private readonly nint processDedicated, processShared, systemDedicated, systemShared, engines;

        internal CounterQuery()
        {
            Check(PdhOpenQuery(null, 0, out query));
            processDedicated = Add(@"\GPU Process Memory(*)\Dedicated Usage");
            processShared = Add(@"\GPU Process Memory(*)\Shared Usage");
            systemDedicated = Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
            systemShared = Add(@"\GPU Adapter Memory(*)\Shared Usage");
            engines = Add(@"\GPU Engine(*)\Utilization Percentage");
        }

        private nint Add(string path) => PdhAddEnglishCounter(query, path, 0, out var counter) == 0 ? counter : 0;

        internal GpuSnapshot Sample()
        {
            uint result = PdhCollectQueryData(query);
            if (result != 0)
                return new GpuSnapshot { Time = DateTime.Now, Timestamp = Stopwatch.GetTimestamp(), Status = $"GPU counters unavailable (PDH 0x{result:X8}); driver support may be missing." };
            return GpuSnapshot.FromCounters(Environment.ProcessId, Read(processDedicated), Read(processShared),
                Read(systemDedicated), Read(systemShared), Read(engines));
        }

        private static GpuCounterValue[]? Read(nint counter)
        {
            if (counter == 0)
                return null;
            const uint moreData = 0x800007D2;
            uint bytes = 0;
            uint result = PdhGetFormattedCounterArray(counter, 0x200 | 0x8000, ref bytes, out _, 0);
            if (result != moreData || bytes == 0)
                return null;
            // A newly created instance can grow the array between sizing and reading.
            for (int attempt = 0; attempt < 3; attempt++)
            {
                nint buffer = Marshal.AllocHGlobal(checked((int)bytes));
                try
                {
                    result = PdhGetFormattedCounterArray(counter, 0x200 | 0x8000, ref bytes, out uint count, buffer);
                    if (result == moreData)
                        continue;
                    if (result != 0)
                        return null;
                    var values = new List<GpuCounterValue>();
                    int size = Marshal.SizeOf<CounterItem>();
                    for (int i = 0; i < count; i++)
                    {
                        var item = Marshal.PtrToStructure<CounterItem>(buffer + i * size);
                        if (item.Value.Status is 0 or 1 && double.IsFinite(item.Value.Number) && item.Value.Number >= 0
                            && Marshal.PtrToStringUni(item.Name) is { } name)
                            values.Add(new(name, item.Value.Number));
                    }
                    return values.Count == 0 ? null : values.ToArray();
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            return null;
        }

        private static void Check(uint status)
        {
            if (status != 0)
                throw new Win32Exception(unchecked((int)status), $"PDH 0x{status:X8}");
        }

        public void Dispose() => PdhCloseQuery(query);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterValue
    {
        public uint Status;
        public double Number;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public nint Name;
        public CounterValue Value;
    }

    [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQuery(string? source, nuint userData, out nint query);
    [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounter(nint query, string path, nuint userData, out nint counter);
    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")]
    private static extern uint PdhGetFormattedCounterArray(nint counter, uint format, ref uint bytes, out uint count, nint buffer);
    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(nint query);
}
