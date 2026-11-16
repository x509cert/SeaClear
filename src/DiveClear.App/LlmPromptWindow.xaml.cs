using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using DiveClear.Core;

namespace DiveClear.App;

/// <summary>Shows the last gathered LLM prompt and copies all of it, or only its text or images, again.</summary>
public partial class LlmPromptWindow : Window
{
    public LlmPromptWindow() => InitializeComponent();

    internal LlmPrompt? Prompt { get; private set; }

    internal void ShowPrompt(LlmPromptResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        Prompt = result.Prompt;
        Title = $"SeaClear | AI prompt | {Prompt.FileName}";
        PromptTitle.Text = $"AI prompt for {Prompt.FileName}";
        PromptHeadline.Text = Prompt.Headline;
        CompositePreview.Source = Prompt.Composite;
        string potential = Prompt.Outlook.Verdict switch
        {
            RestorationVerdict.Good => "Good",
            RestorationVerdict.Fair => "Fair",
            RestorationVerdict.Poor => "Poor",
            _ => "Very poor"
        };
        RestorationOutlookLabel.Text = $"Restoration Outlook - {potential} ({Prompt.Outlook.Likelihood}%)";
        RestorationOutlookLabel.Foreground = (Brush)FindResource(Prompt.Outlook.Likelihood switch
        {
            >= 75 => "GoodOutlookBrush",
            <= 33 => "LowOutlookBrush",
            _ => "MiddleOutlookBrush"
        });
        RestorationOutlookText.Text = Prompt.RestorationSummary.ReplaceLineEndings(Environment.NewLine);
        RestorationOutlookText.ScrollToHome();
        PromptText.Text = Prompt.Markdown.ReplaceLineEndings(Environment.NewLine);
        PromptText.ScrollToHome();
        ReportCopy(LlmPromptParts.All, result.CopyError);
    }

    private void Copy(LlmPromptParts parts)
    {
        if (Prompt is not null)
            ReportCopy(parts, LlmPromptClipboard.Copy(Prompt, parts));
    }

    private void ReportCopy(LlmPromptParts parts, string? error)
    {
        string copied = parts switch
        {
            LlmPromptParts.Text => "Prompt text",
            LlmPromptParts.Image => "Images A + B",
            _ => "Prompt text, formatted prompt, and images A + B"
        };
        CopyStatus.Text = error is null
            ? $"{copied} copied to the clipboard at {DateTime.Now:T}."
            : $"Could not copy to the clipboard: {error} Try again, or select the text and press Ctrl+C.";
    }

    private void CopyAll_Click(object sender, RoutedEventArgs e) => Copy(LlmPromptParts.All);
    private void CopyText_Click(object sender, RoutedEventArgs e) => Copy(LlmPromptParts.Text);
    private void CopyImage_Click(object sender, RoutedEventArgs e) => Copy(LlmPromptParts.Image);
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
