using System.Windows;

namespace DiveClear.App;

public partial class ExportCompletedWindow : Window
{
    internal ExportCompletedWindow(string path)
    {
        InitializeComponent();
        SavedPath.Text = path;
    }

    private void Archive_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
