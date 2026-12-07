using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiveClear.App;

internal static class AiPhotoCorrection
{
    private const string SourceQuery = "/tEXt/{str=SeaClearSource}";
    internal const string CopySuffix = ".ai-corrected.png";

    internal static bool IsOutputFolder(string folder)
    {
        var dir = new DirectoryInfo(folder);
        return dir.Name.Equals("AI", StringComparison.OrdinalIgnoreCase)
            && string.Equals(dir.Parent?.Name, "Corrected", StringComparison.OrdinalIgnoreCase);
    }

    private static string OutputFolder(string folder) => IsOutputFolder(folder) ? folder
        : new DirectoryInfo(folder).Name.Equals("Corrected", StringComparison.OrdinalIgnoreCase) ? Path.Combine(folder, "AI")
        : Path.Combine(folder, "Corrected", "AI");

    private static string? ReadSourceKey(Stream png)
    {
        var decoder = new PngBitmapDecoder(png, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        if (decoder.Frames[0].Metadata is not BitmapMetadata metadata || metadata.GetQuery(SourceQuery) is not string name)
            return null;
        var key = Uri.UnescapeDataString(name);
        string file = Path.GetFileName(key);
        return file.Length > 0 && file.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
            && (key == file || key == Path.Combine("..", file) || key == Path.Combine("..", "..", file)) ? key : null;
    }

    internal static void FindVersions(string folder, MediaItem[] items)
    {
        string output = OutputFolder(folder);
        if (IsOutputFolder(folder) || !Directory.Exists(output))
            return;
        var originals = items.Where(item => !item.IsVideo).ToLookup(item => Path.GetRelativePath(output, item.Path), StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string copy in Directory.EnumerateFiles(output, "*" + CopySuffix).OrderBy(path => path.Length).ThenBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    using var stream = File.OpenRead(copy);
                    if (ReadSourceKey(stream) is { } key)
                        foreach (var original in originals[key])
                            original.AddAiVersion(copy);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FormatException
                    or InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
                { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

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
        string sourceFolder = Path.GetDirectoryName(Path.GetFullPath(source))!;
        string directory = OutputFolder(sourceFolder);
        string sourceKey = Path.GetRelativePath(directory, source);
        if (IsOutputFolder(sourceFolder) && source.EndsWith(CopySuffix, StringComparison.OrdinalIgnoreCase))
            sourceKey = ReadSourceKey(input) ?? sourceKey;
        string stem = Path.GetFileNameWithoutExtension(sourceKey);
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
        try
        {
            token.ThrowIfCancellationRequested();
            var encoder = new PngBitmapEncoder();
            var metadata = new BitmapMetadata("png");
            metadata.SetQuery(SourceQuery, Uri.EscapeDataString(sourceKey));
            encoder.Frames.Add(BitmapFrame.Create(approved, null, metadata, null));
            using (var output = File.Create(temporary))
                encoder.Save(output);
            for (int version = 0; ; version++)
            {
                token.ThrowIfCancellationRequested();
                string suffix = version == 0 ? "" : $".{version:00}";
                string destination = Path.Combine(directory, $"{stem}{suffix}{CopySuffix}");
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
