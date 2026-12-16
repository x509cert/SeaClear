using System.Diagnostics;
using System.Globalization;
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
    // Writes a small photo with a horizontal gradient so Auto RGB differs by base color; TIFFs can carry an EXIF capture time.
    private static string WriteWorkflowPhoto(string path, byte blue, byte green, byte red, int width = 64, int height = 48,
        DateTime? taken = null)
    {
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                int shade = x * 40 / width;
                pixels[i] = (byte)Math.Min(255, blue + shade);
                pixels[i + 1] = (byte)Math.Min(255, green + shade);
                pixels[i + 2] = (byte)Math.Min(255, red + shade);
                pixels[i + 3] = 255;
            }
        BitmapMetadata? metadata = null;
        if (taken is { } time)
        {
            metadata = new BitmapMetadata("tiff");
            metadata.SetQuery("/ifd/exif/{ushort=36867}", time.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture));
        }
        BitmapEncoder encoder = Path.GetExtension(path) is ".tif" ? new TiffBitmapEncoder() : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4),
            null, metadata, null));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = File.Create(path);
        encoder.Save(stream);
        return path;
    }

    private static Func<string, Task> MoveToTrash(string trash, List<string> recycled) => path =>
    {
        Directory.CreateDirectory(trash);
        File.Move(path, Path.Combine(trash, Guid.NewGuid().ToString("N") + Path.GetExtension(path)));
        recycled.Add(path);
        return Task.CompletedTask;
    };

    private static async Task WaitUntil(Func<bool> condition, string failure, double seconds = 15)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(seconds))
            await Task.Delay(20);
        Check(condition(), failure);
    }

    // Starts closing the main window and returns the unfinished-exports prompt that Window_Closing shows.
    private static async Task<BackgroundExportsWindow> OpenExitPrompt(MainWindow window)
    {
        _ = window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(window.Close));
        BackgroundExportsWindow? prompt = null;
        await WaitUntil(() => (prompt = window.OwnedWindows.OfType<BackgroundExportsWindow>().FirstOrDefault(w => w.IsVisible)) is not null,
            "Closing with unfinished background exports did not show the confirmation prompt.");
        return prompt!;
    }

    private static async Task RunWorkflowSpeedTests()
    {
        await TestAsync("Copy and Paste apply one correction to another photo, and Ctrl+Z restores the pasted photo's own correction", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "workflow copy");
            WriteWorkflowPhoto(Path.Combine(folder, "01-blue.png"), 170, 120, 40);
            WriteWorkflowPhoto(Path.Combine(folder, "02-green.png"), 90, 160, 50);
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                var paste = (Button)window.FindName("PasteCorrectionButton");
                var transferRow = (WrapPanel)window.FindName("CorrectionTransferRow");
                var reset = FindVisuals<Button>(window).Single(button =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(button) == "ResetCorrection");
                Check(transferRow.Children.IndexOf(reset) + 1 == transferRow.Children.IndexOf((UIElement)window.FindName("CopyCorrectionButton")),
                    "Reset did not appear immediately before Copy in the correction transfer row.");
                await editor.OpenFolderAsync(folder);
                await editor.ThumbnailsLoaded;
                Check(!editor.CanPasteCorrection && !paste.IsEnabled, "Paste was available before anything was copied.");
                editor.Warmth = 30;
                editor.RedGain = 125;
                await WaitForPreview(editor);
                var copied = EditorSettings(editor);
                ((Button)window.FindName("CopyCorrectionButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await editor.MoveMediaAsync(1);
                await WaitForPreview(editor);
                var loaded = EditorSettings(editor);
                Check(editor.FileName == "02-green.png" && loaded != copied && editor.Warmth == 0 && paste.IsEnabled,
                    "The next photo did not open with its own Auto RGB correction, or Paste stayed disabled.");
                paste.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitForPreview(editor);
                var expected = PhotoService.Correct(PhotoService.Load(Path.Combine(folder, "02-green.png"), preview: true), copied);
                Check(EditorSettings(editor) == copied && ReadPixels(editor.EditedPreview!).SequenceEqual(expected.Pixels),
                    "Paste did not apply the copied correction to the preview.");
                editor.UndoEdit();
                await WaitForPreview(editor);
                Check(EditorSettings(editor) == loaded, "Undo after paste did not return to the preceding correction.");
            }
            finally { window.Close(); }
        });

        await TestAsync("Use for next items opens later items with the current correction instead of Auto RGB until turned off", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "workflow carry");
            WriteWorkflowPhoto(Path.Combine(folder, "01.png"), 170, 120, 40);
            WriteWorkflowPhoto(Path.Combine(folder, "02.png"), 90, 160, 50);
            WriteWorkflowPhoto(Path.Combine(folder, "03.png"), 120, 90, 90);
            using var editor = new EditorViewModel();
            int autoRuns = 0;
            editor.AutoRgbApplied += (_, _) => autoRuns++;
            await editor.OpenFolderAsync(folder);
            await editor.ThumbnailsLoaded;
            editor.Warmth = 25;
            editor.BlueGain = 90;
            await WaitForPreview(editor);
            var carried = EditorSettings(editor);
            editor.CarryCorrectionForward = true;
            int before = autoRuns;
            await editor.MoveMediaAsync(1);
            await WaitForPreview(editor);
            Check(editor.FileName == "02.png" && EditorSettings(editor) == carried && autoRuns == before
                && editor.Status.Contains("Carried", StringComparison.Ordinal),
                $"The next item did not open with the carried correction: {editor.Status}");
            editor.Reset();
            Check(editor.CarryCorrectionForward, "Reset turned off Use for next items.");
            editor.Warmth = 25;
            editor.BlueGain = 90;
            editor.CarryCorrectionForward = false;
            await editor.MoveMediaAsync(1);
            await WaitForPreview(editor);
            Check(editor.FileName == "03.png" && editor.Warmth == 0 && autoRuns == before + 1,
                "Turning off Use for next items did not restore neutral Auto RGB opening.");
        });

        await TestAsync("The next ribbon item is preloaded, used when it is unchanged, and ignored when the file changes", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "workflow preload");
            string first = WriteWorkflowPhoto(Path.Combine(folder, "01.png"), 170, 120, 40);
            string second = WriteWorkflowPhoto(Path.Combine(folder, "02.png"), 90, 160, 50);
            string third = WriteWorkflowPhoto(Path.Combine(folder, "03.png"), 120, 90, 90);
            using var editor = new EditorViewModel();
            await editor.OpenFolderAsync(folder);
            await editor.ThumbnailsLoaded;
            Check(string.Equals(editor.PreloadingPath, second, StringComparison.OrdinalIgnoreCase),
                $"Opening the first item did not preload the second: {editor.PreloadingPath}");
            int used = editor.PreloadsUsed;
            await editor.MoveMediaAsync(1);
            await WaitForPreview(editor);
            using var fresh = new EditorViewModel();
            await fresh.LoadAsync(second);
            await WaitForPreview(fresh);
            Check(editor.PreloadsUsed == used + 1 && EditorSettings(editor) == EditorSettings(fresh)
                && ReadPixels(editor.EditedPreview!).SequenceEqual(ReadPixels(fresh.EditedPreview!))
                && editor.Metadata == fresh.Metadata,
                "The preloaded item differed from a normal open or was not used.");
            Check(string.Equals(editor.PreloadingPath, third, StringComparison.OrdinalIgnoreCase),
                "Moving next did not preload the following item.");
            await WaitUntil(() =>
            {
                try { WriteWorkflowPhoto(third, 30, 60, 200, 80, 60); return true; }
                catch (IOException) { return false; }
            }, "The preloaded fixture could not be replaced.");
            await editor.MoveMediaAsync(1);
            await WaitForPreview(editor);
            Check(editor.PreloadsUsed == used + 1 && editor.Preview!.PixelWidth == 80,
                "A preload of a file that changed afterwards was used instead of the new contents.");
            Check(File.Exists(first), "Preloading changed the source files.");
        });

        await TestAsync("Show processed recognizes final markers only, combines with media filters and excludes unfinished videos", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "processed ribbon");
            string source = WriteWorkflowPhoto(Path.Combine(folder, "01.corrected.reef.png"), 90, 160, 50);
            foreach (string name in new[] { "02.CORRECTED.png", "03.approved.png", "04.original.png" })
                File.Copy(source, Path.Combine(folder, name));
            File.WriteAllText(Path.Combine(folder, $".seaclear-export-{Guid.NewGuid():N}.mp4.{Guid.NewGuid():N}.mp4"), "in progress");
            using var editor = new EditorViewModel();
            await editor.OpenFolderAsync(folder);
            Check(editor.MediaItems.Single().Path == source, "Processed or temporary files appeared in the review queue.");
            editor.ShowProcessed = true;
            Check(editor.MediaItems.Count == 4 && editor.SelectedMediaIndex == 0, "Showing processed files lost a photo or exposed an unfinished video.");
            await editor.MoveMediaAsync(1);
            Check(editor.FileName == "02.CORRECTED.png", "Navigation skipped a visible processed photo.");
            editor.ShowProcessed = false;
            Check(editor.SelectedMediaIndex == -1 && editor.FileName == "02.CORRECTED.png" && editor.MediaItems.Single().Path == source,
                "Hiding the selected edit changed the preview or left a stale selection.");
            await editor.MoveMediaAsync(1);
            Check(editor.SourcePath == source, "Navigation did not return to the unprocessed photo.");
        });

        await TestAsync("Undo reverses Save edited and Keep original moves, recycles the saved edit, and reopens the item", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "workflow undo");
            string trash = Path.Combine(TemporaryDirectory, "workflow undo trash");
            string first = WriteWorkflowPhoto(Path.Combine(folder, "01.png"), 170, 120, 40);
            WriteWorkflowPhoto(Path.Combine(folder, "02.png"), 90, 160, 50);
            WriteWorkflowPhoto(Path.Combine(folder, "03.png"), 120, 90, 90);
            byte[] original = File.ReadAllBytes(first);
            var recycled = new List<string>();
            using var editor = new EditorViewModel(MoveToTrash(trash, recycled));
            await editor.OpenFolderAsync(folder);
            await editor.ThumbnailsLoaded;
            Check(!editor.CanUndoReview && editor.UndoReviewToolTip.Contains("Nothing to undo"), "Undo was available before any review.");
            editor.Warmth = 20;
            await editor.ReviewAsync(ReviewAction.KeepCorrected);
            string saved = Path.Combine(folder, "01.corrected.png");
            Check(File.Exists(saved) && !File.Exists(first) && editor.FileName == "02.png" && editor.CanUndoReview
                && editor.UndoReviewToolTip.Contains("01.png"), "Save edited did not offer an undo.");
            editor.ShowProcessed = true;
            Check(editor.MediaItems.Count == 4 && editor.MediaItems[editor.SelectedMediaIndex].FileName == "02.png",
                "The processed filter did not reveal both saved files in the current folder.");
            await editor.UndoReviewAsync();
            Check(File.ReadAllBytes(first).SequenceEqual(original) && !File.Exists(Path.Combine(folder, "01.original.png"))
                && recycled.SequenceEqual([saved]) && !File.Exists(saved)
                && editor.FileName == "01.png" && editor.SelectedMediaIndex == 0 && editor.MediaItems.Count == 3
                && editor.Warmth == 0 && !editor.CanUndoReview,
                $"Undoing Save edited did not restore the original, recycle the save, and reopen it: {editor.Status}");
            Check(editor.ActivityLog.Entries.Any(entry => entry.Kind == FileActivityKind.Recycled
                && string.Equals(entry.Path, saved, StringComparison.OrdinalIgnoreCase)), "The recycled saved edit was not logged.");
            await editor.ReviewAsync(ReviewAction.KeepAsIs);
            Check(File.Exists(Path.Combine(folder, "01.approved.png")) && editor.FileName == "02.png"
                && editor.MediaItems[0].FileName == "01.approved.png", "Keep original did not rename the file and advance.");
            await editor.UndoReviewAsync();
            Check(File.ReadAllBytes(first).SequenceEqual(original) && !File.Exists(Path.Combine(folder, "01.approved.png"))
                && editor.FileName == "01.png" && editor.MediaItems.Count == 3,
                "Undoing Keep original did not move the file back and reopen it.");
            await editor.ReviewAsync(ReviewAction.Delete);
            Check(editor.CanUndoReview && editor.FileName == "02.png", "Delete did not offer an undo.");
            await editor.UndoReviewAsync();
            Check(!editor.CanUndoReview && editor.Status.StartsWith("Cannot undo", StringComparison.Ordinal)
                && editor.FileName == "02.png" && editor.MediaItems.Count == 2,
                "An untracked Recycle Bin item was not reported or changed the editor.");
        });

        await TestAsync("Burst grouping marks photos taken seconds apart, and the burst window previews and saves them together", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "workflow burst");
            string trash = Path.Combine(TemporaryDirectory, "workflow burst trash");
            var start = new DateTime(2024, 5, 6, 7, 8, 9);
            string[] names = ["01.tif", "02.tif", "03.tif", "04.tif", "05.tif", "06.tif", "07.tif"];
            double?[] offsets = [0, 2, 4, 60, null, 100, 101];
            for (int i = 0; i < names.Length; i++)
                WriteWorkflowPhoto(Path.Combine(folder, names[i]), (byte)(150 - i * 10), 120, (byte)(40 + i * 5), 64 + i * 4, 48,
                    offsets[i] is { } offset ? start.AddSeconds(offset) : null);
            var originals = names.Take(3).ToDictionary(name => name, name => File.ReadAllBytes(Path.Combine(folder, name)));
            var recycled = new List<string>();
            var window = new MainWindow(new EditorViewModel(MoveToTrash(trash, recycled)));
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.OpenFolderAsync(folder);
                await editor.ThumbnailsLoaded;
                var items = editor.MediaItems.ToArray();
                Check(items.Select(item => item.BurstLabel).SequenceEqual(["BURST 1/3", "BURST 2/3", "BURST 3/3", "", "", "BURST 1/2", "BURST 2/2"])
                    && items.Take(3).All(item => item.IsBurst && !item.IsAlternateBurst)
                    && items.Skip(5).All(item => item.IsBurst && item.IsAlternateBurst)
                    && !items[3].IsBurst && !items[4].IsBurst,
                    $"Burst grouping was incorrect: {string.Join(", ", items.Select(item => $"{item.FileName}={item.BurstLabel}"))}");
                var view = (Button)window.FindName("ViewBurstButton");
                window.UpdateLayout();
                Check(editor.HasCurrentBurst && editor.CurrentBurst.Count == 3 && view.IsVisible && view.IsEnabled
                    && (string)view.Content == "View burst (3)", "The View burst button did not reflect the selected burst.");
                var ribbonTile = PhotoHoverTile(window, "02.tif");
                var border = (Border)ribbonTile.Template.FindName("Tile", ribbonTile);
                Check(border.BorderBrush.ToString() == "#FFF2B544"
                    && ((Border)PhotoHoverTile(window, "07.tif").Template.FindName("Tile", PhotoHoverTile(window, "07.tif"))).BorderBrush.ToString() == "#FFB28DFF"
                    && ((Border)PhotoHoverTile(window, "04.tif").Template.FindName("Tile", PhotoHoverTile(window, "04.tif"))).BorderBrush.ToString() != "#FFF2B544",
                    "Burst tiles were not outlined in alternating burst colors.");

                editor.Warmth = 30;
                await WaitForPreview(editor);
                view.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var burst = window.OwnedWindows.OfType<BurstWindow>().Single();
                await burst.RenderTask;
                var tiles = ((WrapPanel)burst.FindName("TilePanel")).Children.OfType<Border>().ToArray();
                BitmapSource TileBitmap(string name) => (BitmapSource)((Image)((StackPanel)tiles
                    .Single(tile => ((MediaItem)tile.Tag).FileName == name).Child).Children[0]).Source;
                byte[] Expected(string name)
                {
                    var frame = PhotoService.Load(Path.Combine(folder, name), preview: true, 480);
                    return PhotoService.CorrectInto(frame, new byte[frame.Pixels.Length], editor.CurrentCorrection).Pixels;
                }
                Check(tiles.Length == 3 && burst.Items.Count == 3 && names.Take(3).All(name => ReadPixels(TileBitmap(name)).SequenceEqual(Expected(name)))
                    && tiles[0].BorderBrush.ToString() == "#FF4DDCC3",
                    "The burst window did not show every burst photo with the current correction.");
                editor.Warmth = -20;
                await WaitForPreview(editor);
                await Task.Delay(450);
                await burst.RenderTask;
                Check(ReadPixels(TileBitmap("03.tif")).SequenceEqual(Expected("03.tif")), "The burst window did not follow a correction change.");
                tiles[1].RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount,
                    System.Windows.Input.MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                await WaitUntil(() => editor.FileName == "02.tif" && !editor.IsBusy, "Clicking a burst tile did not open it.");
                Check(burst.IsVisible && tiles[1].BorderBrush.ToString() == "#FF4DDCC3" && tiles[0].BorderBrush.ToString() != "#FF4DDCC3",
                    "The burst window closed or did not highlight the newly opened photo.");
                editor.Warmth = 15;
                await WaitForPreview(editor);
                var settings = editor.CurrentCorrection;
                ((Button)burst.FindName("SaveAllButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitUntil(() => !burst.IsVisible && !editor.IsBusy && editor.FileName == "04.tif"
                    && editor.Status.StartsWith("Saved 3 of 3 burst photos", StringComparison.Ordinal),
                    $"Saving the burst did not finish and move on: {editor.Status}");
                foreach (string name in names.Take(3))
                {
                    string output = Path.Combine(folder, Path.ChangeExtension(name, ".corrected.png"));
                    string original = Path.Combine(folder, Path.ChangeExtension(name, ".original" + Path.GetExtension(name)));
                    var expected = PhotoService.Correct(PhotoService.Load(original, false), settings);
                    Check(File.Exists(output) && PhotoService.Load(output, false).Pixels.SequenceEqual(expected.Pixels)
                        && File.ReadAllBytes(original).SequenceEqual(originals[name])
                        && !File.Exists(Path.Combine(folder, name)),
                        $"Burst photo {name} was not saved with the shared correction and archived.");
                }
                Check(editor.MediaItems.Count == 4 && editor.UndoCount == 3 && !editor.HasCurrentBurst,
                    $"The ribbon or undo history was wrong after saving the burst: items={editor.MediaItems.Count}, undo={editor.UndoCount}");
                await editor.UndoReviewAsync();
                Check(File.Exists(Path.Combine(folder, "03.tif")) && editor.FileName == "03.tif"
                    && recycled.Count == 1 && editor.MediaItems.Count == 5, "Undo did not restore the last burst photo.");

                // Test en-masse deletion inside the remaining second burst (06.tif and 07.tif).
                await editor.SelectMediaAsync(editor.MediaItems.IndexOf(editor.MediaItems.Single(item => item.FileName == "06.tif")));
                await WaitForPreview(editor);
                view.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var burst2 = window.OwnedWindows.OfType<BurstWindow>().Single();
                await burst2.RenderTask;
                var selectAll = (Button)burst2.FindName("SelectAllButton");
                var clearAll = (Button)burst2.FindName("ClearAllButton");
                var deleteMarked = (Button)burst2.FindName("DeleteMarkedButton");
                Check(!deleteMarked.IsEnabled && burst2.Items.Count == 2,
                    "Burst en-masse delete should start with nothing marked.");
                selectAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(deleteMarked.IsEnabled && deleteMarked.Content.ToString() == "Delete marked (2)",
                    $"Burst Select all did not mark both photos: '{deleteMarked.Content}'.");
                clearAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!deleteMarked.IsEnabled, "Burst Clear all did not clear deletion marks.");
                var secondBox = ((StackPanel)((WrapPanel)burst2.FindName("TilePanel")).Children.OfType<Border>()
                    .Single(tile => ((MediaItem)tile.Tag).FileName == "07.tif").Child).Children.OfType<CheckBox>().Single();
                secondBox.IsChecked = true;
                Check(deleteMarked.Content.ToString() == "Delete marked (1)" && deleteMarked.IsEnabled,
                    "Checking a single burst photo did not enable Delete marked (1).");
                deleteMarked.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await burst2.DeleteTask;
                Check(!burst2.IsVisible && !File.Exists(Path.Combine(folder, "07.tif"))
                    && File.Exists(Path.Combine(folder, "06.tif"))
                    && editor.MediaItems.All(item => item.FileName != "07.tif"),
                    "Burst Delete marked did not recycle the marked photo and close when fewer than 2 photos remained.");
            }
            finally { window.Close(); }
        });

        string videoFolder = Path.Combine(TemporaryDirectory, "workflow video");
        Directory.CreateDirectory(videoFolder);
        foreach (string name in new[] { "01-clip.mp4", "02-clip.mp4" })
            await RunVideoToolAsync("ffmpeg",
            [
                "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=64x48:rate=5:duration=1",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", Path.Combine(videoFolder, name)
            ]);
        WriteWorkflowPhoto(Path.Combine(videoFolder, "03-photo.png"), 170, 120, 40);

        await TestAsync("An export finishing during review undo keeps its own undo entry", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "workflow overlapping undo");
            string photo = WriteWorkflowPhoto(Path.Combine(folder, "01.png"), 170, 120, 40);
            string clip = Path.Combine(folder, "02.mp4");
            File.Copy(Path.Combine(videoFolder, "01-clip.mp4"), clip);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var recycleStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var editor = new EditorViewModel(async path =>
            {
                recycleStarted.SetResult();
                await gate.Task;
                File.Move(path, path + ".recycled");
            })
            {
                UseDirectXExport = false,
                UseHardwareEncoding = false,
                BackgroundExportGate = recycleStarted.Task
            };
            await editor.OpenFolderAsync(folder);
            await editor.ThumbnailsLoaded;
            await editor.ReviewAsync(ReviewAction.KeepCorrected);
            Check(await editor.QueueBackgroundExportAsync(clip), "The video was not queued.");
            var undo = editor.UndoReviewAsync();
            try { await editor.BackgroundExportsCompleted.WaitAsync(TimeSpan.FromSeconds(20)); }
            finally { gate.SetResult(); }
            await undo;
            Check(File.Exists(photo) && editor.UndoCount == 1 && editor.UndoReviewToolTip.Contains("02.mp4"),
                "Undo discarded the newer video entry instead of the restored photo.");
        });

        await TestAsync("Cancel during background startup keeps the source reserved through decoder cleanup", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "workflow cancel startup");
            Directory.CreateDirectory(folder);
            string clip = Path.Combine(folder, "clip.mp4");
            File.Copy(Path.Combine(videoFolder, "01-clip.mp4"), clip);
            using var editor = new EditorViewModel();
            await editor.OpenFolderAsync(folder);
            await editor.ThumbnailsLoaded;
            Check(await editor.QueueBackgroundExportAsync(clip), "The video was not queued.");
            await Task.Yield();
            bool reserved = editor.BackgroundExportCount == 1;
            editor.CancelBackgroundExports();
            await editor.BackgroundExportsCompleted;
            await WaitUntil(() => !editor.IsBusy, "The canceled source did not finish reopening.");
            Check(reserved && !editor.HasBackgroundExports && File.Exists(clip) && editor.FileName == "clip.mp4"
                && Directory.GetFiles(folder, "*.corrected.mp4").Length == 0, "Cancellation missed a starting export.");
            await editor.StopPlaybackAsync();
        });

        await TestAsync("Ribbon hover previews only items of the open item's type", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.OpenFolderAsync(videoFolder);
                await editor.ThumbnailsLoaded;
                editor.PausePlayback();
                await WaitForPreview(editor);
                var photo = PhotoHoverTile(window, "03-photo.png");
                HoverPhotoTile(photo);
                await Task.Delay(400);
                CheckPhotoHoverHidden(window);
                HoverPhotoTile(photo, leave: true);
                var other = PhotoHoverTile(window, "02-clip.mp4");
                HoverPhotoTile(other);
                await WaitForPhotoHover(window, "02-clip.mp4");
                Check(editor.FileName == "01-clip.mp4" && editor.IsVideo, "Hovering another video replaced the open video.");
                HoverPhotoTile(other, leave: true);
                CheckPhotoHoverHidden(window);
                await editor.SelectMediaAsync(2);
                await WaitForPreview(editor);
                HoverPhotoTile(PhotoHoverTile(window, "02-clip.mp4"));
                await Task.Delay(400);
                CheckPhotoHoverHidden(window);
            }
            finally { window.Close(); }
        });

        await TestAsync("Archiving a video exports it in the background, opens the next item at once, and can be canceled or undone", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "workflow background");
            Directory.CreateDirectory(folder);
            foreach (string file in Directory.GetFiles(videoFolder))
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            string first = Path.Combine(folder, "01-clip.mp4");
            string second = Path.Combine(folder, "02-clip.mp4");
            byte[] original = File.ReadAllBytes(first);
            string trash = Path.Combine(TemporaryDirectory, "workflow background trash");
            var recycled = new List<string>();
            var window = new MainWindow(new EditorViewModel(MoveToTrash(trash, recycled)));
            bool closed = false;
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                editor.UseDirectXExport = editor.UseHardwareEncoding = false;
                await editor.OpenFolderAsync(folder);
                await editor.ThumbnailsLoaded;
                editor.PausePlayback();
                editor.Warmth = 20;
                await WaitForPreview(editor);
                ChooseExportName(window, archive: true);
                await window.ExportWithCompletionAsync(first);
                Check(editor.FileName == "02-clip.mp4" && editor.CanEdit
                    && editor.MediaItems.All(item => item.FileName != "01-clip.mp4"),
                    $"Archiving a video did not move straight on to the next item: {editor.Status}");
                editor.PausePlayback();
                await editor.BackgroundExportsCompleted;
                window.UpdateLayout();
                string[] outputs = Directory.GetFiles(folder, "*.corrected.mp4");
                Check(outputs.Length == 1 && Path.GetFileName(outputs[0]) == "01-clip.48p.corrected.mp4"
                    && !File.Exists(first) && File.ReadAllBytes(Path.Combine(folder, "01-clip.48p.original.mp4")).SequenceEqual(original)
                    && !editor.HasBackgroundExports && editor.BackgroundExportStatus.StartsWith("Background: Saved", StringComparison.Ordinal)
                    && ((TextBlock)window.FindName("BackgroundExportText")).IsVisible
                    && !((Button)window.FindName("CancelBackgroundExportsButton")).IsVisible
                    && editor.CanUndoReview && editor.UndoReviewToolTip.Contains("01-clip.mp4"),
                    $"The background export did not publish, archive and offer undo: {editor.BackgroundExportStatus}");
                string codec = await RunVideoToolAsync("ffprobe", ["-v", "error", "-select_streams", "v:0",
                    "-show_entries", "stream=codec_name", "-of", "csv=p=0", outputs[0]]);
                Check(codec.Trim().Length > 0, "The background export was not a playable video.");

                await WaitForPreview(editor);
                var gate = new TaskCompletionSource();
                editor.BackgroundExportGate = gate.Task;
                ChooseExportName(window, archive: true);
                await window.ExportWithCompletionAsync(second);
                Check(editor.HasBackgroundExports && editor.FileName == "03-photo.png", "The second video was not queued.");
                var prompt = await OpenExitPrompt(window);
                var rows = (StackPanel)prompt.FindName("JobPanel");
                Image? RowImage() => rows.Children.Count == 1 ? FindVisuals<Image>(rows.Children[0]).SingleOrDefault() : null;
                await WaitUntil(() => RowImage()?.Source is BitmapSource, "The exit prompt did not show the export's opening frame.");
                var queuedJob = prompt.Items.Single();
                var opening = (BitmapSource)RowImage()!.Source;
                Check(queuedJob.FileName == "02-clip.mp4" && queuedJob.State == "Queued" && !queuedJob.IsRunning
                    && System.Text.RegularExpressions.Regex.IsMatch(queuedJob.Duration, @"^\d+:\d\d\.\d$")
                    && Math.Max(opening.PixelWidth, opening.PixelHeight) <= 160
                    && ((TextBlock)prompt.FindName("TitleText")).Text == "1 video export has not finished"
                    && FindVisuals<TextBlock>(rows).Any(text => text.Text == "02-clip.mp4")
                    && FindVisuals<TextBlock>(rows).Any(text => text.Text == "Duration " + queuedJob.Duration),
                    $"The exit prompt did not list the queued export's name, duration and state: {queuedJob}");
                ((Button)prompt.FindName("StayButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitUntil(() => !prompt.IsVisible, "Keep SeaClear open did not close the prompt.");
                Check(window.IsVisible && editor.HasBackgroundExports && File.Exists(second),
                    "Keeping SeaClear open closed it or dropped the queued export.");
                ((Button)window.FindName("ExportQueueButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var queue = window.ExportQueueWindow!;
                var queueRows = (StackPanel)queue.FindName("JobPanel");
                var cancelAll = (Button)queue.FindName("ExitButton");
                Check(queue.IsVisible && queue.Owner == window
                    && queue.Items.Single().FileName == "02-clip.mp4" && queueRows.Children.Count == 1
                    && ((TextBlock)queue.FindName("TitleText")).Text == "1 video export in the queue"
                    && cancelAll.IsVisible && Equals(cancelAll.Content, "Cancel all"),
                    "Export queue did not list the queued export.");
                ((Button)window.FindName("ExportQueueButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!queue.IsVisible && window.ExportQueueWindow is null && window.IsVisible,
                    "Clicking Export queue while the queue was open did not close it.");
                ((Button)window.FindName("ExportQueueButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                queue = window.ExportQueueWindow!;
                queueRows = (StackPanel)queue.FindName("JobPanel");
                cancelAll = (Button)queue.FindName("ExitButton");
                Check(queue.IsVisible && queueRows.Children.Count == 1, "Export queue did not reopen after being closed.");
                ((Button)window.FindName("CancelBackgroundExportsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                gate.SetResult();
                editor.BackgroundExportGate = null;
                await editor.BackgroundExportsCompleted;
                await WaitUntil(() => queueRows.Children.Count == 0 && !cancelAll.IsVisible
                    && ((TextBlock)queue.FindName("TitleText")).Text == "No video exports are queued",
                    "The open export queue did not update when its jobs were canceled.");
                ((Button)queue.FindName("StayButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!queue.IsVisible && window.ExportQueueWindow is null && window.IsVisible, "Closing the export queue failed.");
                Check(File.Exists(second) && Directory.GetFiles(folder, "*.corrected.mp4").Length == 1
                    && editor.MediaItems.Any(item => item.FileName == "02-clip.mp4") && editor.FileName == "03-photo.png"
                    && editor.BackgroundExportStatus.Contains("canceled", StringComparison.OrdinalIgnoreCase),
                    $"Canceling the background export lost or published the video: {editor.BackgroundExportStatus}");

                await editor.UndoReviewAsync();
                await WaitUntil(() => !editor.IsBusy, "Undo did not finish.");
                Check(File.ReadAllBytes(first).SequenceEqual(original) && recycled.Count == 1 && editor.FileName == "01-clip.mp4"
                    && Directory.GetFiles(folder, "*.corrected.mp4").Length == 0, "Undo did not reverse the background export.");
                editor.PausePlayback();

                await WaitForPreview(editor);
                var exitGate = new TaskCompletionSource();
                editor.BackgroundExportGate = exitGate.Task;
                ChooseExportName(window, archive: true);
                await window.ExportWithCompletionAsync(first);
                prompt = await OpenExitPrompt(window);
                ((Button)prompt.FindName("ExitButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                exitGate.SetResult();
                await WaitUntil(() => !window.IsVisible, "Cancel exports and exit did not close SeaClear.");
                closed = true;
                Check(File.ReadAllBytes(first).SequenceEqual(original) && Directory.GetFiles(folder, "*.corrected.mp4").Length == 0
                    && !editor.HasBackgroundExports, "Exiting published the canceled export or lost its original.");
            }
            finally
            {
                await window.Editor.BackgroundExportsCompleted;
                if (!closed)
                    window.Close();
            }
        });
    }
}
