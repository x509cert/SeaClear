using System.Diagnostics;
using System.Runtime.InteropServices;
using DiveClear.Core;

namespace DiveClear.App;

internal interface IExportGpuProcessor : IDisposable
{
    void ProcessInto(byte[] source, byte[] destination, CancellationToken token);
}

internal sealed class ExportFrameProcessor : IDisposable
{
    private readonly int width, height;
    private readonly CorrectionSettings settings;
    private IExportGpuProcessor? gpu;
    private bool verified, disposed;
    internal string Backend { get; private set; } = "SW (CPU)";
    internal string? VerificationIssue { get; private set; }

    internal ExportFrameProcessor(int width, int height, CorrectionSettings settings, bool useDirectX,
        Func<int, int, CorrectionSettings, IExportGpuProcessor>? factory = null)
    {
        this.width = width;
        this.height = height;
        this.settings = settings;
        settings.Validate();
        if (width <= 0 || height <= 0 || (long)width * height * 4 > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (useDirectX && (factory is not null || !ColorProcessor.IsNeutral(settings) && (long)width * height >= 1_000_000))
        {
            try { gpu = factory is null ? new DirectXColorProcessor(width, height, settings) : factory(width, height, settings); }
            catch (Exception ex) when (IsGpuFailure(ex))
            {
                Backend = "SW (CPU; DirectX unavailable)";
                Trace.TraceWarning($"DirectX export unavailable; using CPU: {ex.Message}");
            }
        }
    }

    public void ProcessInto(byte[] source, byte[] destination, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ColorProcessor.Validate(source, width, height, settings, token);
        ArgumentNullException.ThrowIfNull(destination);
        if (destination.Length != source.Length || ReferenceEquals(source, destination))
            throw new ArgumentException("Use a separate destination buffer with the same length as the source.", nameof(destination));
        if (gpu is not null)
        {
            try
            {
                gpu.ProcessInto(source, destination, token);
                token.ThrowIfCancellationRequested();
                if (!verified)
                {
                    var reference = ColorProcessor.Process(source, width, height, settings, token);
                    if (!reference.AsSpan().SequenceEqual(destination))
                    {
                        VerificationIssue = "DirectX verification failed: GPU pixels differed from the CPU. Correction fell back to the CPU.";
                        throw new InvalidOperationException("GPU output did not match the CPU byte-for-byte.");
                    }
                    verified = true;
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
        ColorProcessor.ProcessInto(source, destination, width, height, settings, token);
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
