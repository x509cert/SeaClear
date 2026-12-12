using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DiveClear.App;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static void ChooseExportName(MainWindow window, string? name = null, bool cancel = false,
        Action<ExportNameWindow>? inspect = null, bool archive = false)
    {
        window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            var dialog = window.OwnedWindows.OfType<ExportNameWindow>().Single();
            inspect?.Invoke(dialog);
            if (name is not null)
                ((TextBox)dialog.FindName("BaseFileName")).Text = name;
            ((RadioButton)dialog.FindName(archive ? "ArchiveAndNext" : "ContinueEditing")).IsChecked = true;
            if (cancel)
                dialog.DialogResult = false;
            else
                ((Button)dialog.FindName("ConfirmName")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }));
    }

    private static void CheckSavedFileStatus(EditorViewModel editor, string path)
    {
        Check(editor.Status.StartsWith($"Saved {Path.GetFileName(path)} (", StringComparison.Ordinal)
            && editor.Status.Contains($"{new FileInfo(path).Length:N0} bytes"),
            $"Saved status did not identify the actual output filename and byte count: {editor.Status}");
    }

    private static async Task RunVersionedExportTests()
    {
        Test("Base filenames preserve dotted names and reject paths, reserved names, and invalid Windows names", () =>
        {
            string requested = Path.Combine(TemporaryDirectory, "dive.day.720p.02.mp4");
            Check(ExportFileNames.BaseName(requested) == "dive.day", "The base name retained generated suffixes.");
            Check(ExportFileNames.WithBaseName(requested, "reef.day two")
                == Path.Combine(TemporaryDirectory, "reef.day two.mp4"), "Editing changed the directory or extension.");
            foreach (string invalid in new[] { "", " ", ".", "..", "bad.", "bad ", @"..\escape", @"C:\escape", "bad/name",
                "bad:name", "bad*name", "CON", "nul.mp4", "LPT1", "COM9.name", new string('a', 256) })
                Throws<ArgumentException>(() => ExportFileNames.WithBaseName(requested, invalid));
        });
        await TestAsync("Save edited offers the normal base name, validates edits, supports cancel, and reports the saved file size", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "named-photo-save");
            Directory.CreateDirectory(folder);
            string source = Path.Combine(folder, "normal.photo.png");
            File.Copy(CreateFixture("named-photo-fixture.png", 32, 24), source);
            byte[] original = File.ReadAllBytes(source);
            var window = new MainWindow();
            window.Show();
            try
            {
                var editor = window.Editor;
                await editor.LoadAsync(source);
                await WaitForPreview(editor);
                window.UpdateLayout();
                var review = (WrapPanel)window.FindName("ReviewControls");
                var parent = (Grid)review.Parent;
                Check(Grid.GetRow(review) > Grid.GetRow((UIElement)window.FindName("VideoControls"))
                    && Grid.GetRow(review) < parent.Children.OfType<StackPanel>().Max(Grid.GetRow)
                    && review.HorizontalAlignment == HorizontalAlignment.Center && review.IsVisible,
                    "Review controls were not between transport controls and metadata, or disappeared for photos.");
                var save = review.Children.OfType<Button>().Single(button => button.Content.ToString() == "Save edited (Enter)");
                var delete = review.Children.OfType<Button>().Single(button => button.Content.ToString() == "Recycle (Del)");
                var keep = review.Children.OfType<Button>().Single(button => button.Content.ToString() == "Keep original (Space)");
                Check(!Equals(save.Background, keep.Background) && Equals(delete.Background, keep.Background),
                    "Save edited should have a modest accent distinct from the neutral file actions.");
                var header = ((Grid)window.Content).Children.OfType<Border>().Single(border => Grid.GetRow(border) == 0);
                var openFolder = (Button)window.FindName("OpenFolderButton");
                Check(openFolder == window.FindName("OpenFolderButton") && openFolder.IsVisible && openFolder.IsEnabled
                    && openFolder.TranslatePoint(new Point(), header).X > header.ActualWidth / 2
                    && openFolder.TranslatePoint(new Point(openFolder.ActualWidth, openFolder.ActualHeight), header).X <= header.ActualWidth,
                    "The Open folder button was missing from the top right.");
                Check(((Button)window.FindName("CancelExportButton")).Visibility == Visibility.Collapsed,
                    "Cancel export was shown while no export was running.");
                ChooseExportName(window, cancel: true, inspect: dialog =>
                {
                    dialog.UpdateLayout();
                    var actions = (StackPanel)((Button)dialog.FindName("ConfirmName")).Parent;
                    var content = (FrameworkElement)dialog.Content;
                    double actionsCenter = actions.TranslatePoint(new Point(actions.ActualWidth / 2, 0), content).X;
                    Check(Math.Abs(actionsCenter - content.ActualWidth / 2) < 0.5,
                        "The Cancel/Save button group was not centered in the save dialog.");
                    Check(((TextBox)dialog.FindName("BaseFileName")).Text == "normal.photo",
                        "The filename prompt did not default to the normal source name.");
                    Check(dialog.VideoOptions is null, "A photo save displayed video-only options.");
                    Check(((RadioButton)dialog.FindName("ArchiveAndNext")).IsChecked == true
                        && ((RadioButton)dialog.FindName("ContinueEditing")).IsChecked != true
                        && dialog.ArchiveAndMoveOn, "The combined save dialog did not default to archiving and advancing.");
                    ((TextBox)dialog.FindName("BaseFileName")).Text = @"..\invalid";
                    ((Button)dialog.FindName("ConfirmName")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(((TextBlock)dialog.FindName("NameError")).Text.Length > 0 && dialog.IsVisible && !editor.IsBusy,
                        "An invalid filename started a save or closed the prompt.");
                });
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(File.ReadAllBytes(source).SequenceEqual(original) && !Directory.Exists(Path.Combine(folder, "Corrected")),
                    "Canceling the filename prompt created output or changed the source.");
                string output = Path.Combine(folder, "Corrected", "reef.day two.32x24.00.png");
                ChooseExportName(window, "reef.day two");
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var timeout = System.Diagnostics.Stopwatch.StartNew();
                while ((!File.Exists(output) || editor.IsBusy) && timeout.Elapsed < TimeSpan.FromSeconds(15))
                    await Task.Delay(20);
                Check(output is not null && File.Exists(output)
                    && Path.GetFileName(output) == "reef.day two.32x24.00.png"
                    && File.ReadAllBytes(source).SequenceEqual(original), "The custom base filename was not used safely.");
                CheckSavedFileStatus(editor, output!);
                await WaitForPreview(editor);
                CheckSavedFileStatus(editor, output!);
                string direct = Path.Combine(folder, "direct-export.png");
                await editor.ExportAsync(direct);
                CheckSavedFileStatus(editor, direct);
            }
            finally { window.Close(); }
        });
        await TestAsync("Save dialog places Save directly above Save edited after moving, resizing and validation, without going off screen", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                await window.Editor.LoadAsync(CreateFixture("save-button-position.png", 32, 24));
                var anchor = (Button)window.FindName("SaveEditedButton");
                var work = SystemParameters.WorkArea;
                foreach (double width in new[] { 1280d, 980d })
                {
                    window.Width = width;
                    window.Height = Math.Min(820, work.Height);
                    window.Left = work.Left + Math.Max(0, (work.Width - width) / 2);
                    window.Top = work.Top;
                    await Task.Delay(40);
                    window.UpdateLayout();
                    ChooseExportName(window, cancel: true, inspect: dialog =>
                    {
                        var save = (Button)dialog.FindName("ConfirmName");
                        void CheckAlignment()
                        {
                            dialog.UpdateLayout();
                            Point target = anchor.PointToScreen(new Point(anchor.ActualWidth / 2, 0));
                            Point actual = save.PointToScreen(new Point(save.ActualWidth / 2, save.ActualHeight));
                            double gap = 8 * System.Windows.Media.VisualTreeHelper.GetDpi(anchor).DpiScaleY;
                            Check(Math.Abs(actual.X - target.X) <= 2 && Math.Abs(actual.Y - (target.Y - gap)) <= 2,
                                $"Save was not directly above Save edited: Save {actual}, anchor {target}.");
                        }
                        CheckAlignment();
                        ((TextBox)dialog.FindName("BaseFileName")).Text = @"..\invalid";
                        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        CheckAlignment();
                    });
                    await window.ExportWithCompletionAsync(Path.Combine(TemporaryDirectory, "positioned-save.png"));
                }
                window.Left = work.Left - 200;
                await Task.Delay(40);
                window.UpdateLayout();
                ChooseExportName(window, cancel: true, inspect: dialog =>
                {
                    Check(dialog.Left >= work.Left - 1 && dialog.Top >= work.Top - 1
                        && dialog.Left + dialog.ActualWidth <= work.Right + 1
                        && dialog.Top + dialog.ActualHeight <= work.Bottom + 1,
                        "Button alignment moved the save dialog outside the usable screen.");
                });
                await window.ExportWithCompletionAsync(Path.Combine(TemporaryDirectory, "positioned-save.png"));
            }
            finally { window.Close(); }
        });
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
            CheckSavedFileStatus(editor, first.Path);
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
        Test("Save still dialog notes reduced depth for deep video and unknown source formats", () =>
        {
            var deep = new SaveVideoStillWindow(new VideoInfo("deep.mov", 3840, 2160, 1, 30) { PixelFormat = "yuv420p10le" }, 270);
            Check(deep.SourceDetails.Text == $"Source frame: {3840:N0} x {2160:N0} · 10-bit (yuv420p10le)"
                && deep.OriginalDetails.Text.StartsWith($"{3840:N0} x {2160:N0} PNG", StringComparison.Ordinal)
                && deep.CorrectedDetails.Text.StartsWith($"{2160:N0} x {3840:N0} PNG", StringComparison.Ordinal)
                && deep.DepthNote.Visibility == Visibility.Visible
                && deep.DepthNote.Text.Contains("this 10-bit source is saved at 8 bits"),
                $"A 10-bit source did not show its depth or the 8-bit reduction: {deep.SourceDetails.Text} / {deep.DepthNote.Text}");
            var unknown = new SaveVideoStillWindow(new VideoInfo("unknown.avi", 64, 48, 1, 5), 0);
            Check(unknown.SourceDetails.Text == $"Source frame: 64 x 48 · color depth unknown"
                && unknown.DepthNote.Visibility == Visibility.Collapsed,
                $"An unknown pixel format was reported as a specific depth: {unknown.SourceDetails.Text}");
            deep.Close();
            unknown.Close();
        });
        await TestAsync("Save still captures the selected full-resolution video frame without advancing review", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "still-review");
            Directory.CreateDirectory(folder);
            string source = Path.Combine(folder, "reef.dive.720p.01.mp4");
            await RunVideoToolAsync("ffmpeg", ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=1680x96:rate=5:duration=2",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", source]);
            byte[] videoBytes = File.ReadAllBytes(source);
            var window = new MainWindow();
            window.Show();
            try
            {
                var editor = window.Editor;
                var button = window.SaveVideoStillButton;
                Check(!button.IsVisible, "Save still is visible without a video.");
                await editor.OpenFolderAsync(folder);
                Check(button.IsVisible && button.IsEnabled && editor.IsPlaying, "Save still is unavailable during playback.");

                string[] shownDetails = [];
                async Task Choose(bool? corrected)
                {
                    _ = window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                    {
                        var dialog = window.OwnedWindows.OfType<SaveVideoStillWindow>().Single();
                        shownDetails = [dialog.SourceDetails.Text, dialog.OriginalDetails.Text, dialog.CorrectedDetails.Text,
                            dialog.DepthNote.Visibility.ToString()];
                        if (corrected is null)
                            dialog.DialogResult = false;
                        else
                        {
                            (corrected.Value ? dialog.ColorCorrected : dialog.Original).IsChecked = true;
                            dialog.SaveStill.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                    }));
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await WaitUntil(() => !editor.IsBusy, "Saving the video still did not finish.");
                }

                await Choose(null);
                Check(editor.IsPlaying && !Directory.EnumerateDirectories(folder).Any() && editor.ActivityLog.IsEmpty,
                    "Dismissing the dialog interrupted playback or wrote a file.");
                editor.PausePlayback();
                editor.VideoPosition = 1.2;
                await WaitForPreview(editor);
                editor.Exposure = 1;
                editor.RotateRight();
                editor.ShowOriginal = true;
                var expected = await VideoService.ReadFrameAsync(editor.SourceVideo!, 1.2, preview: false);
                await Choose(false);
                string original = Path.Combine(folder, "Unchanged", "reef.dive.720p.01.png");
                Check(File.Exists(original) && PhotoService.Load(original, false).Pixels.SequenceEqual(expected.Pixels)
                    && !PhotoService.ReadDetails(original).PreviouslyEditedBySeaClear,
                    $"Original still did not preserve the full-resolution source frame: {editor.Status}");
                string output = Path.Combine(folder, "Corrected", "reef.dive.720p.01.png");
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                File.WriteAllBytes(output, [1, 2, 3]);
                await Choose(true);
                string png = "PNG · 8 bits per channel RGBA (32-bit)";
                Check(shownDetails.SequenceEqual([$"Source frame: {1680:N0} x {96:N0} · 8-bit (yuv420p)",
                    $"{1680:N0} x {96:N0} {png}", $"{96:N0} x {1680:N0} {png}", nameof(Visibility.Collapsed)]),
                    $"The still dialog misreported resolution or color depth: {string.Join(" | ", shownDetails)}");
                string numbered = Path.Combine(folder, "Corrected", "reef.dive.720p.01 (1).png");
                Check(PhotoService.ReadDetails(original) is { Width: 1680, Height: 96 } originalDetails
                    && originalDetails.Description.Contains("32-bit")
                    && PhotoService.ReadDetails(numbered) is { Width: 96, Height: 1680 } correctedDetails
                    && correctedDetails.Description.Contains("32-bit"),
                    "Saved stills do not match the resolution and color depth shown in the dialog.");
                var edited = PhotoService.Load(numbered, false);
                Check(edited.Width == expected.Height && edited.Height == expected.Width
                    && edited.Pixels.SequenceEqual(ReadPixels(PhotoService.Correct(expected, editor.CurrentCorrection).ToBitmap(90)))
                    && PhotoService.ReadDetails(numbered).PreviouslyEditedBySeaClear
                    && File.ReadAllBytes(output).SequenceEqual(new byte[] { 1, 2, 3 }),
                    "Corrected still lost the displayed edits, ignored rotation or overwrote an existing file.");
                Check(editor.FramePosition == 1.2 && editor.MediaItems.Single().Path == source
                    && editor.ActivityLog.Entries.First() is { Kind: FileActivityKind.SavedStill, Thumbnail: not null } activity
                    && activity.Path == numbered && activity.SourcePath == source && editor.ActivityLog.SavedCount == 2
                    && editor.HasUnsavedMediaEdits && videoBytes.SequenceEqual(File.ReadAllBytes(source)),
                    "Saving a still altered the video, edits, playhead or review queue, or logged the wrong file.");
            }
            finally { window.Close(); }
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
                ExportResolution = VideoExportResolution.Hd720
            };
            await editor.LoadAsync(video);
            var first = await editor.ExportVersionedAsync(Path.Combine(TemporaryDirectory, "dive.mp4"));
            Check(first is not null && Path.GetFileName(first.Path) == "dive.720p.00.mp4", $"Incorrect video filename: {first?.Path}");
            byte[] saved = File.ReadAllBytes(first!.Path);
            CheckSavedFileStatus(editor, first.Path);
            editor.ExportResolution = VideoExportResolution.FullHd1080;
            var second = await editor.ExportVersionedAsync(first.Path);
            Check(second is not null && Path.GetFileName(second.Path) == "dive.720p.01.mp4"
                && File.ReadAllBytes(first.Path).SequenceEqual(saved) && File.ReadAllBytes(video).SequenceEqual(original),
                "Versioning overwrote a previous video or the original.");
            var actual = await VideoService.ProbeAsync(second!.Path);
            Check(actual.Width == 1280 && actual.Height == 720 && editor.ExportDetails.Contains("metadata checks passed"),
                "Versioned export lost the selected size or metadata check result.");
        });
        await TestAsync("Comparison hides for empty or switching videos, restores after failed loads, and remains visible during export", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "comparison-preview");
            Directory.CreateDirectory(folder);
            string first = Path.Combine(folder, "first.mp4"), second = Path.Combine(folder, "second.mp4");
            File.Copy(video, first);
            File.Copy(video, second);
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                var comparison = (Grid)window.FindName("ComparisonSurface");
                var editedPane = (Border)window.FindName("EditedPane");
                void CheckComparison(bool visible)
                {
                    window.UpdateLayout();
                    Check(comparison.IsVisible == visible && editedPane.IsVisible == visible,
                        $"Comparison divider/labels should be {(visible ? "visible" : "hidden")} for the current preview.");
                }
                CheckComparison(false);
                foreach (string path in new[] { first, second, Path.Combine(folder, "missing.mp4") })
                {
                    Task loading = editor.LoadAsync(path);
                    CheckComparison(false);
                    await loading;
                    CheckComparison(true);
                }
                Check(editor.FileName == "second.mp4", "A failed load discarded the current video.");
                editor.PausePlayback();
                await WaitForPreview(editor);
                editor.UseDirectXExport = editor.UseHardwareEncoding = false;
                var exporting = editor.ExportVersionedAsync(Path.Combine(folder, "saved.mp4"));
                CheckComparison(true);
                var saved = await exporting;
                Check(saved is not null, $"The preview lifecycle test could not export: {editor.Status}");
                CheckComparison(true);
                await editor.ArchiveExportedAsync(saved!);
                Check(editor.IsEmpty, "Archiving the final video did not empty the editor.");
                CheckComparison(false);
            }
            finally { window.Close(); }
        });
        await TestAsync("Cancel export appears beside review controls and remains enabled during photo and video saves", async () =>
        {
            string photo = CreateFixture("cancel-button-photo.png", 2048, 1024);
            var window = new MainWindow();
            window.Show();
            try
            {
                var editor = window.Editor;
                var cancel = (Button)window.FindName("CancelExportButton");
                var openFolder = (Button)window.FindName("OpenFolderButton");
                var review = (WrapPanel)window.FindName("ReviewControls");
                foreach (string source in new[] { photo, video })
                {
                    await editor.LoadAsync(source);
                    editor.PausePlayback();
                    await WaitForPreview(editor);
                    foreach (bool versioned in new[] { false, true })
                    {
                        string output = Path.Combine(TemporaryDirectory, $"cancel-button-{editor.IsVideo}-{versioned}"
                            + (editor.IsVideo ? ".mp4" : ".png"));
                        // Archiving a video queues a background export, so the foreground cancel path uses Continue editing.
                        if (versioned)
                            ChooseExportName(window, archive: !editor.IsVideo);
                        Task exporting = versioned ? window.ExportWithCompletionAsync(output) : editor.ExportAsync(output);
                        Check(editor.IsExporting && cancel.Visibility == Visibility.Visible && cancel.IsEnabled && !openFolder.IsEnabled
                            && review.Children.Contains(cancel)
                            && review.Children.OfType<Button>().Where(button => button != cancel).All(button => !button.IsEnabled),
                            $"Cancel export state was incorrect (video={editor.IsVideo}, versioned={versioned}, exporting={editor.IsExporting}, "
                            + $"visibility={cancel.Visibility}, enabled={cancel.IsEnabled}, reviews={string.Join(",", review.Children.OfType<Button>().Select(button => $"{button.Content}:{button.IsEnabled}"))}).");
                        if (versioned)
                        {
                            window.ToggleControlsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Check(!cancel.IsVisible && window.HiddenControlsCancelExport.IsVisible,
                                "Hiding the controls removed access to the running export's cancel action.");
                        }
                        (versioned ? window.HiddenControlsCancelExport : cancel).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await exporting;
                        Check(!editor.IsExporting && cancel.Visibility == Visibility.Collapsed && openFolder.IsEnabled
                            && editor.Status.Contains("export canceled") && File.Exists(source) && !File.Exists(output)
                            && !window.OwnedWindows.OfType<ExportNameWindow>().Any(),
                            "The cancel button did not cancel safely or hide after the export finished.");
                        if (versioned)
                        {
                            Check(!window.HiddenControlsCancelExport.IsVisible, "Cancel remained after the export ended.");
                            window.ToggleControlsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                        await WaitForPreview(editor);
                    }
                }
            }
            finally { window.Close(); }
        });
        await TestAsync("Combined video save keeps Save and Cancel visible when its options need scrolling", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                await window.Editor.LoadAsync(video);
                window.Editor.PausePlayback();
                await WaitForPreview(window.Editor);
                ChooseExportName(window, cancel: true, inspect: dialog =>
                {
                    Check(dialog.VideoOptions is not null, "The video save did not include export options.");
                    dialog.MaxHeight = Math.Min(420, SystemParameters.WorkArea.Height);
                    dialog.UpdateLayout();
                    var scroll = FindVisuals<ScrollViewer>(dialog).Single(value => value.Content is StackPanel);
                    scroll.ScrollToEnd();
                    dialog.UpdateLayout();
                    var save = (Button)dialog.FindName("ConfirmName");
                    var content = (FrameworkElement)dialog.Content;
                    double footerTop = ((FrameworkElement)save.Parent).TranslatePoint(new Point(), content).Y;
                    double scrollBottom = scroll.TranslatePoint(new Point(0, scroll.ActualHeight), content).Y;
                    double saveBottom = save.TranslatePoint(new Point(0, save.ActualHeight), content).Y;
                    Check(scroll.ScrollableHeight > 0 && scroll.VerticalOffset > 0
                        && scrollBottom <= footerTop && saveBottom <= content.ActualHeight
                        && save.IsVisible && save.IsEnabled,
                        "Scrolling or a small work area hid the combined dialog's action buttons.");
                    ((TextBox)dialog.FindName("BaseFileName")).Text = @"..\invalid";
                    save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    dialog.UpdateLayout();
                    Check(dialog.IsVisible && save.TranslatePoint(new Point(0, save.ActualHeight), content).Y <= content.ActualHeight,
                        "Filename validation moved Save outside the combined dialog.");
                });
                await window.ExportWithCompletionAsync(Path.Combine(TemporaryDirectory, "scrolled-video-save.mp4"));
            }
            finally { window.Close(); }
        });
        await TestAsync("One filename/action dialog saves and retains edits or archives the source without a second prompt or export", async () =>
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
                string requested = Path.Combine(folder, "Corrected", "01-first.png");
                string first = editor.NextExportPath(requested);
                ChooseExportName(window);
                await window.ExportWithCompletionAsync(requested);
                Check(first is not null && File.Exists(first) && File.Exists(source) && editor.FileName == "01-first.png"
                    && editor.MediaItems.Count == 2 && editor.RedGain == 120 && editor.RotationDegrees == 90
                    && !Directory.Exists(Path.Combine(folder, "Original")),
                    "Continue editing moved the original, advanced, dropped edits or lost the saved copy.");
                byte[] saved = File.ReadAllBytes(first!);
                CheckSavedFileStatus(editor, first!);
                string second = editor.NextExportPath(requested);
                ChooseExportName(window, archive: true);
                await window.ExportWithCompletionAsync(requested);
                Check(second is not null && Path.GetFileName(second) == "01-first.24x32.01.png"
                    && File.ReadAllBytes(first!).SequenceEqual(saved) && File.Exists(second) && !File.Exists(source)
                    && File.ReadAllBytes(Path.Combine(folder, "Original", "01-first.png")).SequenceEqual(original)
                    && editor.FileName == "02-next.png" && editor.MediaItems.Count == 1 && editor.Warmth == 0 && editor.Strength == 0
                    && Directory.GetFiles(Path.Combine(folder, "Corrected")).Length == 2,
                    "Archive/advance failed, changed original bytes, overwrote a version or encoded another copy.");
                await editor.ThumbnailsLoaded;
                CheckSavedFileStatus(editor, second!);
            }
            finally { window.Close(); }
        });
        await TestAsync("Archiving after a completed preview delay cannot resume against cleared media", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "save-preview-archive");
            Directory.CreateDirectory(folder);
            string source = Path.Combine(folder, "source.png");
            File.Copy(CreateFixture("save-preview-fixture.png", 32, 24), source);
            using var editor = new EditorViewModel();
            await editor.LoadAsync(source);
            await WaitForPreview(editor);
            var saved = await editor.ExportVersionedAsync(Path.Combine(folder, "Corrected", "source.png"));
            Check(saved is not null, "The preview race fixture was not saved.");
            Thread.Sleep(100);
            await editor.ArchiveExportedAsync(saved!);
            await Task.Delay(150);
            Check(!editor.HasImage && !editor.IsBusy && File.Exists(saved!.Path)
                && File.Exists(Path.Combine(folder, "Original", "source.png"))
                && editor.ImageChange == RgbImageChange.Empty,
                "Archiving did not cancel the pending preview and retain the saved file.");
            CheckSavedFileStatus(editor, saved!.Path);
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
            var saved = await editor.ExportVersionedAsync(Path.Combine(folder, "Corrected", "source.png"));
            Check(saved is not null, "Failure fixture did not export.");
            File.WriteAllText(Path.Combine(folder, "Original"), "block directory creation");
            await editor.ArchiveExportedAsync(saved!);
            Check(File.Exists(saved!.Path) && File.ReadAllBytes(source).SequenceEqual(original) && editor.CanEdit
                && editor.Status.Contains(saved.Path) && editor.Status.Contains("could not be moved"),
                "An archive failure lost the saved edit, source, current item or useful error.");
            File.Delete(Path.Combine(folder, "Original"));
            File.Delete(saved.Path);
            await editor.ArchiveExportedAsync(saved);
            Check(File.Exists(source), "An absent export was allowed to archive the original.");
            string other = CreateFixture("versioned-other.png", 32, 24);
            await editor.LoadAsync(other);
            File.WriteAllText(saved.Path, "restored fixture");
            await editor.ArchiveExportedAsync(saved);
            Check(File.Exists(source) && File.Exists(other) && !Directory.Exists(Path.Combine(folder, "Original")),
                "A stale export archived the newly selected source.");
        });
        await TestAsync("Video Save edited chooses options, filename and post-save action in one dialog before encoding", async () =>
        {
            string folder = Path.Combine(TemporaryDirectory, "versioned-video-review");
            Directory.CreateDirectory(folder);
            string source = Path.Combine(folder, "dive.mp4");
            File.Copy(video, source);
            byte[] original = File.ReadAllBytes(source);
            var window = new MainWindow();
            window.Show();
            try
            {
                var editor = window.Editor;
                editor.UseDirectXExport = editor.UseHardwareEncoding = false;
                await editor.LoadAsync(source);
                ChooseExportName(window, cancel: true, inspect: dialog =>
                {
                    var options = dialog.VideoOptions!;
                    ((CheckBox)options.FindName("CompressVideo")).IsChecked = false;
                    ((ComboBox)options.FindName("ResolutionChoice")).SelectedValue = VideoExportResolution.Hd720;
                    ((TextBox)dialog.FindName("BaseFileName")).Text = @"..\invalid";
                    ((Button)dialog.FindName("ConfirmName")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(dialog.IsVisible && ((TextBlock)dialog.FindName("NameError")).Text.Length > 0
                        && editor.ExportFormat == VideoExportFormat.H264
                        && editor.ExportResolution == VideoExportResolution.Original
                        && !editor.IsExporting,
                        "An invalid filename applied video choices, saved preferences, or started encoding.");
                });
                ((Button)window.FindName("SaveEditedButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(File.ReadAllBytes(source).SequenceEqual(original)
                    && !Directory.Exists(Path.Combine(folder, "Corrected")),
                    "Canceling the combined video dialog changed preferences or files.");
                for (int version = 0; version < 2; version++)
                {
                    bool chose = false;
                    var format = version == 0 ? VideoExportFormat.Hevc : VideoExportFormat.Lossless;
                    string output = Path.Combine(folder, "Corrected", $"dive.720p.{version:D2}.mp4");
                    ChooseExportName(window, archive: version == 1, inspect: dialog =>
                    {
                        var options = dialog.VideoOptions!;
                        Check(!window.OwnedWindows.OfType<VideoExportOptionsWindow>().Any(),
                            "Video Save edited opened a separate export-options dialog.");
                        ((CheckBox)options.FindName("CompressVideo")).IsChecked = format != VideoExportFormat.Lossless;
                        if (format != VideoExportFormat.Lossless)
                            ((ComboBox)options.FindName("CompressionCodec")).SelectedValue = format;
                        ((ComboBox)options.FindName("ResolutionChoice")).SelectedValue = VideoExportResolution.Hd720;
                        chose = true;
                        Check(!File.Exists(output) && !editor.IsExporting,
                            "The combined choices were not shown before encoding.");
                    });
                    ((Border)window.FindName("PreviewSurface")).Focus();
                    var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), Environment.TickCount, Key.Enter)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    window.RaiseEvent(enter);
                    var timeout = System.Diagnostics.Stopwatch.StartNew();
                    while ((!chose || !File.Exists(output) || editor.IsBusy || version == 1 && File.Exists(source))
                        && timeout.Elapsed < TimeSpan.FromSeconds(60))
                        await Task.Delay(20);
                    Check(chose && File.Exists(output) && !editor.IsBusy && enter.Handled
                        && !window.OwnedWindows.OfType<ExportNameWindow>().Any()
                        && editor.ExportFormat == format
                        && editor.ExportResolution == VideoExportResolution.Hd720,
                        $"Save edited did not finish its combined-dialog workflow: chose={chose}, output={File.Exists(output)}, "
                        + $"busy={editor.IsBusy}, handled={enter.Handled}, format={editor.ExportFormat}, "
                        + $"resolution={editor.ExportResolution}; {editor.Status}");
                    string codec = await RunVideoToolAsync("ffprobe", ["-v", "error", "-select_streams", "v:0",
                        "-show_entries", "stream=codec_name", "-of", "csv=p=0", output]);
                    Check(codec.Trim() == (format == VideoExportFormat.Hevc ? "hevc" : "h264"),
                        "The combined dialog's codec did not reach the encoded output.");
                    if (version == 0)
                        Check(File.Exists(source) && editor.FileName == "dive.mp4" && editor.CanEdit,
                            "Continue editing moved or closed the video.");
                    else
                        Check(!File.Exists(source) && !editor.CanEdit
                            && File.ReadAllBytes(Path.Combine(folder, "Original", "dive.mp4")).SequenceEqual(original)
                            && Directory.GetFiles(Path.Combine(folder, "Corrected"), "*.mp4").Length == 2,
                            $"A later archive did not preserve the save/source: source={File.Exists(source)}, editable={editor.CanEdit}; {editor.Status}");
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
                ChooseExportName(window, archive: true);
                await window.ExportWithCompletionAsync(Path.Combine(blocked, "save.png"));
                Check(editor.Status.StartsWith("Could not export") && File.Exists(photo)
                    && !window.OwnedWindows.OfType<ExportNameWindow>().Any(), "A failed save showed a success prompt or moved its source.");
                await editor.LoadAsync(video);
                editor.UseDirectXExport = editor.UseHardwareEncoding = false;
                var before = Directory.GetFiles(TemporaryDirectory).ToHashSet(StringComparer.OrdinalIgnoreCase);
                ChooseExportName(window);
                Task export = window.ExportWithCompletionAsync(Path.Combine(TemporaryDirectory, "versioned-canceled.mp4"));
                editor.CancelExport();
                await export;
                Check(editor.Status.Contains("canceled") && File.Exists(video)
                    && !window.OwnedWindows.OfType<ExportNameWindow>().Any()
                    && before.SetEquals(Directory.GetFiles(TemporaryDirectory)),
                    "Canceling a save published output, showed completion or moved the source.");
                await WaitForPreview(editor);
            }
            finally { window.Close(); }
        });
    }
}
