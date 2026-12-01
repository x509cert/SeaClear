using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiveClear.App;

public partial class BlurryPhotosWindow : Window
{
    private const int FullscreenPreviewEdge = 2560;
    private readonly EditorViewModel editor;
    private readonly IReadOnlyList<BlurryPhotoCandidate> candidates;
    private readonly Dictionary<string, BitmapSource> fullResolutionCache = new(StringComparer.OrdinalIgnoreCase);
    private FullscreenHoverOverlay? hoverOverlay;
    private CancellationTokenSource? hoverDecodeCancellation;
    private BlurryPhotoCandidate? hoveredCandidate;
    private bool deleting;

    internal IReadOnlyList<BlurryPhotoCandidate> Candidates => candidates;
    internal bool IsFullscreenHoverVisible => hoverOverlay?.IsVisible == true;
    internal string? HoveredPhotoPath => IsFullscreenHoverVisible ? hoveredCandidate?.Path : null;
    internal Task DeleteTask { get; private set; } = Task.CompletedTask;

    public BlurryPhotosWindow(EditorViewModel editor, IReadOnlyList<BlurryPhotoCandidate> candidates)
    {
        this.editor = editor;
        this.candidates = candidates;
        InitializeComponent();

        Title = $"SeaClear | {candidates.Count} blurry photo{(candidates.Count == 1 ? "" : "s")}";
        TitleText.Text = candidates.Count == 1
            ? "1 blurry photo found"
            : $"{candidates.Count} blurry photos found";

        foreach (var candidate in candidates)
            candidate.PropertyChanged += Candidate_PropertyChanged;

        PhotoList.ItemsSource = candidates;
        UpdateCounts();
    }

