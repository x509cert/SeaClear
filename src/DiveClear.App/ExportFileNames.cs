using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace DiveClear.App;

internal sealed record SavedExport(string Source, string Path);

internal static class ExportFileNames
{
    internal static string BaseName(string path) => Regex.Replace(Path.GetFileNameWithoutExtension(path),
        @"\.(?:\d+p|\d+x\d+)\.\d{2,}$", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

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

    internal static string NextPath(string requestedPath, string resolution)
    {
        string fullPath = Path.GetFullPath(requestedPath);
        string directory = Path.GetDirectoryName(fullPath)!;
        string extension = Path.GetExtension(fullPath);
        string stem = BaseName(fullPath);
        string prefix = $"{stem}.{resolution}.";
        int next = 0;
        if (Directory.Exists(directory))
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory, $"{prefix}*{extension}"))
            {
                string name = Path.GetFileNameWithoutExtension(entry);
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(name.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int version))
                {
                    if (version == int.MaxValue)
                        throw new IOException("No further version numbers are available for this filename.");
                    next = Math.Max(next, version + 1);
                }
            }
        return Path.Combine(directory, $"{prefix}{next.ToString("D2", CultureInfo.InvariantCulture)}{extension}");
    }

    internal static string Publish(string temporary, string requestedPath, string resolution)
    {
        while (true)
        {
            string destination = NextPath(requestedPath, resolution);
            try
            {
                File.Move(temporary, destination, overwrite: false);
                return destination;
            }
            catch (IOException) when (File.Exists(destination) || Directory.Exists(destination)) { }
        }
    }
}
