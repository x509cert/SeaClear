using System.ComponentModel;
using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace DiveClear.App;

public partial class MainWindow : Window
{
    public static RoutedUICommand DiagnosticsCommand { get; } = new("Diagnostics", nameof(DiagnosticsCommand), typeof(MainWindow));
    public const double SplitHandleWidth = 24;
    public static RoutedUICommand RestoreCorrectionCommand { get; } = new("Restore starting correction", nameof(RestoreCorrectionCommand),
        typeof(MainWindow));
    private DiagnosticsWindow? diagnosticsWindow;
    internal FileActivityWindow? ActivityWindow { get; private set; }
    private LlmPromptWindow? promptWindow;
    internal ReferenceMatchWindow? ColorMatchWindow { get; private set; }
    private FullscreenWindow? fullscreenWindow;
    private Window? adjustmentsWindow;
    private Window? mediaRibbonWindow;
    internal Window? FloatingControlsWindow { get; private set; }
    private CompactPlaybackWindow? compactPlayback;
    private bool isClosing;
    private bool backgroundExportsStopped;
    private bool exportExitConfirmed;
    private bool exportExitPromptOpen;
    private bool backgroundExportsPromptOpen;
    private bool youTubeExitConfirmed;
    private bool youTubeExitPromptOpen;
    private BurstWindow? burstWindow;
    private BackgroundExportsWindow? exportQueueWindow;
    internal BackgroundExportsWindow? ExportQueueWindow => exportQueueWindow;
    internal StarredWindow? StarredWindow { get; private set; }
    internal BurstWindow? OpenBurstWindow => burstWindow;
    private bool scrubbing;
    private double scrubStartX;
    private double scrubStartSeconds;
    private bool navigatingMedia;
    private double navigationStartX;
    private double? mediaRibbonScrollOffset;
    private double videoCutPosition;
    private readonly SemaphoreSlim photoHoverDecoder = new(1, 1);
    private CancellationTokenSource? photoHoverCancellation;
    private CancellationTokenSource? blurScanCancellation;
    private MediaItem? hoveredPhoto;
    private Cursor? pickNeutralCursor;
    public EditorViewModel Editor { get; }
    internal PixelInspector PixelInspector { get; }
    internal Window? FloatingAdjustmentsWindow => adjustmentsWindow;
    internal Window? FloatingMediaRibbonWindow => mediaRibbonWindow;
    internal LlmPromptWindow? PromptWindow => promptWindow;
    private RecentFoldersStore? customRecentFoldersStore;
    internal RecentFoldersStore RecentFoldersStore
    {
        get => customRecentFoldersStore ??= new RecentFoldersStore();
        set
        {
            customRecentFoldersStore = value;
            RefreshRecentFolders();
        }
    }
    internal BlurryPhotosWindow? BlurryWindow { get; private set; }
    internal Task BlurScanTask { get; private set; } = Task.CompletedTask;
    /// <summary>The last LLM prompt gathering started from this window.</summary>
    internal Task LlmPromptTask { get; private set; } = Task.CompletedTask;

    public MainWindow() : this(new EditorViewModel()) { }

    // The file details leave room for the missing-red notice whether or not it is shown, so the notice never reflows them.
    private void ReserveMissingRedSpace()
    {
        double available = MediaTitleStrip.ActualWidth - MediaToolbar.ActualWidth - MediaInfoPanel.Margin.Right;
        double reserve = Math.Min(220, Math.Max(0, available) * 0.4);
        MediaInfoPanel.MaxWidth = Math.Clamp(available - reserve, 0, 560);
    }

    /// <summary>
    /// Asks whether to cancel the export in progress and exit. Null, as in automated tests, closes at once without asking.
    /// </summary>
    internal Func<bool>? ConfirmCancelExport { get; set; }

    /// <summary>
    /// Asks whether to cancel unfinished YouTube uploads and exit. Null, as in automated tests, closes at once without asking.
    /// </summary>
    internal Func<bool>? ConfirmCancelYouTubeUploads { get; set; }
    internal Func<bool, IReadOnlyList<UnsavedEditChange>, bool>? ConfirmDiscardMediaEdits { get; set; }

    private bool CanLeaveMedia(bool exiting)
    {
        if (!generalPreferences.WarnOnUnsavedEdits || ConfirmDiscardMediaEdits is not { } confirm)
            return true;
        var changes = Editor.GetUnsavedMediaChanges();
        return changes.Count == 0 || confirm(exiting, changes);
    }