    private void Candidate_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BlurryPhotoCandidate.IsMarkedForDeletion))
            UpdateCounts();
    }

    private void UpdateCounts()
    {
        int marked = candidates.Count(item => item.IsMarkedForDeletion);
        DeleteMarkedButton.Content = marked > 0 ? $"Delete marked ({marked})" : "Delete marked";
        DeleteMarkedButton.IsEnabled = !deleting && marked > 0;
        CloseButton.IsEnabled = !deleting;
        SummaryText.Text = marked == 0
            ? "No photos marked for deletion."
            : $"{marked} of {candidates.Count} marked for deletion (moves to Recycle Bin).";
    }

    internal void ShowFullscreenHover(BlurryPhotoCandidate candidate)
    {
        if (deleting)
            return;

        hoveredCandidate = candidate;
        hoverDecodeCancellation?.Cancel();
        hoverDecodeCancellation?.Dispose();
        hoverDecodeCancellation = new CancellationTokenSource();
        var token = hoverDecodeCancellation.Token;

        EnsureHoverOverlay();
        var bounds = GetMonitorDipBounds();
        hoverOverlay!.Left = bounds.Left;
        hoverOverlay.Top = bounds.Top;
        hoverOverlay.Width = bounds.Width;
        hoverOverlay.Height = bounds.Height;

        BitmapSource initial = fullResolutionCache.TryGetValue(candidate.Path, out var cached)
            ? cached
            : candidate.Thumbnail;
        hoverOverlay.ShowPhoto(initial, $"{candidate.FileName}  ·  {candidate.SharpnessLabel}");

        if (!fullResolutionCache.ContainsKey(candidate.Path))
            _ = LoadHighResolutionHoverAsync(candidate, token);
    }

    private async Task LoadHighResolutionHoverAsync(BlurryPhotoCandidate candidate, CancellationToken token)
    {
        try
        {
            BitmapSource bitmap = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var frame = PhotoService.Load(candidate.Path, preview: true, maximumEdge: FullscreenPreviewEdge);
                token.ThrowIfCancellationRequested();
                return frame.ToBitmap(0);
            }, token);

            if (token.IsCancellationRequested || hoveredCandidate != candidate || hoverOverlay is not { IsVisible: true })
                return;

            fullResolutionCache[candidate.Path] = bitmap;
            hoverOverlay.ShowPhoto(bitmap, $"{candidate.FileName}  ·  {candidate.SharpnessLabel}");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException or ArgumentException)
        {
            // Keep the already-shown 800px thumbnail if high-res decode fails.
        }
    }

    internal void HideFullscreenHover()
    {
        hoveredCandidate = null;
        hoverDecodeCancellation?.Cancel();
        hoverOverlay?.Hide();
    }

    private void EnsureHoverOverlay()
    {
        if (hoverOverlay is not null)
            return;
        hoverOverlay = new FullscreenHoverOverlay { Owner = this };
    }

    private Rect GetMonitorDipBounds()
    {
        nint handle = new WindowInteropHelper(this).Handle;
        if (handle != 0)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(MonitorFromWindow(handle, 2), ref info))
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1;
                double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1;
                return new Rect(
                    info.Monitor.Left / scaleX,
                    info.Monitor.Top / scaleY,
                    (info.Monitor.Right - info.Monitor.Left) / scaleX,
                    (info.Monitor.Bottom - info.Monitor.Top) / scaleY);
            }
        }
        return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
    }

    private void PhotoImage_MouseEnter(object sender, MouseEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is BlurryPhotoCandidate candidate)
            ShowFullscreenHover(candidate);
    }

    private void PhotoImage_MouseLeave(object sender, MouseEventArgs e) => HideFullscreenHover();

    private void DeleteMarked_Click(object sender, RoutedEventArgs e)
    {
        if (deleting)
            return;
        DeleteTask = DeleteMarkedAsync();
    }

    private async Task DeleteMarkedAsync()
    {
        string[] markedPaths = candidates
            .Where(item => item.IsMarkedForDeletion)
            .Select(item => item.Path)
            .ToArray();
        if (markedPaths.Length == 0)
            return;

        HideFullscreenHover();
        deleting = true;
        UpdateCounts();
        SummaryText.Text = $"Moving {markedPaths.Length} photo{(markedPaths.Length == 1 ? "" : "s")} to the Recycle Bin...";
        try
        {
            await editor.RecyclePhotosAsync(markedPaths);
            Close();
        }
        finally
        {
            deleting = false;
            if (IsLoaded)
                UpdateCounts();
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        HideFullscreenHover();
        Close();
    }

    private void Window_Deactivated(object? sender, EventArgs e) => HideFullscreenHover();

    private void Window_Closed(object? sender, EventArgs e)
    {
        HideFullscreenHover();
        hoverDecodeCancellation?.Dispose();
        hoverDecodeCancellation = null;
        if (hoverOverlay is not null)
        {
            hoverOverlay.Close();
            hoverOverlay = null;
        }
        foreach (var candidate in candidates)
            candidate.PropertyChanged -= Candidate_PropertyChanged;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            HideFullscreenHover();
            Close();
            e.Handled = true;
        }
    }

    // Borderless, mouse-transparent full-screen overlay so hovering a thumbnail shows the full photo without stealing MouseLeave.
    private sealed class FullscreenHoverOverlay : Window
    {
        private const int GwlExStyle = -20;
        private const int WsExTransparent = 0x00000020;
        private const int WsExToolWindow = 0x00000080;
        private const int WsExNoActivate = 0x08000000;
        private const int WmNcHitTest = 0x0084;
        private const nint HtTransparent = -1;

        private readonly Image image;
        private readonly TextBlock caption;
        private HwndSource? hwndSource;

        internal FullscreenHoverOverlay()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Focusable = false;
            IsHitTestVisible = false;
            Background = Brushes.Black;
            WindowStartupLocation = WindowStartupLocation.Manual;

            image = new Image { Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

            caption = new TextBlock
            {
                Foreground = Brushes.White,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var captionHost = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xD9, 0x10, 0x1E, 0x27)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x55, 0x66)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(16),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Child = caption
            };

            var root = new Grid();
            root.Children.Add(image);
            root.Children.Add(captionHost);
            Content = root;

            SourceInitialized += (_, _) =>
            {
                nint hwnd = new WindowInteropHelper(this).Handle;
                int exStyle = GetWindowLong(hwnd, GwlExStyle);
                SetWindowLong(hwnd, GwlExStyle, exStyle | WsExTransparent | WsExToolWindow | WsExNoActivate);
                hwndSource = HwndSource.FromHwnd(hwnd);
                hwndSource?.AddHook(WndProc);
            };
            Closed += (_, _) =>
            {
                if (hwndSource is { IsDisposed: false })
                    hwndSource.RemoveHook(WndProc);
                hwndSource = null;
            };
        }

        internal void ShowPhoto(BitmapSource source, string label)
        {
            image.Source = source;
            caption.Text = label;
            if (!IsVisible)
                Show();
        }

        private static nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
        {
            if (msg == WmNcHitTest)
            {
                handled = true;
                return HtTransparent;
            }
            return 0;
        }

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(nint hwnd, int index);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(nint hwnd, int index, int newStyle);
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
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
}
