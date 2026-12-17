using DiveClear.Core;

namespace DiveClear.App;

/// <summary>A scene preset button: its labels, description, and whether the open item's statistics suggest it.</summary>
public sealed record SceneChoice(DiveScene Scene, bool IsSuggested)
{
    public string Name => DiveScenes.Name(Scene);
    public string ShortName => DiveScenes.ShortName(Scene);
    public string ToolTip => $"{Name}: {DiveScenes.Description(Scene)} Auto RGB then fits the current frame; Ctrl+Z reverts."
        + (IsSuggested ? " Suggested for this item." : "");
    public string AutomationName => IsSuggested ? $"{Name} scene (suggested)" : $"{Name} scene";
}

public sealed partial class EditorViewModel
{
    private SceneSuggestion? sceneSuggestion;
    private IReadOnlyList<SceneChoice> sceneChoices = CreateSceneChoices(null);

    /// <summary>The scene the open item's first frame suggests; never applied automatically.</summary>
    public SceneSuggestion? SceneSuggestion => sceneSuggestion;
    public bool HasSceneSuggestion => sceneSuggestion is not null;
    public string SceneSuggestionText => sceneSuggestion is { } suggestion
        ? $"Suggested: {DiveScenes.Name(suggestion.Scene)} ({suggestion.Reason})" : "";
    public IReadOnlyList<SceneChoice> SceneChoices => sceneChoices;

    private static SceneChoice[] CreateSceneChoices(DiveScene? suggested)
        => [.. DiveScenes.All.Select(scene => new SceneChoice(scene, scene == suggested))];

    private void SetSceneSuggestion(SceneSuggestion? suggestion)
    {
        if (sceneSuggestion == suggestion)
            return;
        sceneSuggestion = suggestion;
        sceneChoices = CreateSceneChoices(suggestion?.Scene);
        Notify(nameof(SceneSuggestion)); Notify(nameof(HasSceneSuggestion)); Notify(nameof(SceneSuggestionText)); Notify(nameof(SceneChoices));
    }

    // Ignores a failed measurement so it never blocks a thumbnail or an open.
    private static SceneSuggestion? TrySuggestScene(PhotoFrame frame, CancellationToken token)
    {
        try { return DiveScenes.Suggest(frame.Pixels, frame.Width, frame.Height, token); }
        catch (ArgumentException) { return null; }
    }

    private MediaItem? FindFolderItem(string path)
    {
        string full = System.IO.Path.GetFullPath(path);
        return folderItems.Find(item => string.Equals(item.Path, full, StringComparison.OrdinalIgnoreCase));
    }

    internal void ApplyRecovery(CorrectionSettings correction, string name)
    {
        var previous = settings;
        Update(correction, nameof(RedReconstruction));
        NotifySettingsChanged(previous);
        ShowOriginal = false;
        Status = $"{name} applied. Ctrl+Z reverts."
            + (correctionKeyframes.Count > 0 ? " Set keyframe to keep it at this frame." : "");
    }

    /// <summary>
    /// Replaces the grading with <paramref name="scene"/>'s preset, then fits Auto RGB to the current frame, as one undoable
    /// edit. Depth, Correction amount, rotation, trims, and keyframes are kept.
    /// </summary>
    public async Task ApplySceneAsync(DiveScene scene)
    {
        if (!CanAutoFitRgb || original is null || disposed)
            return;
        // Playback recycles its source arrays; only a per-click snapshot may outlive the displayed frame.
        var frame = IsPlaying ? original with { Pixels = (byte[])original.Pixels.Clone() } : original;
        var preset = DiveScenes.Apply(settings, scene);
        string name = DiveScenes.Name(scene);
        using var cancellation = new CancellationTokenSource();
        autoRgbCancellation = cancellation;
        IsBusy = true;
        Status = $"Applying the {name} scene...";
        try
        {
            var fitted = await Task.Run(() => ColorProcessor.AutoFitRgb(
                frame.Pixels, frame.Width, frame.Height, preset, cancellation.Token), cancellation.Token);
            if (disposed)
                return;
            var previous = settings;
            Update(fitted, nameof(Strength));
            NotifySettingsChanged(previous);
            if (ShowOriginal)
                ShowOriginal = false;
            Status = $"{name} scene applied, then Auto RGB. Lower Correction amount if it looks overdone; Ctrl+Z reverts."
                + (correctionKeyframes.Count > 0 ? " Set keyframe to keep it at this frame." : "");
            AutoRgbApplied?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (IsPhotoError(ex))
        {
            Status = $"Could not apply the {name} scene: {ex.Message}";
        }
        finally
        {
            autoRgbCancellation = null;
            IsBusy = false;
        }
    }
}
