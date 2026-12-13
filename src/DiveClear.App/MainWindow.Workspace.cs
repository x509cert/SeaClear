using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace DiveClear.App;

public partial class MainWindow
{
    private WorkspaceSettingsStore workspaceStore = new();
    private bool persistWorkspace = App.IsInteractive;
    internal WorkspaceSettingsStore WorkspaceStore
    {
        get => workspaceStore;
        set { workspaceStore = value; persistWorkspace = true; }
    }
    private bool workspaceReady;
    private bool applyingWorkspace;
    internal Func<bool>? ConfirmResetAllEdits { get; set; }

    // Remembered between sessions. Advanced always opens collapsed, though the sections inside it keep their states.
    private ToggleButton[] WorkspaceSections =>
        [QuickAdjustmentsToggle, ColorCorrectionToggle, RgbGainToggle, RgbLuminosityToggle, ScopeVisibilityToggle];

    private void InitializeWorkspace()
    {
        foreach (var section in WorkspaceSections.Append(AdvancedAdjustmentsToggle))
        {
            section.Checked += Workspace_Changed;
            section.Unchecked += Workspace_Changed;
        }
        AdjustmentsPanel.AddHandler(PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler(AdjustmentEdit_Down), true);
        AdjustmentsPanel.AddHandler(PreviewMouseLeftButtonUpEvent,
            new MouseButtonEventHandler(AdjustmentEdit_Up), true);
        AdjustmentsPanel.AddHandler(LostMouseCaptureEvent,
            new MouseEventHandler(AdjustmentEdit_LostCapture), true);
        if (App.IsInteractive)
            ConfirmResetAllEdits = () => MessageBox.Show(this,
                "Remove all corrections and keyframes, restore rotation, and restore the full video range?\n\nThe original file stays unchanged. Undo edit can recover these edits.",
                "Reset all edits", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private void LoadWorkspace()
    {
        var saved = persistWorkspace ? WorkspaceStore.Load() : new WorkspaceSettings();
        applyingWorkspace = true;
        var sections = WorkspaceSections;
        bool[] values = [saved.QuickExpanded, saved.RecoveryExpanded, saved.GainExpanded, saved.LuminosityExpanded, saved.ScopesExpanded];
        for (int i = 0; i < sections.Length; i++)
            sections[i].IsChecked = values[i];
        AdvancedAdjustmentsToggle.IsChecked = false;
        applyingWorkspace = false;
        workspaceReady = true;
        UpdateFullscreenCoverage();
    }

    private void Workspace_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized)
            return;
        UpdateFullscreenCoverage();
        if (!workspaceReady || applyingWorkspace || !persistWorkspace)
            return;
        try
        {
            WorkspaceStore.Save(new(QuickAdjustmentsToggle.IsChecked == true, ColorCorrectionToggle.IsChecked == true,
                RgbGainToggle.IsChecked == true, RgbLuminosityToggle.IsChecked == true, ScopeVisibilityToggle.IsChecked == true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Editor.ReportStatus("Could not save the workspace layout. Your edits are unchanged.");
        }
    }

    private static bool IsAdjustmentSlider(object source)
    {
        for (var element = source as DependencyObject; element is not null; element = element is System.Windows.Media.Visual
            ? System.Windows.Media.VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
            if (element is Slider)
                return true;
        return false;
    }

    private void AdjustmentEdit_Down(object sender, MouseButtonEventArgs e)
    {
        if (IsAdjustmentSlider(e.OriginalSource))
            Editor.BeginEdit();
    }

    private void AdjustmentEdit_Up(object sender, MouseButtonEventArgs e) => Editor.EndEdit();
    private void AdjustmentEdit_LostCapture(object sender, MouseEventArgs e) => Editor.EndEdit();
    private void UndoEdit_Click(object sender, RoutedEventArgs e)
    {
        CancelFocusedNumericEdit();
        Editor.UndoEdit();
    }

    private void RedoEdit_Click(object sender, RoutedEventArgs e)
    {
        CancelFocusedNumericEdit();
        Editor.RedoEdit();
    }

    private void RestoreStarting_Click(object sender, RoutedEventArgs e) => RestoreLoadedCorrection();
    private async void QuickSave_Click(object sender, RoutedEventArgs e) => await QuickSaveAsync();
}
