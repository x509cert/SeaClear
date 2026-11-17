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
                && log.Entries[1].Path == Path.Combine(folder, "color_correction_not_needed", "b.png")
                && log.Entries[2].Path == Path.Combine(folder, "original", "a.png")
                && log.Entries[3].Path == Path.Combine(folder, "color_corrected", "a.png")
                && log.Entries.All(entry => entry.Thumbnail is not null)
                && log.SavedCount == 2 && log.MovedCount == 2 && log.RecycledCount == 1
                && log.Summary == "2 saved edits · 2 moves · 1 recycled",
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
            var editor = new EditorViewModel(path =>
            {
                File.Delete(path);
                return Task.CompletedTask;
            });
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
                Check(launched.Count == 1 && launched[0].Arguments == $"/select,\"{Path.Combine(folder, "color_correction_not_needed", "b clip.mp4")}\"",
                    "Show in folder did not select the logged file in File Explorer.");

                Click(Action(0, "ActivityRecycle"));
                await WaitUntil(() => !File.Exists(Path.Combine(folder, "color_correction_not_needed", "b clip.mp4")),
                    "Recycling from the Activity window did not remove the file.");
                await WaitUntil(() => editor.ActivityLog.Count == 3 && !editor.IsBusy, "The recycle was not logged.");
                activity.UpdateLayout();
                cards = FindVisuals<ContentPresenter>((ItemsControl)activity.FindName("ActivityList"))
                    .Where(presenter => presenter.Content is FileActivity).ToArray();
                Check(!peek.IsVisible && activity.Peek is null && cards.Length == 3
                    && cards[1].Content is FileActivity { State: FileActivityState.Recycled }
                    && !Action(1, "ActivityView").IsEnabled && !Action(1, "ActivityRecycle").IsEnabled,
                    "Recycling did not close its viewer and disable the recycled card.");
                Click(Action(2, "ActivityReload"));
                string photo = Path.Combine(folder, "color_correction_not_needed", "a photo.png");
                await WaitUntil(() => editor.SourcePath == photo && !editor.IsBusy, "Reload did not open the logged photo.");
                await WaitForPreview(editor);
                Check(editor.CanEdit && editor.HasFolder, "The reloaded photo cannot be edited.");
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
