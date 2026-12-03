using System.IO;
using System.Text.Json;

namespace DiveClear.App;

internal sealed record RecentFolderEntry(string Path, string Name, string Parent)
{
    public string ParentName => System.IO.Path.GetFileName(Parent) is { Length: > 0 } name ? name : Parent;
}

internal sealed class RecentFoldersStore(string? path = null)
{
    internal const int MaximumEntries = 5;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    internal string FilePath { get; } = path ?? System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SeaClear", "recent-folders.json");

    internal IReadOnlyList<RecentFolderEntry> LoadExisting()
    {
        return LoadRaw()
            .Where(Directory.Exists)
            .Take(MaximumEntries)
            .Select(ToEntry)
            .ToArray();
    }

    internal IReadOnlyList<RecentFolderEntry> Record(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return LoadExisting();
        string full = Normalize(folderPath);
        var entries = new List<string> { full };
        foreach (string existing in LoadRaw())
        {
            if (entries.Count >= MaximumEntries)
                break;
            if (!string.Equals(existing, full, StringComparison.OrdinalIgnoreCase))
                entries.Add(existing);
        }
        SaveRaw(entries);
        return entries
            .Where(Directory.Exists)
            .Take(MaximumEntries)
            .Select(ToEntry)
            .ToArray();
    }

    private List<string> LoadRaw()
    {
        if (!File.Exists(FilePath))
            return [];
        try
        {
            var raw = JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(FilePath));
            if (raw is null)
                return [];
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string entry in raw)
            {
                if (string.IsNullOrWhiteSpace(entry))
                    continue;
                try
                {
                    string normalized = Normalize(entry);
                    if (seen.Add(normalized))
                        result.Add(normalized);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                }
            }
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private void SaveRaw(IReadOnlyList<string> entries)
    {
        try
        {
            string directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(FilePath))!;
            Directory.CreateDirectory(directory);
            string temporary = System.IO.Path.Combine(directory, $"recent-folders-{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(entries, JsonOptions));
                File.Move(temporary, FilePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
    }

    private static string Normalize(string path)
    {
        string full = System.IO.Path.GetFullPath(path).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
        // Preserve drive root like "C:\".
        if (full.Length == 2 && full[1] == ':')
            full += System.IO.Path.DirectorySeparatorChar;
        return full;
    }

    private static RecentFolderEntry ToEntry(string full)
    {
        string name = System.IO.Path.GetFileName(full);
        if (string.IsNullOrEmpty(name))
            name = full;
        string parent = System.IO.Path.GetDirectoryName(full) ?? "";
        return new RecentFolderEntry(full, name, parent);
    }
}
