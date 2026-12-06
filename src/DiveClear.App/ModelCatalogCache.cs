using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DiveClear.App;

internal sealed class ModelCatalogCache(string configPath)
{
    private readonly string directory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath))!, "ModelCatalogs");

    private string FileName(LlmProvider provider, LlmConnectionProfile profile)
    {
        // Catalogs can differ between endpoints, API keys and browser accounts. Never persist credentials in the cache.
        string identity = profile.Account is { } account ? JsonSerializer.Serialize(account) : profile.AccessKey.Trim();
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{profile.Uri}\n{identity}")));
        return Path.Combine(directory, $"{provider}-{hash}.json");
    }

    internal KeyValuePair<string, string>[]? Read(LlmProvider provider, LlmConnectionProfile profile)
    {
        try
        {
            using var stream = File.OpenRead(FileName(provider, profile));
            if (stream.Length > 8 * 1024 * 1024)
                return null;
            var models = JsonSerializer.Deserialize<KeyValuePair<string, string>[]>(stream);
            return models is { Length: > 0 } && models.All(m => !string.IsNullOrWhiteSpace(m.Key)) ? models : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal void Write(LlmProvider provider, LlmConnectionProfile profile, KeyValuePair<string, string>[] models)
    {
        if (models.Length == 0)
            throw new InvalidDataException("The provider returned no models.");
        Directory.CreateDirectory(directory);
        string destination = FileName(provider, profile);
        string temp = destination + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(models));
            File.Move(temp, destination, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
