using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace DiveClear.App;

public partial class BlurryPhotosWindow : Window
{
    private const int HoverPreviewEdge = 1920;
    private readonly EditorViewModel editor;
    private readonly IReadOnlyList<BlurryPhotoCandidate> allCandidates;
    private IReadOnlyList<BlurryPhotoCandidate> visibleCandidates = [];
    private readonly Dictionary<string, BitmapSource> fullResolutionCache = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? hoverDecodeCancellation;
    private BlurryPhotoCandidate? hoveredCandidate;
    private bool deleting;
    private bool initializing = true;

    internal IReadOnlyList<BlurryPhotoCandidate> Candidates => visibleCandidates;
    internal bool IsFullscreenHoverVisible => HoverPreviewOverlay.Visibility == Visibility.Visible;
    internal string? HoveredPhotoPath => IsFullscreenHoverVisible ? hoveredCandidate?.Path : null;
    internal Task DeleteTask { get; private set; } = Task.CompletedTask;

    public BlurryPhotosWindow(EditorViewModel editor, IReadOnlyList<BlurryPhotoCandidate> candidates,
        double initialThreshold = DiveClear.Core.PhotoBlurDetector.DefaultBlurThreshold)
    {
        this.editor = editor;
        allCandidates = candidates;
        InitializeComponent();

        foreach (var candidate in allCandidates)
        {
            candidate.IsMarkedForDeletion = false;
            candidate.PropertyChanged += Candidate_PropertyChanged;
        }

        SensitivitySlider.Value = Math.Clamp(initialThreshold, SensitivitySlider.Minimum, SensitivitySlider.Maximum);
        initializing = false;
        ApplySensitivityFilter();
    }

    private void Candidate_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BlurryPhotoCandidate.IsMarkedForDeletion))
            UpdateCounts();
    }

    private void SensitivitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!initializing)
            ApplySensitivityFilter();
    }

    private void ApplySensitivityFilter()
    {
        double threshold = SensitivitySlider.Value;
        string level = threshold <= 3.0 ? "Relaxed" : threshold >= 5.5 ? "Strict" : "Normal";
        SensitivityValueText.Text = $"{level} ({threshold:0.0#})";

        visibleCandidates = allCandidates.Where(item => item.SharpnessScore < threshold).ToArray();
        PhotoList.ItemsSource = visibleCandidates;
        EmptyThresholdText.Visibility = visibleCandidates.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        Title = $"SeaClear | {visibleCandidates.Count} blurry photo{(visibleCandidates.Count == 1 ? "" : "s")}";
        TitleText.Text = visibleCandidates.Count == 1
            ? "1 blurry photo found"
            : $"{visibleCandidates.Count} blurry photos found";

        if (hoveredCandidate is not null && !visibleCandidates.Contains(hoveredCandidate))
            HideFullscreenHover();

        UpdateCounts();
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in visibleCandidates)
            item.IsMarkedForDeletion = true;
    }

    private void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in visibleCandidates)
            item.IsMarkedForDeletion = false;
    }

    private void UpdateCounts()
    {
        int marked = visibleCandidates.Count(item => item.IsMarkedForDeletion);
        DeleteMarkedButton.Content = marked > 0 ? $"Delete marked ({marked})" : "Delete marked";
        DeleteMarkedButton.IsEnabled = !deleting && marked > 0;
        CloseButton.IsEnabled = !deleting;
        SelectAllButton.IsEnabled = !deleting && visibleCandidates.Count > 0 && marked < visibleCandidates.Count;
        ClearAllButton.IsEnabled = !deleting && marked > 0;
        SummaryText.Text = visibleCandidates.Count == 0
            ? "No photos match the current sensitivity."
            : marked == 0
                ? "No photos marked for deletion."
                : $"{marked} of {visibleCandidates.Count} marked for deletion (moves to Recycle Bin).";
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

        BitmapSource initial = fullResolutionCache.TryGetValue(candidate.Path, out var cached)
            ? cached
            : candidate.Thumbnail;
        HoverPreviewImage.Source = initial;
        HoverPreviewCaption.Text = $"{candidate.FileName}  ·  {candidate.SharpnessLabel}";
        HoverPreviewOverlay.Visibility = Visibility.Visible;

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
                var frame = PhotoService.Load(candidate.Path, preview: true, maximumEdge: HoverPreviewEdge);
                token.ThrowIfCancellationRequested();
                return frame.ToBitmap(0);
            }, token);

            if (token.IsCancellationRequested || hoveredCandidate != candidate || HoverPreviewOverlay.Visibility != Visibility.Visible)
                return;

            fullResolutionCache[candidate.Path] = bitmap;
            HoverPreviewImage.Source = bitmap;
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
        HoverPreviewOverlay.Visibility = Visibility.Collapsed;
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
        string[] markedPaths = visibleCandidates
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
        foreach (var candidate in allCandidates)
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
}
