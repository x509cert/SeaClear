using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DiveClear.App;

public partial class App : Application
{
    private void Application_Startup(object sender, StartupEventArgs e)
    {
        var window = new MainWindow();
        window.ApplyStartupLayout();
        window.Show();
    }

    private void SliderThumb_PreviewMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        for (DependencyObject? parent = (DependencyObject)sender; parent != null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not Slider slider)
                continue;

            if (slider.IsEnabled)
            {
                AdjustmentControl? adjustment = null;
                for (DependencyObject? owner = slider; owner != null; owner = VisualTreeHelper.GetParent(owner))
                    if (owner is AdjustmentControl control)
                    {
                        adjustment = control;
                        break;
                    }
                if (adjustment is not null)
                    adjustment.ResetToNeutral();
                else
                    slider.SetCurrentValue(Slider.ValueProperty, 0.0);
                e.Handled = true;
            }
            return;
        }
    }
}
