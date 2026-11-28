using System.IO;
using System.Windows;
using System.Windows.Input;

namespace DiveClear.App;

/// <summary>Asks where a photo or video still was taken, builds the fish-identification prompt, and copies it.</summary>
public partial class IdentifyWindow : Window
{
    public IdentifyWindow() => InitializeComponent();

    /// <summary>The location typed last in this session, offered again for the next still from the same dive.</summary>
    internal static string LastLocation { get; set; } = "";

    internal IdentifyStill? Still { get; private set; }
    internal IdentifyPrompt? Prompt { get; private set; }
    internal string? TemplatePath { get; set; }

    internal event Action<IdentifyPrompt, string?>? PromptBuilt;
    internal event Action<string>? PromptFailed;

    internal void ShowStill(IdentifyStill still)
    {
        ArgumentNullException.ThrowIfNull(still);
        Still = still;
        Prompt = null;
        Title = $"SeaClear | Identify | {still.FileName}";
        IdentifyTitle.Text = $"Identify fish in {still.FileName}";
        StillDescription.Text = still.IsVideo
            ? $"Video still at {LlmPromptBuilder.Clock(still.VideoSeconds!.Value)}, with your corrections. Taken: {still.CaptureDate}."
            : $"Edited photo, as shown in SeaClear. Taken: {still.CaptureDate}.";
        StillPreview.Source = still.Image;
        PromptText.Text = "";
        CopyStatus.Text = "Enter the location, then click Build prompt or press Enter.";
        SetCopyEnabled(false);
        LocationText.Text = LastLocation;
        LocationText.SelectAll();
        if (IsLoaded)
            LocationText.Focus();
        else
            Loaded += FocusLocation;
    }

    private void FocusLocation(object? sender, RoutedEventArgs e)
    {
        Loaded -= FocusLocation;
        LocationText.Focus();
    }

    internal void BuildPrompt()
    {
        if (Still is null)
            return;
        LastLocation = LocationText.Text.Trim();
        try
        {
            Prompt = IdentifyPromptBuilder.Build(Still, LocationText.Text, TemplatePath);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Prompt = null;
            PromptText.Text = "";
            SetCopyEnabled(false);
            CopyStatus.Text = $"Could not build the prompt: {ex.Message}";
            PromptFailed?.Invoke(ex.Message);
            return;
        }
        PromptText.Text = Prompt.Markdown.ReplaceLineEndings(Environment.NewLine);
        PromptText.ScrollToHome();
        SetCopyEnabled(true);
        string? error = IdentifyPromptBuilder.Copy(Prompt, LlmPromptParts.All);
        ReportCopy(LlmPromptParts.All, error);
        PromptBuilt?.Invoke(Prompt, error);
    }

    private void SetCopyEnabled(bool enabled)
    {
        CopyAllButton.IsEnabled = enabled;
        CopyTextButton.IsEnabled = enabled;
        CopyImageButton.IsEnabled = enabled;
    }

    private void Copy(LlmPromptParts parts)
    {
        if (Prompt is not null)
            ReportCopy(parts, IdentifyPromptBuilder.Copy(Prompt, parts));
    }

    private void ReportCopy(LlmPromptParts parts, string? error)
    {
        string copied = parts switch
        {
            LlmPromptParts.Text => "Prompt text",
            LlmPromptParts.Image => "Image",
            _ => "Prompt text, formatted prompt, and image"
        };
        CopyStatus.Text = error is null
            ? $"{copied} copied to the clipboard at {DateTime.Now:T}."
            : $"Could not copy to the clipboard: {error} Try again, or select the text and press Ctrl+C.";
    }

    private void Build_Click(object sender, RoutedEventArgs e) => BuildPrompt();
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
