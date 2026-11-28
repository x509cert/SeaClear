using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DiveClear.App;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task RunStarredTests()
    {
        await TestAsync("Stars persist in a hidden sidecar and follow Save edited, Keep original, Undo, and Delete", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "starred workflow");
            string trash = Path.Combine(TemporaryDirectory, "starred workflow trash");
            string first = WriteWorkflowPhoto(Path.Combine(folder, "01.png"), 170, 120, 40);
            WriteWorkflowPhoto(Path.Combine(folder, "02.png"), 90, 160, 50);
            byte[] original = File.ReadAllBytes(first);
            string sidecar = Path.Combine(folder, StarStore.SidecarName);
            var recycled = new List<string>();
            using var editor = new EditorViewModel(MoveToTrash(trash, recycled));
            await editor.OpenFolderAsync(folder);
            await editor.ThumbnailsLoaded;
            Check(editor.CanStar && !editor.IsStarred && !editor.MediaItems[0].IsStarred, "A fresh item was starred.");

            editor.ToggleStar();
            Check(editor.IsStarred && editor.MediaItems[0].IsStarred && !editor.MediaItems[1].IsStarred
                && File.Exists(sidecar) && File.GetAttributes(sidecar).HasFlag(FileAttributes.Hidden)
                && File.ReadAllBytes(first).SequenceEqual(original), "Starring did not use a hidden sidecar or changed the photo.");
            // Rewriting must work although the sidecar is hidden.
            StarStore.SetStarred(Path.Combine(folder, "02.png"), true);
            StarStore.SetStarred(Path.Combine(folder, "02.png"), false);
            StarStore.Invalidate(folder);
            Check(StarStore.IsStarred(first) && !StarStore.IsStarred(Path.Combine(folder, "02.png")),
                "The star did not persist in the sidecar.");

            await editor.ReviewAsync(ReviewAction.KeepCorrected);
            string saved = Path.Combine(folder, "Corrected", "01.png");
            Check(File.Exists(saved) && StarStore.IsStarred(saved) && !StarStore.IsStarred(first)
                && !StarStore.IsStarred(Path.Combine(folder, "Original", "01.png")) && !File.Exists(sidecar),
                "Save edited did not move the star to the saved edit.");
            await editor.UndoReviewAsync();
            Check(editor.FileName == "01.png" && editor.IsStarred && editor.MediaItems[0].IsStarred && !StarStore.IsStarred(saved),
                "Undoing Save edited did not return the star to the original.");

            await editor.ReviewAsync(ReviewAction.KeepAsIs);
            string unchanged = Path.Combine(folder, "Unchanged", "01.png");
            Check(StarStore.IsStarred(unchanged) && !StarStore.IsStarred(first), "Keep original did not move the star with the file.");
            await editor.UndoReviewAsync();
            Check(editor.IsStarred && !StarStore.IsStarred(unchanged), "Undoing Keep original did not return the star.");

            await editor.ReviewAsync(ReviewAction.Delete);
            Check(recycled.Contains(first) && !StarStore.IsStarred(first) && !File.Exists(sidecar),
                "Delete kept a star for the recycled file.");
            Check(!editor.IsStarred && editor.FileName == "02.png", "The next item showed as starred.");
            editor.ToggleStar();
            editor.ToggleStar();
            Check(!editor.IsStarred && !File.Exists(sidecar), "Unstarring the last item did not remove the sidecar.");
        });

        await TestAsync("Video thumbnails look past an exported fade-in from black", async () =>
        {
            string faded = Path.Combine(TemporaryDirectory, "starred fade-in.mp4");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-y", "-f", "lavfi", "-i", "color=c=0x40a0c0:s=64x48:r=10:d=4,fade=t=in:st=0:d=1",
                    "-c:v", "libx264", "-pix_fmt", "yuv420p", faded]);
            var info = await VideoService.ProbeAsync(faded);
            Check(VideoService.IsNearlyBlack(await VideoService.ReadFrameAsync(info, 0, true)), "The fixture did not open on black.");
            var thumbnail = await VideoService.ReadThumbnailAsync(faded, maximumEdge: 32);
            Check(!VideoService.IsNearlyBlack(thumbnail) && thumbnail.Width == 32 && thumbnail.Pixels[0] > 0x80,
                "The thumbnail showed the black fade-in frame.");
        });

        await TestAsync("See starred lists starred items across subfolders and opens them in their folder", async () =>
        {
            string root = Path.Combine(TemporaryDirectory, "starred browse");
            string sub = Path.Combine(root, "Day 2");
            string top = WriteWorkflowPhoto(Path.Combine(root, "a.png"), 170, 120, 40);
            WriteWorkflowPhoto(Path.Combine(root, "b.png"), 90, 160, 50);
            string nested = WriteWorkflowPhoto(Path.Combine(sub, "c.png"), 120, 90, 90);
            WriteWorkflowPhoto(Path.Combine(sub, "d.png"), 100, 140, 60);
            StarStore.SetStarred(nested, true);
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.OpenFolderAsync(root);
                await editor.ThumbnailsLoaded;
                Keyboard.Focus(window.MediaRibbon);
                PresentationKey(window, Key.S);
                Check(editor.IsStarred && StarStore.IsStarred(top) && editor.MediaItems[0].IsStarred, "S did not star the open item.");
                window.UpdateLayout();
                var star = (Button)window.FindName("StarButton");
                Check(star.IsEnabled && star.IsVisible && ((string)star.ToolTip).StartsWith("Starred", StringComparison.Ordinal),
                    "The preview star button did not show the starred state.");

                ((Button)window.FindName("StarredButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var starred = window.StarredWindow!;
                Check(starred is { IsVisible: true } && starred.Owner == window && window.OwnedWindows.OfType<StarredWindow>().Count() == 1,
                    "See starred did not open its window.");
                await starred.Loading;
                Check(starred.Root == root && starred.TitleLabel == "2 starred items"
                    && starred.Entries.Select(entry => (entry.FileName, entry.Location)).SequenceEqual([("a.png", "This folder"), ("c.png", "Day 2")])
                    && starred.Entries[0].IsCurrent && !starred.Entries[1].IsCurrent,
                    $"The starred list did not include subfolders: {starred.TitleLabel}");
                await WaitUntil(() => starred.Entries.All(entry => entry.Thumbnail is not null), "Starred thumbnails did not load.");
                window.ShowStarred();
                Check(window.OwnedWindows.OfType<StarredWindow>().Count() == 1, "See starred opened a second window.");

                await starred.ChangeRootAsync(root, includeSubfolders: false);
                Check(starred.Entries.Select(entry => entry.FileName).SequenceEqual(["a.png"]), "Excluding subfolders still listed them.");
                await starred.ChangeRootAsync(root, includeSubfolders: true);

                await starred.OpenAsync(starred.Entries.Single(entry => entry.FileName == "c.png"));
                Check(editor.FolderPath == sub && editor.FileName == "c.png" && editor.SelectedMediaIndex == 0
                    && editor.MediaItems.Count == 2 && editor.IsStarred
                    && starred.Entries.Single(entry => entry.FileName == "c.png").IsCurrent,
                    "Open did not switch to the starred item's folder and select it.");

                editor.ToggleStar();
                await WaitUntil(() => starred.Entries.Count == 1 && starred.TitleLabel == "1 starred item",
                    "Unstarring in the editor did not update the starred window.");
                StarStore.SetStarred(top, false);
                await WaitUntil(() => starred.Entries.Count == 0 && starred.TitleLabel == "No starred items",
                    "Unstarring the last item did not empty the starred window.");
                starred.Close();
                Check(window.StarredWindow is null, "The closed starred window was still tracked.");
            }
            finally
            {
                window.Close();
            }
        });
    }
}
