using System.Windows;

namespace DiveClear.App;

public partial class ExportNameWindow : Window
{
    private readonly string requestedPath;
    internal string Destination { get; private set; }
    internal bool ArchiveAndMoveOn => ArchiveAndNext.IsChecked == true;

    internal ExportNameWindow(string requestedPath)
    {
        InitializeComponent();
        this.requestedPath = Destination = requestedPath;
        BaseFileName.Text = ExportFileNames.BaseName(requestedPath);
        Loaded += (_, _) =>
        {
            BaseFileName.Focus();
            BaseFileName.SelectAll();
        };
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try { Destination = ExportFileNames.WithBaseName(requestedPath, BaseFileName.Text); }
        catch (ArgumentException ex)
        {
            NameError.Text = ex.Message;
            BaseFileName.Focus();
            return;
        }
        DialogResult = true;
    }
}
