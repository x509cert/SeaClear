using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DiveClear.Core;

namespace DiveClear.App;

/// <summary>Builds restoration prompts on request, with optional details and LLM or clipboard output.</summary>
public partial class LlmPromptWindow : Window
{
    private readonly LlmConnectionStore store;
    private readonly LlmConnectionService service;
    private LlmConnectionSettings? connection;
    private CancellationTokenSource? requesting;
    private bool loadingConnection;
    private string connectionWarning = "";
    private string currentFileName = "";
    private Func<string, CancellationToken, Task<LlmPromptResult>>? buildPrompt;
    private int previewGeneration;

    public LlmPromptWindow() : this(new LlmConnectionStore(), new LlmConnectionService()) { }

    internal LlmPromptWindow(LlmConnectionStore store, LlmConnectionService service)
    {
        this.store = store;
        this.service = service;
        InitializeComponent();
        ClipboardChoice.IsChecked = true;
        Closed += (_, _) => { previewGeneration++; CancelRequest(); };
    }

    internal LlmPrompt? Prompt { get; private set; }
    internal Task RequestTask { get; private set; } = Task.CompletedTask;
    internal Task PreviewTask { get; private set; } = Task.CompletedTask;

    internal void ShowRequest(string fileName, System.Windows.Media.Imaging.BitmapSource? preview,
        Func<string, CancellationToken, Task<LlmPromptResult>> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        CancelRequest();
        int generation = ++previewGeneration;
        buildPrompt = null;
        DetailsText.Text = "";
        Prompt = null;
        currentFileName = fileName;
        Title = $"SeaClear | Restoration | {fileName}";
        UpdateTitle();
        PromptHeadline.Text = "Add any restoration details, then build the prompt or request advice.";
        CompositePreview.Source = preview;
        CompositePreview.ToolTip = "Current original preview; preparing its RGB parade. Video prompts use the middle of the retained range.";
        RestorationOutlookLabel.Text = "Restoration outlook";
        RestorationOutlookText.Text = "";
        PromptText.Text = "";
        ClearResponse();
        buildPrompt = builder;
        LoadConnection(resetMode: true);
        SetCopyEnabled(false);
        CopyStatus.Text = "The prompt has not been built, copied, or sent. Enter optional details, then choose an action.";
        PreviewTask = preview is null ? Task.CompletedTask : UpdatePreviewAsync(preview, generation);
    }

    private async Task UpdatePreviewAsync(System.Windows.Media.Imaging.BitmapSource image, int generation)
    {
        try
        {
            var preview = await LlmPromptService.RenderPreviewAsync(image);
            if (generation != previewGeneration || Prompt is not null)
                return;
            CompositePreview.Source = preview;
            CompositePreview.ToolTip = "Current original preview and its RGB parade. Video prompts use the middle of the retained range.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            if (generation == previewGeneration && Prompt is null)
                CopyStatus.Text = $"Could not prepare the RGB parade: {ex.Message}";
        }
    }

    internal void ShowPrompt(LlmPromptResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        CancelRequest();
        previewGeneration++;
        buildPrompt = null;
        DisplayPrompt(result.Prompt);
        ClearResponse();
        LoadConnection(resetMode: true);
        CopyStatus.Text = "Prompt ready. Copy it or request restoration advice.";
    }

    private void DisplayPrompt(LlmPrompt prompt)
    {
        Prompt = prompt;
        currentFileName = Prompt.FileName;
        Title = $"SeaClear | Restoration | {Prompt.FileName}";
        UpdateTitle();
        PromptHeadline.Text = Prompt.Headline;
        CompositePreview.Source = Prompt.PreviewComposite ?? Prompt.Composite;
        CompositePreview.ToolTip = "Original preview and RGB parade for this prompt.";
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
        SetCopyEnabled(true);
    }

    private void LoadConnection(bool resetMode = false)
    {
        loadingConnection = true;
        connection = null;
        connectionWarning = "";
        try
        {
            var saved = store.Load();
            if (saved.ConfiguredProviders().Contains(saved.SelectedProvider))
                connection = saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or CryptographicException or FormatException or ArgumentException)
        {
            connectionWarning = "Saved LLM settings could not be loaded. ";
        }
        if (connection is null)
            ClipboardChoice.IsChecked = true;
        else if (resetMode)
            UseLlmChoice.IsChecked = true;
        loadingConnection = false;
        SetPending(false);
        UpdateMode();
    }

    private void UpdateMode()
    {
        bool use = connection is not null && UseLlmChoice.IsChecked == true;
        UpdateTitle();
        RequestButton.Content = use ? "Get Restoration Advice" : "Build prompt";
        RequestButton.ToolTip = use ? "Send the complete restoration prompt and image/parade to this model (Enter)"
            : "Build and copy the complete prompt and images with your details, without calling an LLM (Enter)";
        ResponseLabel.Visibility = ResponsePanel.Visibility = use ? Visibility.Visible : Visibility.Collapsed;
        var copyVisibility = use ? Visibility.Collapsed : Visibility.Visible;
        CopyAllButton.Visibility = CopyTextButton.Visibility = CopyImageButton.Visibility = copyVisibility;
        ResponseRow.Height = use ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        PromptRow.Height = use ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        PromptText.Height = use ? 130 : double.NaN;
        PromptAdvice.Text = connectionWarning + (use
            ? $"API charges may apply. Sends the full prompt, original image, and RGB parade to {connection!.SelectedProvider}, model {connection.Profile(connection.SelectedProvider).Model}, "
                + $"at {connection.Profile(connection.SelectedProvider).Uri}. Click Get Restoration Advice to send; advice is not applied automatically. Change the provider or model in Configure LLM."
            : "Paste into Claude, ChatGPT, Copilot, or another image-capable AI chat. No API request is made. "
                + "If the images do not appear, use Copy Prompt (Text only) and Copy Prompt (Image) separately.");
    }

