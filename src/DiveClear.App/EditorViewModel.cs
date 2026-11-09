using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Media.Imaging;
using DiveClear.Core;

namespace DiveClear.App;

public enum ComparisonMode { Single, Horizontal, Vertical }
public enum ReviewAction { Delete, KeepAsIs, KeepCorrected }

public sealed class EditorViewModel : INotifyPropertyChanged, IDisposable
{
    private CorrectionSettings settings = new();
    private PhotoFrame? original;
    private BitmapSource? originalBitmap;
    private BitmapSource? correctedBitmap;
    private RgbHistogram? originalHistogram;
    private RgbHistogram? correctedHistogram;
    private CancellationTokenSource? previewCancellation;
    private bool previewPending;
    private VideoInfo? video;
    private CancellationTokenSource? seekCancellation;
    private CancellationTokenSource? loadCancellation;
    private CancellationTokenSource? exportCancellation;
    private CancellationTokenSource? playbackCancellation;
    private Task playbackTask = Task.CompletedTask;
    private readonly Func<string, Task> recycleFile;
    private bool playing;
    private int rotationDegrees;
    private ComparisonMode comparison;
    private bool seekPending;
    private bool resumeAfterSeek;
    private bool seeking;
    private bool exporting;
    private double videoPosition;
    private double framePosition;
    private string? sourcePath;
    private bool feet = true;
    private bool showOriginal;
    private bool busy;
    private bool rendering;
    private bool disposed;
    private CancellationTokenSource? thumbnailCancellation;
    private string metadata = "";
    private string? folderPath;
    private int selectedMediaIndex = -1;
    private string status = "Open a photo or video to begin. Your original stays untouched.";

