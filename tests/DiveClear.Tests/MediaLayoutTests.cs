using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DiveClear.App;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task RunMediaLayoutTests()
    {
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
                var timeline = (Slider)window.FindName("VideoTimeline");
                var metadata = (TextBlock)window.FindName("VideoMetadata");
                var photoMetadata = (StackPanel)window.FindName("PhotoMetadata");
                var transportBounds = transport.TransformToAncestor(window).TransformBounds(new Rect(transport.RenderSize));
                var keyBounds = keys.TransformToAncestor(window).TransformBounds(new Rect(keys.RenderSize));
                Check(Math.Abs(transportBounds.Top - keyBounds.Top) < 1 && keyBounds.Left >= transportBounds.Right + 12
                    && controls.ActualHeight < 100,
                    "Keyframes were not offset beside playback, or the video controls still consume extra rows.");
                Check(metadata.IsVisible && metadata.Text == editor.Metadata && !photoMetadata.IsVisible
                    && metadata.TranslatePoint(new Point(), window).Y < timeline.TranslatePoint(new Point(), window).Y
                    && new[] { "64 x 48", "5 fps", "00:00:02.000", "MP4", "MB" }.All(metadata.Text.Contains)
                    && FindVisuals<TextBlock>(window).Count(text => text.IsVisible && text.Text == editor.Metadata) == 1,
                    "Video dimensions/fps/duration/format/size were missing above the timeline or duplicated in the footer.");
                Check(!FindVisuals<TextBlock>(window).Any(text => text.IsVisible
                    && (text.Text.Contains("DRAG TO SCRUB") || text.Text.Contains("Drag left/right to scrub"))),
                    "Scrub instruction text still uses video preview space.");
                ((Button)window.FindName("SetCorrectionKeyframe")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(editor.CorrectionKeyframes.Count > 0, "The moved keyframe button no longer sets a keyframe.");
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                window.UpdateLayout();
                var preview = (Border)window.FindName("PreviewSurface");
                double left = preview.TranslatePoint(new Point(), window).X, right = left + preview.ActualWidth;
                foreach (var control in transport.Children.OfType<Button>().Cast<FrameworkElement>()
                    .Concat(FindVisuals<Button>(keys)).Append((ComboBox)window.FindName("CorrectionKeyframeChoice")))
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
                var restore = (Button)window.FindName("RestoreMediaRibbonButton");
                var floatingButton = (Button)window.FindName("FloatMediaRibbonButton");
                var firstItem = editor.MediaItems[0];
                double previewHeight = preview.ActualHeight;
                void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Click(toggle);
                window.UpdateLayout();
                Check(!host.IsVisible && !panel.IsVisible && toggle.IsVisible && Equals(toggle.Content, "+")
                    && preview.ActualHeight >= previewHeight + 120,
                    "Hiding the complete ribbon did not free space or retain an accessible + control.");
                Check(restore.IsVisible && Equals(restore.Content, "+ Show files")
                    && restore.TranslatePoint(new Point(), window).X > window.ActualWidth / 2,
                    "A hidden ribbon has no labeled bottom-right restore control.");
                await editor.MoveMediaAsync(1);
                Check(!host.IsVisible && editor.FileName == "b.png", "Hidden-ribbon navigation reopened it or selected the wrong file.");
                Click(restore);
                window.UpdateLayout();
                Check(ribbon.IsVisible && !restore.IsVisible && ribbon.SelectedIndex == 1 && ReferenceEquals(ribbon.Items[0], firstItem),
                    "Restoring the ribbon lost its current selection or cached items.");
                Click(floatingButton);
                var floating = window.FloatingMediaRibbonWindow!;
                floating.UpdateLayout();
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
                Check(!floating.IsVisible && restore.IsVisible && Equals(toggle.Content, "+"), "Floating hide did not update the main restore controls.");
                CheckPhotoHoverHidden(window);
                Click(restore);
                Check(floating.IsVisible && !restore.IsVisible && ReferenceEquals(window.FloatingMediaRibbonWindow, floating),
                    "Restoring the floating ribbon created a replacement or failed to show it.");
                Click((Button)window.FindName("DockMediaRibbonButton"));
                window.UpdateLayout();
                Check(window.FloatingMediaRibbonWindow is null && !floating.IsVisible
                    && ReferenceEquals(host.Child, panel) && ribbon.IsVisible && ribbon.SelectedIndex == 1,
                    "Docking did not return the original ribbon with its selection.");
                Click(floatingButton);
                floating = window.FloatingMediaRibbonWindow!;
                await editor.LoadAsync(photo);
                Check(window.FloatingMediaRibbonWindow is null && !floating.IsVisible && !panel.IsVisible && !restore.IsVisible,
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
}
