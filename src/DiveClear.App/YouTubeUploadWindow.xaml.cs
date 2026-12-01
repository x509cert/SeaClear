using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DiveClear.App;

public partial class YouTubeUploadWindow : Window
{
    private sealed record SessionVideoChoice(string Path, string Label, bool AlreadyUploaded);

    private static readonly SolidColorBrush ReadyBrush = CreateFrozenBrush(Color.FromRgb(0x4D, 0xDC, 0xC3));
    private static readonly SolidColorBrush WarningBrush = CreateFrozenBrush(Color.FromRgb(0xF6, 0xC7, 0x61));
    private static readonly SolidColorBrush ErrorBrush = CreateFrozenBrush(Color.FromRgb(0xFF, 0x6A, 0x75));
    private static readonly SolidColorBrush NeutralBrush = CreateFrozenBrush(Color.FromRgb(0x9E, 0xB2, 0xBE));

    private readonly EditorViewModel? editor;
    private readonly YouTubeUploadQueue? queue;
    private readonly LlmConnectionStore store;
    private readonly Action<Uri> openUrl;
    private string? explicitVideoPath;
    private YouTubeConnectionSettings settings = new();
    private bool updatingSelection;

    internal string? SelectedVideoPath => (VideoChoice.SelectedItem as SessionVideoChoice)?.Path;
    private YouTubeUploadJob? SelectedJob => queue?.Jobs.FirstOrDefault(job =>
        string.Equals(job.VideoPath, SelectedVideoPath, StringComparison.OrdinalIgnoreCase) && (job.IsPending || job.CanEditDetails));

    public YouTubeUploadWindow(EditorViewModel editor, string? initialVideoPath = null)
        : this(editor, initialVideoPath, editor.YouTubeQueue.Store)
    {
    }

