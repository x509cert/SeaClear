using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;

namespace DiveClear.App;

public enum YouTubeUploadJobState { Draft, Queued, Uploading, Succeeded, Failed, Canceled }

public sealed class YouTubeUploadJob : INotifyPropertyChanged
{
    private YouTubeUploadJobState state = YouTubeUploadJobState.Draft;
    private double progressPercent;
    private string statusText = "Waiting for video details and upload approval.";
    private YouTubeUploadResult? result;
    private bool uploadApproved;

    internal YouTubeUploadJob(string videoPath, YouTubeUploadMetadata metadata)
    {
        VideoPath = Path.GetFullPath(videoPath);
        Metadata = metadata with { Tags = [.. metadata.Tags] };
        FileName = Path.GetFileName(VideoPath);
        Folder = Path.GetDirectoryName(VideoPath) ?? "";
        FileSizeBytes = File.Exists(VideoPath) ? new FileInfo(VideoPath).Length : 0;
    }

    public Guid Id { get; } = Guid.NewGuid();
    public string VideoPath { get; }
    internal YouTubeUploadMetadata Metadata { get; private set; }
    public string Title => Metadata.Title;
    public string FileName { get; }
    public string Folder { get; }
    public long FileSizeBytes { get; }
    public string FileSizeLabel => YouTubeUploadWindow.FormatBytes(FileSizeBytes);
    public string PrivacyLabel => Metadata.Privacy.ToString();
    public YouTubeUploadJobState State => state;
    public double ProgressPercent => progressPercent;
    public string StatusText => statusText;
    internal YouTubeUploadResult? Result => result;
    public string? WatchUrl => result?.WatchUrl;
    public string? OpenWatchUrl => result?.OpenWatchUrl;
    public string? StudioUrl => result?.StudioUrl;
    public bool IsDraft => state == YouTubeUploadJobState.Draft;
    public bool CanEditDetails => state is YouTubeUploadJobState.Draft or YouTubeUploadJobState.Failed or YouTubeUploadJobState.Canceled;
    public bool IsPending => IsDraft || state is YouTubeUploadJobState.Queued or YouTubeUploadJobState.Uploading;
    public bool IsUploading => state == YouTubeUploadJobState.Uploading;
    public bool IsSucceeded => state == YouTubeUploadJobState.Succeeded;
    public bool CanCancel => IsPending;
    public bool CanRetry => uploadApproved && state is YouTubeUploadJobState.Failed or YouTubeUploadJobState.Canceled;

    public string StateLabel => state switch
    {
        YouTubeUploadJobState.Draft => "NEEDS DETAILS",
        YouTubeUploadJobState.Queued => "QUEUED",
        YouTubeUploadJobState.Uploading => $"UPLOADING {progressPercent:0}%",
        YouTubeUploadJobState.Succeeded => "UPLOADED ✓",
        YouTubeUploadJobState.Failed => "FAILED",
        _ => "CANCELED"
    };

    internal void SetMetadata(YouTubeUploadMetadata metadata)
    {
        Metadata = metadata with { Tags = [.. metadata.Tags] };
        foreach (string name in new[] { nameof(Title), nameof(PrivacyLabel) })
            PropertyChanged?.Invoke(this, new(name));
    }

