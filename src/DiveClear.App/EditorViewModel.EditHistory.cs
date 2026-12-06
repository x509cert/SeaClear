using DiveClear.Core;

namespace DiveClear.App;

public sealed partial class EditorViewModel
{
    private sealed record EditState(CorrectionSettings Settings, int Rotation, double TrimStart, double? TrimEnd,
        CorrectionKeyframe[] Keyframes);
    private sealed record EditEntry(EditState Before, EditState After);
    private readonly List<EditEntry> undoEdits = [];
    private readonly List<EditEntry> redoEdits = [];
    private EditState? pendingEdit;
    private EditState? exportedEdit;
    private double timelineSettingsPosition;
    private int editDepth;
    private bool restoringEdit;

    public bool CanUndoEdit => CanEdit && !IsSeeking && !disposed && undoEdits.Count > 0;
    public bool CanRedoEdit => CanEdit && !IsSeeking && !disposed && redoEdits.Count > 0;

    internal bool HasUnsavedMediaEdits
    {
        get
        {
            if (!HasImage || (rotationDegrees == 0 && !IsVideoTrimmed && correctionKeyframes.Count == 0 && settings == loadedCorrection))
                return false;
            if (exportedEdit is not { } saved)
                return true;
            // Playback and seeking display interpolated settings; only a draft that differs from the saved timeline is an edit.
            var renderedSettings = correctionTimeline?.Evaluate(timelineSettingsPosition, saved.Settings) ?? saved.Settings;
            return !SameEditState(CaptureEditState(), saved with { Settings = renderedSettings });
        }
    }

    /// <summary>Groups nested changes into one action. Pair with EndEdit when a slider gesture or field edit ends.</summary>
    public void BeginEdit()
    {
        if (editDepth++ == 0)
            pendingEdit = HasImage && !disposed && !restoringEdit ? CaptureEditState() : null;
    }

    public void EndEdit()
    {
        if (editDepth == 0 || --editDepth != 0)
            return;
        var before = pendingEdit;
        pendingEdit = null;
        if (before is null || restoringEdit || disposed || !HasImage)
            return;
        var after = CaptureEditState();
        if (SameEditState(before, after))
            return;
        undoEdits.Add(new(before, after));
        if (undoEdits.Count > 100)
            undoEdits.RemoveAt(0);
        redoEdits.Clear();
        NotifyEditHistory();
    }

    private IDisposable TrackEdit()
    {
        BeginEdit();
        return new EditScope(this);
    }

    private sealed class EditScope(EditorViewModel editor) : IDisposable
    {
        public void Dispose() => editor.EndEdit();
    }

    private EditState CaptureEditState() => new(settings, rotationDegrees,
        video?.TrimStartSeconds ?? 0, video?.TrimEndSeconds, correctionKeyframes.ToArray());

    private static bool SameEditState(EditState left, EditState right) =>
        left.Settings == right.Settings && left.Rotation == right.Rotation
        && left.TrimStart == right.TrimStart && left.TrimEnd == right.TrimEnd
        && left.Keyframes.SequenceEqual(right.Keyframes);

    public void UndoEdit()
    {
        if (!CanEdit || IsSeeking || disposed)
            return;
        CompletePendingEdit();
        if (!CanUndoEdit)
            return;
        var entry = undoEdits[^1];
        undoEdits.RemoveAt(undoEdits.Count - 1);
        redoEdits.Add(entry);
        RestoreEditState(entry.Before);
        Status = "Undid the last edit.";
    }

    public void RedoEdit()
    {
        if (!CanEdit || IsSeeking || disposed)
            return;
        CompletePendingEdit();
        if (!CanRedoEdit)
            return;
        var entry = redoEdits[^1];
        redoEdits.RemoveAt(redoEdits.Count - 1);
        undoEdits.Add(entry);
        RestoreEditState(entry.After);
        Status = "Redid the last edit.";
    }

    private void CompletePendingEdit()
    {
        if (editDepth == 0)
            return;
        editDepth = 1;
        EndEdit();
    }

    private void RestoreEditState(EditState state)
    {
        restoringEdit = true;
        try
        {
            PausePlayback();
            CancelSeek();
            CancelPreview();
            InvalidateReferenceMatch();
            settings = state.Settings;
            rotationDegrees = state.Rotation;
            updatingCorrectionKeyframes = true;
            try
            {
                correctionKeyframes.ReplaceAll(state.Keyframes);
            }
            finally { updatingCorrectionKeyframes = false; }
            RebuildCorrectionTimeline();
            bool trimChanged = video is not null
                && (video.TrimStartSeconds != state.TrimStart || video.TrimEndSeconds != state.TrimEnd);
            if (trimChanged)
                ApplyVideoTrim(video! with { TrimStartSeconds = state.TrimStart, TrimEndSeconds = state.TrimEnd });
            Notify(string.Empty);
            if (!trimChanged)
                QueuePreview();
        }
        finally
        {
            restoringEdit = false;
            NotifyEditHistory();
        }
    }

    private void ClearEditHistory()
    {
        exportedEdit = null;
        pendingEdit = null;
        editDepth = 0;
        undoEdits.Clear();
        redoEdits.Clear();
        NotifyEditHistory();
    }

    private void NotifyEditHistory()
    {
        Notify(nameof(CanUndoEdit));
        Notify(nameof(CanRedoEdit));
    }
}
