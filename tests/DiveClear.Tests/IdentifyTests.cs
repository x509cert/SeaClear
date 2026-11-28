using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DiveClear.App;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task RunIdentifyTests()
    {
        Test("Fish ID prompt fills the editable template with the typed location and embeds the still", () =>
        {
            var image = BitmapSource.Create(64, 48, 96, 96, PixelFormats.Bgra32, null, new byte[64 * 48 * 4], 64 * 4);
            image.Freeze();
            var photo = new IdentifyStill(@"C:\dives\reef shark.jpg", null, "2024-05-02 10:15:00", image);
            var prompt = IdentifyPromptBuilder.Build(photo, "  Blue   Corner,\n Palau ");
            CheckContains(prompt.Markdown, "photo prompt", "# Fish identification request: `reef shark.jpg`",
                "- Location: Blue Corner, Palau", "- Captured: 2024-05-02 10:15:00", "underwater photo, 64 x 48 pixels");
            Check(prompt.Location == "Blue Corner, Palau" && !prompt.Markdown.Contains("{{", StringComparison.Ordinal)
                && !prompt.Markdown.Contains("still from an underwater video", StringComparison.Ordinal),
                "The photo prompt kept placeholders or the video section.");
            Check(prompt.ClipboardHtml.Contains("src=\"data:image/jpeg;base64,", StringComparison.Ordinal)
                && prompt.ClipboardHtml.Contains("Photo: reef shark.jpg", StringComparison.Ordinal), "The HTML did not embed the still.");

            var video = IdentifyPromptBuilder.Build(photo with { Path = @"C:\dives\wall.mp4", VideoSeconds = 12.5, CaptureDate = "Unknown" }, " ");
            CheckContains(video.Markdown, "video prompt", "- Location: Not given", "- Captured: Unknown",
                "a still from an underwater video at 00:00:12.500, 64 x 48 pixels");
            Check(!video.Markdown.Contains("underwater photo,", StringComparison.Ordinal), "The video prompt kept the photo section.");

            bool missing = false;
            try
            {
                IdentifyPromptBuilder.Build(photo, "Palau", Path.Combine(TemporaryDirectory, "no such FishIdPrompt.md"));
            }
            catch (FileNotFoundException)
            {
                missing = true;
            }
            Check(missing, "A missing template did not fail.");
        });

        string folder = Path.Combine(TemporaryDirectory, "identify and metadata");
        string jpeg = WriteMetadataJpeg(Path.Combine(folder, "a reef.jpg"));
        string clip = Path.Combine(folder, "b reef.mp4");
        await RunVideoToolAsync("ffmpeg",
            ["-v", "error", "-y", "-f", "lavfi", "-i", "color=c=0x40a0c0:s=64x48:r=10:d=1", "-c:v", "libx264", "-pix_fmt", "yuv420p",
                "-metadata", "title=Reef wall", clip]);

        await TestAsync("Metadata lists file, EXIF, GPS, and ffprobe container and stream fields", async () =>
        {
            var photo = await MediaMetadataService.ReadAsync(jpeg);
            string Value(IReadOnlyList<MetadataEntry> entries, string group, string name) =>
                entries.FirstOrDefault(entry => entry.Group == group && entry.Name == name)?.Value
                ?? throw new InvalidOperationException($"No {group} / {name} in: "
                    + string.Join("; ", entries.Select(entry => $"{entry.Group} / {entry.Name} = {entry.Value}")));
            Check(Value(photo, "File", "Name") == "a reef.jpg" && Value(photo, "Image", "Format").Contains("JPEG", StringComparison.OrdinalIgnoreCase)
                && Value(photo, "EXIF image (IFD0)", "Make") == "SeaCam" && Value(photo, "EXIF image (IFD0)", "Model") == "Reef 2"
                && Value(photo, "EXIF", "ExposureTime") == "1/125 (0.008)" && Value(photo, "EXIF", "DateTimeOriginal") == "2024:05:02 10:15:00"
                && Value(photo, "GPS", "GPSLatitudeRef") == "S" && Value(photo, "GPS", "Position (decimal degrees)") == "-33.858333, 151.215000",
                "The photo fields were wrong.");
            string tiffPath = WriteWorkflowPhoto(Path.Combine(TemporaryDirectory, "identify metadata.tif"), 90, 160, 50,
                taken: new DateTime(2023, 1, 9, 8, 30, 0));
            Check(Value(MediaMetadataService.ReadPhoto(tiffPath), "EXIF", "DateTimeOriginal") == "2023:01:09 08:30:00",
                "The TIFF EXIF time was not grouped under EXIF.");

            var video = await MediaMetadataService.ReadAsync(clip);
            Check(Value(video, "Container", "tags / title") == "Reef wall" && Value(video, "Container", "format_name").Contains("mp4", StringComparison.Ordinal)
                && Value(video, "Stream 0 (video)", "codec_name") == "h264" && Value(video, "Stream 0 (video)", "width") == "64"
                && Value(video, "File", "Name") == "b reef.mp4", "The video fields were wrong.");
            Check(MediaMetadataService.Format(new byte[] { 0, 1, 2, 255 }) == "00 01 02 FF (4 bytes)"
                && MediaMetadataService.Format(new ushort[] { 1, 2 }) == "1, 2", "Arrays and binary values were not formatted.");
            await WaitForReleaseAsync(clip);
        });

        await TestAsync("AI Prompt Identify and Show metadata open their windows; the AI prompt moved into Adjustments", async () =>
        {
            var copies = new List<IDataObject>();
            var sink = LlmPromptClipboard.Sink;
            LlmPromptClipboard.Sink = copies.Add;
            IdentifyWindow.LastLocation = "";
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.OpenFolderAsync(folder);
                await editor.ThumbnailsLoaded;
                window.UpdateLayout();
                var identifyButton = (Button)window.FindName("IdentifyButton");
                Check(identifyButton.IsDescendantOf((Border)window.FindName("FilesGroup")) && identifyButton.IsEnabled
                    && Equals(identifyButton.Content, "AI Prompt Identify"), "AI Prompt Identify was not an enabled Files button.");
                Check(((Button)window.FindName("LlmPromptButton")).IsDescendantOf((Border)window.FindName("AdjustmentsGroup")),
                    "The AI prompt button was not in the Adjustments box.");

                identifyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var identify = window.IdentifyWindow ?? throw new InvalidOperationException("Identify did not open: " + editor.Status);
                Check(identify.IsVisible && identify.Owner == window && identify.Still?.FileName == "a reef.jpg"
                    && identify.StillDescription.Text.Contains("Taken: 2024-05-02 10:15:00", StringComparison.Ordinal)
                    && !identify.CopyAllButton.IsEnabled && copies.Count == 0 && identify.StillPreview.Source is not null,
                    "The Identify window did not show the still before building: " + identify.StillDescription.Text);
                identify.LocationText.Text = "Red Sea, Egypt";
                identify.BuildButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(copies.Count == 1 && ((string)copies[0].GetData(DataFormats.UnicodeText)).Contains("- Location: Red Sea, Egypt", StringComparison.Ordinal)
                    && copies[0].GetDataPresent(DataFormats.Html) && copies[0].GetDataPresent(DataFormats.Bitmap)
                    && identify.CopyAllButton.IsEnabled && identify.PromptText.Text.Contains("Red Sea, Egypt", StringComparison.Ordinal)
                    && editor.Status == "Fish ID prompt for a reef.jpg copied to the clipboard (text, HTML, and image).",
                    "Build prompt did not copy the prompt: " + editor.Status);
                identify.Close();
                Check(window.IdentifyWindow is null, "The closed Identify window was still tracked.");
                window.ShowIdentify();
                Check(window.IdentifyWindow?.LocationText.Text == "Red Sea, Egypt", "The location was not remembered.");
                window.ShowIdentify();
                Check(window.OwnedWindows.OfType<IdentifyWindow>().Count() == 1, "Identify opened a second window.");
                window.IdentifyWindow!.Close();

                ((Button)window.FindName("MetadataButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var metadata = window.MetadataWindow ?? throw new InvalidOperationException("Show metadata did not open.");
                await metadata.LoadTask;
                Check(metadata.IsVisible && metadata.MediaPath == jpeg && metadata.AllEntries.Any(entry => entry.Value == "SeaCam")
                    && metadata.CopyAllButton.IsEnabled, "The metadata window did not list the photo: " + metadata.MetadataStatus.Text);
                metadata.FilterText.Text = "seacam";
                Check(metadata.ShownCount == 1 && metadata.MetadataStatus.Text.StartsWith("1 of ", StringComparison.Ordinal),
                    "The filter did not narrow the list: " + metadata.MetadataStatus.Text);
                metadata.FilterText.Text = "";

                metadata.CollapseAllButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                metadata.UpdateLayout();
                var sections = metadata.SectionExpanders().ToList();
                Check(sections.Count > 1 && sections.All(section => !section.IsExpanded) && metadata.IsSectionCollapsed("File"),
                    $"Collapse all did not collapse every section ({sections.Count} shown).");
                var fileSection = sections.Single(section => ((CollectionViewGroup)section.DataContext).Name as string == "File");
                fileSection.IsExpanded = true;
                Check(!metadata.IsSectionCollapsed("File") && metadata.IsSectionCollapsed("EXIF"),
                    "Expanding one section did not leave the others collapsed.");
                metadata.FilterText.Text = "seacam";
                metadata.UpdateLayout();
                Check(metadata.SectionExpanders().All(section => section.IsExpanded),
                    "Filtering did not expand the matching sections.");
                metadata.FilterText.Text = "";
                metadata.UpdateLayout();
                Check(metadata.IsSectionCollapsed("EXIF") && metadata.SectionExpanders().Any(section => !section.IsExpanded),
                    "Clearing the filter did not restore the collapsed sections.");
                await editor.SelectMediaAsync(1);
                await WaitUntil(() => metadata.MediaPath == clip && metadata.LoadTask.IsCompleted
                    && metadata.AllEntries.Any(entry => entry.Value == "Reef wall"), "The metadata window did not follow the selection.");
                metadata.CopyAllButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(((string)copies[^1].GetData(DataFormats.UnicodeText)).Contains("Container\ttags / title\tReef wall", StringComparison.Ordinal),
                    "Copy all did not copy the fields as tab-separated text.");
                window.ShowMetadata();
                Check(window.OwnedWindows.OfType<MetadataWindow>().Count() == 1, "Show metadata opened a second window.");
                metadata.Close();
                Check(window.MetadataWindow is null, "The closed metadata window was still tracked.");
            }
            finally
            {
                LlmPromptClipboard.Sink = sink;
                window.Close();
                await WaitForReleaseAsync(clip);
            }
        });
    }

    private static string WriteMetadataJpeg(string path)
    {
        static ulong Rational(uint numerator, uint denominator) => numerator | (ulong)denominator << 32;
        var metadata = new BitmapMetadata("jpg");
        metadata.SetQuery("/app1/ifd/{ushort=271}", "SeaCam");
        metadata.SetQuery("/app1/ifd/{ushort=272}", "Reef 2");
        metadata.SetQuery("/app1/ifd/exif/{ushort=33434}", Rational(1, 125));
        metadata.SetQuery("/app1/ifd/exif/{ushort=36867}", new DateTime(2024, 5, 2, 10, 15, 0).ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture));
        metadata.SetQuery("/app1/ifd/gps/{ushort=1}", "S");
        metadata.SetQuery("/app1/ifd/gps/{ushort=2}", new[] { Rational(33, 1), Rational(51, 1), Rational(30, 1) });
        metadata.SetQuery("/app1/ifd/gps/{ushort=3}", "E");
        metadata.SetQuery("/app1/ifd/gps/{ushort=4}", new[] { Rational(151, 1), Rational(12, 1), Rational(5400, 100) });
        var pixels = new byte[64 * 48 * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 170;
            pixels[i + 1] = 120;
            pixels[i + 2] = 40;
            pixels[i + 3] = 255;
        }
        var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(64, 48, 96, 96, PixelFormats.Bgra32, null, pixels, 64 * 4), null, metadata, null));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = File.Create(path);
        encoder.Save(stream);
        return path;
    }
}
