using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DiveClear.App;

public partial class RecordingWindow : Window
{
    internal sealed record Input(string Label, string? Device);
    private readonly CancellationTokenSource closed = new();
    private readonly Action<string?, RecordingPreset> start;
    private readonly Action<bool> finish;
    private Window? origin;
    private MainWindow? editor;
    private NativeRect? workArea;
    private bool pinned, positioning;
    private HwndSource? hotKeySource;
    private const int StopHotKeyId = 1;
    internal bool HasGlobalShortcut => hotKeySource is not null;
    internal Window? WorkspaceOwner => Owner ?? (origin?.IsVisible == true ? origin : editor);

    internal RecordingWindow(string? microphone, RecordingPreset preset, Action<string?, RecordingPreset> start, Action<bool> finish)
    {
        this.start = start;
        this.finish = finish;
        InitializeComponent();
        InputDevice.Items.Add(new Input("No microphone (silent video)", null));
        InputDevice.Items.Add(new Input("Windows default microphone", ""));
        InputDevice.SelectedIndex = microphone switch { null => 0, "" => 1, _ => AddDevice(microphone) };
        Quality.ItemsSource = new[] { RecordingPreset.Smooth, RecordingPreset.Balanced, RecordingPreset.Native };
        Quality.SelectedItem = preset;
        Loaded += LoadDevices;
        Closed += (_, _) => { closed.Cancel(); closed.Dispose(); };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        origin = Owner;
        editor = SessionRecording.EditorOf(origin);
        if (origin is null) return;
        workArea = MonitorInfo.ForWindow(new WindowInteropHelper(origin).Handle).Work;
        PlaceInCorner();
    }

    private void PlaceInCorner()
    {
        if (positioning || workArea is not { } area) return;
        positioning = true;
        try
        {
            // Work-area and HWND positions use the same screen coordinate system on secondary monitors.
            SetWindowPos(new WindowInteropHelper(this).Handle, 0, area.Left, area.Top, 0, 0,
                0x0001 | 0x0004 | 0x0010); // NOSIZE | NOZORDER | NOACTIVATE
        }
        finally { positioning = false; }
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint window, int id);

    private void SetStopHotKey(bool enabled)
    {
        if (enabled && PresentationSource.FromVisual(this) is HwndSource source
            && RegisterHotKey(source.Handle, StopHotKeyId, 0x4006, 0x78)) // MOD_NOREPEAT | CONTROL | SHIFT, VK_F9
        {
            hotKeySource = source;
            source.AddHook(StopHotKey);
        }
        else if (!enabled && hotKeySource is { } registered)
        {
            UnregisterHotKey(registered.Handle, StopHotKeyId);
            registered.RemoveHook(StopHotKey);
            hotKeySource = null;
        }
    }

    private nint StopHotKey(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && wParam == StopHotKeyId) // WM_HOTKEY
        {
            handled = true;
            finish(false);
        }
        return 0;
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        if (pinned) PlaceInCorner();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (pinned) e.Cancel = true;
    }

    internal void CloseAfterCapture()
    {
        SetStopHotKey(false);
        pinned = false;
        Close();
    }

    private int AddDevice(string name)
    {
        foreach (Input item in InputDevice.Items)
            if (item.Device == name) return InputDevice.Items.IndexOf(item);
        const string prefix = "OpenAL Soft on ";
        return InputDevice.Items.Add(new Input(name.StartsWith(prefix, StringComparison.Ordinal) ? name[prefix.Length..] : name, name));
    }

    private async void LoadDevices(object sender, RoutedEventArgs e)
    {
        Loaded -= LoadDevices;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        DeviceNotice.Text = "Looking for microphones...";
        try
        {
            var devices = await VideoService.ListRecordingMicrophonesAsync(timeout.Token);
            if (closed.IsCancellationRequested) return;
            foreach (string name in devices) AddDevice(name);
            DeviceNotice.Text = devices.Count == 0 ? "No microphones found." : "";
        }
        catch (Exception) when (closed.IsCancellationRequested) { }
        catch (Exception)
        {
            DeviceNotice.Text = "Could not list microphones. You can still try the default microphone or record silent video.";
        }
    }

    internal void SetRecording(SessionRecording? session, string message)
    {
        if (pinned != (session is not null))
        {
            pinned = session is not null;
            // An owned window disappears if its owner is minimized or closed during a recording.
            Owner = pinned ? null : WorkspaceOwner;
            WindowStyle = pinned ? WindowStyle.None : WindowStyle.ToolWindow;
            Topmost = pinned;
            PlaceInCorner();
            SetStopHotKey(pinned);
            if (pinned)
            {
                StopRecording.ToolTip = HasGlobalShortcut ? "Stop recording and choose where to save the MP4."
                    : "Windows could not reserve Ctrl+Shift+F9. Click to stop and save.";
            }
        }
        SetupPanel.Visibility = session is null ? Visibility.Visible : Visibility.Collapsed;
        StopRecording.Visibility = session is null ? Visibility.Collapsed : Visibility.Visible;
        if (session is null)
            RecordingStatus.Text = message;
        else
        {
            string state = !session.IsCapturing ? "Opening mic..." : session.Microphone is null ? "REC" : "REC + MIC";
            StopRecording.Content = $"{state}   {(HasGlobalShortcut ? "Ctrl+Shift+F9: stop" : "Click to stop")}";
        }
    }

    internal void StartSelected() => start(((Input)InputDevice.SelectedItem).Device, (RecordingPreset)Quality.SelectedItem);
    private void Start_Click(object sender, RoutedEventArgs e) => StartSelected();
    internal void ShowStopping()
    {
        SetStopHotKey(false);
        StopRecording.Content = "Stopping...";
        StopRecording.IsEnabled = false;
    }
    private void Stop_Click(object sender, RoutedEventArgs e) => finish(false);
    private void Discard_Click(object sender, RoutedEventArgs e) => finish(true);
}
