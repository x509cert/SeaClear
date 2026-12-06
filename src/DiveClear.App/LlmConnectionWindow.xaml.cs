using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiveClear.App;

public partial class LlmConnectionWindow : Window
{
    private readonly LlmConnectionStore store;
    private readonly ModelCatalogCache modelCatalog;
    private readonly LlmConnectionService service;
    private readonly YouTubeUploadService youtubeService;
    private YouTubeConnectionSettings youtubeSettings = new();
    private CancellationTokenSource? signInCancellation;
    private LlmConnectionSettings settings = new();
    private LlmProvider provider;
    private bool initializing = true;
    private CancellationTokenSource? testing;
    private BitmapSource? lastTestedImage;
    private HwndSource? popupSource;

    public LlmConnectionWindow() : this(new LlmConnectionStore(), new LlmConnectionService()) { }

    internal LlmConnectionWindow(LlmConnectionStore store, LlmConnectionService service, YouTubeUploadService? youtubeService = null)
    {
        this.store = store;
        modelCatalog = new(store.FilePath);
        this.service = service;
        this.youtubeService = youtubeService ?? new YouTubeUploadService();
        InitializeComponent();
        try
        {
            settings = store.Load();
            ConnectionStatus.Text = "Ready. Testing does not save changes; use Save settings to keep them.";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException
            or CryptographicException or FormatException or ArgumentException)
        {
            ConnectionStatus.Text = "Could not load saved settings. Defaults are shown; saving will replace the config file.";
        }
        provider = settings.SelectedProvider;
        ShowProviderList();
        ShowProfile();
        TestMessage.Text = UseImageChoice.IsChecked == true ? LlmConnectionService.ImageTestPrompt : LlmConnectionService.TestPrompt;
        ConfigPathText.Text = $"Config: {store.FilePath}";
        youtubeSettings = settings.YouTube;
        ClientIdText.Text = youtubeSettings.ClientId;
        ClientSecretBox.Password = youtubeSettings.ClientSecret;
        DefaultPrivacyChoice.ItemsSource = Enum.GetValues<YouTubePrivacy>();
        DefaultPrivacyChoice.SelectedItem = youtubeSettings.DefaultPrivacy;
        DefaultDescriptionText.Text = youtubeSettings.DefaultDescription;
        DefaultTagsText.Text = youtubeSettings.DefaultTags;
        ExportDefaultOptions.Configure(settings.Export.Format, settings.Export.Resolution, fade: settings.Export.Fade);
        DefaultQueueYouTubeChoice.IsChecked = settings.Export.QueueForYouTube;
        DefaultUnitsChoice.SelectedIndex = settings.General.UseFeet ? 0 : 1;
        VideoEncoderChoice.SelectedIndex = settings.General.UseHardwareEncoding ? 0 : 1;
        WarnOnUnsavedEditsChoice.IsChecked = settings.General.WarnOnUnsavedEdits;
        ShowPixelInspectorChoice.IsChecked = settings.General.ShowPixelInspector;
        AutoBlurScanChoice.IsChecked = settings.General.ScanBlurryPhotos;
        DefaultBlurSensitivity.Value = settings.General.BlurSensitivity;
        ShowKeyframeOptionsChoice.IsChecked = settings.Advanced.ShowKeyframeOptions;
        ShowBlurSensitivity();
        UpdateYouTubeState();
        initializing = false;
    }

    internal Task TestTask { get; private set; } = Task.CompletedTask;
    internal Task SignInTask { get; private set; } = Task.CompletedTask;

    private void ShowProviderList()
    {
        ProviderChoice.ItemsSource = Enum.GetValues<LlmProvider>()
            .Select(p => KeyValuePair.Create(p, p == settings.SelectedProvider ? $"{p} (default)" : p.ToString())).ToArray();
        ProviderChoice.SelectedValue = provider;
    }

    private void ShowProfile()
    {
        var profile = settings.Profile(provider);
        ProfileTitle.Text = $"{provider} connection";
        UriText.Text = profile.Uri;
        ShowModelChoices(profile, profile.Model);
        AccessKeyBox.Password = profile.AccessKey;
        ShowAccount(profile);
    }

