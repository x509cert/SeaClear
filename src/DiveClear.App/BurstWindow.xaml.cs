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
    private static readonly Brush NormalBrush = Frozen(Color.FromRgb(0x2A, 0x3C, 0x48));
    private readonly EditorViewModel editor;
    private readonly Dictionary<string, PhotoFrame> sources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (Border Tile, Image Image)> tiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer renderDelay;
    private IReadOnlyList<MediaItem> items = [];
    private CancellationTokenSource? renderCancellation;
    private bool closed;
    private bool closing;

    /// <summary>The latest tile render; tests await it.</summary>
    internal Task RenderTask { get; private set; } = Task.CompletedTask;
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
            foreach (var item in items)
                TilePanel.Children.Add(CreateTile(item));
            Render();
        }
        Title = $"Burst - {items.Count} photos";
        TitleText.Text = $"Burst of {items.Count} photos";
        UpdateSelection();
        UpdateSaveButton();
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
        var panel = new StackPanel();
        panel.Children.Add(image);
        panel.Children.Add(label);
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
            e.Handled = true;
            int index = editor.MediaItems.IndexOf(item);
            if (index >= 0)
                await editor.SelectMediaAsync(index);
        };
        tiles[item.Path] = (tile, image);
        return tile;
    }

    private void UpdateSelection()
    {
        foreach (var (path, tile) in tiles)
            tile.Tile.BorderBrush = string.Equals(path, editor.SourcePath, StringComparison.OrdinalIgnoreCase) ? SelectedBrush : NormalBrush;
    }

    private void UpdateSaveButton()
    {
        SaveAllButton.Content = $"Save all with this correction ({items.Count})";
        SaveAllButton.IsEnabled = editor.CanReview && items.Count > 1;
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
                var (source, bitmap) = await Task.Run(() =>
                {
                    var frame = cached ?? PhotoService.Load(item.Path, preview: true, TileEdge);
                    token.ThrowIfCancellationRequested();
                    var shown = correction is null ? frame
                        : PhotoService.CorrectInto(frame, GC.AllocateUninitializedArray<byte>(frame.Pixels.Length), correction, token);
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
