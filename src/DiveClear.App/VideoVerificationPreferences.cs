using System.IO;
using System.Text.Json;

namespace DiveClear.App;

internal static class VideoVerificationPreferences
{
    internal static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SeaClear", "export-verification.json");

    internal static VideoVerificationMode? Load(string path)
    {
        try
        {
            string? text = JsonSerializer.Deserialize<string>(File.ReadAllText(path));
            return Enum.TryParse<VideoVerificationMode>(text, out var mode) && Enum.IsDefined(mode) ? mode : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal static void Save(string path, VideoVerificationMode mode)
    {
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(mode.ToString()));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}
