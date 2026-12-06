using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using DiveClear.App;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task RunWorkspaceTests()
    {
        await TestAsync("Workspace remembers adjustment and scope expansion without changing edits or calculating hidden scopes", async () =>
        {
            string path = Path.Combine(TemporaryDirectory, "workspace.json");
            string photo = CreateFixture("workspace-photo.png", 80, 60);
            var window = new MainWindow { WorkspaceStore = new(path) };
            try
            {
                window.ApplyStartupLayout();
                await ShowLinkedRgbWindowAsync(window);
                await window.Editor.LoadAsync(photo);
                var gains = (Border)window.FindName("RgbGainGroup");
                var advanced = (GroupBox)window.FindName("AdvancedAdjustmentsGroup");
                var advancedToggle = (ToggleButton)advanced.Header;
                var advancedContent = (StackPanel)advanced.Content;
                var gainToggle = (ToggleButton)window.FindName("RgbGainToggle");
                Check(gainToggle.IsVisible && gainToggle.IsChecked == false && !window.RgbGainContent.IsVisible
                    && advancedToggle.IsVisible && advancedToggle.IsChecked == false && !advancedContent.IsVisible
                    && ((ToggleButton)window.FindName("QuickAdjustmentsToggle")).IsChecked == false
                    && gains.TranslatePoint(new Point(0, gains.ActualHeight), window).Y <= advanced.TranslatePoint(new Point(), window).Y
                    && window.PickNeutralButton.IsVisible && window.AutoRgbButton.IsVisible,
                    "Gain and Advanced should start collapsed with both RGB tools visible.");
                window.Editor.ScopeIndex = 1;
                await WaitForPreview(window.Editor);
                gainToggle.IsChecked = true;
                advancedToggle.IsChecked = true;
                ((ToggleButton)window.FindName("ColorCorrectionToggle")).IsChecked = true;
                var correction = window.Editor.CurrentCorrection;
                advancedToggle.IsChecked = false;
                Check(gains.IsVisible && advancedToggle.IsVisible && !advancedContent.IsVisible,
                    "Collapsing Advanced hid the gain controls or left advanced sections visible.");
                advancedToggle.IsChecked = true;
                Check(((FrameworkElement)window.FindName("ColorCorrectionContent")).IsVisible
                    && !((FrameworkElement)window.FindName("QuickAdjustmentsContent")).IsVisible
                    && window.Editor.CurrentCorrection == correction,
                    "Toggling Advanced changed the edits or the individual section states.");
                ((ToggleButton)window.FindName("ScopeVisibilityToggle")).IsChecked = false;
                window.UpdateLayout();
                int calculations = window.Editor.HistogramCalculations;
                window.Editor.Warmth = 17;
                await WaitForPreview(window.Editor);
                Check(!window.Editor.ScopesVisible && window.Editor.HistogramCalculations == calculations
                    && !((FrameworkElement)window.FindName("ScopeContent")).IsVisible,
                    "Collapsing scopes did not stop hidden work.");
                var saved = new WorkspaceSettingsStore(path).Load();
                Check(saved.AdvancedExpanded && !saved.QuickExpanded && saved.RecoveryExpanded && !saved.ScopesExpanded && window.Editor.Warmth == 17,
                    "Workspace saving changed an edit or did not persist the layout.");
            }
            finally { window.Close(); }
            var restored = new MainWindow { WorkspaceStore = new(path) };
            try
            {
                restored.ApplyStartupLayout();
                Check(restored.RgbGainToggle.IsChecked == true && restored.AdvancedAdjustmentsToggle.IsChecked == true
                    && ((ToggleButton)restored.FindName("QuickAdjustmentsToggle")).IsChecked == false
                    && ((ToggleButton)restored.FindName("ColorCorrectionToggle")).IsChecked == true
                    && ((ToggleButton)restored.FindName("ScopeVisibilityToggle")).IsChecked == false,
                    "A new editor did not restore the saved layout.");
            }
            finally { restored.Close(); }
        });
        await TestAsync("Named comparison views and temporary original preserve edits, and reset requires confirmation", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                await window.Editor.LoadAsync(CreateFixture("workspace-compare.png", 80, 60));
                var editor = window.Editor;
                editor.Exposure = 1;
                var correction = editor.CurrentCorrection;
                window.PreviewViewPicker.SelectedItem = window.OriginalViewItem;
                Check(editor.ShowOriginal && !editor.IsSplit, "Original did not select the original view.");
                window.PreviewViewPicker.SelectedItem = window.EditedViewItem;
                Check(!editor.ShowOriginal && !editor.IsSplit, "Edited did not select the edited view.");
                editor.Comparison = ComparisonMode.Vertical;
                window.BeginOriginalHold();
                window.BeginOriginalHold();
                Check(editor.ShowOriginal && !editor.IsSplit, "Holding original did not temporarily switch views.");
                window.EndOriginalHold();
                window.EndOriginalHold();
                Check(editor.IsVerticalSplit && !editor.ShowOriginal && editor.CurrentCorrection == correction,
                    "Releasing original lost the previous view or changed corrections.");
                editor.RotateRight();
                var reset = FindVisuals<Button>(window).Single(button =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(button) == "ResetCorrection");
                window.ConfirmResetAllEdits = () => false;
                reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(editor.CurrentCorrection == correction && editor.RotationDegrees == 90, "Canceling Reset discarded edits.");
                window.ConfirmResetAllEdits = () => true;
                reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(editor.RotationDegrees == 0 && editor.Exposure == 0, "Confirmed Reset did not clear edits.");
                editor.UndoEdit();
                Check(editor.CurrentCorrection == correction && editor.RotationDegrees == 90, "Undo could not recover Reset.");
            }
            finally { window.Close(); }
        });
        await TestAsync("Split slider reveals matching image locations and keeps the divider on the rotated photo", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var editor = window.Editor;
                await editor.LoadAsync(CreateFixture("workspace-split.png", 180, 100));
                Check(window.PreviewViewPicker.SelectedItem == window.SideBySideViewItem, "The picker did not reflect the opening view.");
                window.PreviewViewPicker.SelectedItem = window.SplitSliderViewItem;
                window.UpdateLayout();
                var surface = window.ComparisonSurface;
                var slider = window.SplitPosition;
                var track = (Track)slider.Template.FindName("PART_Track", slider);
                void CheckDivider(double fraction)
                {
                    window.UpdateLayout();
                    Rect Bounds(FrameworkElement element) =>
                        element.TransformToAncestor(surface).TransformBounds(new Rect(element.RenderSize));
                    var frame = Bounds(window.OriginalPreviewImage);
                    var edited = Bounds(window.EditedPreviewImage);
                    var handle = Bounds(track.Thumb);
                    double x = frame.Left + fraction * frame.Width, y = frame.Top + frame.Height / 2;
                    Check(Math.Abs(edited.Left - frame.Left) < 1 && Math.Abs(edited.Width - frame.Width) < 1
                        && Math.Abs(handle.Left + handle.Width / 2 - x) < 1 && Math.Abs(handle.Height - frame.Height) < 1,
                        "The divider did not follow the shared image bounds.");
                    if (fraction > 0)
                        Check(ReferenceEquals(surface.InputHitTest(new Point((frame.Left + x) / 2, y)), window.OriginalPreviewImage),
                            "The left portion did not show an inspectable original.");
                    if (fraction < 1)
                        Check(ReferenceEquals(surface.InputHitTest(new Point((frame.Right + x) / 2, y)), window.EditedPreviewImage),
                            "The right portion did not show an inspectable edit.");
                }
                void Drag(double distance) => track.Thumb.RaiseEvent(new DragDeltaEventArgs(distance, 0)
                { RoutedEvent = Thumb.DragDeltaEvent });

                Check(editor.IsSliderSplit && slider.IsVisible && !editor.CanUndoEdit, "Split slider was not a preview-only choice.");
                CheckDivider(0.5);
                Drag((track.ActualWidth - track.Thumb.ActualWidth) / 4);
                CheckDivider(0.75);
                window.BeginOriginalHold();
                window.UpdateLayout();
                Check(!slider.IsVisible && window.EditedPane.Clip is null && window.PreviewViewPicker.SelectedItem == window.OriginalViewItem,
                    "Holding original did not update the picker or remove clipping.");
                window.EndOriginalHold();
                Check(window.PreviewViewPicker.SelectedItem == window.SplitSliderViewItem, "Releasing original did not restore the picker.");
                CheckDivider(0.75);
                Drag(-2 * track.ActualWidth);
                CheckDivider(0);
                Drag(2 * track.ActualWidth);
                CheckDivider(1);
                Check(!editor.CanUndoEdit, "Moving the divider created an edit.");
                slider.Value = 0.25;
                editor.RotateRight();
                window.Width = window.MinWidth;
                CheckDivider(0.25);
                editor.Comparison = ComparisonMode.Vertical;
                window.UpdateLayout();
                Check(!slider.IsVisible && window.OriginalPane.Clip is null && window.EditedPane.Clip is null
                    && Grid.GetColumn(window.EditedPane) == 1, "Side by side retained slider clipping.");
            }
            finally { window.Close(); }
        });
        await TestAsync("Adjustment slider gestures form one undo action and panel tools remain reachable in their menu", async () =>
        {
            var window = new MainWindow();
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                await window.Editor.LoadAsync(CreateFixture("workspace-gesture.png", 80, 60));
                var editor = window.Editor;
                var warmth = FindVisuals<AdjustmentControl>(window).Single(control => control.Label == "Warmth");
                var slider = FindVisuals<Slider>(warmth).Single();
                slider.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Mouse.PreviewMouseDownEvent });
                slider.Value = 10;
                slider.Value = 25;
                slider.Value = 40;
                slider.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Mouse.PreviewMouseUpEvent });
                editor.UndoEdit();
                Check(editor.Warmth == 0 && !editor.CanUndoEdit, "A slider gesture took more than one Undo.");
                editor.RedoEdit();
                Check(editor.Warmth == 40, "Redo did not recover the complete slider gesture.");
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                window.UpdateLayout();
                var preview = (Border)window.FindName("PreviewSurface");
                var previewBounds = preview.TransformToAncestor(window).TransformBounds(new Rect(preview.RenderSize));
                foreach (var button in new Control[] { window.PreviewViewPicker, window.HoldOriginalButton }
                    .Concat(((WrapPanel)window.FindName("ReviewControls")).Children.OfType<Button>()))
                {
                    if (!button.IsVisible)
                        continue;
                    var bounds = button.TransformToAncestor(window).TransformBounds(new Rect(button.RenderSize));
                    Check(bounds.Left >= previewBounds.Left && bounds.Right <= previewBounds.Right && bounds.Bottom <= window.ActualHeight
                        && preview.ActualHeight >= 120,
                        "A comparison/review action or the preview is clipped at minimum size.");
                }
                ((ToggleButton)window.FindName("PanelToolsButton")).IsChecked = true;
                await Task.Delay(30);
                window.UpdateLayout();
                var toggle = (Button)window.FindName("ToggleAdjustmentsButton");
                Check(toggle.IsVisible && toggle.IsEnabled, "Panel tools are not accessible at minimum size.");
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                Check(!((Border)window.FindName("AdjustmentsHost")).IsVisible && Equals(toggle.Content, "Show"),
                    "The panel menu could not hide and offer to restore adjustments.");
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(((Border)window.FindName("AdjustmentsHost")).IsVisible && editor.Warmth == 40,
                    "Restoring adjustments lost the editing state.");
                ((ToggleButton)window.FindName("PanelToolsButton")).IsChecked = false;
            }
            finally { window.Close(); }
        });
    }
}
