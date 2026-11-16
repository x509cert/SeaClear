using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace DiveClear.App;

public static partial class VideoService
{
    // Frames above 64 MiB (larger than about 5.3K) keep one buffer per stage, like the former serial loop, to bound memory.
    private const int DoubleBufferedFrameBytes = 64 * 1024 * 1024;

    /// <summary>
    /// Overlaps reading, correction, and writing while preserving frame order. Only the writer stage calls
    /// <paramref name="write"/>, so progress callbacks stay sequential. The first failure stops the other
    /// stages and is rethrown after all of them finish.
    /// </summary>
    internal static async Task RunFramePipelineAsync<TState>(int frameBytes,
        Func<byte[], CancellationToken, Task<bool>> read,
        Func<byte[], byte[], CancellationToken, TState> correct,
        Func<byte[], TState, CancellationToken, Task> write,
        CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameBytes);
        token.ThrowIfCancellationRequested();
        int depth = frameBytes <= DoubleBufferedFrameBytes ? 2 : 1;
        var sources = Channel.CreateBounded<byte[]>(depth);
        var targets = Channel.CreateBounded<byte[]>(depth);
        for (int i = 0; i < depth; i++)
        {
            sources.Writer.TryWrite(GC.AllocateUninitializedArray<byte>(frameBytes));
            targets.Writer.TryWrite(GC.AllocateUninitializedArray<byte>(frameBytes));
        }
        var decoded = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(depth) { SingleReader = true, SingleWriter = true });
        var corrected = Channel.CreateBounded<(byte[] Pixels, TState State)>(
            new BoundedChannelOptions(depth) { SingleReader = true, SingleWriter = true });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        ExceptionDispatchInfo? failure = null;

        void Fail(Exception ex)
        {
            // Record the cause before canceling, so the cancellations it triggers are not reported instead.
            Interlocked.CompareExchange(ref failure, ExceptionDispatchInfo.Capture(ex), null);
            stop.Cancel();
        }

        async Task ReadAsync()
        {
            Exception? error = null;
            try
            {
                while (true)
                {
                    byte[] buffer = await sources.Reader.ReadAsync(stop.Token).ConfigureAwait(false);
                    if (!await read(buffer, stop.Token).ConfigureAwait(false))
                        break;
                    await decoded.Writer.WriteAsync(buffer, stop.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                error = ex;
                Fail(ex);
            }
            finally { decoded.Writer.TryComplete(error); }
        }

        async Task CorrectAsync()
        {
            Exception? error = null;
            try
            {
                await foreach (byte[] source in decoded.Reader.ReadAllAsync(stop.Token).ConfigureAwait(false))
                {
                    byte[] target = await targets.Reader.ReadAsync(stop.Token).ConfigureAwait(false);
                    var state = correct(source, target, stop.Token);
                    sources.Writer.TryWrite(source);
                    await corrected.Writer.WriteAsync((target, state), stop.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                error = ex;
                Fail(ex);
            }
            finally { corrected.Writer.TryComplete(error); }
        }

        async Task WriteAsync()
        {
            try
            {
                await foreach (var (pixels, state) in corrected.Reader.ReadAllAsync(stop.Token).ConfigureAwait(false))
                {
                    await write(pixels, state, stop.Token).ConfigureAwait(false);
                    targets.Writer.TryWrite(pixels);
                }
            }
            catch (Exception ex) { Fail(ex); }
        }

        await Task.WhenAll(Task.Run(ReadAsync, CancellationToken.None), Task.Run(CorrectAsync, CancellationToken.None),
            Task.Run(WriteAsync, CancellationToken.None)).ConfigureAwait(false);
        if (failure is null)
            return;
        if (failure.SourceException is OperationCanceledException)
            token.ThrowIfCancellationRequested();
        failure.Throw();
    }

    /// <summary>Returns true when any complete BGRA pixel has alpha below 255.</summary>
    internal static bool HasTransparency(ReadOnlySpan<byte> pixels)
    {
        // Little-endian BGRA pixels with alpha 255 are exactly the values at or above 0xFF000000.
        if (BitConverter.IsLittleEndian)
            return MemoryMarshal.Cast<byte, uint>(pixels).ContainsAnyInRange(0u, 0xFEFF_FFFFu);
        for (int alpha = 3; alpha < pixels.Length; alpha += 4)
            if (pixels[alpha] != 255)
                return true;
        return false;
    }
}