    public MainWindow(EditorViewModel editor)
    {
        Editor = editor;
        InitializeComponent();
        Editor.ConfirmMediaSwitch = () => CanLeaveMedia(exiting: false);
        if (App.IsInteractive)
        {
            ConfirmDiscardMediaEdits = (exiting, changes) => new UnsavedEditsWindow(Editor.FileName, changes, exiting)
            { Owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? this }.ShowDialog() == true;
            ConfirmCancelExport = () => MessageBox.Show(this,
                "An export is still running. Cancel it and exit SeaClear?\n\nThe original stays unchanged and the unfinished export is removed.",
                "SeaClear", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
            ConfirmCancelYouTubeUploads = () =>
            {
                int active = Editor.YouTubeQueue.ActiveCount;
                string subject = active == 1 ? "1 YouTube upload is" : $"{active} YouTube uploads are";
                return MessageBox.Show(this,
                    $"{subject} still uploading or queued.\n\nCancel unfinished uploads and exit SeaClear? Already-finished videos stay on YouTube, and your local video files stay untouched.",
                    "SeaClear", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
            };
        }
        SourceInitialized += MediaRibbonWindow_SourceInitialized;
        MediaTitleStrip.SizeChanged += (_, _) => ReserveMissingRedSpace();
        MediaToolbar.SizeChanged += (_, _) => ReserveMissingRedSpace();
        NameScope.SetNameScope(AdjustmentsPanel, NameScope.GetNameScope(this));
        NameScope.SetNameScope(ControlsPanel, NameScope.GetNameScope(this));
        ControlsPanel.DataContext = Editor;
        DataContext = Editor;
        InitializeWorkspace();
        ConnectPreferencesStore(loadSaved: App.IsInteractive);
        Editor.PropertyChanged += Editor_PreferencesChanged;
        // Keep selection bindings intact while the ribbon moves between windows.
        MediaRibbonPanel.DataContext = Editor;
        PixelInspector = new PixelInspector(this, Editor);
        PixelInspector.Attach(OriginalPreviewImage, () => true);
        PixelInspector.Attach(EditedPreviewImage, () => !Editor.IsSplit && Editor.ShowOriginal);
        Editor.PropertyChanged += Editor_TimelineChanged;
        ((INotifyCollectionChanged)Editor.CorrectionKeyframes).CollectionChanged += Editor_CorrectionKeyframesChanged;
        Editor.AutoRgbApplied += Editor_AutoRgbApplied;
        Editor.FolderOpened += Editor_FolderOpened;
        Deactivated += (_, _) =>
        {
            HidePhotoHover();
            Editor.EndEdit();
        };
        LocationChanged += (_, _) => UpdateFullscreenCoverage();
        SizeChanged += (_, _) => UpdateFullscreenCoverage();
        StateChanged += (_, _) => { UpdateFullscreenCoverage(); UpdateCompactPlayback(); };
        IsVisibleChanged += (_, _) => UpdateCompactPlayback();
        CommandBindings.Add(new CommandBinding(DiagnosticsCommand, (_, _) => ToggleDiagnostics()));
        BindRestoreCorrection(this);
        if (App.IsInteractive)
            RefreshRecentFolders();
        Closing += Window_Closing;
        Closed += (_, _) =>
        {
            HidePhotoHover();
            SetBlurryScanIndicator(false);
            blurScanCancellation?.Cancel();
            blurScanCancellation?.Dispose();
            blurScanCancellation = null;
            Editor.PropertyChanged -= Editor_TimelineChanged;
            Editor.PropertyChanged -= Editor_PreferencesChanged;
            if (preferencesStore is not null)
                preferencesStore.SettingsSaved -= Preferences_Saved;
            ((INotifyCollectionChanged)Editor.CorrectionKeyframes).CollectionChanged -= Editor_CorrectionKeyframesChanged;
            Editor.AutoRgbApplied -= Editor_AutoRgbApplied;
            Editor.FolderOpened -= Editor_FolderOpened;
            Editor.Dispose();
            pickNeutralCursor?.Dispose();
        };
    }

    internal void ApplyStartupLayout()
    {
        WindowState = WindowState.Maximized;
        LoadWorkspace();
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (recording is not null)
        {
            e.Cancel = true;
            if (!finishingRecording && !recordingPrompt)
            {
                RecordingOperation = FinishSessionRecordingAsync(this, discard: false);
                await RecordingOperation;
                _ = Dispatcher.BeginInvoke(new Action(Close));
            }
            return;
        }
        // Exiting during an export would end the process before the export could remove its unfinished file.
        if (Editor.IsExporting && !exportExitConfirmed && ConfirmCancelExport is { } confirm)
        {
            e.Cancel = true;
            if (exportExitPromptOpen)
                return;
            exportExitPromptOpen = true;
            try
            {
                if (!confirm())
                    return;
            }
            finally { exportExitPromptOpen = false; }
            exportExitConfirmed = true;
            Editor.CancelExport();
            // The export clears its busy state only after FFmpeg has stopped and its temporary file is gone.
            for (int waited = 0; waited < 400 && Editor.IsBusy; waited++)
                await Task.Delay(25);
            Close();
            return;
        }
        if (Editor.HasBackgroundExports && !backgroundExportsStopped)
        {
            e.Cancel = true;
            if (backgroundExportsPromptOpen)
                return;
            bool exit;
            backgroundExportsPromptOpen = true;
            try
            {
                exit = new BackgroundExportsWindow(Editor, exitPrompt: true) { Owner = this }.ShowDialog() == true;
            }
            finally { backgroundExportsPromptOpen = false; }
            if (!exit)
                return;
            backgroundExportsStopped = true;
            if (Editor.HasBackgroundExports)
                Editor.CancelBackgroundExports();
            await Editor.BackgroundExportsCompleted;
            Close();
            return;
        }
        if (Editor.YouTubeQueue.HasActiveUploads && !youTubeExitConfirmed && ConfirmCancelYouTubeUploads is { } confirmYouTube)
        {
            e.Cancel = true;
            if (youTubeExitPromptOpen)
                return;
            youTubeExitPromptOpen = true;
            try
            {
                if (!confirmYouTube())
                    return;
            }
            finally { youTubeExitPromptOpen = false; }
            youTubeExitConfirmed = true;
            Editor.YouTubeQueue.CancelAll();
            await Editor.YouTubeQueue.Completion;
            Close();
            return;
        }
        if (!CanLeaveMedia(exiting: true))
        {
            e.Cancel = true;
            return;
        }
        isClosing = true;
    }

    private void ToggleMediaRibbon_Click(object sender, RoutedEventArgs e)
    {
        if (mediaRibbonWindow is not null)
            PanelToolsButton.IsChecked = false;
        HidePhotoHover();
        TogglePanelVisibility(MediaRibbonHost, mediaRibbonWindow);
        UpdateMediaRibbonToggle();
    }

    private static bool IsPanelShown(Border host, Window? floating) =>
        floating is null ? host.Visibility == Visibility.Visible : floating.IsVisible && floating.WindowState != WindowState.Minimized;

    private static void TogglePanelVisibility(Border host, Window? floating)
    {
        bool shown = IsPanelShown(host, floating);
        if (floating is null)
            host.Visibility = shown ? Visibility.Collapsed : Visibility.Visible;
        else if (shown)
            floating.Hide();
        else
        {
            floating.Show();
            if (floating.WindowState == WindowState.Minimized)
                floating.WindowState = WindowState.Normal;
            floating.Activate();
        }
    }

    private void UpdateMediaRibbonToggle()
    {
        bool visible = IsPanelShown(MediaRibbonHost, mediaRibbonWindow);
        ToggleMediaRibbonButton.Content = visible ? "Hide" : "Show";
        ToggleMediaRibbonButton.ToolTip = visible ? "Hide the file ribbon" : "Show the file ribbon";
        System.Windows.Automation.AutomationProperties.SetName(ToggleMediaRibbonButton,
            visible ? "Hide file ribbon" : "Show file ribbon");
    }

    private void FloatMediaRibbon_Click(object sender, RoutedEventArgs e)
    {
        PanelToolsButton.IsChecked = false;
        HidePhotoHover();
        if (mediaRibbonWindow is not null)
        {
            mediaRibbonWindow.Close();
            return;
        }
        MediaRibbonHost.Child = null;
        MediaRibbonHost.Visibility = Visibility.Collapsed;
        FloatMediaRibbonButton.Content = "Dock";
        FloatMediaRibbonButton.ToolTip = "Return the file ribbon to the main window";
        DockMediaRibbonButton.Visibility = Visibility.Visible;
        mediaRibbonWindow = new Window
        {
            Title = "SeaClear | Files",
            Icon = Icon,
            Owner = this,
            Width = Math.Min(1000, SystemParameters.WorkArea.Width),
            MinWidth = 560,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Background = Background,
            Foreground = Foreground,
            FontFamily = FontFamily,
            FontSize = FontSize,
            DataContext = Editor,
            Content = MediaRibbonPanel,
            AllowDrop = true
        };
        BindRestoreCorrection(mediaRibbonWindow);
        mediaRibbonWindow.SourceInitialized += MediaRibbonWindow_SourceInitialized;
        mediaRibbonWindow.PreviewKeyDown += Window_PreviewKeyDown;
        mediaRibbonWindow.PreviewMouseLeftButtonDown += Window_PreviewMouseLeftButtonDown;
        mediaRibbonWindow.PreviewMouseMove += Window_PreviewMouseMove;
        mediaRibbonWindow.PreviewMouseLeftButtonUp += Window_PreviewMouseLeftButtonUp;
        mediaRibbonWindow.LostMouseCapture += Window_LostMouseCapture;
        mediaRibbonWindow.DragOver += Window_DragOver;
        mediaRibbonWindow.Drop += Window_Drop;
        mediaRibbonWindow.Deactivated += (_, _) => HidePhotoHover();
        mediaRibbonWindow.IsVisibleChanged += (_, _) => UpdateMediaRibbonToggle();
        mediaRibbonWindow.StateChanged += (_, _) => UpdateMediaRibbonToggle();
        mediaRibbonWindow.Closed += (_, _) =>
        {
            HidePhotoHover();
            mediaRibbonWindow.Content = null;
            mediaRibbonWindow = null;
            if (isClosing)
                return;
            MediaRibbonHost.Child = MediaRibbonPanel;
            MediaRibbonHost.Visibility = Visibility.Visible;
            DockMediaRibbonButton.Visibility = Visibility.Collapsed;
            FloatMediaRibbonButton.Content = "Float";
            FloatMediaRibbonButton.ToolTip = "Move the file ribbon into a separate window";
            UpdateMediaRibbonToggle();
        };
        mediaRibbonWindow.Show();
    }

    private void ToggleControls_Click(object sender, RoutedEventArgs e)
    {
        TogglePanelVisibility(ControlsHost, FloatingControlsWindow);
        UpdateControlsToggle();
    }

    private void UpdateControlsToggle()
    {
        bool visible = IsPanelShown(ControlsHost, FloatingControlsWindow);
        ToggleControlsButton.Content = visible ? "Hide" : "Show";
        ToggleControlsButton.ToolTip = visible ? "Hide the controls below the preview" : "Show the controls pane";
        System.Windows.Automation.AutomationProperties.SetName(ToggleControlsButton, visible ? "Hide controls" : "Show controls");
        UpdateCompactPlayback();
    }

    private void UpdateCompactPlayback()
    {
        if (isClosing)
            return;
        bool show = IsVisible && WindowState != WindowState.Minimized && Editor.IsVideo
            && !IsPanelShown(ControlsHost, FloatingControlsWindow)
            && fullscreenWindow is not { IsVisible: true, WindowState: not WindowState.Minimized };
        if (!show)
        {
            if (compactPlayback is { IsVisible: true })
                compactPlayback.Hide();
            return;
        }
        if (compactPlayback is null)
        {
            compactPlayback = new CompactPlaybackWindow(this);
            compactPlayback.Closed += (_, _) => compactPlayback = null;
        }
        if (!compactPlayback.IsVisible)
            compactPlayback.Show();
    }

    private void FloatControls_Click(object sender, RoutedEventArgs e)
    {
        if (FloatingControlsWindow is { } open)
        {
            open.Close();
            return;
        }
        ControlsHost.Child = null;
        ControlsHost.Visibility = Visibility.Collapsed;
        DockControlsButton.Visibility = Visibility.Visible;
        FloatControlsButton.Content = "Dock";
        FloatControlsButton.ToolTip = "Return controls to the main window";
        var scroll = new ScrollViewer
        {
            Content = ControlsPanel,
            Padding = new Thickness(12),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var floating = new Window
        {
            Title = "SeaClear | Controls",
            Icon = Icon,
            Owner = this,
            Width = Math.Min(900, SystemParameters.WorkArea.Width),
            MinWidth = 420,
            MaxHeight = SystemParameters.WorkArea.Height,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Background = Background,
            Foreground = Foreground,
            FontFamily = FontFamily,
            FontSize = FontSize,
            DataContext = Editor,
            Content = scroll
        };
        FloatingControlsWindow = floating;
        BindRestoreCorrection(floating);
        floating.PreviewKeyDown += (s, key) =>
        {
            if (Keyboard.FocusedElement is Button && Keyboard.Modifiers == ModifierKeys.None && key.Key is Key.Space or Key.Enter)
                return;
            Window_PreviewKeyDown(s, key);
        };
        floating.StateChanged += (_, _) => UpdateControlsToggle();
        floating.IsVisibleChanged += (_, _) => UpdateControlsToggle();
        floating.Closed += (_, _) =>
        {
            scroll.Content = null;
            FloatingControlsWindow = null;
            if (isClosing)
                return;
            ControlsHost.Child = ControlsPanel;
            ControlsHost.Visibility = Visibility.Visible;
            DockControlsButton.Visibility = Visibility.Collapsed;
            FloatControlsButton.Content = "Float";
            FloatControlsButton.ToolTip = "Move the controls below the preview into a separate window";
            UpdateControlsToggle();
        };
        floating.Show();
    }

    private void SetAdjustmentsDockVisible(bool visible)
    {
        AdjustmentsHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        AdjustmentsColumn.Width = new GridLength(visible ? 350 : 0);
        UpdateAdjustmentsToggle();
    }

    private void UpdateAdjustmentsToggle()
    {
        bool visible = adjustmentsWindow is not null
            ? adjustmentsWindow.IsVisible && adjustmentsWindow.WindowState != WindowState.Minimized
            : AdjustmentsHost.Visibility == Visibility.Visible;
        ToggleAdjustmentsButton.Content = visible ? "Hide" : "Show";
        ToggleAdjustmentsButton.ToolTip = visible ? "Hide the Adjustments pane" : "Show the Adjustments pane";
        System.Windows.Automation.AutomationProperties.SetName(ToggleAdjustmentsButton,
            visible ? "Hide adjustments" : "Show adjustments");
    }

    // Drop the title text, keeping the icon, when the header groups need the room.
    private void Header_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool compact = HeaderGrid.ActualWidth < 1200;
        RestoreActions.Orientation = compact ? Orientation.Vertical : Orientation.Horizontal;
        AiPhotoButton.Margin = compact ? new Thickness(0, 2, 0, 0) : new Thickness(4, 0, 0, 0);
        BrandText.Visibility = Visibility.Visible;
        BrandText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double room = HeaderGrid.ActualWidth - HeaderActions.ActualWidth - 52 - 16;
        BrandText.Visibility = BrandText.DesiredSize.Width <= room ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ExportQueue_Click(object sender, RoutedEventArgs e)
    {
        if (exportQueueWindow is null)
        {
            exportQueueWindow = new BackgroundExportsWindow(Editor, exitPrompt: false) { Owner = this };
            exportQueueWindow.Closed += (_, _) => exportQueueWindow = null;
            exportQueueWindow.Show();
        }
        else if (exportQueueWindow.WindowState == WindowState.Minimized)
        {
            exportQueueWindow.WindowState = WindowState.Normal;
            exportQueueWindow.Activate();
        }
        else
        {
            exportQueueWindow.Close();
        }
    }

    private void Star_Click(object sender, RoutedEventArgs e) => Editor.ToggleStar();

    private void Starred_Click(object sender, RoutedEventArgs e) => ShowStarred();

    internal void ShowStarred()
    {
        if (StarredWindow is null)
        {
            string? root = Editor.FolderPath ?? (string.IsNullOrEmpty(Editor.WorkingFolder) ? null : Editor.WorkingFolder);
            StarredWindow = new StarredWindow(Editor, root, info => StartExternalProcess(info)) { Owner = this };
            StarredWindow.Closed += (_, _) => StarredWindow = null;
            StarredWindow.Show();
        }
        else
        {
            if (StarredWindow.WindowState == WindowState.Minimized)
                StarredWindow.WindowState = WindowState.Normal;
            StarredWindow.Activate();
        }
    }

    private void ToggleAdjustments_Click(object sender, RoutedEventArgs e)
    {
        if (adjustmentsWindow is not null)
        {
            if (adjustmentsWindow.IsVisible && adjustmentsWindow.WindowState != WindowState.Minimized)
                adjustmentsWindow.Hide();
            else
            {
                adjustmentsWindow.Show();
                if (adjustmentsWindow.WindowState == WindowState.Minimized)
                    adjustmentsWindow.WindowState = WindowState.Normal;
                adjustmentsWindow.Activate();
            }
            UpdateAdjustmentsToggle();
        }
        else
            SetAdjustmentsDockVisible(AdjustmentsHost.Visibility != Visibility.Visible);
    }

    private void FloatAdjustments_Click(object sender, RoutedEventArgs e)
    {
        if (adjustmentsWindow is not null)
        {
            adjustmentsWindow.Close();
            return;
        }
        AdjustmentsHost.Child = null;
        SetAdjustmentsDockVisible(false);
        FloatAdjustmentsButton.Content = "Dock";
        FloatAdjustmentsButton.ToolTip = "Return adjustments to the main window";
        adjustmentsWindow = new Window
        {
            Title = "SeaClear | Adjustments",
            Icon = Icon,
            Owner = this,
            Width = 370,
            Height = Math.Min(ActualHeight, SystemParameters.WorkArea.Height),
            MinWidth = 350,
            MinHeight = 520,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Background = (System.Windows.Media.Brush)FindResource("PanelBrush"),
            Foreground = Foreground,
            FontFamily = FontFamily,
            FontSize = FontSize,
            DataContext = Editor,
            Content = AdjustmentsPanel
        };
        adjustmentsWindow.CommandBindings.Add(new CommandBinding(DiagnosticsCommand, (_, _) => ToggleDiagnostics()));
        BindRestoreCorrection(adjustmentsWindow);
        adjustmentsWindow.PreviewKeyDown += (_, e) => CancelEditorTool(e);
        adjustmentsWindow.InputBindings.Add(new KeyBinding(DiagnosticsCommand, Key.D, ModifierKeys.Alt));
        adjustmentsWindow.IsVisibleChanged += (_, _) => UpdateAdjustmentsToggle();
        adjustmentsWindow.StateChanged += (_, _) => UpdateAdjustmentsToggle();
        adjustmentsWindow.Closed += (_, _) =>
        {
            adjustmentsWindow.Content = null;
            adjustmentsWindow = null;
            AdjustmentsHost.Child = AdjustmentsPanel;
            FloatAdjustmentsButton.Content = "Float";
            FloatAdjustmentsButton.ToolTip = "Move adjustments into a separate window";
            SetAdjustmentsDockVisible(true);
            UpdateFullscreenCoverage();
        };
        adjustmentsWindow.Show();
        UpdateFullscreenCoverage();
    }

    private void AdjustmentsPanel_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        => UpdateFullscreenCoverage();

    // Fullscreen playback hides this window's previews and docked scopes; skip work nobody can see.
    private void UpdateFullscreenCoverage()
    {
        bool covered = fullscreenWindow is { IsVisible: true } fullscreen && fullscreen.WindowState != WindowState.Minimized
            && WindowState != WindowState.Minimized && Covers(fullscreen, this);
        bool docked = adjustmentsWindow is null;
        Editor.MainPreviewCovered = covered;
        // A floating panel can sit above the fullscreen window or on another monitor, so it keeps updating.
        ParadeChart.Suspended = (covered && docked) || ScopeVisibilityToggle.IsChecked != true;
        Editor.ScopesVisible = AdjustmentsPanel.IsVisible && ScopeVisibilityToggle.IsChecked == true && !(covered && docked);
    }

    private static bool Covers(Window top, Window bottom)
    {
        if (top.Content is not FrameworkElement cover || bottom.Content is not FrameworkElement covered
            || PresentationSource.FromVisual(cover) is null || PresentationSource.FromVisual(covered) is null)
            return false;
        // Device-pixel client areas; maximized window bounds include off-screen resize borders.
        var outer = new Rect(cover.PointToScreen(new Point(0, 0)), cover.PointToScreen(new Point(cover.ActualWidth, cover.ActualHeight)));
        var inner = new Rect(covered.PointToScreen(new Point(0, 0)), covered.PointToScreen(new Point(covered.ActualWidth, covered.ActualHeight)));
        outer.Inflate(1, 1);
        return outer.Contains(inner);
    }

    private void ToggleDiagnostics()
    {
        if (diagnosticsWindow is not null)
        {
            diagnosticsWindow.Close();
            return;
        }
        diagnosticsWindow = new DiagnosticsWindow(Editor) { Owner = this };
        diagnosticsWindow.Closed += (_, _) => diagnosticsWindow = null;
        diagnosticsWindow.Show();
    }

    internal void ToggleFileActivity()
    {
        if (ActivityWindow is not null)
        {
            ActivityWindow.Close();
            return;
        }
        ActivityWindow = new FileActivityWindow(Editor, info => StartExternalProcess(info), ShowYouTubeUpload) { Owner = this };
        ActivityWindow.Closed += (_, _) => ActivityWindow = null;
        ActivityWindow.Show();
    }

    private void FileActivity_Click(object sender, RoutedEventArgs e) => ToggleFileActivity();

    private void ToggleFullscreen()
    {
        if (fullscreenWindow is not null)
        {
            fullscreenWindow.Close();
            return;
        }
        if (!Editor.CanEdit)
            return;
        fullscreenWindow = new FullscreenWindow(Editor) { Owner = this };
        fullscreenWindow.ContentRendered += (_, _) => UpdateFullscreenCoverage();
        fullscreenWindow.LocationChanged += (_, _) => UpdateFullscreenCoverage();
        fullscreenWindow.SizeChanged += (_, _) => UpdateFullscreenCoverage();
        fullscreenWindow.StateChanged += (_, _) => { UpdateFullscreenCoverage(); UpdateCompactPlayback(); };
        fullscreenWindow.IsVisibleChanged += (_, _) => { UpdateFullscreenCoverage(); UpdateCompactPlayback(); };
        fullscreenWindow.Closed += (_, _) =>
        {
            fullscreenWindow = null;
            UpdateFullscreenCoverage();
            UpdateCompactPlayback();
        };
        fullscreenWindow.Show();
        Editor.StartPlayback();
    }

    protected override async void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        string[] args = Environment.GetCommandLineArgs();
        if (args.Length > 1)
            await Editor.LoadAsync(args[1]);
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        if (!Editor.CanOpen)
            return;
        var dialog = new OpenFileDialog
        {
            Title = "Open an underwater photo or video",
            Filter = "Photos and videos|*.jpg;*.jpeg;*.png;*.tif;*.tiff;*.bmp;*.mp4;*.mov;*.m4v;*.mkv;*.avi;*.wmv;*.webm;*.mts;*.m2ts|Photos|*.jpg;*.jpeg;*.png;*.tif;*.tiff;*.bmp|Videos|*.mp4;*.mov;*.m4v;*.mkv;*.avi;*.wmv;*.webm;*.mts;*.m2ts|All files|*.*"
        };
        if (dialog.ShowDialog(this) == true)
            await Editor.LoadAsync(dialog.FileName);
    }

    private async void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!Editor.CanOpen)
            return;
        var dialog = new OpenFolderDialog { Title = "Open a folder of photos and videos" };
        if (dialog.ShowDialog(this) == true)
            await Editor.OpenFolderAsync(dialog.FolderName);
    }

