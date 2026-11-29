using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;

namespace DiveClear.App;

/// <summary>Identifies marine life using a configured LLM, with a clipboard fallback.</summary>
public partial class IdentifyWindow : Window
{
    private readonly LlmConnectionStore store;
    private readonly LlmConnectionService service;
    private LlmConnectionSettings? connection;
    private string connectionWarning = "";
    private CancellationTokenSource? identifying;
    private bool loadingConnection;

    public IdentifyWindow() : this(new LlmConnectionStore(), new LlmConnectionService()) { }

    internal IdentifyWindow(LlmConnectionStore store, LlmConnectionService service)
    {
        this.store = store;
        this.service = service;
        InitializeComponent();
        Closed += (_, _) => CancelIdentification();
    }

    /// <summary>The location typed last in this session, offered again for the next still from the same dive.</summary>
    internal static string LastLocation { get; set; } = "";

    internal IdentifyStill? Still { get; private set; }
    internal IdentifyPrompt? Prompt { get; private set; }
    internal string? TemplatePath { get; set; }
    internal Task IdentificationTask { get; private set; } = Task.CompletedTask;

    internal event Action<IdentifyPrompt, string?>? PromptBuilt;
    internal event Action<string>? PromptFailed;
    internal event Action<string>? IdentificationStatus;

    internal void ShowStill(IdentifyStill still)
    {
        ArgumentNullException.ThrowIfNull(still);
        CancelIdentification();
        Still = still;
        Prompt = null;
        Title = $"SeaClear | Marine Life | {still.FileName}";
        IdentifyTitle.Text = $"Identify Marine Life in {still.FileName}";
        StillDescription.Text = still.IsVideo
            ? $"Video still at {LlmPromptBuilder.Clock(still.VideoSeconds!.Value)}, with your corrections. Taken: {still.CaptureDate}."
            : $"Edited photo, as shown in SeaClear. Taken: {still.CaptureDate}.";
        StillPreview.Source = still.Image;
        PromptText.Text = "";
        ClearResponse();
        LoadConnection(resetChoice: true);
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

    private void LoadConnection(bool resetChoice)
    {
        bool use = resetChoice || UseLlmChoice.IsChecked == true;
        var previous = resetChoice ? null : ProviderChoice.SelectedValue;
        loadingConnection = true;
        connection = null;
        connectionWarning = "";
        try
        {
            var saved = store.Load();
            var providers = saved.ConfiguredProviders();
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
            connectionWarning = "Saved LLM settings could not be loaded. Check the LLM dialog. ";
            ProviderChoice.ItemsSource = null;
        }
        loadingConnection = false;
        UseLlmChoice.IsEnabled = connection is not null;
        UseLlmChoice.IsChecked = connection is not null && use;
        ClipboardChoice.IsChecked = !UseLlmChoice.IsChecked.Value;
        UpdateMode();
    }

    private void UpdateMode()
    {
        bool use = connection is not null && UseLlmChoice.IsChecked == true;
        ProviderPanel.Visibility = use && ProviderChoice.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        BuildButton.Content = use ? "Identify marine life" : "Build prompt";
        BuildButton.ToolTip = use ? "Send the full Marine Life prompt and displayed image to the selected LLM (Enter)"
            : "Fill MarineLifePrompt.md and copy the prompt and image to the clipboard (Enter)";
        ResponseLabel.Visibility = ResponsePanel.Visibility = use ? Visibility.Visible : Visibility.Collapsed;
        ResponseRow.Height = use ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        PromptRow.Height = use ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        PromptDetails.IsExpanded = !use;
        PromptText.Height = use ? 130 : double.NaN;
        UpdateHighlight();
        PromptAdvice.Text = use
            ? $"Sends the full prompt and this edited image to {ProviderChoice.SelectedValue}, model {connection!.Profile((LlmProvider)ProviderChoice.SelectedValue).Model}, "
                + $"at {connection.Profile((LlmProvider)ProviderChoice.SelectedValue).Uri}. The prompt includes the typed location, capture date, filename, and still time. "
                + "API charges may apply. Edit MarineLifePrompt.md beside SeaClear.exe to change the wording."
            : "Paste the prompt and image into an image-capable AI chat. If the image doesn't appear, use Copy Prompt (Text only) and Copy Prompt (Image) separately. "
                + "Edit MarineLifePrompt.md beside SeaClear.exe to change the wording.";
        CopyStatus.Text = connectionWarning + (use
            ? "Enter the location, then click Identify marine life or press Enter. Nothing is sent until you click."
            : "Clipboard mode. Enter the location, then click Build prompt. No API request is made.");
    }

    private bool BuildPrompt()
    {
        if (Still is null)
            return false;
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
            return false;
        }
        PromptText.Text = Prompt.Markdown.ReplaceLineEndings(Environment.NewLine);
        PromptText.ScrollToHome();
        SetCopyEnabled(true);
        return true;
    }

