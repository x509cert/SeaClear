using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace DiveClear.App;

internal sealed record SavedExport(string Source, string Path);

internal static class ExportFileNames
{
    internal static string NextPath(string requestedPath, string resolution)
    {
        string fullPath = Path.GetFullPath(requestedPath);
        string directory = Path.GetDirectoryName(fullPath)!;
        string extension = Path.GetExtension(fullPath);
        string stem = Regex.Replace(Path.GetFileNameWithoutExtension(fullPath), @"\.(?:\d+p|\d+x\d+)\.\d{2,}$", "",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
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
