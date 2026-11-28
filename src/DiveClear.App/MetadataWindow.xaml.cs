using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace DiveClear.App;

/// <summary>Lists every metadata field of the selected photo or video, grouped by section, with a filter and copy.</summary>
public partial class MetadataWindow : Window
{
    private CancellationTokenSource? loading;
    private ListCollectionView? view;
    // Collapsed sections persist across media; a filter starts with every section expanded and keeps its own state.
    private readonly HashSet<string> collapsed = new(StringComparer.Ordinal);
    private readonly HashSet<string> collapsedWhileFiltering = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MetadataSection> sections = new(StringComparer.Ordinal);

    public MetadataWindow()
    {
        Resources["SectionLookup"] = new SectionLookupConverter(this);
        InitializeComponent();
    }

    internal string? MediaPath { get; private set; }
    internal IReadOnlyList<MetadataEntry> AllEntries { get; private set; } = [];
    internal Task LoadTask { get; private set; } = Task.CompletedTask;
    internal int ShownCount => view?.Count ?? 0;
    private bool Filtering => FilterText.Text.Trim().Length > 0;
    private HashSet<string> CollapsedSections => Filtering ? collapsedWhileFiltering : collapsed;

    internal bool IsSectionCollapsed(string section) => CollapsedSections.Contains(section);

    internal IEnumerable<Expander> SectionExpanders() => Descendants(Entries).OfType<Expander>();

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
        CollapseAllButton.IsEnabled = ExpandAllButton.IsEnabled = false;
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
        CollapseAllButton.IsEnabled = ExpandAllButton.IsEnabled = true;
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

    private void FilterText_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        collapsedWhileFiltering.Clear();
        ApplyFilter();
        RefreshSections();
    }

    internal void SetSectionCollapsed(string section, bool collapse)
    {
        if (collapse ? CollapsedSections.Add(section) : CollapsedSections.Remove(section))
            SectionFor(section).Refresh();
    }

    internal MetadataSection SectionFor(string name)
    {
        if (!sections.TryGetValue(name, out var section))
            sections[name] = section = new MetadataSection(this, name);
        return section;
    }

    private void CollapseAll_Click(object sender, RoutedEventArgs e) => SetAllSections(collapse: true);
    private void ExpandAll_Click(object sender, RoutedEventArgs e) => SetAllSections(collapse: false);

    private void SetAllSections(bool collapse)
    {
        if (view?.Groups is null)
            return;
        foreach (var group in view.Groups.OfType<CollectionViewGroup>())
            if (group.Name is string section)
                SetSectionCollapsed(section, collapse);
    }

    private void RefreshSections()
    {
        foreach (var section in sections.Values)
            section.Refresh();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var descendant in Descendants(child))
                yield return descendant;
        }
    }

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

/// <summary>Bindable expanded state of one metadata section; the window owns the collapsed sets.</summary>
internal sealed class MetadataSection(MetadataWindow owner, string name) : INotifyPropertyChanged
{
    public bool IsExpanded
    {
        get => !owner.IsSectionCollapsed(name);
        set => owner.SetSectionCollapsed(name, !value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
}

internal sealed class SectionLookupConverter(MetadataWindow owner) : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        value is string name ? owner.SectionFor(name) : null;

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}
