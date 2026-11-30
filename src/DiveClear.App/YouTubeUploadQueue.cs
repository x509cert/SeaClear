using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace DiveClear.App;

public enum YouTubeUploadJobState { Queued, Uploading, Succeeded, Failed, Canceled }

public sealed class YouTubeUploadJob : INotifyPropertyChanged
{
    private YouTubeUploadJobState state = YouTubeUploadJobState.Queued;
    private double progressPercent;
    private string statusText = "Queued";
    private YouTubeUploadResult? result;

    internal YouTubeUploadJob(string videoPath, YouTubeUploadMetadata metadata)
    {
        VideoPath = Path.GetFullPath(videoPath);
        Metadata = metadata;
        FileName = Path.GetFileName(VideoPath);
        Folder = Path.GetDirectoryName(VideoPath) ?? "";
        FileSizeBytes = File.Exists(VideoPath) ? new FileInfo(VideoPath).Length : 0;
    }

    public Guid Id { get; } = Guid.NewGuid();
    public string VideoPath { get; }
    internal YouTubeUploadMetadata Metadata { get; }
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
    public bool IsPending => state is YouTubeUploadJobState.Queued or YouTubeUploadJobState.Uploading;
    public bool IsUploading => state == YouTubeUploadJobState.Uploading;
    public bool IsSucceeded => state == YouTubeUploadJobState.Succeeded;
    public bool CanCancel => IsPending;
    public bool CanRetry => state is YouTubeUploadJobState.Failed or YouTubeUploadJobState.Canceled;

    public string StateLabel => state switch
    {
        YouTubeUploadJobState.Queued => "QUEUED",
        YouTubeUploadJobState.Uploading => $"UPLOADING {progressPercent:0}%",
        YouTubeUploadJobState.Succeeded => "UPLOADED ✓",
        YouTubeUploadJobState.Failed => "FAILED",
        _ => "CANCELED"
    };

    internal void Update(YouTubeUploadJobState newState, string status, double? percent = null, YouTubeUploadResult? uploadResult = null)
    {
        state = newState;
        statusText = status;
        if (percent.HasValue)
            progressPercent = Math.Clamp(percent.Value, 0, 100);
        if (uploadResult is not null)
            result = uploadResult;
        foreach (string name in new[]
        {
            nameof(State), nameof(ProgressPercent), nameof(StatusText), nameof(StateLabel),
            nameof(WatchUrl), nameof(OpenWatchUrl), nameof(StudioUrl), nameof(IsPending), nameof(IsUploading),
            nameof(IsSucceeded), nameof(CanCancel), nameof(CanRetry)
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
    private bool disposed;

    internal YouTubeUploadQueue(FileActivityLog activityLog)
    {
        this.activityLog = activityLog;
    }

    internal LlmConnectionStore Store { get; set; } = new();
    internal YouTubeUploadService Service { get; set; } = new();
    /// <summary>Test hook: while set and incomplete, queued jobs wait before uploading.</summary>
    internal Task? UploadGate { get; set; }

    public ObservableCollection<YouTubeUploadJob> Jobs { get; } = [];
    public int ActiveCount => Jobs.Count(job => job.IsPending);
    public bool HasActiveUploads => ActiveCount > 0;
    public int UploadedCount => Jobs.Count(job => job.IsSucceeded);
    public bool HasJobs => Jobs.Count > 0;
    public bool HasStatus => !string.IsNullOrWhiteSpace(statusSummary);
    public string StatusSummary
    {
        get => statusSummary;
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
        metadata.Validate();
        if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath))
            throw new FileNotFoundException("The video file could not be found.", videoPath);
        var job = new YouTubeUploadJob(videoPath, metadata);
        Jobs.Insert(0, job);
        pending.Enqueue(job);
        NotifyCounts();
        UpdateSummary();
        if (workerTask.IsCompleted)
            workerTask = RunQueueAsync();
        return job;
    }

    internal YouTubeUploadJob EnqueueWithDefaults(string videoPath)
    {
        var yt = Store.Load().YouTube;
        return Enqueue(videoPath, yt.CreateDefaultMetadata(videoPath));
    }

    internal void CancelJob(YouTubeUploadJob job)
    {
        if (ReferenceEquals(activeJob, job))
        {
            activeCancellation?.Cancel();
            return;
        }
        if (job.State == YouTubeUploadJobState.Queued)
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
            if (job.State == YouTubeUploadJobState.Queued)
                job.Update(YouTubeUploadJobState.Canceled, "Canceled.", 0);
        }
        activeCancellation?.Cancel();
        NotifyCounts();
        UpdateSummary();
    }

    internal void Dispose()
    {
        disposed = true;
        CancelAll();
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
                job.Update(YouTubeUploadJobState.Succeeded,
                    $"Uploaded in {stopwatch.Elapsed.TotalSeconds:0.0} s — {result.WatchUrl}.{note}",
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
                if (ActiveCount > 0)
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
    }

    private void NotifyCounts()
    {
        foreach (string name in new[] { nameof(ActiveCount), nameof(HasActiveUploads), nameof(UploadedCount), nameof(HasJobs) })
            PropertyChanged?.Invoke(this, new(name));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
