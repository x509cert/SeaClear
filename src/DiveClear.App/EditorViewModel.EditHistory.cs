using DiveClear.Core;

namespace DiveClear.App;

internal sealed record UnsavedEditChange(string Label, string Before, string After);

public sealed partial class EditorViewModel
{
    private sealed record EditState(CorrectionSettings Settings, int Rotation, double TrimStart, double? TrimEnd,
        CorrectionKeyframe[] Keyframes, SubjectAdjustment? Subject = null);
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

    internal Func<bool>? ConfirmMediaSwitch { get; set; }
    internal bool HasUnsavedMediaEdits => GetUnsavedMediaChanges().Count != 0;

    internal IReadOnlyList<UnsavedEditChange> GetUnsavedMediaChanges()
    {
        if (!HasImage || (rotationDegrees == 0 && !IsVideoTrimmed && correctionKeyframes.Count == 0 && settings == loadedCorrection
            && Subject is null && exportedEdit?.Subject is null))
            return [];
        var saved = exportedEdit ?? new EditState(loadedCorrection, 0, 0, null, []);
        // A displayed keyframe interpolation isn't a separate slider edit. Compare drafts to the displayed timeline,
        // then compare the keyframes themselves (including replacements at the same timestamp).
        var before = correctionTimeline?.Evaluate(timelineSettingsPosition, saved.Settings) ?? saved.Settings;
        var changes = new List<UnsavedEditChange>();
        DescribeCorrection(before, settings);
        if (saved.Subject != Subject)
        {
            static string DescribeSubject(SubjectAdjustment? oval) => oval is null ? "Off"
                : $"{oval.X:P1}, {oval.Y:P1} · {oval.Width:P1} x {oval.Height:P1} · {oval.Exposure:0.##} EV · warmth {oval.Warmth:P0} · feather {oval.Feather:P0}";
            changes.Add(new("Subject oval", DescribeSubject(saved.Subject), DescribeSubject(Subject)));
        }
        if (saved.Rotation != rotationDegrees)
            changes.Add(new("Rotation", $"{saved.Rotation}°", $"{rotationDegrees}°"));
        if (video is not null)
        {
            if (saved.TrimStart != video.TrimStartSeconds)
                changes.Add(new("Trim start", TimeLabel(saved.TrimStart), TimeLabel(video.TrimStartSeconds)));
            double savedEnd = saved.TrimEnd ?? video.DurationSeconds;
            if (savedEnd != video.EndSeconds)
                changes.Add(new("Trim end", TimeLabel(savedEnd), TimeLabel(video.EndSeconds)));
            var oldKeys = saved.Keyframes.ToDictionary(key => key.Seconds);
            var newKeys = correctionKeyframes.ToDictionary(key => key.Seconds);
            foreach (double time in oldKeys.Keys.Union(newKeys.Keys).Order())
            {
                string label = $"Keyframe {TimeLabel(time)}";
                if (!oldKeys.TryGetValue(time, out var oldKey))
                    changes.Add(new(label, "Not set", "Added"));
                else if (!newKeys.TryGetValue(time, out var newKey))
                    changes.Add(new(label, "Set", "Removed"));
                else if (oldKey.Settings != newKey.Settings)
                    DescribeCorrection(oldKey.Settings, newKey.Settings, label + ": ");
            }
        }
        return changes;

        void DescribeCorrection(CorrectionSettings a, CorrectionSettings b, string prefix = "")
        {
            void Number(string label, double oldValue, double newValue, double scale = 100, string unit = "")
            {
                if (oldValue != newValue)
                    changes.Add(new(prefix + label, $"{oldValue * scale:0.###}{unit}", $"{newValue * scale:0.###}{unit}"));
            }
            void Toggle(string label, bool oldValue, bool newValue)
            {
                if (oldValue != newValue)
                    changes.Add(new(prefix + label, oldValue ? "On" : "Off", newValue ? "On" : "Off"));
            }
            Number("Correction amount", a.Amount, b.Amount, unit: "%");
            Number("Exposure", a.Exposure, b.Exposure, 1, " EV");
            Number("Warmth", a.Warmth, b.Warmth);
            Number("Tint", a.Tint, b.Tint);
            Number("Saturation", a.Saturation, b.Saturation);
            Number("Contrast", a.Contrast, b.Contrast);
            Number("Haze reduction", a.Dehaze, b.Dehaze, unit: "%");
            Number("Color recovery", a.Strength, b.Strength, unit: "%");
            Number("Apply Red Filter", a.RedReconstruction, b.RedReconstruction, unit: "%");
            Toggle("Keep water blue", a.KeepWaterBlue, b.KeepWaterBlue);
            Number("Depth", a.DepthMeters, b.DepthMeters, feet ? DepthUnits.ToFeet(1) : 1, feet ? " ft" : " m");
            if (a.Water != b.Water)
                changes.Add(new(prefix + "Water type", a.Water.ToString(), b.Water.ToString()));
            Number("Dive light / strobe", a.ArtificialLight, b.ArtificialLight, unit: "%");
            Number("Subject distance", a.DistanceMeters, b.DistanceMeters, 1, " m");
            if (a.RedSourceGreen != b.RedSourceGreen)
            {
                static string RedSource(double? value) => value.HasValue ? $"{value * 100:0.###}%" : "From water type";
                changes.Add(new(prefix + "Red source: green", RedSource(a.RedSourceGreen), RedSource(b.RedSourceGreen)));
            }
            Number("Red gain", a.RedGain, b.RedGain, unit: "%");
            Number("Green gain", a.GreenGain, b.GreenGain, unit: "%");
            Number("Blue gain", a.BlueGain, b.BlueGain, unit: "%");
            Number("Red luminosity", a.RedLuminosity, b.RedLuminosity, unit: "%");
            Number("Green luminosity", a.GreenLuminosity, b.GreenLuminosity, unit: "%");
            Number("Blue luminosity", a.BlueLuminosity, b.BlueLuminosity, unit: "%");
            Toggle("Protect highlights", a.ProtectHighlights, b.ProtectHighlights);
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
        video?.TrimStartSeconds ?? 0, video?.TrimEndSeconds, correctionKeyframes.ToArray(), Subject);

    private static bool SameEditState(EditState left, EditState right) =>
        left.Settings == right.Settings && left.Rotation == right.Rotation && left.Subject == right.Subject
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
            Subject = state.Subject;
            if (Subject is null)
                IsEditingSubject = false;
            rotationDegrees = state.Rotation;
            RebuildCorrectionTimeline(state.Keyframes);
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
