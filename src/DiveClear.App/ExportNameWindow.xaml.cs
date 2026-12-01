using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace DiveClear.App;

public partial class ExportNameWindow : Window
{
    private readonly string requestedPath;
    private readonly FrameworkElement? saveAnchor;
    internal string Destination { get; private set; }
    internal bool ArchiveAndMoveOn => ArchiveAndNext.IsChecked == true;
    internal bool QueueForYouTube => QueueYouTubeChoice.Visibility == Visibility.Visible && QueueYouTubeChoice.IsChecked == true;
    internal VideoExportOptionsControl? VideoOptions => VideoSettings.Visibility == Visibility.Visible ? VideoSettings : null;

    internal ExportNameWindow(string requestedPath, FrameworkElement? saveAnchor = null, VideoExportFormat? videoFormat = null,
        VideoExportResolution resolution = VideoExportResolution.Original,
        VideoInfo? video = null, VideoFadeSettings? fade = null, bool youTubeSignedIn = false, string? youTubeChannel = null,
        bool queueForYouTube = false)
    {
        InitializeComponent();
        this.requestedPath = Destination = requestedPath;
        this.saveAnchor = saveAnchor;
        if (videoFormat.HasValue)
        {
            Width = 680;
            VideoSettings.Configure(videoFormat.Value, resolution, video, fade);
            VideoSettings.Visibility = Visibility.Visible;
            BackgroundNote.Visibility = Visibility.Visible;
            QueueYouTubeChoice.Visibility = Visibility.Visible;
            QueueYouTubeChoice.IsEnabled = youTubeSignedIn;
            QueueYouTubeChoice.IsChecked = queueForYouTube && youTubeSignedIn;
            QueueYouTubeChoice.ToolTip = youTubeSignedIn
                ? $"Add a local draft to the YouTube queue ({youTubeChannel ?? "connected channel"}). Review its details and approve upload there; exporting does not start an upload."
                : "Sign in through Configure > YouTube to add exported videos to the queue.";
        }
        if (saveAnchor is not null)
            WindowStartupLocation = WindowStartupLocation.Manual;
        BaseFileName.Text = ExportFileNames.BaseName(requestedPath);
        Loaded += (_, _) =>
        {
            BaseFileName.Focus();
            BaseFileName.SelectAll();
            PositionSaveAboveAnchor();
        };
        ContentRendered += (_, _) => PositionSaveAboveAnchor();
        SizeChanged += (_, _) => PositionSaveAboveAnchor();
    }

    private void PositionSaveAboveAnchor()
    {
        if (!IsLoaded || saveAnchor is not { IsVisible: true, IsLoaded: true })
            return;
        nint handle = new WindowInteropHelper(this).Handle;
        if (!GetWindowRect(handle, out var bounds))
            return;
        Point anchor = saveAnchor.PointToScreen(new Point(saveAnchor.ActualWidth / 2, 0));
        Point save = ConfirmName.PointToScreen(new Point(ConfirmName.ActualWidth / 2, ConfirmName.ActualHeight));
        var anchorBounds = new NativeRect { Left = (int)anchor.X, Top = (int)anchor.Y, Right = (int)anchor.X + 1, Bottom = (int)anchor.Y + 1 };
        var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromRect(ref anchorBounds, 2), ref monitor))
            return;
        int left = bounds.Left + (int)Math.Round(anchor.X - save.X);
        int top = bounds.Top + (int)Math.Round(anchor.Y - save.Y - 8 * VisualTreeHelper.GetDpi(saveAnchor).DpiScaleY);
        left = Math.Clamp(left, monitor.Work.Left, Math.Max(monitor.Work.Left, monitor.Work.Right - (bounds.Right - bounds.Left)));
        top = Math.Clamp(top, monitor.Work.Top, Math.Max(monitor.Work.Top, monitor.Work.Bottom - (bounds.Bottom - bounds.Top)));
        // Screen coordinates keep the two buttons aligned even on scaled or secondary displays.
        SetWindowPos(handle, 0, left, top, 0, 0, 0x0001 | 0x0004 | 0x0010);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint handle, out NativeRect bounds);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromRect(ref NativeRect bounds, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint handle, nint insertAfter, int x, int y, int width, int height, uint flags);

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (VideoOptions?.ValidateFades() == false)
            return;
        try { Destination = ExportFileNames.WithBaseName(requestedPath, BaseFileName.Text); }
        catch (ArgumentException ex)
        {
            NameError.Text = ex.Message;
            BaseFileName.Focus();
            return;
        }
        DialogResult = true;
    }
}