    private void ShowModelChoices(LlmConnectionProfile profile, string current)
    {
        ModelText.ItemsSource = modelCatalog.Read(provider, profile) ?? (profile.Account?.ChatGptId is { } id
            ? chatModels.GetValueOrDefault(id) ?? [new KeyValuePair<string, string>(profile.Model, "Saved ChatGPT model")]
            : provider switch
            {
                LlmProvider.OpenAI => new KeyValuePair<string, string>[]
                {
                new("gpt-6.2-astra", "Highest-capability image understanding"),
                new("gpt-6.2-sol", "Excellent balance of accuracy and cost"),
                new("gpt-6.1-terra", "Fast visual reasoning"),
                new("gpt-6-luna", "Cost-efficient, high-volume recognition"),
                new("gpt-5.5", "Mature general-purpose vision"),
                new("gpt-5.4-mini", "Lower-cost image recognition")
                },
                LlmProvider.Claude =>
                [
                    new("claude-fable-5-2", "Highest-capability image understanding"),
                new("claude-opus-5-5", "Excellent balance of accuracy and cost"),
                new("claude-sonnet-5-5", "Fast visual reasoning"),
                new("claude-haiku-5-5", "Cost-efficient, high-volume recognition")
                ],
                LlmProvider.xAI =>
                [
                    new("grok-4", "Best species ID and fine visual detail"),
                new("grok-4-fast", "Best default: strong ID, lower latency and cost"),
                new("grok-2-vision-1212", "Solid dedicated vision model if grok-4 is unavailable"),
                new("grok-3", "Fine for common fish and obvious animals"),
                new("grok-3-mini", "High-volume, coarse labels only")
                ],
                LlmProvider.Gemini =>
                [
                    new("gemini-4-carbon", "Highest-capability image detection and multi-class accuracy"),
                new("gemini-4-neon", "Complex visual reasoning, OCR, and instance segmentation"),
                new("gemini-4-hydrogen", "Fast, balanced everyday detection and segmentation pipelines"),
                new("gemini-4-argon", "High-precision detection in crowded or dense scenes"),
                new("gemini-3.8-flash", "Cost-efficient, high-volume recognition and edge workloads"),
                new("gemini-3.5-flash-lite", "Ultra-low-latency, minimal-thinking image recognition")
                ],
                _ => throw new ArgumentOutOfRangeException(nameof(provider))
            });
        ModelText.SelectedValue = current;
        ModelText.Text = current;
    }

    private LlmConnectionProfile ReadProfile()
    {
        var previous = settings.Profile(provider);
        var current = previous with { Uri = UriText.Text.Trim(), Model = ModelText.Text.Trim(), AccessKey = AccessKeyBox.Password.Trim() };
        return current with
        {
            ConnectionVerified = current.Uri == previous.Uri && current.Model == previous.Model && current.AccessKey == previous.AccessKey
                ? previous.ConnectionVerified : null
        };
    }

