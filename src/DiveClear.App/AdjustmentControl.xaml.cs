using System.Windows;
using System.Windows.Controls;

namespace DiveClear.App;

public partial class AdjustmentControl : UserControl
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(AdjustmentControl), new PropertyMetadata(""));
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(AdjustmentControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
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
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public string? ValueText { get => (string?)GetValue(ValueTextProperty); set => SetValue(ValueTextProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double Step { get => (double)GetValue(StepProperty); set => SetValue(StepProperty, value); }
    public bool IsCompact { get => (bool)GetValue(IsCompactProperty); set => SetValue(IsCompactProperty, value); }
    public string CompactLabel { get => (string)GetValue(CompactLabelProperty); set => SetValue(CompactLabelProperty, value); }
    public double CompactLabelWidth { get => (double)GetValue(CompactLabelWidthProperty); set => SetValue(CompactLabelWidthProperty, value); }

    public AdjustmentControl() => InitializeComponent();
}
