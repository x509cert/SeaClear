using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DiveClear.Core;

namespace DiveClear.App;

/// <summary>Shows every photo in the current burst side by side, optionally with the editor's correction.</summary>
public partial class BurstWindow : Window
{
    private const int TileEdge = 480;
    private static readonly Brush SelectedBrush = Frozen(Color.FromRgb(0x4D, 0xDC, 0xC3));
    private static readonly Brush MarkedBrush = Frozen(Color.FromRgb(0xCC, 0x56, 0x60));
    private static readonly Brush NormalBrush = Frozen(Color.FromRgb(0x2A, 0x3C, 0x48));
    private readonly EditorViewModel editor;
    private readonly Dictionary<string, PhotoFrame> sources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (Border Tile, Image Image, CheckBox DeleteBox)> tiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> markedForDeletion = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer renderDelay;
    private IReadOnlyList<MediaItem> items = [];
    private CancellationTokenSource? renderCancellation;
    private bool closed;
    private bool closing;
    private bool deleting;

    /// <summary>The latest tile render; tests await it.</summary>
    internal Task RenderTask { get; private set; } = Task.CompletedTask;
    internal Task DeleteTask { get; private set; } = Task.CompletedTask;
    internal IReadOnlyList<MediaItem> Items => items;

    public BurstWindow(EditorViewModel editor)
    {
        this.editor = editor;
        InitializeComponent();
        renderDelay = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
        renderDelay.Tick += (_, _) =>
        {
            renderDelay.Stop();
            Render();
        };
        editor.PropertyChanged += Editor_PropertyChanged;
        Closing += (_, _) => closing = true;
        Closed += (_, _) =>
        {
            closed = true;
            editor.PropertyChanged -= Editor_PropertyChanged;
            renderDelay.Stop();
            renderCancellation?.Cancel();
        };
        Rebuild();
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void Editor_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case null or "" or nameof(EditorViewModel.CurrentBurst):
                Rebuild();
                break;
            case nameof(EditorViewModel.PreviewVersion) when ShowCorrectedToggle.IsChecked == true:
                renderDelay.Stop();
                renderDelay.Start();
                break;
            case nameof(EditorViewModel.CanReview):
                UpdateSaveButton();
                break;
        }
    }

    private void Rebuild()
    {
        if (closed)
            return;
        var burst = editor.CurrentBurst;
        if (burst.Count < 2)
        {
            // The open photo left its burst (saved, deleted, or another item opened).
            if (items.Count > 0)
                SafeClose();
            return;
        }
        bool sameMembers = burst.Count == items.Count
            && burst.Select(item => item.Path).SequenceEqual(items.Select(item => item.Path), StringComparer.OrdinalIgnoreCase);
        items = burst;
        if (!sameMembers)
        {
            TilePanel.Children.Clear();
            tiles.Clear();
            foreach (var key in sources.Keys.Except(items.Select(item => item.Path), StringComparer.OrdinalIgnoreCase).ToArray())
                sources.Remove(key);
            markedForDeletion.IntersectWith(items.Select(item => item.Path));
            foreach (var item in items)
                TilePanel.Children.Add(CreateTile(item));
            Render();
        }
        Title = $"Burst - {items.Count} photos";
        TitleText.Text = $"Burst of {items.Count} photos";
        UpdateSelection();
        UpdateActionButtons();
    }

    private Border CreateTile(MediaItem item)
    {
        var image = new Image { Height = 270, Stretch = Stretch.Uniform, Source = item.Thumbnail };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var label = new TextBlock
        {
            Text = $"{item.BurstLabel}  {item.FileName}",
            Foreground = new SolidColorBrush(Color.FromRgb(0x9E, 0xB2, 0xBE)),
            FontSize = 11,
            Margin = new Thickness(2, 6, 2, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var deleteBox = new CheckBox
        {
            Content = "Mark for deletion",
            IsChecked = markedForDeletion.Contains(item.Path),
            Foreground = new SolidColorBrush(Color.FromRgb(0xE8, 0xF0, 0xF4)),
            FontSize = 12,
            Margin = new Thickness(2, 6, 2, 0),
            ToolTip = "Mark this photo to move to the Recycle Bin when clicking Delete marked",
        };
        AutomationProperties.SetAutomationId(deleteBox, "BurstMarkForDeletion");
        AutomationProperties.SetName(deleteBox, $"Mark {item.FileName} for deletion");
        deleteBox.PreviewMouseLeftButtonUp += (_, e) => e.Handled = false;
        deleteBox.MouseLeftButtonUp += (_, e) => e.Handled = true;
        deleteBox.Checked += (_, _) =>
        {
            markedForDeletion.Add(item.Path);
            UpdateSelection();
            UpdateActionButtons();
        };
        deleteBox.Unchecked += (_, _) =>
        {
            markedForDeletion.Remove(item.Path);
            UpdateSelection();
            UpdateActionButtons();
        };
        var panel = new StackPanel();
        panel.Children.Add(image);
        panel.Children.Add(label);
        panel.Children.Add(deleteBox);
        var tile = new Border
        {
            Width = 380,
            Margin = new Thickness(0, 0, 12, 12),
            Padding = new Thickness(6),
            BorderThickness = new Thickness(3),
            BorderBrush = NormalBrush,
            Background = new SolidColorBrush(Color.FromRgb(0x10, 0x1E, 0x27)),
            Cursor = Cursors.Hand,
            Child = panel,
            ToolTip = $"{item.FileName}\nClick to open this photo in the editor.",
            Tag = item,
        };
        AutomationProperties.SetName(tile, item.FileName);
        tile.MouseLeftButtonUp += async (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && IsInside(source, deleteBox))
                return;
            e.Handled = true;
            int index = editor.MediaItems.IndexOf(item);
            if (index >= 0)
                await editor.SelectMediaAsync(index);
        };
        tiles[item.Path] = (tile, image, deleteBox);
        return tile;
    }

    private static bool IsInside(DependencyObject source, DependencyObject ancestor)
    {
        for (DependencyObject? current = source; current is not null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, ancestor))
                return true;
        return false;
    }

    private void UpdateSelection()
    {
        foreach (var (path, tile) in tiles)
        {
            bool isSelected = string.Equals(path, editor.SourcePath, StringComparison.OrdinalIgnoreCase);
            bool isMarked = markedForDeletion.Contains(path);
            tile.Tile.BorderBrush = isMarked ? MarkedBrush : isSelected ? SelectedBrush : NormalBrush;
        }
    }

    private void UpdateSaveButton() => UpdateActionButtons();

    private void UpdateActionButtons()
    {
        int marked = markedForDeletion.Count;
        SaveAllButton.Content = $"Save all with this correction ({items.Count})";
        SaveAllButton.IsEnabled = !deleting && editor.CanReview && items.Count > 1;
        DeleteMarkedButton.Content = marked > 0 ? $"Delete marked ({marked})" : "Delete marked";
        DeleteMarkedButton.IsEnabled = !deleting && editor.CanOpen && marked > 0;
        SelectAllButton.IsEnabled = !deleting && items.Count > 0 && marked < items.Count;
        ClearAllButton.IsEnabled = !deleting && marked > 0;
        CloseButton.IsEnabled = !deleting;
        DeleteSummaryText.Text = marked == 0
            ? "Check any photos you want to move to the Recycle Bin."
            : $"{marked} of {items.Count} marked for deletion (moves to Recycle Bin).";
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var (path, tile) in tiles)
        {
            markedForDeletion.Add(path);
            tile.DeleteBox.IsChecked = true;
        }
        UpdateSelection();
        UpdateActionButtons();
    }

    private void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        markedForDeletion.Clear();
        foreach (var tile in tiles.Values)
            tile.DeleteBox.IsChecked = false;
        UpdateSelection();
        UpdateActionButtons();
    }

    private void DeleteMarked_Click(object sender, RoutedEventArgs e)
    {
        if (deleting || markedForDeletion.Count == 0)
            return;
        DeleteTask = DeleteMarkedAsync();
    }

    private async Task DeleteMarkedAsync()
    {
        string[] paths = items
            .Where(item => markedForDeletion.Contains(item.Path))
            .Select(item => item.Path)
            .ToArray();
        if (paths.Length == 0)
            return;
        deleting = true;
        UpdateActionButtons();
        DeleteSummaryText.Text = $"Moving {paths.Length} photo{(paths.Length == 1 ? "" : "s")} to the Recycle Bin...";
        try
        {
            await editor.RecyclePhotosAsync(paths);
            markedForDeletion.Clear();
            if (!closed && !closing)
                Rebuild();
        }
        finally
        {
            deleting = false;
            if (!closed && !closing && IsLoaded)
                UpdateActionButtons();
        }
    }

    private void ShowCorrected_Changed(object sender, RoutedEventArgs e)
    {
        if (IsInitialized && tiles.Count > 0)
            Render();
    }

    private void Render()
    {
        renderCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        renderCancellation = cancellation;
        CorrectionSettings? correction = ShowCorrectedToggle.IsChecked == true ? editor.CurrentCorrection : null;
        RenderTask = RenderAsync(items.ToArray(), correction, cancellation.Token);
    }

    private async Task RenderAsync(MediaItem[] burst, CorrectionSettings? correction, CancellationToken token)
    {
        foreach (var item in burst)
        {
            if (token.IsCancellationRequested)
                return;
            try
            {
                sources.TryGetValue(item.Path, out var cached);
                var subject = string.Equals(item.Path, editor.SourcePath, StringComparison.OrdinalIgnoreCase) ? editor.Subject : null;
                var (source, bitmap) = await Task.Run(() =>
                {
                    var frame = cached ?? PhotoService.Load(item.Path, preview: true, TileEdge);
                    token.ThrowIfCancellationRequested();
                    var shown = correction is null ? frame
                        : PhotoService.CorrectInto(frame, GC.AllocateUninitializedArray<byte>(frame.Pixels.Length), correction, token, subject);
                    return (frame, shown.ToBitmap());
                }, token);
                if (token.IsCancellationRequested)
                    return;
                sources[item.Path] = source;
                if (tiles.TryGetValue(item.Path, out var tile))
                    tile.Image.Source = bitmap;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException
                or System.Runtime.InteropServices.COMException or ArgumentException or FormatException or OverflowException)
            {
                // A photo that disappeared or cannot be read keeps its ribbon thumbnail.
            }
        }
    }

    private async void SaveAll_Click(object sender, RoutedEventArgs e)
    {
        SaveAllButton.IsEnabled = false;
        await editor.SaveBurstAsync();
        SafeClose();
    }

    private void SafeClose()
    {
        if (!closed && !closing)
            Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => SafeClose();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SafeClose();
            e.Handled = true;
        }
    }
}
