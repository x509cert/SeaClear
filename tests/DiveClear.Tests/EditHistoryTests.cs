using System.IO;
using DiveClear.App;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task RunEditHistoryTests()
    {
        await TestAsync("Exit warns only for unsaved manual edits and respects the saved General preference", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "exit-warning", "config.json"));
            var editor = new EditorViewModel();
            var window = new MainWindow(editor) { ConnectionStore = store };
            int warnings = 0;
            window.ConfirmDiscardMediaEdits = () => { warnings++; return false; };
            try
            {
                window.Show();
                await editor.LoadAsync(CreateFixture("exit-warning.png", 32, 24));
                editor.ShowOriginal = true;
                Check(!editor.HasUnsavedMediaEdits, "The automatic opening correction or comparing the original counted as an edit.");
                editor.BeginEdit();
                editor.Exposure = 1;
                window.Close();
                Check(window.IsVisible && warnings == 1 && editor.Exposure == 1,
                    "Declining exit lost an in-progress manual edit.");
                editor.EndEdit();
                editor.UndoEdit();
                Check(!editor.HasUnsavedMediaEdits, "Undoing the only edit did not clear the warning.");
                editor.RedoEdit();
                await editor.ExportAsync(Path.Combine(TemporaryDirectory, "missing-export-folder", "edited.png"));
                Check(editor.HasUnsavedMediaEdits, "A failed export cleared the warning.");
                string copy = Path.Combine(TemporaryDirectory, "saved-exit-warning.png");
                await editor.ExportAsync(copy);
                Check(File.Exists(copy) && !editor.HasUnsavedMediaEdits, "Publishing the edited photo did not clear the warning.");
                editor.RotateRight();
                Check(editor.HasUnsavedMediaEdits, "Editing after export did not restore the warning.");
                editor.UndoEdit();
                Check(!editor.HasUnsavedMediaEdits, "Undo did not return to the exported edit.");
                editor.RedoEdit();
                var saved = store.Load();
                store.SaveGeneral(saved.General with { WarnOnUnsavedEdits = false }, saved.Advanced);
                window.Close();
                Check(!window.IsVisible && warnings == 1, "Turning off the warning did not apply to the open editor.");
            }
            finally
            {
                window.ConfirmDiscardMediaEdits = null;
                if (window.IsVisible)
                    window.Close();
            }
        });

        await TestAsync("Edit history groups slider gestures, restores linked channels, and branches only on real edits", async () =>
        {
            using var editor = new EditorViewModel();
            await editor.LoadAsync(CreateFixture("edit-history-photo.png", 32, 24));
            await WaitForPreview(editor);
            var loaded = editor.CurrentCorrection;
            Check(!editor.CanUndoEdit && !editor.CanRedoEdit, "Automatic load correction entered edit history.");
            var notifications = new HashSet<string?>();
            editor.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);
            editor.LinkRgbGains = true;
            editor.BeginEdit();
            editor.RedGain = 50;
            editor.RedGain = 60;
            editor.RedGain = 70;
            editor.EndEdit();
            var linked = editor.CurrentCorrection;
            Check(linked != loaded && editor.CanUndoEdit, "A slider gesture did not create an edit.");
            editor.UndoEdit();
            Check(editor.CurrentCorrection == loaded && !editor.CanUndoEdit && editor.CanRedoEdit
                && editor.LinkRgbGains, "Undo did not restore all linked channels as one edit or changed a preference.");
            editor.RedoEdit();
            Check(editor.CurrentCorrection == linked && editor.CanUndoEdit && !editor.CanRedoEdit,
                "Redo did not restore the complete linked correction.");
            editor.UndoEdit();
            editor.BeginEdit();
            editor.BeginEdit();
            editor.Exposure = 1;
            editor.Exposure = loaded.Exposure;
            editor.EndEdit();
            editor.EndEdit();
            Check(editor.CanRedoEdit && !editor.CanUndoEdit, "A net-zero nested gesture discarded redo or created an edit.");
            editor.RedGain = editor.RedGain;
            Check(editor.CanRedoEdit, "A no-op setting discarded redo.");
            editor.Exposure = 0.5;
            Check(!editor.CanRedoEdit, "A new edit did not discard redo.");
            editor.RotateRight();
            editor.UndoEdit();
            Check(editor.RotationDegrees == 0 && editor.Exposure == 0.5, "Rotation undo changed the preceding correction.");
            editor.RedoEdit();
            editor.Reset();
            editor.UndoEdit();
            Check(editor.RotationDegrees == 90 && editor.Exposure == 0.5, "Reset was not one reversible edit.");
            editor.RestoreLoadedCorrection();
            Check(editor.CurrentCorrection == loaded && editor.RotationDegrees == 90,
                "Restore starting correction changed rotation or lost the loaded correction.");
            editor.UndoEdit();
            Check(editor.Exposure == 0.5, "Restore starting correction could not itself be undone.");
            Check(notifications.Contains(nameof(EditorViewModel.CanUndoEdit))
                && notifications.Contains(nameof(EditorViewModel.CanRedoEdit)), "History availability did not notify bindings.");
            await WaitForPreview(editor);
            var expected = PhotoService.Correct(PhotoService.Load(editor.SourcePath!, true), editor.CurrentCorrection);
            Check(ReadPixels(editor.EditedPreview!).SequenceEqual(expected.Pixels), "Undo preview did not match the restored correction.");
        });

        await TestAsync("Failed opens preserve edit history and successful opens clear both directions", async () =>
        {
            using var editor = new EditorViewModel();
            string path = CreateFixture("edit-history-load.png", 32, 24);
            await editor.LoadAsync(path);
            Check(editor.StartingCorrectionLabel == "Auto RGB applied", "The initial correction label did not describe Auto RGB.");
            editor.Exposure = 1;
            editor.Exposure = 2;
            editor.UndoEdit();
            editor.CarryCorrectionForward = true;
            await editor.LoadAsync(Path.Combine(TemporaryDirectory, "missing-edit-history.png"));
            Check(editor.SourcePath == Path.GetFullPath(path) && editor.Exposure == 1 && editor.CanUndoEdit && editor.CanRedoEdit && editor.HasUnsavedMediaEdits,
                "A failed open destroyed the current edits or their history.");
            Check(editor.StartingCorrectionLabel == "Auto RGB applied", "A failed open changed the starting correction label.");
            editor.RedoEdit();
            Check(editor.Exposure == 2, "Redo no longer worked after a failed open.");
            editor.UndoEdit();
            await editor.LoadAsync(path);
            Check(!editor.CanUndoEdit && !editor.CanRedoEdit && !editor.HasUnsavedMediaEdits, "A successful open retained the previous asset's edits.");
            Check(editor.StartingCorrectionLabel == "Using previous item’s correction" && editor.Exposure == 1,
                "The carried correction label did not describe the actual starting correction.");
        });

        await TestAsync("Video history restores keyframes and trims without recording timeline evaluation", async () =>
        {
            string source = Path.Combine(TemporaryDirectory, "edit-history-video.mkv");
            await RunVideoToolAsync("ffmpeg", ["-v", "error", "-f", "lavfi", "-i",
                "color=c=0x406080:size=64x48:rate=10:duration=2", "-c:v", "ffv1", source]);
            using var editor = new EditorViewModel();
            await editor.LoadAsync(source);
            editor.PausePlayback();
            await WaitForPreview(editor);
            Check(editor.VideoTrimLabel.Contains("Start 00:00:00.000") && editor.VideoTrimLabel.Contains("End 00:00:02.000")
                && editor.VideoTrimLabel.Contains("Keeping 00:00:02.000"), "An untrimmed clip hid its retained range.");
            editor.VideoPosition = 1;
            await WaitForPreview(editor);
            Check(!editor.HasUnsavedMediaEdits, "Playback or seeking counted as a manual edit.");
            editor.Exposure = 1;
            editor.SetCorrectionKeyframe();
            var keys = editor.CorrectionKeyframes.ToArray();
            Check(keys.Length == 2, "Video history fixture did not create its anchor and edited keyframe.");
            editor.UndoEdit();
            Check(editor.CorrectionKeyframes.Count == 0 && editor.Exposure == 1,
                "Undoing Set keyframe did not remove its automatic anchor or changed the draft correction.");
            editor.RedoEdit();
            Check(editor.CorrectionKeyframes.SequenceEqual(keys), "Redo did not restore the exact keyframes.");
            Check(editor.HasUnsavedMediaEdits, "Setting a correction keyframe did not trigger the exit warning.");
            await editor.ExportAsync(Path.Combine(TemporaryDirectory, "saved-keyframes.mp4"));
            Check(!editor.HasUnsavedMediaEdits, "Exporting keyframes did not clear the warning.");
            editor.RemoveCorrectionKeyframe();
            editor.UndoEdit();
            Check(editor.CorrectionKeyframes.SequenceEqual(keys) && editor.Exposure == 1, "Undo did not restore a removed keyframe.");
            editor.VideoPosition = 0.5;
            await WaitForPreview(editor);
            Check(editor.CanRedoEdit, "Automatic timeline evaluation discarded redo.");
            Check(!editor.HasUnsavedMediaEdits, "Seeking on an exported timeline triggered the exit warning.");
            editor.RedoEdit();
            Check(editor.CorrectionKeyframes.Count == 1, "Seeking introduced a history action ahead of Remove keyframe.");
            editor.CutVideoAt(0.5, cutLeft: true);
            await WaitForPreview(editor);
            Check(editor.VideoMinimum == 0.5, "The video trim was not applied.");
            Check(editor.VideoTrimLabel.Contains("Start 00:00:00.500") && editor.VideoTrimLabel.Contains("Keeping 00:00:01.500"),
                "The trim label did not report the retained duration.");
            editor.UndoEdit();
            await WaitForPreview(editor);
            Check(editor.VideoMinimum == 0 && editor.CanRedoEdit, "Undo did not restore the full source range.");
            editor.RedoEdit();
            await WaitForPreview(editor);
            Check(editor.VideoMinimum == 0.5, "Redo did not restore the trim.");
            editor.Reset();
            await WaitForPreview(editor);
            editor.UndoEdit();
            await WaitForPreview(editor);
            Check(editor.VideoMinimum == 0.5 && editor.CorrectionKeyframes.Count == 1,
                "Reset undo did not restore keyframes and trim together.");
        });
    }
}
