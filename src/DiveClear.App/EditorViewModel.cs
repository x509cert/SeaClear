using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DiveClear.Core;

namespace DiveClear.App;

public enum ComparisonMode { Single, Vertical, Slider }
public enum ReviewAction { Delete, KeepAsIs, KeepCorrected }

public sealed partial class EditorViewModel : INotifyPropertyChanged, IDisposable
{
    private CorrectionSettings settings = CorrectionSettings.Neutral;
    private CorrectionSettings loadedCorrection = CorrectionSettings.Neutral;
    private string startingCorrectionLabel = "";
    private sealed class KeyframeCollection : ObservableCollection<CorrectionKeyframe>
    {
        internal void ReplaceAll(CorrectionKeyframe[] keys)
        {
            CheckReentrancy();
            Items.Clear();
            foreach (var key in keys)
                Items.Add(key);
            OnPropertyChanged(new(nameof(Count)));
            OnPropertyChanged(new("Item[]"));
            OnCollectionChanged(new(System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
        }
    }

    private readonly KeyframeCollection correctionKeyframes = [];
    private CorrectionTimeline? correctionTimeline;
    private bool updatingCorrectionKeyframes;
    private bool showKeyframeOptions;
    private PhotoFrame? original;
    private int sourcePixelWidth;
    private int sourcePixelHeight;
    private WriteableBitmap? originalBitmap;
    private WriteableBitmap? correctedBitmap;
    private RgbHistogram? originalHistogram;
    private RgbHistogram? correctedHistogram;
    private long previewVersion;
    private int scopeIndex;
    private bool scopesVisible = true;
    private int histogramCalculations;
    private int imageChangeCalculations;
    private bool mainPreviewCovered;
    private bool? fullscreenOriginal;
    private bool originalBitmapStale;
    private long originalVersion;
    private CancellationTokenSource? previewCancellation;
    private bool previewPending;
    private VideoInfo? video;
    private CancellationTokenSource? seekCancellation;
    private CancellationTokenSource? loadCancellation;
    private CancellationTokenSource? exportCancellation;
    private CancellationTokenSource? autoRgbCancellation;
    private CancellationTokenSource? analysisCancellation;
    private CancellationTokenSource? llmPromptCancellation;
    private CancellationTokenSource? playbackCancellation;
    private Task playbackTask = Task.CompletedTask;
    private readonly Func<string, Task<string?>> recycleFile;
    private bool playing;
    private bool fullscreenVideoResolution;
    private int fullscreenEdgeLimit;
    private int rotationDegrees;
    private ComparisonMode comparison;
    private bool seekPending;
    // True while the displayed video frame is a scrub-strip frame or nearby keyframe shown during scrubbing, not the frame at the position.
    private bool approximateFrame;
    private bool resumeAfterSeek;
    private bool seeking;
    private bool exporting;
    private double videoPosition;
    private double framePosition;
    private string? sourcePath;
    private bool feet = true;
    private bool showOriginal;
    private bool showPixelInspector = true;
    private bool linkRgbGains;
    private bool paradeOutlineEnabled = true;
    private bool linkRgbLuminosity;
    private bool pickingNeutral;
    private bool busy;
    private bool rendering;
    private bool disposed;
    private bool useDirectXExport = true;
    private bool useHardwareEncoding = true;
    private VideoExportFormat exportFormat = VideoExportFormat.H264;
    private VideoExportResolution exportResolution = VideoExportResolution.Original;
    private VideoFadeSettings exportFade = new();
    private string exportDetails = "";
    private string exportBackend = "";
    private string exportElapsed = "";
    private readonly Stopwatch exportClock = new();
    private DispatcherTimer? exportTimer;
    private VideoExportPhase? exportPhase;
    private TimeSpan exportPhaseStarted;
    private double exportFraction;
    private bool exportProgressUnknown;
    private CancellationTokenSource? thumbnailCancellation;
    // Undo can hold both the source and its corrected copy while other thumbnails load.
    private readonly Dictionary<string, Task> thumbnailReads = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> thumbnailBlockedPaths = new(StringComparer.OrdinalIgnoreCase);
    private string metadata = "";
    private string? folderPath;
    private readonly List<MediaItem> folderItems = [];
    private bool showPhotos = true;
    private bool showProcessed;
    private bool showVideos = true;
    private int selectedMediaIndex = -1;
    private bool folderHadItems;
    private int folderSavedCount;
    private int folderKeptCount;
    private int folderRecycledCount;
    private string status = "Open a photo or video to begin. Your original stays untouched.";

    public EditorViewModel(Func<string, Task>? recycleFile = null)
    {
        this.recycleFile = recycleFile is null ? RecycleBinService.MoveTrackedAsync : async path =>
        {
            await recycleFile(path);
            return null;
        };
        CorrectionKeyframes = new(correctionKeyframes);
        YouTubeQueue = new(ActivityLog);
        ActivityLog.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(FileActivityLog.HasPublishableVideo))
            {
                Notify(nameof(ShowYouTubeBarButton));
                NotifyFolderComplete();
            }
        };
        YouTubeQueue.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(YouTubeUploadQueue.HasJobs) or nameof(YouTubeUploadQueue.DraftCount)
                or nameof(YouTubeUploadQueue.ActiveCount) or nameof(YouTubeUploadQueue.HasActiveUploads))
            {
                Notify(nameof(ShowYouTubeBarButton));
                NotifyFolderComplete();
            }
            if (args.PropertyName == nameof(YouTubeUploadQueue.HasCredentials))
                Notify(nameof(ShowKeepAsIsYouTube));
        };
        SubscribeToStars();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? AutoRgbApplied;
    public ObservableCollection<MediaItem> MediaItems { get; } = [];
    public ReadOnlyObservableCollection<CorrectionKeyframe> CorrectionKeyframes { get; }
    internal bool ShowPixelInspector
    {
        get => showPixelInspector;
        set
        {
            if (showPixelInspector == value)
                return;
            showPixelInspector = value;
            Notify();
        }
    }

    public bool ShowKeyframeOptions
    {
        get => showKeyframeOptions;
        set
        {
            if (showKeyframeOptions == value)
                return;
            showKeyframeOptions = value;
            Notify();
        }
    }

    public bool CanSetCorrectionKeyframe => CanEdit && IsVideo && !IsPlaying && !IsSeeking;
    public bool CanRemoveCorrectionKeyframe => CanSetCorrectionKeyframe && KeyframeAtCurrentPosition() >= 0;
    public bool CanAnalyzeClip => CanEdit && IsVideo && !IsSeeking;
    public bool IsAnalyzingClip => analysisCancellation is not null;
    public bool CanGatherLlmPrompt => CanEdit && !IsSeeking && sourcePath is not null;
    public bool CanRebalancePhoto => CanEdit && !IsVideo && sourcePath is not null;
    public bool IsGatheringLlmPrompt => llmPromptCancellation is not null;
    /// <summary>The LLM prompt button gathers a prompt or, while one is being gathered, cancels it.</summary>
    public bool CanToggleLlmPrompt => IsGatheringLlmPrompt || CanGatherLlmPrompt;
    public string LlmPromptLabel => IsGatheringLlmPrompt ? "Cancel prompt" : "Restoration Advice";
    public bool ShowPhotos { get => showPhotos; set => UpdateMediaFilters(value, showVideos, showProcessed); }
    public bool ShowVideos { get => showVideos; set => UpdateMediaFilters(showPhotos, value, showProcessed); }
    public bool ShowProcessed { get => showProcessed; set => UpdateMediaFilters(showPhotos, showVideos, value); }
    internal bool IsRefreshingMediaItems { get; private set; }
    public Task ThumbnailsLoaded { get; private set; } = Task.CompletedTask;
    internal PlaybackDiagnostics PlaybackDiagnostics { get; } = new();
    public int SelectedMediaIndex => selectedMediaIndex;
    public bool HasFolder => folderPath is not null;
    public bool CanViewBlurryPhotos => HasFolder && CanOpen && folderItems.Any(item => !item.IsVideo && !item.IsProcessed);
    internal string? FolderPath => folderPath;
    public string FolderLabel => !HasFolder ? "" : MediaItems.Count == folderItems.Count
        ? $"{folderPath} | {MediaItems.Count} items"
        : $"{folderPath} | {MediaItems.Count} of {folderItems.Count} items";
    public string MediaPositionLabel => HasFolder ? $"{selectedMediaIndex + 1} / {MediaItems.Count}" : "";
    public bool CanFirst => CanOpen && MediaItems.Count > 0 && selectedMediaIndex != 0;
    public bool CanPrevious => CanOpen && selectedMediaIndex > 0;
    public bool CanNext => CanOpen && selectedMediaIndex < MediaItems.Count - 1;
    public string Metadata => metadata;
    public string? SourcePath => sourcePath;
    public FileActivityLog ActivityLog { get; } = new();
    public YouTubeUploadQueue YouTubeQueue { get; }
    public bool ShowKeepAsIsYouTube => IsVideo && YouTubeQueue.HasCredentials;
    public bool ShowYouTubeBarButton => ActivityLog.HasPublishableVideo || YouTubeQueue.HasJobs;
    public string WorkingFolder => sourcePath is null ? folderPath ?? "" : Path.GetDirectoryName(sourcePath) ?? "";
    public bool UseDirectXExport { get => useDirectXExport; set { if (CanOpen) { useDirectXExport = value; Notify(); } } }
    public bool UseHardwareEncoding { get => useHardwareEncoding; set { if (CanOpen) { useHardwareEncoding = value; Notify(); } } }
    public VideoExportFormat ExportFormat
    {
        get => exportFormat;
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            if (!CanOpen)
                return;
            exportFormat = value;
            Notify(); Notify(nameof(ExportFormatDescription));
        }
    }
    public string ExportFormatDescription => ExportFormat == VideoExportFormat.Lossless
        ? "Archival: lossless RGB at selected size + PCM audio. Very large files; limited player compatibility."
        : "High-quality compressed video + AAC audio. Source frame rate retained; some compression loss.";
    public VideoExportResolution ExportResolution
    {
        get => exportResolution;
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            if (!CanOpen)
                return;
            exportResolution = value;
            Notify();
        }
    }
    public VideoFadeSettings ExportFade
    {
        get => exportFade;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!VideoFade.IsValidSeconds(value.FadeInSeconds) || !VideoFade.IsValidSeconds(value.FadeOutSeconds))
                throw new ArgumentOutOfRangeException(nameof(value));
            if (!CanOpen)
                return;
            exportFade = value;
            Notify();
        }
    }
    public string ExportDetails { get => exportDetails; private set { exportDetails = value; Notify(); } }
    public string ExportBackend { get => exportBackend; private set { exportBackend = value; Notify(); } }
    public string ExportElapsed { get => exportElapsed; private set { exportElapsed = value; Notify(); } }
    public bool PreviouslyEditedBySeaClear { get; private set; }
    public string StartingCorrectionLabel => startingCorrectionLabel;
    public int RotationDegrees => rotationDegrees;
    public BitmapSource? Preview => ShowOriginal ? originalBitmap : correctedBitmap ?? originalBitmap;
    public BitmapSource? OriginalPreview => originalBitmap;
    /// <summary>Advances whenever the original preview's pixels change, so scopes can skip an original they already analyzed.</summary>
    public long OriginalVersion => originalVersion;
    public BitmapSource? EditedPreview => correctedBitmap ?? originalBitmap;
    internal VideoInfo? SourceVideo => video;
    public long PreviewVersion => previewVersion;
    public int ScopeIndex
    {
        get => scopeIndex;
        set
        {
            if (value is not (0 or 1))
                throw new ArgumentOutOfRangeException(nameof(value));
            if (scopeIndex == value)
                return;
            scopeIndex = value;
            RefreshShownOriginal();
            Notify(); Notify(nameof(IsParadeScope)); Notify(nameof(IsHistogramScope));
            Notify(nameof(VisibleHistogram)); Notify(nameof(CanOutlineOriginalParade)); Notify(nameof(ShowsOriginalParadeOutline));
        }
    }
    // Two-way toggle bindings for the scope selector; clearing one only follows the other being chosen.
    public bool IsParadeScope
    {
        get => scopeIndex == 0;
        set
        {
            if (value)
                ScopeIndex = 0;
        }
    }
    public bool IsHistogramScope
    {
        get => scopeIndex == 1;
        set
        {
            if (value)
                ScopeIndex = 1;
        }
    }
    internal int HistogramCalculations => histogramCalculations;
    internal int ImageChangeCalculations => imageChangeCalculations;
    // The playback frame behind the original preview; it stays current while uploads are skipped.
    internal PhotoFrame? OriginalFrame => original;
    internal bool ScopesVisible
    {
        get => scopesVisible;
        set
        {
            if (scopesVisible == value)
                return;
            scopesVisible = value;
            RefreshShownOriginal();
            Notify(nameof(VisibleHistogram));
        }
    }
    private bool IsHistogramActive => scopesVisible && scopeIndex == 1;
    // Set by the main window while a fullscreen window hides its previews and docked scopes.
    internal bool MainPreviewCovered
    {
        get => mainPreviewCovered;
        set
        {
            if (mainPreviewCovered == value)
                return;
            mainPreviewCovered = value;
            RefreshShownOriginal();
        }
    }
    // Side-by-side comparison can outline the original over the corrected RGB parade.
    public bool CanOutlineOriginalParade => IsSplit && scopeIndex == 0;
    // A view preference like the RGB links: it carries between media and survives Reset.
    public bool ParadeOutlineEnabled
    {
        get => paradeOutlineEnabled;
        set
        {
            if (paradeOutlineEnabled == value)
                return;
            paradeOutlineEnabled = value;
            RefreshShownOriginal();
            Notify(); Notify(nameof(ShowsOriginalParadeOutline));
        }
    }
    public bool ShowsOriginalParadeOutline => CanOutlineOriginalParade && paradeOutlineEnabled;
    // Playback uploads the original bitmap only while something can display it.
    private bool OriginalPreviewShown => fullscreenOriginal == true || (ShowOriginal && scopesVisible)
        || (ShowsOriginalParadeOutline && scopesVisible) || (!mainPreviewCovered && (ShowOriginal || IsSplit));

    // Null when no fullscreen window is open; otherwise whether it displays the original.
    internal void SetFullscreenOriginal(bool? showing)
    {
        fullscreenOriginal = showing;
        RefreshShownOriginal();
    }

    private void RefreshShownOriginal()
    {
        if (originalBitmapStale && OriginalPreviewShown)
            EnsureOriginalPreview();
    }

    private void EnsureOriginalPreview()
    {
        if (disposed || !originalBitmapStale || original is null)
            return;
        originalBitmapStale = false;
        UploadOriginal(original);
        NotifyFrames(updateHistogram: false);
    }

    // The only way pixels reach the original bitmap, so OriginalVersion never misses a change.
    private void UploadOriginal(PhotoFrame frame)
    {
        originalBitmap = frame.UpdateBitmap(originalBitmap);
        originalVersion++;
    }
    public ComparisonMode Comparison
    {
        get => comparison;
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            comparison = value;
            if (IsSliderSplit)
                IsEditingSubject = false;
            if (IsSplit)
                ShowOriginal = false;
            RefreshShownOriginal();
            Notify(); Notify(nameof(IsSplit)); Notify(nameof(IsVerticalSplit)); Notify(nameof(IsSliderSplit)); Notify(nameof(PreviewViewIndex));
            Notify(nameof(PreviewViewName));
            Notify(nameof(CanOutlineOriginalParade)); Notify(nameof(ShowsOriginalParadeOutline));
        }
    }
    public bool IsSplit => Comparison != ComparisonMode.Single;
    public bool IsVerticalSplit => Comparison == ComparisonMode.Vertical;
    public bool IsSliderSplit => Comparison == ComparisonMode.Slider;
    private static readonly string[] PreviewViewNames = ["Side by side", "Split slider", "Original", "Color corrected"];

    /// <summary>The comparison view, in the order the View button cycles through: side by side, split slider, original, corrected.</summary>
    public int PreviewViewIndex
    {
        get => IsVerticalSplit ? 0 : IsSliderSplit ? 1 : ShowOriginal ? 2 : 3;
        set
        {
            if (value == PreviewViewIndex || value is < 0 or > 3)
                return;
            Comparison = value switch { 0 => ComparisonMode.Vertical, 1 => ComparisonMode.Slider, _ => ComparisonMode.Single };
            if (Comparison == ComparisonMode.Single)
                ShowOriginal = value == 2;
        }
    }
    public string PreviewViewName => PreviewViewNames[PreviewViewIndex];
    public void CyclePreviewView() => PreviewViewIndex = (PreviewViewIndex + 1) % PreviewViewNames.Length;
    public RgbHistogram? Histogram
    {
        get
        {
            if (original is null)
                return null;
            if (ShowOriginal || displayedCorrection is null)
                return originalHistogram ??= CalculateHistogram(original.Pixels);
            return correctedHistogram ??= CalculateHistogram(displayedCorrection);
        }
    }
    public RgbHistogram? VisibleHistogram => IsHistogramActive ? Histogram : null;
    public bool HasImage => original is not null;
    public bool IsPreviewVisible => HasImage && loadCancellation is null;
    public bool IsEmpty => !HasImage;
    public bool IsFolderComplete => IsEmpty && folderHadItems && HasFolder && folderItems.All(item => item.IsProcessed);
    public bool IsWelcomeVisible => IsEmpty && !IsFolderComplete;
    public string FolderCompleteFolderName => string.IsNullOrEmpty(folderPath)
        ? ""
        : Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    public string FolderCompleteSummary
    {
        get
        {
            string summary = $"{folderSavedCount} edited · {folderKeptCount} kept original · {folderRecycledCount} recycled";
            if (HasBackgroundExports)
                summary += $" · Finishing {BackgroundExportCount} background video export{(BackgroundExportCount == 1 ? "" : "s")}...";
            return summary;
        }
    }
    public bool HasFolderCorrectedOutput => folderItems.Any(item => item.IsProcessed);
    public bool HasFolderCompleteYouTube => YouTubeQueue.DraftCount > 0 || YouTubeQueue.HasActiveUploads || ActivityLog.HasPublishableVideo;
    public string FolderCompleteYouTubeLabel => YouTubeQueue.DraftCount > 0
        ? $"Review & Upload to YouTube ({YouTubeQueue.DraftCount} draft{(YouTubeQueue.DraftCount == 1 ? "" : "s")})"
        : YouTubeQueue.HasActiveUploads
            ? $"View YouTube uploads ({YouTubeQueue.ActiveCount} active)"
            : "Post videos to YouTube";
    public bool CanEdit => HasImage && !IsBusy;
    public bool CanReview => CanEdit && sourcePath is not null;
    public bool CanOpen => !IsBusy;
    public bool CanExport => CanEdit && !IsSeeking && !IsPlaying;
    public bool CanSaveVideoStill => CanScrub && !IsSeeking;
    public bool CanAutoFitRgb => CanEdit && !IsSeeking;
    public bool IsVideo => video is not null;
    public bool CanScrub => IsVideo && !IsBusy;
    public bool CanPlay => CanScrub;
    public bool IsPlaying { get => playing; private set { playing = value; Notify(); Notify(nameof(PlaybackLabel)); Notify(nameof(CanExport)); NotifyKeyframeControls(); } }
    public string PlaybackLabel => IsPlaying ? "Stop" : "Play";
    public bool IsSeeking { get => seeking; private set { seeking = value; Notify(); Notify(nameof(IsUpdating)); Notify(nameof(CanExport)); Notify(nameof(CanAutoFitRgb)); NotifyKeyframeControls(); } }
    public bool IsExporting { get => exporting; private set { exporting = value; Notify(); Notify(nameof(IsVideoExporting)); } }
    public bool IsVideoExporting => IsExporting && IsVideo && !savingVideoStill;
    public double ExportProgressPercent => exportFraction * 100;
    public bool IsExportProgressIndeterminate => exportProgressUnknown || exportPhase == VideoExportPhase.Finalizing;
    public bool IsUpdating => IsRendering || IsSeeking;
    public double VideoDuration => video?.EditedDurationSeconds ?? 0;
    public double VideoSourceDuration => video?.DurationSeconds ?? 0;
    public double VideoSourceMaximum => Math.Max(0, VideoSourceDuration - VideoFrameStep);
    public double VideoMinimum => video?.TrimStartSeconds ?? 0;
    public double VideoMaximum => video?.LastFrameSeconds ?? 0;
    public double VideoTrimEnd => video?.EndSeconds ?? 0;
    public bool IsVideoTrimmed => video?.IsTrimmed == true;
    public string VideoTrimLabel => IsVideo
        ? $"Start {TimeSpan.FromSeconds(VideoMinimum):hh\\:mm\\:ss\\.fff}  End {TimeSpan.FromSeconds(VideoTrimEnd):hh\\:mm\\:ss\\.fff}  Keeping {TimeSpan.FromSeconds(VideoDuration):hh\\:mm\\:ss\\.fff}"
        : "";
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
            bool restartClip = IsVideoTrimmed && (value < VideoMinimum || value > VideoTrimEnd);
            double requested = value;
            value = restartClip ? VideoMinimum : SnapFramePosition(value);
            if (Math.Abs(videoPosition - value) < 0.000001)
            {
                if (requested != value)
                    Notify();
                if (restartClip)
                    StartPlayback();
                return;
            }
            resumeAfterSeek = IsPlaying || restartClip;
            playbackCancellation?.Cancel();
            playbackCancellation = null;
            SetTransport(0);
            CancelPreview();
            videoPosition = value;
            Notify();
            QueueSeek();
        }
    }
    public string VideoTimeLabel => $"{TimeLabel(framePosition)} / {TimeLabel(VideoSourceDuration)}";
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
    internal void ReportStatus(string message) => Status = message;
    private RgbImageChange imageChange = RgbImageChange.Empty;
    public RgbImageChange ImageChange
    {
        get => imageChange;
        private set
        {
            if (imageChange == value)
                return;
            imageChange = value;
            Notify();
            Notify(nameof(HasMissingRed));
        }
    }
    public bool HasMissingRed
    {
        get
        {
            double red = ImageChange.Red.Original;
            double dominant = Math.Max(ImageChange.Green.Original, ImageChange.Blue.Original);
            if (dominant < 10)
                return false;
            return red <= 1 || (dominant >= 25 && red <= 20 && red <= dominant * 0.12);
        }
    }
    public bool IsBusy { get => busy; private set { busy = value; if (value) IsPickingNeutral = false; Notify(); Notify(nameof(CanEdit)); Notify(nameof(CanReview)); Notify(nameof(CanOpen)); Notify(nameof(CanExport)); Notify(nameof(CanAutoFitRgb)); Notify(nameof(CanScrub)); Notify(nameof(CanPlay)); Notify(nameof(CanFirst)); Notify(nameof(CanPrevious)); Notify(nameof(CanNext)); Notify(nameof(CanPasteCorrection)); Notify(nameof(CanUndoReview)); Notify(nameof(CanViewBurst)); Notify(nameof(CanViewBlurryPhotos)); NotifyKeyframeControls(); if (!value) ShowExactFrame(); } }
    public bool IsRendering { get => rendering; private set { rendering = value; Notify(); Notify(nameof(IsUpdating)); Notify(nameof(CanPinReference)); } }
    public bool ShowOriginal { get => showOriginal; set { showOriginal = value; if (value) IsEditingSubject = false; RefreshShownOriginal(); Notify(); Notify(nameof(Preview)); Notify(nameof(Histogram)); Notify(nameof(VisibleHistogram)); Notify(nameof(PreviewLabel)); Notify(nameof(PreviewViewIndex)); Notify(nameof(PreviewViewName)); } }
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
    public int WaterIndex
    {
        get => (int)settings.Water;
        set
        {
            var previous = settings;
            Update(settings with { Water = (WaterType)value });
            if (previous.EffectiveRedSourceGreen != settings.EffectiveRedSourceGreen)
                Notify(nameof(RedSourceGreen));
        }
    }
    public double Strength { get => settings.Strength * 100; set => Update(settings with { Strength = value / 100 }); }
    public double RedReconstruction { get => settings.RedReconstruction * 100; set => Update(settings with { RedReconstruction = value / 100 }); }
    /// <summary>Depth, water type, distance, and dive light only feed Color recovery and Apply Red Filter.</summary>
    public bool DiveConditionsActive => IsDiveConditionsActive(settings);
    private static bool IsDiveConditionsActive(CorrectionSettings value) => value.Strength > 0 || value.RedReconstruction > 0;
    // Water type, red source, subject distance, and dive light have no controls; scene presets set them, and keyframes and the AI prompt carry them.
    public double RedSourceGreen
    {
        get => settings.EffectiveRedSourceGreen * 100;
        set
        {
            // A binding echo of the default must not pin it, or the source would stop following the water type.
            if (settings.RedSourceGreen is null && value == RedSourceGreen)
                return;
            Update(settings with { RedSourceGreen = value / 100 });
        }
    }
    public double Distance { get => settings.DistanceMeters; set => Update(settings with { DistanceMeters = value }); }
    public double ArtificialLight { get => settings.ArtificialLight * 100; set => Update(settings with { ArtificialLight = value / 100 }); }
    public double Warmth { get => settings.Warmth * 100; set => Update(settings with { Warmth = value / 100 }); }
    public double Tint { get => settings.Tint * 100; set => Update(settings with { Tint = value / 100 }); }
    public double Exposure { get => settings.Exposure; set => Update(settings with { Exposure = value }); }
    public double Contrast { get => settings.Contrast * 100; set => Update(settings with { Contrast = value / 100 }); }
    public double Saturation { get => settings.Saturation * 100; set => Update(settings with { Saturation = value / 100 }); }
    public double Dehaze { get => settings.Dehaze * 100; set => Update(settings with { Dehaze = value / 100 }); }
    public bool LinkRgbGains { get => linkRgbGains; set { linkRgbGains = value; Notify(); } }
    public bool LinkRgbLuminosity { get => linkRgbLuminosity; set { linkRgbLuminosity = value; Notify(); } }
    public double RedGain { get => settings.RedGain * 100; set => UpdateRgbChannel(0, value, luminosity: false); }
    public double GreenGain { get => settings.GreenGain * 100; set => UpdateRgbChannel(1, value, luminosity: false); }
    public double BlueGain { get => settings.BlueGain * 100; set => UpdateRgbChannel(2, value, luminosity: false); }
    public double RedLuminosity { get => settings.RedLuminosity * 100; set => UpdateRgbChannel(0, value, luminosity: true); }
    public double GreenLuminosity { get => settings.GreenLuminosity * 100; set => UpdateRgbChannel(1, value, luminosity: true); }
    public double BlueLuminosity { get => settings.BlueLuminosity * 100; set => UpdateRgbChannel(2, value, luminosity: true); }
    public bool ProtectHighlights { get => settings.ProtectHighlights; set => Update(settings with { ProtectHighlights = value }); }
    public bool KeepWaterBlue { get => settings.KeepWaterBlue; set => Update(settings with { KeepWaterBlue = value }); }
    /// <summary>The share of the finished correction shown, as a percentage; the rest is the original.</summary>
    public double Amount { get => settings.Amount * 100; set => Update(settings with { Amount = value / 100 }); }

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
            folderItems.Clear();
            folderPath = null;
            NotifyFolder();
        }
    }

    public Task OpenFolderAsync(string path, string? selectPath = null) =>
        LoadFolderAsync(path, selectPath, openAsSaved: false);

    internal Task<bool> OpenSavedPhotoAsync(string path) =>
        LoadFolderAsync(Path.GetDirectoryName(path)!, path, openAsSaved: true);

    private async Task<bool> LoadFolderAsync(string path, string? selectPath, bool openAsSaved)
    {
        if (!CanOpen || disposed)
            return false;
        MediaItem[] items;
        IsBusy = true;
        try
        {
            StarStore.Invalidate(path);
            items = await Task.Run(() => MediaItem.ReadFolder(path));
        }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            Status = $"Could not open folder: {ex.Message}";
            return false;
        }
        finally { IsBusy = false; }
        if (disposed)
            return false;
        if (!openAsSaved && items.Any(item => !IsBackgroundExportPending(item.Path) && MatchesFilters(item))
            && ConfirmMediaSwitch?.Invoke() == false)
            return false;
        if (openAsSaved)
        {
            // Only replace the current review list if the exact published copy can be opened.
            if (!items.Any(item => string.Equals(item.Path, selectPath, StringComparison.OrdinalIgnoreCase))
                || !await LoadMediaAsync(selectPath!, openAsSaved: true))
                return false;
            showPhotos = true;
            Notify(nameof(ShowPhotos));
            showProcessed = true;
            Notify(nameof(ShowProcessed));
        }
        thumbnailCancellation?.Cancel();
        if (!openAsSaved || !string.Equals(folderPath, path, StringComparison.OrdinalIgnoreCase))
            folderSavedCount = folderKeptCount = folderRecycledCount = 0;
        folderPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        folderItems.Clear();
        // Videos still exporting in the background stay out of the ribbon until they finish or fail.
        folderItems.AddRange(items.Where(item => !IsBackgroundExportPending(item.Path)));
        folderHadItems = folderItems.Count > 0;
        RefreshMediaItems(preserveSelection: openAsSaved);
        if (items.Length == 0)
        {
            Status = "This folder contains no supported photos or videos.";
            return false;
        }
        if (MediaItems.Count == 0)
        {
            Status = EmptyFilterMessage;
            return false;
        }
        if (openAsSaved)
            StartPreload(selectedMediaIndex + 1);
        else
        {
            int selectIndex = selectPath is null ? -1 : IndexOfMedia(Path.GetFullPath(selectPath));
            await SelectMediaAsync(Math.Max(selectIndex, 0), confirmSwitch: false);
        }
        if (!disposed)
        {
            ThumbnailsLoaded = LoadThumbnailsAsync(MediaItems.Where(item => item.Thumbnail is null).ToArray());
            FolderOpened?.Invoke(this, EventArgs.Empty);
        }
        return !disposed && selectedMediaIndex >= 0;
    }

    private string EmptyFilterMessage => !showProcessed && folderItems.Any(item => item.IsProcessed)
        ? "No matching files. Select Show processed to include reviewed files."
        : "No media match the Photos / Videos filters. The current preview is unchanged.";

    private bool MatchesFilters(MediaItem item) =>
        (showProcessed || !item.IsProcessed) && (item.IsVideo ? showVideos : showPhotos);

    private void UpdateMediaFilters(bool photos, bool videos, bool processed)
    {
        if (showPhotos == photos && showVideos == videos && showProcessed == processed)
            return;
        if (!CanOpen || disposed)
        {
            Notify(nameof(ShowPhotos)); Notify(nameof(ShowVideos)); Notify(nameof(ShowProcessed));
            return;
        }
        showPhotos = photos;
        showVideos = videos;
        showProcessed = processed;
        thumbnailCancellation?.Cancel();
        RefreshMediaItems();
        Notify(nameof(ShowPhotos)); Notify(nameof(ShowVideos)); Notify(nameof(ShowProcessed));
        if (HasFolder)
        {
            ThumbnailsLoaded = LoadThumbnailsAsync(MediaItems.Where(item => item.Thumbnail is null).ToArray());
            Status = MediaItems.Count == 0
                ? EmptyFilterMessage
                : $"{MediaItems.Count} matching media items. The current preview is unchanged.";
        }
    }

    private void RefreshMediaItems(bool preserveSelection = true)
    {
        IsRefreshingMediaItems = true;
        try
        {
            selectedMediaIndex = -1;
            MediaItems.Clear();
            foreach (var item in folderItems)
            {
                if (!MatchesFilters(item))
                    continue;
                MediaItems.Add(item);
                if (preserveSelection && string.Equals(item.Path, sourcePath, StringComparison.OrdinalIgnoreCase))
                    selectedMediaIndex = MediaItems.Count - 1;
            }
        }
        finally { IsRefreshingMediaItems = false; }
        NotifyFolder();
    }

    public Task SelectMediaAsync(int index) => SelectMediaAsync(index, confirmSwitch: true);

    private async Task SelectMediaAsync(int index, bool confirmSwitch)
    {
        if (!CanOpen || disposed || index < 0 || index >= MediaItems.Count || index == selectedMediaIndex)
            return;
        var selected = MediaItems[index];
        if (await LoadMediaAsync(selected.Path, confirmSwitch: confirmSwitch))
        {
            selectedMediaIndex = MediaItems.IndexOf(selected);
            StartPreload(selectedMediaIndex + 1);
        }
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
        var remaining = new HashSet<MediaItem>(items);
        int center = -1, size = -1, ahead = 0, behind = 0;
        int datesPending = 0, batchSize = 8;
        bool held = false;
        // Workers take items on the dispatcher; only decoding runs on the thread pool.
        using var videoSlots = new SemaphoreSlim(MaximumConcurrentVideoThumbnails);

        MediaItem? TakeNearest()
        {
            int current = Math.Max(SelectedMediaIndex, 0);
            if (center != current || size != MediaItems.Count)
            {
                size = MediaItems.Count;
                center = ahead = current;
                behind = current - 1;
            }
            while (remaining.Count > 0 && (ahead < size || behind >= 0))
            {
                // Walk outward once, favoring the next item on ties.
                int index = behind < 0 || (ahead < size && ahead - center <= center - behind)
                    ? ahead++ : behind--;
                var item = MediaItems[index];
                if (!remaining.Contains(item))
                    continue;
                if (thumbnailBlockedPaths.Contains(item.Path))
                {
                    held = true;
                    continue;
                }
                remaining.Remove(item);
                return item;
            }
            return null;
        }

        async Task WorkAsync()
        {
            while (!disposed && !cancellation.IsCancellationRequested && TakeNearest() is { } item)
            {
                Task? read = null;
                try
                {
                    var decoding = Task.Run(async () =>
                    {
                        if (!item.IsVideo)
                        {
                            var (photo, captured) = PhotoService.LoadThumbnail(item.Path, 160);
                            return (photo.ToBitmap(), captured, TrySuggestScene(photo, cancellation.Token)?.Scene);
                        }
                        await videoSlots.WaitAsync(cancellation.Token);
                        try
                        {
                            var frame = await VideoService.ReadThumbnailAsync(item.Path, cancellation.Token);
                            return (frame.ToBitmap(), (CaptureTime?)null, TrySuggestScene(frame, cancellation.Token)?.Scene);
                        }
                        finally
                        {
                            videoSlots.Release();
                        }
                    }, cancellation.Token);
                    // A canceled loader may still be reading the same file, so a hold waits for both reads.
                    thumbnailReads[item.Path] = read = thumbnailReads.TryGetValue(item.Path, out var earlier) && !earlier.IsCompleted
                        ? Task.WhenAll(earlier, decoding) : decoding;
                    var (bitmap, taken, scene) = await decoding;
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    if (disposed || cancellation.IsCancellationRequested)
                        return;
                    item.Thumbnail = bitmap;
                    item.SetScene(scene, fromPreview: false);
                    if (!item.IsVideo && !item.CaptureTimeRead)
                    {
                        item.CaptureTime = taken;
                        item.CaptureTimeRead = true;
                        // Show nearby bursts early, then amortize full-ribbon passes as the folder fills.
                        if (taken is not null && ++datesPending >= batchSize)
                        {
                            UpdateBursts();
                            datesPending = 0;
                            batchSize *= 2;
                        }
                    }
                }
                catch (Exception ex) when (IsPhotoError(ex)) { }
                finally
                {
                    if (read is not null && thumbnailReads.TryGetValue(item.Path, out var current) && ReferenceEquals(current, read))
                        thumbnailReads.Remove(item.Path);
                }
            }
        }

        try
        {
            int workers = Math.Min(items.Length, Math.Clamp(Environment.ProcessorCount / 2, 2, 4));
            var tasks = new Task[workers];
            for (int i = 0; i < workers; i++)
                tasks[i] = WorkAsync();
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally
        {
            bool finished = !cancellation.IsCancellationRequested;
            if (ReferenceEquals(thumbnailCancellation, cancellation))
            {
                thumbnailCancellation = null;
                if (!disposed && datesPending > 0)
                    UpdateBursts();
            }
            cancellation.Dispose();
            // Only a file that was held back can be left over. If its hold has ended and it is still listed, load it now.
            if (finished && held && remaining.Count > 0 && thumbnailBlockedPaths.Count == 0)
                EnsureThumbnailsLoading();
        }
    }

    private const int MaximumConcurrentVideoThumbnails = 2;

    /// <summary>
    /// Keeps thumbnail loading away from a file that is about to be moved or recycled: no new read opens it, and a read
    /// already in progress finishes first. The other thumbnails keep loading. Pair with <see cref="ReleaseThumbnail"/>.
    /// </summary>
    private async Task HoldThumbnailAsync(string path)
    {
        thumbnailBlockedPaths.Add(path);
        if (!thumbnailReads.TryGetValue(path, out var read))
            return;
        try
        {
            await read;
        }
        catch (Exception) { }
    }

    private void ReleaseThumbnail(string path) => thumbnailBlockedPaths.Remove(path);

    // Starts loading missing thumbnails unless a loader is already working through them.
    private void EnsureThumbnailsLoading()
    {
        if (disposed || thumbnailCancellation is { IsCancellationRequested: false })
            return;
        var missing = MediaItems.Where(item => item.Thumbnail is null).ToArray();
        if (missing.Length > 0)
            ThumbnailsLoaded = LoadThumbnailsAsync(missing);
    }

    private void NotifyFolder()
    {
        Notify(nameof(SelectedMediaIndex)); Notify(nameof(HasFolder)); Notify(nameof(FolderLabel));
        Notify(nameof(WorkingFolder)); Notify(nameof(CanViewBlurryPhotos));
        Notify(nameof(MediaPositionLabel)); Notify(nameof(CanFirst)); Notify(nameof(CanPrevious)); Notify(nameof(CanNext));
        NotifyFolderComplete();
        UpdateBursts();
    }

    private void NotifyFolderComplete()
    {
        Notify(nameof(IsFolderComplete));
        Notify(nameof(IsWelcomeVisible));
        Notify(nameof(FolderCompleteFolderName));
        Notify(nameof(FolderCompleteSummary));
        Notify(nameof(HasFolderCorrectedOutput));
        Notify(nameof(HasFolderCompleteYouTube));
        Notify(nameof(FolderCompleteYouTubeLabel));
    }

    private async Task<bool> LoadMediaAsync(string path, bool openAsSaved = false, bool confirmSwitch = true)
    {
        if (IsBusy || disposed)
            return false;
        if (IsBackgroundExportPending(path))
        {
            Status = $"{Path.GetFileName(path)} is still exporting in the background. It reopens here if that export fails or is canceled.";
            return false;
        }
        if (confirmSwitch && ConfirmMediaSwitch?.Invoke() == false)
            return false;
        openAsSaved |= AiPhotoCorrection.IsCopy(path);
        PausePlayback();
        var cancellation = new CancellationTokenSource();
        loadCancellation = cancellation;
        Notify(nameof(IsPreviewVisible));
        IsBusy = true;
        CancelPreview();
        CancelSeek();
        bool loadingVideo = VideoService.IsVideo(path);
        bool fullResolution = fullscreenVideoResolution;
        int edgeLimit = fullscreenEdgeLimit;
        bool loadedSuccessfully = false;
        // Carry forward replaces Auto RGB with the correction shown for the previous asset.
        CorrectionSettings? carried = carryCorrectionForward && hasLoadedMedia ? settings : null;
        var preloaded = TakePreload(path, fullResolution, edgeLimit);
        Status = loadingVideo ? "Loading first video frame..." : "Loading photo...";
        byte[]? correctedPixels = null;
        bool needOriginalHistogram = IsHistogramActive && ShowOriginal;
        bool needCorrectedHistogram = IsHistogramActive;
        try
        {
            var loaded = await Task.Run(async () =>
            {
                LoadedSource? source = null;
                if (preloaded is not null)
                {
                    try
                    {
                        source = await preloaded.WaitAsync(cancellation.Token);
                    }
                    catch (Exception) when (!cancellation.IsCancellationRequested)
                    {
                        // A failed or canceled preload falls back to a fresh read.
                    }
                }
                source ??= await ReadSourceAsync(path, fullResolution, edgeLimit, cancellation.Token);
                var frame = source.Frame;
                var fitted = openAsSaved ? CorrectionSettings.Neutral : carried ?? source.AutoSettings;
                correctedPixels = FrameBufferCache.Rent(frame.Pixels.Length);
                var corrected = PhotoService.CorrectInto(frame, correctedPixels, fitted, cancellation.Token);
                return (Frame: frame, Histogram: needOriginalHistogram ? CalculateHistogram(frame.Pixels, cancellation.Token) : null, source.Video,
                    Corrected: corrected, CorrectedHistogram: needCorrectedHistogram ? CalculateHistogram(corrected.Pixels, cancellation.Token) : null,
                    ImageChange: CalculateImageChange(frame.Pixels, corrected.Pixels, cancellation.Token), Settings: fitted, source.Metadata,
                    source.SourceWidth, source.SourceHeight, source.PreviouslyEditedBySeaClear, Scene: TrySuggestScene(frame, cancellation.Token));
            }, cancellation.Token);
            if (disposed)
                return false;
            hasLoadedMedia = true;
            approximateFrame = false;
            settings = loaded.Settings;
            Subject = null;
            IsEditingSubject = false;
            loadedCorrection = loaded.Settings;
            startingCorrectionLabel = openAsSaved ? "AI copy as saved" : carried is not null ? "Using previous item’s correction" : "Auto RGB applied";
            ClearCorrectionKeyframes();
            original = loaded.Frame;
            sourcePixelWidth = loaded.SourceWidth;
            sourcePixelHeight = loaded.SourceHeight;
            UploadOriginal(loaded.Frame);
            originalBitmapStale = false;
            originalHistogram = loaded.Histogram;
            UploadCorrected(loaded.Corrected, ref correctedPixels);
            correctedHistogram = loaded.CorrectedHistogram;
            ImageChange = loaded.ImageChange;
            metadata = loaded.Metadata;
            PreviouslyEditedBySeaClear = loaded.PreviouslyEditedBySeaClear;
            SetSceneSuggestion(loaded.Scene);
            FindFolderItem(path)?.SetScene(loaded.Scene?.Scene, fromPreview: true);
            Notify(nameof(Metadata));
            Notify(nameof(PreviouslyEditedBySeaClear));
            video = loaded.Video;
            StartScrubStrip();
            PlaybackDiagnostics.Reset();
            videoPosition = framePosition = 0;
            rotationDegrees = 0;
            ClearEditHistory();
            Notify(nameof(RotationDegrees));
            sourcePath = Path.GetFullPath(path);
            Comparison = HasPinnedReference && IsSliderSplit ? ComparisonMode.Slider
                : openAsSaved && !HasPinnedReference ? ComparisonMode.Single : ComparisonMode.Vertical;
            ShowOriginal = false;
            Notify(nameof(HasImage)); Notify(nameof(IsEmpty)); Notify(nameof(FileName)); Notify(nameof(WorkingFolder)); Notify(nameof(ImageInfo)); NotifyFrames();
            NotifyFolderComplete();
            Notify(nameof(IsVideo)); Notify(nameof(CanScrub)); Notify(nameof(CanPlay)); Notify(nameof(ExportLabel));
            Notify(nameof(VideoDuration)); Notify(nameof(VideoMinimum)); Notify(nameof(VideoMaximum)); Notify(nameof(VideoFrameStep));
            Notify(nameof(VideoSourceDuration)); Notify(nameof(VideoSourceMaximum)); Notify(nameof(VideoTrimEnd));
            Notify(nameof(IsVideoTrimmed)); Notify(nameof(VideoTrimLabel));
            Notify(nameof(VideoPosition)); Notify(nameof(FramePosition)); Notify(nameof(VideoTimeLabel));
            Notify(string.Empty);
            Status = openAsSaved ? "Opened the AI copy as saved." : carried is null ? AutoRgbStatus
                : "Carried the previous correction forward (Auto RGB skipped). Reset returns to neutral.";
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
            ReturnPreviewBuffer(correctedPixels);
            loadCancellation = null;
            cancellation.Dispose();
            Notify(nameof(IsPreviewVisible));
            IsBusy = false;
            if (loadedSuccessfully && !disposed)
            {
                if (!openAsSaved && carried is null)
                    AutoRgbApplied?.Invoke(this, EventArgs.Empty);
                if (CanPlay)
                    BeginPlayback();
            }
        }
        return false;
    }

    internal string ExportResolutionLabel
    {
        get
        {
            if (video is not null)
            {
                var size = VideoService.SizeForExport(video, ExportResolution);
                return $"{Math.Min(size.Width, size.Height)}p";
            }
            return "";
        }
    }

    internal string NextExportPath(string destination) => ExportFileNames.NextPath(destination, ExportResolutionLabel);

    public async Task ExportAsync(string destination)
    {
        await ExportCoreAsync(destination, versioned: false);
    }

    internal Task<SavedExport?> ExportVersionedAsync(string destination) => ExportCoreAsync(destination, versioned: true);

    private bool savingVideoStill;

    internal async Task SaveVideoStillAsync(Func<VideoInfo, int, bool?> chooseColorCorrected)
    {
        if (!CanSaveVideoStill || video is not { } sourceVideo || sourcePath is not { } source || disposed)
            return;
        double position = framePosition;
        var correction = settings;
        var subject = Subject;
        int rotation = rotationDegrees;
        bool wasPlaying = IsPlaying;
        PausePlayback();
        IsBusy = true;
        using var cancellation = new CancellationTokenSource();
        bool? corrected = null;
        try
        {
            corrected = chooseColorCorrected(sourceVideo, rotation);
            if (corrected is not bool applyCorrection)
                return;
            exportCancellation = cancellation;
            savingVideoStill = true;
            IsExporting = true;
            ExportDetails = "";
            StartExportTracking(isVideo: false);
            Status = "Saving full-resolution video still...";
            string directory = Path.GetDirectoryName(source)!;
            var token = cancellation.Token;
            var result = await Task.Run(async () =>
            {
                var frame = await VideoService.ReadFrameAsync(sourceVideo, position, preview: false, token);
                if (applyCorrection)
                    frame = PhotoService.Correct(frame, correction, token, subject);
                var bitmap = frame.ToBitmap(applyCorrection ? rotation : 0);
                var thumbnail = FileActivityLog.Snapshot(bitmap, 0);
                string temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
                try
                {
                    using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                        PhotoService.EncodeFrame(bitmap, stream, ".png", edited: applyCorrection);
                    token.ThrowIfCancellationRequested();
                    string saved = ExportFileNames.Publish(temporary, Path.ChangeExtension(source, ".png"), "",
                        applyCorrection ? "corrected" : "original");
                    return (saved, thumbnail);
                }
                finally { File.Delete(temporary); }
            }, token);
            ActivityLog.Record(FileActivityKind.SavedStill, result.saved, source, result.thumbnail);
            TrackPublishedFile(result.saved);
            FileActionConfirmation = Status = $"Saved still to {result.saved}";
        }
        catch (Exception ex) when (cancellation.IsCancellationRequested && (ex is OperationCanceledException || IsPhotoError(ex)))
        {
            Status = "Still export canceled.";
        }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            Status = $"Could not save video still: {ex.Message}";
        }
        finally
        {
            exportCancellation = null;
            IsExporting = false;
            savingVideoStill = false;
            IsBusy = false;
            if (corrected is null && wasPlaying)
                StartPlayback();
        }
    }

    private VideoExportOptions CreateVideoExportOptions()
        => new(UseDirectXExport, UseHardwareEncoding, ExportFormat, ExportResolution)
        {
            Corrections = correctionTimeline,
            Subject = Subject,
            FadeInSeconds = exportFade.InSeconds,
            FadeOutSeconds = exportFade.OutSeconds
        };

    private async Task<SavedExport?> ExportCoreAsync(string destination, bool versioned)
    {
        if (!(versioned ? CanReview : CanExport) || sourcePath is null || disposed)
            return null;
        string source = sourcePath;
        string resolution = ExportResolutionLabel;
        string renderDestination = destination;
        var editToExport = CaptureEditState();
        var snapshot = settings;
        var sourceVideo = video;
        int rotation = rotationDegrees;
        var exportOptions = CreateVideoExportOptions();
        var thumbnail = FileActivityLog.Snapshot(EditedPreview, rotation);
        var cancellation = new CancellationTokenSource();
        exportCancellation = cancellation;
        IsBusy = true;
        IsExporting = true;
        ExportDetails = "";
        StartExportTracking(sourceVideo is not null);
        Status = sourceVideo is null ? "Exporting full-resolution photo..." : "Rendering corrected video... 0%";
        try
        {
            if (versioned)
            {
                PausePlayback();
                CancelPreview();
                CancelSeek();
                await playbackTask;
                string directory = Path.GetDirectoryName(Path.GetFullPath(destination))!;
                Directory.CreateDirectory(directory);
                renderDestination = Path.Combine(directory, Guid.NewGuid().ToString("N") + Path.GetExtension(destination));
            }
            if (sourceVideo is null)
                await Task.Run(() => PhotoService.Export(source, renderDestination, snapshot, cancellation.Token, rotation, editToExport.Subject));
            else
            {
                var progress = ExportProgress(cancellation);
                var stage = ExportStage(cancellation);
                await Task.Run(() => VideoService.ExportAsync(sourceVideo, renderDestination, snapshot, token: cancellation.Token,
                    rotationDegrees: rotation, options: exportOptions, stage: stage, statusProgress: progress));
            }
            cancellation.Token.ThrowIfCancellationRequested();
            if (versioned)
            {
                destination = ExportFileNames.Publish(renderDestination, destination, resolution);
                TrackPublishedFile(destination);
            }
            exportedEdit = editToExport;
            ActivityLog.Record(FileActivityKind.SavedEdit, destination, source, thumbnail);
            Status = $"{SavedFileStatus(destination)} Original unchanged.";
            return new SavedExport(source, destination);
        }
        catch (Exception ex) when (cancellation.IsCancellationRequested && (ex is OperationCanceledException || IsPhotoError(ex)))
        {
            Status = $"{(sourceVideo is null ? "Photo" : "Video")} export canceled. Original unchanged.";
        }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            Status = $"Could not export {(sourceVideo is null ? "photo" : "video")}: {ex.Message}";
        }
        finally
        {
            StopExportTracking();
            exportCancellation = null;
            cancellation.Dispose();
            IsExporting = false;
            IsBusy = false;
            if (versioned)
            {
                if (renderDestination != destination && File.Exists(renderDestination))
                    File.Delete(renderDestination);
                if (!disposed)
                    QueuePreview();
            }
        }
        return null;
    }

    public void CancelExport()
    {
        exportCancellation?.Cancel();
        if (IsExporting)
            Status = "Canceling export...";
    }

    private static string SavedFileStatus(string path)
    {
        long bytes = new FileInfo(path).Length;
        string size = bytes >= 1_073_741_824 ? $"{bytes / 1_073_741_824.0:0.##} GB"
            : bytes >= 1_048_576 ? $"{bytes / 1_048_576.0:0.##} MB"
            : bytes >= 1024 ? $"{bytes / 1024.0:0.##} KB" : $"{bytes} bytes";
        return $"Saved {Path.GetFileName(path)} ({size}; {bytes:N0} bytes).";
    }

    private IProgress<string> ExportStage(CancellationTokenSource cancellation) => new Progress<string>(value =>
    {
        if (!disposed && ReferenceEquals(exportCancellation, cancellation) && !cancellation.IsCancellationRequested)
            ExportDetails = value;
    });

    private void StartExportTracking(bool isVideo)
    {
        StopExportTracking();
        ExportBackend = "";
        ExportElapsed = "";
        exportPhase = null;
        exportPhaseStarted = TimeSpan.Zero;
        exportFraction = 0;
        exportProgressUnknown = false;
        NotifyExportProgress();
        if (!isVideo)
            return;
        ExportBackend = "Detecting HW / SW...";
        exportClock.Restart();
        UpdateExportElapsed();
        exportTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background,
            (_, _) => UpdateExportElapsed(), Dispatcher.CurrentDispatcher);
    }

    private void UpdateExportElapsed()
    {
        var elapsed = exportClock.Elapsed;
        ExportElapsed = FormatExportElapsed(elapsed, elapsed - exportPhaseStarted, exportPhase, exportFraction, exportClock.IsRunning);
    }

    internal static string FormatExportElapsed(TimeSpan elapsed, TimeSpan phaseElapsed, VideoExportPhase? phase, double fraction, bool running)
    {
        static string Clock(TimeSpan time) => $"{(long)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";
        string text = $"Elapsed {Clock(elapsed)}";
        if (!running || phaseElapsed.TotalSeconds < 5 || !double.IsFinite(fraction) || fraction <= 0 || fraction >= 1
            || phase != VideoExportPhase.Rendering)
            return text;
        double remaining = Math.Ceiling(phaseElapsed.TotalSeconds * (1 - fraction) / fraction);
        if (!double.IsFinite(remaining) || remaining >= TimeSpan.MaxValue.TotalSeconds)
            return text;
        return $"{text} | Encoding remaining ~{Clock(TimeSpan.FromSeconds(remaining))}";
    }

    private void StopExportTracking()
    {
        exportTimer?.Stop();
        exportTimer = null;
        if (!exportClock.IsRunning)
            return;
        exportClock.Stop();
        UpdateExportElapsed();
    }

    private IProgress<VideoExportProgress> ExportProgress(CancellationTokenSource cancellation) => new Progress<VideoExportProgress>(value =>
    {
        if (disposed || !ReferenceEquals(exportCancellation, cancellation) || cancellation.IsCancellationRequested)
            return;
        ApplyExportProgress(value);
    });

    internal void ApplyExportProgress(VideoExportProgress value)
    {
        if (value.Backend is not null)
            ExportBackend = value.Backend;
        bool resetTiming = exportPhase != value.Phase || value.Phase == VideoExportPhase.Rendering && value.Fraction <= exportFraction;
        if (resetTiming)
            exportPhaseStarted = exportClock.Elapsed;
        exportPhase = value.Phase;
        exportProgressUnknown = value.Fraction is not { } measuredFraction || !double.IsFinite(measuredFraction);
        exportFraction = exportProgressUnknown ? 0 : Math.Clamp(value.Fraction!.Value, 0, 1);
        NotifyExportProgress();
        if (resetTiming || exportFraction >= 1)
            UpdateExportElapsed();
        Status = value.Phase switch
        {
            VideoExportPhase.Rendering => exportProgressUnknown ? "Rendering corrected video..." : $"Rendering corrected video... {exportFraction:P0}",
            VideoExportPhase.Finalizing => "Finalizing video...",
            VideoExportPhase.CheckingMetadata => "Checking exported metadata...",
            _ => throw new ArgumentOutOfRangeException(nameof(value))
        };
    }

    private void NotifyExportProgress()
    {
        Notify(nameof(ExportProgressPercent));
        Notify(nameof(IsExportProgressIndeterminate));
    }

    public Task ReviewAsync(ReviewAction action, bool queueForYouTube = false) => ReviewCoreAsync(action, null, queueForYouTube);

    internal Task ArchiveExportedAsync(SavedExport saved)
    {
        if (!string.Equals(sourcePath, saved.Source, StringComparison.OrdinalIgnoreCase) || !File.Exists(saved.Path))
        {
            Status = $"Export saved to {saved.Path}. Original not renamed: the selected source or exported file has changed.";
            return Task.CompletedTask;
        }
        return ReviewCoreAsync(ReviewAction.KeepCorrected, saved.Path, false);
    }

    private async Task ReviewCoreAsync(ReviewAction action, string? existingExport, bool queueForYouTube)
    {
        if (!Enum.IsDefined(action))
            throw new ArgumentOutOfRangeException(nameof(action));
        if (!CanReview || sourcePath is null || disposed)
            return;
        if (action is ReviewAction.KeepAsIs or ReviewAction.Delete && ConfirmMediaSwitch?.Invoke() == false)
            return;
        string source = sourcePath;
        var editToExport = action == ReviewAction.KeepCorrected && existingExport is null ? CaptureEditState() : null;
        var snapshot = settings;
        var sourceVideo = video;
        int rotation = rotationDegrees;
        var exportOptions = CreateVideoExportOptions();
        var next = NextReviewItem(selectedMediaIndex);
        string? savedPath = existingExport;
        string? movedPath = null;
        string? recycledSource = null;
        string savedYouTubeNote = "";
        bool completed = false;
        using var cancellation = new CancellationTokenSource();
        exportCancellation = cancellation;
        IsBusy = true;
        PausePlayback();
        CancelPreview();
        CancelSeek();
        IsExporting = action == ReviewAction.KeepCorrected && existingExport is null;
        if (existingExport is null)
        {
            ExportDetails = "";
            StartExportTracking(action == ReviewAction.KeepCorrected && sourceVideo is not null);
        }
        Status = action switch
        {
            ReviewAction.Delete => "Moving original to the Recycle Bin...",
            ReviewAction.KeepAsIs => "Marking original as approved...",
            _ => existingExport is not null ? "Renaming original..."
                : sourceVideo is null ? "Saving full-resolution correction..." : "Rendering corrected video... 0%"
        };
        try
        {
            await playbackTask;
            await StopScrubStripAsync();
            // Only this file's thumbnail read could hold it open; the rest of the ribbon keeps loading.
            await HoldThumbnailAsync(source);
            cancellation.Token.ThrowIfCancellationRequested();
            var editedThumbnail = FileActivityLog.Snapshot(EditedPreview, rotation);
            EnsureOriginalPreview();
            var originalThumbnail = FileActivityLog.Snapshot(originalBitmap, rotation);
            if (action == ReviewAction.KeepCorrected && existingExport is null)
            {
                string directory = Path.GetDirectoryName(source)!;
                string extension = sourceVideo is not null ? ".mp4"
                    : Path.GetExtension(source).ToLowerInvariant() is ".jpg" or ".jpeg" ? ".jpg" : ".png";
                string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + extension);
                try
                {
                    if (sourceVideo is null)
                        await Task.Run(() => PhotoService.Export(source, temporary, snapshot, cancellation.Token, rotation, exportOptions.Subject));
                    else
                    {
                        var progress = ExportProgress(cancellation);
                        var stage = ExportStage(cancellation);
                        await Task.Run(() => VideoService.ExportAsync(sourceVideo, temporary, snapshot, token: cancellation.Token,
                            rotationDegrees: rotation, options: exportOptions, stage: stage, statusProgress: progress));
                    }
                    cancellation.Token.ThrowIfCancellationRequested();
                    savedPath = ExportFileNames.Publish(temporary, Path.ChangeExtension(source, extension), ExportResolutionLabel);
                    TrackPublishedFile(savedPath);
                    exportedEdit = editToExport;
                    ActivityLog.Record(FileActivityKind.SavedEdit, savedPath, source, editedThumbnail);
                }
                finally
                {
                    if (File.Exists(temporary))
                        File.Delete(temporary);
                }
            }
            cancellation.Token.ThrowIfCancellationRequested();
            await CancelPreloadAsync(source);
            bool starred = StarStore.IsStarred(source);
            if (action == ReviewAction.Delete)
            {
                string? recycledItem = await recycleFile(source);
                recycledSource = recycledItem;
                StarStore.Forget(source);
                ActivityLog.Record(FileActivityKind.Recycled, source, thumbnail: originalThumbnail, recycledItem: recycledItem);
            }
            else
            {
                movedPath = ExportFileNames.RenameSource(source, sourceVideo, action == ReviewAction.KeepAsIs);
                // The star follows the kept result: the saved edit, or the unchanged original.
                StarStore.Transfer(source, action == ReviewAction.KeepCorrected ? savedPath ?? movedPath : movedPath);
                ActivityLog.Record(action == ReviewAction.KeepCorrected ? FileActivityKind.ArchivedOriginal : FileActivityKind.KeptUnchanged,
                    movedPath, source, originalThumbnail);
            }
            string youTubeNote = "";
            if (action == ReviewAction.KeepAsIs && queueForYouTube && sourceVideo is not null && movedPath is not null)
            {
                try
                {
                    YouTubeQueue.EnqueueWithDefaults(movedPath);
                    youTubeNote = " Added to YouTube queue. Review its details there before uploading.";
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
                    or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException or InvalidDataException)
                {
                    youTubeNote = $" Could not queue for YouTube: {ex.Message}";
                }
            }
            completed = true;
            if (action == ReviewAction.Delete)
                folderRecycledCount++;
            else if (action == ReviewAction.KeepAsIs)
                folderKeptCount++;
            else
                folderSavedCount++;
            PushReviewUndo(new(action, source, movedPath, savedPath, recycledSource, starred));
            int index = IndexOfMedia(source);
            selectedMediaIndex = -1;
            folderItems.RemoveAll(item => string.Equals(item.Path, source, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
                MediaItems.RemoveAt(index);
            ClearMedia();
            if (movedPath is not null)
                TrackPublishedFile(movedPath);
            else
                NotifyFolder();
            savedYouTubeNote = youTubeNote;
        }
        catch (Exception ex) when (cancellation.IsCancellationRequested && (ex is OperationCanceledException || IsPhotoError(ex)))
        {
            Status = savedPath is null ? "Review canceled. Original kept."
                : $"Correction saved to {savedPath}. Review canceled; original kept.";
        }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            Status = (savedPath is null ? $"Could not complete review. Original kept: {ex.Message}"
                : $"Correction saved to {savedPath}, but original could not be renamed: {ex.Message}");
        }
        finally
        {
            ReleaseThumbnail(source);
            StopExportTracking();
            exportCancellation = null;
            IsExporting = false;
            IsBusy = false;
        }
        if (!completed || disposed)
        {
            // The item stayed in the ribbon, where its thumbnail may still be missing.
            EnsureThumbnailsLoading();
            // The video stays open, so restore the scrub frames the review stopped.
            if (!disposed && video is not null && string.Equals(sourcePath, source, StringComparison.OrdinalIgnoreCase)
                && ScrubStripFor(video) is null)
                StartScrubStrip();
            return;
        }
        string result = action switch
        {
            ReviewAction.Delete => "Original moved to the Recycle Bin.",
            ReviewAction.KeepAsIs => $"Kept unchanged as {movedPath}.{savedYouTubeNote}",
            _ => $"{SavedFileStatus(savedPath!)} Original renamed to {movedPath}."
        };
        if (next is not null)
        {
            await SelectMediaAsync(MediaItems.IndexOf(next));
            if (selectedMediaIndex < 0)
                result += $" {Status}";
            EnsureThumbnailsLoading();
        }
        Status = result;
    }

    // Reopens a file from the activity log; the folder ribbon stays as it is.
    internal async Task<bool> OpenActivityFileAsync(FileActivity entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!CanOpen || disposed)
            return false;
        bool restoredForOpen = false;
        if (entry.State == FileActivityState.Recycled && entry.RecycledItem is { } recycledItem)
        {
            if (ConfirmMediaSwitch?.Invoke() == false)
                return false;
            IsBusy = true;
            Status = $"Restoring {entry.FileName} from the Recycle Bin...";
            try
            {
                string restored = await RecycleBinService.RestoreAsync(entry.Path, recycledItem);
                ActivityLog.MarkRestored(recycledItem, restored);
                TrackPublishedFile(restored);
                restoredForOpen = true;
            }
            catch (Exception ex) when (IsPhotoError(ex))
            {
                Status = $"Could not restore {entry.FileName} from the Recycle Bin: {ex.Message}";
                return false;
            }
            finally { IsBusy = false; }
            if (disposed)
                return false;
        }
        entry.Refresh();
        if (!entry.IsAvailable)
        {
            Status = $"Cannot reopen {entry.FileName}: {entry.StateLabel.ToLowerInvariant()}.";
            return false;
        }
        if (string.Equals(sourcePath, entry.Path, StringComparison.OrdinalIgnoreCase))
            return true;
        int index = MediaItems.ToList().FindIndex(item => string.Equals(item.Path, entry.Path, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            await SelectMediaAsync(index, confirmSwitch: !restoredForOpen);
            return selectedMediaIndex == index;
        }
        if (!await LoadMediaAsync(entry.Path, confirmSwitch: !restoredForOpen))
            return false;
        selectedMediaIndex = -1;
        NotifyFolder();
        return true;
    }

    internal async Task<bool> RecycleActivityFileAsync(FileActivity entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!CanOpen || disposed)
            return false;
        entry.Refresh();
        if (!entry.IsAvailable)
            return false;
        string path = entry.Path;
        if (string.Equals(sourcePath, path, StringComparison.OrdinalIgnoreCase))
        {
            await ReviewAsync(ReviewAction.Delete);
            entry.Refresh();
            return !File.Exists(path);
        }
        IsBusy = true;
        Status = $"Moving {entry.FileName} to the Recycle Bin...";
        string? recycledItem;
        try
        {
            await HoldThumbnailAsync(path);
            await CancelPreloadAsync(path);
            recycledItem = await recycleFile(path);
        }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            Status = $"Could not move {entry.FileName} to the Recycle Bin: {ex.Message}";
            return false;
        }
        finally
        {
            ReleaseThumbnail(path);
            IsBusy = false;
        }
        ActivityLog.Record(FileActivityKind.Recycled, path, thumbnail: entry.Thumbnail, recycledItem: recycledItem);
        StarStore.Forget(path);
        if (folderItems.RemoveAll(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase)) > 0)
            RefreshMediaItems();
        Status = $"{entry.FileName} moved to the Recycle Bin.";
        return true;
    }

    // Stops playback, pending seeks, and scrub-frame decoding so no decoder still reads the file.
    internal async Task StopPlaybackAsync()
    {
        PausePlayback();
        CancelPreview();
        CancelSeek();
        await playbackTask;
        await StopScrubStripAsync();
    }

    private void ClearMedia()
    {
        ClearEditHistory();
        ClearCorrectionKeyframes();
        loadedCorrection = CorrectionSettings.Neutral;
        Subject = null;
        IsEditingSubject = false;
        startingCorrectionLabel = "";
        original = null;
        ReturnPreviewBuffer(displayedCorrection);
        displayedCorrection = null;
        ImageChange = RgbImageChange.Empty;
        originalBitmap = correctedBitmap = null;
        originalVersion++;
        originalBitmapStale = false;
        originalHistogram = correctedHistogram = null;
        video = null;
        CancelScrubStrip();
        approximateFrame = false;
        sourcePath = null;
        metadata = "";
        PreviouslyEditedBySeaClear = false;
        SetSceneSuggestion(null);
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
            BeginPlayback();
    }

    private VideoInfo PreviewVideo(VideoInfo source)
        => fullscreenVideoResolution ? source with { FullResolutionPreview = true, PreviewEdgeLimit = fullscreenEdgeLimit } : source;

    /// <summary>
    /// Decodes video previews at source resolution while fullscreen shows them. <paramref name="maximumEdge"/> caps the
    /// longest decoded edge, normally at the display's pixel size, because larger frames cost time without adding detail; 0
    /// means no cap.
    /// </summary>
    internal void SetFullscreenVideoResolution(bool enabled, int maximumEdge = 0)
    {
        maximumEdge = enabled ? Math.Max(0, maximumEdge) : 0;
        if (disposed || (fullscreenVideoResolution == enabled && fullscreenEdgeLimit == maximumEdge))
            return;
        bool toggled = fullscreenVideoResolution != enabled;
        var previousSize = video is null ? default : PreviewVideo(video).PreviewSize;
        fullscreenVideoResolution = enabled;
        fullscreenEdgeLimit = maximumEdge;
        if (video is null || IsBusy)
            return;
        // A different cap that still yields the same frame size needs no new frames.
        if (!toggled && PreviewVideo(video).PreviewSize == previousSize)
            return;
        bool resume = IsPlaying || resumeAfterSeek;
        double position = IsSeeking ? videoPosition : framePosition;
        PausePlayback();
        CancelSeek();
        CancelPreview();
        videoPosition = SnapFramePosition(position);
        Notify(nameof(VideoPosition));
        if (resume)
            StartPlayback();
        else
            QueueSeek();
    }

    public void PausePlayback()
    {
        bool wasPlaying = IsPlaying;
        bool waitingForSeek = resumeAfterSeek;
        resumeAfterSeek = false;
        playbackCancellation?.Cancel();
        playbackCancellation = null;
        SetTransport(0);
        IsPlaying = false;
        if (!wasPlaying || waitingForSeek)
            return;
        videoPosition = SnapFramePosition(framePosition);
        Notify(nameof(VideoPosition));
        // Hidden playback may skip original uploads; a paused frame is always fully current.
        EnsureOriginalPreview();
        if (!IsBusy && !disposed)
        {
            if (video is not null && original is not null && ((original.Width, original.Height) != PreviewVideo(video).PreviewSize
                || Math.Abs(videoPosition - framePosition) > 0.000001))
                QueueSeek();
            else
                QueuePreview();
        }
    }

    private async Task PlayAsync(Task previous, int speed, bool previewCut)
    {
        if (video is null)
            return;
        CancelSeek();
        CancelPreview();
        bool reviewing = speed != 1 || previewCut;
        var sourceVideo = reviewing ? video : PreviewVideo(video);
        var fade = ExportFade;
        double start = speed < 0 ? (videoPosition <= VideoMinimum ? VideoMaximum : videoPosition)
            : videoPosition >= VideoMaximum || previewCut ? VideoMinimum : videoPosition;
        var cancellation = new CancellationTokenSource();
        playbackCancellation = cancellation;
        SetTransport(speed, previewCut);
        IsPlaying = true;
        var clock = new Stopwatch();
        var (width, height) = sourceVideo.PlaybackSize;
        // The reader owns the frame buffers. The displayed frame keeps its buffer until the next frame is presented;
        // only then is the older buffer handed back for decoding.
        byte[]? retainedPixels = null, releasedPixels = null;
        byte[]? correctedPixels = null;
        long lastHistogram = 0;
        long lastImageChange = 0;
        double frameInterval = reviewing
            ? VideoService.ReviewStride(sourceVideo, speed) / (sourceVideo.FrameRate * Math.Abs(speed))
            : 1 / sourceVideo.PlaybackRate;
        double nextFrameDue = 0;
        int diagnosticsRun = PlaybackDiagnostics.Start(frameInterval * 1000);
        try
        {
            // Update the controls immediately, but let the previous decoder release its buffers and file first.
            await previous;
            cancellation.Token.ThrowIfCancellationRequested();
            await using var reader = VideoService.ReadPlaybackLeasedAsync(sourceVideo, start,
                () => Interlocked.Exchange(ref releasedPixels, null), cancellation.Token, speed, previewCut).GetAsyncEnumerator();
            while (true)
            {
                long readStarted = Stopwatch.GetTimestamp();
                TimeSpan initialPause = GC.GetTotalPauseDuration();
                var (hasFrame, frameReady) = await PlaybackDiagnostics.ObserveAsync(reader.MoveNextAsync());
                long resumedAt = Stopwatch.GetTimestamp();
                if (!hasFrame)
                    break;
                var (frame, position) = reader.Current;
                double dispatch = PlaybackDiagnostics.Milliseconds(frameReady, resumedAt);
                double timerOverrun = 0;
                if (!clock.IsRunning)
                    clock.Start();
                double delay = nextFrameDue - clock.Elapsed.TotalSeconds;
                if (delay < -frameInterval)
                    nextFrameDue = clock.Elapsed.TotalSeconds;
                if (delay > 0)
                {
                    long delayStarted = Stopwatch.GetTimestamp();
                    long delayReady = await PlaybackDiagnostics.DelayAsync(TimeSpan.FromSeconds(delay), cancellation.Token);
                    dispatch += PlaybackDiagnostics.Milliseconds(delayReady, Stopwatch.GetTimestamp());
                    timerOverrun = Math.Max(0, PlaybackDiagnostics.Milliseconds(delayStarted, delayReady) - delay * 1000);
                }
                var timelineSnapshot = correctionTimeline;
                var snapshot = timelineSnapshot?.Evaluate(position, settings) ?? settings;
                var subject = Subject;
                double fadeFactor = previewCut
                    ? VideoFade.Factor((long)Math.Round((position - sourceVideo.TrimStartSeconds) * sourceVideo.FrameRate),
                        sourceVideo.FrameRate, sourceVideo.EditedDurationSeconds,
                        Math.Min(fade.InSeconds, sourceVideo.EditedDurationSeconds), Math.Min(fade.OutSeconds, sourceVideo.EditedDurationSeconds))
                    : 1;
                bool sampleHistogram = IsHistogramActive
                    && (lastHistogram == 0 || Stopwatch.GetElapsedTime(lastHistogram).TotalMilliseconds >= 100);
                bool sampleOriginal = sampleHistogram && ShowOriginal;
                // RGB readouts and the missing-red banner need only a coarse refresh, and none while hidden.
                bool sampleImageChange = (!mainPreviewCovered || scopesVisible)
                    && (lastImageChange == 0 || Stopwatch.GetElapsedTime(lastImageChange).TotalMilliseconds >= 100);
                long workRequested = Stopwatch.GetTimestamp();
                byte[] destination = GetWorkingBuffer(ref correctedPixels, checked(width * height * 4));
                var result = await Task.Run(() =>
                {
                    long workStarted = Stopwatch.GetTimestamp();
                    var corrected = PhotoService.CorrectInto(frame, destination, snapshot, cancellation.Token, subject);
                    if (fadeFactor < 1)
                        VideoFade.Apply(corrected.Pixels, fadeFactor);
                    var sourceHistogram = sampleOriginal ? CalculateHistogram(frame.Pixels, cancellation.Token) : null;
                    var editedHistogram = sampleHistogram && !sampleOriginal ? CalculateHistogram(corrected.Pixels, cancellation.Token) : null;
                    return (Corrected: corrected,
                        OriginalHistogram: sourceHistogram, CorrectedHistogram: editedHistogram,
                        ImageChange: sampleImageChange ? CalculateImageChange(frame.Pixels, corrected.Pixels, cancellation.Token) : null,
                        StartedAt: workStarted, FinishedAt: Stopwatch.GetTimestamp());
                }, cancellation.Token);
                dispatch += PlaybackDiagnostics.Milliseconds(result.FinishedAt, Stopwatch.GetTimestamp());
                if (cancellation.IsCancellationRequested || disposed)
                    return;
                if (timelineSnapshot is not null && ReferenceEquals(timelineSnapshot, correctionTimeline))
                    ApplyCorrectionTimeline(position);
                original = frame;
                Volatile.Write(ref releasedPixels, retainedPixels is null ? null : WritableVideoBuffer(retainedPixels));
                retainedPixels = frame.Pixels;
                long originalUploadStarted = Stopwatch.GetTimestamp();
                originalBitmapStale = !OriginalPreviewShown;
                if (!originalBitmapStale)
                    UploadOriginal(frame);
                long editedUploadStarted = Stopwatch.GetTimestamp();
                UploadCorrected(result.Corrected, ref correctedPixels);
                long presentedAt = Stopwatch.GetTimestamp();
                approximateFrame = false;
                originalHistogram = result.OriginalHistogram;
                correctedHistogram = result.CorrectedHistogram;
                if (result.ImageChange is not null)
                {
                    ImageChange = result.ImageChange;
                    lastImageChange = Stopwatch.GetTimestamp();
                }
                if (sampleHistogram)
                    lastHistogram = Stopwatch.GetTimestamp();
                videoPosition = framePosition = position;
                Notify(nameof(VideoPosition)); Notify(nameof(FramePosition)); Notify(nameof(VideoTimeLabel));
                NotifyTrimControls();
                NotifyFrames(sampleHistogram);
                long yieldStarted = Stopwatch.GetTimestamp();
                await Dispatcher.Yield(DispatcherPriority.Background);
                long yieldFinished = Stopwatch.GetTimestamp();
                PlaybackDiagnostics.Add(diagnosticsRun, presentedAt, new PlaybackTiming
                {
                    SourceSeconds = position,
                    DecodedFrameWait = PlaybackDiagnostics.Milliseconds(readStarted, frameReady),
                    UiDispatch = dispatch,
                    TimerOverrun = timerOverrun,
                    WorkerQueue = PlaybackDiagnostics.Milliseconds(workRequested, result.StartedAt),
                    Processing = PlaybackDiagnostics.Milliseconds(result.StartedAt, result.FinishedAt),
                    OriginalUpload = PlaybackDiagnostics.Milliseconds(originalUploadStarted, editedUploadStarted),
                    EditedUpload = PlaybackDiagnostics.Milliseconds(editedUploadStarted, presentedAt),
                    Bindings = PlaybackDiagnostics.Milliseconds(presentedAt, yieldStarted),
                    RenderQueue = PlaybackDiagnostics.Milliseconds(yieldStarted, yieldFinished),
                    GcPause = (GC.GetTotalPauseDuration() - initialPause).TotalMilliseconds
                });
                nextFrameDue += frameInterval;
                // A slow decode/render pauses the preview clock, not the media underneath it.
                if (nextFrameDue < clock.Elapsed.TotalSeconds - frameInterval)
                    nextFrameDue = clock.Elapsed.TotalSeconds;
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
            PlaybackDiagnostics.Stop(diagnosticsRun);
            ReturnPreviewBuffer(correctedPixels);
            if (ReferenceEquals(playbackCancellation, cancellation))
            {
                playbackCancellation = null;
                SetTransport(0);
                IsPlaying = false;
                EnsureOriginalPreview();
                if (!IsBusy && !disposed)
                {
                    if (original is not null && (reviewing || (original.Width, original.Height) != sourceVideo.PreviewSize))
                    {
                        videoPosition = SnapFramePosition(framePosition);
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

    public async Task AutoFitRgbAsync()
    {
        if (!CanAutoFitRgb || original is null || disposed)
            return;
        // Playback recycles its source arrays; only a per-click snapshot may outlive the displayed frame.
        var frame = IsPlaying ? original with { Pixels = (byte[])original.Pixels.Clone() } : original;
        var snapshot = settings;
        using var cancellation = new CancellationTokenSource();
        autoRgbCancellation = cancellation;
        IsBusy = true;
        Status = "Fitting RGB highlights and shadows...";
        try
        {
            var fitted = await Task.Run(() => ColorProcessor.AutoFitRgb(
                frame.Pixels, frame.Width, frame.Height, snapshot, cancellation.Token), cancellation.Token);
            if (disposed)
                return;
            Update(fitted, nameof(RedGain));
            Notify(nameof(RedGain)); Notify(nameof(GreenGain)); Notify(nameof(BlueGain));
            Notify(nameof(RedLuminosity)); Notify(nameof(GreenLuminosity)); Notify(nameof(BlueLuminosity));
            Notify(nameof(ProtectHighlights));
            if (ShowOriginal)
                ShowOriginal = false;
            Status = AutoRgbStatus;
            AutoRgbApplied?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            Status = $"Could not fit RGB channels: {ex.Message}";
        }
        finally
        {
            autoRgbCancellation = null;
            IsBusy = false;
        }
    }

    private const string PickNeutralPrompt = "Pick neutral: click something in the image that should be white or gray. Esc cancels.";

    /// <summary>While set, the next preview click picks a neutral reference for <see cref="PickNeutral"/>. Busy work or a media change ends it.</summary>
    public bool IsPickingNeutral
    {
        get => pickingNeutral;
        set
        {
            bool next = value && CanEdit && !disposed;
            if (pickingNeutral != next)
            {
                pickingNeutral = next;
                if (next)
                {
                    IsEditingSubject = false;
                    PausePlayback();
                    Status = PickNeutralPrompt;
                }
                else if (Status == PickNeutralPrompt)
                    Status = "Pick neutral cancelled; gains unchanged.";
            }
            // Always notify so a rejected toggle binding returns to the real state.
            Notify();
        }
    }

    /// <summary>
    /// Sets the RGB gains so a 5x5 area at normalized frame position (<paramref name="u"/>, <paramref name="v"/>) renders
    /// neutral gray at its current brightness, then leaves pick mode. Returns false when nothing was applied.
    /// </summary>
    public bool PickNeutral(double u, double v)
    {
        if (!CanEdit || original is null || disposed || !double.IsFinite(u) || !double.IsFinite(v))
            return false;
        var frame = original;
        int x = Math.Min((int)(Math.Clamp(u, 0, 1) * frame.Width), frame.Width - 1);
        int y = Math.Min((int)(Math.Clamp(v, 0, 1) * frame.Height), frame.Height - 1);
        var fit = ColorProcessor.FitNeutral(frame.Pixels, frame.Width, frame.Height, settings, x, y);
        if (fit is null)
        {
            Status = "Pick neutral: that spot is too dark or transparent. Click a brighter white or gray area, or press Esc.";
            return false;
        }
        Update(fit.Settings, nameof(RedGain));
        Notify(nameof(GreenGain)); Notify(nameof(BlueGain));
        pickingNeutral = false;
        Notify(nameof(IsPickingNeutral));
        if (ShowOriginal)
            ShowOriginal = false;
        string result = !fit.IsLimited ? "The picked spot is now neutral."
            : fit.Settings.RedGain >= 2 && settings.RedReconstruction < 1
                ? "Red reached 200%, so the spot stays slightly cyan; raise Apply Red Filter and pick again."
                : "A channel reached its 0% or 200% limit, so the spot is only partly neutral.";
        Status = $"Pick neutral: gain R {RedGain:0.#}%, G {GreenGain:0.#}%, B {BlueGain:0.#}%. {result}"
            + (correctionKeyframes.Count > 0 ? " Set keyframe to keep it at this frame." : "");
        return true;
    }

    private string AutoRgbStatus => $"Auto RGB: gain R {RedGain:0.###}%, G {GreenGain:0.###}%, B {BlueGain:0.###}%; "
        + $"luminosity R {RedLuminosity:0.###}%, G {GreenLuminosity:0.###}%, B {BlueLuminosity:0.###}%. "
        + "Shadows ~3%, highlights 95%; existing clipping cannot be recovered.";

    public void Reset()
    {
        using var edit = TrackEdit();
        ClearCorrectionKeyframes();
        settings = CorrectionSettings.Neutral;
        Subject = null;
        IsEditingSubject = false;
        rotationDegrees = 0;
        RestoreVideoCuts();
        Notify(string.Empty);
        QueuePreview();
    }

    public void RestoreLoadedCorrection()
    {
        if (!CanEdit || disposed)
            return;
        using var edit = TrackEdit();
        PausePlayback();
        ClearCorrectionKeyframes();
        settings = loadedCorrection;
        Subject = null;
        IsEditingSubject = false;
        Notify(string.Empty);
        QueuePreview();
        Status = "Restored the correction applied when this asset loaded. Correction keyframes cleared; trims and rotation unchanged.";
    }

    public void SetCorrectionKeyframe()
    {
        if (!CanSetCorrectionKeyframe || disposed)
            return;
        using var edit = TrackEdit();
        double seconds = SnapFramePosition(framePosition);
        int index = KeyframeAtCurrentPosition();
        var keyframe = new CorrectionKeyframe(seconds, settings);
        var keys = correctionKeyframes.ToList();
        if (keys.Count == 0 && seconds > 0)
            keys.Add(new(0, loadedCorrection));
        if (index >= 0)
            keys[index] = keyframe;
        else
        {
            int insertion = 0;
            while (insertion < keys.Count && keys[insertion].Seconds < seconds)
                insertion++;
            keys.Insert(insertion, keyframe);
        }
        RebuildCorrectionTimeline([.. keys]);
        Status = $"Correction keyframe set at {seconds:0.000} s. Corrections blend between keyframes; pause, adjust, and set another.";
    }

    public void RemoveCorrectionKeyframe()
    {
        if (!CanRemoveCorrectionKeyframe || disposed)
            return;
        using var edit = TrackEdit();
        var keys = correctionKeyframes.ToList();
        keys.RemoveAt(KeyframeAtCurrentPosition());
        RebuildCorrectionTimeline([.. keys]);
        ApplyCorrectionTimeline(framePosition);
        QueuePreview();
    }

    /// <summary>
    /// Fits Auto RGB to frames across the retained range and replaces the keyframes in that range with the condensed fits, so
    /// color follows depth and lighting changes. Other keyframed settings are kept. Cancelling leaves the keyframes unchanged.
    /// </summary>
    public async Task AnalyzeClipAsync()
    {
        if (!CanAnalyzeClip || video is null || disposed)
            return;
        PausePlayback();
        var source = video with { FullResolutionPreview = false };
        double first = VideoMinimum, last = VideoMaximum, halfFrame = 0.5 / source.FrameRate;
        bool InRange(CorrectionKeyframe keyframe) => keyframe.Seconds >= first - halfFrame && keyframe.Seconds <= last + halfFrame;
        var timeline = correctionTimeline;
        var current = settings;
        using var cancellation = new CancellationTokenSource();
        analysisCancellation = cancellation;
        IsBusy = true;
        NotifyClipAnalysis();
        try
        {
            // Existing keyframe times stay required so keyframed depth, water, and grading keep their timing.
            var samples = ClipAnalysis.PlanSamples(first, last, source.FrameRate,
                correctionKeyframes.Where(InRange).Select(keyframe => keyframe.Seconds));
            var bases = Array.ConvertAll(samples, sample => timeline?.Evaluate(sample.Seconds, current) ?? current);
            var fits = new CorrectionSettings[samples.Length];
            string ProgressStatus(int done) => $"Analyzing clip: {done} of {samples.Length} frames fitted. Esc cancels.";
            Status = ProgressStatus(0);
            IProgress<int> progress = new Progress<int>(done =>
            {
                if (ReferenceEquals(analysisCancellation, cancellation) && !cancellation.IsCancellationRequested)
                    Status = ProgressStatus(done);
            });
            int completed = 0;
            var (previewWidth, previewHeight) = source.PreviewSize;
            int frameBytes = checked(previewWidth * previewHeight * 4);
            var buffers = new System.Collections.Concurrent.ConcurrentBag<byte[]>();
            // Each sample is an independent FFmpeg seek, so a few can decode at once without starving playback-sized work.
            await Parallel.ForEachAsync(Enumerable.Range(0, samples.Length), new ParallelOptions
            {
                CancellationToken = cancellation.Token,
                MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 4, 1, 4)
            }, async (i, token) =>
            {
                byte[] pixels = buffers.TryTake(out var reused) ? reused : GC.AllocateUninitializedArray<byte>(frameBytes);
                try
                {
                    var frame = await VideoService.ReadFrameIntoAsync(source, samples[i].Seconds, preview: true, pixels, token).ConfigureAwait(false);
                    fits[i] = ColorProcessor.AutoFitRgb(frame.Pixels, frame.Width, frame.Height, bases[i], token);
                }
                finally
                {
                    buffers.Add(pixels);
                }
                progress.Report(Interlocked.Increment(ref completed));
            });
            if (disposed)
                return;
            var keyframes = ClipAnalysis.BuildKeyframes(samples, fits);
            using var edit = TrackEdit();
            var replacement = correctionKeyframes.Where(keyframe => !InRange(keyframe)).Concat(keyframes)
                .OrderBy(keyframe => keyframe.Seconds).ToArray();
            RebuildCorrectionTimeline(replacement);
            ApplyCorrectionTimeline(framePosition);
            if (ShowOriginal)
                ShowOriginal = false;
            QueuePreview();
            Status = $"Analyze clip: {Count(keyframes.Length, "keyframe")} from Auto RGB fits of {Count(samples.Length, "frame")}, "
                + $"about every {ClipAnalysis.SampleInterval(first, last):0.#} s. Ctrl+Z undoes this analysis.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!disposed)
                Status = "Clip analysis cancelled; keyframes unchanged.";
        }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            if (!disposed)
                Status = $"Could not analyze clip; keyframes unchanged: {ex.Message}";
        }
        finally
        {
            analysisCancellation = null;
            IsBusy = false;
            NotifyClipAnalysis();
        }

        static string Count(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";
    }

    public void CancelClipAnalysis() => analysisCancellation?.Cancel();

    private void NotifyClipAnalysis()
    {
        Notify(nameof(IsAnalyzingClip));
    }

    /// <summary>
    /// Gathers a color-correction prompt for the photo or selected video frame without copying it.
    /// </summary>
    internal async Task<LlmPromptResult> GatherLlmPromptAsync(string additionalDetails = "", CancellationToken token = default,
        string? expectedPath = null, double? selectedVideoSeconds = null)
    {
        if (!CanGatherLlmPrompt || original is null || sourcePath is null || disposed)
            throw new InvalidOperationException("The current media is not ready. Reopen Restoration after it finishes loading.");
        if (expectedPath is not null && !string.Equals(sourcePath, expectedPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The current media changed. Reopen Restoration for the file you want to analyze.");
        PausePlayback();
        var request = new LlmPromptRequest
        {
            Path = sourcePath,
            MediaSummary = metadata,
            SourceWidth = sourcePixelWidth,
            SourceHeight = sourcePixelHeight,
            RotationDegrees = rotationDegrees,
            // A video's frame buffers are reused by seeking and playback, so the service reads its own frames instead.
            Photo = video is null ? original with { Pixels = original.Pixels.ToArray() } : null,
            Video = video,
            VideoSeconds = selectedVideoSeconds ?? framePosition,
            PreviouslyEdited = PreviouslyEditedBySeaClear,
            Feet = feet,
            Settings = settings,
            Loaded = loadedCorrection,
            Keyframes = correctionKeyframes.ToArray()
        };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        llmPromptCancellation = cancellation;
        IsBusy = true;
        NotifyLlmPrompt();
        try
        {
            Status = "Gathering AI prompt... Esc cancels.";
            IProgress<string> progress = new Progress<string>(text =>
            {
                if (ReferenceEquals(llmPromptCancellation, cancellation) && !cancellation.IsCancellationRequested)
                    Status = text;
            });
            var prompt = await LlmPromptService.GatherAsync(request, progress, cancellation.Token, additionalDetails);
            cancellation.Token.ThrowIfCancellationRequested();
            if (disposed)
                throw new OperationCanceledException(cancellation.Token);
            Status = $"AI prompt ready. {prompt.Headline}.";
            return new(prompt, null);
        }
        // A cancelled FFmpeg read can fault instead of observing the token, so any failure after Esc counts as cancelled.
        catch (Exception ex) when (cancellation.IsCancellationRequested && (ex is OperationCanceledException || IsPhotoError(ex)))
        {
            if (!disposed)
                Status = "AI prompt cancelled.";
            throw new OperationCanceledException("AI prompt cancelled.", ex, cancellation.Token);
        }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            if (!disposed)
                Status = $"Could not gather the AI prompt: {ex.Message}";
            throw new InvalidOperationException($"Could not build the restoration prompt: {ex.Message}", ex);
        }
        finally
        {
            llmPromptCancellation = null;
            IsBusy = false;
            NotifyLlmPrompt();
        }
    }

    internal BitmapSource? CaptureRestorationPreview()
    {
        PausePlayback();
        return original?.ToBitmap(rotationDegrees);
    }

    public void CancelLlmPrompt() => llmPromptCancellation?.Cancel();

    private void NotifyLlmPrompt()
    {
        Notify(nameof(IsGatheringLlmPrompt));
        Notify(nameof(LlmPromptLabel));
        Notify(nameof(CanToggleLlmPrompt));
    }

    public void GoToCorrectionKeyframe(CorrectionKeyframe keyframe)
    {
        if (!CanScrub || updatingCorrectionKeyframes || !correctionKeyframes.Contains(keyframe) || disposed)
            return;
        PausePlayback();
        if (keyframe.Seconds < VideoMinimum || keyframe.Seconds > VideoMaximum)
        {
            Status = "This keyframe is outside the edited range. Restore the full video range to edit it.";
            return;
        }
        ApplyCorrectionTimeline(keyframe.Seconds);
        VideoPosition = keyframe.Seconds;
        if (Math.Abs(framePosition - keyframe.Seconds) < 0.000001)
            QueuePreview();
    }

    private int KeyframeAtCurrentPosition()
    {
        double seconds = SnapFramePosition(framePosition);
        for (int i = 0; i < correctionKeyframes.Count; i++)
            if (Math.Abs(correctionKeyframes[i].Seconds - seconds) < 0.000001)
                return i;
        return -1;
    }

    private void RebuildCorrectionTimeline(CorrectionKeyframe[] replacement)
    {
        // Validate the entire timeline before publishing any collection changes.
        var timeline = replacement.Length == 0 ? null : new CorrectionTimeline(replacement);
        updatingCorrectionKeyframes = true;
        try { correctionKeyframes.ReplaceAll(replacement); }
        finally { updatingCorrectionKeyframes = false; }
        InvalidateReferenceMatch();
        timelineSettingsPosition = framePosition;
        correctionTimeline = timeline;
        NotifyKeyframeControls();
    }

    private void ClearCorrectionKeyframes()
    {
        ClearColorReference();
        correctionKeyframes.Clear();
        correctionTimeline = null;
        NotifyKeyframeControls();
    }

    private void ApplyCorrectionTimeline(double seconds)
    {
        if (correctionTimeline is null)
            return;
        timelineSettingsPosition = seconds;
        var evaluated = correctionTimeline.Evaluate(seconds, settings);
        if (settings != evaluated)
        {
            var previous = settings;
            settings = evaluated;
            NotifySettingsChanged(previous);
        }
    }

    // Keyframed playback changes settings every frame; refreshing every binding would stall the UI thread.
    private void NotifySettingsChanged(CorrectionSettings previous)
    {
        if (previous.DepthMeters != settings.DepthMeters)
        {
            Notify(nameof(Depth)); Notify(nameof(DepthMeters)); Notify(nameof(DepthLabel));
        }
        if (previous.DistanceMeters != settings.DistanceMeters)
            Notify(nameof(Distance));
        if (previous.Water != settings.Water)
            Notify(nameof(WaterIndex));
        if (previous.Strength != settings.Strength) Notify(nameof(Strength));
        if (previous.RedReconstruction != settings.RedReconstruction) Notify(nameof(RedReconstruction));
        if (IsDiveConditionsActive(previous) != DiveConditionsActive) Notify(nameof(DiveConditionsActive));
        if (previous.EffectiveRedSourceGreen != settings.EffectiveRedSourceGreen) Notify(nameof(RedSourceGreen));
        if (previous.ArtificialLight != settings.ArtificialLight) Notify(nameof(ArtificialLight));
        if (previous.Warmth != settings.Warmth) Notify(nameof(Warmth));
        if (previous.Tint != settings.Tint) Notify(nameof(Tint));
        if (previous.Exposure != settings.Exposure) Notify(nameof(Exposure));
        if (previous.Contrast != settings.Contrast) Notify(nameof(Contrast));
        if (previous.Saturation != settings.Saturation) Notify(nameof(Saturation));
        if (previous.Dehaze != settings.Dehaze) Notify(nameof(Dehaze));
        if (previous.RedGain != settings.RedGain) Notify(nameof(RedGain));
        if (previous.GreenGain != settings.GreenGain) Notify(nameof(GreenGain));
        if (previous.BlueGain != settings.BlueGain) Notify(nameof(BlueGain));
        if (previous.RedLuminosity != settings.RedLuminosity) Notify(nameof(RedLuminosity));
        if (previous.GreenLuminosity != settings.GreenLuminosity) Notify(nameof(GreenLuminosity));
        if (previous.BlueLuminosity != settings.BlueLuminosity) Notify(nameof(BlueLuminosity));
        if (previous.ProtectHighlights != settings.ProtectHighlights) Notify(nameof(ProtectHighlights));
        if (previous.KeepWaterBlue != settings.KeepWaterBlue) Notify(nameof(KeepWaterBlue));
        if (previous.Amount != settings.Amount) Notify(nameof(Amount));
    }

    private void NotifyKeyframeControls()
    {
        NotifyEditHistory();
        NotifyReferenceMatch();
        Notify(nameof(CanSetCorrectionKeyframe));
        Notify(nameof(CanRemoveCorrectionKeyframe));
        Notify(nameof(CanAnalyzeClip));
        Notify(nameof(CanGatherLlmPrompt));
        Notify(nameof(CanSaveVideoStill));
        Notify(nameof(CanToggleLlmPrompt));
        Notify(nameof(CanIdentify));
        Notify(nameof(CanRebalancePhoto));
        Notify(nameof(CanPinReference));
        NotifyTrimControls();
    }

    private double SnapFramePosition(double seconds) => Math.Min(VideoMaximum, SnapVideoCutPosition(seconds));

    internal double SnapVideoCutPosition(double seconds)
    {
        if (!double.IsFinite(seconds))
            throw new ArgumentOutOfRangeException(nameof(seconds));
        return video is null ? 0 : Math.Clamp(
            Math.Round(seconds * video.FrameRate, MidpointRounding.AwayFromZero) / video.FrameRate,
            VideoMinimum, video.EndSeconds);
    }

    public bool CanCutVideoAt(double seconds, bool cutLeft)
    {
        if (!CanScrub || video is null || IsSeeking || disposed)
            return false;
        double cut = SnapVideoCutPosition(seconds);
        double duration = cutLeft ? video.EndSeconds - cut : cut - VideoMinimum;
        return cut > VideoMinimum && cut < video.EndSeconds && duration + 0.000001 >= VideoFrameStep;
    }

    public void CutVideoAt(double seconds, bool cutLeft)
    {
        if (!CanCutVideoAt(seconds, cutLeft) || video is null)
            return;
        double cut = SnapVideoCutPosition(seconds);
        ApplyVideoTrim(cutLeft ? video with { TrimStartSeconds = cut } : video with { TrimEndSeconds = cut });
        Status = cutLeft
            ? "Cut off the left of the edited video. Original unchanged; export saves only the retained range."
            : "Cut off the right of the edited video. Original unchanged; export saves only the retained range.";
    }

    // Trim buttons keep the displayed frame: left trims start at it, right trims end just after it.
    public bool CanTrimVideoLeft => IsVideo && CanCutVideoAt(framePosition, cutLeft: true);
    public bool CanTrimVideoRight => IsVideo && CanCutVideoAt(framePosition + VideoFrameStep, cutLeft: false);
    public bool CanRestoreVideoCuts => CanScrub && IsVideoTrimmed;

    public void TrimVideoLeft()
    {
        if (CanTrimVideoLeft)
            CutVideoAt(framePosition, cutLeft: true);
    }

    public void TrimVideoRight()
    {
        if (CanTrimVideoRight)
            CutVideoAt(framePosition + VideoFrameStep, cutLeft: false);
    }

    private void NotifyTrimControls()
    {
        Notify(nameof(CanTrimVideoLeft));
        Notify(nameof(CanTrimVideoRight));
        Notify(nameof(CanRestoreVideoCuts));
    }

    public void RestoreVideoCuts()
    {
        if (!CanScrub || !IsVideoTrimmed || video is null || disposed)
            return;
        ApplyVideoTrim(video with { TrimStartSeconds = 0, TrimEndSeconds = null });
        Status = "Restored the full edited video. Original unchanged.";
    }

    private void ApplyVideoTrim(VideoInfo next)
    {
        using var edit = TrackEdit();
        InvalidateReferenceMatch();
        bool resume = IsPlaying;
        playbackCancellation?.Cancel();
        playbackCancellation = null;
        SetTransport(0);
        CancelSeek();
        CancelPreview();
        video = next;
        videoPosition = SnapFramePosition(framePosition);
        Notify(nameof(VideoMinimum)); Notify(nameof(VideoMaximum)); Notify(nameof(VideoDuration));
        Notify(nameof(VideoTrimEnd));
        Notify(nameof(IsVideoTrimmed)); Notify(nameof(VideoTrimLabel)); Notify(nameof(VideoPosition)); Notify(nameof(VideoTimeLabel));
        NotifyTrimControls();
        resumeAfterSeek = resume;
        QueueSeek();
    }

    public void RotateLeft() => Rotate(-90);
    public void RotateRight() => Rotate(90);

    private void Rotate(int degrees)
    {
        if (!CanEdit || disposed)
            return;
        using var edit = TrackEdit();
        rotationDegrees = (rotationDegrees + degrees + 360) % 360;
        Notify(nameof(RotationDegrees));
        Notify(nameof(ComparisonRotation));
        Notify(nameof(ImageInfo));
    }

    private void UpdateRgbChannel(int channel, double value, bool luminosity, [CallerMemberName] string name = "")
    {
        double red = luminosity ? settings.RedLuminosity : settings.RedGain;
        double green = luminosity ? settings.GreenLuminosity : settings.GreenGain;
        double blue = luminosity ? settings.BlueLuminosity : settings.BlueGain;
        double current = channel == 0 ? red : channel == 1 ? green : blue;
        double minimum = luminosity ? -1 : 0, maximum = luminosity ? 1 : 2;
        if (!double.IsFinite(value) || value < minimum * 100 || value > maximum * 100)
            throw new ArgumentOutOfRangeException(nameof(value));
        if (value == current * 100)
            return;
        bool linked = luminosity ? LinkRgbLuminosity : LinkRgbGains;
        if (linked)
        {
            double delta = Math.Clamp(value / 100 - current,
                minimum - Math.Min(red, Math.Min(green, blue)),
                maximum - Math.Max(red, Math.Max(green, blue)));
            red = Math.Clamp(red + delta, minimum, maximum);
            green = Math.Clamp(green + delta, minimum, maximum);
            blue = Math.Clamp(blue + delta, minimum, maximum);
        }
        else
        {
            if (channel == 0) red = value / 100;
            else if (channel == 1) green = value / 100;
            else blue = value / 100;
        }
        var next = luminosity
            ? settings with { RedLuminosity = red, GreenLuminosity = green, BlueLuminosity = blue }
            : settings with { RedGain = red, GreenGain = green, BlueGain = blue };
        bool unchanged = settings == next;
        Update(next, name);
        if (!linked)
            return;
        if (unchanged)
            Notify(name);
        foreach (string property in luminosity
            ? new[] { nameof(RedLuminosity), nameof(GreenLuminosity), nameof(BlueLuminosity) }
            : new[] { nameof(RedGain), nameof(GreenGain), nameof(BlueGain) })
            if (property != name)
                Notify(property);
    }

    internal void ResetRgbChannel(string property)
    {
        if (!CanEdit || disposed)
            return;
        var next = property switch
        {
            nameof(RedGain) => settings with { RedGain = 1 },
            nameof(GreenGain) => settings with { GreenGain = 1 },
            nameof(BlueGain) => settings with { BlueGain = 1 },
            nameof(RedLuminosity) => settings with { RedLuminosity = 0 },
            nameof(GreenLuminosity) => settings with { GreenLuminosity = 0 },
            nameof(BlueLuminosity) => settings with { BlueLuminosity = 0 },
            _ => throw new ArgumentOutOfRangeException(nameof(property))
        };
        Update(next, property);
    }

    private void Update(CorrectionSettings next, [CallerMemberName] string name = "")
    {
        next.Validate();
        if (settings == next)
            return;
        using var edit = TrackEdit();
        InvalidateReferenceMatch();
        bool wasActive = DiveConditionsActive;
        settings = next;
        Notify(name);
        if (wasActive != DiveConditionsActive)
            Notify(nameof(DiveConditionsActive));
        if (name is nameof(Depth) or nameof(DepthMeters))
        {
            Notify(nameof(DepthLabel));
            Notify(name == nameof(Depth) ? nameof(DepthMeters) : nameof(Depth));
        }
        QueuePreview();
    }

    // Replaces a scrubbing keyframe left on screen, for example after the seek was interrupted, with the exact frame.
    private void ShowExactFrame()
    {
        if (approximateFrame && video is not null && seekCancellation is null && !IsPlaying && !IsBusy && !disposed)
            QueueSeek();
    }

    private async void QueuePreview()
    {
        if (original is null || disposed || IsPlaying)
            return;
        // Regrading a scrubbing keyframe would only refine the wrong frame; the exact frame takes the new settings.
        if (approximateFrame && video is not null)
        {
            ShowExactFrame();
            return;
        }
        previewPending = true;
        if (previewCancellation is not null)
            return;
        var cancellation = new CancellationTokenSource();
        previewCancellation = cancellation;
        IsRendering = true;
        byte[]? correctedPixels = null;
        try
        {
            while (previewPending)
            {
                // Coalesce rapid edits, but let in-flight frames finish so a continuous
                // slider drag still produces updates instead of repeatedly canceling work.
                await Task.Delay(50, cancellation.Token);
                if (cancellation.IsCancellationRequested || disposed || original is null)
                    return;
                previewPending = false;
                var frame = original;
                var snapshot = settings;
                var subject = Subject;
                byte[] destination = GetWorkingBuffer(ref correctedPixels, frame.Pixels.Length);
                bool needHistogram = IsHistogramActive && !ShowOriginal;
                var corrected = await Task.Run(() =>
                {
                    var result = PhotoService.CorrectInto(frame, destination, snapshot, cancellation.Token, subject);
                    return (Frame: result, Histogram: needHistogram ? CalculateHistogram(result.Pixels, cancellation.Token) : null,
                        ImageChange: CalculateImageChange(frame.Pixels, result.Pixels, cancellation.Token));
                }, cancellation.Token);
                if (cancellation.IsCancellationRequested || disposed)
                    return;
                UploadCorrected(corrected.Frame, ref correctedPixels);
                correctedHistogram = corrected.Histogram;
                ImageChange = corrected.ImageChange;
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
            ReturnPreviewBuffer(correctedPixels);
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
        {
            // The loop discards an exact frame for a position already left behind, so stop decoding it.
            if (exactSeekRead is not null && Math.Abs(exactSeekPosition - videoPosition) > 0.000001)
                exactSeekRead.Cancel();
            return;
        }
        var cancellation = new CancellationTokenSource();
        seekCancellation = cancellation;
        var sourceVideo = PreviewVideo(video);
        IsSeeking = true;
        // While the position keeps moving, the nearest scrub-strip frame is shown at once; where the strip has not been
        // decoded yet, the next keyframe is shown instead, because it decodes one frame rather than up to a whole group of
        // pictures. The exact frame replaces either as soon as the position rests, and only the exact frame updates the
        // frame position and ends the seek.
        double? previousPosition = null;
        bool stripShown = false;
        bool succeeded = false;
        var (width, height) = sourceVideo.PreviewSize;
        byte[] first = FrameBufferCache.Rent(checked(width * height * 4));
        byte[] second = FrameBufferCache.Rent(first.Length);
        byte[]? stripFirst = null;
        byte[]? stripSecond = null;
        byte[]? correctedPixels = null;
        try
        {
            while (seekPending)
            {
                succeeded = false;
                await Task.Delay(50, cancellation.Token);
                seekPending = false;
                double position = videoPosition;
                bool moving = previousPosition is double previous && Math.Abs(position - previous) > 0.000001;
                previousPosition = position;
                var strip = moving ? ScrubStripFor(sourceVideo) : null;
                byte[]? stripPixels = strip?.Find(position)?.Pixels;
                if (!moving && stripShown)
                {
                    // A pause between pointer moves should not start a decoder that the next move stops at once.
                    await Task.Delay(100, cancellation.Token);
                    if (Math.Abs(videoPosition - position) > 0.000001)
                    {
                        seekPending = true;
                        continue;
                    }
                }
                bool keyframeFirst = moving && stripPixels is null;
                ApplyCorrectionTimeline(position);
                var snapshot = settings;
                var subject = Subject;
                byte[] pixels;
                int stripWidth = strip?.Width ?? 0, stripHeight = strip?.Height ?? 0;
                if (stripPixels is not null)
                {
                    // A strip keeps one frame size for its video, and a new video cancels this seek.
                    stripFirst ??= FrameBufferCache.Rent(stripPixels.Length);
                    stripSecond ??= FrameBufferCache.Rent(stripPixels.Length);
                    pixels = ReferenceEquals(original?.Pixels, stripFirst)
                        ? (stripSecond = WritableVideoBuffer(stripSecond)) : (stripFirst = WritableVideoBuffer(stripFirst));
                }
                else
                {
                    pixels = ReferenceEquals(original?.Pixels, first)
                        ? (second = WritableVideoBuffer(second)) : (first = WritableVideoBuffer(first));
                }
                byte[] destination = GetWorkingBuffer(ref correctedPixels, pixels.Length);
                bool needOriginalHistogram = IsHistogramActive && ShowOriginal;
                bool needCorrectedHistogram = IsHistogramActive && !ShowOriginal;
                using var exactRead = stripPixels is null && !keyframeFirst
                    ? CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token) : null;
                var readToken = exactRead?.Token ?? cancellation.Token;
                exactSeekRead = exactRead;
                exactSeekPosition = position;
                (PhotoFrame Source, bool Exact, bool FromStrip, PhotoFrame Corrected, RgbHistogram? OriginalHistogram,
                    RgbHistogram? CorrectedHistogram, RgbImageChange ImageChange) result;
                try
                {
                    result = await Task.Run(async () =>
                    {
                        PhotoFrame? source = null;
                        if (stripPixels is not null)
                        {
                            // Strip frames are shared and never change; display a copy.
                            stripPixels.CopyTo(pixels, 0);
                            source = new PhotoFrame(pixels, stripWidth, stripHeight, 96, 96);
                        }
                        else if (keyframeFirst)
                        {
                            try
                            {
                                source = await VideoService.ReadKeyframeIntoAsync(sourceVideo, position, pixels, cancellation.Token);
                            }
                            catch (Exception ex) when (!cancellation.IsCancellationRequested && IsPhotoError(ex))
                            {
                                // No keyframe follows the position, as near the end of a clip; read the exact frame instead.
                            }
                        }
                        bool exact = source is null;
                        source ??= await VideoService.ReadFrameIntoAsync(sourceVideo, position, pixels, readToken);
                        var corrected = PhotoService.CorrectInto(source, destination, snapshot, cancellation.Token, subject);
                        return (Source: source, Exact: exact, FromStrip: stripPixels is not null, Corrected: corrected,
                            OriginalHistogram: needOriginalHistogram ? CalculateHistogram(source.Pixels, cancellation.Token) : null,
                            CorrectedHistogram: needCorrectedHistogram ? CalculateHistogram(corrected.Pixels, cancellation.Token) : null,
                            ImageChange: CalculateImageChange(source.Pixels, corrected.Pixels, cancellation.Token));
                    }, readToken);
                }
                catch (Exception ex) when (exactRead?.IsCancellationRequested == true && !cancellation.IsCancellationRequested
                    && (ex is OperationCanceledException || IsPhotoError(ex)))
                {
                    // The position moved on while the exact frame was decoding.
                    seekPending = true;
                    continue;
                }
                finally { exactSeekRead = null; }
                if (cancellation.IsCancellationRequested || disposed)
                    return;
                // An exact frame for a position already left behind is not worth showing.
                if (result.Exact && Math.Abs(position - videoPosition) > 0.000001)
                {
                    seekPending = true;
                    continue;
                }
                CancelPreview();
                original = result.Source;
                UploadOriginal(result.Source);
                originalBitmapStale = false;
                UploadCorrected(result.Corrected, ref correctedPixels);
                originalHistogram = result.OriginalHistogram;
                correctedHistogram = result.CorrectedHistogram;
                ImageChange = result.ImageChange;
                approximateFrame = !result.Exact;
                stripShown = result.FromStrip;
                if (approximateFrame)
                {
                    NotifyFrames();
                    seekPending = true;
                    continue;
                }
                framePosition = position;
                NotifyFrames();
                Notify(nameof(FramePosition)); Notify(nameof(VideoTimeLabel));
                NotifyTrimControls();
                if (snapshot != settings || subject != Subject)
                    QueuePreview();
                succeeded = true;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            // Keep editing whatever frame is shown rather than retrying a seek that cannot succeed.
            approximateFrame = false;
            if (!cancellation.IsCancellationRequested && !disposed)
                Status = $"Could not seek video: {ex.Message}";
        }
        finally
        {
            ReturnPreviewBuffer(correctedPixels);
            // Every read has finished. The displayed frame keeps its buffer; the other can serve the next seek or playback.
            if (!ReferenceEquals(original?.Pixels, first))
                ReturnPreviewBuffer(first);
            if (!ReferenceEquals(original?.Pixels, second))
                ReturnPreviewBuffer(second);
            if (stripFirst is not null && !ReferenceEquals(original?.Pixels, stripFirst))
                ReturnPreviewBuffer(stripFirst);
            if (stripSecond is not null && !ReferenceEquals(original?.Pixels, stripSecond))
                ReturnPreviewBuffer(stripSecond);
            if (ReferenceEquals(seekCancellation, cancellation))
            {
                seekCancellation = null;
                IsSeeking = false;
                if (resumeAfterSeek)
                {
                    resumeAfterSeek = false;
                    if (succeeded && !cancellation.IsCancellationRequested && !disposed && CanPlay)
                        BeginPlayback();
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

    private RgbHistogram CalculateHistogram(byte[] pixels, CancellationToken token = default)
    {
        Interlocked.Increment(ref histogramCalculations);
        return RgbHistogram.Calculate(pixels, token);
    }

    private RgbImageChange CalculateImageChange(byte[] source, byte[] corrected, CancellationToken token)
    {
        Interlocked.Increment(ref imageChangeCalculations);
        return RgbImageChange.Calculate(source, corrected, token);
    }

    private void NotifyFrames(bool updateHistogram = true)
    {
        previewVersion++;
        Notify(nameof(Preview)); Notify(nameof(OriginalPreview)); Notify(nameof(EditedPreview)); Notify(nameof(OriginalVersion));
        if (!HasPinnedReference)
            Notify(nameof(ComparisonPreview));
        Notify(nameof(PreviewVersion));
        if (updateHistogram)
        {
            Notify(nameof(Histogram));
            if (IsHistogramActive)
                Notify(nameof(VisibleHistogram));
        }
    }

    private void Notify([CallerMemberName] string name = "") => PropertyChanged?.Invoke(this, new(name));

    public void Dispose()
    {
        disposed = true;
        UnsubscribeFromStars();
        StopExportTracking();
        ReturnPreviewBuffer(displayedCorrection);
        displayedCorrection = null;
        PausePlayback();
        CancelPreview();
        CancelSeek();
        CancelScrubStrip();
        loadCancellation?.Cancel();
        exportCancellation?.Cancel();
        autoRgbCancellation?.Cancel();
        analysisCancellation?.Cancel();
        referenceMatchCancellation?.Cancel();
        llmPromptCancellation?.Cancel();
        thumbnailCancellation?.Cancel();
        CancelPreload();
        CancelBackgroundExports();
        YouTubeQueue.Dispose();
    }
}
