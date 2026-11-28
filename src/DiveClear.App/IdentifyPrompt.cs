using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiveClear.App;

/// <summary>The edited photo, or the edited video frame on screen, that a fish-identification prompt describes.</summary>
internal sealed record IdentifyStill(string Path, double? VideoSeconds, string CaptureDate, BitmapSource Image)
{
    public string FileName => System.IO.Path.GetFileName(Path);
    public bool IsVideo => VideoSeconds is not null;
}

/// <summary>A built fish-identification prompt. <see cref="Markdown"/> leaves the image out; <see cref="ClipboardHtml"/> embeds it.</summary>
internal sealed record IdentifyPrompt(string FileName, string Location, string Markdown, string ClipboardHtml, BitmapSource Image, byte[] ImagePng);

internal static class IdentifyPromptBuilder
{
    internal const string NoLocation = "Not given";

    internal static string FilePath => Path.Combine(AppContext.BaseDirectory, "FishIdPrompt.md");

    /// <summary>Fills the editable FishIdPrompt.md template. The location is only what the user typed; GPS tags are never read.</summary>
    public static IdentifyPrompt Build(IdentifyStill still, string? location, string? templatePath = null)
    {
        ArgumentNullException.ThrowIfNull(still);
        location = string.Join(' ', (location ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        string shownLocation = location.Length == 0 ? NoLocation : location;
        var image = still.Image;
        var values = new Dictionary<string, string>
        {
            ["file_name"] = still.FileName,
            ["location"] = shownLocation,
            ["capture_date"] = still.CaptureDate,
            ["image_size"] = $"{image.PixelWidth} x {image.PixelHeight}",
            ["still_time"] = still.VideoSeconds is { } seconds ? LlmPromptBuilder.Clock(seconds) : ""
        };
        string caption = still.IsVideo ? $"Video still at {values["still_time"]}: {still.FileName}" : $"Photo: {still.FileName}";
        var sections = new Dictionary<string, IReadOnlyList<PromptBlock>> { ["{{images}}"] = [new PromptImage("still", caption)] };
        var document = LlmPromptTemplate.Load(templatePath ?? FilePath, values, sections, still.IsVideo);
        var jpeg = LlmPromptService.Encode(new JpegBitmapEncoder { QualityLevel = 92 },
            new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0));
        var images = new Dictionary<string, PromptImageData> { ["still"] = new("image/jpeg", jpeg, image.PixelWidth, image.PixelHeight) };
        return new IdentifyPrompt(still.FileName, shownLocation, document.ToMarkdown(), PromptDocument.ToClipboardHtml(document.ToHtml(images)),
            image, LlmPromptService.Encode(new PngBitmapEncoder(), image));
    }

    internal static string? Copy(IdentifyPrompt prompt, LlmPromptParts parts)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        return LlmPromptClipboard.Copy(LlmPromptClipboard.CreateData(prompt.Markdown, prompt.ClipboardHtml, prompt.Image, prompt.ImagePng, parts));
    }
}
