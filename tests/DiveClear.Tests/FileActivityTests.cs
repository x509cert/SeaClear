using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DiveClear.App;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task RunFileActivityTests()
    {
        await TestAsync("Recycle Bin restoration keeps exact file identities and never replaces an occupied path", async () =>
        {
            string path = Path.Combine(TemporaryDirectory, "restore exact file " + Guid.NewGuid().ToString("N") + ".png");
            byte[] first = [1, 2, 3], second = [4, 5, 6];
            await File.WriteAllBytesAsync(path, first);
            string firstItem = await RecycleBinService.MoveTrackedAsync(path)
                ?? throw new InvalidOperationException("Recycling did not capture a restorable Shell item.");
            await File.WriteAllBytesAsync(path, second);
            string secondItem = await RecycleBinService.MoveTrackedAsync(path)
                ?? throw new InvalidOperationException("The second recycle did not capture a Shell item.");
            Check(firstItem != secondItem && !File.Exists(path), "Repeated recycling did not retain distinct identities.");
            try
            {
                string firstCopyPath, secondCopyPath;
                await using (var firstCopy = await RecycleBinService.CopyForViewingAsync(path, firstItem))
                await using (var secondCopy = await RecycleBinService.CopyForViewingAsync(path, secondItem))
                {
                    firstCopyPath = firstCopy.Path;
                    secondCopyPath = secondCopy.Path;
                    Check(firstCopyPath != secondCopyPath && Path.GetFileName(firstCopyPath) == Path.GetFileName(path)
                        && File.ReadAllBytes(firstCopyPath).SequenceEqual(first)
                        && File.ReadAllBytes(secondCopyPath).SequenceEqual(second) && !File.Exists(path),
                        "Viewing copies changed the original location or selected the wrong recycled file.");
                }
                Check(!File.Exists(firstCopyPath) && !Directory.Exists(Path.GetDirectoryName(firstCopyPath))
                    && !File.Exists(secondCopyPath) && !Directory.Exists(Path.GetDirectoryName(secondCopyPath)),
                    "Temporary viewing copies or their folders were not removed.");
                Check(await RecycleBinService.RestoreAsync(path, firstItem) == path && File.ReadAllBytes(path).SequenceEqual(first),
                    "Restoring the older entry selected the wrong file.");
                await using (var copy = await RecycleBinService.CopyForViewingAsync(path, secondItem))
                    Check(File.ReadAllBytes(copy.Path).SequenceEqual(second) && File.ReadAllBytes(path).SequenceEqual(first),
                        "Viewing a recycled file replaced an occupied original path or copied its occupant.");
                await ThrowsAsync<IOException>(() => RecycleBinService.RestoreAsync(path, secondItem));
                Check(File.ReadAllBytes(path).SequenceEqual(first), "An occupied restore path was overwritten.");
                File.Move(path, path + ".first");
                Check(await RecycleBinService.RestoreAsync(path, secondItem) == path && File.ReadAllBytes(path).SequenceEqual(second),
                    "The second recycled file was not preserved after a blocked restore.");
            }
            finally
            {
                if (!File.Exists(path + ".first"))
                    await RecycleBinService.RestoreAsync(path + ".first", firstItem);
                if (!File.Exists(path))
                    await RecycleBinService.RestoreAsync(path, secondItem);
            }
        });

        string local = Path.Combine(TemporaryDirectory, "no-recycle-bin.png");
        string share = $@"\\localhost\{local[0]}${local[2..]}";
        await File.WriteAllBytesAsync(local, [7, 8, 9]);
        // Windows has no Recycle Bin for network paths. The administrative share needs an administrator account.
        if (File.Exists(share))
            await TestAsync("A file in a location without a Recycle Bin is kept rather than permanently deleted", async () =>
            {
                await ThrowsAsync<IOException>(() => RecycleBinService.MoveAsync(share));
                Check(File.Exists(local) && File.ReadAllBytes(local).SequenceEqual(new byte[] { 7, 8, 9 }),
                    "Recycling permanently deleted a file that Windows could not recycle.");
            });
        else
            Console.WriteLine("SKIP: The administrative share is unavailable, so recycling without a Recycle Bin was not checked.");

        await TestAsync("Recycled photos can be viewed without restoring them, and unavailable recycled files report a viewing error", async () =>
        {
            string path = CreateFixture("recycled-photo-view.png", 48, 32);
            byte[] original = File.ReadAllBytes(path);
            string recycledItem = await RecycleBinService.MoveTrackedAsync(path)
                ?? throw new InvalidOperationException("Recycling did not capture a viewable Shell item.");
            var log = new FileActivityLog();
            var entry = log.Record(FileActivityKind.Recycled, path, recycledItem: recycledItem);
            var peek = new MediaPeekWindow(entry);
            try
            {
                peek.Show();
                await peek.Loading;
                string copyPath = peek.Editor.SourcePath!;
                Check(entry.CanView && peek.Editor.HasImage && !peek.Editor.IsVideo
                    && peek.PeekPath == path && peek.PeekFileName == Path.GetFileName(path)
                    && copyPath != path && File.ReadAllBytes(copyPath).SequenceEqual(original)
                    && !File.Exists(path) && entry.State == FileActivityState.Recycled && log.Count == 1,
                    "Viewing a recycled photo restored it, changed its bytes, or did not display it.");
                peek.Close();
                await peek.Released;
                Check(!File.Exists(copyPath) && !Directory.Exists(Path.GetDirectoryName(copyPath)),
                    "Closing the photo viewer kept its temporary copy.");
            }
            finally { await peek.CloseAndReleaseAsync(); }

            await RecycleBinService.RestoreAsync(path, recycledItem);
            var unavailable = new MediaPeekWindow(entry);
            try
            {
                unavailable.Show();
                await unavailable.Loading;
                Check(!unavailable.Editor.HasImage
                    && ((TextBlock)unavailable.FindName("PeekStatus")).Text.StartsWith("Could not view ", StringComparison.Ordinal)
                    && entry.State == FileActivityState.Recycled && File.ReadAllBytes(path).SequenceEqual(original),
                    "An unavailable recycled item did not report a viewing error or changed the recovered file.");
            }
            finally { await unavailable.CloseAndReleaseAsync(); }
        });

        await TestAsync("Restoring a recycled photo reopens it and failures preserve the current edit", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "activity-restore-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string fixture = CreateFixture("activity-restore.png", 48, 32);
            string path = Path.Combine(folder, "a.png");
            File.Copy(fixture, path);
            File.Copy(fixture, Path.Combine(folder, "b.png"));
            byte[] original = File.ReadAllBytes(path);
            using var editor = new EditorViewModel();
            await editor.OpenFolderAsync(folder);
            await editor.ReviewAsync(ReviewAction.Delete);
            await WaitForPreview(editor);
            var entry = editor.ActivityLog.Entries[0];
            Check(entry.CanReload && entry.ReloadLabel == "Restore to edit", "The recycled photo cannot be reused.");
            editor.Exposure = 0.5;
            string? current = editor.SourcePath;
            File.WriteAllText(path, "Do not replace this file");
            Check(!await editor.OpenActivityFileAsync(entry) && File.ReadAllText(path) == "Do not replace this file"
                && editor.SourcePath == current && editor.Exposure == 0.5 && !editor.IsBusy
                && entry.State == FileActivityState.Recycled && editor.Status.Contains("already occupied", StringComparison.Ordinal),
                "A blocked restore replaced a file or disturbed the current edit.");
            File.Delete(path);
            Check(await editor.OpenActivityFileAsync(entry) && editor.SourcePath == path
                && entry.IsAvailable && entry.ReloadLabel == "Reload to edit"
                && File.ReadAllBytes(path).SequenceEqual(original) && editor.ActivityLog.Count == 1,
                "Restore did not reopen the original bytes and refresh the activity entry.");
            await WaitForPreview(editor);
            await editor.ReviewAsync(ReviewAction.Delete);
            var missing = editor.ActivityLog.Entries[0];
            await RecycleBinService.RestoreAsync(path + ".recovered.png", missing.RecycledItem!);
            current = editor.SourcePath;
            editor.Exposure = 0.75;
            Check(!await editor.OpenActivityFileAsync(missing) && editor.SourcePath == current
                && editor.Exposure == 0.75 && !editor.IsBusy && missing.State == FileActivityState.Recycled
                && editor.Status.StartsWith("Could not restore a.png", StringComparison.Ordinal),
                "An unavailable recycled item changed the edit or did not report restoration failure.");
        });

        await TestAsync("The session activity log records saves, moves, and recycles, and can reopen or recycle logged files", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "file-activity");
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
            Directory.CreateDirectory(folder);
            string fixture = CreateFixture("file-activity.png", 48, 32);
            foreach (string name in new[] { "a.png", "b.png", "c.png", "d.png" })
                File.Copy(fixture, Path.Combine(folder, name));
            var recycled = new List<string>();
            using var editor = new EditorViewModel(path =>
            {
                recycled.Add(path);
                File.Delete(path);
                return Task.CompletedTask;
            });
            var log = editor.ActivityLog;
            Check(log.IsEmpty && log.Summary == "No files written yet", "A new session started with file activity.");

            await editor.OpenFolderAsync(folder);
            await WaitForPreview(editor);
            string export = Path.Combine(folder, "exports", "a export.png");
            Directory.CreateDirectory(Path.GetDirectoryName(export)!);
            await editor.ExportAsync(export);
            Check(log.Count == 1 && log.Entries[0] is { Kind: FileActivityKind.SavedEdit, IsAvailable: true, Thumbnail: not null } saved
                && saved.Path == export && saved.SourcePath == Path.Combine(folder, "a.png"),
                $"Export was not logged as a saved edit with a thumbnail: {editor.Status}");

            await editor.ReviewAsync(ReviewAction.KeepCorrected);
            await WaitForPreview(editor);
            await editor.ReviewAsync(ReviewAction.KeepAsIs);
            await WaitForPreview(editor);
            await editor.ReviewAsync(ReviewAction.Delete);
            await WaitForPreview(editor);
            var kinds = log.Entries.Select(entry => entry.Kind).ToArray();
            Check(kinds.SequenceEqual([FileActivityKind.Recycled, FileActivityKind.KeptUnchanged, FileActivityKind.ArchivedOriginal,
                    FileActivityKind.SavedEdit, FileActivityKind.SavedEdit])
                && log.Entries[0].Path == Path.Combine(folder, "c.png") && log.Entries[0].State == FileActivityState.Recycled
                && log.Entries[1].Path == Path.Combine(folder, "b.approved.png")
                && log.Entries[2].Path == Path.Combine(folder, "a.original.png")
                && log.Entries[3].Path == Path.Combine(folder, "a.corrected.png")
                && log.Entries.All(entry => entry.Thumbnail is not null)
                && log.SavedCount == 2 && log.MovedCount == 2 && log.RecycledCount == 1
                && log.Summary == "2 saved files · 2 renames · 1 recycled",
                $"Review actions were not logged newest first: {string.Join(", ", kinds)}");

            var exportEntry = log.Entries.Single(entry => entry.Path == export);
            Check(await editor.RecycleActivityFileAsync(exportEntry) && !File.Exists(export) && recycled[^1] == export
                && exportEntry.State == FileActivityState.Recycled && !exportEntry.IsAvailable
                && log.Entries[0] is { Kind: FileActivityKind.Recycled } again && again.Path == export
                && editor.FileName == "d.png",
                "Recycling a logged file did not recycle it, mark it, and leave the current edit alone.");

            var correctedEntry = log.Entries.Single(entry => entry.Kind == FileActivityKind.SavedEdit && entry.IsAvailable);
            Check(await editor.OpenActivityFileAsync(correctedEntry) && editor.SourcePath == correctedEntry.Path
                && editor.HasFolder && editor.SelectedMediaIndex == -1 && editor.MediaItems.Count == 1,
                "Reloading a logged file did not open it for editing while keeping the folder ribbon.");
            await WaitForPreview(editor);
            Check(await editor.RecycleActivityFileAsync(correctedEntry) && !File.Exists(correctedEntry.Path)
                && correctedEntry.State == FileActivityState.Recycled && editor.FileName == "d.png",
                "Recycling the reloaded file did not recycle it and return to the folder.");

            var archived = log.Entries.Single(entry => entry.Kind == FileActivityKind.ArchivedOriginal);
            File.Move(archived.Path, Path.Combine(folder, "moved elsewhere.png"));
            log.Refresh();
            Check(archived.State == FileActivityState.Missing && archived.StateLabel == "Moved or missing"
                && !await editor.OpenActivityFileAsync(archived) && editor.FileName == "d.png",
                "A file moved outside SeaClear still looked available.");
        });

        await TestAsync("The Activity window lists session files with a count badge, views them small, and recycles or reloads them", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "file-activity-window");
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
            Directory.CreateDirectory(folder);
            File.Copy(CreateFixture("file-activity-window.png", 64, 48), Path.Combine(folder, "a photo.png"));
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=64x48:rate=5:duration=2",
                    "-c:v", "libx264", "-pix_fmt", "yuv420p", Path.Combine(folder, "b clip.mp4")]);
            File.Copy(CreateFixture("file-activity-window-c.png", 64, 48), Path.Combine(folder, "c photo.png"));
            var editor = new EditorViewModel();
            var window = new MainWindow(editor);
            var launched = new List<ProcessStartInfo>();
            window.StartExternalProcess = launched.Add;
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var badge = (FrameworkElement)window.FindName("FileActivityBadge");
                Check(((FrameworkElement)window.FindName("FileActivityButton")).IsVisible && !badge.IsVisible,
                    "The Activity button is missing or shows a count before any file was written.");
                window.ToggleFileActivity();
                var activity = window.ActivityWindow!;
                activity.UpdateLayout();
                Check(activity.IsVisible && ReferenceEquals(activity.Owner, window)
                    && FindByAutomationId(activity, "ActivityEmpty").IsVisible,
                    "The Activity window did not open with an empty state.");

                await editor.OpenFolderAsync(folder);
                await WaitForPreview(editor);
                await editor.ReviewAsync(ReviewAction.KeepAsIs);
                await WaitForPreview(editor);
                editor.PausePlayback();
                await editor.ReviewAsync(ReviewAction.KeepAsIs);
                await WaitForPreview(editor);
                window.UpdateLayout();
                activity.UpdateLayout();
                Check(badge.IsVisible && FindVisuals<TextBlock>(badge).Single().Text == "2"
                    && !FindByAutomationId(activity, "ActivityEmpty").IsVisible,
                    "The badge or empty state did not follow the log.");
                var cards = FindVisuals<ContentPresenter>((ItemsControl)activity.FindName("ActivityList"))
                    .Where(presenter => presenter.Content is FileActivity).ToArray();
                Check(cards.Length == 2 && cards[0].Content is FileActivity { IsVideo: true } && cards[1].Content is FileActivity { IsVideo: false },
                    "The Activity window did not list both moved files newest first.");
                Button Action(int card, string id) => FindVisuals<Button>(cards[card])
                    .Single(button => AutomationProperties.GetAutomationId(button) == id);

                Click(Action(0, "ActivityView"));
                var peek = activity.Peek!;
                await WaitUntil(() => peek.Editor.IsPlaying && peek.Editor.OriginalPreview is not null, "The video viewer did not play.");
                peek.UpdateLayout();
                var peekImage = (Image)peek.FindName("PeekImage");
                Check(peek.IsVisible && ReferenceEquals(peek.Owner, activity) && peek.Width < window.ActualWidth
                    && ReferenceEquals(peekImage.Source, peek.Editor.OriginalPreview)
                    && ((FrameworkElement)peek.FindName("PeekTimeline")).IsVisible
                    && ((FrameworkElement)peek.FindName("PeekTransport")).IsVisible
                    && editor.FileName == "c photo.png",
                    "The small viewer did not show the logged video with a timeline, or it disturbed the editor.");

                Click(Action(0, "ActivityShowInFolder"));
                Check(launched.Count == 1 && launched[0].Arguments == $"/select,\"{Path.Combine(folder, "b clip.48p.approved.mp4")}\"",
                    "Show in folder did not select the logged file in File Explorer.");

                Click(Action(0, "ActivityRecycle"));
                await WaitUntil(() => !File.Exists(Path.Combine(folder, "b clip.48p.approved.mp4")),
                    "Recycling from the Activity window did not remove the file.");
                await WaitUntil(() => editor.ActivityLog.Count == 3 && !editor.IsBusy, "The recycle was not logged.");
                activity.UpdateLayout();
                cards = FindVisuals<ContentPresenter>((ItemsControl)activity.FindName("ActivityList"))
                    .Where(presenter => presenter.Content is FileActivity).ToArray();
                Check(!peek.IsVisible && activity.Peek is null && cards.Length == 3
                    && cards[1].Content is FileActivity { State: FileActivityState.Recycled }
                    && Action(1, "ActivityView").IsEnabled && !Action(1, "ActivityRecycle").IsEnabled
                    && Action(1, "ActivityReload").IsEnabled && (string)Action(1, "ActivityReload").Content == "Restore to edit",
                    "Recycling did not close its viewer and enable restoring the recycled card.");
                Click(Action(1, "ActivityShowInFolder"));
                Check(launched.Count == 2 && launched[1].FileName == "explorer.exe"
                    && launched[1].Arguments == "shell:RecycleBinFolder"
                    && (string)Action(1, "ActivityShowInFolder").ToolTip == "Open Recycle Bin"
                    && AutomationProperties.GetName(Action(1, "ActivityShowInFolder")) == "Open Recycle Bin",
                    "The recycled item's folder action did not open or describe the Recycle Bin.");
                string clip = Path.Combine(folder, "b clip.48p.approved.mp4");
                var recycledEntry = (FileActivity)cards[1].Content;
                string? recycledIdentity = recycledEntry.RecycledItem;
                Click(Action(1, "ActivityView"));
                peek = activity.Peek!;
                await peek.Loading;
                await WaitUntil(() => peek.Editor.IsPlaying && peek.Editor.OriginalPreview is not null,
                    "The recycled video viewer did not play.");
                string copyPath = peek.Editor.SourcePath!;
                Check(copyPath != clip && File.Exists(copyPath) && !File.Exists(clip)
                    && peek.PeekFileName == "b clip.48p.approved.mp4" && recycledEntry.State == FileActivityState.Recycled
                    && recycledEntry.RecycledItem == recycledIdentity && editor.FileName == "c photo.png"
                    && editor.ActivityLog.Count == 3,
                    "Viewing the recycled video restored it, lost its identity, or disturbed the current edit.");
                Click(Action(0, "ActivityView"));
                Check(ReferenceEquals(activity.Peek, peek), "The same recycled file opened duplicate viewers.");
                peek.Close();
                await peek.Released;
                Check(!File.Exists(copyPath) && !Directory.Exists(Path.GetDirectoryName(copyPath)) && !File.Exists(clip),
                    "Closing the video viewer did not remove the temporary copy or restored the original.");
                Click(Action(1, "ActivityView"));
                peek = activity.Peek!;
                await peek.Loading;
                await WaitUntil(() => peek.Editor.IsPlaying, "The recycled video did not reopen.");
                copyPath = peek.Editor.SourcePath!;
                peek.Editor.PausePlayback();
                peek.Editor.VideoPosition = 1;
                Click(Action(1, "ActivityReload"));
                Check(!peek.IsVisible, "Restore did not close the temporary viewer before restoring.");
                await WaitUntil(() => editor.SourcePath == clip && !editor.IsBusy, "Restore did not reopen the recycled video.");
                await WaitForPreview(editor);
                await peek.Released;
                Check(!peek.IsVisible && !File.Exists(copyPath) && !Directory.Exists(Path.GetDirectoryName(copyPath)),
                    "Restoring from a seeking viewer did not close the viewer and remove its temporary copy.");
                activity.UpdateLayout();
                Check(editor.ActivityLog.Count == 3 && editor.ActivityLog.Entries.Take(2).All(entry => entry.IsAvailable)
                    && Action(0, "ActivityView").IsEnabled && Action(1, "ActivityRecycle").IsEnabled
                    && (string)Action(1, "ActivityReload").Content == "Reload to edit",
                    "Restoring did not refresh all cards referring to the same recycled video.");
                Click(Action(1, "ActivityShowInFolder"));
                Check(launched.Count == 3 && launched[2].Arguments == $"/select,\"{clip}\""
                    && (string)Action(1, "ActivityShowInFolder").ToolTip == "Show in File Explorer"
                    && AutomationProperties.GetName(Action(1, "ActivityShowInFolder")) == "Show in File Explorer",
                    "The restored item's folder action did not return to selecting the file in Explorer.");
                Click(Action(2, "ActivityReload"));
                string photo = Path.Combine(folder, "a photo.approved.png");
                await WaitUntil(() => editor.SourcePath == photo && !editor.IsBusy, "Reload did not open the logged photo.");
                await WaitForPreview(editor);
                Check(editor.CanEdit && editor.HasFolder, "The reloaded photo cannot be edited.");
                editor.ActivityLog.Record(FileActivityKind.Recycled, Path.Combine(folder, "missing folder", "recycled.png"));
                activity.UpdateLayout();
                cards = FindVisuals<ContentPresenter>((ItemsControl)activity.FindName("ActivityList"))
                    .Where(presenter => presenter.Content is FileActivity).ToArray();
                Click(Action(0, "ActivityShowInFolder"));
                Check(launched.Count == 4 && launched[3].Arguments == "shell:RecycleBinFolder",
                    "Opening the Recycle Bin depended on the original folder still existing.");
            }
            finally { window.Close(); }
        });
    }

    private static FrameworkElement FindByAutomationId(DependencyObject root, string id)
        => FindVisuals<FrameworkElement>(root).Single(element => AutomationProperties.GetAutomationId(element) == id);

    private static void Click(Button button)
    {
        Check(button.IsEnabled, $"{AutomationProperties.GetAutomationId(button)} is disabled.");
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }

    private static async Task WaitUntil(Func<bool> condition, string message)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(15))
            await Task.Delay(20);
        Check(condition(), message);
    }
}
