using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DiveClear.App;

public partial class LlmConnectionWindow : Window
{
    private readonly LlmConnectionStore store;
    private readonly LlmConnectionService service;
    private LlmConnectionSettings settings = new();
    private LlmProvider provider;
    private bool initializing = true;
    private CancellationTokenSource? testing;

    public LlmConnectionWindow() : this(new LlmConnectionStore(), new LlmConnectionService()) { }

    internal LlmConnectionWindow(LlmConnectionStore store, LlmConnectionService service)
    {
        this.store = store;
        this.service = service;
        InitializeComponent();
        try
        {
            settings = store.Load();
            ConnectionStatus.Text = "Ready. Testing does not save changes; use Save settings to keep them.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or CryptographicException or FormatException or ArgumentException)
        {
            ConnectionStatus.Text = "Could not load saved settings. Defaults are shown; saving will replace the config file.";
        }
        provider = settings.SelectedProvider;
        ProviderChoice.ItemsSource = Enum.GetValues<LlmProvider>();
        ProviderChoice.SelectedItem = provider;
        ShowProfile();
        TestMessage.Text = LlmConnectionService.TestPrompt;
        ConfigPathText.Text = $"Config: {store.FilePath}";
        initializing = false;
    }

    internal Task TestTask { get; private set; } = Task.CompletedTask;

    private void ShowProfile()
    {
        var profile = settings.Profile(provider);
        UriText.Text = profile.Uri;
        ModelText.Text = profile.Model;
        AccessKeyBox.Password = profile.AccessKey;
    }

    private LlmConnectionProfile ReadProfile()
    {
        var current = new LlmConnectionProfile(UriText.Text.Trim(), ModelText.Text.Trim(), AccessKeyBox.Password.Trim());
        var previous = settings.Profile(provider);
        return current with
        {
            ConnectionVerified = current.Uri == previous.Uri && current.Model == previous.Model && current.AccessKey == previous.AccessKey
                ? previous.ConnectionVerified : null
        };
    }

    private void Provider_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || ProviderChoice.SelectedItem is not LlmProvider selected)
            return;
        settings = settings.WithProfile(provider, ReadProfile()) with { SelectedProvider = selected };
        provider = selected;
        ShowProfile();
        ResponseText.Text = "";
        ConnectionStatus.Text = "Provider changed. Save settings to keep this selection.";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            settings = settings.WithProfile(provider, ReadProfile()) with { SelectedProvider = provider };
            store.Save(settings);
            ConnectionStatus.Text = $"Saved both profiles. Selected LLM: {provider}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            ConnectionStatus.Text = ex is ArgumentException ? ex.Message : "Could not save settings. Check access to the config folder.";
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
        using var cancellation = new CancellationTokenSource();
        testing = cancellation;
        ProfileFields.IsEnabled = SaveButton.IsEnabled = TestButton.IsEnabled = false;
        CancelTestButton.IsEnabled = true;
        ResponseText.Text = "";
        ConnectionStatus.Text = $"Waiting for {provider}...";
        var tested = ReadProfile();
        try
        {
            string response = await service.TestAsync(provider, tested, TestMessage.Text, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            settings = settings.WithProfile(provider, tested with { ConnectionVerified = true });
            ResponseText.Text = response;
            ConnectionStatus.Text = $"{provider} responded successfully. Save settings to keep this connection.";
        }
        catch (OperationCanceledException)
        {
            ConnectionStatus.Text = "Connection test canceled.";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException
            or ArgumentException or TimeoutException)
        {
            settings = settings.WithProfile(provider, tested with { ConnectionVerified = false });
            ConnectionStatus.Text = ex is HttpRequestException ? "Could not reach the API. Check the URI, network, and TLS certificate."
                : ex is JsonException ? "The API returned an invalid JSON response. Check the endpoint."
                : ex.Message;
        }
        finally
        {
            testing = null;
            ProfileFields.IsEnabled = SaveButton.IsEnabled = TestButton.IsEnabled = true;
            CancelTestButton.IsEnabled = false;
        }
    }

    private void CancelTest_Click(object sender, RoutedEventArgs e) => testing?.Cancel();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Window_Closed(object? sender, EventArgs e) => testing?.Cancel();
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
