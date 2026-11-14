using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace DiveClear.App;

public partial class AdjustmentControl : UserControl
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(AdjustmentControl), new PropertyMetadata(""));
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(AdjustmentControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (sender, _) => ((AdjustmentControl)sender).numericEdited = false));
    public static readonly DependencyProperty ValueTextProperty = DependencyProperty.Register(
        nameof(ValueText), typeof(string), typeof(AdjustmentControl), new PropertyMetadata(null));
    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(AdjustmentControl), new PropertyMetadata(0.0));
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(AdjustmentControl), new PropertyMetadata(100.0));
    public static readonly DependencyProperty StepProperty = DependencyProperty.Register(
        nameof(Step), typeof(double), typeof(AdjustmentControl), new PropertyMetadata(1.0));
    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(
        nameof(IsCompact), typeof(bool), typeof(AdjustmentControl), new PropertyMetadata(false));
    public static readonly DependencyProperty CompactLabelProperty = DependencyProperty.Register(
        nameof(CompactLabel), typeof(string), typeof(AdjustmentControl), new PropertyMetadata(""));
    public static readonly DependencyProperty CompactLabelWidthProperty = DependencyProperty.Register(
        nameof(CompactLabelWidth), typeof(double), typeof(AdjustmentControl), new PropertyMetadata(16.0));
    public static readonly DependencyProperty FineControlProperty = DependencyProperty.Register(
        nameof(FineControl), typeof(bool), typeof(AdjustmentControl), new PropertyMetadata(false));
    public static readonly DependencyProperty NeutralValueProperty = DependencyProperty.Register(
        nameof(NeutralValue), typeof(double), typeof(AdjustmentControl), new PropertyMetadata(0.0));
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public string? ValueText { get => (string?)GetValue(ValueTextProperty); set => SetValue(ValueTextProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double Step { get => (double)GetValue(StepProperty); set => SetValue(StepProperty, value); }
    public bool IsCompact { get => (bool)GetValue(IsCompactProperty); set => SetValue(IsCompactProperty, value); }
    public string CompactLabel { get => (string)GetValue(CompactLabelProperty); set => SetValue(CompactLabelProperty, value); }
    public double CompactLabelWidth { get => (double)GetValue(CompactLabelWidthProperty); set => SetValue(CompactLabelWidthProperty, value); }
    public bool FineControl { get => (bool)GetValue(FineControlProperty); set => SetValue(FineControlProperty, value); }
    public double NeutralValue { get => (double)GetValue(NeutralValueProperty); set => SetValue(NeutralValueProperty, value); }
    public event EventHandler? NeutralReset;
    private Point? dragStart;
    private bool numericEdited;

    public AdjustmentControl()
    {
        InitializeComponent();
        NumericValue.PreviewTextInput += (_, _) => numericEdited = true;
        DataObject.AddPastingHandler(NumericValue, (_, _) => numericEdited = true);
    }

    internal void ResetToNeutral()
    {
        if (!IsEnabled)
            return;
        if (NeutralReset is not null)
            NeutralReset(this, EventArgs.Empty);
        else
            SetCurrentValue(ValueProperty, Math.Clamp(NeutralValue, Minimum, Maximum));
    }

    internal void ApplyStepDelta(double delta, bool fine)
        => SetCurrentValue(ValueProperty, Math.Clamp(Value + delta * (fine ? Step : 1), Minimum, Maximum));

    internal void ApplyDragDelta(double delta, bool fine)
    {
        if (fine)
            ApplyStepDelta(delta, true);
        else if (ValueSlider.Template.FindName("PART_Track", ValueSlider) is Track track)
            SetCurrentValue(ValueProperty, Math.Clamp(Value + track.ValueFromDistance(delta, 0), Minimum, Maximum));
    }

    private void Slider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!FineControl)
            return;
        e.Handled = true;
        ValueSlider.Focus();
        if (e.ClickCount == 2)
        {
            ResetToNeutral();
            return;
        }
        bool onThumb = false;
        for (var parent = e.OriginalSource as DependencyObject; parent is not null && parent != ValueSlider;
            parent = VisualTreeHelper.GetParent(parent))
            if (parent is Thumb)
                onThumb = true;
        if (!onThumb && ValueSlider.Template.FindName("PART_Track", ValueSlider) is Track track)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                double center = track.Thumb.TranslatePoint(new Point(track.Thumb.ActualWidth / 2, 0), ValueSlider).X;
                ApplyStepDelta(e.GetPosition(ValueSlider).X < center ? -1 : 1, true);
            }
            else
                SetCurrentValue(ValueProperty, Math.Clamp(track.ValueFromPoint(e.GetPosition(track)), Minimum, Maximum));
        }
        dragStart = e.GetPosition(this);
        ValueSlider.CaptureMouse();
    }

    private void Slider_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed)
            return;
        Point current = e.GetPosition(this);
        ApplyDragDelta(current.X - start.X, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        dragStart = current;
        e.Handled = true;
    }

    private void Slider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (dragStart is null)
            return;
        dragStart = null;
        ValueSlider.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void Slider_LostMouseCapture(object sender, MouseEventArgs e) => dragStart = null;

    private void Slider_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!FineControl || e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down))
            return;
        ApplyStepDelta(e.Key is Key.Left or Key.Down ? -1 : 1, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        e.Handled = true;
    }

    private void NumericValue_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Back or Key.Delete or Key.Space
            || e.Key == Key.X && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            numericEdited = true;
        if (e.Key != Key.Enter)
            return;
        CommitNumericValue();
        e.Handled = true;
    }

    private void NumericValue_PreviewLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (numericEdited)
            CommitNumericValue();
    }

    internal bool CommitNumericValue()
    {
        double value = 0;
        bool valid = IsEnabled && double.TryParse(NumericValue.Text, NumberStyles.Float,
            NumericValue.Language.GetEquivalentCulture(), out value)
            && double.IsFinite(value) && value >= Minimum && value <= Maximum;
        if (valid)
            SetCurrentValue(ValueProperty, value);
        numericEdited = false;
        NumericValue.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        return valid;
    }

    internal void CancelNumericEdit()
    {
        numericEdited = false;
        NumericValue.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
    }
}