    private void UpdateTitle()
    {
        if (currentFileName.Length == 0)
            return;
        bool use = connection is not null && UseLlmChoice.IsChecked == true;
        PromptTitle.Text = use
            ? $"Restoration advice for {currentFileName} using {connection!.Profile(connection.SelectedProvider).Model}"
            : $"Restoration advice for {currentFileName}";
    }

    private void SetPending(bool pending)
    {
        UseLlmChoice.IsEnabled = !pending && connection is not null;
        ClipboardChoice.IsEnabled = RequestButton.IsEnabled = !pending;
        DetailsText.IsEnabled = !pending && buildPrompt is not null;
        CancelRequestButton.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        WaitingProgress.IsIndeterminate = pending;
        WaitingProgress.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Request_Click(object sender, RoutedEventArgs e)
    {
        RequestTask = RequestAsync();
        await RequestTask;
    }

    private async Task RequestAsync()
    {
        if (requesting is not null || (buildPrompt is null && Prompt is null))
            return;
        LoadConnection();
        bool send = connection is not null && UseLlmChoice.IsChecked == true;
        var selectedConnection = connection;
        var builder = buildPrompt;
        string details = DetailsText.Text.Trim();
        using var cancellation = new CancellationTokenSource();
        requesting = cancellation;
        SetPending(true);
        ClearResponse();
        try
        {
            if (builder is not null)
            {
                SetCopyEnabled(false);
                CopyStatus.Text = "Building restoration prompt...";
                var result = await builder(details, cancellation.Token);
                if (!ReferenceEquals(requesting, cancellation))
                    return;
                cancellation.Token.ThrowIfCancellationRequested();
                DisplayPrompt(result.Prompt);
            }
            if (!send)
            {
                Copy(LlmPromptParts.All);
                return;
            }
            var provider = selectedConnection!.SelectedProvider;
            CopyStatus.Text = $"Waiting for {provider} to provide restoration advice...";
            string response = await service.RestoreAsync(provider, selectedConnection.Profile(provider), Prompt!, cancellation.Token);
            if (!ReferenceEquals(requesting, cancellation))
                return;
            cancellation.Token.ThrowIfCancellationRequested();
            ResponseText.Text = response;
            ResponseView.Document = MarineLifeResponse.CreateDocument(response);
            RawResponseChoice.IsEnabled = true;
            UpdateResponseView();
            ResponseView.ScrollToHome();
            CopyStatus.Text = $"Restoration advice received from {provider}. No settings have been changed.";
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(requesting, cancellation))
                CopyStatus.Text = "Restoration request canceled.";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException
            or ArgumentException or TimeoutException)
        {
            if (ReferenceEquals(requesting, cancellation))
                CopyStatus.Text = ex is HttpRequestException ? "Could not reach the API. Check the URI, network, and TLS certificate."
                    : ex is JsonException ? "The API returned invalid JSON. Check the endpoint." : ex.Message;
        }
        finally
        {
            if (ReferenceEquals(requesting, cancellation))
            {
                requesting = null;
                SetPending(false);
                SetCopyEnabled(Prompt is not null);
            }
        }
    }

    private void CancelRequest()
    {
        var pending = requesting;
        requesting = null;
        SetPending(false);
        pending?.Cancel();
    }

    private void Mode_Changed(object sender, RoutedEventArgs e)
    {
        if (!loadingConnection)
            UpdateMode();
    }
    private void CancelRequest_Click(object sender, RoutedEventArgs e) => requesting?.Cancel();

    private void Details_Changed(object sender, TextChangedEventArgs e)
    {
        if (buildPrompt is null)
            return;
        Prompt = null;
        PromptText.Text = "";
        ClearResponse();
        SetCopyEnabled(false);
        CopyStatus.Text = "Details changed. Build the prompt again before copying or requesting advice.";
    }

    private void SetCopyEnabled(bool enabled) =>
        CopyAllButton.IsEnabled = CopyTextButton.IsEnabled = CopyImageButton.IsEnabled = enabled;

    private void ClearResponse()
    {
        ResponseText.Text = "";
        ResponseView.Document = MarineLifeResponse.CreateDocument("");
        RawResponseChoice.IsChecked = false;
        RawResponseChoice.IsEnabled = false;
        UpdateResponseView();
    }

    private void UpdateResponseView()
    {
        bool raw = RawResponseChoice.IsChecked == true;
        ResponseText.Visibility = raw ? Visibility.Visible : Visibility.Collapsed;
        ResponseView.Visibility = raw ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RawResponse_Changed(object sender, RoutedEventArgs e) => UpdateResponseView();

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
