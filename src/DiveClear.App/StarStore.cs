using System.IO;
using System.Text.Json;

namespace DiveClear.App;

/// <summary>
/// Stars live in a hidden <c>.seaclear-stars.json</c> beside the media, listing starred file names, so the
/// media files are never rewritten and stars travel with the folder. Workflow moves carry stars to the kept file.
/// </summary>
public static class StarStore
{
    public const string SidecarName = ".seaclear-stars.json";
    private static readonly object gate = new();
    private static readonly Dictionary<string, HashSet<string>> cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised on the thread that changed a star; handlers marshal to their own dispatcher.</summary>
    public static event EventHandler? Changed;

    public static bool IsStarred(string path)
    {
        var (folder, name) = Split(path);
        lock (gate)
        {
            try { return Names(folder).Contains(name); }
            catch (Exception ex) when (IsStoreError(ex)) { return false; }
        }
    }

    /// <summary>Stars or unstars a file. Throws when the sidecar cannot be written.</summary>
    public static void SetStarred(string path, bool starred)
    {
        if (Update(path, starred))
            Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Moves a star from <paramref name="source"/> to <paramref name="destination"/>; returns whether one moved.</summary>
    internal static bool Transfer(string source, string destination)
    {
        if (!IsStarred(source))
            return false;
        try
        {
            Update(destination, true);
            Update(source, false);
        }
        catch (Exception ex) when (IsStoreError(ex)) { }
        Changed?.Invoke(null, EventArgs.Empty);
        return true;
    }

    /// <summary>Removes a star without failing the file operation that made it obsolete.</summary>
    internal static void Forget(string? path)
    {
        if (path is null)
            return;
        bool changed = false;
        try { changed = Update(path, false); }
        catch (Exception ex) when (IsStoreError(ex)) { }
        if (changed)
            Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Rereads the folder's sidecar on next use, picking up stars changed outside SeaClear.</summary>
    internal static void Invalidate(string folder)
    {
        lock (gate)
            cache.Remove(Path.GetFullPath(folder));
    }

    /// <summary>Existing starred photos and videos under <paramref name="root"/>, sorted by folder and name.</summary>
    public static IReadOnlyList<string> FindStarred(string root, bool includeSubfolders, CancellationToken token = default)
    {
        root = Path.GetFullPath(root);
        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.System,
            RecurseSubdirectories = includeSubfolders,
            IgnoreInaccessible = true,
            MatchCasing = MatchCasing.CaseInsensitive
        };
        var results = new List<string>();
        foreach (string sidecar in Directory.EnumerateFiles(root, SidecarName, options))
        {
            token.ThrowIfCancellationRequested();
            string folder = Path.GetDirectoryName(sidecar)!;
            HashSet<string> names;
            lock (gate)
            {
                cache.Remove(folder);
                try { names = [.. Names(folder)]; }
                catch (Exception ex) when (IsStoreError(ex)) { continue; }
            }
            results.AddRange(names.Select(name => Path.Combine(folder, name))
                .Where(path => MediaItem.IsSupported(path) && File.Exists(path)));
        }
        return results.OrderBy(path => Path.GetDirectoryName(path), StringComparer.OrdinalIgnoreCase)
            .ThenBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool Update(string path, bool starred)
    {
        var (folder, name) = Split(path);
        lock (gate)
        {
            var names = Names(folder);
            if (!(starred ? names.Add(name) : names.Remove(name)))
                return false;
            try { Save(folder, names); }
            catch
            {
                cache.Remove(folder);
                throw;
            }
            return true;
        }
    }

    private static HashSet<string> Names(string folder)
    {
        if (cache.TryGetValue(folder, out var names))
            return names;
        names = new(StringComparer.OrdinalIgnoreCase);
        string sidecar = Path.Combine(folder, SidecarName);
        if (File.Exists(sidecar))
        {
            try
            {
                foreach (string? name in JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(sidecar)) ?? [])
                {
                    if (!string.IsNullOrWhiteSpace(name) && name == Path.GetFileName(name))
                        names.Add(name);
                }
            }
            catch (JsonException) { }
        }
        cache[folder] = names;
        return names;
    }

    private static void Save(string folder, HashSet<string> names)
    {
        string sidecar = Path.Combine(folder, SidecarName);
        if (names.Count == 0)
        {
            if (File.Exists(sidecar))
            {
                File.SetAttributes(sidecar, FileAttributes.Normal);
                File.Delete(sidecar);
            }
            return;
        }
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(names.Order(StringComparer.OrdinalIgnoreCase).ToArray(),
            new JsonSerializerOptions { WriteIndented = true });
        // FileMode.Create cannot open an existing hidden file, so truncate in place instead.
        using (var stream = new FileStream(sidecar, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
        {
            stream.SetLength(0);
            stream.Write(json);
        }
        File.SetAttributes(sidecar, File.GetAttributes(sidecar) | FileAttributes.Hidden);
    }

    private static (string Folder, string Name) Split(string path)
    {
        string full = Path.GetFullPath(path);
        return (Path.GetDirectoryName(full)!, Path.GetFileName(full));
    }

    private static bool IsStoreError(Exception ex) => ex is IOException or UnauthorizedAccessException;
}
