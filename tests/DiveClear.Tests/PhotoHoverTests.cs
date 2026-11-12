using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using DiveClear.App;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static ListBoxItem PhotoHoverTile(MainWindow window, string name)
    {
        var ribbon = (ListBox)window.FindName("MediaRibbon");
        var item = window.Editor.MediaItems.Single(item => item.FileName == name);
        ribbon.ScrollIntoView(item);
        window.UpdateLayout();
        return (ListBoxItem)ribbon.ItemContainerGenerator.ContainerFromItem(item);
    }

    private static void HoverPhotoTile(ListBoxItem tile, bool leave = false)
        => tile.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
        { RoutedEvent = leave ? Mouse.MouseLeaveEvent : Mouse.MouseEnterEvent });

    private static async Task WaitForPhotoHover(MainWindow window, string name)
    {
        var card = (Border)window.FindName("PhotoHoverCard");
        var label = (TextBlock)window.FindName("PhotoHoverFileName");
        var timer = Stopwatch.StartNew();
        while ((!card.IsVisible || label.Text != name) && timer.Elapsed < TimeSpan.FromSeconds(10))
            await Task.Delay(20);
        window.UpdateLayout();
        Check(card.IsVisible && label.Text == name, $"The hovered photo '{name}' did not appear.");
    }

    private static void CheckPhotoHoverHidden(MainWindow window)
    {
        window.UpdateLayout();
        Check(!((Border)window.FindName("PhotoHoverCard")).IsVisible
            && ((Image)window.FindName("PhotoHoverImage")).Source is null
            && ((ColumnDefinition)window.FindName("PhotoHoverColumn")).ActualWidth == 0,
            "The hover preview or its reserved space was not dismissed.");
    }

    private static async Task RunPhotoHoverTests()
    {
        string folder = Path.Combine(TemporaryDirectory, "photo hover");
        Directory.CreateDirectory(folder);
        File.Copy(CreateFixture("hover-current.png", 800, 600), Path.Combine(folder, "01-current.png"));
        File.Copy(CreateFixture("hover-wide.png", 1400, 900), Path.Combine(folder, "02-wide.png"));
        File.Copy(CreateFixture("hover-portrait.png", 600, 1000), Path.Combine(folder, "03-portrait.png"));
        File.WriteAllText(Path.Combine(folder, "04-broken.jpg"), "not an image");
        File.WriteAllText(Path.Combine(folder, "05-video.mp4"), "not a video");

        await TestAsync("Photo-strip hover covers the right image in side-by-side view and stays centered in horizontal view without changing edits", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.OpenFolderAsync(folder);
                await editor.ThumbnailsLoaded;
                editor.Warmth = 25;
                editor.RotateRight();
                await WaitForPreview(editor);
                var settings = EditorSettings(editor);
                byte[] original = ReadPixels(editor.OriginalPreview!);
                byte[] corrected = ReadPixels(editor.EditedPreview!);
                long version = editor.PreviewVersion;
                var tile = PhotoHoverTile(window, "02-wide.png");
                var card = (Border)window.FindName("PhotoHoverCard");
                var layout = (Grid)window.FindName("PreviewLayout");
                var image = (Image)window.FindName("PhotoHoverImage");
                var label = (TextBlock)window.FindName("PhotoHoverFileName");
                var expected = PhotoService.Load(Path.Combine(folder, "02-wide.png"), preview: true);
                foreach (var mode in new[] { ComparisonMode.Vertical, ComparisonMode.Horizontal })
                {
                    editor.Comparison = mode;
                    HoverPhotoTile(tile);
                    await WaitForPhotoHover(window, "02-wide.png");
                    foreach (double width in new[] { 1280d, 980d })
                    {
                        window.Width = width;
                        await Task.Delay(40);
                        window.UpdateLayout();
                        Point center = card.TranslatePoint(new Point(card.ActualWidth / 2, card.ActualHeight / 2), layout);
                        Check(Math.Abs(center.X - layout.ActualWidth * (mode == ComparisonMode.Vertical ? 0.75 : 0.5)) < 1
                            && Math.Abs(center.Y - layout.ActualHeight / 2) < 1,
                            $"The hover preview was incorrectly positioned over the {mode} comparison after resizing.");
                        if (mode == ComparisonMode.Vertical)
                        {
                            Point topLeft = card.TranslatePoint(new Point(), layout);
                            Check(topLeft.X >= layout.ActualWidth / 2 && topLeft.X + card.ActualWidth <= layout.ActualWidth,
                                "The side-by-side hover covered the left image or overflowed the right pane.");
                        }
                    }
                    Check(image.Source is BitmapSource bitmap && bitmap.PixelWidth > editor.MediaItems[1].Thumbnail!.PixelWidth
                        && ReadPixels(bitmap).SequenceEqual(expected.Pixels) && bitmap.IsFrozen,
                        "The preview was a tiny thumbnail, corrected image, or unsafe background bitmap.");
                    Point labelPosition = label.TranslatePoint(new Point(), card);
                    Check(card.BorderThickness.Left == 1 && card.BorderBrush is not null && !card.IsHitTestVisible
                        && labelPosition.X < 20 && labelPosition.Y < 20 && label.Foreground.ToString() == "#FFFFFFFF",
                        "The preview lacks its subtle border and readable top-left filename, or steals input.");
                    Check(editor.SelectedMediaIndex == 0 && editor.FileName == "01-current.png" && EditorSettings(editor) == settings
                        && editor.RotationDegrees == 90 && editor.PreviewVersion == version
                        && original.SequenceEqual(ReadPixels(editor.OriginalPreview!))
                        && corrected.SequenceEqual(ReadPixels(editor.EditedPreview!)),
                        "Hovering selected another item, changed settings, or replaced the current image.");
                    HoverPhotoTile(tile, leave: true);
                    CheckPhotoHoverHidden(window);
                }
            }
            finally { window.Close(); }
        });

        await TestAsync("Single-photo hover sits to the right of the current original or edited image and remains inside a resized window", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.OpenFolderAsync(folder);
                await editor.ThumbnailsLoaded;
                editor.Comparison = ComparisonMode.Single;
                var tile = PhotoHoverTile(window, "03-portrait.png");
                var card = (Border)window.FindName("PhotoHoverCard");
                var layout = (Grid)window.FindName("PreviewLayout");
                var comparison = (Grid)window.FindName("ComparisonSurface");
                foreach (bool original in new[] { false, true })
                {
                    editor.ShowOriginal = original;
                    HoverPhotoTile(tile);
                    await WaitForPhotoHover(window, "03-portrait.png");
                    window.Width = original ? 980 : 1280;
                    window.Height = original ? 660 : 880;
                    await Task.Delay(40);
                    window.UpdateLayout();
                    Point topLeft = card.TranslatePoint(new Point(), layout);
                    Point currentRight = comparison.TranslatePoint(new Point(comparison.ActualWidth, 0), layout);
                    Check(topLeft.X >= currentRight.X && topLeft.X + card.ActualWidth <= layout.ActualWidth
                        && topLeft.Y >= 0 && topLeft.Y + card.ActualHeight <= layout.ActualHeight,
                        "The single-image hover covered the current image or extended outside the preview.");
                    Check(editor.Comparison == ComparisonMode.Single && editor.ShowOriginal == original && editor.SelectedMediaIndex == 0,
                        "Hovering changed the selected comparison mode or original/edited choice.");
                    HoverPhotoTile(tile, leave: true);
                    CheckPhotoHoverHidden(window);
                    Check(Math.Abs(comparison.ActualWidth - layout.ActualWidth) < 1,
                        "Leaving the photo did not restore the full-size single-image layout.");
                }
            }
            finally { window.Close(); }
        });

        await TestAsync("Photo hover excludes current and video tiles, ignores unreadable photos, and cancels stale previews on leave, navigation and close", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.OpenFolderAsync(folder);
                await editor.ThumbnailsLoaded;
                string status = editor.Status;
                foreach (string name in new[] { "01-current.png", "05-video.mp4", "04-broken.jpg" })
                {
                    var tile = PhotoHoverTile(window, name);
                    HoverPhotoTile(tile);
                    await Task.Delay(350);
                    CheckPhotoHoverHidden(window);
                    Check(editor.Status == status && editor.FileName == "01-current.png",
                        "Hovering an excluded or unreadable item disturbed the active image.");
                    HoverPhotoTile(tile, leave: true);
                }
                var wide = PhotoHoverTile(window, "02-wide.png");
                var portrait = PhotoHoverTile(window, "03-portrait.png");
                HoverPhotoTile(wide);
                HoverPhotoTile(portrait);
                await WaitForPhotoHover(window, "03-portrait.png");
                HoverPhotoTile(portrait, leave: true);
                HoverPhotoTile(wide);
                HoverPhotoTile(wide, leave: true);
                await Task.Delay(350);
                CheckPhotoHoverHidden(window);
                HoverPhotoTile(wide);
                await WaitForPhotoHover(window, "02-wide.png");
                ((Button)window.FindName("ToggleMediaRibbonButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                CheckPhotoHoverHidden(window);
                ((Button)window.FindName("ToggleMediaRibbonButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                wide = PhotoHoverTile(window, "02-wide.png");
                HoverPhotoTile(wide);
                editor.ShowPhotos = false;
                await Task.Delay(350);
                CheckPhotoHoverHidden(window);
                editor.ShowPhotos = true;
                wide = PhotoHoverTile(window, "02-wide.png");
                HoverPhotoTile(wide);
                await editor.SelectMediaAsync(2);
                await Task.Delay(350);
                CheckPhotoHoverHidden(window);
                Check(editor.FileName == "03-portrait.png", "The stale hover replaced a newly selected photo.");
                wide = PhotoHoverTile(window, "02-wide.png");
                HoverPhotoTile(wide);
                window.Close();
                await Task.Delay(350);
                CheckPhotoHoverHidden(window);
            }
            finally { if (window.IsVisible) window.Close(); }
        });
    }
}
