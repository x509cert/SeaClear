using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;

namespace DiveClear.App;

/// <summary>Lists every metadata field of the selected photo or video, grouped by section, with a filter and copy.</summary>
public partial class MetadataWindow : Window
{
    private CancellationTokenSource? loading;
    private ListCollectionView? view;

    public MetadataWindow() => InitializeComponent();

    internal string? MediaPath { get; private set; }
    internal IReadOnlyList<MetadataEntry> AllEntries { get; private set; } = [];
    internal Task LoadTask { get; private set; } = Task.CompletedTask;
    internal int ShownCount => view?.Count ?? 0;

    internal Task ShowMedia(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (string.Equals(MediaPath, path, StringComparison.OrdinalIgnoreCase) && !LoadTask.IsFaulted)
            return LoadTask;
        return LoadTask = LoadAsync(path);
    }

    private async Task LoadAsync(string path)
    {
        // Cancel without disposing: the superseded read may still be registering on its token.
        loading?.Cancel();
        var cancellation = loading = new CancellationTokenSource();
        MediaPath = path;
        string name = Path.GetFileName(path);
        Title = $"SeaClear | Metadata | {name}";
        MetadataTitle.Text = $"Metadata for {name}";
        MetadataStatus.Text = VideoService.IsVideo(path) ? "Reading the video with ffprobe..." : "Reading the photo...";
        CopyAllButton.IsEnabled = false;
        AllEntries = [];
        view = null;
        Entries.ItemsSource = null;
        IReadOnlyList<MetadataEntry> entries;
        try
        {
            entries = await MediaMetadataService.ReadAsync(path, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException
            or InvalidOperationException or JsonException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            if (!cancellation.IsCancellationRequested)
                MetadataStatus.Text = $"Could not read the metadata: {ex.Message}";
            return;
        }
        if (cancellation.IsCancellationRequested)
            return;
        AllEntries = entries;
        view = new ListCollectionView(entries.ToList());
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(MetadataEntry.Group)));
        ApplyFilter();
        Entries.ItemsSource = view;
        CopyAllButton.IsEnabled = true;
    }

    private void ApplyFilter()
    {
        if (view is null)
            return;
        string filter = FilterText.Text.Trim();
        view.Filter = filter.Length == 0 ? null : item => item is MetadataEntry entry
            && (entry.Group.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || entry.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || entry.Value.Contains(filter, StringComparison.OrdinalIgnoreCase));
        int sections = view.Groups?.Count ?? 0;
        MetadataStatus.Text = filter.Length == 0
            ? $"{AllEntries.Count:N0} fields in {sections} sections."
            : $"{view.Count:N0} of {AllEntries.Count:N0} fields match \"{filter}\".";
    }

    internal string ShownAsText()
    {
        var text = new StringBuilder();
        if (view is not null)
            foreach (MetadataEntry entry in view)
                text.Append(entry.Group).Append('\t').Append(entry.Name).Append('\t').Append(entry.Value.ReplaceLineEndings(" ")).AppendLine();
        return text.ToString();
    }

    private void CopyAll_Click(object sender, RoutedEventArgs e)
    {
        var data = new DataObject();
        data.SetText(ShownAsText(), TextDataFormat.UnicodeText);
        string? error = LlmPromptClipboard.Copy(data);
        MetadataStatus.Text = error is null
            ? $"{ShownCount:N0} fields copied to the clipboard at {DateTime.Now:T}."
            : $"Could not copy to the clipboard: {error}";
    }

    private void FilterText_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => ApplyFilter();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closed(object? sender, EventArgs e)
    {
        loading?.Cancel();
        loading = null;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
