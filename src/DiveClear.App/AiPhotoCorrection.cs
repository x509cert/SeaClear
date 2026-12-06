using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiveClear.App;

internal static class AiPhotoCorrection
{
    internal static string TemplatePath => Path.Combine(AppContext.BaseDirectory, "PhotoRebalancePrompt.md");

    internal static string BuildPrompt(string templatePath, string depth, string conditions) =>
        LlmPromptTemplate.Load(templatePath, new Dictionary<string, string>
        {
            ["depth"] = depth,
            ["conditions"] = string.IsNullOrWhiteSpace(conditions) ? "Unknown" : conditions.Trim()
        }, new Dictionary<string, IReadOnlyList<PromptBlock>>(), video: false).ToMarkdown();

    internal static BitmapSource DecodeImage(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.None);
        if (decoder is not (PngBitmapDecoder or JpegBitmapDecoder) || decoder.Frames.Count != 1)
            throw new InvalidDataException("The provider did not return a single PNG or JPEG photo.");
        var frame = decoder.Frames[0];
        if ((long)frame.PixelWidth * frame.PixelHeight > 20_000_000)
            throw new InvalidDataException("The generated photo exceeds the 20-megapixel limit.");
        var image = new CachedBitmap(new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0),
            BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        image.Freeze();
        return image;
    }

    internal static string SaveCopy(string source, long length, DateTime lastWrite, BitmapSource approved, CancellationToken token)
    {
        using var input = File.OpenRead(source);
        if (input.Length != length || File.GetLastWriteTimeUtc(source) != lastWrite)
            throw new IOException("The source photo changed. Reopen it before making an AI copy.");
        string directory = Path.GetDirectoryName(Path.GetFullPath(source))!;
        string stem = Path.GetFileNameWithoutExtension(source);
        string temporary = Path.Combine(directory, $".{Guid.NewGuid():N}.png");
        try
        {
            token.ThrowIfCancellationRequested();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(approved));
            using (var output = File.Create(temporary))
                encoder.Save(output);
            for (int version = 0; ; version++)
            {
                token.ThrowIfCancellationRequested();
                string suffix = version == 0 ? "" : $".{version:00}";
                string destination = Path.Combine(directory, $"{stem}{suffix}.ai-corrected.png");
                try
                {
                    File.Move(temporary, destination, overwrite: false);
                    return destination;
                }
                catch (IOException) when (File.Exists(destination) || Directory.Exists(destination)) { }
            }
        }
        finally { File.Delete(temporary); }
    }
}