    public EditorViewModel(Func<string, Task>? recycleFile = null) => this.recycleFile = recycleFile ?? RecycleBinService.MoveAsync;

    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<MediaItem> MediaItems { get; } = [];
    public Task ThumbnailsLoaded { get; private set; } = Task.CompletedTask;
    public int SelectedMediaIndex => selectedMediaIndex;
    public bool HasFolder => folderPath is not null;
    public string FolderLabel => HasFolder ? $"{folderPath} | {MediaItems.Count} items" : "";
    public string MediaPositionLabel => selectedMediaIndex >= 0 ? $"{selectedMediaIndex + 1} / {MediaItems.Count}" : "";
    public bool CanPrevious => CanOpen && selectedMediaIndex > 0;
    public bool CanNext => CanOpen && selectedMediaIndex >= 0 && selectedMediaIndex < MediaItems.Count - 1;
    public string Metadata => metadata;
    public int RotationDegrees => rotationDegrees;
    public BitmapSource? Preview => ShowOriginal ? originalBitmap : correctedBitmap ?? originalBitmap;
    public BitmapSource? OriginalPreview => originalBitmap;
    public BitmapSource? EditedPreview => correctedBitmap ?? originalBitmap;
    public ComparisonMode Comparison
    {
        get => comparison;
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            comparison = value;
            if (IsSplit)
                ShowOriginal = false;
            Notify(); Notify(nameof(IsSplit)); Notify(nameof(IsHorizontalSplit)); Notify(nameof(IsVerticalSplit));
        }
    }
    public bool IsSplit => Comparison != ComparisonMode.Single;
    public bool IsHorizontalSplit => Comparison == ComparisonMode.Horizontal;
    public bool IsVerticalSplit => Comparison == ComparisonMode.Vertical;
    public RgbHistogram? Histogram => ShowOriginal ? originalHistogram : correctedHistogram ?? originalHistogram;
    public bool HasImage => original is not null;
    public bool IsEmpty => !HasImage;
    public bool CanEdit => HasImage && !IsBusy;
    public bool CanReview => CanEdit && sourcePath is not null;
    public bool CanOpen => !IsBusy;
    public bool CanExport => CanEdit && !IsSeeking && !IsPlaying;
    public bool IsVideo => video is not null;
    public bool CanScrub => IsVideo && !IsBusy;
    public bool CanPlay => CanScrub;
    public bool IsPlaying { get => playing; private set { playing = value; Notify(); Notify(nameof(PlaybackLabel)); Notify(nameof(CanExport)); } }
    public string PlaybackLabel => IsPlaying ? "Pause" : "Play";
    public bool IsSeeking { get => seeking; private set { seeking = value; Notify(); Notify(nameof(IsUpdating)); Notify(nameof(CanExport)); } }
    public bool IsExporting { get => exporting; private set { exporting = value; Notify(); } }
    public bool IsUpdating => IsRendering || IsSeeking;
    public double VideoDuration => video?.DurationSeconds ?? 0;
    public double VideoMaximum => video?.LastFrameSeconds ?? 0;
    public double VideoFrameStep => video is null ? 1 : 1 / video.FrameRate;
    public double FramePosition => framePosition;
    public double VideoPosition
    {
        get => videoPosition;
        set
        {
            if (!double.IsFinite(value))
                throw new ArgumentOutOfRangeException(nameof(value), "Video position must be finite.");
            if (!CanScrub)
                return;
            value = Math.Clamp(value, 0, VideoMaximum);
            if (Math.Abs(videoPosition - value) < 0.000001)
                return;
            resumeAfterSeek = IsPlaying;
            playbackCancellation?.Cancel();
            playbackCancellation = null;
            CancelPreview();
            videoPosition = value;
            Notify();
            QueueSeek();
        }
    }
    public string VideoTimeLabel => $"{TimeLabel(framePosition)} / {TimeLabel(VideoDuration)}";
    public string ExportLabel => IsVideo ? "Export video" : "Export photo";
    public string FileName => sourcePath is null ? "No media selected" : Path.GetFileName(sourcePath);
    public string ImageInfo
    {
        get
        {
            if (original is null)
                return "PHOTOS / VIDEOS";
            int width = video?.Width ?? original.Width, height = video?.Height ?? original.Height;
            if (rotationDegrees % 180 != 0)
                (width, height) = (height, width);
            return IsVideo
                ? $"{width:N0} x {height:N0} | {video!.FrameRate:0.##} fps | Drag left/right to scrub"
                : $"{width:N0} x {height:N0} preview | Full-resolution export";
        }
    }
    public string Status { get => status; private set { status = value; Notify(); } }
    public bool IsBusy { get => busy; private set { busy = value; Notify(); Notify(nameof(CanEdit)); Notify(nameof(CanReview)); Notify(nameof(CanOpen)); Notify(nameof(CanExport)); Notify(nameof(CanScrub)); Notify(nameof(CanPlay)); Notify(nameof(CanPrevious)); Notify(nameof(CanNext)); } }
    public bool IsRendering { get => rendering; private set { rendering = value; Notify(); Notify(nameof(IsUpdating)); } }
    public bool ShowOriginal { get => showOriginal; set { showOriginal = value; Notify(); Notify(nameof(Preview)); Notify(nameof(Histogram)); Notify(nameof(PreviewLabel)); } }
    public string PreviewLabel => ShowOriginal ? "ORIGINAL" : "CORRECTED";
    public int UnitIndex
    {
        get => feet ? 0 : 1;
        set
        {
            feet = value == 0;
            Notify(); Notify(nameof(Depth)); Notify(nameof(DepthLabel));
        }
    }
    public double Depth { get => feet ? DepthUnits.ToFeet(settings.DepthMeters) : settings.DepthMeters; set => Update(settings with { DepthMeters = Math.Clamp(feet ? DepthUnits.ToMeters(value) : value, 0, 60) }, nameof(Depth)); }
    public double DepthMeters { get => settings.DepthMeters; set => Update(settings with { DepthMeters = value }); }
    public string DepthLabel => $"{Depth:F1} {(feet ? "ft" : "m")}  /  {(feet ? settings.DepthMeters : DepthUnits.ToFeet(settings.DepthMeters)):F1} {(feet ? "m" : "ft")}";
    public int WaterIndex { get => (int)settings.Water; set => Update(settings with { Water = (WaterType)value }); }
    public double Strength { get => settings.Strength * 100; set => Update(settings with { Strength = value / 100 }); }
    public double Distance { get => settings.DistanceMeters; set => Update(settings with { DistanceMeters = value }); }
    public double ArtificialLight { get => settings.ArtificialLight * 100; set => Update(settings with { ArtificialLight = value / 100 }); }
    public double Warmth { get => settings.Warmth * 100; set => Update(settings with { Warmth = value / 100 }); }
    public double Tint { get => settings.Tint * 100; set => Update(settings with { Tint = value / 100 }); }
    public double Exposure { get => settings.Exposure; set => Update(settings with { Exposure = value }); }
    public double Contrast { get => settings.Contrast * 100; set => Update(settings with { Contrast = value / 100 }); }
    public double Saturation { get => settings.Saturation * 100; set => Update(settings with { Saturation = value / 100 }); }
    public double Dehaze { get => settings.Dehaze * 100; set => Update(settings with { Dehaze = value / 100 }); }
    public double RedGain { get => settings.RedGain * 100; set => Update(settings with { RedGain = value / 100 }); }
    public double GreenGain { get => settings.GreenGain * 100; set => Update(settings with { GreenGain = value / 100 }); }
    public double BlueGain { get => settings.BlueGain * 100; set => Update(settings with { BlueGain = value / 100 }); }
    public double RedLuminosity { get => settings.RedLuminosity * 100; set => Update(settings with { RedLuminosity = value / 100 }); }
    public double GreenLuminosity { get => settings.GreenLuminosity * 100; set => Update(settings with { GreenLuminosity = value / 100 }); }
    public double BlueLuminosity { get => settings.BlueLuminosity * 100; set => Update(settings with { BlueLuminosity = value / 100 }); }

    public async Task LoadAsync(string path)
    {
        if (!CanOpen || disposed)
            return;
        if (Directory.Exists(path))
        {
            await OpenFolderAsync(path);
            return;
        }
        if (await LoadMediaAsync(path))
        {
            thumbnailCancellation?.Cancel();
            selectedMediaIndex = -1;
            MediaItems.Clear();
            folderPath = null;
            NotifyFolder();
        }
    }

    public async Task OpenFolderAsync(string path)
    {
        if (!CanOpen || disposed)
            return;
        MediaItem[] items;
        IsBusy = true;
        try
        {
            items = await Task.Run(() => MediaItem.ReadFolder(path));
        }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            Status = $"Could not open folder: {ex.Message}";
            return;
        }
        finally { IsBusy = false; }
        if (disposed)
            return;
        thumbnailCancellation?.Cancel();
        folderPath = Path.GetFullPath(path);
        selectedMediaIndex = -1;
        MediaItems.Clear();
        foreach (var item in items)
            MediaItems.Add(item);
        NotifyFolder();
        if (items.Length == 0)
        {
            Status = "This folder contains no supported photos or videos.";
            return;
        }
        await SelectMediaAsync(0);
        if (!disposed)
            ThumbnailsLoaded = LoadThumbnailsAsync(items);
    }

    public async Task SelectMediaAsync(int index)
    {
        if (!CanOpen || disposed || index < 0 || index >= MediaItems.Count || index == selectedMediaIndex)
            return;
        if (await LoadMediaAsync(MediaItems[index].Path))
            selectedMediaIndex = index;
        NotifyFolder();
    }

    public Task MoveMediaAsync(int direction) => SelectMediaAsync(selectedMediaIndex + direction);

    public Task MoveMediaFromDragAsync(double horizontalDistance)
    {
        if (!double.IsFinite(horizontalDistance))
            throw new ArgumentOutOfRangeException(nameof(horizontalDistance));
        if (!HasFolder || Math.Abs(horizontalDistance) < 40)
            return Task.CompletedTask;
        return MoveMediaAsync(horizontalDistance > 0 ? 1 : -1);
    }

    private async Task LoadThumbnailsAsync(MediaItem[] items)
    {
        var cancellation = new CancellationTokenSource();
        thumbnailCancellation = cancellation;
        try
        {
            foreach (var item in items)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                try
                {
                    var bitmap = await Task.Run(async () =>
                    {
                        PhotoFrame frame;
                        if (item.IsVideo)
                        {
                            var info = await VideoService.ProbeAsync(item.Path, cancellation.Token);
                            double scale = Math.Min(1, 160.0 / Math.Max(info.Width, info.Height));
                            info = info with { Width = Math.Max(1, (int)(info.Width * scale)), Height = Math.Max(1, (int)(info.Height * scale)) };
                            frame = await VideoService.ReadFrameAsync(info, 0, true, cancellation.Token);
                        }
                        else
                            frame = PhotoService.Load(item.Path, true, 160);
                        return frame.ToBitmap();
                    }, cancellation.Token);
                    if (disposed || cancellation.IsCancellationRequested)
                        return;
                    item.Thumbnail = bitmap;
                }
                catch (Exception ex) when (IsPhotoError(ex)) { }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(thumbnailCancellation, cancellation))
                thumbnailCancellation = null;
            cancellation.Dispose();
        }
    }

    private void NotifyFolder()
    {
        Notify(nameof(SelectedMediaIndex)); Notify(nameof(HasFolder)); Notify(nameof(FolderLabel));
        Notify(nameof(MediaPositionLabel)); Notify(nameof(CanPrevious)); Notify(nameof(CanNext));
    }

    private async Task<bool> LoadMediaAsync(string path)
    {
        if (IsBusy || disposed)
            return false;
        PausePlayback();
        var cancellation = new CancellationTokenSource();
        loadCancellation = cancellation;
        IsBusy = true;
        CancelPreview();
        CancelSeek();
        bool loadingVideo = VideoService.IsVideo(path);
        bool loadedSuccessfully = false;
        Status = loadingVideo ? "Loading first video frame..." : "Loading photo...";
        var snapshot = settings;
        try
        {
            var loaded = await Task.Run(async () =>
            {
                VideoInfo? info = loadingVideo ? await VideoService.ProbeAsync(path, cancellation.Token) : null;
                var frame = info is null ? PhotoService.Load(path, preview: true)
                    : await VideoService.ReadFrameAsync(info, 0, preview: true, cancellation.Token);
                var corrected = PhotoService.Correct(frame, snapshot, cancellation.Token);
                string details = info is null ? PhotoService.ReadMetadata(path)
                    : $"{info.Width:N0} x {info.Height:N0} | {info.FrameRate:0.##} fps | {TimeLabel(info.DurationSeconds)}";
                details += $" | {Path.GetExtension(path).TrimStart('.').ToUpperInvariant()} | {new FileInfo(path).Length / 1048576.0:0.##} MB";
                return (Frame: frame, Histogram: RgbHistogram.Calculate(frame.Pixels, cancellation.Token), Video: info,
                    Corrected: corrected, CorrectedHistogram: RgbHistogram.Calculate(corrected.Pixels, cancellation.Token), Metadata: details);
            }, cancellation.Token);
            if (disposed)
                return false;
            original = loaded.Frame;
            originalBitmap = loaded.Frame.ToBitmap();
            originalHistogram = loaded.Histogram;
            correctedBitmap = loaded.Corrected.ToBitmap();
            correctedHistogram = loaded.CorrectedHistogram;
            metadata = loaded.Metadata;
            Notify(nameof(Metadata));
            video = loaded.Video;
            videoPosition = framePosition = 0;
            rotationDegrees = 0;
            Notify(nameof(RotationDegrees));
            sourcePath = Path.GetFullPath(path);
            Comparison = ComparisonMode.Vertical;
            Notify(nameof(HasImage)); Notify(nameof(IsEmpty)); Notify(nameof(FileName)); Notify(nameof(ImageInfo)); NotifyFrames();
            Notify(nameof(IsVideo)); Notify(nameof(CanScrub)); Notify(nameof(CanPlay)); Notify(nameof(ExportLabel));
            Notify(nameof(VideoDuration)); Notify(nameof(VideoMaximum)); Notify(nameof(VideoFrameStep));
            Notify(nameof(VideoPosition)); Notify(nameof(FramePosition)); Notify(nameof(VideoTimeLabel));
            Status = IsVideo ? "Video loaded. Playing your edits; pause or drag left/right to scrub."
                : "Photo loaded. Adjust depth to match your dive.";
            if (settings != snapshot)
                QueuePreview();
            loadedSuccessfully = true;
            return true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            Status = $"Could not open {(loadingVideo ? "video" : "photo")}: {ex.Message}";
        }
        finally
        {
            loadCancellation = null;
            cancellation.Dispose();
            IsBusy = false;
            if (loadedSuccessfully && CanPlay && !disposed)
                playbackTask = PlayAsync();
        }
        return false;
    }

    public async Task ExportAsync(string destination)
    {
        if (!CanExport || sourcePath is null || disposed)
            return;
        string source = sourcePath;
        var snapshot = settings;
        var sourceVideo = video;
        int rotation = rotationDegrees;
        var cancellation = new CancellationTokenSource();
        exportCancellation = cancellation;
        IsBusy = true;
        IsExporting = sourceVideo is not null;
        Status = sourceVideo is null ? "Exporting full-resolution photo..." : "Exporting corrected video... 0%";
        try
        {
            if (sourceVideo is null)
                await Task.Run(() => PhotoService.Export(source, destination, snapshot, cancellation.Token, rotation));
            else
            {
                var progress = new Progress<double>(value =>
                {
                    if (IsExporting && ReferenceEquals(exportCancellation, cancellation) && !cancellation.IsCancellationRequested)
                        Status = $"Exporting corrected video... {value:P0}";
                });
                await Task.Run(() => VideoService.ExportAsync(sourceVideo, destination, snapshot, progress, cancellation.Token, rotation));
            }
            Status = $"Saved {Path.GetFileName(destination)}. Original unchanged.";
        }
        catch (Exception ex) when (cancellation.IsCancellationRequested && (ex is OperationCanceledException || IsPhotoError(ex)))
        {
            Status = $"{(sourceVideo is null ? "Photo" : "Video")} export canceled. Original unchanged.";
        }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            Status = $"Could not export photo: {ex.Message}";
        }
        finally
        {
            exportCancellation = null;
            cancellation.Dispose();
            IsExporting = false;
            IsBusy = false;
        }
    }

    public void CancelExport()
    {
        exportCancellation?.Cancel();
        if (IsExporting)
            Status = "Canceling export...";
    }

    public async Task ReviewAsync(ReviewAction action)
    {
        if (!Enum.IsDefined(action))
            throw new ArgumentOutOfRangeException(nameof(action));
        if (!CanReview || sourcePath is null || disposed)
            return;
        string source = sourcePath;
        var snapshot = settings;
        var sourceVideo = video;
        int rotation = rotationDegrees;
        int index = selectedMediaIndex;
        string? savedPath = null;
        bool completed = false;
        using var cancellation = new CancellationTokenSource();
        exportCancellation = cancellation;
        IsBusy = true;
        PausePlayback();
        CancelPreview();
        CancelSeek();
        thumbnailCancellation?.Cancel();
        IsExporting = action == ReviewAction.KeepCorrected;
        Status = action switch
        {
            ReviewAction.Delete => "Moving original to the Recycle Bin...",
            ReviewAction.KeepAsIs => "Keeping original unchanged...",
            _ => "Saving full-resolution correction..."
        };
        try
        {
            await playbackTask;
            await ThumbnailsLoaded;
            cancellation.Token.ThrowIfCancellationRequested();
            if (action == ReviewAction.KeepCorrected)
            {
                string directory = Path.Combine(Path.GetDirectoryName(source)!, "color_corrected");
                Directory.CreateDirectory(directory);
                string extension = sourceVideo is not null ? ".mp4"
                    : Path.GetExtension(source).ToLowerInvariant() is ".jpg" or ".jpeg" ? ".jpg" : ".png";
                string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + extension);
                try
                {
                    if (sourceVideo is null)
                        await Task.Run(() => PhotoService.Export(source, temporary, snapshot, cancellation.Token, rotation));
                    else
                    {
                        var progress = new Progress<double>(value =>
                        {
                            if (!disposed && ReferenceEquals(exportCancellation, cancellation) && !cancellation.IsCancellationRequested)
                                Status = $"Saving corrected video... {value:P0}";
                        });
                        await Task.Run(() => VideoService.ExportAsync(sourceVideo, temporary, snapshot, progress, cancellation.Token, rotation));
                    }
                    cancellation.Token.ThrowIfCancellationRequested();
                    string stem = Path.GetFileNameWithoutExtension(source);
                    for (int suffix = 0; ; suffix++)
                    {
                        string destination = Path.Combine(directory, stem + (suffix == 0 ? "" : $" ({suffix})") + extension);
                        try
                        {
                            File.Move(temporary, destination, overwrite: false);
                            savedPath = destination;
                            break;
                        }
                        catch (IOException) when (File.Exists(destination) || Directory.Exists(destination)) { }
                    }
                }
                finally
                {
                    if (File.Exists(temporary))
                        File.Delete(temporary);
                }
            }
            cancellation.Token.ThrowIfCancellationRequested();
            if (action != ReviewAction.KeepAsIs)
                await recycleFile(source);
            completed = true;
            selectedMediaIndex = -1;
            if (index >= 0 && index < MediaItems.Count)
                MediaItems.RemoveAt(index);
            ClearMedia();
            NotifyFolder();
        }
        catch (Exception ex) when (cancellation.IsCancellationRequested && (ex is OperationCanceledException || IsPhotoError(ex)))
        {
            Status = savedPath is null ? "Review canceled. Original kept."
                : $"Correction saved to {savedPath}. Review canceled; original kept.";
        }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            Status = savedPath is null ? $"Could not complete review. Original kept: {ex.Message}"
                : $"Correction saved to {savedPath}, but original could not be recycled: {ex.Message}";
        }
        finally
        {
            exportCancellation = null;
            IsExporting = false;
            IsBusy = false;
        }
        if (!completed || disposed)
            return;
        string result = action switch
        {
            ReviewAction.Delete => "Original moved to the Recycle Bin.",
            ReviewAction.KeepAsIs => "Original kept unchanged.",
            _ => $"Saved {savedPath}. Original moved to the Recycle Bin."
        };
        if (MediaItems.Count > 0)
        {
            await SelectMediaAsync(Math.Clamp(index, 0, MediaItems.Count - 1));
            if (selectedMediaIndex < 0)
                result += $" {Status}";
            ThumbnailsLoaded = LoadThumbnailsAsync(MediaItems.Where(item => item.Thumbnail is null).ToArray());
        }
        Status = result;
    }

    private void ClearMedia()
    {
        original = null;
        originalBitmap = correctedBitmap = null;
        originalHistogram = correctedHistogram = null;
        video = null;
        sourcePath = null;
        metadata = "";
        videoPosition = framePosition = 0;
        rotationDegrees = 0;
        Notify(string.Empty);
    }

    public void ScrubFromDrag(double startSeconds, double horizontalFraction)
        => VideoPosition = startSeconds + horizontalFraction * VideoDuration;

    public void ToggleOriginal()
    {
        Comparison = ComparisonMode.Single;
        ShowOriginal = !ShowOriginal;
    }

    public void TogglePlayback()
    {
        if (IsPlaying)
            PausePlayback();
        else
            StartPlayback();
    }

    public void StartPlayback()
    {
        if (!IsPlaying && CanPlay && !disposed)
            playbackTask = PlayAsync();
    }

    public void PausePlayback()
    {
        bool wasPlaying = IsPlaying;
        bool waitingForSeek = resumeAfterSeek;
        resumeAfterSeek = false;
        playbackCancellation?.Cancel();
        playbackCancellation = null;
        IsPlaying = false;
        if (!wasPlaying || waitingForSeek)
            return;
        videoPosition = framePosition;
        Notify(nameof(VideoPosition));
        if (!IsBusy && !disposed)
        {
            if (video is not null && original is not null && (original.Width, original.Height) != video.PreviewSize)
                QueueSeek();
            else
                QueuePreview();
        }
    }

    private async Task PlayAsync()
    {
        if (video is null)
            return;
        CancelSeek();
        CancelPreview();
        var sourceVideo = video;
        double start = videoPosition >= VideoMaximum ? 0 : videoPosition;
        var cancellation = new CancellationTokenSource();
        playbackCancellation = cancellation;
        IsPlaying = true;
        var clock = new Stopwatch();
        try
        {
            while (true)
            {
                clock.Reset();
                await foreach (var (frame, position) in VideoService.ReadPlaybackAsync(sourceVideo, start, cancellation.Token))
                {
                    if (!clock.IsRunning)
                        clock.Start();
                    double delay = position - start - clock.Elapsed.TotalSeconds;
                    if (delay < -1 / sourceVideo.PlaybackRate && position < sourceVideo.LastFrameSeconds)
                        continue;
                    if (delay > 0)
                        await Task.Delay(TimeSpan.FromSeconds(delay), cancellation.Token);
                    var snapshot = settings;
                    var result = await Task.Run(() =>
                    {
                        var corrected = PhotoService.Correct(frame, snapshot, cancellation.Token);
                        return (Original: frame.ToBitmap(), Corrected: corrected.ToBitmap(),
                            OriginalHistogram: RgbHistogram.Calculate(frame.Pixels, cancellation.Token),
                            CorrectedHistogram: RgbHistogram.Calculate(corrected.Pixels, cancellation.Token));
                    }, cancellation.Token);
                    if (cancellation.IsCancellationRequested || disposed)
                        return;
                    original = frame;
                    originalBitmap = result.Original;
                    correctedBitmap = result.Corrected;
                    originalHistogram = result.OriginalHistogram;
                    correctedHistogram = result.CorrectedHistogram;
                    videoPosition = framePosition = position;
                    Notify(nameof(VideoPosition)); Notify(nameof(FramePosition)); Notify(nameof(VideoTimeLabel));
                    NotifyFrames();
                }
                double remaining = sourceVideo.DurationSeconds - start - clock.Elapsed.TotalSeconds;
                if (remaining > 0)
                    await Task.Delay(TimeSpan.FromSeconds(remaining), cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                start = 0;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (cancellation.IsCancellationRequested && IsPhotoError(ex)) { }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            if (!disposed)
                Status = $"Could not play video: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(playbackCancellation, cancellation))
            {
                playbackCancellation = null;
                IsPlaying = false;
                if (!IsBusy && !disposed)
                {
                    if (original is not null && (original.Width, original.Height) != sourceVideo.PreviewSize)
                    {
                        videoPosition = framePosition;
                        Notify(nameof(VideoPosition));
                        QueueSeek();
                    }
                    else
                        QueuePreview();
                }
            }
            cancellation.Dispose();
        }
    }

    public void Reset()
    {
        settings = new();
        rotationDegrees = 0;
        Notify(string.Empty);
        QueuePreview();
    }

    public void RotateLeft() => Rotate(-90);
    public void RotateRight() => Rotate(90);

    private void Rotate(int degrees)
    {
        if (!CanEdit || disposed)
            return;
        rotationDegrees = (rotationDegrees + degrees + 360) % 360;
        Notify(nameof(RotationDegrees));
        Notify(nameof(ImageInfo));
    }

    private void Update(CorrectionSettings next, [CallerMemberName] string name = "")
    {
        next.Validate();
        if (settings == next)
            return;
        settings = next;
        Notify(name);
        if (name is nameof(Depth) or nameof(DepthMeters))
        {
            Notify(nameof(DepthLabel));
            Notify(name == nameof(Depth) ? nameof(DepthMeters) : nameof(Depth));
        }
        QueuePreview();
    }

    private async void QueuePreview()
    {
        if (original is null || disposed || IsPlaying)
            return;
        previewPending = true;
        if (previewCancellation is not null)
            return;
        var cancellation = new CancellationTokenSource();
        previewCancellation = cancellation;
        IsRendering = true;
        try
        {
            while (previewPending)
            {
                // Coalesce rapid edits, but let in-flight frames finish so a continuous
                // slider drag still produces updates instead of repeatedly canceling work.
                await Task.Delay(50, cancellation.Token);
                previewPending = false;
                var frame = original;
                var snapshot = settings;
                var corrected = await Task.Run(() =>
                {
                    var result = PhotoService.Correct(frame, snapshot, cancellation.Token);
                    return (Frame: result, Histogram: RgbHistogram.Calculate(result.Pixels, cancellation.Token));
                }, cancellation.Token);
                if (cancellation.IsCancellationRequested || disposed)
                    return;
                correctedBitmap = corrected.Frame.ToBitmap();
                correctedHistogram = corrected.Histogram;
                NotifyFrames();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            if (!cancellation.IsCancellationRequested && !disposed)
                Status = $"Preview failed: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(previewCancellation, cancellation))
            {
                previewCancellation = null;
                IsRendering = false;
            }
            cancellation.Dispose();
        }
    }

    private async void QueueSeek()
    {
        if (video is null || disposed)
            return;
        seekPending = true;
        if (seekCancellation is not null)
            return;
        var cancellation = new CancellationTokenSource();
        seekCancellation = cancellation;
        var sourceVideo = video;
        IsSeeking = true;
        bool succeeded = false;
        try
        {
            while (seekPending)
            {
                succeeded = false;
                await Task.Delay(50, cancellation.Token);
                seekPending = false;
                double position = videoPosition;
                var snapshot = settings;
                var result = await Task.Run(async () =>
                {
                    var source = await VideoService.ReadFrameAsync(sourceVideo, position, true, cancellation.Token);
                    var corrected = PhotoService.Correct(source, snapshot, cancellation.Token);
                    return (Source: source, Corrected: corrected,
                        OriginalHistogram: RgbHistogram.Calculate(source.Pixels, cancellation.Token),
                        CorrectedHistogram: RgbHistogram.Calculate(corrected.Pixels, cancellation.Token));
                }, cancellation.Token);
                if (cancellation.IsCancellationRequested || disposed)
                    return;
                if (Math.Abs(position - videoPosition) > 0.000001)
                {
                    seekPending = true;
                    continue;
                }
                CancelPreview();
                original = result.Source;
                originalBitmap = result.Source.ToBitmap();
                correctedBitmap = result.Corrected.ToBitmap();
                originalHistogram = result.OriginalHistogram;
                correctedHistogram = result.CorrectedHistogram;
                framePosition = position;
                NotifyFrames();
                Notify(nameof(FramePosition)); Notify(nameof(VideoTimeLabel));
                if (snapshot != settings)
                    QueuePreview();
                succeeded = true;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            if (!cancellation.IsCancellationRequested && !disposed)
                Status = $"Could not seek video: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(seekCancellation, cancellation))
            {
                seekCancellation = null;
                IsSeeking = false;
                if (resumeAfterSeek)
                {
                    resumeAfterSeek = false;
                    if (succeeded && !cancellation.IsCancellationRequested && !disposed && CanPlay)
                        playbackTask = PlayAsync();
                    else
                        IsPlaying = false;
                }
            }
            cancellation.Dispose();
        }
    }

    private void CancelSeek()
    {
        seekCancellation?.Cancel();
        seekCancellation = null;
        seekPending = false;
        resumeAfterSeek = false;
        IsSeeking = false;
    }

    private void CancelPreview()
    {
        previewCancellation?.Cancel();
        previewCancellation = null;
        previewPending = false;
        IsRendering = false;
    }

    private static bool IsPhotoError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException
        or NotSupportedException or System.Runtime.InteropServices.COMException or ArgumentException
        or InvalidOperationException or FormatException or JsonException or OverflowException
        or System.ComponentModel.Win32Exception or System.Security.SecurityException;

    private static string TimeLabel(double seconds) => TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss\.fff");

    private void NotifyFrames()
    {
        Notify(nameof(Preview)); Notify(nameof(OriginalPreview)); Notify(nameof(EditedPreview)); Notify(nameof(Histogram));
    }

    private void Notify([CallerMemberName] string name = "") => PropertyChanged?.Invoke(this, new(name));

    public void Dispose()
    {
        disposed = true;
        PausePlayback();
        CancelPreview();
        CancelSeek();
        loadCancellation?.Cancel();
        exportCancellation?.Cancel();
        thumbnailCancellation?.Cancel();
    }
}
