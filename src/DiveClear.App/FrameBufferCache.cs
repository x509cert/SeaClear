namespace DiveClear.App;

/// <summary>
/// Keeps a few idle video frame buffers, so starting playback or a scrub does not allocate large arrays each time. It holds
/// the two most recently used sizes, because playback frames and paused preview frames differ in size and alternate.
/// Return a buffer only when nothing else can still read or write it.
/// </summary>
internal static class FrameBufferCache
{
    private const int MaximumSizes = 2;
    private const int MaximumPerSize = 8;
    private const long MaximumBytes = 96L * 1024 * 1024;
    private static readonly Lock gate = new();
    // Most recently used size first.
    private static readonly List<(int Length, Stack<byte[]> Buffers)> sizes = [];
    private static long bytes;

    /// <summary>Returns a buffer of exactly <paramref name="size"/> bytes with unspecified contents.</summary>
    internal static byte[] Rent(int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        lock (gate)
        {
            if (Find(size) is { Count: > 0 } buffers)
            {
                bytes -= size;
                return buffers.Pop();
            }
        }
        return GC.AllocateUninitializedArray<byte>(size);
    }

    internal static void Return(byte[] buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (buffer.Length == 0 || buffer.Length > MaximumBytes)
            return;
        lock (gate)
        {
            var buffers = Find(buffer.Length);
            if (buffers is null)
            {
                buffers = new Stack<byte[]>();
                sizes.Insert(0, (buffer.Length, buffers));
                while (sizes.Count > MaximumSizes)
                    Drop(sizes.Count - 1);
            }
            if (buffers.Count >= MaximumPerSize)
                return;
            // Make room by forgetting the size used less recently before giving up on this buffer.
            while (bytes + buffer.Length > MaximumBytes && sizes.Count > 1)
                Drop(sizes.Count - 1);
            if (bytes + buffer.Length > MaximumBytes)
                return;
            buffers.Push(buffer);
            bytes += buffer.Length;
        }
    }

    internal static int Count
    {
        get
        {
            lock (gate)
                return sizes.Sum(size => size.Buffers.Count);
        }
    }

    /// <summary>Test hook: drops every cached buffer.</summary>
    internal static void Clear()
    {
        lock (gate)
        {
            sizes.Clear();
            bytes = 0;
        }
    }

    // Finds the buffers of a size and marks that size most recently used.
    private static Stack<byte[]>? Find(int size)
    {
        for (int i = 0; i < sizes.Count; i++)
        {
            var entry = sizes[i];
            if (entry.Length != size)
                continue;
            if (i > 0)
            {
                sizes.RemoveAt(i);
                sizes.Insert(0, entry);
            }
            return entry.Buffers;
        }
        return null;
    }

    private static void Drop(int index)
    {
        bytes -= (long)sizes[index].Buffers.Count * sizes[index].Length;
        sizes.RemoveAt(index);
    }
}
