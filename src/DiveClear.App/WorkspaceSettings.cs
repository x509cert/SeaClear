using System.IO;
using System.Text.Json;

namespace DiveClear.App;

internal sealed record WorkspaceSettings(
    bool QuickExpanded = false,
    bool RecoveryExpanded = false,
    bool GainExpanded = false,
    bool LuminosityExpanded = false,
    bool ScopesExpanded = true,
    bool AdvancedExpanded = false);

internal sealed class WorkspaceSettingsStore(string? path = null)
{
    private readonly string path = path ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SeaClear", "workspace.json");

    internal WorkspaceSettings Load()
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<WorkspaceSettings>(File.ReadAllText(path)) ?? new()
                : new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    internal void Save(WorkspaceSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temporary = path + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}
