using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;

namespace DiveClear.App;

public partial class MainWindow
{
    private SessionRecording? recording;
    private RecordingWindow? recordingWindow;
    private bool recordingPrompt, finishingRecording;
    internal Task RecordingOperation { get; private set; } = Task.CompletedTask;
    internal Func<Window, string?> ChooseRecordingFile { get; set; } = owner =>
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save session recording (Cancel discards it)",
            Filter = "MP4 video (*.mp4)|*.mp4",
            DefaultExt = ".mp4",
            FileName = $"SeaClear session {DateTime.Now:yyyy-MM-dd HH-mm-ss}.mp4",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            OverwritePrompt = false
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    };

    static MainWindow() => EventManager.RegisterClassHandler(typeof(Window), Keyboard.PreviewKeyDownEvent,
        new KeyEventHandler(SessionRecordingKey));

    private static void SessionRecordingKey(object sender, KeyEventArgs e)
    {
        if (sender is Window window && HandleRecordingKey(window, e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers, e.IsRepeat))
            e.Handled = true;
    }

    internal static bool HandleRecordingKey(Window window, Key key, ModifierKeys modifiers, bool repeat)
    {
        if (key != Key.F9 || modifiers != (ModifierKeys.Control | ModifierKeys.Shift) || SessionRecording.EditorOf(window) is not { } editor)
            return false;
        if (repeat || editor.finishingRecording || editor.recordingPrompt) return true;
        Window owner = window is RecordingWindow panel ? panel.WorkspaceOwner ?? editor : window;
        if (editor.recording is not null)
            editor.RequestFinishRecording(owner, discard: false);
        else if (editor.recordingWindow is { } setup)
            setup.StartSelected();
        else
            editor.ShowRecordingControls(owner);
        return true;
    }

    private void ShowRecordingControls(Window owner)
    {
        var panel = new RecordingWindow(null, RecordingPreset.Smooth,
            (mic, preset) => StartSessionRecording(owner, mic, preset), discard => RequestFinishRecording(owner, discard))
        { Owner = owner };
        recordingWindow = panel;
        panel.Closed += (_, _) => recordingWindow = null;
        panel.SetRecording(null, "Choose an input, then click Start recording or press Ctrl+Shift+F9.");
        panel.Show();
    }

    private void RequestFinishRecording(Window owner, bool discard)
    {
        if (recording is null || finishingRecording || recordingPrompt) return;
        if (discard)
        {
            recordingPrompt = true;
            try
            {
                if (MessageBox.Show(recordingWindow ?? owner, "Discard this session recording without saving a video?", "SeaClear recording",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                    return;
            }
            finally { recordingPrompt = false; }
        }
        var active = Application.Current.Windows.OfType<Window>()
            .FirstOrDefault(w => w.IsActive && w is not RecordingWindow && SessionRecording.EditorOf(w) == this);
        RecordingOperation = FinishSessionRecordingAsync(active ?? owner, discard);
    }

    internal void ReportRecordingStatus(string message)
    {
        Editor.ReportStatus(message);
        recordingWindow?.SetRecording(recording, message);
    }

    private void StartSessionRecording(Window window, string? microphone, RecordingPreset preset)
    {
        if (recording is not null || finishingRecording) return;
        try
        {
            recording = new SessionRecording(this, window, microphone, preset);
            ReportRecordingStatus(microphone is not null ? "Opening the microphone. Start speaking when REC + MIC appears."
                : "Recording silent video. Ctrl+Shift+F9: stop and save.");
            _ = WatchRecordingAsync(recording);
            window.Activate();
        }
        catch (Exception ex) { ReportRecordingStatus($"Could not start session recording: {ex.Message}"); }
    }

    private async Task WatchRecordingAsync(SessionRecording session)
    {
        try { await session.Completion; }
        catch (Exception ex)
        {
            if (recording != session || finishingRecording)
                return;
            EndRecording(session);
            string hint = session.Microphone is not null ? " Check microphone access in Windows or choose another input." : "";
            ReportRecordingStatus($"Session recording stopped.{hint} {ex.Message}");
        }
    }

    private async Task FinishSessionRecordingAsync(Window owner, bool discard)
    {
        if (recording is not { } session || finishingRecording)
            return;
        finishingRecording = true;
        session.Stop(discard);
        recordingWindow?.ShowStopping();
        try
        {
            Editor.ReportStatus("Finishing session recording...");
            await session.Completion;
            recordingWindow?.CloseAfterCapture();
            while (!discard)
            {
                var dialogOwner = owner.IsVisible ? owner : this;
                if (dialogOwner.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(dialogOwner);
                dialogOwner.Activate();
                string? path = ChooseRecordingFile(dialogOwner);
                if (path is null)
                    break;
                try
                {
                    if (File.Exists(path))
                        throw new IOException("A file already has this name. Choose a new name.");
                    await Task.Run(() => session.SaveAsync(path));
                    Editor.ReportStatus($"Session recording saved: {path}");
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    MessageBox.Show(dialogOwner, $"{ex.Message}\n\nChoose another name or folder, or cancel to discard the recording.",
                        "Could not save recording", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            Editor.ReportStatus("Session recording discarded.");
        }
        catch (Exception) when (discard) { Editor.ReportStatus("Session recording discarded."); }
        catch (Exception ex) { Editor.ReportStatus($"Could not finish session recording: {ex.Message}"); }
        finally
        {
            recordingWindow?.CloseAfterCapture();
            EndRecording(session);
            finishingRecording = false;
        }
    }

    private void EndRecording(SessionRecording session)
    {
        recording = null;
        try { session.CleanUp(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Editor.ReportStatus($"Could not remove the temporary session recording: {session.TemporaryPath}. {ex.Message}");
        }
    }
}