    internal void RefreshRecentFolders()
    {
        var folders = RecentFoldersStore.LoadExisting();
        RecentFoldersList.ItemsSource = folders;
        RecentFoldersPanel.Visibility = folders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void RecentFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!Editor.CanOpen || (sender as FrameworkElement)?.DataContext is not RecentFolderEntry entry)
            return;
        if (!Directory.Exists(entry.Path))
        {
            RefreshRecentFolders();
            return;
        }
        await Editor.OpenFolderAsync(entry.Path);
    }

    private void OpenCorrectedFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(Editor.WorkingFolder))
            StartExternalProcess(CreateFileLocationStartInfo(null, Editor.WorkingFolder));
    }

    private void MissingRedNotice_Click(object sender, MouseButtonEventArgs e)
    {
        if (!Editor.CanEdit || !Editor.HasMissingRed)
            return;
        if (AdjustmentsHost.Visibility != Visibility.Visible && adjustmentsWindow is null)
            ToggleAdjustments_Click(this, new RoutedEventArgs());
        AdvancedAdjustmentsToggle.IsChecked = true;
        ColorCorrectionToggle.IsChecked = true;
        if (Editor.RedReconstruction <= 0)
            Editor.RedReconstruction = 50;
        ColorCorrectionGroup.BringIntoView();
        e.Handled = true;
    }

    private IReadOnlyList<BlurryPhotoCandidate>? cachedBlurryCandidates;
    private double cachedBlurThreshold;
    private string? cachedBlurryFolder;

    private void Editor_FolderOpened(object? sender, EventArgs e)
    {
        blurScanCancellation?.Cancel();
        SetBlurryScanIndicator(false);
        cachedBlurryCandidates = null;
        cachedBlurryFolder = null;
        Editor.SetBlurryPhotosNotification(0);
        BlurryWindow?.Close();
        if ((App.IsInteractive || customRecentFoldersStore is not null) && !string.IsNullOrEmpty(Editor.WorkingFolder))
        {
            var updated = RecentFoldersStore.Record(Editor.WorkingFolder);
            RecentFoldersList.ItemsSource = updated;
            RecentFoldersPanel.Visibility = updated.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (App.IsInteractive && generalPreferences.ScanBlurryPhotos)
            BlurScanTask = CheckForBlurryPhotosAsync(reviewResults: false);
    }

    private async void ViewBlurryPhotos_Click(object sender, RoutedEventArgs e)
    {
        if (!Editor.CanViewBlurryPhotos)
            return;
        if (BlurryWindow is not null)
        {
            if (BlurryWindow.WindowState == WindowState.Minimized)
                BlurryWindow.WindowState = WindowState.Normal;
            BlurryWindow.Activate();
            return;
        }
        var dialog = await CheckForBlurryPhotosAsync(openEvenIfNoneBelowDefault: true);
        if (dialog is null && !isClosing && Editor.HasFolder)
            Editor.ReportStatus("No blurry photos found in this folder.");
    }

    private void SetBlurryScanIndicator(bool scanning)
    {
        if (scanning)
        {
            BlurryScanIndicator.Visibility = Visibility.Visible;
            var flash = new DoubleAnimation(1.0, 0.25, TimeSpan.FromMilliseconds(550))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            };
            BlurryScanIndicator.BeginAnimation(UIElement.OpacityProperty, flash);
        }
        else
        {
            BlurryScanIndicator.BeginAnimation(UIElement.OpacityProperty, null);
            BlurryScanIndicator.Opacity = 1.0;
            BlurryScanIndicator.Visibility = Visibility.Collapsed;
        }
    }

    internal async Task<BlurryPhotosWindow?> CheckForBlurryPhotosAsync(
        double? blurThreshold = null,
        bool openEvenIfNoneBelowDefault = false,
        bool reviewResults = true)
    {
        double threshold = blurThreshold ?? generalPreferences.BlurSensitivity;
        if (reviewResults && blurThreshold is null && cachedBlurryCandidates is not null
            && string.Equals(cachedBlurryFolder, Editor.WorkingFolder, StringComparison.OrdinalIgnoreCase)
            && !isClosing && IsVisible)
            return openEvenIfNoneBelowDefault || cachedBlurryCandidates.Any(item => item.SharpnessScore < cachedBlurThreshold)
                ? ShowBlurryPhotosReview(cachedBlurryCandidates, cachedBlurThreshold)
                : null;

        blurScanCancellation?.Cancel();
        blurScanCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        blurScanCancellation = cancellation;
        string scannedFolder = Editor.WorkingFolder;
        cachedBlurryCandidates = null;
        cachedBlurryFolder = null;
        Editor.SetBlurryPhotosNotification(0);

        SetBlurryScanIndicator(true);
        IReadOnlyList<BlurryPhotoCandidate> scanned;
        try
        {
            scanned = await Editor.ScanBlurryCandidatesAsync(
                cancellation.Token, Math.Max(threshold, EditorViewModel.MaxBlurScanThreshold));
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            if (ReferenceEquals(blurScanCancellation, cancellation))
                SetBlurryScanIndicator(false);
        }

        if (cancellation.IsCancellationRequested || isClosing || !IsVisible
            || !string.Equals(Editor.WorkingFolder, scannedFolder, StringComparison.OrdinalIgnoreCase))
            return null;

        int matchCount = scanned.Count(item => item.SharpnessScore < threshold);
        if (!reviewResults)
        {
            cachedBlurryCandidates = scanned;
            cachedBlurryFolder = scannedFolder;
            cachedBlurThreshold = threshold;
            Editor.SetBlurryPhotosNotification(matchCount);
            return null;
        }

        if (!(openEvenIfNoneBelowDefault ? scanned.Count > 0 : matchCount > 0))
            return null;

        return ShowBlurryPhotosReview(scanned, threshold);
    }

    private BlurryPhotosWindow? ShowBlurryPhotosReview(IReadOnlyList<BlurryPhotoCandidate> scanned, double threshold)
    {
        cachedBlurryCandidates = null;
        cachedBlurryFolder = null;
        Editor.SetBlurryPhotosNotification(0);
        var candidates = scanned.Where(item => File.Exists(item.Path)).ToArray();
        if (candidates.Length == 0)
            return null;

        BlurryWindow?.Close();
        var dialog = new BlurryPhotosWindow(Editor, candidates, threshold) { Owner = this };
        BlurryWindow = dialog;
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(BlurryWindow, dialog))
                BlurryWindow = null;
        };
        dialog.Show();
        return dialog;
    }

    private void About_Click(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    internal LlmConnectionStore ConnectionStore
    {
        get => Editor.YouTubeQueue.Store;
        set
        {
            Editor.YouTubeQueue.Store = value;
            ConnectPreferencesStore(loadSaved: true);
        }
    }
    internal LlmConnectionWindow? ConnectionWindow { get; private set; }
    internal YouTubeUploadService YouTubeService
    {
        get => Editor.YouTubeQueue.Service;
        set => Editor.YouTubeQueue.Service = value;
    }
    internal YouTubeUploadWindow? YouTubeWindow { get; private set; }

    private void PostToYouTube_Click(object sender, RoutedEventArgs e)
    {
        Editor.ActivityLog.Refresh();
        ShowYouTubeUpload(Editor.ActivityLog.LatestPublishableVideo?.Path);
    }

    internal void ShowYouTubeUpload(string? videoPath)
    {
        if (YouTubeWindow is not null)
        {
            if (YouTubeWindow.WindowState == WindowState.Minimized)
                YouTubeWindow.WindowState = WindowState.Normal;
            if (videoPath is not null)
                YouTubeWindow.SelectVideo(videoPath);
            YouTubeWindow.Activate();
            return;
        }
        var window = new YouTubeUploadWindow(Editor, videoPath, ConnectionStore) { Owner = this };
        YouTubeWindow = window;
        window.Closed += (_, _) => YouTubeWindow = null;
        window.Show();
    }

    private void LlmConnection_Click(object sender, RoutedEventArgs e) => ShowLlmConnection();

    internal void ShowLlmConnection()
    {
        if (ConnectionWindow is not null)
        {
            if (ConnectionWindow.WindowState == WindowState.Minimized)
                ConnectionWindow.WindowState = WindowState.Normal;
            ConnectionWindow.Activate();
            return;
        }
        var window = new LlmConnectionWindow(ConnectionStore, new LlmConnectionService(), YouTubeService) { Owner = this };
        ConnectionWindow = window;
        window.Closed += (_, _) => ConnectionWindow = null;
        window.Show();
    }

    private void Help_Click(object sender, RoutedEventArgs e) => ShowHelp();

    internal HelpWindow? HelpWindow { get; private set; }

    internal void ShowHelp()
    {
        if (HelpWindow is not null)
        {
            if (HelpWindow.WindowState == WindowState.Minimized)
                HelpWindow.WindowState = WindowState.Normal;
            HelpWindow.Activate();
            return;
        }
        HelpWindow = new HelpWindow(() =>
        {
            if (Editor.CanOpen)
                OpenFolder_Click(this, new RoutedEventArgs());
        })
        {
            Owner = this
        };
        HelpWindow.Closed += (_, _) => HelpWindow = null;
        HelpWindow.Show();
    }

    internal Task MediaNavigationTask { get; private set; } = Task.CompletedTask;

    private Task NavigateMediaAsync(int index) => MediaNavigationTask = Editor.SelectMediaAsync(index);

    private async void Previous_Click(object sender, RoutedEventArgs e) => await NavigateMediaAsync(Editor.SelectedMediaIndex - 1);
    private async void Next_Click(object sender, RoutedEventArgs e) => await NavigateMediaAsync(Editor.SelectedMediaIndex + 1);
    private async void FirstMedia_Click(object sender, RoutedEventArgs e) => await NavigateMediaAsync(0);
    private async void LastMedia_Click(object sender, RoutedEventArgs e) => await NavigateMediaAsync(Editor.MediaItems.Count - 1);
    private async void PreviousPage_Click(object sender, RoutedEventArgs e) => await NavigateMediaPageAsync(-1);
    private async void NextPage_Click(object sender, RoutedEventArgs e) => await NavigateMediaPageAsync(1);

    private Task NavigateMediaPageAsync(int direction)
    {
        if (Editor.MediaItems.Count == 0)
            return MediaNavigationTask = Task.CompletedTask;
        MediaRibbon.UpdateLayout();
        int pageSize = 1;
        if (MediaRibbon.Template.FindName("PART_ScrollViewer", MediaRibbon) is ScrollViewer viewer
            && viewer.Content is ItemsPresenter presenter && VisualTreeHelper.GetChildrenCount(presenter) > 0
            && VisualTreeHelper.GetChild(presenter, 0) is VirtualizingStackPanel panel
            && panel.Children.OfType<ListBoxItem>().FirstOrDefault() is { } tile)
        {
            double itemWidth = tile.ActualWidth + tile.Margin.Left + tile.Margin.Right;
            if (itemWidth > 0 && double.IsFinite(viewer.ViewportWidth))
                pageSize = Math.Max(1, (int)Math.Floor(viewer.ViewportWidth / itemWidth));
        }
        int target = Math.Clamp(Editor.SelectedMediaIndex + direction * pageSize, 0, Editor.MediaItems.Count - 1);
        return NavigateMediaAsync(target);
    }

    private async void MediaRibbon_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Editor.IsRefreshingMediaItems)
            return;
        if (MediaRibbon.SelectedIndex >= 0 && MediaRibbon.SelectedIndex != Editor.SelectedMediaIndex)
            await Editor.SelectMediaAsync(MediaRibbon.SelectedIndex);
        if (Editor.SelectedMediaIndex >= 0 && Editor.SelectedMediaIndex < Editor.MediaItems.Count)
            MediaRibbon.ScrollIntoView(Editor.MediaItems[Editor.SelectedMediaIndex]);
    }

    private void AiVersions_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: MediaItem item } button || !Editor.CanOpen)
            return;
        HidePhotoHover();
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (string path in item.AiVersions)
        {
            var version = new MenuItem { Header = Path.GetFileName(path) };
            version.Click += async (_, _) =>
            {
                if (!await Editor.OpenSavedPhotoAsync(path))
                    Editor.ReportStatus($"Could not open the saved AI version: {path}");
            };
            menu.Items.Add(version);
        }
        menu.IsOpen = true;
    }

    private async void MediaPhoto_MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is not ListBoxItem { DataContext: MediaItem item } tile || ReferenceEquals(hoveredPhoto, item))
            return;
        HidePhotoHover();
        // Hover previews only items of the open item's type, so a photo never briefly replaces a video or vice versa.
        if (item.IsVideo != Editor.IsVideo || tile.IsSelected || !Editor.HasImage || !Editor.CanOpen || !IsVisible)
            return;
        hoveredPhoto = item;
        var cancellation = new CancellationTokenSource();
        photoHoverCancellation = cancellation;
        try
        {
            await Task.Delay(180, cancellation.Token);
            await photoHoverDecoder.WaitAsync(cancellation.Token);
            try
            {
                var token = cancellation.Token;
                var bitmap = await Task.Run(async () => item.IsVideo
                    ? (await VideoService.ReadFrameAsync(await VideoService.ProbeAsync(item.Path, token), 0, preview: true, token)).ToBitmap()
                    : PhotoService.Load(item.Path, preview: true).ToBitmap(), token);
                if (cancellation.IsCancellationRequested || !IsVisible
                    || !ReferenceEquals(hoveredPhoto, item) || !ReferenceEquals(tile.DataContext, item))
                    return;
                PhotoHoverImage.Source = bitmap;
                PhotoHoverFileName.Text = item.FileName;
                PhotoHoverCard.Visibility = Visibility.Visible;
                UpdatePhotoHoverPlacement();
            }
            finally { photoHoverDecoder.Release(); }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException
            or System.Runtime.InteropServices.COMException or ArgumentException or InvalidOperationException
            or FormatException or OverflowException or System.Security.SecurityException
            or System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
        {
            // A missing or unreadable strip item must not disturb the current edit.
        }
        finally
        {
            if (ReferenceEquals(photoHoverCancellation, cancellation))
                photoHoverCancellation = null;
            cancellation.Dispose();
        }
    }

    private void MediaPhoto_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is ListBoxItem tile && ReferenceEquals(tile.DataContext, hoveredPhoto))
            HidePhotoHover();
    }

    private void MediaRibbon_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.HorizontalChange != 0 || e.ExtentWidthChange != 0)
        {
            mediaRibbonScrollOffset = null;
            HidePhotoHover();
        }
    }

    private void MediaRibbon_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        ScrollMediaRibbon(-e.Delta);
        e.Handled = true;
    }

    private void MediaRibbonWindow_SourceInitialized(object? sender, EventArgs e)
    {
        if (sender is Window window && PresentationSource.FromVisual(window) is HwndSource source)
            source.AddHook(MediaRibbonWindow_Message);
    }

    private nint MediaRibbonWindow_Message(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        // WPF does not route native horizontal wheel messages as MouseWheel events.
        const int mouseHorizontalWheel = 0x020E;
        if (message != mouseHorizontalWheel || !MediaRibbon.IsVisible || !MediaRibbon.IsEnabled
            || PresentationSource.FromVisual(MediaRibbon) is not HwndSource source || source.Handle != hwnd)
            return 0;
        long coordinates = lParam.ToInt64();
        var point = MediaRibbon.PointFromScreen(new Point(
            unchecked((short)coordinates), unchecked((short)(coordinates >> 16))));
        if (!new Rect(MediaRibbon.RenderSize).Contains(point))
            return 0;
        ScrollMediaRibbon(unchecked((short)(wParam.ToInt64() >> 16)));
        handled = true;
        return 0;
    }

    private void ScrollMediaRibbon(int delta)
    {
        if (MediaRibbon.Template.FindName("PART_ScrollViewer", MediaRibbon) is not ScrollViewer viewer)
            return;
        int lines = SystemParameters.WheelScrollLines;
        double distance = delta / 120.0 * (lines < 0 ? viewer.ViewportWidth : lines * 48);
        mediaRibbonScrollOffset = Math.Clamp((mediaRibbonScrollOffset ?? viewer.HorizontalOffset) + distance,
            0, viewer.ScrollableWidth);
        HidePhotoHover();
        viewer.ScrollToHorizontalOffset(mediaRibbonScrollOffset.Value);
    }

    private void HidePhotoHover()
    {
        photoHoverCancellation?.Cancel();
        photoHoverCancellation = null;
        hoveredPhoto = null;
        PhotoHoverCard.Visibility = Visibility.Collapsed;
        PhotoHoverImage.Source = null;
        PhotoHoverFileName.Text = "";
        PhotoHoverColumn.Width = new GridLength(0);
    }

    private void PreviewLayout_SizeChanged(object sender, SizeChangedEventArgs e) => UpdatePhotoHoverPlacement();

    private void UpdatePhotoHoverPlacement()
    {
        if (PhotoHoverCard.Visibility != Visibility.Visible || PhotoHoverImage.Source is not { } image)
            return;
        bool split = Editor.IsVerticalSplit;
        // Only side-by-side has a separate edited pane the hover card can cover.
        PhotoHoverColumn.Width = split ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(PhotoHoverCard, split ? 0 : 1);
        PhotoHoverCard.Margin = split ? new Thickness(PreviewLayout.ActualWidth / 2, 0, 0, 0) : new Thickness(0);
        double width = Math.Max(1, Math.Min(700, PreviewLayout.ActualWidth * 0.5 - 24));
        double height = Math.Max(1, PreviewLayout.ActualHeight - 24);
        double scale = Math.Min(width / image.Width, height / image.Height);
        PhotoHoverCard.Width = image.Width * scale;
        PhotoHoverCard.Height = image.Height * scale;
    }

    private void PreviewView_Click(object sender, RoutedEventArgs e) => Editor.CyclePreviewView();

    private async void SaveVideoStill_Click(object sender, RoutedEventArgs e)
    {
        await Editor.SaveVideoStillAsync((video, rotation) =>
        {
            var dialog = new SaveVideoStillWindow(video, rotation) { Owner = this, DataContext = Editor };
            return dialog.ShowDialog() == true ? dialog.ColorCorrected.IsChecked == true : null;
        });
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (!Editor.CanExport)
            return;
        var dialog = new SaveFileDialog
        {
            Title = Editor.IsVideo ? "Export corrected video" : "Export corrected photo",
            FileName = Editor.NextExportPath(Path.Combine(Editor.WorkingFolder,
                Path.GetFileNameWithoutExtension(Editor.FileName) + (Editor.IsVideo ? ".mp4" : ".jpg"))),
            Filter = Editor.IsVideo ? "MP4 video (selected export format)|*.mp4" : "JPEG photo|*.jpg|PNG photo (lossless)|*.png",
            DefaultExt = Editor.IsVideo ? ".mp4" : ".jpg",
            AddExtension = true,
            OverwritePrompt = false
        };
        if (dialog.ShowDialog(this) == true)
            await ExportWithCompletionAsync(dialog.FileName);
    }

    internal async Task ExportWithCompletionAsync(string destination)
    {
        if (!Editor.CanEdit || !IsLoaded)
            return;
        bool youTubeSignedIn = false;
        string? youTubeChannel = null;
        if (Editor.IsVideo)
        {
            try
            {
                var yt = ConnectionStore.Load().YouTube;
                youTubeSignedIn = yt.IsSignedIn;
                youTubeChannel = yt.IsSignedIn ? yt.AccountLabel : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
                or System.Security.Cryptography.CryptographicException or InvalidDataException or ArgumentException or FormatException)
            {
            }
        }
        var dialog = new ExportNameWindow(destination, SaveEditedButton,
            Editor.IsVideo ? Editor.ExportFormat : null,
            Editor.ExportResolution, Editor.SourceVideo, Editor.ExportFade,
            youTubeSignedIn, youTubeChannel, queueForYouTube: exportDefaults.QueueForYouTube)
        { Owner = this };
        if (dialog.ShowDialog() != true)
            return;
        if (dialog.VideoOptions is { } options)
            ApplyVideoExportOptions(options);
        // Archiving a video moves on immediately; the export finishes in the background.
        if (dialog.ArchiveAndMoveOn && Editor.IsVideo)
        {
            await Editor.QueueBackgroundExportAsync(dialog.Destination, queueForYouTube: dialog.QueueForYouTube);
            return;
        }
        var saved = await Editor.ExportVersionedAsync(dialog.Destination);
        if (saved is not null)
        {
            if (dialog.QueueForYouTube && Editor.IsVideo)
            {
                try { Editor.YouTubeQueue.EnqueueWithDefaults(saved.Path); }
                catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
                    or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException or InvalidDataException)
                {
                }
            }
            if (dialog.ArchiveAndMoveOn)
                await Editor.ArchiveExportedAsync(saved);
        }
    }

    internal bool ConfigureVideoExportOptions(bool force = false)
    {
        if (!force && !Editor.IsVideo)
            return true;
        var dialog = new VideoExportOptionsWindow(Editor.ExportFormat, Editor.ExportResolution,
            Editor.SourceVideo, Editor.ExportFade)
        { Owner = this };
        if (dialog.ShowDialog() != true)
            return false;
        ApplyVideoExportOptions(dialog.Options);
        return true;
    }

    private void ApplyVideoExportOptions(VideoExportOptionsControl options)
    {
        Editor.ExportFormat = options.SelectedFormat;
        Editor.ExportResolution = options.SelectedResolution;
        Editor.ExportFade = options.SelectedFade;
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        CancelFocusedNumericEdit();
        if (Editor.CanEdit && (ConfirmResetAllEdits?.Invoke() ?? true))
            Editor.Reset();
    }
    private void MatchVideoColor_Click(object sender, RoutedEventArgs e)
    {
        if (ColorMatchWindow is { } existing)
        {
            existing.Activate();
            return;
        }
        Editor.PausePlayback();
        ColorMatchWindow = new ReferenceMatchWindow(Editor) { Owner = this };
        ColorMatchWindow.Closed += (_, _) => ColorMatchWindow = null;
        ColorMatchWindow.Show();
    }
    private void SetCorrectionKeyframe_Click(object sender, RoutedEventArgs e) => Editor.SetCorrectionKeyframe();
    private void RemoveCorrectionKeyframe_Click(object sender, RoutedEventArgs e) => Editor.RemoveCorrectionKeyframe();
    private async void LlmPrompt_Click(object sender, RoutedEventArgs e) => await ToggleLlmPrompt();

    private Task ToggleLlmPrompt()
    {
        if (Editor.IsGatheringLlmPrompt)
        {
            Editor.CancelLlmPrompt();
            return Task.CompletedTask;
        }
        if (Editor.CanGatherLlmPrompt)
            ShowRestoration();
        return Task.CompletedTask;
    }

    private void ShowRestoration()
    {
        if (isClosing || Editor.SourcePath is not { } path)
            return;
        if (promptWindow is null)
        {
            promptWindow = new LlmPromptWindow(ConnectionStore, IdentificationService) { Owner = this };
            promptWindow.Closed += (_, _) => promptWindow = null;
        }
        var preview = Editor.CaptureRestorationPreview();
        double selectedVideoSeconds = Editor.FramePosition;
        promptWindow.ShowRequest(Editor.FileName, preview,
            (details, token) =>
            {
                var task = Editor.GatherLlmPromptAsync(details, token, path, selectedVideoSeconds);
                LlmPromptTask = task;
                return task;
            });
        promptWindow.Show();
        promptWindow.Activate();
    }

    internal IdentifyWindow? IdentifyWindow { get; private set; }
    internal MetadataWindow? MetadataWindow { get; private set; }

    private void Identify_Click(object sender, RoutedEventArgs e) => ShowIdentify();

    private void AiPhoto_Click(object sender, RoutedEventArgs e)
    {
        if (!Editor.CanRebalancePhoto)
            return;
        try
        {
            new AiPhotoWindow(Editor, ConnectionStore, IdentificationService) { Owner = this }.ShowDialog();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
            or FormatException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
        {
            Editor.ReportStatus($"Could not open AI photo balance: {ex.Message}");
        }
    }

    internal void ShowIdentify()
    {
        if (isClosing || Editor.CaptureIdentifyStill() is not { } still)
            return;
        if (IdentifyWindow is null)
        {
            var window = new IdentifyWindow(ConnectionStore, IdentificationService) { Owner = this };
            window.PromptBuilt += Editor.ReportIdentifyPrompt;
            window.PromptFailed += Editor.ReportIdentifyError;
            window.IdentificationStatus += Editor.ReportIdentificationStatus;
            window.Closed += (_, _) => IdentifyWindow = null;
            IdentifyWindow = window;
        }
        IdentifyWindow.ShowStill(still);
        IdentifyWindow.Show();
        IdentifyWindow.Activate();
    }

    internal LlmConnectionService IdentificationService { get; set; } = new();

    private void Metadata_Click(object sender, RoutedEventArgs e) => ShowMetadata();

    internal void ShowMetadata()
    {
        if (isClosing || !Editor.HasImage || Editor.SourcePath is not { } path)
            return;
        if (MetadataWindow is null)
        {
            var window = new MetadataWindow { Owner = this };
            window.Closed += (_, _) => MetadataWindow = null;
            MetadataWindow = window;
        }
        _ = MetadataWindow.ShowMedia(path);
        MetadataWindow.Show();
        MetadataWindow.Activate();
    }

    private void CorrectionKeyframeChoice_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.AddedItems[0] is DiveClear.Core.CorrectionKeyframe keyframe)
            Editor.GoToCorrectionKeyframe(keyframe);
    }
    private void CorrectionKeyframeChoice_DropDownOpened(object sender, EventArgs e)
        => CorrectionKeyframeChoice.SelectedItem = null;

    private void BindRestoreCorrection(Window window)
    {
        window.CommandBindings.Add(new CommandBinding(RestoreCorrectionCommand,
            (_, _) => RestoreLoadedCorrection(), (_, e) => e.CanExecute = Editor.CanEdit));
        window.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key is Key.Z or Key.Y && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (!e.IsRepeat)
                {
                    CancelFocusedNumericEdit();
                    if (e.Key == Key.Z)
                        Editor.UndoEdit();
                    else
                        Editor.RedoEdit();
                }
                e.Handled = true;
            }
            else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key is Key.C or Key.V or Key.Z)
            {
                e.Handled = true;
                if (e.IsRepeat)
                    return;
                if (e.Key == Key.C)
                    Editor.CopyCorrection();
                else if (e.Key == Key.V)
                    PasteCorrection();
                else
                    await UndoReviewAsync();
            }
        };
    }

    private void CopyCorrection_Click(object sender, RoutedEventArgs e) => Editor.CopyCorrection();
    private void PasteCorrection_Click(object sender, RoutedEventArgs e) => PasteCorrection();
    private async void UndoReview_Click(object sender, RoutedEventArgs e) => await UndoReviewAsync();
    private void CancelBackgroundExports_Click(object sender, RoutedEventArgs e) => Editor.CancelBackgroundExports();

    private void PasteCorrection()
    {
        if (!Editor.CanPasteCorrection)
            return;
        CancelFocusedNumericEdit();
        Editor.PasteCorrection();
    }

    private Task UndoReviewAsync()
    {
        HidePhotoHover();
        PixelInspector.Hide();
        return Editor.UndoReviewAsync();
    }

    private void ViewBurst_Click(object sender, RoutedEventArgs e)
    {
        if (!Editor.CanViewBurst)
            return;
        HidePhotoHover();
        if (burstWindow is null)
        {
            burstWindow = new BurstWindow(Editor) { Owner = this };
            burstWindow.Closed += (_, _) => burstWindow = null;
        }
        burstWindow.Show();
        burstWindow.Activate();
    }

    private void RestoreLoadedCorrection()
    {
        if (!Editor.CanEdit)
            return;
        Editor.RestoreLoadedCorrection();
        CancelFocusedNumericEdit();
    }

    // A typed slider value must not overwrite a correction that was just replaced.
    private static void CancelFocusedNumericEdit()
    {
        if (Keyboard.FocusedElement is TextBox text)
            for (DependencyObject? parent = text; parent is not null; parent = System.Windows.Media.VisualTreeHelper.GetParent(parent))
                if (parent is AdjustmentControl adjustment)
                {
                    adjustment.CancelNumericEdit();
                    break;
                }
    }
    private async void AutoRgb_Click(object sender, RoutedEventArgs e) => await Editor.AutoFitRgbAsync();
    private async void ScenePreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsEnabled: true, DataContext: SceneChoice choice } button)
            return;
        button.Focus();
        await Editor.ApplySceneAsync(choice.Scene);
        // Applying temporarily disables the presets. Don't take focus back from another control or window.
        if (button.IsEnabled && button.IsVisible && Window.GetWindow(button)?.IsActive == true
            && (Keyboard.FocusedElement is null || Keyboard.FocusedElement is UIElement focused && button.IsDescendantOf(focused)))
            button.Focus();
    }
    private void Editor_AutoRgbApplied(object? sender, EventArgs e)
    {
        var glow = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140))
        { AutoReverse = true, FillBehavior = FillBehavior.Stop };
        AutoRgbGlow.BeginAnimation(OpacityProperty, glow);
        var press = new DoubleAnimation(1, 0.94, TimeSpan.FromMilliseconds(80))
        { AutoReverse = true, FillBehavior = FillBehavior.Stop };
        AutoRgbPressScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, press);
        AutoRgbPressScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, press);
    }
    private void Rgb_NeutralReset(object? sender, EventArgs e)
    {
        if (sender is AdjustmentControl control
            && System.Windows.Data.BindingOperations.GetBinding(control, AdjustmentControl.ValueProperty)?.Path.Path is { } property)
            Editor.ResetRgbChannel(property);
    }
    private void CancelExport_Click(object sender, RoutedEventArgs e) => Editor.CancelExport();
    private void ComparisonSurface_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateSplitSlider();
    private void SplitPosition_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateSplitSlider();

    private void UpdateSplitSlider()
    {
        if (!IsInitialized)
            return;
        if (!Editor.IsSliderSplit || Editor.OriginalPreview is not { } image)
        {
            OriginalPane.Clip = EditedPane.Clip = null;
            return;
        }

        var size = ComparisonSurface.RenderSize;
        var margin = OriginalPreviewImage.Margin;
        bool sideways = Editor.RotationDegrees % 180 != 0;
        double w = sideways ? image.Height : image.Width, h = sideways ? image.Width : image.Height;
        double scale = Math.Max(0, Math.Min((size.Width - margin.Left - margin.Right) / w,
            (size.Height - margin.Top - margin.Bottom) / h));
        double width = w * scale, height = h * scale;
        if (Editor.HasPinnedReference && Editor.ComparisonPreview is { } reference)
        {
            double referenceScale = Math.Max(0, Math.Min((size.Width - margin.Left - margin.Right) / reference.Width,
                (size.Height - margin.Top - margin.Bottom) / reference.Height));
            width = Math.Max(width, reference.Width * referenceScale);
            height = Math.Max(height, reference.Height * referenceScale);
        }
        double left = (size.Width - width) / 2, top = (size.Height - height) / 2;
        // The native track reserves half a thumb at each end. Its center must reach both image edges.
        Canvas.SetLeft(SplitPosition, left - SplitHandleWidth / 2);
        Canvas.SetTop(SplitPosition, top);
        SplitPosition.Width = width + SplitHandleWidth;
        SplitPosition.Height = height;
        double x = left + width * SplitPosition.Value;
        OriginalPane.Clip = new RectangleGeometry(new Rect(0, 0, x, size.Height));
        EditedPane.Clip = new RectangleGeometry(new Rect(x, 0, Math.Max(0, size.Width - x), size.Height));
    }

    private void ToggleOriginal_Click(object sender, RoutedEventArgs e) => Editor.ToggleOriginal();
    private void Editor_TimelineChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(EditorViewModel.IsVideo))
            UpdateCompactPlayback();
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName is nameof(EditorViewModel.Comparison)
            or nameof(EditorViewModel.RotationDegrees) or nameof(EditorViewModel.HasPinnedReference))
            UpdateSplitSlider();
        if (e.PropertyName == nameof(EditorViewModel.Subject))
            UpdateSubjectOverlay();
        else if (Editor.IsEditingSubject && (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName is nameof(EditorViewModel.RotationDegrees) or nameof(EditorViewModel.Comparison) or nameof(EditorViewModel.IsEditingSubject)))
            Dispatcher.InvokeAsync(UpdateSubjectOverlay, System.Windows.Threading.DispatcherPriority.Loaded);
        else if (!Editor.IsEditingSubject && dragSubject is not null)
            PreviewSurface.ReleaseMouseCapture();
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(EditorViewModel.IsPickingNeutral))
            UpdatePickNeutralCursor();
        if ((string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(EditorViewModel.FileName))
            && MetadataWindow is not null && Editor.SourcePath is { } metadataPath)
            _ = MetadataWindow.ShowMedia(metadataPath);
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(EditorViewModel.HasFolder))
        {
            if (!Editor.HasFolder)
                mediaRibbonWindow?.Close();
            UpdateMediaRibbonToggle();
        }
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName is nameof(EditorViewModel.IsBusy)
            or nameof(EditorViewModel.SelectedMediaIndex) or nameof(EditorViewModel.HasFolder))
            HidePhotoHover();
        else if (e.PropertyName == nameof(EditorViewModel.IsSplit))
            UpdatePhotoHoverPlacement();
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName is nameof(EditorViewModel.VideoMinimum)
            or nameof(EditorViewModel.VideoTrimEnd) or nameof(EditorViewModel.VideoSourceMaximum)
            or nameof(EditorViewModel.IsVideoTrimmed))
        {
            UpdateVideoTrimMarkers();
            // Collection resets already refresh all keyframe markers during a bulk edit.
            if (!string.IsNullOrEmpty(e.PropertyName))
                UpdateVideoKeyframeMarkers();
        }
    }

    private void Editor_CorrectionKeyframesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => UpdateVideoKeyframeMarkers();

    private void VideoTimeline_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateVideoTrimMarkers();
        UpdateVideoKeyframeMarkers();
    }

    private void UpdateVideoKeyframeMarkers()
    {
        if (!Editor.IsVideo || Editor.CorrectionKeyframes.Count == 0)
        {
            VideoKeyframeMarkers.Children.Clear();
            return;
        }
        if (VideoTimeline.Template?.FindName("PART_Track", VideoTimeline) is not System.Windows.Controls.Primitives.Track track)
            return;
        double halfThumb = track.Thumb.ActualWidth / 2;
        double width = Math.Max(0, track.ActualWidth - 2 * halfThumb);
        double center = track.TranslatePoint(new Point(0, track.ActualHeight / 2), VideoKeyframeMarkers).Y;
        while (VideoKeyframeMarkers.Children.Count > Editor.CorrectionKeyframes.Count)
            VideoKeyframeMarkers.Children.RemoveAt(VideoKeyframeMarkers.Children.Count - 1);
        for (int i = 0; i < Editor.CorrectionKeyframes.Count; i++)
        {
            if (VideoKeyframeMarkers.Children.Count <= i)
                VideoKeyframeMarkers.Children.Add(new System.Windows.Shapes.Polygon
                {
                    Points = System.Windows.Media.PointCollection.Parse("5,0 10,5 6,9 6,14 4,14 4,9 0,5"),
                    Fill = System.Windows.Media.Brushes.MediumPurple
                });
            var marker = (System.Windows.Shapes.Polygon)VideoKeyframeMarkers.Children[i];
            var keyframe = Editor.CorrectionKeyframes[i];
            marker.Tag = keyframe;
            marker.Opacity = keyframe.Seconds < Editor.VideoMinimum || keyframe.Seconds > Editor.VideoMaximum ? 0.4 : 1;
            System.Windows.Automation.AutomationProperties.SetName(marker, $"Correction keyframe at {keyframe.Seconds:0.000} s");
            double fraction = Editor.VideoSourceMaximum > 0 ? Math.Clamp(keyframe.Seconds / Editor.VideoSourceMaximum, 0, 1) : 0;
            if (track.IsDirectionReversed)
                fraction = 1 - fraction;
            double x = track.TranslatePoint(new Point(halfThumb + fraction * width, 0), VideoKeyframeMarkers).X;
            Canvas.SetLeft(marker, x - 5);
            Canvas.SetTop(marker, center - 12);
        }
    }

    private void UpdateVideoTrimMarkers()
    {
        if (!Editor.IsVideoTrimmed || Editor.VideoSourceMaximum <= 0
            || VideoTimeline.Template?.FindName("PART_Track", VideoTimeline) is not System.Windows.Controls.Primitives.Track track)
            return;
        double halfThumb = track.Thumb.ActualWidth / 2;
        double width = Math.Max(0, track.ActualWidth - 2 * halfThumb);
        double Position(double seconds)
        {
            double fraction = Math.Clamp(seconds / Editor.VideoSourceMaximum, 0, 1);
            if (track.IsDirectionReversed)
                fraction = 1 - fraction;
            return track.TranslatePoint(new Point(halfThumb + fraction * width, 0), VideoTrimMarkers).X;
        }
        double start = Position(Editor.VideoMinimum), end = Position(Editor.VideoTrimEnd);
        VideoTrimStartMarker.X1 = VideoTrimStartMarker.X2 = VideoTrimLine.X1 = start;
        VideoTrimEndMarker.X1 = VideoTrimEndMarker.X2 = VideoTrimLine.X2 = end;
        double center = track.TranslatePoint(new Point(0, track.ActualHeight / 2), VideoTrimMarkers).Y;
        VideoTrimLine.Y1 = VideoTrimLine.Y2 = center - 2.5;
        VideoTrimStartMarker.Y1 = VideoTrimEndMarker.Y1 = center - 7;
        VideoTrimStartMarker.Y2 = VideoTrimEndMarker.Y2 = center + 7;
        if (VideoTimeline.Template.FindName("VideoPlayableTrack", VideoTimeline) is not FrameworkElement playableTrack
            || VideoTimeline.Template.FindName("VideoCutRegions", VideoTimeline) is not Canvas regions
            || VideoTimeline.Template.FindName("VideoCutLeftRegion", VideoTimeline) is not System.Windows.Shapes.Rectangle leftCut
            || VideoTimeline.Template.FindName("VideoCutRightRegion", VideoTimeline) is not System.Windows.Shapes.Rectangle rightCut)
            return;
        double trackLeft = playableTrack.TranslatePoint(new Point(), regions).X;
        double trackRight = trackLeft + playableTrack.ActualWidth;
        double cutStart = VideoTrimMarkers.TranslatePoint(new Point(start, 0), regions).X;
        double cutEnd = VideoTrimMarkers.TranslatePoint(new Point(end, 0), regions).X;
        double top = track.TranslatePoint(new Point(0, track.ActualHeight / 2), regions).Y - leftCut.Height / 2;
        Canvas.SetLeft(leftCut, trackLeft);
        Canvas.SetTop(leftCut, top);
        leftCut.Width = Editor.VideoMinimum > 0 ? Math.Max(0, cutStart - trackLeft) : 0;
        Canvas.SetLeft(rightCut, cutEnd);
        Canvas.SetTop(rightCut, top);
        rightCut.Width = Editor.VideoTrimEnd < Editor.VideoSourceDuration ? Math.Max(0, trackRight - cutEnd) : 0;
    }

    private void VideoTimelineThumb_PreviewMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;
        VideoTimeline.SetCurrentValue(Slider.ValueProperty, 0.0);
        e.Handled = true;
    }

    private void VideoTimeline_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (!Editor.CanScrub || Editor.IsSeeking)
        {
            e.Handled = true;
            return;
        }
        Point? cursor = null;
        if (e.CursorLeft >= 0)
        {
            var point = new Point(e.CursorLeft, e.CursorTop);
            // Context-menu coordinates belong to the hit-tested template element, not the slider.
            cursor = e.OriginalSource is UIElement origin
                ? origin.TranslatePoint(point, VideoTimeline)
                : Mouse.GetPosition(VideoTimeline);
        }
        PrepareVideoCutMenu(cursor);
    }

    internal void PrepareVideoCutMenu(Point? cursor)
    {
        double position = Editor.VideoPosition;
        if (cursor is Point point && VideoTimeline.Maximum > VideoTimeline.Minimum
            && VideoTimeline.Template.FindName("PART_Track", VideoTimeline) is System.Windows.Controls.Primitives.Track track)
            position = track.ValueFromPoint(VideoTimeline.TranslatePoint(point, track));
        videoCutPosition = Editor.SnapVideoCutPosition(position);
        VideoCutPoint.Header = $"Split at {TimeSpan.FromSeconds(videoCutPosition):hh\\:mm\\:ss\\.fff} (source time)";
        CutVideoLeft.IsEnabled = Editor.CanCutVideoAt(videoCutPosition, cutLeft: true);
        CutVideoRight.IsEnabled = Editor.CanCutVideoAt(videoCutPosition, cutLeft: false);
        RestoreVideoCuts.IsEnabled = Editor.CanScrub && Editor.IsVideoTrimmed;
    }

    private void CutVideoLeft_Click(object sender, RoutedEventArgs e) => Editor.CutVideoAt(videoCutPosition, cutLeft: true);
    private void CutVideoRight_Click(object sender, RoutedEventArgs e) => Editor.CutVideoAt(videoCutPosition, cutLeft: false);
    private void RestoreVideoCuts_Click(object sender, RoutedEventArgs e) => Editor.RestoreVideoCuts();
    private void TrimVideoLeft_Click(object sender, RoutedEventArgs e) => Editor.TrimVideoLeft();
    private void TrimVideoRight_Click(object sender, RoutedEventArgs e) => Editor.TrimVideoRight();

    internal Action<System.Diagnostics.ProcessStartInfo> StartExternalProcess { get; set; }
        = info => System.Diagnostics.Process.Start(info)?.Dispose();

    internal static System.Diagnostics.ProcessStartInfo CreateFileLocationStartInfo(string? file, string folder)
    {
        var info = new System.Diagnostics.ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        if (!string.IsNullOrEmpty(file) && File.Exists(file))
            info.Arguments = $"/select,\"{Path.GetFullPath(file)}\"";
        else
            info.Arguments = $"\"{Path.GetFullPath(folder)}\"";
        return info;
    }

    private void OpenFileLocation_Click(object sender, RoutedEventArgs e)
    {
        string folder = Editor.WorkingFolder;
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            MessageBox.Show(this, "The file's folder no longer exists.", "SeaClear", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try { StartExternalProcess(CreateFileLocationStartInfo(Editor.SourcePath, folder)); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, $"Could not open File Explorer: {error.Message}", "SeaClear", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
    private void RotateLeft_Click(object sender, RoutedEventArgs e) => Editor.RotateLeft();
    private void RotateRight_Click(object sender, RoutedEventArgs e) => Editor.RotateRight();
    private void Fullscreen_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();
    private async void Delete_Click(object sender, RoutedEventArgs e) => await Editor.ReviewAsync(ReviewAction.Delete);
    private async void KeepAsIs_Click(object sender, RoutedEventArgs e) => await Editor.ReviewAsync(ReviewAction.KeepAsIs);

    private async void KeepAsIsYouTube_Click(object sender, RoutedEventArgs e)
    {
        if (!Editor.CanReview || !Editor.ShowKeepAsIsYouTube)
            return;
        await Editor.ReviewAsync(ReviewAction.KeepAsIs, queueForYouTube: true);
    }
    private async void KeepCorrected_Click(object sender, RoutedEventArgs e)
    {
        if (Editor.CanReview)
            await ExportWithCompletionAsync(DefaultCorrectedDestination());
    }

    internal async Task QuickSaveAsync()
    {
        if (!Editor.CanReview || !IsLoaded)
            return;
        string destination = DefaultCorrectedDestination();
        if (Editor.IsVideo)
        {
            await Editor.QueueBackgroundExportAsync(destination, queueForYouTube: QueueExportForYouTubeByDefault);
            return;
        }
        var saved = await Editor.ExportVersionedAsync(destination);
        if (saved is not null)
            await Editor.ArchiveExportedAsync(saved);
    }

    private string DefaultCorrectedDestination()
    {
        string extension = Editor.IsVideo ? ".mp4"
            : Path.GetExtension(Editor.FileName).ToLowerInvariant() is ".jpg" or ".jpeg" ? ".jpg" : ".png";
        return Path.Combine(Editor.WorkingFolder, Path.GetFileNameWithoutExtension(Editor.FileName) + extension);
    }

    private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || !Editor.HasFolder || !Editor.CanOpen
            || !(PreviewSurface.IsMouseOver || MediaRibbon.IsMouseOver))
            return;
        var owner = (Window)sender;
        navigationStartX = e.GetPosition(owner).X;
        navigatingMedia = owner.CaptureMouse();
        if (navigatingMedia)
            e.Handled = true;
    }

    private void Window_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (navigatingMedia)
            e.Handled = true;
    }

    private async void Window_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!navigatingMedia)
            return;
        var owner = (Window)sender;
        double distance = e.GetPosition(owner).X - navigationStartX;
        navigatingMedia = false;
        owner.ReleaseMouseCapture();
        e.Handled = true;
        await Editor.MoveMediaFromDragAsync(distance);
    }

    private void Window_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, sender))
            navigatingMedia = false;
    }

    private void Preview_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Editor.IsEditingSubject)
        {
            BeginSubjectDrag(e);
            return;
        }
        if (!Editor.IsPickingNeutral)
            return;
        // Pick mode owns the click so it never starts a scrub.
        e.Handled = true;
        PreviewSurface.Focus();
        PickNeutralAt(e.GetPosition(this));
    }

    /// <summary>Applies Pick neutral at a main-window point over either preview image.</summary>
    internal bool PickNeutralAt(Point windowPoint)
    {
        if (!Editor.IsPickingNeutral)
            return false;
        foreach (var image in new[] { EditedPreviewImage, OriginalPreviewImage })
            if (image.IsVisible && !(Editor.HasPinnedReference && image == OriginalPreviewImage)
                && (image != EditedPreviewImage || EditedPane.Clip is null || EditedPane.Clip.FillContains(TranslatePoint(windowPoint, EditedPane)))
                && PixelInspector.TryGetBitmapPosition(image, TranslatePoint(windowPoint, image), out double u, out double v))
                return Editor.PickNeutral(u, v);
        return false;
    }

    private void UpdatePickNeutralCursor()
    {
        if (Editor.IsPickingNeutral)
        {
            if (pickNeutralCursor is null)
            {
                using var stream = new MemoryStream(PixelInspector.CreateSightCursorData());
                pickNeutralCursor = new Cursor(stream, scaleWithDpi: true);
            }
            PreviewSurface.Cursor = pickNeutralCursor;
            PreviewSurface.ForceCursor = true;
        }
        else
        {
            PreviewSurface.ClearValue(CursorProperty);
            PreviewSurface.ClearValue(ForceCursorProperty);
        }
    }

    // Esc stops clip analysis, LLM prompt gathering, or Pick neutral, unless an open dropdown should close instead.
    private bool CancelEditorTool(KeyEventArgs e)
    {
        if (e.Key != Key.Escape || Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true } or ComboBoxItem)
            return false;
        if (Editor.IsMatchingColor)
            Editor.CancelColorMatch();
        else if (Editor.IsAnalyzingClip)
            Editor.CancelClipAnalysis();
        else if (Editor.IsGatheringLlmPrompt)
            Editor.CancelLlmPrompt();
        else if (Editor.IsPickingNeutral)
            Editor.IsPickingNeutral = false;
        else if (Editor.IsEditingSubject)
            Editor.IsEditingSubject = false;
        else
            return false;
        e.Handled = true;
        return true;
    }

    private void Preview_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        PreviewSurface.Focus();
        if (!Editor.CanScrub)
            return;
        Editor.PausePlayback();
        scrubStartX = e.GetPosition(PreviewSurface).X;
        scrubStartSeconds = Editor.VideoPosition;
        scrubbing = PreviewSurface.CaptureMouse();
        PreviewSurface.Focus();
        e.Handled = true;
    }

    private void Preview_MouseMove(object sender, MouseEventArgs e)
    {
        if (dragSubject is not null)
            MoveSubject(e.GetPosition(EditedPreviewImage));
        if (scrubbing && Editor.CanScrub && PreviewSurface.ActualWidth > 0)
            Editor.ScrubFromDrag(scrubStartSeconds,
                (e.GetPosition(PreviewSurface).X - scrubStartX) / PreviewSurface.ActualWidth);
    }

    private void Preview_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!scrubbing && dragSubject is null)
            return;
        Preview_MouseMove(sender, e);
        scrubbing = false;
        PreviewSurface.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void Preview_LostMouseCapture(object sender, MouseEventArgs e)
    {
        scrubbing = false;
        if (dragSubject is not null)
        {
            dragSubject = null;
            Editor.EndEdit();
        }
    }

    private void PreviewCut_Click(object sender, RoutedEventArgs e) => Editor.ToggleCutPreview();

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = Editor.CanOpen && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (Editor.CanOpen && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
            await Editor.LoadAsync(paths[0]);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (VideoTimeline.ContextMenu.IsOpen || CancelEditorTool(e) || VideoTransportBar.HandleReviewKey(Editor, e)
            || Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.Enter or Key.Space
                && (WorkingFolderLink.IsKeyboardFocused || PreviewViewButton.IsKeyboardFocused || PinReferenceButton.IsKeyboardFocused
                    || PreviewCutButton.IsKeyboardFocused || ScenePresets.IsKeyboardFocusWithin))
            return;
        if (e.Key == Key.F1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (!e.IsRepeat)
                ShowHelp();
            e.Handled = true;
        }
        else if (e.Key == Key.F12 && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (!e.IsRepeat)
                ToggleFullscreen();
            e.Handled = true;
        }
        else if (e.IsRepeat && Keyboard.Modifiers == ModifierKeys.Alt && (e.Key == Key.D || e.SystemKey == Key.D))
        {
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.O)
        {
            OpenFolder_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O)
        {
            Open_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.S)
        {
            Export_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.A)
        {
            if (!e.IsRepeat)
                ToggleFileActivity();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.K)
        {
            if (!e.IsRepeat)
                ShowLlmConnection();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.L)
        {
            if (!e.IsRepeat)
                LlmPrompt_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.F)
        {
            if (!e.IsRepeat)
                ShowStarred();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.I)
        {
            if (!e.IsRepeat)
                ShowIdentify();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.M)
        {
            if (!e.IsRepeat)
                ShowMetadata();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.S
            && Keyboard.FocusedElement is not (System.Windows.Controls.Primitives.TextBoxBase or ComboBox))
        {
            if (!e.IsRepeat)
                Editor.ToggleStar();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Enter
            && Keyboard.FocusedElement is not (System.Windows.Controls.Primitives.TextBoxBase or ComboBox))
        {
            e.Handled = true;
            if (!e.IsRepeat && Editor.CanReview)
                _ = QuickSaveAsync();
        }
        else if (Keyboard.Modifiers == ModifierKeys.Shift && e.Key == Key.Space
            && Keyboard.FocusedElement is not (System.Windows.Controls.Primitives.TextBoxBase or ComboBox or Slider
                or System.Windows.Controls.Primitives.ToggleButton))
        {
            if (Editor.IsVideo)
            {
                e.Handled = true;
                if (!e.IsRepeat && Editor.CanReview)
                    KeepAsIsYouTube_Click(this, new RoutedEventArgs());
            }
        }
        else if (Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.Delete or Key.Space or Key.Enter
            && Keyboard.FocusedElement is not (System.Windows.Controls.Primitives.TextBoxBase or ComboBox or Slider
                or System.Windows.Controls.Primitives.ToggleButton))
        {
            e.Handled = true;
            if (e.IsRepeat || !Editor.CanReview)
                return;
            if (e.Key == Key.Delete)
                Delete_Click(this, new RoutedEventArgs());
            else if (e.Key == Key.Space)
                KeepAsIs_Click(this, new RoutedEventArgs());
            else
                KeepCorrected_Click(this, new RoutedEventArgs());
        }
        else if (Editor.CanPlay && Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.P
            && Keyboard.FocusedElement is not (System.Windows.Controls.Primitives.TextBoxBase or ComboBox))
        {
            if (!e.IsRepeat)
                Editor.TogglePlayback();
            e.Handled = true;
        }
        else if (Editor.IsVideo && Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.OemOpenBrackets or Key.OemCloseBrackets
            && Keyboard.FocusedElement is not (System.Windows.Controls.Primitives.TextBoxBase or ComboBox))
        {
            if (!e.IsRepeat)
            {
                if (e.Key == Key.OemOpenBrackets)
                    Editor.TrimVideoLeft();
                else
                    Editor.TrimVideoRight();
            }
            e.Handled = true;
        }
        else if (!SplitPosition.IsKeyboardFocusWithin && Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.Left or Key.Right)
        {
            if (e.Key == Key.Left && Editor.CanPrevious)
                Previous_Click(this, new RoutedEventArgs());
            else if (e.Key == Key.Right && Editor.CanNext)
                Next_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (Editor.CanScrub && PreviewSurface.IsKeyboardFocusWithin
            && Keyboard.Modifiers == ModifierKeys.Shift && e.Key is Key.Left or Key.Right)
        {
            Editor.VideoPosition += e.Key == Key.Right ? 1 : -1;
            e.Handled = true;
        }
    }
}
