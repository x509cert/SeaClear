using System.Windows;

namespace DiveClear.App;

public partial class UnsavedEditsWindow : Window
{
    internal UnsavedEditsWindow(string fileName, IReadOnlyList<UnsavedEditChange> changes, bool exiting)
    {
        InitializeComponent();
        MediaName.Text = fileName;
        ChangesList.ItemsSource = changes;
        if (exiting)
            DiscardButton.Content = "Discard and exit";
    }

    private void Discard_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void KeepEditing_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
