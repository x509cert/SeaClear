using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DiveClear.App;

[StructLayout(LayoutKind.Sequential)]
internal struct NativeRect
{
    internal int Left, Top, Right, Bottom;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MonitorInfo
{
    private int size;
    internal NativeRect Monitor, Work;
    private uint flags;

    internal static bool TryForRect(ref NativeRect bounds, out MonitorInfo info)
    {
        info = new() { size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(MonitorFromRect(ref bounds, 2), ref info);
    }

    internal static MonitorInfo ForWindow(nint window)
    {
        var info = new MonitorInfo { size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(window, 2), ref info))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return info;
    }

    internal static (int Width, int Height) PixelSize(nint window)
    {
        // Get physical pixels even when the calling thread uses DPI-virtualized coordinates.
        nint previous = SetThreadDpiAwarenessContext(-4); // PER_MONITOR_AWARE_V2
        try
        {
            var info = ForWindow(window);
            return (info.Monitor.Right - info.Monitor.Left, info.Monitor.Bottom - info.Monitor.Top);
        }
        finally { if (previous != 0) SetThreadDpiAwarenessContext(previous); }
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromRect(ref NativeRect bounds, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint context);
}
