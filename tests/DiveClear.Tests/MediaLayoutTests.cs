using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DiveClear.App;
using DiveClear.Core;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task RunMediaLayoutTests()
    {
        await TestAsync("File navigation icons move by file, visible page, and filtered endpoints in docked and floating ribbons", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "navigation icons");
            Directory.CreateDirectory(folder);
            string photo = CreateFixture("navigation-photo.png", 40, 30);
            for (int i = 0; i < 12; i++)
                File.Copy(photo, Path.Combine(folder, $"{i:00}-photo.png"));
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=32x24:rate=5:duration=2",
                    "-c:v", "libx264", "-pix_fmt", "yuv420p", Path.Combine(folder, "12-video.mp4")]);
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                var ribbon = (ListBox)window.FindName("MediaRibbon");
                var first = (Button)window.FindName("FirstMediaButton");
                var previousPage = (Button)window.FindName("PreviousPageButton");
                var previous = (Button)window.FindName("PreviousMediaButton");
                var next = (Button)window.FindName("NextMediaButton");
                var nextPage = (Button)window.FindName("NextPageButton");
                var last = (Button)window.FindName("LastMediaButton");
                var buttons = new[] { first, previousPage, previous, next, nextPage, last };
                Check(buttons.All(button => !button.IsEnabled), "File navigation was enabled without a folder.");
                await editor.OpenFolderAsync(folder);
                await editor.ThumbnailsLoaded;
                void CheckRibbonHelp()
                {
                    var help = window.RibbonHelpButton;
                    int selected = editor.SelectedMediaIndex;
                    var settings = EditorSettings(editor);
                    Check(help.IsVisible && help.Focus(), "The file ribbon help button was not accessible.");
                    help.IsChecked = true;
                    window.RibbonHelpPopup.Child.UpdateLayout();
                    Check(window.RibbonHelpPopup.IsOpen && window.RibbonHelpPopup.PlacementTarget == help
                        && window.RibbonTrimHelp.IsVisible == editor.IsVideo, "The ribbon guide did not match the current media.");
                    var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(help), Environment.TickCount, Key.Escape)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    help.RaiseEvent(escape);
                    Check(escape.Handled && !window.RibbonHelpPopup.IsOpen && editor.SelectedMediaIndex == selected
                        && EditorSettings(editor) == settings, "Closing ribbon help changed the selection or edits.");
                }
                CheckRibbonHelp();
                async Task Click(Button button)
                {
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await window.MediaNavigationTask;
                    await WaitForPreview(editor);
                    window.UpdateLayout();
                    window.FloatingMediaRibbonWindow?.UpdateLayout();
                }
                for (int floating = 0; floating < 2; floating++)
                {
                    if (floating == 1)
                    {
                        ((Button)window.FindName("FloatMediaRibbonButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        window.FloatingMediaRibbonWindow!.Width = window.FloatingMediaRibbonWindow.MinWidth;
                    }
                    foreach (int width in new[] { 460, 310 })
                    {
                        ribbon.Width = width;
                        await Click(first);
                        int page = width == 460 ? 3 : 2;
                        Check(editor.SelectedMediaIndex == 0 && !first.IsEnabled && !previous.IsEnabled && !previousPage.IsEnabled,
                            "Start navigation or its boundary controls were incorrect.");
                        await Click(next);
                        Check(editor.SelectedMediaIndex == 1, "The right icon did not move one file.");
                        await Click(previous);
                        Check(editor.SelectedMediaIndex == 0, "The left icon did not move one file.");
                        await Click(nextPage);
                        Check(editor.SelectedMediaIndex == page, $"A {width}-pixel ribbon did not advance {page} files.");
                        await Click(nextPage);
                        await Click(previousPage);
                        Check(editor.SelectedMediaIndex == page, "The page-left icon did not reverse one page.");
                        await Click(last);
                        Check(editor.SelectedMediaIndex == 12 && editor.IsVideo && editor.IsPlaying
                            && !last.IsEnabled && !next.IsEnabled && !nextPage.IsEnabled,
                            "End navigation did not open the last video or disable forward controls.");
                        editor.PausePlayback();
                        await Click(nextPage);
                        Check(editor.SelectedMediaIndex == 12, "Page navigation ran past the end.");
                        await Click(previousPage);
                        Check(editor.SelectedMediaIndex == 12 - page && !editor.IsVideo,
                            "Page-left from the last video did not select the expected photo.");
                        await Click(first);
                        await editor.SelectMediaAsync(11);
                        await Click(nextPage);
                        Check(editor.SelectedMediaIndex == 12, "A partial last page did not clamp to the final item.");
                        editor.PausePlayback();
                        await editor.SelectMediaAsync(1);
                        await Click(previousPage);
                        Check(editor.SelectedMediaIndex == 0, "A partial first page did not clamp to the first item.");
                        var owner = Window.GetWindow(ribbon);
                        Check(buttons.All(button => button.IsVisible && button.Content is System.Windows.Shapes.Path
                            && button.TranslatePoint(new Point(button.ActualWidth, button.ActualHeight), owner).X <= owner.ActualWidth),
                            "Navigation icons disappeared or were clipped in the narrow ribbon window.");
                    }
                }
                await Click(last);
                editor.PausePlayback();
                CheckRibbonHelp();
                editor.ShowPhotos = false;
                window.FloatingMediaRibbonWindow!.UpdateLayout();
                Check(editor.MediaItems.Count == 1 && buttons.All(button => !button.IsEnabled),
                    "A single filtered item retained active navigation controls.");
                editor.ShowVideos = false;
                Check(editor.MediaItems.Count == 0 && buttons.All(button => !button.IsEnabled),
                    "An empty filtered list retained active navigation controls.");
                editor.ShowPhotos = true;
                Check(editor.SelectedMediaIndex == -1 && first.IsEnabled,
                    "First-file navigation was unavailable when the current video was filtered out.");
                await Click(first);
                await Click(last);
                Check(editor.SelectedMediaIndex == 11 && !editor.IsVideo, "Endpoints did not respect the photo-only filter.");
                await Click(first);
                ribbon.Width = 460;
                var preview = editor.Preview;
                File.Delete(Path.Combine(folder, "03-photo.png"));
                await Click(nextPage);
                Check(editor.SelectedMediaIndex == 0 && ReferenceEquals(editor.Preview, preview)
                    && editor.Status.StartsWith("Could not open", StringComparison.Ordinal),
                    "A failed page destination replaced the current file or preview.");
            }
            finally { window.Close(); }
        });

        await TestAsync("How it works opens with screenshot placeholders and preserves descriptions when screenshots are added", async () =>
        {
            var window = new MainWindow();
            HelpWindow? custom = null;
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                window.UpdateLayout();
                var helpButton = (Button)window.FindName("HelpButton");
                Check(window.Editor.IsEmpty && helpButton.IsVisible && helpButton.IsEnabled,
                    "The start screen did not show How it works.");
                helpButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var help = window.HelpWindow ?? throw new InvalidOperationException("How it works did not open.");
                help.UpdateLayout();
                double helpWidth = help.Width;
                foreach (double width in new[] { helpWidth, help.MinWidth })
                {
                    help.Width = width;
                    help.UpdateLayout();
                    var diagram = help.WorkflowDiagramImage;
                    Check(help.WorkflowDiagram is { PixelWidth: > 1000, PixelHeight: > 0 } source
                        && help.WorkflowDiagramPanel.IsVisible && diagram.IsVisible && diagram.ActualWidth > 0
                        && ReferenceEquals(diagram.Source, source)
                        && diagram.Stretch == Stretch.Uniform
                        && Math.Abs(diagram.ActualWidth / diagram.ActualHeight - (double)source.PixelWidth / source.PixelHeight) < 0.02
                        && RenderOptions.GetBitmapScalingMode(diagram) == BitmapScalingMode.HighQuality
                        && help.WorkflowIntro.TranslatePoint(new Point(0, help.WorkflowIntro.ActualHeight), help).Y
                            <= help.WorkflowDiagramPanel.TranslatePoint(new Point(), help).Y
                        && help.WorkflowDiagramPanel.TranslatePoint(new Point(0, help.WorkflowDiagramPanel.ActualHeight), help).Y
                            <= help.OverviewSlot.TranslatePoint(new Point(), help).Y,
                        "The shipped workflow diagram was missing, cropped, or not between the introduction and overview at the current help width.");
                }
                help.Width = helpWidth;
                help.UpdateLayout();
                var placeholders = FindVisuals<Grid>(help).Where(grid => grid.IsVisible
                    && System.Windows.Automation.AutomationProperties.GetAutomationId(grid) == "HelpPlaceholder").ToList();
                int missing = help.Screenshots.Count(screenshot => !screenshot.HasImage);
                Check(help.IsVisible && help.Owner == window && help.Steps.Count == 5 && placeholders.Count == missing
                    && (missing == 0 ? help.ScreenshotStatus.Text.Length == 0
                        : help.ScreenshotStatus.Text.StartsWith($"{missing} of 6 screenshots", StringComparison.Ordinal))
                    && help.Screenshots.Where(screenshot => !screenshot.HasImage).All(screenshot =>
                        FindVisuals<TextBlock>(help).Any(text => text.IsVisible && text.Text == screenshot.RelativePath))
                    && help.OpenFolderButton.IsVisible && help.Keys.Any(key => key.Keys.SequenceEqual(["F1"])),
                    $"How it works did not list five steps with {missing} missing-image placeholders ({placeholders.Count}).");
                var headerHelp = (Button)window.FindName("HeaderHelpButton");
                Check(headerHelp.IsVisible && headerHelp.IsEnabled, "The header did not show an enabled help button.");
                headerHelp.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(window.OwnedWindows.OfType<HelpWindow>().Count() == 1, "How it works opened a second window.");
                var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(help), Environment.TickCount, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                help.RaiseEvent(escape);
                Check(escape.Handled && !help.IsVisible && window.HelpWindow is null, "Escape did not close How it works.");

                string helpFolder = Path.Combine(TemporaryDirectory, "help screenshots");
                Directory.CreateDirectory(helpFolder);
                File.Move(CreateFixture("help-overview.png", 1920, 720), Path.Combine(helpFolder, "00-overview-annotated.png"));
                File.Move(CreateFixture("help-shot.png", 1600, 900), Path.Combine(helpFolder, "01-auto-correction.png"));
                File.Move(CreateFixture("help-rgb.png", 664, 824), Path.Combine(helpFolder, "02-rgb-balance.png"));
                File.Move(CreateFixture("help-video-controls.png", 2000, 220), Path.Combine(helpFolder, "04-decide.png"));
                custom = new HelpWindow(helpDirectory: helpFolder) { Owner = window };
                custom.Show();
                custom.UpdateLayout();
                Check(!custom.HasWorkflowDiagram && custom.WorkflowDiagramPanel.Visibility == Visibility.Collapsed,
                    "A missing optional workflow diagram left an empty panel in Help.");
                Check(custom.WorkflowIntro.IsVisible && custom.WorkflowIntro.ActualHeight > 0
                    && custom.WorkflowIntro.TranslatePoint(new Point(0, custom.WorkflowIntro.ActualHeight), custom).Y
                        <= custom.OverviewSlot.TranslatePoint(new Point(), custom).Y,
                    "The workflow introduction was not visible above the annotated overview.");
                var shot = custom.Steps[0].Screenshot;
                var shown = FindVisuals<Image>(custom).SingleOrDefault(image => ReferenceEquals(image.Source, shot.Image));
                Check(shot.Image is { PixelWidth: 1600, PixelHeight: 900 } && shown is { IsVisible: true, ActualWidth: > 0 }
                    && Math.Abs(shown.ActualWidth / shown.ActualHeight - 16.0 / 9) < 0.02
                    && RenderOptions.GetBitmapScalingMode(shown) == BitmapScalingMode.HighQuality
                    && custom.ScreenshotStatus.Text.StartsWith("2 of 6", StringComparison.Ordinal) && !custom.OpenFolderButton.IsVisible,
                    "An added screenshot did not replace its placeholder at full resolution.");
                var rgb = custom.Steps[1].Screenshot;
                var rgbImage = FindVisuals<Image>(custom).Single(image => ReferenceEquals(image.Source, rgb.Image));
                Check(rgb.Image is { PixelWidth: 664, PixelHeight: 824 } && rgbImage.IsVisible
                    && Math.Abs(rgbImage.ActualWidth / rgbImage.ActualHeight - 664.0 / 824) < 0.02,
                    "The RGB parade screenshot did not load in Step 2 with its portrait aspect ratio.");
                var videoControls = custom.Steps[3].Screenshot;
                var videoImage = FindVisuals<Image>(custom).Single(image => ReferenceEquals(image.Source, videoControls.Image));
                var videoSlot = FindVisuals<ContentPresenter>(custom).Single(presenter => ReferenceEquals(presenter.Content, videoControls));
                var videoCard = (Grid)VisualTreeHelper.GetParent(videoSlot);
                Check(videoImage.IsVisible && videoImage.ActualWidth >= videoCard.ActualWidth * 0.99
                    && Math.Abs(videoImage.ActualHeight - videoImage.ActualWidth * 220.0 / 2000) < 1,
                    $"The wide video-controls screenshot did not span the Step 4 card without cropping: "
                    + $"image {videoImage.ActualWidth}x{videoImage.ActualHeight}, card width {videoCard.ActualWidth}, "
                    + $"slot {videoSlot.ActualWidth}x{videoSlot.ActualHeight}, column {Grid.GetColumn(videoSlot)}, span {Grid.GetColumnSpan(videoSlot)}.");
                foreach (var screenshot in new[] { custom.Overview, shot, rgb, videoControls })
                {
                    var image = FindVisuals<Image>(custom).Single(item => ReferenceEquals(item.Source, screenshot.Image));
                    var text = FindVisuals<TextBlock>(custom).Single(item => item.IsVisible && item.Text == screenshot.Capture);
                    Check(image.IsVisible && text.ActualHeight > 0
                        && text.TranslatePoint(new Point(), custom).Y >= image.TranslatePoint(new Point(0, image.ActualHeight), custom).Y
                        && FindVisuals<TextBlock>(custom).Any(item => item.IsVisible && item.Text == screenshot.RelativePath)
                        && FindVisuals<TextBlock>(custom).Any(item => item.IsVisible && item.Text == screenshot.SizeHint),
                        "Adding a screenshot hid its description, file name, or size information.");
                }
            }
            finally
            {
                custom?.Close();
                window.Close();
            }
        });

        await TestAsync("About opens beside Open folder, displays the logo, and closes without disturbing edits", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "about dialog");
            Directory.CreateDirectory(folder);
            File.Copy(CreateFixture("about-photo.png", 40, 30), Path.Combine(folder, "photo.png"));
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                await window.Editor.OpenFolderAsync(folder);
                await window.Editor.ThumbnailsLoaded;
                window.Editor.Exposure = 0.5;
                await WaitForPreview(window.Editor);
                var preview = window.Editor.Preview;
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                window.UpdateLayout();
                var about = (Button)window.FindName("AboutButton");
                var headerHelp = (Button)window.FindName("HeaderHelpButton");
                var connection = (Button)window.FindName("LlmConnectionButton");
                var open = (Button)window.FindName("OpenFolderButton");
                Rect Bounds(FrameworkElement element) => element.TransformToAncestor(window).TransformBounds(new Rect(element.RenderSize));
                var appIcon = FindVisuals<Image>(window).Single(image =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(image) == "AppIcon");
                var branding = (FrameworkElement)VisualTreeHelper.GetParent(appIcon);
                var toolbar = (FrameworkElement)VisualTreeHelper.GetParent(open);
                var aiGroup = (Border)window.FindName("AiGroup");
                foreach (double width in new[] { window.MinWidth, 1400 })
                {
                    window.Width = width;
                    window.UpdateLayout();
                    var header = (Grid)window.FindName("HeaderGrid");
                    var identify = (Button)window.FindName("IdentifyButton");
                    var orderedActions = new FrameworkElement[]
                    {
                        (Button)window.FindName("StarredButton"), (Button)window.FindName("FileActivityButton"),
                        aiGroup, open, connection, (FrameworkElement)window.FindName("PanelToolsButton")
                    };
                    Check(orderedActions.Zip(orderedActions.Skip(1)).All(pair => Bounds(pair.First).Right <= Bounds(pair.Second).Left),
                        "Header actions were not ordered View Starred, Activity, AI, Open folder, Configure, Files, Adjustments.");
                    Check(connection.IsVisible && connection.IsEnabled && !connection.IsDescendantOf(aiGroup)
                        && (width == window.MinWidth ? Bounds(window.LlmPromptButton).Bottom <= Bounds(window.AiPhotoButton).Top
                            : Bounds(window.LlmPromptButton).Right <= Bounds(window.AiPhotoButton).Left)
                        && identify.IsDescendantOf(aiGroup)
                        && FindVisuals<Button>(aiGroup).All(button => Bounds(aiGroup).Contains(Bounds(button)))
                        && FindVisuals<Button>(toolbar).All(button => Bounds(header).Contains(Bounds(button)))
                        && about.IsVisible && about.IsEnabled && Bounds(about).Left >= Bounds(open).Right + 7
                        && headerHelp.IsVisible && headerHelp.IsEnabled && Bounds(headerHelp).Left >= Bounds(about).Right + 7
                        && Bounds(headerHelp).Right <= window.ActualWidth - 20 && Bounds(branding).Right <= Bounds(toolbar).Left,
                        $"The AI group or About/help icons are clipped, misplaced, or overlapping with a folder open: "
                        + $"AI {Bounds(aiGroup)}, open {Bounds(open)}, About {Bounds(about)}, help {Bounds(headerHelp)}, "
                        + $"branding {Bounds(branding)}, toolbar {Bounds(toolbar)}, window width {window.ActualWidth}.");
                }
                window.Width = window.MinWidth;
                window.UpdateLayout();
                headerHelp.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(window.HelpWindow is { IsVisible: true } && window.HelpWindow.Owner == window
                    && ReferenceEquals(window.Editor.Preview, preview) && window.Editor.Exposure == 0.5,
                    "The header help button did not open the guide without disturbing the edit.");
                window.HelpWindow!.Close();
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    int closeMode = attempt;
                    var inspect = window.Dispatcher.InvokeAsync(() =>
                    {
                        var dialog = window.OwnedWindows.OfType<AboutWindow>().Single();
                        try
                        {
                            dialog.UpdateLayout();
                            var logo = FindVisuals<Image>(dialog).Single(image => image != dialog.DummyVenmoQr);
                            Check(dialog.IsVisible && dialog.Owner == window && !dialog.ShowInTaskbar
                                && logo.Source is BitmapSource { PixelWidth: > 0, PixelHeight: > 0 }
                                && logo.IsVisible && logo.ActualWidth > 0 && logo.ActualHeight > 0,
                                "The About dialog did not open with its owner and a rendered SeaClear logo.");
                            Check(dialog.DiveSupportText.Text.Length > 0
                                && !dialog.DiveSupportText.Inlines.OfType<System.Windows.Documents.Hyperlink>().Any()
                                && dialog.DummyVenmoQr.Source is System.Windows.Media.DrawingImage && dialog.DummyVenmoQr.IsVisible
                                && FindVisuals<TextBlock>(dialog).Any(text => text.Text.Contains("Demo QR only")),
                                "The About support card lacked its plain diving text, decorative QR, or placeholder notice.");
                            Check(System.Text.RegularExpressions.Regex.IsMatch(dialog.VersionText.Text, @"^Version \d{2}\.\d{4}\.\d{4}$")
                                && dialog.VersionText.Text == $"Version {AboutWindow.AppVersion}"
                                && System.Text.RegularExpressions.Regex.IsMatch(dialog.BuildTimeText.Text,
                                    @"^Built \d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} \(\d{2}:\d{2}:\d{2} UTC\)$"),
                                $"About version or build timestamp was missing or malformed: '{dialog.VersionText.Text}' / '{dialog.BuildTimeText.Text}'.");
                            Check(FindVisuals<TextBlock>(dialog).All(text =>
                                text.TranslatePoint(new Point(0, text.ActualHeight), dialog).Y <= dialog.ActualHeight),
                                "The About explanation is clipped.");
                            if (closeMode == 0)
                                ((Button)dialog.FindName("CloseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            else
                            {
                                var escape = new KeyEventArgs(Keyboard.PrimaryDevice,
                                    PresentationSource.FromVisual(dialog), Environment.TickCount, Key.Escape)
                                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                                dialog.RaiseEvent(escape);
                                Check(escape.Handled, "Escape did not close the About dialog.");
                            }
                            Check(!dialog.IsVisible, "The About dialog remained open after closing.");
                        }
                        finally { if (dialog.IsVisible) dialog.Close(); }
                    }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    about.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await inspect.Task;
                    Check(!window.OwnedWindows.OfType<AboutWindow>().Any() && window.Editor.Exposure == 0.5
                        && window.Editor.SelectedMediaIndex == 0 && ReferenceEquals(window.Editor.Preview, preview),
                        "Closing About left a dialog behind or changed the current photo and edits.");
                }
            }
            finally { window.Close(); }
        });
        await TestAsync("Wheel and trackpad scrolling browse docked and floating thumbnails without changing the open video", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "ribbon scrolling");
            Directory.CreateDirectory(folder);
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=32x24:rate=5:duration=2",
                    "-c:v", "libx264", "-pix_fmt", "yuv420p", Path.Combine(folder, "00-video.mp4")]);
            string photo = CreateFixture("ribbon-scroll.png", 40, 30);
            for (int i = 1; i <= 12; i++)
                File.Copy(photo, Path.Combine(folder, $"{i:00}-photo.png"));
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.OpenFolderAsync(folder);
                editor.PausePlayback();
                await editor.ThumbnailsLoaded;
                editor.Exposure = 0.5;
                await WaitForPreview(editor);
                var preview = editor.Preview;
                double frame = editor.FramePosition;
                string file = editor.FileName;
                var ribbon = (ListBox)window.FindName("MediaRibbon");
                ribbon.Width = 400;
                for (int floating = 0; floating < 2; floating++)
                {
                    if (floating == 1)
                        ((Button)window.FindName("FloatMediaRibbonButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    window.UpdateLayout();
                    window.FloatingMediaRibbonWindow?.UpdateLayout();
                    await Task.Delay(30);
                    var viewer = FindVisuals<ScrollViewer>(ribbon).Single();
                    void Wheel(int delta) => ribbon.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
                    { RoutedEvent = Mouse.PreviewMouseWheelEvent });
                    var source = (HwndSource)PresentationSource.FromVisual(ribbon);
                    void HorizontalWheel(int delta, Point position)
                    {
                        long coordinates = ((long)(ushort)(short)position.Y << 16) | (ushort)(short)position.X;
                        SendMessage(source.Handle, 0x020E, (nint)(delta << 16), (nint)coordinates);
                    }
                    Point inside = ribbon.PointToScreen(new Point(ribbon.ActualWidth / 2, ribbon.ActualHeight / 2));
                    viewer.ScrollToLeftEnd();
                    await Task.Delay(30);
                    Wheel(-120);
                    await Task.Delay(30);
                    double notch = viewer.HorizontalOffset;
                    Check(notch > 0, "A downward mouse wheel did not browse toward later thumbnails.");
                    Wheel(120);
                    await Task.Delay(30);
                    Check(viewer.HorizontalOffset == 0, "An upward mouse wheel did not return toward earlier thumbnails.");
                    Wheel(-15);
                    Wheel(-15);
                    await Task.Delay(30);
                    Check(Math.Abs(viewer.HorizontalOffset - notch / 4) < 1,
                        "Small trackpad deltas were rounded away or a rapid scroll event was lost.");
                    viewer.ScrollToLeftEnd();
                    await Task.Delay(30);
                    HorizontalWheel(15, inside);
                    HorizontalWheel(15, inside);
                    await Task.Delay(30);
                    Check(Math.Abs(viewer.HorizontalOffset - notch / 4) < 1,
                        "Native horizontal trackpad scrolling did not preserve small, consecutive deltas.");
                    HorizontalWheel(-30, inside);
                    await Task.Delay(30);
                    Check(viewer.HorizontalOffset == 0, "Horizontal trackpad scrolling ran in the wrong direction.");
                    HorizontalWheel(120, ribbon.PointToScreen(new Point(0, -20)));
                    await Task.Delay(30);
                    Check(viewer.HorizontalOffset == 0, "A horizontal gesture outside the ribbon scrolled its thumbnails.");
                    HorizontalWheel(32760, inside);
                    await Task.Delay(30);
                    Check(viewer.HorizontalOffset == viewer.ScrollableWidth, "Scrolling did not reach the final thumbnails.");
                    Wheel(-120);
                    await Task.Delay(30);
                    Check(viewer.HorizontalOffset == viewer.ScrollableWidth, "Scrolling beyond the end wrapped or moved the ribbon.");
                    HorizontalWheel(-32760, inside);
                    await Task.Delay(30);
                    Wheel(120);
                    await Task.Delay(30);
                    Check(viewer.HorizontalOffset == 0, "Scrolling beyond the start moved the ribbon.");
                    Check(editor.IsVideo && !editor.IsPlaying && !editor.IsBusy && editor.SelectedMediaIndex == 0
                        && ribbon.SelectedIndex == 0 && editor.FileName == file && editor.FramePosition == frame
                        && editor.Exposure == 0.5 && ReferenceEquals(editor.Preview, preview),
                        "Browsing thumbnails opened media, changed edits, or disturbed the paused video.");
                }
            }
            finally { window.Close(); }
        });
        await RunParadeClippingTests();
        await TestAsync("Video info shows the container capture time in UTC, or says the date is unknown", async () =>
        {
            string tagged = Path.Combine(TemporaryDirectory, "dated-video.mp4");
            string untagged = Path.Combine(TemporaryDirectory, "undated-video.mp4");
            foreach (var (path, tags) in new[] { (tagged, new[] { "-metadata", "creation_time=2024-05-06T07:08:09Z" }), (untagged, []) })
                await RunVideoToolAsync("ffmpeg",
                    ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=32x24:rate=5:duration=1", .. tags,
                        "-c:v", "libx264", "-pix_fmt", "yuv420p", path]);
            using var editor = new EditorViewModel();
            await editor.LoadAsync(tagged);
            Check(editor.Metadata.Contains("00:00:01.000 | Taken 2024-05-06 07:08:09 UTC | MP4", StringComparison.Ordinal),
                $"The video capture time was missing, not UTC, or misplaced: {editor.Metadata}");
            await editor.LoadAsync(untagged);
            Check(editor.Metadata.Contains("| Date unknown |", StringComparison.Ordinal) && !editor.Metadata.Contains("Taken", StringComparison.Ordinal),
                $"A video without a capture time did not say the date is unknown: {editor.Metadata}");
        });
        await TestAsync("Side-by-side comparison outlines the original's RGB parade over the corrected parade", async () =>
        {
            byte[] column = new byte[1000 * 4];
            for (int i = 0; i < 1000; i++)
                (column[i * 4], column[i * 4 + 1], column[i * 4 + 2], column[i * 4 + 3]) = (30, 60, 100, 255);
            column[2] = 250;
            short[] trimmed = new short[3 * RgbParade.Columns * 2];
            RgbParadeControl.CalculateEnvelope(RgbParade.Calculate(column, 1, 1000), trimmed);
            Check(trimmed[0] == 100 && trimmed[1] == 100 && trimmed[2] == -1
                && trimmed[RgbParade.Columns * 2] == 60 && trimmed[2 * RgbParade.Columns * 2 + 1] == 30,
                "The ghost outline was stretched by a stray pixel or filled an empty column.");

            string video = Path.Combine(TemporaryDirectory, "ghost-parade.mp4");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=64x48:rate=10:duration=3",
                    "-c:v", "libx264", "-pix_fmt", "yuv420p", video]);
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                var chart = (RgbParadeControl)window.FindName("ParadeChart");
                var caption = (TextBlock)window.FindName("ScopeCaption");
                var toggle = (CheckBox)window.FindName("ParadeOutlineToggle");
                async Task WaitForGhost(bool expected)
                {
                    var timer = Stopwatch.StartNew();
                    while ((expected ? !ReferenceEquals(chart.RenderedGhostSource, editor.OriginalPreview)
                            || chart.RenderedVersion != editor.PreviewVersion || chart.GhostRange(0, 0) is null
                            : chart.GhostRange(0, 0) is not null) && timer.Elapsed < TimeSpan.FromSeconds(10))
                        await Task.Delay(20);
                }
                byte[] Render()
                {
                    window.UpdateLayout();
                    int width = (int)chart.ActualWidth, height = (int)chart.ActualHeight;
                    var visual = new DrawingVisual();
                    using (var context = visual.RenderOpen())
                        context.DrawRectangle(new VisualBrush(chart), null, new Rect(0, 0, width, height));
                    var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(visual);
                    byte[] result = new byte[width * height * 4];
                    bitmap.CopyPixels(result, width * 4, 0);
                    return result;
                }

                await editor.LoadAsync(CreateFixture("ghost-parade.png", 80, 60));
                editor.Comparison = ComparisonMode.Single;
                editor.Exposure = -1.5;
                await WaitForPreview(editor);
                await WaitForGhost(false);
                await CheckParadeMatchesPreview(chart, editor);
                window.UpdateLayout();
                Check(chart.GhostRange(0, 0) is null && !caption.IsVisible && !toggle.IsVisible,
                    "A single view outlined another parade or offered the outline option.");
                byte[] plain = Render();
                editor.Comparison = ComparisonMode.Vertical;
                await WaitForGhost(true);
                await CheckParadeMatchesPreview(chart, editor);
                var original = editor.OriginalPreview!;
                short[] expected = new short[3 * RgbParade.Columns * 2];
                RgbParadeControl.CalculateEnvelope(RgbParade.Calculate(ReadPixels(original), original.PixelWidth, original.PixelHeight), expected);
                for (int channel = 0; channel < 3; channel++)
                    for (int c = 0; c < RgbParade.Columns; c++)
                    {
                        int i = (channel * RgbParade.Columns + c) * 2;
                        Check(expected[i] < 0 ? chart.GhostRange(channel, c) is null : chart.GhostRange(channel, c) is (int low, int high) && low == expected[i] && high == expected[i + 1],
                            $"The side-by-side parade outline does not follow the original at channel {channel}, column {c}.");
                    }
                short[] corrected = new short[expected.Length];
                RgbParadeControl.CalculateEnvelope(chart.Parade!, corrected);
                Check(!corrected.SequenceEqual(expected) && chart.GhostDrawn, "The outline traced the corrected frame instead of the original.");
                byte[] outlined = Render();
                int width = (int)chart.ActualWidth;
                var changedPanels = new HashSet<int>();
                for (int i = 0; i < plain.Length; i += 4)
                    if (Math.Abs(plain[i] - outlined[i]) + Math.Abs(plain[i + 1] - outlined[i + 1]) + Math.Abs(plain[i + 2] - outlined[i + 2]) > 60)
                        changedPanels.Add(Math.Clamp((int)((i / 4 % width - 28) * 3 / (width - 29)), 0, 2));
                Check(changedPanels.Count == 3 && !caption.IsVisible && toggle.IsVisible && toggle.IsChecked == true,
                    $"The original outline was not drawn in every channel panel or its option was not shown checked: {changedPanels.Count}");
                var selector = (FrameworkElement)window.FindName("ScopeSelector");
                Check(selector.TranslatePoint(new Point(selector.ActualWidth, 0), toggle).X <= 0
                    && toggle.ActualWidth + toggle.Margin.Left + toggle.Margin.Right >= toggle.DesiredSize.Width - 0.5,
                    "The Original outline option overlaps the scope header or is clipped.");

                toggle.IsChecked = false;
                await WaitForGhost(false);
                Check(!editor.ParadeOutlineEnabled && chart.GhostSource is null && chart.GhostRange(0, 0) is null && toggle.IsVisible,
                    "Unchecking Original outline did not remove the outline.");
                editor.Reset();
                await WaitForPreview(editor);
                Check(!editor.ParadeOutlineEnabled && toggle.IsChecked == false, "Reset turned the original outline back on.");
                toggle.IsChecked = true;
                await CheckParadeMatchesPreview(chart, editor);
                await WaitForGhost(true);
                Check(editor.IsSplit, "Reset left side-by-side comparison.");
                Check(!chart.GhostDrawn && chart.GhostRange(0, 0) is not null,
                    "Neutral corrections drew an outline that only retraces the parade.");

                editor.ScopeIndex = 1;
                window.UpdateLayout();
                Check(chart.GhostSource is null && !toggle.IsVisible && !caption.IsVisible,
                    "The corrected histogram kept a source caption or a parade outline option.");
                editor.Comparison = ComparisonMode.Single;
                editor.ShowOriginal = true;
                window.UpdateLayout();
                Check(caption.IsVisible && caption.Text == "ORIGINAL", "The original histogram lost its source caption.");
                editor.ShowOriginal = false;
                editor.ScopeIndex = 0;
                await WaitForGhost(false);
                Check(chart.GhostSource is null && chart.GhostRange(0, 0) is null && !caption.IsVisible,
                    "Leaving side-by-side comparison kept the original outline.");

                await editor.LoadAsync(video);
                Check(editor.Comparison == ComparisonMode.Vertical, "Videos no longer open side by side.");
                await WaitForGhost(true);
                Check(editor.IsPlaying && chart.GhostRange(0, 0) is not null, "Side-by-side video playback did not outline the original parade.");
                long version = chart.RenderedVersion;
                var playing = Stopwatch.StartNew();
                while (chart.RenderedVersion == version && playing.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(20);
                Check(chart.RenderedVersion != version && ReferenceEquals(chart.RenderedGhostSource, editor.OriginalPreview)
                    && chart.GhostRange(0, 0) is not null, "The original outline stopped following video playback.");
                using var originalLease = editor.AcquirePreviewPixels(editor.OriginalPreview!)!;
                using var editedLease = editor.AcquirePreviewPixels(editor.EditedPreview!)!;
                byte[] heldOriginal = ReadPixels(editor.OriginalPreview!);
                byte[] heldEdited = ReadPixels(editor.EditedPreview!);
                long start = editor.PreviewVersion;
                playing.Restart();
                while (editor.PreviewVersion - start < 12 && playing.Elapsed < TimeSpan.FromSeconds(10))
                    await Task.Delay(20);
                Check(editor.PreviewVersion - start >= 12 && originalLease.Pixels.AsSpan().SequenceEqual(heldOriginal)
                    && editedLease.Pixels.AsSpan().SequenceEqual(heldEdited),
                    "Playback stalled or recycled pixels while the parade still held the displayed frames.");
                Check(chart.BitmapSnapshots == 0, "The editor parade copied a display bitmap on the UI thread.");
            }
            finally { window.Close(); }
        });
        await TestAsync("RGB parade remains a live display without hover input or image highlights; image inspection still works", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.LoadAsync(CreateFixture("passive-parade.png", 80, 60));
                await WaitForPreview(editor);
                var chart = (RgbParadeControl)window.FindName("ParadeChart");
                await CheckParadeMatchesPreview(chart, editor);
                window.UpdateLayout();
                chart.Cursor = Cursors.Arrow;
                var point = chart.TranslatePoint(new Point(chart.ActualWidth / 2, chart.ActualHeight / 2), window);
                Check(chart.IsVisible && !chart.IsHitTestVisible && window.InputHitTest(point) is not RgbParadeControl
                    && window.FindName("ParadeHighlightImage") is null,
                    "The parade still accepts hover input or retains an image highlight overlay.");
                var image = (Image)window.FindName("EditedPreviewImage");
                Check(window.PixelInspector.Inspect(image, InspectorPoint(window, image, 2, 1), false),
                    "Removing parade highlights disabled inspection over the edited image.");
                CheckInspectorPixel(window.PixelInspector.Inspection!.Current, editor.EditedPreview!, 2, 1);
                Check(chart.Cursor == Cursors.Arrow, "Image inspection changed the parade cursor.");
                editor.Exposure = 0.5;
                await WaitForPreview(editor);
                await CheckParadeMatchesPreview(chart, editor);
            }
            finally { window.Close(); }
        });
        await TestAsync("The compact preview toolbar fits beside the filename and the folder path opens File Explorer", async () =>
        {
            var window = new MainWindow();
            var launched = new List<ProcessStartInfo>();
            window.StartExternalProcess = launched.Add;
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var link = window.WorkingFolderLink;
                var folder = window.LoadedWorkingFolder;
                var pathText = (System.Windows.Documents.Run)link.Inlines.Single();
                window.UpdateLayout();
                Check(!folder.IsVisible, "The folder link appeared without loaded media.");
                string directory = Path.Combine(TemporaryDirectory, "file location, with spaces");
                Directory.CreateDirectory(directory);
                string photo = Path.Combine(directory, "location photo.png");
                File.Copy(CreateFixture("location-photo.png", 40, 30), photo, overwrite: true);
                await window.Editor.LoadAsync(photo);
                await WaitForPreview(window.Editor);
                window.UpdateLayout();
                var nameRow = (FrameworkElement)window.FindName("LoadedFileNameRow");
                Rect Bounds(FrameworkElement element) => element.TransformToAncestor(window).TransformBounds(new Rect(element.RenderSize));
                foreach (double width in new[] { 1280d, window.MinWidth })
                {
                    window.Width = width;
                    window.UpdateLayout();
                    Rect name = Bounds(nameRow), picker = Bounds(window.PreviewViewButton);
                    Rect star = Bounds(window.StarButton), path = Bounds(folder);
                    Check(folder.IsVisible && pathText.Text == directory && folder.Inlines.Single() == link
                        && name.Width > 0 && name.Right <= picker.Left && picker.Right <= star.Left
                        && star.Left - picker.Right < star.Width && path.Top >= name.Bottom - 1
                        && Bounds(window.MediaToolbar).Right <= Bounds(window.PreviewSurface).Right + 1,
                        $"Header at width {width}: path='{pathText.Text}' (expected '{directory}'), visible={folder.IsVisible}, "
                        + $"name={name}, picker={picker}, star={star}, folder={path}, toolbar={Bounds(window.MediaToolbar)}, preview={Bounds(window.PreviewSurface)}.");
                }
                Check(link.Focus(), "The folder path could not receive keyboard focus.");
                var source = PresentationSource.FromVisual(window)!;
                var enter = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                link.RaiseEvent(enter);
                Check(!enter.Handled, "The editor intercepted Enter on the folder link for a review action.");
                enter.RoutedEvent = Keyboard.KeyDownEvent;
                link.RaiseEvent(enter);
                Check(launched.Count == 1 && launched[0].FileName == "explorer.exe" && !launched[0].UseShellExecute
                    && launched[0].Arguments == $"/select,\"{Path.GetFullPath(photo)}\"",
                    "Enter on the folder path did not open File Explorer with the loaded file selected.");
                File.Delete(photo);
                link.RaiseEvent(new RoutedEventArgs(System.Windows.Documents.Hyperlink.ClickEvent));
                Check(launched.Count == 2 && launched[1].Arguments == $"\"{Path.GetFullPath(directory)}\"",
                    "The folder link did not open the containing folder after the file was removed.");
            }
            finally { window.Close(); }
        });
        await TestAsync("Video metadata and grouped transport/keyframes use one compact row without clipping narrow windows", async () =>
        {
            string source = Path.Combine(TemporaryDirectory, "compact-video.mp4");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=64x48:rate=5:duration=2",
                    "-c:v", "libx264", "-pix_fmt", "yuv420p", source]);
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.LoadAsync(source);
                editor.PausePlayback();
                await WaitForPreview(editor);
                window.UpdateLayout();
                var controls = (StackPanel)window.FindName("VideoControls");
                var transport = (WrapPanel)window.FindName("VideoTransportControls");
                var keys = (Border)window.FindName("VideoKeyframeControls");
                editor.ShowKeyframeOptions = true;
                window.UpdateLayout();
                var timeline = (Slider)window.FindName("VideoTimeline");
                var metadata = (TextBlock)window.FindName("VideoMetadata");
                var photoMetadata = (StackPanel)window.FindName("PhotoMetadata");
                var transportBounds = transport.TransformToAncestor(window).TransformBounds(new Rect(transport.RenderSize));
                var keyBounds = keys.TransformToAncestor(window).TransformBounds(new Rect(keys.RenderSize));
                Check(Math.Abs(transportBounds.Top - keyBounds.Top) < 1 && keyBounds.Left >= transportBounds.Right + 12
                    && controls.ActualHeight < 124,
                    "Keyframes were not offset beside playback, or video controls exceed the compact range-summary layout.");
                Check(metadata.IsVisible && metadata.Text == editor.Metadata && !photoMetadata.IsVisible
                    && metadata.TranslatePoint(new Point(), window).Y < timeline.TranslatePoint(new Point(), window).Y
                    && new[] { "64 x 48", "5 fps", "00:00:02.000", "MP4", "MB" }.All(metadata.Text.Contains)
                    && FindVisuals<TextBlock>(window).Count(text => text.IsVisible && text.Text == editor.Metadata) == 1,
                    "Video dimensions/fps/duration/format/size were missing above the timeline or duplicated in the footer.");
                Check(timeline.ToolTip is null && !FindVisuals<TextBlock>(window).Any(text => text.IsVisible
                    && (text.Text.Contains("DRAG TO SCRUB") || text.Text.Contains("Drag left/right to scrub"))),
                    "Scrub instructions still obscure the timeline or use video preview space.");
                ((Button)window.FindName("SetCorrectionKeyframe")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(editor.CorrectionKeyframes.Count > 0, "The moved keyframe button no longer sets a keyframe.");
                var trimLeft = (Button)window.FindName("TrimVideoLeft");
                var trimRight = (Button)window.FindName("TrimVideoRight");
                var restoreTrim = (Button)window.FindName("RestoreVideoTrim");
                Rect Bounds(FrameworkElement element) => element.TransformToAncestor(window).TransformBounds(new Rect(element.RenderSize));
                var timelineBounds = Bounds(timeline);
                Check(trimLeft.IsVisible && trimRight.IsVisible && !restoreTrim.IsVisible
                    && Bounds(trimLeft).Right <= timelineBounds.Left && Bounds(trimRight).Left >= timelineBounds.Right
                    && !trimLeft.IsEnabled && trimRight.IsEnabled,
                    "Trim buttons do not flank the timeline, or Trim left was enabled on the first frame.");
                editor.VideoPosition = 0.8;
                await WaitForPreview(editor);
                window.UpdateLayout();
                Check(trimLeft.IsEnabled, "Trim left stayed disabled after moving past the first frame.");
                trimLeft.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitForPreview(editor);
                editor.VideoPosition = 1.4;
                await WaitForPreview(editor);
                var trimKey = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(window), Environment.TickCount, System.Windows.Input.Key.OemCloseBrackets)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
                window.RaiseEvent(trimKey);
                await WaitForPreview(editor);
                window.UpdateLayout();
                Check(trimKey.Handled && Math.Abs(editor.VideoMinimum - 0.8) < 0.000001
                    && Math.Abs(editor.VideoMaximum - 1.4) < 0.000001 && Math.Abs(editor.VideoTrimEnd - 1.6) < 0.000001,
                    "Trim left/right did not keep the displayed frames as the first and last edited frames.");
                Check(restoreTrim.IsVisible && restoreTrim.IsEnabled && !trimRight.IsEnabled,
                    "Restore full video was hidden after trimming, or Trim right stayed enabled on the last frame.");
                restoreTrim.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitForPreview(editor);
                window.UpdateLayout();
                Check(!editor.IsVideoTrimmed && !restoreTrim.IsVisible, "Restore full video did not undo the trims.");
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                window.UpdateLayout();
                var preview = (Border)window.FindName("PreviewSurface");
                double left = preview.TranslatePoint(new Point(), window).X, right = left + preview.ActualWidth;
                foreach (var control in transport.Children.OfType<Button>().Cast<FrameworkElement>()
                    .Concat(FindVisuals<Button>(keys)).Append((ComboBox)window.FindName("CorrectionKeyframeChoice"))
                    .Append(trimLeft).Append(trimRight))
                {
                    var bounds = control.TransformToAncestor(window).TransformBounds(new Rect(control.RenderSize));
                    Check(control.IsVisible && bounds.Left >= left && bounds.Right <= right && bounds.Bottom <= window.ActualHeight,
                        "A compact playback/keyframe control was clipped at minimum window size.");
                }
                await editor.LoadAsync(CreateFixture("compact-photo.png", 80, 60));
                window.UpdateLayout();
                Check(!controls.IsVisible && photoMetadata.IsVisible,
                    "Compacting video controls removed photo metadata or left video controls visible on a photo.");
            }
            finally { window.Close(); }
        });
        await TestAsync("Controls hide, float and dock without changing playback or duplicating controls", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                string video = Path.Combine(TemporaryDirectory, "controls-pane.mp4");
                await RunVideoToolAsync("ffmpeg",
                    ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=64x48:rate=5:duration=2", "-c:v", "libx264", video]);
                await editor.LoadAsync(video);
                window.UpdateLayout();
                double previewHeight = window.PreviewSurface.ActualHeight;
                void Click(Button button)
                {
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    window.UpdateLayout();
                    window.FloatingControlsWindow?.UpdateLayout();
                }
                window.PanelToolsButton.IsChecked = true;
                window.UpdateLayout();
                Check(window.ToggleControlsButton.IsVisible && window.FloatControlsButton.IsVisible
                    && window.VideoTimeline.IsVisible && window.ReviewControls.IsVisible, "Controls were not available by default.");
                Click(window.ToggleControlsButton);
                Check(!window.VideoTimeline.IsVisible && !window.ReviewControls.IsVisible && window.PreviewSurface.ActualHeight > previewHeight
                    && Equals(window.ToggleControlsButton.Content, "Show") && editor.IsPlaying, "Hiding Controls did not release space or stopped playback.");
                var mini = window.OwnedWindows.OfType<CompactPlaybackWindow>().Single();
                mini.UpdateLayout();
                void CheckAnchored()
                {
                    var preview = window.PreviewSurface.PointToScreen(new Point(window.PreviewSurface.ActualWidth / 2, 0));
                    var bar = mini.PointToScreen(new Point(mini.ActualWidth / 2, mini.ActualHeight));
                    var dpi = VisualTreeHelper.GetDpi(window);
                    Check(Math.Abs(bar.X - preview.X) <= 2 && Math.Abs(preview.Y - bar.Y - 4 * dpi.DpiScaleY) <= 2,
                        $"Expected playback centered above the video: bar bottom center {bar}, preview top center {preview}.");
                }
                CheckAnchored();
                Click(window.ToggleAdjustmentsButton);
                CheckAnchored();
                Click(window.ToggleAdjustmentsButton);
                var buttons = FindVisuals<Button>(mini).ToArray();
                var play = buttons.Single(button => System.Windows.Automation.AutomationProperties.GetAutomationId(button) == "VideoPlaybackToggle");
                Check(mini.IsVisible && !mini.ShowActivated && mini.ActualHeight < 60 && buttons.Length == 6
                    && !FindVisuals<Slider>(mini).Any() && !FindVisuals<TextBlock>(play).Any()
                    && System.Windows.Automation.AutomationProperties.GetName(play) == "Stop", "Hidden video controls did not show a transport-only palette.");
                nint HitTest(Point local)
                {
                    Point screen = mini.PointToScreen(local);
                    int xy = ((int)screen.Y << 16) | ((int)screen.X & 0xffff);
                    return SendMessage(new WindowInteropHelper(mini).Handle, 0x0084, 0, xy);
                }
                Check(HitTest(new Point(10, mini.ActualHeight / 2)) == 2
                    && HitTest(play.TranslatePoint(new Point(play.ActualWidth / 2, play.ActualHeight / 2), mini)) == 1,
                    "The palette grip must drag the window (HTCAPTION) and transport buttons must accept clicks (HTCLIENT).");
                mini.Left += 20;
                double movedLeft = mini.Left;
                Check(window.PlaybackBarSlot.Visibility == Visibility.Collapsed, "Moving the bar left an empty row above the video.");
                Click(play);
                await WaitForPreview(editor);
                Check(!editor.IsPlaying && System.Windows.Automation.AutomationProperties.GetName(play) == "Play",
                    "The mini stop button did not stop this editor's playback.");
                Click(buttons.Single(button => System.Windows.Automation.AutomationProperties.GetAutomationId(button) == "VideoForward5"));
                await WaitForPreview(editor);
                Check(!editor.IsPlaying && Math.Abs(editor.FramePosition - editor.VideoMaximum) < 0.001,
                    "The mini skip button did not seek the paused video.");
                Click(play);
                Click(window.FloatControlsButton);
                var floating = window.FloatingControlsWindow!;
                Check(!mini.IsVisible && floating.Owner == window && floating.IsVisible && !window.ControlsHost.IsVisible && window.VideoTimeline.IsVisible
                    && Window.GetWindow(window.VideoTimeline) == floating && Equals(window.FloatControlsButton.Content, "Dock") && editor.IsPlaying,
                    "Floating hidden controls did not show the original timeline or interrupted playback.");
                editor.PausePlayback();
                await WaitForPreview(editor);
                window.VideoTimeline.Value = 0.8;
                await WaitForPreview(editor);
                Check(Math.Abs(editor.FramePosition - 0.8) < 0.001 && !editor.IsPlaying, "The floating timeline did not seek the editor.");
                Click(window.ToggleControlsButton);
                Check(!floating.IsVisible && Equals(window.ToggleControlsButton.Content, "Show") && mini.IsVisible && Math.Abs(mini.Left - movedLeft) < 1,
                    "Hiding floating Controls did not restore the mini transport at its moved position.");
                PresentationKey(window, Key.F12);
                var fullscreen = window.OwnedWindows.OfType<FullscreenWindow>().Single();
                Check(!mini.IsVisible, "Fullscreen showed duplicate playback controls.");
                fullscreen.Close();
                Check(mini.IsVisible, "Leaving fullscreen did not restore the hidden pane's mini transport.");
                await editor.LoadAsync(CreateFixture("controls-pane.png", 80, 60));
                Check(!mini.IsVisible, "A photo retained the floating video transport.");
                Click(window.ToggleControlsButton);
                Check(window.FloatingControlsWindow == floating && window.PhotoMetadata.IsVisible && !window.VideoControls.IsVisible
                    && window.ReviewControls.IsVisible && Window.GetWindow(window.ReviewControls) == floating, "Showing Controls lost the window or media bindings.");
                Click(window.DockControlsButton);
                Check(window.FloatingControlsWindow is null && Window.GetWindow(window.ReviewControls) == window
                    && window.ReviewControls.IsVisible && window.PhotoMetadata.IsVisible && !window.VideoControls.IsVisible
                    && Equals(window.FloatControlsButton.Content, "Float"), "Dock did not restore the photo controls.");
                Click(window.FloatControlsButton);
                window.FloatingControlsWindow!.Close();
                Check(window.ControlsHost.IsVisible && window.ControlsHost.Child == window.ControlsPanel, "Closing Controls did not dock it.");
                Click(window.FloatControlsButton);
                floating = window.FloatingControlsWindow!;
                Click(window.ToggleControlsButton);
                window.Close();
                Check(window.FloatingControlsWindow is null && !floating.IsVisible, "Closing the editor left a floating Controls window.");
            }
            finally { if (window.IsVisible) window.Close(); }
        });
        await TestAsync("File ribbon hides, floats and docks without losing navigation, filters, hover previews or owner cleanup", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "floating-files");
            Directory.CreateDirectory(folder);
            string photo = CreateFixture("floating-photo.png", 80, 60);
            File.Copy(photo, Path.Combine(folder, "a.png"));
            File.Copy(photo, Path.Combine(folder, "b.png"));
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.OpenFolderAsync(folder);
                await editor.ThumbnailsLoaded;
                window.UpdateLayout();
                var host = (Border)window.FindName("MediaRibbonHost");
                var panel = (Border)window.FindName("MediaRibbonPanel");
                var ribbon = (ListBox)window.FindName("MediaRibbon");
                var preview = (Border)window.FindName("PreviewSurface");
                var toggle = (Button)window.FindName("ToggleMediaRibbonButton");
                var floatingButton = (Button)window.FindName("FloatMediaRibbonButton");
                var firstItem = editor.MediaItems[0];
                double previewHeight = preview.ActualHeight;
                void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var filesGroup = (Border)window.FindName("FilesGroup");
                Check(((FrameworkElement)window.FindName("PanelToolsButton")).IsVisible
                    && toggle.IsDescendantOf(filesGroup) && floatingButton.IsDescendantOf(filesGroup)
                    && Equals(toggle.Content, "Hide")
                    && !FindVisuals<Button>(panel).Any(button => Equals(button.Content, "Hide")),
                    "Float and Hide/Show are not combined in the Files menu, or the ribbon kept its own Hide.");
                Click(toggle);
                window.UpdateLayout();
                Check(!host.IsVisible && !panel.IsVisible && Equals(toggle.Content, "Show")
                    && preview.ActualHeight >= previewHeight + 120,
                    "Hiding the complete ribbon did not free space or retain an accessible Show control.");
                await editor.MoveMediaAsync(1);
                Check(!host.IsVisible && editor.FileName == "b.png", "Hidden-ribbon navigation reopened it or selected the wrong file.");
                Click(toggle);
                window.UpdateLayout();
                Check(ribbon.IsVisible && Equals(toggle.Content, "Hide") && ribbon.SelectedIndex == 1 && ReferenceEquals(ribbon.Items[0], firstItem),
                    "Restoring the ribbon lost its current selection or cached items.");
                void OpenPanels()
                {
                    window.PanelToolsButton.IsChecked = true;
                    window.UpdateLayout();
                    Check(window.PanelToolsPopup.IsOpen && floatingButton.IsVisible, "The Files action must start in the open Panels menu.");
                }
                OpenPanels();
                Click(floatingButton);
                var floating = window.FloatingMediaRibbonWindow!;
                floating.UpdateLayout();
                window.UpdateLayout();
                Check(!window.PanelToolsPopup.IsOpen && Mouse.Captured is null,
                    "Panels kept mouse capture after floating Files; the first title-bar click would dismiss the menu.");
                // Send the native title-bar Close command once, without moving the user's mouse.
                SendMessage(new WindowInteropHelper(floating).Handle, 0x0112, 0xF060, 0);
                Check(!floating.IsVisible && window.FloatingMediaRibbonWindow is null && ReferenceEquals(host.Child, panel)
                    && ribbon.SelectedIndex == 1, "A single title-bar Close did not dock Files with its selection intact.");
                OpenPanels();
                Click(floatingButton);
                floating = window.FloatingMediaRibbonWindow!;
                window.UpdateLayout();
                Check(floating.IsVisible && ReferenceEquals(floating.Owner, window) && !host.IsVisible
                    && ReferenceEquals(Window.GetWindow(ribbon), floating) && ReferenceEquals(floating.Content, panel)
                    && ribbon.SelectedIndex == 1 && preview.ActualHeight >= previewHeight + 120,
                    "Floating duplicated the ribbon, lost selection, or failed to release preview space.");
                editor.ShowPhotos = false;
                Check(ribbon.Items.Count == 0, "Floating filters did not update the ribbon.");
                editor.ShowPhotos = true;
                floating.UpdateLayout();
                Check(ribbon.Items.Count == 2 && ribbon.SelectedIndex == 1 && ReferenceEquals(ribbon.Items[0], firstItem),
                    "Floating filter restoration lost selection or cached media.");
                ribbon.ScrollIntoView(firstItem);
                floating.UpdateLayout();
                HoverPhotoTile((ListBoxItem)ribbon.ItemContainerGenerator.ContainerFromItem(firstItem));
                await WaitForPhotoHover(window, "a.png");
                Click(toggle);
                Check(!floating.IsVisible && Equals(toggle.Content, "Show"), "Floating hide did not update the header Show control.");
                CheckPhotoHoverHidden(window);
                OpenPanels();
                Click(toggle);
                Check(!window.PanelToolsPopup.IsOpen && Mouse.Captured is null && floating.IsVisible
                    && Equals(toggle.Content, "Hide") && ReferenceEquals(window.FloatingMediaRibbonWindow, floating),
                    "Restoring the floating ribbon created a replacement or failed to show it.");
                Click((Button)window.FindName("DockMediaRibbonButton"));
                window.UpdateLayout();
                Check(window.FloatingMediaRibbonWindow is null && !floating.IsVisible
                    && ReferenceEquals(host.Child, panel) && ribbon.IsVisible && ribbon.SelectedIndex == 1,
                    "Docking did not return the original ribbon with its selection.");
                Click(floatingButton);
                floating = window.FloatingMediaRibbonWindow!;
                await editor.LoadAsync(photo);
                Check(window.FloatingMediaRibbonWindow is null && !floating.IsVisible && !panel.IsVisible && !filesGroup.IsVisible,
                    "Opening a standalone file left an empty floating ribbon behind.");
                await editor.OpenFolderAsync(folder);
                await editor.ThumbnailsLoaded;
                Click(floatingButton);
                floating = window.FloatingMediaRibbonWindow!;
                window.Close();
                Check(!floating.IsVisible && window.FloatingMediaRibbonWindow is null,
                    "Closing the editor left its floating file ribbon open.");
            }
            finally { if (window.IsVisible) window.Close(); }
        });
    }

    private static PhotoFrame ParadeClippingFrame(int channel, int clippedPixels = 10_000, bool transparent = false, byte level = 255)
    {
        var pixels = new byte[100 * 100 * 4];
        for (int i = 0; i < 10_000; i++)
        {
            pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = 64;
            pixels[i * 4 + 3] = 255;
            if (channel >= 0 && i < clippedPixels)
            {
                pixels[i * 4 + 2 - channel] = level;
                if (transparent)
                    pixels[i * 4 + 3] = 0;
            }
        }
        return new(pixels, 100, 100, 96, 96);
    }

    private static async Task WaitForParadeCondition(Func<bool> ready, string failure)
    {
        var timer = Stopwatch.StartNew();
        while (!ready() && timer.Elapsed < TimeSpan.FromSeconds(4))
            await Task.Delay(10);
        Check(ready(), failure);
    }

    private static async Task RunParadeClippingTests()
    {
        static void CheckWarningBands(RgbParadeControl chart, string?[] expected)
        {
            chart.UpdateLayout();
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
                context.DrawRectangle(new VisualBrush(chart), null, new Rect(chart.RenderSize));
            var raster = new RenderTargetBitmap((int)Math.Ceiling(chart.ActualWidth), (int)Math.Ceiling(chart.ActualHeight),
                96, 96, PixelFormats.Pbgra32);
            raster.Render(visual);
            var pixels = ReadPixels(raster);
            double panel = (chart.ActualWidth - 29) / 3;
            for (int channel = 0; channel < 3; channel++)
            {
                int salmon = 0, amber = 0;
                for (int y = 4; y < 16; y++)
                    for (int x = (int)(28 + panel * channel) + 2; x < (int)(28 + panel * (channel + 1)) - 2; x++)
                    {
                        int i = (y * raster.PixelWidth + x) * 4;
                        if (pixels[i + 2] > 235 && pixels[i + 1] is > 185 and < 215 && pixels[i] is > 80 and < 110)
                            amber++;
                        else if (pixels[i + 2] > 235 && pixels[i + 1] is > 115 and < 145 && pixels[i] is > 110 and < 140)
                            salmon++;
                    }
                Check(expected[channel] switch
                {
                    "CLIP" => salmon > panel * 6 && amber == 0,
                    "HIGH" => amber > panel * 6 && salmon == 0,
                    _ => salmon == 0 && amber == 0
                }, $"Expected {expected[channel] ?? "empty"} band above channel {channel}, found {salmon} coral and {amber} amber pixels.");
            }
        }
        await TestAsync("Raised exposure still warns when Protect highlights keeps corrected channels below 255", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.LoadAsync(CreateFixture("protected-parade-clipping.png", 80, 60));
                editor.Reset();
                editor.ProtectHighlights = true;
                await WaitForPreview(editor);
                var chart = (RgbParadeControl)window.FindName("ParadeChart");
                await CheckParadeMatchesPreview(chart, editor);
                Check(chart.ProtectHighlights, "The corrected parade did not receive the highlight-protection setting.");
                editor.Exposure = 3;
                await WaitForPreview(editor);
                await CheckParadeMatchesPreview(chart, editor);
                byte[] corrected = ReadPixels(editor.EditedPreview!);
                Check(!corrected.Where((_, i) => i % 4 != 3).Contains((byte)255),
                    "The protected test image unexpectedly hard-clipped at 255.");
                await WaitForParadeCondition(() => chart.ClippingWarningOpacity(1) > 0 && chart.ClippingWarningOpacity(2) > 0,
                    "Protect highlights hid the exposure warning despite green and blue exceeding unprotected white.");
                Check(chart.ClippingWarningOpacity(0) == 0, "The red channel warned despite staying below white.");
                CheckWarningBands(chart, [null, "HIGH", "HIGH"]);
                editor.Comparison = ComparisonMode.Single;
                editor.ShowOriginal = true;
                await CheckParadeMatchesPreview(chart, editor);
                await Task.Delay(300);
                Check(!chart.ProtectHighlights && Enumerable.Range(0, 3).All(channel => chart.ClippingWarningOpacity(channel) == 0),
                    "The original-only scope retained the corrected image's clipping warnings.");
            }
            finally { window.Close(); }
        });

        await TestAsync("Sustained RGB clipping marks the affected channel above its trace and fades half a second after clearing", async () =>
        {
            var chart = new RgbParadeControl();
            var window = new Window { Content = chart, Width = 390, Height = 230, ShowInTaskbar = false };
            try
            {
                window.Show();
                var live = ParadeClippingFrame(-1).UpdateBitmap(null);
                chart.Source = live;
                long version = 0;
                for (int channel = 0; channel < 3; channel++)
                {
                    var frame = ParadeClippingFrame(channel);
                    frame.UpdateBitmap(live);
                    chart.FrameVersion = ++version;
                    await WaitForParadeCondition(() => chart.RenderedVersion == version, "The clipping frame was not rendered.");
                    Check(chart.ClippingWarningOpacity(channel) == 0, "A new clipped frame warned before sustained clipping was established.");
                    for (int update = 0; update < 6; update++)
                    {
                        frame.UpdateBitmap(live);
                        chart.FrameVersion = ++version;
                        await WaitForParadeCondition(() => chart.RenderedVersion == version, "A live clipping frame was not rendered.");
                    }
                    Check(chart.ClippingWarningOpacity(channel) > 0, "Live bitmap updates kept restarting sustained-clipping detection.");
                    Check(Enumerable.Range(0, 3).Where(other => other != channel).All(other => chart.ClippingWarningOpacity(other) == 0),
                        "A clipped channel warned in another channel's panel.");

                    var expected = new string?[3];
                    expected[channel] = "CLIP";
                    CheckWarningBands(chart, expected);
                    await Task.Delay(600);
                    Check(chart.ClippingWarningOpacity(channel) == 1, "The warning disappeared while clipping continued.");
                    frame.UpdateBitmap(live);
                    chart.FrameVersion = ++version;
                    await WaitForParadeCondition(() => chart.RenderedVersion == version, "The repeated clipping frame was not rendered.");
                    await Task.Delay(300);
                    Check(chart.ClippingWarningOpacity(channel) == 1 && ReadPixels(live).SequenceEqual(frame.Pixels),
                        "A continuously clipped channel lost its warning or the warning modified image pixels.");
                    ParadeClippingFrame(-1).UpdateBitmap(live);
                    chart.FrameVersion = ++version;
                    await WaitForParadeCondition(() => chart.RenderedVersion == version, "The clear frame was not rendered.");
                    double initial = chart.ClippingWarningOpacity(channel);
                    await Task.Delay(150);
                    Check(chart.ClippingWarningOpacity(channel) > 0 && chart.ClippingWarningOpacity(channel) < initial,
                        $"The warning did not fade progressively after clipping cleared: channel {channel}, initial {initial}, current {chart.ClippingWarningOpacity(channel)}.");
                    await Task.Delay(450);
                    Check(chart.ClippingWarningOpacity(channel) == 0, "The warning did not finish its half-second fade.");
                }
                ParadeClippingFrame(-1).UpdateBitmap(live);
                chart.FrameVersion = ++version;
                await WaitForParadeCondition(() => chart.RenderedVersion == version, "The clear frame was not rendered.");
                ParadeClippingFrame(2).UpdateBitmap(live);
                chart.FrameVersion = ++version;
                await WaitForParadeCondition(() => chart.ClippingWarningOpacity(2) > 0, "Clearing and clipping again did not rearm the warning.");
            }
            finally { window.Close(); }
        });

        await TestAsync("Parade clipping ignores small peaks, sub-ceiling levels, transparent pixels and transients, and stops when hidden or suspended", async () =>
        {
            var chart = new RgbParadeControl();
            var window = new Window { Content = chart, Width = 390, Height = 230, ShowInTaskbar = false };
            try
            {
                window.Show();
                var live = ParadeClippingFrame(-1).UpdateBitmap(null);
                chart.Source = live;
                long version = 0;
                async Task ShowFrame(PhotoFrame frame)
                {
                    frame.UpdateBitmap(live);
                    chart.FrameVersion = ++version;
                    await WaitForParadeCondition(() => chart.RenderedVersion == version, "The test frame was not rendered.");
                }
                chart.ProtectHighlights = true;
                byte[] protectedWhite = ColorProcessor.Process(ParadeClippingFrame(0).Pixels, 100, 100,
                    CorrectionSettings.Neutral with { ProtectHighlights = true });
                await ShowFrame(new PhotoFrame(protectedWhite, 100, 100, 96, 96));
                await Task.Delay(300);
                Check(chart.ClippingWarningOpacity(0) == 0, "Normally protected white was mistaken for overexposure.");
                chart.ProtectHighlights = false;
                foreach (var frame in new[]
                {
                    ParadeClippingFrame(0, 99), ParadeClippingFrame(1, transparent: true), ParadeClippingFrame(2, level: 254)
                })
                {
                    await ShowFrame(frame);
                    await Task.Delay(300);
                    Check(Enumerable.Range(0, 3).All(channel => chart.ClippingWarningOpacity(channel) == 0),
                        "A tiny highlight, hidden pixel, or sub-ceiling level triggered a warning.");
                }
                await ShowFrame(ParadeClippingFrame(0));
                await ShowFrame(ParadeClippingFrame(-1));
                await Task.Delay(300);
                Check(chart.ClippingWarningOpacity(0) == 0, "A brief clipped frame triggered a sustained-clipping warning.");
                await ShowFrame(ParadeClippingFrame(1, 100));
                chart.Visibility = Visibility.Collapsed;
                await Task.Delay(300);
                Check(chart.ClippingWarningOpacity(1) == 0, "A hidden scope retained pending clipping work.");
                chart.Visibility = Visibility.Visible;
                await WaitForParadeCondition(() => chart.ClippingWarningOpacity(1) > 0, "Visible clipping did not resume after showing the scope.");
                chart.Suspended = true;
                Check(chart.ClippingWarningOpacity(1) == 0, "Suspension retained a clipping animation.");
                await Task.Delay(300);
                Check(chart.ClippingWarningOpacity(1) == 0, "A suspended scope restarted its clipping warning.");
                chart.Suspended = false;
                await WaitForParadeCondition(() => chart.ClippingWarningOpacity(1) > 0, "Clipping did not resume after suspension.");
                chart.Source = null;
                Check(Enumerable.Range(0, 3).All(channel => chart.ClippingWarningOpacity(channel) == 0),
                    "Clearing the source retained clipping animations.");
            }
            finally { window.Close(); }
        });
    }
}