    private void Provider_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || testing is not null || ProviderChoice.SelectedValue is not LlmProvider selected || provider == selected)
            return;
        CancelBrowserSignIn();
        settings = settings.WithProfile(provider, ReadProfile());
        provider = selected;
        ShowProfile();
        lastTestedImage = null;
        HideTestImagePopup();
        ResponseText.Text = "";
        ConnectionStatus.Text = "Editing provider changed. Save settings to keep edits, or Make Default to use this provider and model.";
    }

    private void Save_Click(object sender, RoutedEventArgs e) => SaveSettings(makeDefault: false);
    private void MakeDefault_Click(object sender, RoutedEventArgs e) => SaveSettings(makeDefault: true);

    private void SaveSettings(bool makeDefault)
    {
        if (testing is not null)
            return;
        CancelBrowserSignIn();
        try
        {
            var latest = settings;
            try
            {
                if (File.Exists(store.FilePath))
                    latest = store.Load();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                or CryptographicException or InvalidDataException or ArgumentException or FormatException)
            {
                // Keep in-memory settings if the existing file is unreadable.
            }
            var saved = settings.WithProfile(provider, ReadProfile()) with
            {
                SelectedProvider = makeDefault ? provider : settings.SelectedProvider,
                YouTube = latest.YouTube,
                Export = latest.Export,
                General = latest.General,
                Advanced = latest.Advanced,
                MarineLifeLocations = latest.MarineLifeLocations
            };
            store.Save(saved);
            settings = saved;
            if (makeDefault)
                ShowProviderList();
            ConnectionStatus.Text = "Saved all profiles.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            ConnectionStatus.Text = ex is ArgumentException ? ex.Message : "Could not save settings. Check access to the config folder.";
        }
    }

    private void SaveExportDefaults_Click(object sender, RoutedEventArgs e)
    {
        if (!ExportDefaultOptions.ValidateFades())
            return;
        try
        {
            var fade = ExportDefaultOptions.SelectedFade;
            store.SaveExportDefaults(new(ExportDefaultOptions.SelectedFormat, ExportDefaultOptions.SelectedResolution,
                fade.FadeIn, fade.FadeInSeconds, fade.FadeOut, fade.FadeOutSeconds, DefaultQueueYouTubeChoice.IsChecked == true));
            ExportDefaultsStatus.Foreground = Brushes.Turquoise;
            ExportDefaultsStatus.Text = "Saved export defaults.";
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
            or CryptographicException or JsonException or InvalidDataException or FormatException)
        {
            ExportDefaultsStatus.Foreground = Brushes.LightCoral;
            ExportDefaultsStatus.Text = $"Could not save export defaults: {ex.Message}";
        }
    }

    private void DefaultBlurSensitivity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!initializing)
            ShowBlurSensitivity();
    }

    private void ShowBlurSensitivity()
    {
        double threshold = DefaultBlurSensitivity.Value;
        string level = threshold <= 3 ? "Relaxed" : threshold >= 5.5 ? "Strict" : "Normal";
        DefaultBlurSensitivityText.Text = $"{level} ({threshold:0.0#})";
    }

    private void SaveGeneralSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            store.SaveGeneral(new(DefaultUnitsChoice.SelectedIndex == 0,
                AutoBlurScanChoice.IsChecked == true, DefaultBlurSensitivity.Value, WarnOnUnsavedEditsChoice.IsChecked == true,
                UseHardwareEncoding: VideoEncoderChoice.SelectedIndex == 0, ShowPixelInspector: ShowPixelInspectorChoice.IsChecked == true),
                new(ShowKeyframeOptionsChoice.IsChecked == true));
            GeneralSettingsStatus.Foreground = Brushes.Turquoise;
            GeneralSettingsStatus.Text = "Saved general preferences.";
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
            or CryptographicException or JsonException or InvalidDataException or FormatException)
        {
            GeneralSettingsStatus.Foreground = Brushes.LightCoral;
            GeneralSettingsStatus.Text = $"Could not save general preferences: {ex.Message}";
        }
    }

    private YouTubeConnectionSettings ReadYouTubeSettings()
    {
        string clientId = ClientIdText.Text.Trim();
        string clientSecret = ClientSecretBox.Password.Trim();
        bool clientChanged = clientId != youtubeSettings.ClientId || clientSecret != youtubeSettings.ClientSecret;
        return youtubeSettings with
        {
            ClientId = clientId,
            ClientSecret = clientSecret,
            RefreshToken = clientChanged ? "" : youtubeSettings.RefreshToken,
            ChannelTitle = clientChanged ? "" : youtubeSettings.ChannelTitle,
            AccountEmail = clientChanged ? "" : youtubeSettings.AccountEmail,
            DefaultPrivacy = DefaultPrivacyChoice.SelectedItem is YouTubePrivacy privacy ? privacy : YouTubePrivacy.Unlisted,
            DefaultDescription = DefaultDescriptionText.Text.Trim(),
            DefaultTags = DefaultTagsText.Text.Trim()
        };
    }

    private void UpdateYouTubeState()
    {
        bool signingIn = signInCancellation is not null;
        CredentialFields.IsEnabled = TripDefaultFields.IsEnabled = SaveYouTubeButton.IsEnabled = SignInButton.IsEnabled = !signingIn;
        CancelSignInButton.IsEnabled = signingIn;
        SignOutButton.IsEnabled = !signingIn && !string.IsNullOrWhiteSpace(youtubeSettings.RefreshToken);
        AccountStatusText.Text = youtubeSettings.IsSignedIn
            ? $"Channel: {youtubeSettings.AccountLabel}"
            : youtubeSettings.HasOAuthClient
                ? "OAuth Client saved. Sign in with Google to authorize uploads."
                : "Not configured. Enter your Google OAuth Client ID and Secret.";
    }

    private void ShowYouTubeMessage(string message, bool error = false)
    {
        AccountMessageText.Text = message;
        AccountMessageText.Foreground = error ? Brushes.LightCoral : Brushes.Turquoise;
    }

    private void SaveYouTube_Click(object sender, RoutedEventArgs e)
    {
        if (signInCancellation is not null)
            return;
        try
        {
            var edited = ReadYouTubeSettings();
            store.SaveYouTube(edited);
            youtubeSettings = edited;
            UpdateYouTubeState();
            ShowYouTubeMessage("Saved YouTube credentials and trip defaults.");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
            or CryptographicException or JsonException or InvalidDataException or FormatException)
        {
            ShowYouTubeMessage($"Could not save YouTube settings: {ex.Message}", error: true);
        }
    }

    private async void SignIn_Click(object sender, RoutedEventArgs e)
    {
        if (signInCancellation is not null)
            return;
        SignInTask = SignInYouTubeAsync();
        await SignInTask;
    }

    private async Task SignInYouTubeAsync()
    {
        YouTubeConnectionSettings edited;
        try
        {
            edited = ReadYouTubeSettings();
            edited.Validate(requireClient: true);
        }
        catch (ArgumentException ex)
        {
            ShowYouTubeMessage(ex.Message, error: true);
            return;
        }
        using var cancellation = new CancellationTokenSource();
        signInCancellation = cancellation;
        UpdateYouTubeState();
        ShowYouTubeMessage("Browser opened. Choose your Google account and grant YouTube upload permission...");
        try
        {
            var signedIn = await youtubeService.SignInAsync(edited, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            store.SaveYouTube(signedIn);
            youtubeSettings = signedIn;
            ShowYouTubeMessage($"Connected to YouTube as {signedIn.AccountLabel}.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            ShowYouTubeMessage("Google sign-in canceled.");
        }
        catch (Exception ex) when (ex is ArgumentException or HttpRequestException or InvalidOperationException
            or InvalidDataException or JsonException or TimeoutException or IOException or UnauthorizedAccessException
            or CryptographicException or System.ComponentModel.Win32Exception or FormatException)
        {
            ShowYouTubeMessage($"YouTube sign-in failed: {ex.Message}", error: true);
        }
        finally
        {
            signInCancellation = null;
            UpdateYouTubeState();
        }
    }

    private void CancelSignIn_Click(object sender, RoutedEventArgs e) => signInCancellation?.Cancel();

    private void SignOut_Click(object sender, RoutedEventArgs e)
    {
        if (signInCancellation is not null)
            return;
        try
        {
            var cleared = ReadYouTubeSettings() with { RefreshToken = "", ChannelTitle = "", AccountEmail = "" };
            store.SaveYouTube(cleared);
            youtubeSettings = cleared;
            UpdateYouTubeState();
            ShowYouTubeMessage("Signed out of YouTube. Stored refresh token removed.");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
            or CryptographicException or JsonException or InvalidDataException or FormatException)
        {
            ShowYouTubeMessage($"Could not sign out: {ex.Message}", error: true);
        }
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        TestTask = TestConnectionAsync();
        await TestTask;
    }

    private async Task TestConnectionAsync()
    {
        if (testing is not null)
            return;
        CancelBrowserSignIn();
        using var cancellation = new CancellationTokenSource();
        testing = cancellation;
        SetConnectionBusy(true);
        lastTestedImage = null;
        HideTestImagePopup();
        ResponseText.Text = "";
        ConnectionStatus.Text = $"Waiting for {provider}...";
        var tested = ReadProfile();
        bool includeImage = UseImageChoice.IsChecked == true;
        try
        {
            long started = Stopwatch.GetTimestamp();
            string response = await service.TestAsync(provider, tested, TestMessage.Text, cancellation.Token,
                includeImage: includeImage);
            TimeSpan elapsed = Stopwatch.GetElapsedTime(started);
            cancellation.Token.ThrowIfCancellationRequested();
            settings = settings.WithProfile(provider, tested with { ConnectionVerified = true });
            lastTestedImage = includeImage ? LlmConnectionService.GetTestImageBitmap() : null;
            ResponseText.Text = response;
            ConnectionStatus.Text = $"{provider} responded successfully in {elapsed.TotalSeconds:F1} s. Save settings to keep this connection.";
        }
        catch (OperationCanceledException)
        {
            ConnectionStatus.Text = "Connection test canceled.";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or JsonException
            or InvalidOperationException or ArgumentException or TimeoutException)
        {
            settings = settings.WithProfile(provider, tested with { ConnectionVerified = false });
            string message = ex is HttpRequestException ? "Could not reach the API. Check the URI, network, and TLS certificate."
                : ex is JsonException ? "The API returned an invalid JSON response. Check the endpoint."
                : ex.Message;
            if (ex is InvalidOperationException && message.StartsWith("HTTP ", StringComparison.Ordinal))
            {
                ResponseText.Text = message;
                ConnectionStatus.Text = $"{provider} connection test failed.";
            }
            else
                ConnectionStatus.Text = message;
        }
        finally
        {
            testing = null;
            SetConnectionBusy(false);
        }
    }

    private void UseImage_Changed(object sender, RoutedEventArgs e)
    {
        if (initializing)
            return;
        string current = TestMessage.Text.Trim();
        if (current.Length == 0 || current is LlmConnectionService.TestPrompt or LlmConnectionService.ImageTestPrompt)
            TestMessage.Text = UseImageChoice.IsChecked == true
                ? LlmConnectionService.ImageTestPrompt
                : LlmConnectionService.TestPrompt;
    }

    internal void UpdateTestImagePopup(Point position)
    {
        if (lastTestedImage is null)
        {
            HideTestImagePopup();
            return;
        }
        TestImagePreview.Source = lastTestedImage;
        TestImagePopup.HorizontalOffset = position.X + 18;
        TestImagePopup.VerticalOffset = position.Y + 18;
        TestImagePopup.IsOpen = true;
    }

    private void HideTestImagePopup() => TestImagePopup.IsOpen = false;

    private void ResponseText_MouseMove(object sender, MouseEventArgs e) => UpdateTestImagePopup(e.GetPosition(ResponseText));
    private void ResponseText_MouseLeave(object sender, MouseEventArgs e) => HideTestImagePopup();

    private void TestImagePopup_Opened(object? sender, EventArgs e)
    {
        if (TestImagePopup.Child is { } child)
        {
            popupSource = PresentationSource.FromVisual(child) as HwndSource;
            popupSource?.AddHook(PopupMessage);
        }
    }

    private void TestImagePopup_Closed(object? sender, EventArgs e)
    {
        if (popupSource is { IsDisposed: false })
            popupSource.RemoveHook(PopupMessage);
        popupSource = null;
    }

    private static nint PopupMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0084) // WM_NCHITTEST
        {
            handled = true;
            return -1; // HTTRANSPARENT
        }
        return 0;
    }

    private void CancelTest_Click(object sender, RoutedEventArgs e) => testing?.Cancel();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Window_Deactivated(object? sender, EventArgs e) => HideTestImagePopup();
    private void Window_Closed(object? sender, EventArgs e)
    {
        HideTestImagePopup();
        CancelBrowserSignIn();
        testing?.Cancel();
        catalogRequest?.Cancel();
        signInCancellation?.Cancel();
    }
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (browserSignIn is not null && LlmTab.IsSelected)
                CancelBrowserSignIn();
            else
                Close();
            e.Handled = true;
        }
    }
}