    internal void Update(YouTubeUploadJobState newState, string status, double? percent = null, YouTubeUploadResult? uploadResult = null)
    {
        state = newState;
        if (newState == YouTubeUploadJobState.Queued)
            uploadApproved = true;
        else if (newState == YouTubeUploadJobState.Draft)
            uploadApproved = false;
        statusText = status;
        if (percent.HasValue)
            progressPercent = Math.Clamp(percent.Value, 0, 100);
        if (uploadResult is not null)
            result = uploadResult;
        foreach (string name in new[]
        {
            nameof(State), nameof(ProgressPercent), nameof(StatusText), nameof(StateLabel),
            nameof(WatchUrl), nameof(OpenWatchUrl), nameof(StudioUrl), nameof(IsPending), nameof(IsUploading),
            nameof(IsSucceeded), nameof(CanCancel), nameof(CanRetry), nameof(IsDraft), nameof(CanEditDetails)
        })
            PropertyChanged?.Invoke(this, new(name));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class YouTubeUploadQueue : INotifyPropertyChanged
{
    private readonly FileActivityLog activityLog;
    private readonly Queue<YouTubeUploadJob> pending = new();
    private readonly Dictionary<string, YouTubeUploadResult> uploadedByPath = new(StringComparer.OrdinalIgnoreCase);
    private YouTubeUploadJob? activeJob;
    private CancellationTokenSource? activeCancellation;
    private TaskCompletionSource? activeJobFinished;
    private Task workerTask = Task.CompletedTask;
    private string statusSummary = "";
    private string clipboardStatus = "";
    private bool disposed;
    private LlmConnectionStore store = new();
    private bool hasCredentials;

    internal YouTubeUploadQueue(FileActivityLog activityLog)
    {
        this.activityLog = activityLog;
        store.SettingsSaved += RefreshCredentials;
        RefreshCredentials();
    }

    internal LlmConnectionStore Store
    {
        get => store;
        set
        {
            store.SettingsSaved -= RefreshCredentials;
            store = value;
            store.SettingsSaved += RefreshCredentials;
            RefreshCredentials();
        }
    }
    internal YouTubeUploadService Service { get; set; } = new();
    internal Action<string> ClipboardWriter { get; set; } = Clipboard.SetText;
    /// <summary>Test hook: while set and incomplete, queued jobs wait before uploading.</summary>
    internal Task? UploadGate { get; set; }

    public ObservableCollection<YouTubeUploadJob> Jobs { get; } = [];
    public bool HasCredentials => hasCredentials;
    public int DraftCount => Jobs.Count(job => job.IsDraft);
    public int ActiveCount => Jobs.Count(job => job.State is YouTubeUploadJobState.Queued or YouTubeUploadJobState.Uploading);
    public bool HasActiveUploads => ActiveCount > 0;
    public int UploadedCount => Jobs.Count(job => job.IsSucceeded);
    public bool HasJobs => Jobs.Count > 0;
    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusSummary);
    public string ClipboardStatus
    {
        get => clipboardStatus;
        private set
        {
            clipboardStatus = value;
            PropertyChanged?.Invoke(this, new(nameof(ClipboardStatus)));
            PropertyChanged?.Invoke(this, new(nameof(StatusSummary)));
            PropertyChanged?.Invoke(this, new(nameof(HasStatus)));
        }
    }
    public string StatusSummary
    {
        get => string.IsNullOrWhiteSpace(ClipboardStatus) ? statusSummary : $"{ClipboardStatus} | {statusSummary}";
        private set
        {
            if (statusSummary == value)
                return;
            statusSummary = value;
            PropertyChanged?.Invoke(this, new(nameof(StatusSummary)));
            PropertyChanged?.Invoke(this, new(nameof(HasStatus)));
        }
    }

    internal Task Completion => workerTask;

    internal bool IsUploaded(string path) => uploadedByPath.ContainsKey(Path.GetFullPath(path));

    internal bool IsPendingOrUploaded(string path)
    {
        string full = Path.GetFullPath(path);
        return uploadedByPath.ContainsKey(full)
            || Jobs.Any(job => job.IsPending && string.Equals(job.VideoPath, full, StringComparison.OrdinalIgnoreCase));
    }

    internal YouTubeUploadJob Enqueue(string videoPath, YouTubeUploadMetadata metadata)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath))
            throw new FileNotFoundException("The video file could not be found.", videoPath);
        string full = Path.GetFullPath(videoPath);
        if (Jobs.FirstOrDefault(job => job.IsPending && string.Equals(job.VideoPath, full, StringComparison.OrdinalIgnoreCase)) is { } existing)
            return existing;
        var job = new YouTubeUploadJob(videoPath, metadata);
        Jobs.Insert(0, job);
        NotifyCounts();
        UpdateSummary();
        return job;
    }

    internal void SaveDetails(YouTubeUploadJob job, YouTubeUploadMetadata metadata)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!Jobs.Contains(job) || !job.CanEditDetails)
            throw new InvalidOperationException("Only a video waiting for upload can be edited.");
        job.SetMetadata(metadata);
        job.Update(YouTubeUploadJobState.Draft, "Details saved. Select Upload selected video when ready.", 0);
        NotifyCounts();
        UpdateSummary();
    }

    internal void StartUpload(YouTubeUploadJob job, YouTubeUploadMetadata metadata)
    {
        metadata.Validate();
        SaveDetails(job, metadata);
        job.Update(YouTubeUploadJobState.Queued, "Queued for upload", 0);
        pending.Enqueue(job);
        NotifyCounts();
        UpdateSummary();
        if (workerTask.IsCompleted)
            workerTask = RunQueueAsync();
    }

    internal YouTubeUploadJob EnqueueWithDefaults(string videoPath)
    {
        var yt = Store.Load().YouTube;
        return Enqueue(videoPath, yt.CreateDefaultMetadata(videoPath));
    }

    internal bool CopyLinkAndDescription(YouTubeUploadJob job) =>
        job.IsSucceeded && job.WatchUrl is { } url && CopyText(
            string.Join(Environment.NewLine + Environment.NewLine,
                new[] { job.Metadata.Description, url }.Where(value => !string.IsNullOrWhiteSpace(value))),
            $"Copied link and description for '{job.Metadata.Title}' to the clipboard.",
            $"Could not copy link and description for '{job.Metadata.Title}' to the clipboard");

    internal bool CopyHeadingLinkAndDescription(YouTubeUploadJob job) =>
        job.IsSucceeded && job.WatchUrl is { } url && CopyHeadingLinkAndDescription(job.Metadata, url);

    private bool CopyHeadingLinkAndDescription(YouTubeUploadMetadata metadata, string url) =>
        CopyText(
            string.Join(Environment.NewLine + Environment.NewLine,
                new[] { metadata.Title, metadata.Description, url }.Where(value => !string.IsNullOrWhiteSpace(value))),
            $"Copied heading, link, and description for '{metadata.Title}' to the clipboard.",
            $"Could not copy heading, link, and description for '{metadata.Title}' to the clipboard");

    private bool CopyText(string text, string successMessage, string failurePrefix)
    {
        try
        {
            ClipboardWriter(text);
            ClipboardStatus = successMessage;
            return true;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException)
        {
            ClipboardStatus = $"{failurePrefix}: {ex.Message} Try again from the YouTube queue.";
            return false;
        }
    }

    internal void CancelJob(YouTubeUploadJob job)
    {
        if (ReferenceEquals(activeJob, job))
        {
            activeCancellation?.Cancel();
            return;
        }
        if (job.IsDraft || job.State == YouTubeUploadJobState.Queued)
        {
            job.Update(YouTubeUploadJobState.Canceled, "Canceled before upload started.", 0);
            NotifyCounts();
            UpdateSummary();
        }
    }

    internal async Task CancelByPathAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        string full = Path.GetFullPath(path);
        Task? activeWait = null;
        foreach (var job in Jobs.ToArray())
        {
            if (!job.IsPending || !string.Equals(job.VideoPath, full, StringComparison.OrdinalIgnoreCase))
                continue;
            if (ReferenceEquals(activeJob, job))
            {
                activeWait = activeJobFinished?.Task;
                activeCancellation?.Cancel();
            }
            else
            {
                CancelJob(job);
            }
        }
        if (activeWait is not null)
            await activeWait;
    }

    internal void RetryJob(YouTubeUploadJob job)
    {
        if (!job.CanRetry || disposed)
            return;
        job.Update(YouTubeUploadJobState.Queued, "Queued", 0);
        pending.Enqueue(job);
        NotifyCounts();
        UpdateSummary();
        if (workerTask.IsCompleted)
            workerTask = RunQueueAsync();
    }

    internal void CancelAll()
    {
        foreach (var job in Jobs)
        {
            if (job.IsDraft || job.State == YouTubeUploadJobState.Queued)
                job.Update(YouTubeUploadJobState.Canceled, "Canceled.", 0);
        }
        activeCancellation?.Cancel();
        NotifyCounts();
        UpdateSummary();
    }

    internal void Dispose()
    {
        disposed = true;
        store.SettingsSaved -= RefreshCredentials;
        CancelAll();
    }

    private void RefreshCredentials()
    {
        try { hasCredentials = store.Load().YouTube.HasOAuthClient; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or CryptographicException or InvalidDataException or ArgumentException or FormatException)
        {
            hasCredentials = false;
        }
        PropertyChanged?.Invoke(this, new(nameof(HasCredentials)));
    }

    private async Task RunQueueAsync()
    {
        await Task.Yield();
        while (!disposed && pending.TryDequeue(out var job))
        {
            if (job.State != YouTubeUploadJobState.Queued)
                continue;
            if (UploadGate is { } gate)
                await gate;
            if (disposed || job.State != YouTubeUploadJobState.Queued)
                continue;

            using var cancellation = new CancellationTokenSource();
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            activeJob = job;
            activeCancellation = cancellation;
            activeJobFinished = finished;
            job.Update(YouTubeUploadJobState.Uploading, "Starting YouTube upload...", 0);
            NotifyCounts();
            UpdateSummary();

            var stopwatch = Stopwatch.StartNew();
            var progress = new Progress<YouTubeUploadProgress>(update =>
            {
                if (disposed || !ReferenceEquals(activeJob, job) || cancellation.IsCancellationRequested)
                    return;
                double percent = update.Fraction * 100.0;
                job.Update(YouTubeUploadJobState.Uploading,
                    $"Uploading {YouTubeUploadWindow.FormatBytes(update.BytesSent)} / {YouTubeUploadWindow.FormatBytes(update.TotalBytes)} ({update.Fraction:P0})...",
                    percent);
                UpdateSummary();
            });

            try
            {
                var credentials = Store.Load().YouTube;
                credentials.Validate(requireClient: true, requireSignIn: true);
                var result = await Service.UploadAsync(credentials, job.VideoPath, job.Metadata, progress, cancellation.Token);
                uploadedByPath[job.VideoPath] = result;
                activityLog.MarkUploadedToYouTube(job.VideoPath, result.WatchUrl);
                string requested = result.RequestedPrivacy.ToString().ToLowerInvariant();
                string note = !string.Equals(result.EffectivePrivacy, requested, StringComparison.OrdinalIgnoreCase)
                    ? $" Visibility set to '{result.EffectivePrivacy}' by YouTube (unverified Google Cloud app; change in Studio)."
                    : $" Visibility: {result.EffectivePrivacy}.";
                CopyHeadingLinkAndDescription(job.Metadata, result.WatchUrl);
                job.Update(YouTubeUploadJobState.Succeeded,
                    $"Uploaded in {stopwatch.Elapsed.TotalSeconds:0.0} s — {result.WatchUrl}.{note} {ClipboardStatus}",
                    100, result);
                StatusSummary = $"YouTube: Uploaded {job.FileName}";
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                job.Update(YouTubeUploadJobState.Canceled, "Upload canceled.", job.ProgressPercent);
                StatusSummary = $"YouTube: Canceled {job.FileName}";
            }
            catch (Exception ex) when (ex is ArgumentException or HttpRequestException or InvalidOperationException
                or InvalidDataException or JsonException or TimeoutException or IOException or UnauthorizedAccessException
                or CryptographicException)
            {
                job.Update(YouTubeUploadJobState.Failed, $"Failed: {ex.Message}");
                StatusSummary = $"YouTube: Upload failed for {job.FileName}";
            }
            finally
            {
                activeJob = null;
                activeCancellation = null;
                activeJobFinished = null;
                finished.TrySetResult();
                NotifyCounts();
                if (ActiveCount > 0 || DraftCount > 0)
                    UpdateSummary();
            }
        }
    }

    private void UpdateSummary()
    {
        if (activeJob is { State: YouTubeUploadJobState.Uploading } current)
        {
            int waiting = Math.Max(0, ActiveCount - 1);
            StatusSummary = waiting > 0
                ? $"YouTube: Uploading {current.FileName} ({current.ProgressPercent:0}%) · {waiting} queued"
                : $"YouTube: Uploading {current.FileName} ({current.ProgressPercent:0}%)";
        }
        else if (ActiveCount > 0)
        {
            StatusSummary = $"YouTube: {ActiveCount} queued";
        }
        else if (DraftCount > 0)
        {
            StatusSummary = $"YouTube: {DraftCount} awaiting details";
        }
        else
        {
            StatusSummary = Jobs.FirstOrDefault()?.StatusText ?? "";
        }
    }

    private void NotifyCounts()
    {
        foreach (string name in new[] { nameof(ActiveCount), nameof(HasActiveUploads), nameof(DraftCount), nameof(UploadedCount), nameof(HasJobs) })
            PropertyChanged?.Invoke(this, new(name));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
