using System.Windows;
using System.Windows.Input;

namespace DiveClear.App;

public partial class ReferenceMatchWindow : Window
{
    private readonly EditorViewModel editor;
    internal Task Operation { get; private set; } = Task.CompletedTask;

    public ReferenceMatchWindow(EditorViewModel editor)
    {
        this.editor = editor;
        InitializeComponent();
        DataContext = editor;
    }

    private async void CaptureReference_Click(object sender, RoutedEventArgs e)
    {
        Operation = editor.CaptureColorReferenceAsync();
        await Operation;
    }

    private async void MatchClip_Click(object sender, RoutedEventArgs e)
    {
        Operation = editor.MatchColorReferenceAsync();
        await Operation;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => editor.CancelColorMatch();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Window_Closed(object? sender, EventArgs e) => editor.CancelColorMatch();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;
        if (editor.IsMatchingColor)
            editor.CancelColorMatch();
        else
            Close();
        e.Handled = true;
    }
}
