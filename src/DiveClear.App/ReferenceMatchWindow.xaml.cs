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
        MatchStrength.PreviewMouseLeftButtonDown += (_, _) => editor.BeginEdit();
        MatchStrength.PreviewMouseLeftButtonUp += (_, _) => editor.EndEdit();
        MatchStrength.LostMouseCapture += (_, _) => editor.EndEdit();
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
    private void Window_Closed(object? sender, EventArgs e)
    {
        editor.EndEdit();
        editor.CancelColorMatch();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Z or Key.Y && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (!e.IsRepeat)
            {
                if (e.Key == Key.Z)
                    editor.UndoEdit();
                else
                    editor.RedoEdit();
            }
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Escape)
            return;
        if (editor.IsMatchingColor)
            editor.CancelColorMatch();
        else
            Close();
        e.Handled = true;
    }
}
