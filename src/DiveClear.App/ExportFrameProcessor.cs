using System.Diagnostics;
using System.Runtime.InteropServices;
using DiveClear.Core;

namespace DiveClear.App;

internal interface IExportGpuProcessor : IDisposable
{
    // Settings may change per frame (correction keyframes); implementations upload constants only when they change.
    void ProcessInto(byte[] source, byte[] destination, CorrectionSettings settings, CancellationToken token);
}

internal sealed class ExportFrameProcessor : IDisposable
{
    private readonly int width, height;
    private readonly CorrectionSettings settings;
    private readonly Func<int, int, CorrectionSettings, IExportGpuProcessor>? factory;
    private IExportGpuProcessor? gpu;
    private bool gpuAvailable;
    private int verifiedBranches;
    private bool disposed;
    internal string Backend { get; private set; } = "SW (CPU)";
    internal string? VerificationIssue { get; private set; }

    internal ExportFrameProcessor(int width, int height, CorrectionSettings settings, bool useDirectX,
        Func<int, int, CorrectionSettings, IExportGpuProcessor>? factory = null)
    {
        this.width = width;
        this.height = height;
        this.settings = settings;
        this.factory = factory;
        settings.Validate();
        if (width <= 0 || height <= 0 || (long)width * height * 4 > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(width));
        gpuAvailable = useDirectX && (factory is not null || (long)width * height >= 1_000_000);
        if (UsesGpu(settings))
            StartGpu(settings);
    }

    // Neutral frames are exact copies on the CPU; the GPU transform is not an identity at neutral settings.
    // Channel-table frames are three lookups per pixel there, which is faster than a round trip to the GPU.
    private bool UsesGpu(CorrectionSettings settings)
        => (gpuAvailable || gpu is not null) && !ColorProcessor.IsNeutral(settings) && !ColorProcessor.UsesChannelTables(settings);

    // Keyframed exports start the device at their first non-neutral frame; a failed start is not retried.
    private void StartGpu(CorrectionSettings initial)
    {
        if (!gpuAvailable)
            return;
        gpuAvailable = false;
        try { gpu = factory is null ? new DirectXColorProcessor(width, height, initial) : factory(width, height, initial); }
        catch (Exception ex) when (IsGpuFailure(ex))
        {
            Backend = "SW (CPU; DirectX unavailable)";
            Trace.TraceWarning($"DirectX export unavailable; using CPU: {ex.Message}");
        }
    }

    public void ProcessInto(byte[] source, byte[] destination, CancellationToken token)
        => ProcessInto(source, destination, settings, token);

    public void ProcessInto(byte[] source, byte[] destination, CorrectionSettings frameSettings, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ColorProcessor.Validate(source, width, height, frameSettings, token);
        ArgumentNullException.ThrowIfNull(destination);
        if (destination.Length != source.Length || ReferenceEquals(source, destination))
            throw new ArgumentException("Use a separate destination buffer with the same length as the source.", nameof(destination));
        if (UsesGpu(frameSettings))
        {
            StartGpu(frameSettings);
            if (gpu is not null)
            {
                try
                {
                    gpu.ProcessInto(source, destination, frameSettings, token);
                    token.ThrowIfCancellationRequested();
                    // Verify the first frame through each shader branch combination, not only the first frame.
                    int branch = 1 << ColorProcessor.ExportBranches(frameSettings);
                    if ((verifiedBranches & branch) == 0)
                    {
                        var reference = ColorProcessor.Process(source, width, height, frameSettings, token);
                        if (!reference.AsSpan().SequenceEqual(destination))
                        {
                            VerificationIssue = "DirectX verification failed: GPU pixels differed from the CPU. Correction fell back to the CPU.";
                            throw new InvalidOperationException("GPU output did not match the CPU byte-for-byte.");
                        }
                        verifiedBranches |= branch;
                    }
                    Backend = "HW (DirectX FP64; CPU-verified)";
                    return;
                }
                catch (Exception ex) when (IsGpuFailure(ex))
                {
                    Trace.TraceWarning($"DirectX export failed; recomputing on CPU: {ex.Message}");
                    gpu.Dispose();
                    gpu = null;
                    Backend = "SW (CPU; DirectX fallback)";
                }
            }
        }
        ColorProcessor.ProcessInto(source, destination, width, height, frameSettings, token);
    }

    private static bool IsGpuFailure(Exception ex) => ex is COMException or NotSupportedException or DllNotFoundException
        or EntryPointNotFoundException or OutOfMemoryException or InvalidOperationException or ArgumentException;

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        gpu?.Dispose();
        gpu = null;
    }
}
