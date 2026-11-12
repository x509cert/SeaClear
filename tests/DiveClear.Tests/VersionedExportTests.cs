using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DiveClear.App;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static void ChooseExportCompletion(MainWindow window, bool archive, Action<string>? inspect = null)
    {
        void Saved(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName != nameof(EditorViewModel.Status) || !window.Editor.Status.StartsWith("Saved "))
                return;
            window.Editor.PropertyChanged -= Saved;
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var dialog = window.OwnedWindows.OfType<ExportCompletedWindow>().Single();
                string path = ((TextBlock)dialog.FindName("SavedPath")).Text;
                inspect?.Invoke(path);
                if (archive)
                    ((Button)dialog.FindName("ArchiveAndNext")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else
                    dialog.DialogResult = false;
            }));
        }
        window.Editor.PropertyChanged += Saved;
    }

    private static async Task RunVersionedExportTests()
    {
        Test("Versioned names retain dotted stems, replace old resolution suffixes and never replace existing versions", () =>
        {
            string directory = Path.Combine(TemporaryDirectory, "versioned-names");
            Directory.CreateDirectory(directory);
            string requested = Path.Combine(directory, "dive.day.720p.00.mp4");
            Check(Path.GetFileName(ExportFileNames.NextPath(requested, "720p")) == "dive.day.720p.00.mp4", "Initial version is not 00.");
            foreach (string version in new[] { "00", "02", "03" })
                File.WriteAllText(Path.Combine(directory, $"dive.day.720p.{version}.mp4"), version);
            Directory.CreateDirectory(Path.Combine(directory, "dive.day.720p.04.mp4"));
            string temporary = Path.Combine(directory, "temporary.mp4");
            File.WriteAllText(temporary, "new export");
            string published = ExportFileNames.Publish(temporary, requested, "720p");
            Check(Path.GetFileName(published) == "dive.day.720p.05.mp4" && !File.Exists(temporary)
                && File.ReadAllText(published) == "new export"
                && File.ReadAllText(Path.Combine(directory, "dive.day.720p.03.mp4")) == "03",
                "Publication filled old gaps, overwrote a prior version, or ignored a directory collision.");
            Check(Path.GetFileName(ExportFileNames.NextPath(requested, "1080p")) == "dive.day.1080p.00.mp4",
                "Changing resolution stacked suffixes or shared an unrelated version counter.");
            File.WriteAllText(Path.Combine(directory, "dive.day.720p.99.mp4"), "99");
            Check(Path.GetFileName(ExportFileNames.NextPath(requested, "720p")) == "dive.day.720p.100.mp4", "Version numbering stopped at 99.");
        });
        await TestAsync("Photo saves use full-resolution rotated dimensions and preserve previous versions while continuing edits", async () =>
        {
            string source = CreateFixture("versioned-large-photo.png", 2048, 1024);
            byte[] original = File.ReadAllBytes(source);
            using var editor = new EditorViewModel();
            await editor.LoadAsync(source);
            await WaitForPreview(editor);
            editor.RotateRight();
            editor.Warmth = 20;
            await WaitForPreview(editor);
            string requested = Path.Combine(TemporaryDirectory, "versioned-photo.png");
            var first = await editor.ExportVersionedAsync(requested);
            Check(first is not null && Path.GetFileName(first.Path) == "versioned-photo.1024x2048.00.png",
                $"Photo naming used preview rather than rotated full-resolution dimensions: {first?.Path}");
            byte[] firstBytes = File.ReadAllBytes(first!.Path);
            editor.Warmth = 40;
            await WaitForPreview(editor);
            var second = await editor.ExportVersionedAsync(first.Path);
            Check(second is not null && Path.GetFileName(second.Path) == "versioned-photo.1024x2048.01.png"
                && File.ReadAllBytes(first.Path).SequenceEqual(firstBytes) && File.ReadAllBytes(source).SequenceEqual(original)
                && editor.Warmth == 40 && editor.RotationDegrees == 90 && editor.CanEdit,
                "A repeat save overwrote output/source, stacked suffixes, reset edits or closed the source.");
            var photo = PhotoService.Load(second!.Path, false);
            Check(photo.Width == 1024 && photo.Height == 2048, "The photo suffix does not describe the actual export.");
        });
        string video = Path.Combine(TemporaryDirectory, "versioned-video-source.mp4");
        await TestAsync("Video names contain actual output resolution and increment from 00 without modifying originals", async () =>
        {
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=5:duration=0.4",
                    "-c:v", "libx264", "-pix_fmt", "yuv420p", video]);
            byte[] original = File.ReadAllBytes(video);
            using var editor = new EditorViewModel
            {
                UseDirectXExport = false,
                UseHardwareEncoding = false,
                VerificationMode = VideoVerificationMode.Quick,
                ExportResolution = VideoExportResolution.Hd720
            };
            await editor.LoadAsync(video);
            var first = await editor.ExportVersionedAsync(Path.Combine(TemporaryDirectory, "dive.mp4"));
            Check(first is not null && Path.GetFileName(first.Path) == "dive.720p.00.mp4", $"Incorrect video filename: {first?.Path}");
            byte[] saved = File.ReadAllBytes(first!.Path);
            editor.ExportResolution = VideoExportResolution.FullHd1080;
            var second = await editor.ExportVersionedAsync(first.Path);
            Check(second is not null && Path.GetFileName(second.Path) == "dive.720p.01.mp4"
                && File.ReadAllBytes(first.Path).SequenceEqual(saved) && File.ReadAllBytes(video).SequenceEqual(original),
                "Versioning overwrote a previous video or the original.");
            var actual = await VideoService.ProbeAsync(second!.Path);
            Check(actual.Width == 1280 && actual.Height == 720 && editor.ExportDetails.Contains("Quick decode checks verified"),
                "Versioned export lost the selected size or verification result.");
        });
        await TestAsync("The completion dialog can retain edits or archive the unchanged source and advance without another export", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "versioned-review");
            Directory.CreateDirectory(folder);
            File.Copy(CreateFixture("versioned-first.png", 32, 24), Path.Combine(folder, "01-first.png"));
            File.Copy(CreateFixture("versioned-next.png", 32, 24), Path.Combine(folder, "02-next.png"));
            string source = Path.Combine(folder, "01-first.png");
            byte[] original = File.ReadAllBytes(source);
            var window = new MainWindow();
            window.Show();
            try
            {
                var editor = window.Editor;
                await editor.OpenFolderAsync(folder);
                await editor.ThumbnailsLoaded;
                editor.RedGain = 120;
                editor.RotateRight();
                await WaitForPreview(editor);
                string requested = Path.Combine(folder, "color_corrected", "01-first.png");
                string? first = null, second = null;
                ChooseExportCompletion(window, false, path => first = path);
                await window.ExportWithCompletionAsync(requested);
                Check(first is not null && File.Exists(first) && File.Exists(source) && editor.FileName == "01-first.png"
                    && editor.MediaItems.Count == 2 && editor.RedGain == 120 && editor.RotationDegrees == 90
                    && !Directory.Exists(Path.Combine(folder, "original")),
                    "Continue editing moved the original, advanced, dropped edits or lost the saved copy.");
                byte[] saved = File.ReadAllBytes(first!);
                ChooseExportCompletion(window, true, path => second = path);
                await window.ExportWithCompletionAsync(requested);
                Check(second is not null && Path.GetFileName(second) == "01-first.24x32.01.png"
                    && File.ReadAllBytes(first!).SequenceEqual(saved) && File.Exists(second) && !File.Exists(source)
                    && File.ReadAllBytes(Path.Combine(folder, "original", "01-first.png")).SequenceEqual(original)
                    && editor.FileName == "02-next.png" && editor.MediaItems.Count == 1 && editor.RedGain == 120
                    && Directory.GetFiles(Path.Combine(folder, "color_corrected")).Length == 2,
                    "Archive/advance failed, changed original bytes, overwrote a version or encoded another copy.");
                await editor.ThumbnailsLoaded;
            }
            finally { window.Close(); }
        });
        await TestAsync("Archive failures preserve the saved copy and current source, and stale or missing exports cannot archive another file", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "versioned-archive-failure");
            Directory.CreateDirectory(folder);
            string source = Path.Combine(folder, "source.png");
            File.Copy(CreateFixture("versioned-failure.png", 32, 24), source);
            byte[] original = File.ReadAllBytes(source);
            using var editor = new EditorViewModel();
            await editor.LoadAsync(source);
            var saved = await editor.ExportVersionedAsync(Path.Combine(folder, "color_corrected", "source.png"));
            Check(saved is not null, "Failure fixture did not export.");
            File.WriteAllText(Path.Combine(folder, "original"), "block directory creation");
            await editor.ArchiveExportedAsync(saved!);
            Check(File.Exists(saved!.Path) && File.ReadAllBytes(source).SequenceEqual(original) && editor.CanEdit
                && editor.Status.Contains(saved.Path) && editor.Status.Contains("could not be moved"),
                "An archive failure lost the saved edit, source, current item or useful error.");
            File.Delete(Path.Combine(folder, "original"));
            File.Delete(saved.Path);
            await editor.ArchiveExportedAsync(saved);
            Check(File.Exists(source), "An absent export was allowed to archive the original.");
            string other = CreateFixture("versioned-other.png", 32, 24);
            await editor.LoadAsync(other);
            File.WriteAllText(saved.Path, "restored fixture");
            await editor.ArchiveExportedAsync(saved);
            Check(File.Exists(source) && File.Exists(other) && !Directory.Exists(Path.Combine(folder, "original")),
                "A stale export archived the newly selected source.");
        });
        await TestAsync("Video Save edited asks after each export and supports continuing before a later archive", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "versioned-video-review");
            Directory.CreateDirectory(folder);
            string source = Path.Combine(folder, "dive.mp4");
            File.Copy(video, source);
            byte[] original = File.ReadAllBytes(source);
            var window = new MainWindow { VerificationSettingsPath = Path.Combine(folder, "verification.json") };
            window.Show();
            try
            {
                var editor = window.Editor;
                editor.UseDirectXExport = editor.UseHardwareEncoding = false;
                await editor.LoadAsync(source);
                for (int version = 0; version < 2; version++)
                {
                    bool chose = false;
                    _ = window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                    {
                        var options = window.OwnedWindows.OfType<VideoVerificationWindow>().Single();
                        ((ComboBox)options.FindName("ResolutionChoice")).SelectedValue = VideoExportResolution.Hd720;
                        ((Button)options.FindName("ConfirmChoice")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }));
                    ChooseExportCompletion(window, version == 1, path =>
                    {
                        chose = true;
                        Check(Path.GetFileName(path) == $"dive.720p.{version:D2}.mp4" && File.Exists(path),
                            "Save edited displayed the wrong version or prompted before publication.");
                    });
                    var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), Environment.TickCount, Key.Enter)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    window.RaiseEvent(enter);
                    var timeout = System.Diagnostics.Stopwatch.StartNew();
                    while ((!chose || editor.IsBusy) && timeout.Elapsed < TimeSpan.FromSeconds(15))
                        await Task.Delay(20);
                    Check(chose && !editor.IsBusy && enter.Handled, "Save edited never completed its options/after-export choice.");
                    if (version == 0)
                        Check(File.Exists(source) && editor.FileName == "dive.mp4" && editor.CanEdit,
                            "Continue editing moved or closed the video.");
                    else
                        Check(!File.Exists(source) && !editor.CanEdit
                            && File.ReadAllBytes(Path.Combine(folder, "original", "dive.mp4")).SequenceEqual(original)
                            && Directory.GetFiles(Path.Combine(folder, "color_corrected"), "*.mp4").Length == 2,
                            "A later archive lost an export, re-encoded another copy or failed to preserve the original.");
                }
            }
            finally { window.Close(); }
        });
        await TestAsync("Failed or canceled versioned exports do not show completion, archive a source or leave temporary files", async () =>
        {
            var window = new MainWindow();
            window.Show();
            try
            {
                var editor = window.Editor;
                string photo = CreateFixture("versioned-failed-save.png", 32, 24);
                await editor.LoadAsync(photo);
                string blocked = Path.Combine(TemporaryDirectory, "versioned-blocked");
                File.WriteAllText(blocked, "not a directory");
                await window.ExportWithCompletionAsync(Path.Combine(blocked, "save.png"));
                Check(editor.Status.StartsWith("Could not export") && File.Exists(photo)
                    && !window.OwnedWindows.OfType<ExportCompletedWindow>().Any(), "A failed save showed a success prompt or moved its source.");
                await editor.LoadAsync(video);
                editor.UseDirectXExport = editor.UseHardwareEncoding = false;
                var before = Directory.GetFiles(TemporaryDirectory).ToHashSet(StringComparer.OrdinalIgnoreCase);
                Task export = window.ExportWithCompletionAsync(Path.Combine(TemporaryDirectory, "versioned-canceled.mp4"));
                editor.CancelExport();
                await export;
                Check(editor.Status.Contains("canceled") && File.Exists(video)
                    && !window.OwnedWindows.OfType<ExportCompletedWindow>().Any()
                    && before.SetEquals(Directory.GetFiles(TemporaryDirectory)),
                    "Canceling a save published output, showed completion or moved the source.");
                await WaitForPreview(editor);
            }
            finally { window.Close(); }
        });
    }
}
