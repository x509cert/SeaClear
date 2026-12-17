using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DiveClear.App;
using DiveClear.Core;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task RunBlurryPhotosTests()
    {
        Test("PhotoBlurDetector distinguishes sharp underwater subjects and macro bokeh from defocused, motion-blurred, and backscatter shots", () =>
        {
            const int width = 400;
            const int height = 300;

            byte[] sharpReef = MakeSharpPattern(width, height);
            byte[] macroInBlueWater = MakeMacroInBlueWater(width, height);
            byte[] defocused = BoxBlur(sharpReef, width, height, radius: 5, passes: 3);
            byte[] motionBlurred = HorizontalMotionBlur(sharpReef, width, height, length: 17);
            byte[] blurryWithBackscatter = AddBackscatterSpecks(defocused, width, height);

            var sharpResult = PhotoBlurDetector.Analyze(sharpReef, width, height);
            var macroResult = PhotoBlurDetector.Analyze(macroInBlueWater, width, height);
            var defocusedResult = PhotoBlurDetector.Analyze(defocused, width, height);
            var motionResult = PhotoBlurDetector.Analyze(motionBlurred, width, height);
            var backscatterResult = PhotoBlurDetector.Analyze(blurryWithBackscatter, width, height);

            Console.WriteLine($"Blur scores: sharp={sharpResult.SharpnessScore:F1}, macro={macroResult.SharpnessScore:F1}, "
                + $"defocused={defocusedResult.SharpnessScore:F1}, motion={motionResult.SharpnessScore:F1}, backscatter={backscatterResult.SharpnessScore:F1}");

            Check(!sharpResult.IsBlurry, $"Sharp reef pattern was falsely flagged blurry ({sharpResult.SharpnessScore:F2}).");
            Check(!macroResult.IsBlurry, $"Sharp macro subject in smooth blue water was falsely flagged blurry ({macroResult.SharpnessScore:F2}).");
            Check(defocusedResult.IsBlurry, $"Defocused image was not flagged blurry ({defocusedResult.SharpnessScore:F2}).");
            Check(motionResult.IsBlurry, $"Motion-blurred image was not flagged blurry ({motionResult.SharpnessScore:F2}).");
            Check(backscatterResult.IsBlurry, $"Blurry image with backscatter specks was falsely treated as sharp ({backscatterResult.SharpnessScore:F2}).");

            byte[] transparent = new byte[width * height * 4];
            var transparentResult = PhotoBlurDetector.Analyze(transparent, width, height);
            Check(transparentResult.IsBlurry && transparentResult.SharpnessScore == 0,
                "Fully transparent image did not produce zero sharpness.");
            long before = GC.GetAllocatedBytesForCurrentThread();
            var repeated = PhotoBlurDetector.Analyze(sharpReef, width, height);
            Check(GC.GetAllocatedBytesForCurrentThread() - before < width * height && repeated == sharpResult,
                "A warmed blur scan allocated frame-sized scratch or used stale scratch values.");
        });

        await TestAsync("Blurry photos dialog shows only blurry photos, previews full screen on hover, keeps all on Close, and recycles only checked items", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "blurry-folder-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);

            const int width = 400;
            const int height = 300;
            byte[] sharpPixels = MakeSharpPattern(width, height);
            byte[] blurryPixels1 = BoxBlur(sharpPixels, width, height, radius: 6, passes: 3);
            byte[] blurryPixels2 = BoxBlur(sharpPixels, width, height, radius: 4, passes: 3);

            string sharpPath = Path.Combine(folder, "01-sharp.png");
            string blurry1Path = Path.Combine(folder, "02-very-blurry.png");
            string blurry2Path = Path.Combine(folder, "03-soft.png");
            string videoPath = Path.Combine(folder, "04-clip.mp4");

            SaveBgraPng(sharpPath, sharpPixels, width, height);
            SaveBgraPng(blurry1Path, blurryPixels1, width, height);
            SaveBgraPng(blurry2Path, blurryPixels2, width, height);
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "color=c=#186090:s=160x90:r=10:d=0.5", "-pix_fmt", "yuv420p", videoPath]);

            var recycledPaths = new List<string>();
            var editor = new EditorViewModel(path =>
            {
                recycledPaths.Add(Path.GetFullPath(path));
                File.Delete(path);
                return Task.CompletedTask;
            });
            var window = new MainWindow(editor);
            try
            {
                window.Show();
                await window.Editor.OpenFolderAsync(folder);
                await WaitForPreview(window.Editor);

                var scanIndicator = (TextBlock)window.FindName("BlurryScanIndicator");
                var viewBlurryButton = (Button)window.FindName("ViewBlurryPhotosButton");
                var filterPhotos = FindVisuals<CheckBox>(window).Single(cb =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(cb) == "FilterPhotos");
                window.UpdateLayout();
                Check(scanIndicator.Text == "Looking for blurry photos"
                    && scanIndicator.Visibility == Visibility.Collapsed
                    && viewBlurryButton.IsVisible && viewBlurryButton.IsEnabled
                    && viewBlurryButton.Content?.ToString() == "View Blurry photos"
                    && viewBlurryButton.TranslatePoint(new Point(viewBlurryButton.ActualWidth, 0), window).X
                        <= filterPhotos.TranslatePoint(new Point(), window).X,
                    "Looking for blurry photos indicator or View Blurry photos button was missing or misplaced.");

                var scanTask = window.CheckForBlurryPhotosAsync(reviewResults: false);
                window.UpdateLayout();
                Check(scanIndicator.Visibility == Visibility.Visible
                    && scanIndicator.TranslatePoint(new Point(scanIndicator.ActualWidth, 0), window).X
                        <= viewBlurryButton.TranslatePoint(new Point(), window).X,
                    "Looking for blurry photos indicator did not appear to the left of View Blurry photos while scanning.");
                var automaticDialog = await scanTask;
                Check(scanIndicator.Visibility == Visibility.Collapsed,
                    "Looking for blurry photos indicator stayed visible after the scan finished.");
                Check(automaticDialog is null && window.BlurryWindow is null
                    && window.Editor.HasBlurryPhotosNotification
                    && window.Editor.BlurryPhotosReviewLabel == "Review blurry photos (2)"
                    && window.Editor.BlurryPhotosNotificationText.Contains("2 potentially blurry photos", StringComparison.Ordinal)
                    && recycledPaths.Count == 0,
                    "Automatic blur scan opened a dialog, changed files, or did not publish its review notification.");

                var dialog = await window.CheckForBlurryPhotosAsync();
                Check(dialog is not null && dialog.IsVisible && dialog.Owner == window,
                    "Explicit review did not open the cached blurry photos.");
                Check(!window.Editor.HasBlurryPhotosNotification,
                    "Opening the blur review did not clear the notification.");
                Check(dialog!.Candidates.Count == 2
                    && dialog.Candidates.All(item => !item.IsMarkedForDeletion)
                    && dialog.Candidates.Any(item => item.Path == Path.GetFullPath(blurry1Path))
                    && dialog.Candidates.Any(item => item.Path == Path.GetFullPath(blurry2Path))
                    && dialog.Candidates.All(item => !item.Path.EndsWith("01-sharp.png", StringComparison.OrdinalIgnoreCase))
                    && dialog.Candidates.All(item => !item.Path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                    && dialog.Candidates[0].SharpnessScore <= dialog.Candidates[1].SharpnessScore,
                    "Blurry photos dialog did not show only blurry photos without selecting any for deletion, exclude videos, or sort blurriest-first.");
                Check(dialog.DeleteMarkedButton.Content.ToString() == "Delete marked"
                    && !dialog.DeleteMarkedButton.IsEnabled,
                    $"Unexpected Delete marked button label: '{dialog.DeleteMarkedButton.Content}'.");
                dialog.DeleteMarkedButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.DeleteTask;
                Check(recycledPaths.Count == 0 && dialog.IsVisible,
                    "Delete marked recycled photos or closed the review without deliberate selection.");

                // Hovering over a thumbnail shows a bordered preview fitted inside the dialog and hides cleanly on leave.
                Check(dialog.Candidates.All(item => item.Thumbnail.IsFrozen && item.Thumbnail.PixelWidth <= 360
                    && item.Thumbnail.PixelHeight <= 360), "Blur review retained analysis-sized images.");
                dialog.ShowFullscreenHover(dialog.Candidates[0]);
                dialog.UpdateLayout();
                var hoverOverlay = (Border)dialog.FindName("HoverPreviewOverlay");
                var hoverBounds = hoverOverlay.TransformToAncestor(dialog).TransformBounds(new Rect(hoverOverlay.RenderSize));
                Check(dialog.IsFullscreenHoverVisible && dialog.HoveredPhotoPath == dialog.Candidates[0].Path
                    && hoverOverlay.BorderThickness.Left >= 2 && hoverOverlay.BorderBrush is not null
                    && hoverBounds.Left >= 0 && hoverBounds.Top >= 0
                    && hoverBounds.Right <= dialog.ActualWidth && hoverBounds.Bottom <= dialog.ActualHeight,
                    "Hovering a blurry thumbnail did not show a bordered preview fitted inside the dialog.");
                dialog.HideFullscreenHover();
                Check(!dialog.IsFullscreenHoverVisible, "Leaving the thumbnail did not hide the hover preview.");

                // Live sensitivity slider re-filters without rescanning, and Clear all / Select all toggle all visible cards.
                double originalThreshold = dialog.SensitivitySlider.Value;
                System.Windows.Controls.Slider.IncreaseSmall.Execute(null, dialog.SensitivitySlider);
                Check(dialog.SensitivitySlider.Value == originalThreshold + 0.25
                    && dialog.SensitivityValueText.Text == $"Normal ({originalThreshold + 0.25:0.0#})",
                    "Blur review sensitivity did not increase by a quarter step with an exact label.");
                dialog.SensitivitySlider.Value = originalThreshold;
                dialog.ClearAllButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(dialog.Candidates.All(item => !item.IsMarkedForDeletion) && !dialog.DeleteMarkedButton.IsEnabled,
                    "Clear all did not uncheck all blurry photos or disable Delete marked.");
                dialog.SelectAllButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(dialog.Candidates.All(item => item.IsMarkedForDeletion) && dialog.DeleteMarkedButton.Content.ToString() == "Delete marked (2)",
                    "Select all did not re-check all blurry photos.");
                dialog.SensitivitySlider.Value = 2.0;
                Check(dialog.Candidates.Count <= 2 && dialog.SensitivityValueText.Text.StartsWith("Relaxed", StringComparison.Ordinal),
                    $"Relaxed sensitivity did not update label or filter: '{dialog.SensitivityValueText.Text}'.");
                dialog.SensitivitySlider.Value = originalThreshold;
                Check(dialog.Candidates.Count == 2 && dialog.SensitivityValueText.Text.StartsWith("Normal", StringComparison.Ordinal),
                    "Restoring Normal sensitivity did not restore both blurry photos.");

                // Close does nothing except close the dialog.
                dialog.CloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!dialog.IsVisible && recycledPaths.Count == 0
                    && File.Exists(blurry1Path) && File.Exists(blurry2Path) && File.Exists(sharpPath),
                    "Close deleted files or did not close the blurry photos dialog.");

                // Reopen with nothing selected, deliberately mark one photo, and click Delete marked.
                dialog = await window.CheckForBlurryPhotosAsync();
                Check(dialog is not null, "Blurry photos dialog did not reopen when blurry photos remained.");
                Check(dialog!.Candidates.All(item => !item.IsMarkedForDeletion),
                    "Reopening review restored old deletion selections.");
                var deleteItem = dialog.Candidates.Single(item => item.Path == Path.GetFullPath(blurry1Path));
                deleteItem.IsMarkedForDeletion = true;
                Check(dialog.DeleteMarkedButton.Content.ToString() == "Delete marked (1)",
                    $"Marking a photo did not update Delete marked count: '{dialog.DeleteMarkedButton.Content}'.");

                dialog.DeleteMarkedButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.DeleteTask;

                Check(!dialog.IsVisible
                    && recycledPaths.SequenceEqual(new[] { Path.GetFullPath(blurry1Path) })
                    && !File.Exists(blurry1Path)
                    && File.Exists(blurry2Path)
                    && File.Exists(sharpPath)
                    && File.Exists(videoPath)
                    && window.Editor.MediaItems.All(item => !string.Equals(item.Path, blurry1Path, StringComparison.OrdinalIgnoreCase))
                    && window.Editor.ActivityLog.Entries.Any(entry => entry.Kind == FileActivityKind.Recycled
                        && string.Equals(entry.Path, blurry1Path, StringComparison.OrdinalIgnoreCase)),
                    "Delete marked did not recycle only the checked blurry photo, remove it from the ribbon, and log it in Activity.");

                // A folder containing only sharp photos does not pop any dialog.
                string sharpOnlyFolder = Path.Combine(TemporaryDirectory, "sharp-only-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(sharpOnlyFolder);
                File.Copy(sharpPath, Path.Combine(sharpOnlyFolder, "sharp.png"));
                await window.Editor.OpenFolderAsync(sharpOnlyFolder);
                await WaitForPreview(window.Editor);
                Check(!window.Editor.HasBlurryPhotosNotification,
                    "Changing folders retained a stale blur notification.");
                Check(await window.CheckForBlurryPhotosAsync() is null && window.BlurryWindow is null,
                    "A folder with only sharp photos still opened the blurry photos dialog.");

                await window.Editor.OpenFolderAsync(folder);
                await WaitForPreview(window.Editor);
                await window.CheckForBlurryPhotosAsync(reviewResults: false);
                Check(window.Editor.HasBlurryPhotosNotification, "Blur findings were not restored for the original folder.");
                await window.Editor.OpenFolderAsync(sharpOnlyFolder);
                await WaitForPreview(window.Editor);
                Check(!window.Editor.HasBlurryPhotosNotification
                    && await window.CheckForBlurryPhotosAsync() is null,
                    "Explicit review reused cached blur findings from a different folder.");

                await window.Editor.OpenFolderAsync(folder);
                await WaitForPreview(window.Editor);
                var staleScan = window.CheckForBlurryPhotosAsync(reviewResults: false);
                await window.Editor.OpenFolderAsync(sharpOnlyFolder);
                await staleScan;
                await WaitForPreview(window.Editor);
                Check(!window.Editor.HasBlurryPhotosNotification && window.BlurryWindow is null,
                    "A canceled scan published stale findings after the folder changed.");
            }
            finally
            {
                window.Close();
            }
        });

        await TestAsync("Quick Save (Ctrl+Enter), Folder Complete screen, Recent folders, and clickable Low-Red banner work smoothly", async () =>
        {
            string folder1 = Path.Combine(TemporaryDirectory, "workflow-day1-" + Guid.NewGuid().ToString("N"));
            string folder2 = Path.Combine(TemporaryDirectory, "workflow-day2-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder1);
            Directory.CreateDirectory(folder2);

            byte[] lowRedPixels = Enumerable.Range(0, 64 * 48).SelectMany(_ => new byte[] { 150, 110, 8, 255 }).ToArray();
            SaveBgraPng(Path.Combine(folder1, "01-deep.png"), lowRedPixels, 64, 48);
            SaveBgraPng(Path.Combine(folder1, "02-reef.png"), MakeSharpPattern(64, 48), 64, 48);
            SaveBgraPng(Path.Combine(folder2, "01-other.png"), MakeSharpPattern(64, 48), 64, 48);

            var recentStore = new RecentFoldersStore(Path.Combine(TemporaryDirectory, "recent-folders-test.json"));
            var window = new MainWindow { RecentFoldersStore = recentStore };
            try
            {
                window.Show();
                Check(window.Editor.IsWelcomeVisible && !window.Editor.IsFolderComplete
                    && ((FrameworkElement)window.FindName("RecentFoldersPanel")).Visibility == Visibility.Collapsed,
                    "Fresh startup should show welcome splash with no recent folders.");

                await window.Editor.OpenFolderAsync(folder2);
                await WaitForPreview(window.Editor);
                await window.Editor.OpenFolderAsync(folder1);
                await WaitForPreview(window.Editor);

                var recorded = recentStore.LoadExisting();
                Check(recorded.Count == 2
                    && string.Equals(recorded[0].Path, Path.GetFullPath(folder1), StringComparison.OrdinalIgnoreCase)
                    && string.Equals(recorded[1].Path, Path.GetFullPath(folder2), StringComparison.OrdinalIgnoreCase),
                    "Recent folders store did not record opened folders most-recent-first.");

                // Opening the comparison must not commit a correction.
                var colorToggle = (System.Windows.Controls.Primitives.ToggleButton)window.FindName("ColorCorrectionToggle");
                window.AdvancedAdjustmentsToggle.IsChecked = false;
                colorToggle.IsChecked = false;
                var notice = (Border)window.FindName("MissingRedNotice");
                window.UpdateLayout();
                Check(window.Editor.HasMissingRed && notice.Visibility == Visibility.Visible && window.Editor.RedReconstruction == 0,
                    "Low-red photo did not show MissingRedNotice before clicking.");
                void ClickNotice() => notice.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonUpEvent
                });
                async Task Compare(bool cancel)
                {
                    await WaitUntil(() => window.OwnedWindows.OfType<RecoveryWindow>().Any(w => w.IsVisible),
                        "Clicking the low-red warning did not open the comparison.");
                    var dialog = window.OwnedWindows.OfType<RecoveryWindow>().Single(w => w.IsVisible);
                    try
                    {
                        await WaitUntil(() => dialog.Choices.Items.Count == 4, "Recovery previews did not load.");
                        dialog.UpdateLayout();
                        var buttons = FindVisuals<Button>(dialog.Choices).ToArray();
                        Check(buttons.Length == 4 && buttons.All(b => b.IsVisible && b.ActualHeight > 50)
                            && window.Editor.RedReconstruction == 0, "Recovery opened without four usable previews or changed the edit.");
                        var mono = ReadPixels(((RecoveryWindow.Choice)buttons[3].DataContext).Preview);
                        Check(mono[0] == mono[1] && mono[1] == mono[2], "The monochrome option has a color cast.");
                        if (!cancel)
                            buttons[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    finally { if (dialog.IsVisible) dialog.Close(); }
                }
                var before = window.Editor.CurrentCorrection;
                var cancel = Compare(true);
                ClickNotice();
                await cancel;
                Check(window.Editor.CurrentCorrection == before, "Cancel changed the current grade.");
                var choose = Compare(false);
                ClickNotice();
                await choose;
                window.UpdateLayout();
                Check(colorToggle.IsVisible && colorToggle.IsChecked == true && window.Editor.RedReconstruction == 80
                    && window.Editor.KeepWaterBlue, $"Stronger recovery: visible={colorToggle.IsVisible}, expanded={colorToggle.IsChecked}, "
                    + $"red={window.Editor.RedReconstruction}, keep blue={window.Editor.KeepWaterBlue}, status={window.Editor.Status}.");
                window.Editor.UndoEdit();
                Check(window.Editor.CurrentCorrection == before, "One undo did not restore the pre-comparison settings.");
                window.Editor.RedoEdit();
                await WaitForPreview(window.Editor);

                // Quick Save (Ctrl+Enter) saves beside the original and advances without a modal.
                await window.QuickSaveAsync();
                await WaitForPreview(window.Editor);
                Check(File.Exists(Path.Combine(folder1, "01-deep.corrected.png"))
                    && File.Exists(Path.Combine(folder1, "01-deep.original.png"))
                    && !Directory.EnumerateDirectories(folder1).Any()
                    && window.Editor.FileName == "02-reef.png",
                    "Quick Save did not save versioned photo, archive original, and open the next photo.");

                // Finishing the last item displays the Folder Complete screen with counts and actions.
                await window.Editor.ReviewAsync(ReviewAction.KeepAsIs);
                window.UpdateLayout();
                var completeCard = (Border)window.FindName("FolderCompleteCard");
                Check(window.Editor.IsEmpty && window.Editor.IsFolderComplete && !window.Editor.IsWelcomeVisible
                    && completeCard.IsVisible
                    && window.Editor.FolderCompleteSummary.Contains("1 edited", StringComparison.Ordinal)
                    && window.Editor.FolderCompleteSummary.Contains("1 kept original", StringComparison.Ordinal)
                    && window.Editor.HasFolderCorrectedOutput,
                    $"Folder complete screen did not display accurate summary: '{window.Editor.FolderCompleteSummary}'.");

                // Undo from Folder Complete restores the final item and hides the finish screen.
                await window.Editor.UndoReviewAsync();
                await WaitForPreview(window.Editor);
                Check(!window.Editor.IsFolderComplete && window.Editor.FileName == "02-reef.png",
                    "Undo from Folder Complete did not reopen the restored item.");
            }
            finally
            {
                window.Close();
            }

            // A fresh window shows the recorded recent folders on the splash screen and filters missing folders.
            Directory.Delete(folder2, recursive: true);
            recentStore.Record(Directory.CreateDirectory(Path.Combine(TemporaryDirectory, "workflow-day3")).FullName);
            recentStore.Record(Directory.CreateDirectory(Path.Combine(TemporaryDirectory, "workflow-day4")).FullName);
            var reopened = new MainWindow { RecentFoldersStore = recentStore };
            try
            {
                reopened.Show();
                reopened.UpdateLayout();
                var recentPanel = (FrameworkElement)reopened.FindName("RecentFoldersPanel");
                var recentList = (ItemsControl)reopened.FindName("RecentFoldersList");
                Check(recentPanel.Visibility == Visibility.Visible && recentList.Items.Count == 3,
                    "Splash screen did not display existing recent folders or failed to filter deleted folders.");
                var tiles = FindVisuals<Button>(recentList).ToArray();
                var choose = reopened.ChooseFolderButton;
                Check(Math.Abs(tiles[0].TranslatePoint(new Point(), choose).X) < 1
                    && tiles[0].TranslatePoint(new Point(), choose).Y >= choose.ActualHeight
                    && Math.Abs(tiles[1].TranslatePoint(new Point(), tiles[0]).Y) < 1
                    && tiles[1].TranslatePoint(new Point(), tiles[0]).X >= tiles[0].ActualWidth
                    && Math.Abs(tiles[2].TranslatePoint(new Point(), tiles[0]).X) < 1
                    && tiles[2].TranslatePoint(new Point(), tiles[0]).Y >= tiles[0].ActualHeight
                    && reopened.HelpButton.TranslatePoint(new Point(), tiles[2]).Y >= tiles[2].ActualHeight,
                    "Recent folders should start under Choose a folder, wrap after two tiles, and end above Help.");
            }
            finally
            {
                reopened.Close();
            }
        });
    }

    private static byte[] MakeSharpPattern(int width, int height)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                bool checker = ((x / 8) + (y / 8)) % 2 == 0;
                bool stripe = (x % 11) < 5 && (y % 13) < 6;
                byte b = (byte)(checker ? 160 : 75);
                byte g = (byte)(stripe ? 195 : (checker ? 140 : 65));
                byte r = (byte)(checker && stripe ? 210 : 50);
                int offset = (y * width + x) * 4;
                pixels[offset] = b;
                pixels[offset + 1] = g;
                pixels[offset + 2] = r;
                pixels[offset + 3] = 255;
            }
        }
        return pixels;
    }

    private static byte[] MakeMacroInBlueWater(int width, int height)
    {
        byte[] pixels = new byte[width * height * 4];
        int cx = width / 2;
        int cy = height / 2;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int dx = x - cx;
                int dy = y - cy;
                int offset = (y * width + x) * 4;
                if (dx * dx + dy * dy <= 55 * 55)
                {
                    // Detailed crisp macro subject occupying ~10% of frame.
                    bool detail = ((x / 3) + (y / 3)) % 2 == 0;
                    pixels[offset] = (byte)(detail ? 40 : 120);
                    pixels[offset + 1] = (byte)(detail ? 170 : 70);
                    pixels[offset + 2] = (byte)(detail ? 235 : 95);
                }
                else
                {
                    // Smooth open blue-water background gradient.
                    byte blue = (byte)(150 + y * 40 / height);
                    byte green = (byte)(80 + y * 25 / height);
                    pixels[offset] = blue;
                    pixels[offset + 1] = green;
                    pixels[offset + 2] = 20;
                }
                pixels[offset + 3] = 255;
            }
        }
        return pixels;
    }

    private static byte[] BoxBlur(byte[] source, int width, int height, int radius, int passes)
    {
        byte[] current = (byte[])source.Clone();
        byte[] temp = new byte[source.Length];
        for (int pass = 0; pass < passes; pass++)
        {
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int b = 0, g = 0, r = 0, count = 0;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int sx = Math.Clamp(x + k, 0, width - 1);
                        int off = (y * width + sx) * 4;
                        b += current[off];
                        g += current[off + 1];
                        r += current[off + 2];
                        count++;
                    }
                    int dst = (y * width + x) * 4;
                    temp[dst] = (byte)(b / count);
                    temp[dst + 1] = (byte)(g / count);
                    temp[dst + 2] = (byte)(r / count);
                    temp[dst + 3] = 255;
                }
            }
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int b = 0, g = 0, r = 0, count = 0;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int sy = Math.Clamp(y + k, 0, height - 1);
                        int off = (sy * width + x) * 4;
                        b += temp[off];
                        g += temp[off + 1];
                        r += temp[off + 2];
                        count++;
                    }
                    int dst = (y * width + x) * 4;
                    current[dst] = (byte)(b / count);
                    current[dst + 1] = (byte)(g / count);
                    current[dst + 2] = (byte)(r / count);
                    current[dst + 3] = 255;
                }
            }
        }
        return current;
    }

    private static byte[] HorizontalMotionBlur(byte[] source, int width, int height, int length)
    {
        byte[] result = new byte[source.Length];
        int half = length / 2;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int b = 0, g = 0, r = 0, count = 0;
                for (int k = -half; k <= half; k++)
                {
                    int sx = Math.Clamp(x + k, 0, width - 1);
                    int off = (y * width + sx) * 4;
                    b += source[off];
                    g += source[off + 1];
                    r += source[off + 2];
                    count++;
                }
                int dst = (y * width + x) * 4;
                result[dst] = (byte)(b / count);
                result[dst + 1] = (byte)(g / count);
                result[dst + 2] = (byte)(r / count);
                result[dst + 3] = 255;
            }
        }
        return result;
    }

    private static byte[] AddBackscatterSpecks(byte[] source, int width, int height)
    {
        byte[] copy = (byte[])source.Clone();
        var rng = new Random(42);
        for (int i = 0; i < 60; i++)
        {
            int x = rng.Next(2, width - 2);
            int y = rng.Next(2, height - 2);
            int off = (y * width + x) * 4;
            copy[off] = 255;
            copy[off + 1] = 255;
            copy[off + 2] = 255;
            copy[off + 3] = 255;
        }
        return copy;
    }

    private static void SaveBgraPng(string path, byte[] pixels, int width, int height)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
