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

/// <summary>Shows the last gathered LLM prompt and copies all of it, or only its text or images, again.</summary>
public partial class LlmPromptWindow : Window
{
    private readonly LlmConnectionStore store;
    private readonly LlmConnectionService service;
    private LlmConnectionSettings? connection;
    private CancellationTokenSource? requesting;
    private bool loadingConnection;
    private string connectionWarning = "";

    public LlmPromptWindow() : this(new LlmConnectionStore(), new LlmConnectionService()) { }

    internal LlmPromptWindow(LlmConnectionStore store, LlmConnectionService service)
    {
        this.store = store;
        this.service = service;
        InitializeComponent();
        ClipboardChoice.IsChecked = true;
        Closed += (_, _) => CancelRequest();
    }

    internal LlmPrompt? Prompt { get; private set; }
    internal Task RequestTask { get; private set; } = Task.CompletedTask;

    internal void ShowPrompt(LlmPromptResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        CancelRequest();
        Prompt = result.Prompt;
        Title = $"SeaClear | Restoration | {Prompt.FileName}";
        PromptTitle.Text = $"Restoration for {Prompt.FileName}";
        PromptHeadline.Text = Prompt.Headline;
        CompositePreview.Source = Prompt.PreviewComposite ?? Prompt.Composite;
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
        ClearResponse();
        LoadConnection();
        ReportCopy(LlmPromptParts.All, result.CopyError);
    }

    private void LoadConnection()
    {
        var previous = ProviderChoice.SelectedValue;
        loadingConnection = true;
        connection = null;
        connectionWarning = "";
        try
        {
            var saved = store.Load();
            var providers = saved.RequestProviders();
            ProviderChoice.ItemsSource = providers.Select(provider =>
                new KeyValuePair<LlmProvider, string>(provider, $"{provider} - {saved.Profile(provider).Model}")).ToArray();
            ProviderChoice.SelectedValue = previous is LlmProvider provider && providers.Contains(provider) ? provider
                : providers.Contains(saved.SelectedProvider) ? saved.SelectedProvider : providers.Cast<object>().FirstOrDefault();
            if (providers.Length > 0)
                connection = saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or CryptographicException or FormatException or ArgumentException)
        {
            ProviderChoice.ItemsSource = null;
            connectionWarning = "Saved LLM settings could not be loaded. ";
        }
        if (connection is null)
            ClipboardChoice.IsChecked = true;
        loadingConnection = false;
        SetPending(false);
        UpdateMode();
    }

    private void UpdateMode()
    {
        bool use = connection is not null && UseLlmChoice.IsChecked == true;
        PromptDetails.IsExpanded = !use;
        ProviderPanel.Visibility = use && ProviderChoice.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        RequestButton.Content = use ? "Ask LLM" : "Copy prompt";
        RequestButton.ToolTip = use ? "Send the complete restoration prompt and image/parade to this model (Enter)"
            : "Copy the complete prompt and images without calling an LLM (Enter)";
        ResponseLabel.Visibility = ResponsePanel.Visibility = use ? Visibility.Visible : Visibility.Collapsed;
        ResponseRow.Height = use ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        PromptRow.Height = use ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        PromptText.Height = use ? 130 : double.NaN;
        PromptAdvice.Text = connectionWarning + (use
            ? $"API charges may apply. Sends the full prompt, original image, and RGB parade to {ProviderChoice.SelectedValue}, model {connection!.Profile((LlmProvider)ProviderChoice.SelectedValue).Model}, "
                + $"at {connection.Profile((LlmProvider)ProviderChoice.SelectedValue).Uri}. Click Ask LLM to send; advice is not applied automatically."
            : "Paste into Claude, ChatGPT, Copilot, or another image-capable AI chat. No API request is made. "
                + "If the images do not appear, use Copy Prompt (Text only) and Copy Prompt (Image) separately.");
    }

    private void SetPending(bool pending)
    {
        UseLlmChoice.IsEnabled = !pending && connection is not null;
        ClipboardChoice.IsEnabled = ProviderChoice.IsEnabled = RequestButton.IsEnabled = !pending;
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
        if (requesting is not null || Prompt is null)
            return;
        LoadConnection();
        if (connection is null || UseLlmChoice.IsChecked != true)
        {
            Copy(LlmPromptParts.All);
            return;
        }
        if (ProviderChoice.SelectedValue is not LlmProvider provider)
            return;
        using var cancellation = new CancellationTokenSource();
        requesting = cancellation;
        SetPending(true);
        ClearResponse();
        CopyStatus.Text = $"Waiting for {provider} to provide restoration advice...";
        try
        {
            string response = await service.RestoreAsync(provider, connection.Profile(provider), Prompt, cancellation.Token);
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
    private void Provider_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!loadingConnection)
        {
            ClearResponse();
            UpdateMode();
        }
    }
    private void CancelRequest_Click(object sender, RoutedEventArgs e) => requesting?.Cancel();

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