    private async Task BuildAndIdentifyAsync()
    {
        if (identifying is not null)
            return;
        LoadConnection(resetChoice: false);
        ClearResponse();
        if (!BuildPrompt())
            return;
        if (UseLlmChoice.IsChecked != true || connection is null)
        {
            string? error = IdentifyPromptBuilder.Copy(Prompt!, LlmPromptParts.All);
            ReportCopy(LlmPromptParts.All, error);
            PromptBuilt?.Invoke(Prompt!, error);
            return;
        }

        var selected = (LlmProvider)ProviderChoice.SelectedValue;
        using var cancellation = new CancellationTokenSource();
        identifying = cancellation;
        SetRequestPending(true);
        CopyStatus.Text = $"Waiting for {selected} to identify Marine Life...";
        IdentificationStatus?.Invoke(CopyStatus.Text);
        try
        {
            string response = await service.IdentifyAsync(selected, connection.Profile(selected), Prompt!, cancellation.Token);
            if (!ReferenceEquals(identifying, cancellation))
                return;
            cancellation.Token.ThrowIfCancellationRequested();
            ResponseText.Text = response;
            IdentifiedItems.ItemsSource = MarineLifeResponse.ParseItems(response);
            ResponseView.Document = MarineLifeResponse.CreateDocument(response, item =>
                IdentifiedItems.SelectedItem = IdentifiedItems.Items.Cast<MarineLifeItem>()
                    .FirstOrDefault(candidate => candidate.HeadingLine == item.HeadingLine));
            UpdateHighlight();
            RawResponseChoice.IsEnabled = true;
            UpdateResponseView();
            ResponseView.ScrollToHome();
            ResponseText.ScrollToHome();
            CopyStatus.Text = $"Marine Life identification received from {selected}. Positions are approximate; check them against the image.";
            IdentificationStatus?.Invoke(CopyStatus.Text);
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(identifying, cancellation))
            {
                CopyStatus.Text = "Marine Life identification canceled.";
                IdentificationStatus?.Invoke(CopyStatus.Text);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException
            or ArgumentException or TimeoutException)
        {
            if (ReferenceEquals(identifying, cancellation))
            {
                CopyStatus.Text = ex is HttpRequestException ? "Could not reach the API. Check the URI, network, and TLS certificate."
                    : ex is JsonException ? "The API returned invalid JSON. Check the endpoint."
                    : ex.Message;
                IdentificationStatus?.Invoke($"Marine Life identification failed: {CopyStatus.Text}");
            }
        }
        finally
        {
            if (ReferenceEquals(identifying, cancellation))
            {
                identifying = null;
                SetRequestPending(false);
            }
        }
    }

    private void SetRequestPending(bool pending)
    {
        LocationText.IsEnabled = BuildButton.IsEnabled = !pending;
        UseLlmChoice.IsEnabled = !pending && connection is not null;
        ClipboardChoice.IsEnabled = ProviderChoice.IsEnabled = !pending;
        CancelRequestButton.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        CancelRequestButton.IsEnabled = pending;
        WaitingProgress.IsIndeterminate = pending;
        WaitingProgress.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CancelIdentification()
    {
        var pending = identifying;
        identifying = null;
        SetRequestPending(false);
        pending?.Cancel();
    }

    private void ClearResponse()
    {
        ResponseText.Text = "";
        IdentifiedItems.ItemsSource = null;
        HighlightStatus.Text = "";
        ClearHighlights();
        IdentifiedPanel.Visibility = Visibility.Collapsed;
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

    private void IdentifiedItem_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateHighlight();
    private void StillPreview_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        IdentifiedPanel.MaxHeight = Math.Max(0, StillLayout.ActualHeight / 2);
        UpdateHighlight();
    }

    private void UpdateHighlight()
    {
        bool use = UseLlmChoice.IsChecked == true;
        IdentifiedPanel.Visibility = use && IdentifiedItems.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearHighlights();
        if (!use || IdentifiedItems.SelectedItem is not MarineLifeItem item)
        {
            HighlightStatus.Text = "";
            return;
        }
        if (item.Bounds.Count == 0)
        {
            HighlightStatus.Text = $"No reliable bounding box was returned for {item.Name}.";
            return;
        }
        if (StillPreview.Source is not { } image)
            return;
        Point origin = StillPreview.TranslatePoint(new Point(), IdentificationOverlay);
        foreach (Rect bounds in item.Bounds)
        {
            Rect shown = MarineLifeResponse.MapBounds(bounds, StillPreview.ActualWidth, StillPreview.ActualHeight, image.Width, image.Height);
            if (shown.IsEmpty)
                continue;
            var outline = SelectedOutline.Visibility == Visibility.Collapsed ? SelectedOutline : new Rectangle
            {
                Stroke = SelectedOutline.Stroke,
                StrokeThickness = SelectedOutline.StrokeThickness,
                Fill = SelectedOutline.Fill
            };
            if (!ReferenceEquals(outline, SelectedOutline))
                IdentificationOverlay.Children.Add(outline);
            Canvas.SetLeft(outline, origin.X + shown.X);
            Canvas.SetTop(outline, origin.Y + shown.Y);
            outline.Width = shown.Width;
            outline.Height = shown.Height;
            outline.Visibility = Visibility.Visible;
        }
        HighlightStatus.Text = item.Bounds.Count == 1 ? $"{item.Name}: approximate position from the LLM."
            : $"{item.Name}: {item.Bounds.Count} approximate positions from the LLM.";
    }

    private void ClearHighlights()
    {
        if (IdentificationOverlay.Children.Count > 1)
            IdentificationOverlay.Children.RemoveRange(1, IdentificationOverlay.Children.Count - 1);
        SelectedOutline.Visibility = Visibility.Collapsed;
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

    private async void Build_Click(object sender, RoutedEventArgs e)
    {
        IdentificationTask = BuildAndIdentifyAsync();
        await IdentificationTask;
    }
    private void UseLlm_Changed(object sender, RoutedEventArgs e)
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
    private void CancelRequest_Click(object sender, RoutedEventArgs e) => identifying?.Cancel();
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
