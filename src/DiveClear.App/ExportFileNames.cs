using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace DiveClear.App;

internal sealed record SavedExport(string Source, string Path);

internal static class ExportFileNames
{
    internal const string TemporaryVideoPrefix = ".seaclear-export-";

    private static readonly Regex ProcessedSuffix = new(
        @"(?: \(\d+\))?(?:\.\d+p)?\.(?:corrected|approved|original|ai[.-]corrected)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool IsProcessed(string path) => ProcessedSuffix.IsMatch(Path.GetFileNameWithoutExtension(path));

    internal static string BaseName(string path) => Regex.Replace(
        ProcessedSuffix.Replace(Path.GetFileNameWithoutExtension(path), ""),
        @"\.(?:\d+p|\d+x\d+)\.\d{2,}$", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string RenameSource(string source, VideoInfo? video, bool approved)
    {
        string resolution = video is null ? "" : $"{Math.Min(video.Width, video.Height)}p";
        return Publish(source, source, resolution, approved ? "approved" : "original");
    }

    internal static string WithBaseName(string requestedPath, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.EndsWith(' ') || name.EndsWith('.')
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || Regex.IsMatch(name, @"^(?:CON|PRN|AUX|NUL|COM[1-9\u00B9\u00B2\u00B3]|LPT[1-9\u00B9\u00B2\u00B3])(?:\.|$)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new ArgumentException("Enter a valid base filename without a folder path, reserved name, or trailing dot or space.");
        string extension = Path.GetExtension(requestedPath);
        if (name.Length + extension.Length > 255)
            throw new ArgumentException("The filename is too long.");
        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(requestedPath))!, name + extension);
    }

    internal static string NextPath(string requestedPath, string resolution, string marker = "corrected")
    {
        string fullPath = Path.GetFullPath(requestedPath);
        string directory = Path.GetDirectoryName(fullPath)!;
        string extension = Path.GetExtension(fullPath);
        string stem = BaseName(fullPath);
        string suffix = (resolution.Length == 0 ? "" : "." + resolution) + "." + marker + extension;
        int next = 0;
        if (Directory.Exists(directory))
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory, $"{stem}*{suffix}"))
            {
                string name = Path.GetFileName(entry);
                if (!name.StartsWith(stem, StringComparison.OrdinalIgnoreCase)
                    || !name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || name.Length < stem.Length + suffix.Length)
                    continue;
                var number = name.AsSpan(stem.Length, name.Length - stem.Length - suffix.Length);
                if (number.IsEmpty)
                    next = Math.Max(next, 1);
                else if (number.StartsWith(" (") && number.EndsWith(")")
                    && int.TryParse(number[2..^1], NumberStyles.None, CultureInfo.InvariantCulture, out int version))
                {
                    if (version == int.MaxValue)
                        throw new IOException("No further version numbers are available for this filename.");
                    next = Math.Max(next, version + 1);
                }
            }
        return Path.Combine(directory, next == 0 ? stem + suffix : $"{stem} ({next}){suffix}");
    }

    internal static string Publish(string temporary, string requestedPath, string resolution, string marker = "corrected")
    {
        while (true)
        {
            string destination = NextPath(requestedPath, resolution, marker);
            try
            {
                File.Move(temporary, destination, overwrite: false);
                return destination;
            }
            catch (IOException) when (File.Exists(destination) || Directory.Exists(destination)) { }
        }
    }
}
