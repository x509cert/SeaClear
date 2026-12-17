using System.Windows;

namespace DiveClear.App;

public partial class ResetEditsWindow : Window
{
    internal ResetEditsWindow(string fileName, bool isVideo)
    {
        InitializeComponent();
        MediaName.Text = fileName;
        ResetDescription.Text = isVideo
            ? "This removes all corrections and keyframes, resets rotation, and restores the full video range."
            : "This removes all corrections and resets rotation.";
    }

    private void Reset_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void KeepEditing_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