    internal YouTubeUploadWindow(
        EditorViewModel editor,
        string? initialVideoPath,
        LlmConnectionStore store,
        Action<Uri>? openUrl = null)
    {
        this.editor = editor;
        queue = editor?.YouTubeQueue;
        this.store = store;
        this.openUrl = openUrl ?? (uri => Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }));
        InitializeComponent();

        var privacies = Enum.GetValues<YouTubePrivacy>();
        PrivacyChoice.ItemsSource = privacies;

        if (queue is not null)
        {
            QueueList.ItemsSource = queue.Jobs;
            queue.Jobs.CollectionChanged += QueueJobs_Changed;
            queue.PropertyChanged += Queue_PropertyChanged;
        }
        if (editor is not null)
            editor.ActivityLog.Entries.CollectionChanged += Activity_Changed;

        LoadStoredSettings();
        store.SettingsSaved += Settings_Saved;
        Title = "SeaClear | YouTube queue";
        HeadingText.Text = "YouTube queue";
        FooterNoteText.Text = "Manage credentials, sign-in, and trip defaults in Configure > YouTube. Queued drafts stay local until you select Upload selected video; approved uploads continue if you close this window.";
        SelectVideo(initialVideoPath);
        RefreshQueueSummary();
        UpdateButtonStates();
    }

    internal void SelectVideo(string? videoPath)
    {
        explicitVideoPath = string.IsNullOrWhiteSpace(videoPath) ? null : Path.GetFullPath(videoPath);
        RefreshVideoChoices(preferPath: explicitVideoPath);
    }

    private void RefreshVideoChoices(string? preferPath = null)
    {
        string? currentSelection = preferPath ?? SelectedVideoPath;
        var choices = new List<SessionVideoChoice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (editor is not null)
        {
            foreach (var entry in editor.ActivityLog.PublishableVideos())
            {
                if (seen.Add(entry.Path))
                    choices.Add(CreateChoice(entry.Path));
            }
        }
        if (explicitVideoPath is not null && File.Exists(explicitVideoPath) && seen.Add(explicitVideoPath))
            choices.Insert(0, CreateChoice(explicitVideoPath));
        if (queue is not null)
        {
            foreach (var job in queue.Jobs.Where(job => File.Exists(job.VideoPath)))
            {
                if (seen.Add(job.VideoPath))
                    choices.Add(CreateChoice(job.VideoPath));
            }
        }

        string? previousPath = SelectedVideoPath;
        updatingSelection = true;
        try
        {
            VideoChoice.ItemsSource = choices;
            SessionVideoChoice? selected = null;
            if (currentSelection is not null)
                selected = choices.FirstOrDefault(choice => string.Equals(choice.Path, currentSelection, StringComparison.OrdinalIgnoreCase));
            selected ??= choices.FirstOrDefault(choice => !choice.AlreadyUploaded) ?? choices.FirstOrDefault();
            VideoChoice.SelectedItem = selected;
            if (preferPath is not null || !string.Equals(previousPath, selected?.Path, StringComparison.OrdinalIgnoreCase))
                ApplySelectedVideoToForm(selected);
        }
        finally
        {
            updatingSelection = false;
        }
        UpdateButtonStates();
    }

    private SessionVideoChoice CreateChoice(string path)
    {
        bool uploaded = queue?.IsUploaded(path) == true;
        string size = File.Exists(path) ? FormatBytes(new FileInfo(path).Length) : "missing";
        string suffix = uploaded ? " — Uploaded ✓" : "";
        return new SessionVideoChoice(path, $"{Path.GetFileName(path)} ({size}){suffix}", uploaded);
    }

    private void ApplySelectedVideoToForm(SessionVideoChoice? choice)
    {
        if (choice is null)
        {
            TitleText.Text = "";
            DescriptionText.Text = settings.DefaultDescription;
            TagsText.Text = settings.DefaultTags;
            PrivacyChoice.SelectedItem = settings.DefaultPrivacy;
            MadeForKidsChoice.IsChecked = false;
            return;
        }
        var defaults = SelectedJob?.Metadata ?? settings.CreateDefaultMetadata(choice.Path);
        TitleText.Text = defaults.Title;
        DescriptionText.Text = defaults.Description;
        TagsText.Text = string.Join(", ", defaults.Tags);
        PrivacyChoice.SelectedItem = defaults.Privacy;
        MadeForKidsChoice.IsChecked = defaults.MadeForKids;
    }

    private void LoadStoredSettings()
    {
        try
        {
            settings = store.Load().YouTube;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or CryptographicException or InvalidDataException or ArgumentException or FormatException)
        {
            settings = new();
            SetStatus($"Could not read saved YouTube settings ({ex.Message}). Check Configure > YouTube.", WarningBrush);
        }

        UpdateAccountStatus();
    }

    private void Settings_Saved()
    {
        if (!Dispatcher.CheckAccess())
            Dispatcher.Invoke(LoadStoredSettings);
        else
            LoadStoredSettings();
    }

    private void UpdateAccountStatus()
    {
        if (settings.IsSignedIn)
        {
            AccountStatusText.Foreground = ReadyBrush;
            AccountStatusText.Text = $"Channel: {settings.AccountLabel}";
        }
        else if (settings.HasOAuthClient)
        {
            AccountStatusText.Foreground = WarningBrush;
            AccountStatusText.Text = "OAuth Client saved. Sign in through Configure > YouTube to authorize uploads.";
        }
        else
        {
            AccountStatusText.Foreground = WarningBrush;
            AccountStatusText.Text = "Not configured. Set up your account in Configure > YouTube.";
        }
        UpdateButtonStates();
    }

    private void UpdateButtonStates()
    {
        bool hasVideo = SelectedVideoPath is not null;
        bool editable = hasVideo && (SelectedJob is null || SelectedJob.CanEditDetails);
        TitleText.IsEnabled = DescriptionText.IsEnabled = TagsText.IsEnabled = editable;
        PrivacyChoice.IsEnabled = MadeForKidsChoice.IsEnabled = editable;
        SaveDetailsButton.IsEnabled = editable;
        QueueButton.IsEnabled = editable && settings.IsSignedIn;
        CancelAllButton.Visibility = queue is not null && (queue.HasActiveUploads || queue.DraftCount > 0)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshQueueSummary()
    {
        if (queue is null)
            return;
        int total = queue.Jobs.Count;
        QueueHeaderText.Text = total == 0 ? "YouTube queue"
            : $"YouTube queue ({queue.DraftCount} awaiting details · {queue.ActiveCount} active · {queue.UploadedCount} uploaded)";
        QueueEmptyText.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateButtonStates();
    }

    private void VideoChoice_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingSelection)
            return;
        ApplySelectedVideoToForm(VideoChoice.SelectedItem as SessionVideoChoice);
        UpdateButtonStates();
    }

    private YouTubeUploadMetadata CaptureMetadata() => new(
        TitleText.Text.Trim(),
        DescriptionText.Text,
        YouTubeUploadMetadata.ParseTags(TagsText.Text),
        PrivacyChoice.SelectedItem is YouTubePrivacy selected ? selected : YouTubePrivacy.Unlisted,
        MadeForKidsChoice.IsChecked == true);

    private void SaveDetails_Click(object sender, RoutedEventArgs e)
    {
        if (queue is null || SelectedVideoPath is not { } path)
            return;
        try
        {
            var metadata = CaptureMetadata();
            var job = SelectedJob ?? queue.Enqueue(path, metadata);
            queue.SaveDetails(job, metadata);
            SetStatus($"Saved details for '{job.FileName}'. Nothing uploaded.", ReadyBrush);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException)
        {
            SetStatus(ex.Message, ErrorBrush);
        }
    }

    private void Queue_Click(object sender, RoutedEventArgs e)
    {
        if (queue is null || SelectedVideoPath is not { } path)
            return;
        try
        {
            var metadata = CaptureMetadata();
            metadata.Validate();
            settings.Validate(requireClient: true, requireSignIn: true);
            var job = SelectedJob ?? queue.Enqueue(path, metadata);
            queue.StartUpload(job, metadata);
            SetStatus($"Approved '{job.Title}' for background YouTube upload. Its title, description, and URL will be copied to the clipboard when the upload succeeds.", ReadyBrush);
            UpdateButtonStates();
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException)
        {
            SetStatus(ex.Message, ErrorBrush);
        }
    }

    private void CancelAll_Click(object sender, RoutedEventArgs e) => queue?.CancelAll();

    private static YouTubeUploadJob? JobOf(object sender) => (sender as FrameworkElement)?.DataContext as YouTubeUploadJob;

    private void CancelJob_Click(object sender, RoutedEventArgs e)
    {
        if (JobOf(sender) is { } job)
            queue?.CancelJob(job);
    }

    private void RetryJob_Click(object sender, RoutedEventArgs e)
    {
        if (JobOf(sender) is { } job)
            queue?.RetryJob(job);
    }

    private void OpenWatch_Click(object sender, RoutedEventArgs e)
    {
        if (JobOf(sender)?.OpenWatchUrl is { } url)
            TryOpenUrl(url);
    }

    private void OpenStudio_Click(object sender, RoutedEventArgs e)
    {
        if (JobOf(sender)?.StudioUrl is { } url)
            TryOpenUrl(url);
    }

    private void CopyLink_Click(object sender, RoutedEventArgs e)
    {
        if (JobOf(sender)?.WatchUrl is not { } url)
            return;
        try
        {
            Clipboard.SetText(url);
            SetStatus($"Copied {url} to clipboard.", ReadyBrush);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException)
        {
            SetStatus($"Could not copy link: {ex.Message}", ErrorBrush);
        }
    }

    private void CopyLinkAndDescription_Click(object sender, RoutedEventArgs e)
    {
        if (queue is null || JobOf(sender) is not { IsSucceeded: true } job)
            return;
        bool copied = queue.CopyLinkAndDescription(job);
        SetStatus(queue.ClipboardStatus, copied ? ReadyBrush : ErrorBrush);
    }

    private void CopyHeadingLinkAndDescription_Click(object sender, RoutedEventArgs e)
    {
        if (queue is null || JobOf(sender) is not { IsSucceeded: true } job)
            return;
        bool copied = queue.CopyHeadingLinkAndDescription(job);
        SetStatus(queue.ClipboardStatus, copied ? ReadyBrush : ErrorBrush);
    }

    private void TryOpenUrl(string url)
    {
        try
        {
            openUrl(new Uri(url));
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UriFormatException)
        {
            SetStatus($"Could not open browser: {ex.Message}", ErrorBrush);
        }
    }

    private void SetStatus(string message, Brush brush)
    {
        StatusText.Foreground = brush;
        StatusText.Text = message;
    }

    private void QueueJobs_Changed(object? sender, NotifyCollectionChangedEventArgs e) => RefreshQueueSummary();

    private void Queue_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        RefreshQueueSummary();
        if (e.PropertyName == nameof(YouTubeUploadQueue.UploadedCount))
            RefreshVideoChoices();
        if (e.PropertyName == nameof(YouTubeUploadQueue.ClipboardStatus))
            SetStatus(queue!.ClipboardStatus, NeutralBrush);
    }

    private void Activity_Changed(object? sender, NotifyCollectionChangedEventArgs e) => RefreshVideoChoices();

    internal static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
            return $"{bytes / (1024.0 * 1024 * 1024):0.00} GB";
        if (bytes >= 1024L * 1024)
            return $"{bytes / (1024.0 * 1024):0.0} MB";
        if (bytes >= 1024)
            return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes} B";
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closed(object? sender, EventArgs e)
    {
        store.SettingsSaved -= Settings_Saved;
        if (queue is not null)
        {
            queue.Jobs.CollectionChanged -= QueueJobs_Changed;
            queue.PropertyChanged -= Queue_PropertyChanged;
        }
        if (editor is not null)
            editor.ActivityLog.Entries.CollectionChanged -= Activity_Changed;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            Close();
            e.Handled = true;
        }
    }
}
