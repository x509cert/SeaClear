using System.Runtime.InteropServices;

namespace DiveClear.App;

internal enum HardwareAccelerationMode
{
    GpuFullFp64,
    GpuVideoOnly,
    CpuOnly
}

internal readonly record struct HardwareProbeResult(
    string? GpuName,
    ulong DedicatedVideoMemoryBytes,
    bool SupportsFp64Compute,
    int LogicalCores);

internal sealed record HardwareSummary(
    HardwareAccelerationMode Mode,
    string Title,
    string Details,
    HardwareProbeResult Probe);

internal static class HardwareCapabilities
{
    private const uint DxgiAdapterFlagSoftware = 2;
    private const uint MicrosoftVendorId = 0x1414;
    private const uint BasicRenderDeviceId = 0x008c;
    private static readonly Guid IidDxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid IidDxgiAdapter1 = new("29038f61-3839-4626-91fd-086879011a05");
    private static readonly Lazy<Task<HardwareSummary>> Cached = new(() => Task.Run(Detect));

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DxgiAdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public uint AdapterLuidLow;
        public int AdapterLuidHigh;
        public uint Flags;
    }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(nint adapter, uint type, nint software, uint flags,
        uint[] levels, uint count, uint sdkVersion, out nint device, out uint level, out nint context);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetAdapter(nint self, out nint adapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDesc1(nint self, out DxgiAdapterDesc1 desc);

    private static T Method<T>(nint value, int slot) where T : Delegate
        => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(value), slot * nint.Size));

    internal static Task<HardwareSummary> DetectAsync() => Cached.Value;

    internal static HardwareSummary Detect() => Describe(Probe());

    internal static HardwareProbeResult Probe()
    {
        int logicalCores = Math.Max(1, Environment.ProcessorCount);
        nint device = 0, context = 0, dxgiDevice = 0, adapter = 0, adapter1 = 0;
        try
        {
            int hr = D3D11CreateDevice(0, 1, 0, 0, [0xb100, 0xb000], 2, 7, out device, out _, out context);
            if (hr < 0 || device == 0)
                return new HardwareProbeResult(null, 0, false, logicalCores);

            if (Marshal.QueryInterface(device, in IidDxgiDevice, out dxgiDevice) < 0 || dxgiDevice == 0)
                return new HardwareProbeResult(null, 0, false, logicalCores);

            if (Method<GetAdapter>(dxgiDevice, 7)(dxgiDevice, out adapter) < 0 || adapter == 0)
                return new HardwareProbeResult(null, 0, false, logicalCores);

            if (Marshal.QueryInterface(adapter, in IidDxgiAdapter1, out adapter1) < 0 || adapter1 == 0)
                return new HardwareProbeResult(null, 0, false, logicalCores);

            if (Method<GetDesc1>(adapter1, 10)(adapter1, out var desc) < 0)
                return new HardwareProbeResult(null, 0, false, logicalCores);

            bool isSoftware = (desc.Flags & DxgiAdapterFlagSoftware) != 0
                || (desc.VendorId == MicrosoftVendorId && desc.DeviceId == BasicRenderDeviceId);
            string name = (desc.Description ?? "").Trim();
            if (isSoftware || name.Length == 0)
                return new HardwareProbeResult(null, 0, false, logicalCores);

            bool supportsFp64;
            try
            {
                supportsFp64 = DirectXColorProcessor.TryCheckDoublePrecision(device, out _);
            }
            catch (COMException)
            {
                supportsFp64 = false;
            }

            return new HardwareProbeResult(name, desc.DedicatedVideoMemory, supportsFp64, logicalCores);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or COMException or InvalidOperationException)
        {
            return new HardwareProbeResult(null, 0, false, logicalCores);
        }
        finally
        {
            if (adapter1 != 0) Marshal.Release(adapter1);
            if (adapter != 0) Marshal.Release(adapter);
            if (dxgiDevice != 0) Marshal.Release(dxgiDevice);
            if (context != 0) Marshal.Release(context);
            if (device != 0) Marshal.Release(device);
        }
    }

    internal static HardwareSummary Describe(HardwareProbeResult probe)
    {
        int cores = Math.Max(1, probe.LogicalCores);
        string coreLabel = cores == 1 ? "1 core" : $"{cores} cores";
        string logicalCoreLabel = cores == 1 ? "1 logical core" : $"{cores} logical cores";

        if (string.IsNullOrWhiteSpace(probe.GpuName))
        {
            return new HardwareSummary(
                HardwareAccelerationMode.CpuOnly,
                $"CPU only ({logicalCoreLabel})",
                string.Join(Environment.NewLine,
                    $"• Video export correction: SW (CPU, {coreLabel}) — no compatible hardware GPU detected.",
                    $"• Video decode & encode: SW (CPU, {coreLabel}) via FFmpeg software decoders and encoders.",
                    $"• Photos, previews & scopes: SW (CPU, {coreLabel}) for live previews, photo exports, Auto RGB, and scopes."),
                probe);
        }

        string gpuDisplay = FormatGpuDisplay(probe.GpuName.Trim(), probe.DedicatedVideoMemoryBytes);
        if (probe.SupportsFp64Compute)
        {
            return new HardwareSummary(
                HardwareAccelerationMode.GpuFullFp64,
                $"GPU: {gpuDisplay}",
                string.Join(Environment.NewLine,
                    "• Video export correction: HW (GPU DirectX 11 FP64, ≥ 1 MP frames, CPU-verified); SW (CPU) for neutral, 1D-LUT, or smaller frames.",
                    "• Video decode: HW (GPU D3D11VA) for H.264/HEVC exports and playback above 1080p60; SW (CPU) for 1080p60 and below.",
                    "• Video encode: HW (GPU NVENC, Quick Sync, AMF, or Media Foundation) for H.264/HEVC; SW (CPU) fallback if unavailable.",
                    $"• Photos, previews & scopes: SW (CPU, {coreLabel}) for live previews, photo exports, Auto RGB, scopes, and automatic fallback."),
                probe);
        }

        return new HardwareSummary(
            HardwareAccelerationMode.GpuVideoOnly,
            $"GPU: {gpuDisplay}",
            string.Join(Environment.NewLine,
                $"• Video export correction: SW (CPU, {coreLabel}) — GPU lacks strict FP64 shader support.",
                "• Video decode: HW (GPU D3D11VA) for H.264/HEVC exports and playback above 1080p60; SW (CPU) for 1080p60 and below.",
                "• Video encode: HW (GPU NVENC, Quick Sync, AMF, or Media Foundation) for H.264/HEVC; SW (CPU) fallback if unavailable.",
                $"• Photos, previews & scopes: SW (CPU, {coreLabel}) for live previews, photo exports, Auto RGB, and scopes."),
            probe);
    }

    private static string FormatGpuDisplay(string name, ulong dedicatedBytes)
    {
        const ulong oneGiB = 1024UL * 1024 * 1024;
        const ulong halfGiB = 512UL * 1024 * 1024;
        if (dedicatedBytes >= oneGiB)
            return $"{name} ({dedicatedBytes / (double)oneGiB:0.#} GB VRAM)";
        if (dedicatedBytes >= halfGiB)
            return $"{name} ({dedicatedBytes / 1048576.0:0} MB VRAM)";
        return name;
    }
}
