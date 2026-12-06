using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DiveClear.App;

namespace DiveClear.Tests;

internal static partial class Program
{
    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);
    private static Point InspectorPoint(Window window, Image image, int x, int y)
    {
        var bitmap = (BitmapSource)image.Source;
        double scale = Math.Min(image.ActualWidth / bitmap.Width, image.ActualHeight / bitmap.Height);
        double width = bitmap.Width * scale, height = bitmap.Height * scale;
        return image.TranslatePoint(new Point((image.ActualWidth - width) / 2 + (x + 0.5) * width / bitmap.PixelWidth,
            (image.ActualHeight - height) / 2 + (y + 0.5) * height / bitmap.PixelHeight), window);
    }

    private static void CheckInspectorPixel(PixelReading reading, BitmapSource bitmap, int x, int y)
    {
        byte[] pixels = ReadPixels(bitmap);
        int offset = (y * bitmap.PixelWidth + x) * 4;
        Check(reading.Red == pixels[offset + 2] && reading.Green == pixels[offset + 1]
            && reading.Blue == pixels[offset] && reading.X == x && reading.Y == y && reading.Samples == 1,
            "The inspector did not sample the corresponding displayed preview pixel.");
    }

    private static async Task RunPixelInspectorTests()
    {
        string photo = Path.Combine(TemporaryDirectory, "pixel-inspector.png");
        byte[] pixels = new byte[4 * 3 * 4];
        for (int y = 0; y < 3; y++)
            for (int x = 0; x < 4; x++)
            {
                int offset = (y * 4 + x) * 4;
                pixels[offset] = (byte)(10 + x * 10 + y * 5);
                pixels[offset + 1] = (byte)(30 + y * y * 15);
                pixels[offset + 2] = (byte)(20 + x * x * 10);
                pixels[offset + 3] = 255;
            }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(4, 3, 96, 96, PixelFormats.Bgra32, null, pixels, 16)));
        using (var stream = File.Create(photo))
            encoder.Save(stream);

        await TestAsync("General can disable and restore hover inspection in the editor and fullscreen", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "inspector-preference", "config.json"));
            var window = new MainWindow { ConnectionStore = store };
            window.Show();
            try
            {
                await window.Editor.LoadAsync(photo);
                await WaitForPreview(window.Editor);
                window.UpdateLayout();
                var image = window.EditedPreviewImage;
                var point = InspectorPoint(window, image, 1, 1);
                var dialog = new LlmConnectionWindow(store, new LlmConnectionService()) { Owner = window };
                dialog.Show();
                dialog.GeneralTab.IsSelected = true;
                Check(dialog.ShowPixelInspectorChoice.IsChecked == true, "The pixel inspector was not on by default.");
                dialog.ShowPixelInspectorChoice.IsChecked = false;
                image.Cursor = Cursors.Hand;
                Check(window.PixelInspector.Inspect(image, point, false), "An unsaved preference disabled the inspector.");
                void Save() => dialog.SaveGeneralSettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Save();
                Check(!window.PixelInspector.IsOpen && window.PixelInspector.Inspection is null && image.Cursor == Cursors.Hand
                    && !window.PixelInspector.Inspect(image, point, true), "Saving Off did not dismiss the popup, restore the cursor, or block Shift sampling.");
                var restarted = new MainWindow { ConnectionStore = new LlmConnectionStore(store.FilePath) };
                try { Check(!restarted.Editor.ShowPixelInspector, "A new editor did not retain the saved Off preference."); }
                finally { restarted.Close(); }

                var fullscreen = new FullscreenWindow(window.Editor) { Owner = window };
                fullscreen.Show();
                fullscreen.UpdateLayout();
                var surface = fullscreen.FullscreenImage;
                var fullPoint = InspectorPoint(fullscreen, surface, 1, 1);
                Check(!fullscreen.PixelInspector.Inspect(surface, fullPoint, false), "New fullscreen windows ignored the saved preference.");
                dialog.ShowPixelInspectorChoice.IsChecked = true;
                Save();
                Check(fullscreen.PixelInspector.Inspect(surface, fullPoint, true) && window.PixelInspector.Inspect(image, point, false),
                    "Saving On did not restore hover inspection in both open windows.");
                dialog.ShowPixelInspectorChoice.IsChecked = false;
                Save();
                Check(!fullscreen.PixelInspector.IsOpen && !window.PixelInspector.IsOpen, "An open inspector survived disabling the preference.");
            }
            finally { window.Close(); }
        });

        await TestAsync("Inspector scope cursor has a transparent center and restores each preview's original cursor", async () =>
        {
            byte[] data = PixelInspector.CreateSightCursorData();
            using (var reader = new BinaryReader(new MemoryStream(data)))
            {
                reader.BaseStream.Position = 10;
                int hotX = reader.ReadUInt16(), hotY = reader.ReadUInt16();
                int imageBytes = reader.ReadInt32(), imageOffset = reader.ReadInt32();
                reader.BaseStream.Position = imageOffset + 4;
                int width = reader.ReadInt32(), height = reader.ReadInt32() / 2;
                int pixelsOffset = imageOffset + 40, maskOffset = pixelsOffset + width * height * 4;
                Check(hotX == width / 2 && hotY == height / 2 && data.Length == imageOffset + imageBytes,
                    "The cursor hotspot is not centered on the sampled pixel.");
                for (int y = hotY - 3; y <= hotY + 3; y++)
                    for (int x = hotX - 3; x <= hotX + 3; x++)
                        Check(data[pixelsOffset + ((height - 1 - y) * width + x) * 4 + 3] == 0
                            && (data[maskOffset + (height - 1 - y) * 4 + x / 8] & (1 << (7 - x % 8))) != 0,
                            "The scope cursor covers the pixel at the crosshair intersection.");
                foreach (var (x, y) in new[] { (hotX, 2), (hotX, height - 2), (2, hotY), (width - 2, hotY) })
                    Check(data[pixelsOffset + ((height - 1 - y) * width + x) * 4 + 3] == 255,
                        "A crosshair arm is missing.");
                Check(data[pixelsOffset + ((height - 1 - 8) * width + hotX) * 4] == 0
                    && data[pixelsOffset + ((height - 1 - 8) * width + hotX - 1) * 4] == 255,
                    "The cursor lacks contrasting dark strokes and light outlines.");
            }
            var window = new MainWindow();
            window.Show();
            try
            {
                await window.Editor.LoadAsync(photo);
                await WaitForPreview(window.Editor);
                window.UpdateLayout();
                var original = (Image)window.FindName("OriginalPreviewImage");
                var edited = (Image)window.FindName("EditedPreviewImage");
                original.Cursor = Cursors.Hand;
                edited.Cursor = Cursors.Pen;
                window.PixelInspector.Inspect(original, InspectorPoint(window, original, 1, 1), false);
                var sight = original.Cursor;
                Check(sight is not null && sight != Cursors.Hand && sight != Cursors.Cross && Mouse.OverrideCursor is null,
                    "Inspecting did not install the custom sight cursor locally.");
                window.PixelInspector.Inspect(edited, InspectorPoint(window, edited, 1, 1), false);
                Check(original.Cursor == Cursors.Hand && edited.Cursor == sight,
                    "Switching panes did not restore the previous pane's cursor.");
                window.PixelInspector.Inspect(edited, edited.TranslatePoint(new Point(-1, -1), window), false);
                Check(edited.Cursor == Cursors.Pen, "Leaving the image did not restore its cursor.");
                window.PixelInspector.Inspect(original, InspectorPoint(window, original, 1, 1), false);
                original.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseLeaveEvent });
                Check(original.Cursor == Cursors.Hand, "Mouse leave retained the scope cursor.");
                window.PixelInspector.Inspect(edited, InspectorPoint(window, edited, 1, 1), true);
                window.Close();
                Check(edited.Cursor == Cursors.Pen && !window.PixelInspector.IsOpen,
                    "Closing the inspector did not restore the cursor before disposing it.");
            }
            finally { if (window.IsVisible) window.Close(); }
        });

        await TestAsync("Pixel inspector pairs original/edited pixels across side-by-side, rotated, and single views", async () =>
        {
            var window = new MainWindow();
            window.Show();
            try
            {
                var editor = window.Editor;
                await editor.LoadAsync(photo);
                editor.RedLuminosity = 15;
                await WaitForPreview(editor);
                var original = (Image)window.FindName("OriginalPreviewImage");
                var edited = (Image)window.FindName("EditedPreviewImage");
                editor.Comparison = ComparisonMode.Vertical;
                for (int angle = 0; angle < 4; angle++)
                {
                    window.UpdateLayout();
                    foreach (bool originalFirst in new[] { true, false })
                    {
                        var image = originalFirst ? original : edited;
                        Check(window.PixelInspector.Inspect(image, InspectorPoint(window, image, 2, 1), false),
                            $"The inspector did not open over side-by-side/{angle * 90}/original={originalFirst}: "
                            + $"visible={image.IsVisible}, size={image.ActualWidth}x{image.ActualHeight}, source={image.Source}, busy={editor.IsBusy}.");
                        var pair = window.PixelInspector.Inspection!;
                        Check(pair.Current.Label == (originalFirst ? "ORIGINAL (hovered)" : "EDITED (hovered)")
                            && pair.Other.Label == (originalFirst ? "EDITED (matching)" : "ORIGINAL (matching)"),
                            "The hovered image was not listed first.");
                        CheckInspectorPixel(pair.Current, originalFirst ? editor.OriginalPreview! : editor.EditedPreview!, 2, 1);
                        CheckInspectorPixel(pair.Other, originalFirst ? editor.EditedPreview! : editor.OriginalPreview!, 2, 1);
                    }
                    editor.RotateRight();
                }
                editor.Comparison = ComparisonMode.Single;
                foreach (bool showOriginal in new[] { false, true })
                {
                    editor.ShowOriginal = showOriginal;
                    window.UpdateLayout();
                    window.PixelInspector.Inspect(edited, InspectorPoint(window, edited, 1, 2), false);
                    Check(window.PixelInspector.Inspection!.Current.Label.StartsWith(showOriginal ? "ORIGINAL" : "EDITED"),
                        "The inspector mislabeled the single-view source.");
                }
                await Task.Delay(30);
                var content = window.PixelInspector.Content;
                content.UpdateLayout();
                var bars = FindVisuals<ProgressBar>(content).ToArray();
                var current = window.PixelInspector.Inspection!.Current;
                var other = window.PixelInspector.Inspection.Other;
                Check(bars.Select(bar => bar.Value).SequenceEqual(new double[]
                {
                    current.Red, current.Green, current.Blue, current.Luminosity,
                    other.Red, other.Green, other.Blue, other.Luminosity
                }), "Rendered inspector bars do not show the sampled RGB and luminosity values.");
                foreach (var bar in bars)
                {
                    var track = (FrameworkElement)bar.Template.FindName("PART_Track", bar);
                    var indicator = (FrameworkElement)bar.Template.FindName("PART_Indicator", bar);
                    Check(track.ActualWidth > 0 && Math.Abs(indicator.ActualWidth - track.ActualWidth * bar.Value / 255) < 1,
                        "An inspector intensity bar does not scale with its 0-255 value.");
                }
                var swatches = FindVisuals<Border>(content).Where(border =>
                    System.Windows.Automation.AutomationProperties.GetName(border) == "Pixel color sample").ToArray();
                Check(swatches.Length == 2 && swatches[0].Background is SolidColorBrush first
                    && first.Color == Color.FromRgb(current.Red, current.Green, current.Blue)
                    && swatches[1].Background is SolidColorBrush second
                    && second.Color == Color.FromRgb(other.Red, other.Green, other.Blue),
                    "The rendered color swatches do not match their sampled values.");
                Check(editor.RotationDegrees == 0 && editor.RedLuminosity == 15
                    && ReadPixels(editor.OriginalPreview!).SequenceEqual(pixels), "Inspecting changed the image or correction.");
            }
            finally { window.Close(); }
        });

        await TestAsync("Pixel inspector averages neighborhoods, clips edge samples, and hides off-image or on leave", async () =>
        {
            var window = new MainWindow();
            window.Show();
            try
            {
                await window.Editor.LoadAsync(photo);
                await WaitForPreview(window.Editor);
                window.UpdateLayout();
                var image = (Image)window.FindName("OriginalPreviewImage");
                foreach (var (x, y, red, green, blue, count) in new[]
                {
                    (1, 1, 37, 55, 25, 9), (0, 0, 25, 38, 18, 4), (3, 2, 85, 68, 43, 4)
                })
                {
                    window.PixelInspector.Inspect(image, InspectorPoint(window, image, x, y), true);
                    var reading = window.PixelInspector.Inspection!.Current;
                    Check(reading.Red == red && reading.Green == green && reading.Blue == blue && reading.Samples == count,
                        "The 3x3 average or clipped edge neighborhood is incorrect.");
                    Check(window.PixelInspector.Inspection.Average, "Neighborhood sampling was not identified in the popup.");
                }
                foreach (var (red, green, blue, expected) in new[]
                {
                    (255, 0, 0, 54), (0, 255, 0, 182), (0, 0, 255, 18), (255, 255, 255, 255), (0, 0, 0, 0)
                })
                    Check(new PixelReading("", (byte)red, (byte)green, (byte)blue, 0, 0, 1).Luminosity == expected,
                        "Luminosity does not use Rec.709 luma.");
                Check(!window.PixelInspector.Inspect(image, image.TranslatePoint(new Point(-1, -1), window), false)
                    && !window.PixelInspector.IsOpen && window.PixelInspector.Inspection is null,
                    "Moving outside the image retained a stale pixel popup.");
                window.PixelInspector.Inspect(image, InspectorPoint(window, image, 1, 1), false);
                image.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseLeaveEvent });
                Check(!window.PixelInspector.IsOpen && window.PixelInspector.Inspection is null,
                    "The inspector did not close when the mouse left the preview.");
                window.PixelInspector.Inspect(image, InspectorPoint(window, image, 1, 1), false);
                window.Close();
                Check(!window.PixelInspector.IsOpen && window.PixelInspector.Inspection is null,
                    "Closing the owner retained a popup or sampled data.");
            }
            finally { if (window.IsVisible) window.Close(); }
        });

        await TestAsync("Pixel inspector follows mutable video frames and fullscreen source toggles without altering playback", async () =>
        {
            string video = Path.Combine(TemporaryDirectory, "pixel-inspector-video.mkv");
            await RunVideoToolAsync("ffmpeg",
                ["-v", "error", "-f", "lavfi", "-i", "color=c=red:s=64x48:r=10:d=3,hue=h=n*30",
                    "-c:v", "libx264rgb", "-crf", "0", video]);
            var window = new MainWindow();
            window.Show();
            try
            {
                var editor = window.Editor;
                await editor.LoadAsync(video);
                await WaitForPlaybackFrame(editor, 0.2);
                window.UpdateLayout();
                var image = (Image)window.FindName("OriginalPreviewImage");
                var bitmap = editor.OriginalPreview;
                window.PixelInspector.Inspect(image, InspectorPoint(window, image, 10, 10), false);
                var first = window.PixelInspector.Inspection!.Current;
                await WaitForPlaybackFrame(editor, 0.6);
                window.PixelInspector.Inspect(image, InspectorPoint(window, image, 10, 10), false);
                var next = window.PixelInspector.Inspection!.Current;
                Check(ReferenceEquals(bitmap, editor.OriginalPreview) && first != next && editor.IsPlaying,
                    "The inspector did not refresh reused video bitmaps or interfered with playback.");
                CheckInspectorPixel(next, editor.OriginalPreview!, 10, 10);
                CheckInspectorPixel(window.PixelInspector.Inspection.Other, editor.EditedPreview!, 10, 10);
                var fullscreen = new FullscreenWindow(editor) { Owner = window };
                fullscreen.Show();
                try
                {
                    fullscreen.UpdateLayout();
                    var surface = (Image)fullscreen.FindName("FullscreenImage");
                    fullscreen.PixelInspector.Inspect(surface, InspectorPoint(fullscreen, surface, 10, 10), false);
                    Check(fullscreen.PixelInspector.Inspection!.Current.Label.StartsWith("EDITED"),
                        "Fullscreen did not inspect its displayed edited source.");
                    ((Button)fullscreen.FindName("FullscreenOriginalButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    fullscreen.UpdateLayout();
                    fullscreen.PixelInspector.Inspect(surface, InspectorPoint(fullscreen, surface, 10, 10), false);
                    Check(fullscreen.PixelInspector.Inspection!.Current.Label.StartsWith("ORIGINAL") && editor.IsPlaying,
                        "Fullscreen source toggling lost the hovered-first ordering or stopped playback.");
                    CheckInspectorPixel(fullscreen.PixelInspector.Inspection.Current, editor.OriginalPreview!, 10, 10);
                }
                finally { fullscreen.Close(); }
                Check(!fullscreen.PixelInspector.IsOpen && fullscreen.PixelInspector.Inspection is null,
                    "Closing fullscreen retained its pixel inspector.");
            }
            finally { window.Close(); }
        });
        await TestAsync("Paused video inspector reopens after leaving and its native popup cannot intercept the pointer", async () =>
        {
            var window = new MainWindow { WindowState = WindowState.Maximized };
            window.Show();
            window.Activate();
            try
            {
                var editor = window.Editor;
                await editor.LoadAsync(Path.Combine(TemporaryDirectory, "pixel-inspector-video.mkv"));
                await WaitForPlaybackFrame(editor, 0.2);
                editor.PausePlayback();
                await WaitForPreview(editor);
                window.UpdateLayout();
                foreach (string name in new[] { "OriginalPreviewImage", "EditedPreviewImage" })
                {
                    var image = (Image)window.FindName(name);
                    foreach (var (x, y) in new[] { (32, 24), (63, 47), (0, 0), (32, 24) })
                    {
                        image.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseLeaveEvent });
                        Check(!window.PixelInspector.IsOpen, "Leaving the video kept its RGB popup open.");
                        Check(window.PixelInspector.Inspect(image, InspectorPoint(window, image, x, y), false),
                            "Returning to the paused preview did not reopen its inspector.");
                        await Task.Delay(60);
                        var content = window.PixelInspector.Content;
                        var source = (System.Windows.Interop.HwndSource)PresentationSource.FromVisual(content);
                        Point point = content.PointToScreen(new Point(20, 20));
                        nint coordinates = (nint)(((int)point.X & 0xFFFF) | ((int)point.Y & 0xFFFF) << 16);
                        nint hit = SendMessage(source.Handle, 0x0084, 0, coordinates);
                        Check(hit == -1 && window.PixelInspector.IsOpen && window.PixelInspector.Inspection is not null && !editor.IsPlaying,
                            $"The paused RGB popup can steal hover and cause leave/reopen flicker: native hit={hit}, open={window.PixelInspector.IsOpen}.");
                    }
                }
            }
            finally
            {
                window.Close();
            }
        });
    }
}
