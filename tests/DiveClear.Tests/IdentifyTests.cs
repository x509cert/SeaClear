using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DiveClear.App;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task RunIdentifyTests()
    {
        Test("Marine Life prompt fills the editable template, requests positions, and embeds the still", () =>
        {
            var image = BitmapSource.Create(64, 48, 96, 96, PixelFormats.Bgra32, null, new byte[64 * 48 * 4], 64 * 4);
            image.Freeze();
            var photo = new IdentifyStill(@"C:\dives\reef shark.jpg", null, "2024-05-02 10:15:00", image);
            var prompt = IdentifyPromptBuilder.Build(photo, "  Blue   Corner,\n Palau ");
            CheckContains(prompt.Markdown, "photo prompt", "# Marine Life identification request: `reef shark.jpg`",
                "- Location: Blue Corner, Palau", "- Captured: 2024-05-02 10:15:00", "underwater photo, 64 x 48 pixels",
                "[left, top, right, bottom]", "percentages from 0 to 100", "top-left corner", "\"Position\"", "\"Bounding box (%)\"");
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
                IdentifyPromptBuilder.Build(photo, "Palau", Path.Combine(TemporaryDirectory, "no such MarineLifePrompt.md"));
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

        await RunMarineLifeTests(jpeg);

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

        await TestAsync("AI tools share their header group and Marine Life and metadata open their windows", async () =>
        {
            var copies = new List<IDataObject>();
            var sink = LlmPromptClipboard.Sink;
            LlmPromptClipboard.Sink = copies.Add;
            IdentifyWindow.LastLocation = "";
            var window = new MainWindow
            {
                ConnectionStore = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "identify clipboard", "config.json"))
            };
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.OpenFolderAsync(folder);
                await editor.ThumbnailsLoaded;
                window.UpdateLayout();
                var identifyButton = (Button)window.FindName("IdentifyButton");
                var aiGroup = (Border)window.FindName("AiGroup");
                Check(identifyButton.IsDescendantOf(aiGroup) && identifyButton.IsEnabled
                    && Equals(identifyButton.Content, "Identify Marine Life"), "Identify Marine Life was not an enabled AI button.");
                Check(window.RestoreGroup.IsDescendantOf(aiGroup) && !identifyButton.IsDescendantOf(window.RestoreGroup)
                    && FindVisuals<Button>(window.RestoreGroup).SequenceEqual([window.LlmPromptButton, window.AiPhotoButton])
                    && !window.AiPhotoButton.IsDescendantOf(window.AutoRgbTools),
                    "The AI header did not group the restoration tools separately from identification.");

                identifyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var identify = window.IdentifyWindow ?? throw new InvalidOperationException("Identify did not open: " + editor.Status);
                Check(identify.IsVisible && identify.Owner == window && identify.Still?.FileName == "a reef.jpg"
                    && identify.StillDescription.Text.Contains("Taken: 2024-05-02 10:15:00", StringComparison.Ordinal)
                    && !identify.CopyAllButton.IsEnabled && copies.Count == 0 && identify.StillPreview.Source is not null,
                    "The Identify window did not show the still before building: " + identify.StillDescription.Text);
                identify.UpdateLayout();
                Check(identify.LocationText.IsEditable && identify.LocationText.ActualWidth > 0
                    && Math.Abs(3 * identify.LocationText.ActualWidth - identify.LocationControls.ActualWidth) <= 3,
                    "The location picker was not editable or did not occupy one third of the old field.");
                identify.LocationText.Text = "  Red Sea, Egypt  ";
                identify.AddLocationButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                identify.LocationText.Text = "Palau";
                identify.AddLocationButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                identify.LocationText.Text = "palau";
                identify.AddLocationButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(identify.LocationText.Items.Cast<string>().SequenceEqual(["Palau", "Red Sea, Egypt"])
                    && copies.Count == 0, "Saving a site built a prompt or failed to trim and deduplicate the list.");
                identify.LocationText.SelectedItem = "Red Sea, Egypt";
                identify.BuildButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(copies.Count == 1 && ((string)copies[0].GetData(DataFormats.UnicodeText)).Contains("- Location: Red Sea, Egypt", StringComparison.Ordinal)
                    && copies[0].GetDataPresent(DataFormats.Html) && copies[0].GetDataPresent(DataFormats.Bitmap)
                    && identify.CopyAllButton.IsEnabled && identify.PromptText.Text.Contains("Red Sea, Egypt", StringComparison.Ordinal)
                    && editor.Status == "Marine Life prompt for a reef.jpg copied to the clipboard (text, HTML, and image).",
                    "Build prompt did not copy the prompt: " + editor.Status);
                identify.Close();
                Check(window.IdentifyWindow is null, "The closed Identify window was still tracked.");
                window.ShowIdentify();
                var reopened = window.IdentifyWindow!;
                Check(reopened.LocationText.Text == "Red Sea, Egypt"
                    && reopened.LocationText.Items.Cast<string>().SequenceEqual(["Palau", "Red Sea, Egypt"]),
                    "The location or the saved list was not restored.");
                reopened.DeleteLocationButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                reopened.LocationText.Text = "One-time site";
                reopened.BuildButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(reopened.Prompt?.Location == "One-time site" && reopened.LocationText.Items.Cast<string>().SequenceEqual(["Palau"])
                    && new LlmConnectionStore(window.ConnectionStore.FilePath).Load().MarineLifeLocations.SequenceEqual(["Palau"]),
                    "Deleting a saved site did not persist, or building a prompt saved a one-time site.");
                window.ShowIdentify();
                Check(window.OwnedWindows.OfType<IdentifyWindow>().Count() == 1, "Identify opened a second window.");
                window.IdentifyWindow!.Close();

                ((Button)window.FindName("MetadataButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var metadata = window.MetadataWindow ?? throw new InvalidOperationException("Show metadata did not open.");
                await metadata.LoadTask;
                Check(metadata.IsVisible && metadata.MediaPath == jpeg && metadata.AllEntries.Any(entry => entry.Value == "SeaCam")
                    && metadata.CopyAllButton.IsEnabled, "The metadata window did not list the photo: " + metadata.MetadataStatus.Text);
                void CheckMetadataText()
                {
                    metadata.UpdateLayout();
                    var text = FindVisuals<TextBlock>(metadata.Entries).Where(item => item.IsVisible
                        && item.DataContext is MetadataEntry entry && (item.Text == entry.Name || item.Text == entry.Value)).ToList();
                    Check(text.Any(item => item.DataContext is MetadataEntry entry && item.Text == entry.Name)
                        && text.Any(item => item.DataContext is MetadataEntry entry && item.Text == entry.Value)
                        && text.All(item => item.Foreground is System.Windows.Media.SolidColorBrush brush
                            && brush.Color == System.Windows.Media.Colors.White),
                        "Metadata names and values were not white on the dark background.");
                }
                CheckMetadataText();
                metadata.Entries.SelectedItem = metadata.AllEntries[0];
                CheckMetadataText();
                metadata.Entries.SelectedItem = null;
                Check(!FindVisuals<Button>(metadata).Any(button =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(button)
                        is "MetadataCollapseAll" or "MetadataExpandAll"),
                    "The metadata window still showed Collapse all or Expand all.");
                metadata.FilterText.Text = "seacam";
                Check(metadata.ShownCount == 1 && metadata.MetadataStatus.Text.StartsWith("1 of ", StringComparison.Ordinal),
                    "The filter did not narrow the list: " + metadata.MetadataStatus.Text);
                metadata.FilterText.Text = "";

                metadata.UpdateLayout();
                var sections = metadata.SectionExpanders().ToList();
                foreach (var section in sections)
                    section.IsExpanded = false;
                Check(sections.Count > 1 && sections.All(section => !section.IsExpanded) && metadata.IsSectionCollapsed("File"),
                    $"Individual section headers did not collapse their sections ({sections.Count} shown).");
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

    private static async Task RunMarineLifeTests(string photoPath)
    {
        Test("Marine Life replies render headings, emphasis and lists without interpreting model text as markup code", () =>
        {
            var document = MarineLifeResponse.CreateDocument(
                "# Green sea turtle\n\n**Confidence:** high\n*Chelonia mydas*\n\n- Position: lower left\n- Do not touch.\n\n"
                + "## Notes\n\n1. Keep your distance.\n2. Watch its behavior.\n\n```\n<script>literal text</script>\n```\n\nUnclosed **marker");
            string text = new TextRange(document.ContentStart, document.ContentEnd).Text;
            CheckContains(text, "readable response", "Green sea turtle", "Confidence: high", "Chelonia mydas", "Position: lower left",
                "Keep your distance.", "<script>literal text</script>", "Unclosed **marker");
            Check(!text.Contains("# Green", StringComparison.Ordinal) && !text.Contains("**Confidence", StringComparison.Ordinal)
                && document.Blocks.OfType<Paragraph>().Any(paragraph => paragraph.FontSize == 19)
                && document.Blocks.OfType<Paragraph>().SelectMany(paragraph => paragraph.Inlines).OfType<Bold>().Any()
                && document.Blocks.OfType<Paragraph>().SelectMany(paragraph => paragraph.Inlines).OfType<Italic>().Any()
                && document.Blocks.OfType<System.Windows.Documents.List>().Count() == 2,
                "The default reply did not format its headings, emphasis and lists.");
            var unfinished = MarineLifeResponse.CreateDocument("```\nIncomplete code");
            Check(new TextRange(unfinished.ContentStart, unfinished.ContentEnd).Text.Contains("Incomplete code", StringComparison.Ordinal),
                "Incomplete model markup lost its content.");
        });

        Test("Marine Life associates boxes with organism sections, rejects invalid coordinates, and maps letterboxed images", () =>
        {
            var items = MarineLifeResponse.ParseItems(
                "A turtle and a ray.\n\n## Green sea turtle\n**Position:** lower left\n**Bounding box (%):** `[5.5, 40, 35.5, 90]`\n"
                + "### Diver notes\nKeep your distance.\n\n## Spotted ray\n- Bounding box (%): [50%, 10%, 90%, 50%]\n"
                + "## Unknown crustacean\nConfidence: low\nBounding box (%): uncertain\n\n## Uncertain\nNo further identification.");
            Check(items.Count == 3 && items[0].Name == "Green sea turtle" && items[0].Bounds.Count == 1 && items[0].Bounds[0] is { } turtle
                && Math.Abs(turtle.X - 0.055) < 0.000001 && Math.Abs(turtle.Width - 0.3) < 0.000001
                && items[1].Name == "Spotted ray" && items[1].Bounds.SequenceEqual(new[] { new Rect(0.5, 0.1, 0.4, 0.4) })
                && items[2].Name == "Unknown crustacean" && items[2].Bounds.Count == 0,
                "Boxes were associated with the wrong organism or a missing box was invented.");
            foreach (string coordinates in new[] { "[-1, 0, 20, 20]", "[40, 0, 20, 20]", "[0, 0, 101, 100]",
                "[0, 0, 0, 100]", "[0, 0, NaN, 100]", "[0, 0, 1e309, 100]", "[0, 0, 10]" })
                Check(MarineLifeResponse.ParseItems($"## Unknown\nBounding box (%): {coordinates}").Single().Bounds.Count == 0,
                    "An invalid model bounding box was accepted: " + coordinates);
            Check(MarineLifeResponse.ParseItems("## Turtle\nBounding box (pixels): [5, 5, 20, 20]").Single().Bounds.Count == 0
                && MarineLifeResponse.ParseItems("## Example\n```\nBounding box (%): [0, 0, 100, 100]\n```").Count == 0,
                "Pixel coordinates or a fenced example were treated as a real percentage box.");
            var fieldHeading = MarineLifeResponse.ParseItems("## Turtle\n### Bounding box (%)\n[0, 0, 100, 100]").Single();
            Check(fieldHeading.Name == "Turtle" && fieldHeading.Bounds.SequenceEqual(new[] { new Rect(0, 0, 1, 1) }),
                "A bounding-box subheading lost its organism.");
            var bounds = new Rect(0.25, 0.25, 0.5, 0.5);
            Check(MarineLifeResponse.MapBounds(bounds, 200, 300, 400, 200) == new Rect(50, 125, 100, 50)
                && MarineLifeResponse.MapBounds(bounds, 300, 200, 200, 400) == new Rect(125, 50, 50, 100),
                "The selected box did not account for uniform scaling and portrait/landscape letterboxing.");
        });

        Test("Marine Life keeps every reliable box in labeled groups and skips invalid or unrelated coordinates", () =>
        {
            var group = MarineLifeResponse.ParseItems(
                "## Yellow reef fish\n**Position:** Several fish across the reef.\n**Bounding boxes (%):**\n"
                + "- Upper center-left: [35, 24, 37, 28]\n- Center: [32, 34, 36, 41]\n"
                + "- Left edge: [4, 49, 8, 55]\n- Right-center: [66, 46, 71, 52]\n- Top right: [88, 23, 91, 26]\n"
                + "- Invalid: [0, 0, NaN, 100]\n- Reversed: [40, 0, 20, 20]\n- Pixel coordinates (px): [1, 2, 3, 4]\n"
                + "Confidence: high\nOther data: [0, 0, 100, 100]").Single();
            var expected = new[]
            {
                new Rect(0.35, 0.24, 0.02, 0.04), new Rect(0.32, 0.34, 0.04, 0.07),
                new Rect(0.04, 0.49, 0.04, 0.06), new Rect(0.66, 0.46, 0.05, 0.06), new Rect(0.88, 0.23, 0.03, 0.03)
            };
            Check(group.Name == "Yellow reef fish" && group.Bounds.SequenceEqual(expected),
                "The screenshot's five labeled boxes were lost, or invalid/non-box data was accepted.");
            var headings = MarineLifeResponse.ParseItems(
                "## Fish\n### Bounding boxes (percentages)\n[10, 20, 30, 40]\n[40, 50, 60, 70]\n"
                + "## Ray\nBounding box (%): [5, 5, 10, 10]\nBounding box (%): [20, 20, 30, 30]");
            Check(headings.Count == 2 && headings[0].Bounds.Count == 2 && headings[1].Bounds.Count == 2
                && MarineLifeResponse.ParseItems("## Fish\n### Bounding boxes (pixels)\n[5, 5, 20, 20]").Single().Bounds.Count == 0,
                "Plural field headings, repeated fields, or per-section pixel rejection did not work.");
        });

        var image = BitmapSource.Create(64, 48, 96, 96, PixelFormats.Bgra32, null, new byte[64 * 48 * 4], 64 * 4);
        image.Freeze();
        var still = new IdentifyStill(@"C:\dives\marine life.mp4", 12.5, "2024-05-02 10:15:00", image);
        string template = Path.Combine(TemporaryDirectory, "MarineLifePrompt-custom.md");
        File.WriteAllText(template, File.ReadAllText(IdentifyPromptBuilder.FilePath) + "\nCustom identification instruction.\n");
        var prompt = IdentifyPromptBuilder.Build(still, "Palau", template);

        await TestAsync("Gemini can pass the icon test and return an identification alongside a large image", async () =>
        {
            const string identification = "Reef shark. Position: center.";
            int calls = 0;
            using var client = new HttpClient(new LlmTestHandler((_, _) =>
            {
                string json = ++calls == 1
                    ? """{"steps":[{"type":"model_output","content":[{"type":"text","text":"Icon recognized."}]}]}"""
                    : JsonSerializer.Serialize(new
                    {
                        steps = new[] { new { type = "model_output", content = new object[] {
                            new { type = "image", mime_type = "image/png", data = new string('A', 1024 * 1024) },
                            new { type = "text", text = identification } } } }
                    });
                return Task.FromResult(LlmReply(json));
            }))
            { MaxResponseContentBufferSize = 1024 * 1024 };
            var service = new LlmConnectionService(client);
            var profile = new LlmConnectionProfile("https://vision.example.test/interactions", "gemini-2.5-flash-image", "demo-key");
            Check(await service.TestAsync(LlmProvider.Gemini, profile, "Describe the icon.", default, includeImage: true) == "Icon recognized.",
                "The connection test did not return the short icon description.");
            Check(await service.IdentifyAsync(LlmProvider.Gemini, profile, prompt, default) == identification && calls == 2,
                "The identification text was lost or the request was retried.");
        });

        await TestAsync("Marine Life distinguishes image-only and oversized Gemini replies from connection failures", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "marine gemini errors", "config.json"));
            store.Save(new() { SelectedProvider = LlmProvider.Gemini, Gemini = new("https://vision.example.test/interactions", "gemini-2.5-flash-image", "demo-key") });
            int calls = 0;
            using var client = new HttpClient(new LlmTestHandler((_, _) =>
            {
                if (++calls == 3)
                    throw new HttpRequestException(HttpRequestError.NameResolutionError, "Do not display demo-key.");
                var response = LlmReply("""{"steps":[{"type":"model_output","content":[{"type":"image","data":"AAAA"}]}]}""");
                if (calls == 2)
                    response.Content.Headers.ContentLength = 17 * 1024 * 1024;
                return Task.FromResult(response);
            }));
            var dialog = new IdentifyWindow(store, new LlmConnectionService(client));
            try
            {
                dialog.ShowStill(still);
                dialog.Show();
                foreach (string expected in new[] { "image without text", "HTTP 200: Gemini responded", "No HTTP response was received from Gemini (NameResolutionError)" })
                {
                    dialog.BuildButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await dialog.IdentificationTask;
                    Check(dialog.CopyStatus.Text.Contains(expected, StringComparison.Ordinal) && dialog.CopyStatusErrorPrefix.Text == "ERROR "
                        && !dialog.CopyStatus.Text.Contains("demo-key", StringComparison.Ordinal) && dialog.BuildButton.IsEnabled,
                        $"Expected '{expected}' in the identification error, got '{dialog.CopyStatus.Text}'.");
                }
                Check(calls == 3, "An unsuccessful identification was retried without a click.");
            }
            finally { dialog.Close(); }
        });

        await TestAsync("All Marine Life providers receive the full edited prompt and the actual attached image", async () =>
        {
            foreach (var provider in Enum.GetValues<LlmProvider>())
            {
                using var client = new HttpClient(new LlmTestHandler(async (request, token) =>
                {
                    using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                    var root = body.RootElement;
                    Check(root.GetProperty("model").GetString() == "vision-test", "Identification ignored the configured model.");
                    string text, data;
                    if (provider is LlmProvider.OpenAI or LlmProvider.xAI)
                    {
                        var content = root.GetProperty("input")[0].GetProperty("content");
                        text = content.EnumerateArray().Single(block => block.GetProperty("type").GetString() == "input_text")
                            .GetProperty("text").GetString()!;
                        string url = content.EnumerateArray().Single(block => block.GetProperty("type").GetString() == "input_image")
                            .GetProperty("image_url").GetString()!;
                        Check(url.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal)
                            && !root.GetProperty("store").GetBoolean() && request.Headers.Authorization?.Parameter == "demo-marine-key",
                            $"{provider} did not receive an inline image, bearer key, or disabled storage.");
                        data = url["data:image/jpeg;base64,".Length..];
                    }
                    else if (provider == LlmProvider.Claude)
                    {
                        var content = root.GetProperty("messages")[0].GetProperty("content");
                        text = content.EnumerateArray().Single(block => block.GetProperty("type").GetString() == "text")
                            .GetProperty("text").GetString()!;
                        var source = content.EnumerateArray().Single(block => block.GetProperty("type").GetString() == "image")
                            .GetProperty("source");
                        Check(source.GetProperty("type").GetString() == "base64" && source.GetProperty("media_type").GetString() == "image/jpeg",
                            "Claude received an invalid image source.");
                        data = source.GetProperty("data").GetString()!;
                    }
                    else
                    {
                        var step = root.GetProperty("input")[0];
                        Check(step.GetProperty("type").GetString() == "user_input", "Gemini multimodal input did not use a user_input step.");
                        var content = step.GetProperty("content");
                        text = content.EnumerateArray().Single(block => block.GetProperty("type").GetString() == "text")
                            .GetProperty("text").GetString()!;
                        var imagePart = content.EnumerateArray().Single(block => block.GetProperty("type").GetString() == "image");
                        Check(imagePart.GetProperty("mime_type").GetString() == "image/jpeg"
                            && !root.GetProperty("store").GetBoolean()
                            && request.Headers.GetValues("x-goog-api-key").Single() == "demo-marine-key",
                            "Gemini did not receive an inline JPEG image, x-goog-api-key header, or disabled storage.");
                        data = imagePart.GetProperty("data").GetString()!;
                    }
                    Check(text == prompt.Markdown && text.Contains("Custom identification instruction.", StringComparison.Ordinal)
                        && Convert.FromBase64String(data).SequenceEqual(prompt.ImageJpeg),
                        "Identification omitted prompt content or sent a different/empty image.");
                    using var stream = new MemoryStream(Convert.FromBase64String(data));
                    var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                    Check(frame.PixelWidth == 64 && frame.PixelHeight == 48, "The API attachment was not the captured still.");
                    return LlmReply(provider switch
                    {
                        LlmProvider.Claude => """{"content":[{"type":"text","text":"Turtle. Position: center. Bounding box (%): [20, 20, 80, 80]."}]}""",
                        LlmProvider.Gemini => """{"steps":[{"type":"model_output","content":[{"type":"text","text":"Turtle. Position: center. Bounding box (%): [20, 20, 80, 80]."}]}]}""",
                        _ => """{"output":[{"content":[{"type":"output_text","text":"Turtle. Position: center. Bounding box (%): [20, 20, 80, 80]."}]}]}"""
                    });
                }));
                string result = await new LlmConnectionService(client).IdentifyAsync(provider,
                    new("https://vision.example.test/api", "vision-test", "demo-marine-key"), prompt, default);
                Check(result.Contains("Position: center", StringComparison.Ordinal), "The identification response was not returned.");
            }
        });

        await TestAsync("Marine Life defaults to the saved LLM, sends the corrected rotated photo, and shows the response without copying", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "marine configured", "config.json"));
            store.Save(new() { SelectedProvider = LlmProvider.Claude, Claude = new("https://vision.example.test/api", "vision-test", "demo-marine-key") });
            int calls = 0;
            var responseReady = new TaskCompletionSource();
            const string reply = "## Green sea turtle\n\n**Confidence:** high\n\n**Position:** lower left\n\n*Chelonia mydas*\n\n"
                + "- Bounding box (%): [5, 40, 35, 90].\n- Keep your distance.\n\n"
                + "## Spotted ray\n\nPosition: upper right and lower left\nBounding boxes (%):\n"
                + "- Upper right: [50, 10, 90, 50]\n- Lower left: [10, 60, 30, 90]\n\n"
                + "## Unknown crustacean\n\nConfidence: low\nBounding box (%): uncertain";
            using var client = new HttpClient(new LlmTestHandler(async (request, token) =>
            {
                calls++;
                Check(request.Headers.GetValues("x-api-key").Single() == "demo-marine-key", "The saved provider key was not used.");
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                var content = body.RootElement.GetProperty("messages")[0].GetProperty("content");
                Check(content[1].GetProperty("text").GetString()!.Contains("- Location: Palau", StringComparison.Ordinal),
                    "The typed location was not sent.");
                await responseReady.Task.WaitAsync(token);
                return LlmReply(JsonSerializer.Serialize(new { content = new[] { new { type = "text", text = reply } } }));
            }));
            var copies = new List<IDataObject>();
            var sink = LlmPromptClipboard.Sink;
            LlmPromptClipboard.Sink = copies.Add;
            var window = new MainWindow { ConnectionStore = store, IdentificationService = new LlmConnectionService(client) };
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                await window.Editor.LoadAsync(photoPath);
                window.Editor.RotateRight();
                await WaitForPreview(window.Editor);
                window.ShowIdentify();
                var dialog = window.IdentifyWindow!;
                Check(dialog.UseLlmChoice.IsChecked == true && calls == 0 && copies.Count == 0
                    && dialog.IdentifyTitle.Text == $"Identify Marine Life in {Path.GetFileName(photoPath)} using vision-test"
                    && dialog.CopyStatusErrorPrefix.Text == ""
                    && dialog.Still!.Image.PixelWidth == 48 && dialog.Still.Image.PixelHeight == 64
                    && ReadPixels(dialog.Still.Image).SequenceEqual(ReadPixels(
                        new TransformedBitmap(window.Editor.EditedPreview!, new RotateTransform(90)))),
                    "Marine Life sent before consent, chose clipboard mode, omitted the model in the title, or captured the wrong image.");
                dialog.LocationText.Text = "Palau";
                dialog.BuildButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(dialog.CopyStatus.Text == "Waiting for Claude (vision-test) to identify Marine Life...",
                    "The waiting status omitted the provider or model.");
                await Task.Delay(120);
                responseReady.SetResult();
                await dialog.IdentificationTask;
                string readable = new TextRange(dialog.ResponseView.Document.ContentStart, dialog.ResponseView.Document.ContentEnd).Text;
                Check(calls == 1 && copies.Count == 0 && readable.Contains("Position: lower left", StringComparison.Ordinal)
                    && dialog.PromptText.Text.Contains("- Location: Palau", StringComparison.Ordinal)
                    && window.Editor.Status.Contains("identification received from Claude", StringComparison.Ordinal),
                    "Configured identification did not display the response, copied instead, or ignored the saved selection.");
                const string completed = "Marine Life identification received from Claude (vision-test). Positions are approximate; check them against the image. Analysis time: ";
                Check(dialog.CopyStatus.Text.StartsWith(completed, StringComparison.Ordinal)
                    && dialog.CopyStatus.Text.EndsWith(" s.", StringComparison.Ordinal)
                    && double.TryParse(dialog.CopyStatus.Text[completed.Length..^3], NumberStyles.Float, CultureInfo.CurrentCulture, out double seconds)
                    && seconds >= 0.1 && window.Editor.Status == dialog.CopyStatus.Text,
                    "The completion status omitted the actual model or elapsed request time, or did not reach the editor status.");
                Check(dialog.ResponseView.IsVisible && !dialog.ResponseText.IsVisible && !dialog.PromptDetails.IsExpanded
                    && dialog.RawResponseChoice.IsEnabled && !dialog.WaitingProgress.IsIndeterminate && !dialog.WaitingProgress.IsVisible,
                    "Identification did not default to a readable response, hide the prompt, or stop the waiting animation.");
                Check(dialog.IdentifiedItems.Items.Count == 3 && dialog.IdentifiedItems.SelectedItem is null
                    && dialog.SelectedOutline.Visibility == Visibility.Collapsed,
                    "Identified organisms were missing or an unselected organism was highlighted.");
                var links = dialog.ResponseView.Document.Blocks.OfType<Paragraph>()
                    .SelectMany(paragraph => paragraph.Inlines).OfType<Hyperlink>().ToList();
                Check(links.Count == 3, "The organism headings were not clickable.");
                links[0].RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
                dialog.UpdateLayout();
                Check(dialog.IdentifiedItems.SelectedIndex == 0 && dialog.SelectedOutline.IsVisible,
                    "Clicking an organism's heading did not highlight it.");
                dialog.IdentifiedItems.SelectedIndex = 1;
                Check(dialog.IdentificationOverlay.Children.Count == 2,
                    "Selecting a group did not draw every returned box.");
                dialog.IdentifiedItems.SelectedIndex = 2;
                Check(dialog.SelectedOutline.Visibility == Visibility.Collapsed && dialog.IdentificationOverlay.Children.Count == 1
                    && dialog.HighlightStatus.Text.Contains("No reliable bounding box", StringComparison.Ordinal),
                    "An organism without coordinates retained another organism's outline.");
                dialog.IdentifiedItems.SelectedIndex = 1;
                dialog.WindowState = WindowState.Normal;
                foreach (var size in new[] { (Width: 900d, Height: 760d), (Width: 700d, Height: 620d) })
                {
                    dialog.Width = size.Width;
                    dialog.Height = size.Height;
                    await Task.Delay(40);
                    dialog.UpdateLayout();
                    double scale = Math.Min(dialog.StillPreview.ActualWidth / 48, dialog.StillPreview.ActualHeight / 64);
                    double width = 48 * scale, height = 64 * scale;
                    Point corner = dialog.SelectedOutline.TranslatePoint(new Point(), dialog.StillPreview);
                    Check(dialog.SelectedOutline.IsVisible
                        && Math.Abs(corner.X - ((dialog.StillPreview.ActualWidth - width) / 2 + width * 0.5)) < 1
                        && Math.Abs(corner.Y - ((dialog.StillPreview.ActualHeight - height) / 2 + height * 0.1)) < 1
                        && Math.Abs(dialog.SelectedOutline.ActualWidth - width * 0.4) < 1
                        && Math.Abs(dialog.SelectedOutline.ActualHeight - height * 0.4) < 1,
                        "The selected organism's outline drifted from its corrected, rotated image after resizing.");
                    var second = (System.Windows.Shapes.Rectangle)dialog.IdentificationOverlay.Children[1];
                    Point secondCorner = second.TranslatePoint(new Point(), dialog.StillPreview);
                    Check(dialog.IdentificationOverlay.Children.Count == 2 && second.IsVisible
                        && Math.Abs(secondCorner.X - ((dialog.StillPreview.ActualWidth - width) / 2 + width * 0.1)) < 1
                        && Math.Abs(secondCorner.Y - ((dialog.StillPreview.ActualHeight - height) / 2 + height * 0.6)) < 1
                        && Math.Abs(second.ActualWidth - width * 0.2) < 1 && Math.Abs(second.ActualHeight - height * 0.3) < 1,
                        "An additional group box drifted or disappeared after resizing.");
                }
                dialog.RawResponseChoice.IsChecked = true;
                Check(dialog.ResponseText.IsVisible && !dialog.ResponseView.IsVisible && dialog.ResponseText.Text == reply && calls == 1
                    && dialog.SelectedOutline.IsVisible && dialog.IdentificationOverlay.Children.Count == 2 && dialog.IdentifiedItems.SelectedIndex == 1,
                    "Raw view changed the reply or sent another request.");
                dialog.RawResponseChoice.IsChecked = false;
                Check(dialog.ResponseView.IsVisible && !dialog.ResponseText.IsVisible
                    && new TextRange(dialog.ResponseView.Document.ContentStart, dialog.ResponseView.Document.ContentEnd).Text == readable,
                    "Switching back did not preserve the readable response.");
                dialog.TemplatePath = Path.Combine(TemporaryDirectory, "missing MarineLifePrompt.md");
                dialog.BuildButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.IdentificationTask;
                Check(calls == 1 && dialog.ResponseText.Text == "" && dialog.ResponseView.Document.Blocks.Count == 0
                    && !dialog.RawResponseChoice.IsEnabled && !dialog.WaitingProgress.IsIndeterminate && !dialog.CopyAllButton.IsEnabled
                    && dialog.IdentifiedItems.Items.Count == 0 && dialog.SelectedOutline.Visibility == Visibility.Collapsed
                    && dialog.IdentificationOverlay.Children.Count == 1
                    && dialog.CopyStatus.Text.StartsWith("Could not build the prompt:", StringComparison.Ordinal),
                    "An invalid template sent an incomplete request or retained an old identification.");
            }
            finally { window.Close(); LlmPromptClipboard.Sink = sink; }
        });

        await TestAsync("Marine Life suppresses stale replies, reports redacted failures, supports clipboard opt-out, and cancels requests", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "marine cancel", "config.json"));
            store.Save(new() { OpenAI = new("https://vision.example.test/api", "vision-test", "demo-marine-key") });
            int calls = 0;
            var stale = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var client = new HttpClient(new LlmTestHandler(async (_, token) =>
            {
                int call = ++calls;
                if (call == 1)
                    return await stale.Task;
                if (call == 2)
                    return LlmReply("""{"error":{"message":"Rejected demo-marine-key"}}""", HttpStatusCode.Unauthorized);
                if (call == 3)
                    return LlmReply("""{"status":"incomplete","incomplete_details":{"reason":"max_output_tokens"},"output":[]}""");
                await Task.Delay(Timeout.Infinite, token);
                return LlmReply("{}");
            }));
            var copies = new List<IDataObject>();
            var sink = LlmPromptClipboard.Sink;
            LlmPromptClipboard.Sink = copies.Add;
            var dialog = new IdentifyWindow(store, new LlmConnectionService(client));
            try
            {
                dialog.ShowStill(still);
                dialog.Show();
                dialog.BuildButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var oldRequest = dialog.IdentificationTask;
                Check(!dialog.LocationText.IsEnabled && dialog.CancelRequestButton.IsEnabled
                    && dialog.CancelRequestButton.IsVisible && !dialog.BuildButton.IsVisible
                    && dialog.WaitingProgress.IsVisible && dialog.WaitingProgress.IsIndeterminate,
                    "Identification did not expose cancellation and an animated waiting indicator.");
                var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(dialog)!, 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                dialog.RaiseEvent(escape);
                Check(escape.Handled && dialog.IsVisible && dialog.BuildButton.IsEnabled && !dialog.CancelRequestButton.IsVisible,
                    "Escape did not stop identification in place.");
                dialog.ShowStill(still with { Path = @"C:\dives\new still.mp4", VideoSeconds = 20 });
                stale.SetResult(LlmReply("""{"output":[{"content":[{"type":"output_text","text":"Stale identification"}]}]}"""));
                await oldRequest;
                Check(dialog.ResponseText.Text == "" && dialog.ResponseView.Document.Blocks.Count == 0
                    && !dialog.WaitingProgress.IsIndeterminate && !dialog.WaitingProgress.IsVisible
                    && dialog.Still!.FileName == "new still.mp4" && dialog.BuildButton.IsEnabled,
                    "An old response replaced the new still or disabled its controls.");
                dialog.BuildButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.IdentificationTask;
                Check(dialog.CopyStatus.Text.Contains("HTTP 401", StringComparison.Ordinal)
                    && dialog.CopyStatusErrorPrefix.Text == "ERROR "
                    && dialog.CopyStatusErrorPrefix.FontWeight == FontWeights.Bold
                    && dialog.CopyStatusErrorPrefix.Foreground is SolidColorBrush errorBrush
                    && errorBrush.Color == Color.FromRgb(0xFF, 0x40, 0x40)
                    && !dialog.CopyStatus.Text.Contains("demo-marine-key", StringComparison.Ordinal) && copies.Count == 0
                    && !dialog.WaitingProgress.IsIndeterminate && !dialog.WaitingProgress.IsVisible,
                    "A failed identification omitted the bold bright-red ERROR prefix, leaked a key, or silently copied instead.");
                dialog.BuildButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.IdentificationTask;
                Check(dialog.CopyStatus.Text.Contains("no text response", StringComparison.Ordinal)
                    && dialog.CopyStatus.Text.Contains("max_output_tokens", StringComparison.Ordinal)
                    && dialog.CopyStatusErrorPrefix.Text == "ERROR " && !dialog.RawResponseChoice.IsEnabled
                    && !dialog.WaitingProgress.IsIndeterminate && dialog.BuildButton.IsEnabled,
                    "An empty/incomplete LLM response escaped Marine Life's error handling.");
                dialog.ClipboardChoice.IsChecked = true;
                Check(dialog.CopyStatusErrorPrefix.Text == ""
                    && dialog.IdentifyTitle.Text == "Identify Marine Life in new still.mp4",
                    "Switching to clipboard mode retained the ERROR prefix or LLM model in the title.");
                dialog.BuildButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.IdentificationTask;
                Check(calls == 3 && copies.Count == 1 && copies[0].GetDataPresent(DataFormats.Bitmap),
                    "Clipboard opt-out still transmitted, or omitted the image.");
                dialog.ShowStill(still);
                dialog.BuildButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                dialog.CancelRequestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.IdentificationTask;
                Check(dialog.CopyStatus.Text == "Marine Life identification canceled." && dialog.BuildButton.IsEnabled
                    && !dialog.WaitingProgress.IsIndeterminate && !dialog.WaitingProgress.IsVisible,
                    "Cancel did not stop the request and restore controls.");
                dialog.BuildButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                dialog.Close();
                await dialog.IdentificationTask;
                Check(calls == 5 && !dialog.WaitingProgress.IsIndeterminate,
                    "Closing did not complete the pending request and stop its animation.");

                var newStore = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "marine newly configured", "config.json"));
                var clipboard = new IdentifyWindow(newStore, new LlmConnectionService(client));
                try
                {
                    clipboard.ShowStill(still);
                    clipboard.Show();
                    Check(!clipboard.UseLlmChoice.IsEnabled
                        && clipboard.UseLlmChoice.Foreground is SolidColorBrush unavailable && unavailable.Color == Colors.Gray
                        && clipboard.ClipboardChoice.Foreground is SolidColorBrush available && available.Color != Colors.Gray,
                        "An unavailable Marine Life LLM option did not look disabled while clipboard mode stayed available.");
                    newStore.Save(store.Load());
                    clipboard.BuildButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(calls == 5, "Saving a connection changed an already-open clipboard action into an unexpected upload.");
                    await clipboard.IdentificationTask;
                    Check(clipboard.UseLlmChoice.IsChecked == false && clipboard.UseLlmChoice.IsEnabled && copies.Count == 2,
                        "An already-open clipboard dialog did not retain its mode when a connection became available.");
                    Check(clipboard.UseLlmChoice.Foreground is SolidColorBrush enabled
                        && enabled.Color == ((SolidColorBrush)clipboard.ClipboardChoice.Foreground).Color,
                        "Configuring an LLM left the Marine Life option gray.");
                }
                finally { clipboard.Close(); }
            }
            finally { dialog.Close(); LlmPromptClipboard.Sink = sink; }
        });

        await TestAsync("Marine Life opens maximized and uses only the configured default with clipboard opt-out", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "marine provider choices", "config.json"));
            var settings = new LlmConnectionSettings
            {
                SelectedProvider = LlmProvider.Claude,
                OpenAI = new("https://openai.example.test/responses", "openai-test", "demo-openai-key"),
                Claude = new("https://claude.example.test/messages", "claude-test", "demo-claude-key"),
                XAI = new("https://xai.example.test/responses", "grok-4-fast", "demo-xai-key")
            };
            store.Save(settings);
            var called = new List<LlmProvider>();
            using var client = new HttpClient(new LlmTestHandler(async (request, token) =>
            {
                var provider = request.RequestUri!.Host == "xai.example.test" ? LlmProvider.xAI
                    : request.Headers.Authorization is null ? LlmProvider.Claude : LlmProvider.OpenAI;
                called.Add(provider);
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Check(request.RequestUri == new Uri(settings.Profile(provider).Uri)
                    && body.RootElement.GetProperty("model").GetString() == settings.Profile(provider).Model,
                    "The chosen provider did not receive its own endpoint and model.");
                string reply = provider == LlmProvider.OpenAI ? "---" :
                    "## Shark\n\nBounding box (%): [10, 10, 40, 40]\n\n## Ray\n\nBounding box (%): [50, 50, 90, 90]\n\n## Turtle\n\nBounding box (%): [20, 30, 60, 70]";
                return LlmReply(JsonSerializer.Serialize(new
                {
                    content = new[] { new { type = "text", text = reply } },
                    output = new[] { new { content = new[] { new { type = "output_text", text = reply } } } }
                }));
            }));
            var copies = new List<IDataObject>();
            var sink = LlmPromptClipboard.Sink;
            LlmPromptClipboard.Sink = copies.Add;
            var dialog = new IdentifyWindow(store, new LlmConnectionService(client));
            var still = new IdentifyStill(photoPath, null, "Not given", Decode(File.ReadAllBytes(photoPath)));
            try
            {
                dialog.ShowStill(still);
                dialog.Show();
                Check(dialog.WindowState == WindowState.Maximized && dialog.FindName("ProviderChoice") is null
                    && dialog.UseLlmChoice.IsChecked == true && called.Count == 0
                    && dialog.PromptAdvice.Text.Contains("claude-test", StringComparison.Ordinal),
                    "The dialog was not maximized, retained a model selector, or did not use the saved default without an API request.");
                dialog.BuildButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.IdentificationTask;
                Check(called.SequenceEqual(new[] { LlmProvider.Claude }) && copies.Count == 0,
                    "Marine Life did not use the configured default provider.");
                dialog.WindowState = WindowState.Normal;
                dialog.Width = dialog.MinWidth;
                dialog.Height = dialog.MinHeight;
                dialog.UpdateLayout();
                foreach (bool expanded in new[] { false, true })
                {
                    dialog.PromptDetails.IsExpanded = expanded;
                    foreach (bool raw in new[] { false, true })
                    {
                        dialog.RawResponseChoice.IsChecked = raw;
                        dialog.UpdateLayout();
                        Control viewer = raw ? dialog.ResponseText : dialog.ResponseView;
                        var viewport = (ScrollViewer)viewer.Template.FindName("PART_ContentHost", viewer);
                        Check(viewport.ViewportHeight >= 1 && viewer.ActualHeight >= 44,
                            $"The {(raw ? "raw" : "readable")} reply has no usable viewport at minimum size "
                            + $"(prompt expanded: {expanded}, height: {viewer.ActualHeight}, viewport: {viewport.ViewportHeight}).");
                    }
                }
                Check(dialog.StillPreview.ActualHeight > 0 && dialog.IdentifiedItems.Items.Count == 3
                    && !dialog.CopyAllButton.IsVisible && !dialog.CopyTextButton.IsVisible && !dialog.CopyImageButton.IsVisible,
                    "The provider controls and organism list crowded out the image or left copy controls visible in LLM mode.");
                dialog.ClipboardChoice.IsChecked = true;
                dialog.UpdateLayout();
                Check(dialog.CopyAllButton.IsVisible && dialog.CopyTextButton.IsVisible && dialog.CopyImageButton.IsVisible
                    && dialog.CopyImageButton.TranslatePoint(new Point(dialog.CopyImageButton.ActualWidth, dialog.CopyImageButton.ActualHeight), dialog).X <= dialog.ActualWidth,
                    "Clipboard mode hid or clipped the copy controls in a small dialog.");
                dialog.BuildButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.IdentificationTask;
                Check(called.Count == 1 && copies.Count == 1 && copies[0].GetDataPresent(DataFormats.Html)
                    && copies[0].GetDataPresent("PNG"),
                    "Clipboard mode called an LLM or omitted the prompt or image.");
                dialog.UseLlmChoice.IsChecked = true;
                settings = settings with { SelectedProvider = LlmProvider.OpenAI };
                store.Save(settings);
                dialog.BuildButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.IdentificationTask;
                Check(called.SequenceEqual(new[] { LlmProvider.Claude, LlmProvider.OpenAI }),
                    "Switching back to LLM mode did not use the new provider.");
                Check(dialog.ResponseText.IsVisible && dialog.ResponseText.Text == "---" && dialog.CopyStatusErrorPrefix.Text == "ERROR ",
                    "A reply without readable Markdown blocks was hidden instead of showing the original text.");
                settings = settings with { SelectedProvider = LlmProvider.xAI };
                store.Save(settings);
                dialog.BuildButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.IdentificationTask;
                Check(called.SequenceEqual(new[] { LlmProvider.Claude, LlmProvider.OpenAI, LlmProvider.xAI })
                    && dialog.IdentifyTitle.Text == $"Identify Marine Life in {Path.GetFileName(photoPath)} using grok-4-fast"
                    && dialog.CopyStatus.Text.Contains("xAI (grok-4-fast)", StringComparison.Ordinal),
                    "Marine Life did not route to the newly selected xAI default or report its model.");
                store.Save(settings with { XAI = settings.XAI with { AccessKey = "" } });
                dialog.BuildButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.IdentificationTask;
                Check(called.Count == 3 && copies.Count == 1 && dialog.CopyStatusErrorPrefix.Text == "ERROR "
                    && dialog.CopyStatus.Text.Contains("Nothing was sent or copied", StringComparison.Ordinal),
                    "A missing connection silently changed an identification click into a clipboard action.");
                dialog.ShowStill(still);
                Check(!dialog.UseLlmChoice.IsEnabled && dialog.ClipboardChoice.IsChecked == true && called.Count == 3,
                    "An unconfigured default silently substituted another provider, or refresh sent a request.");
            }
            finally { dialog.Close(); LlmPromptClipboard.Sink = sink; }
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
