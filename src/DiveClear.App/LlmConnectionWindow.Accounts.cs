using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace DiveClear.App;

public partial class LlmConnectionWindow
{
    private readonly Dictionary<string, KeyValuePair<string, string>[]> chatModels = [];
    private CancellationTokenSource? catalogRequest;
    private CancellationTokenSource? browserSignIn;
    internal Task ProviderAuthTask { get; private set; } = Task.CompletedTask;
    internal Func<LlmProvider, bool>? ConfirmRemoveCredentials { get; set; }

    private void ShowAccount(LlmConnectionProfile profile)
    {
        var account = profile.Account;
        DisconnectAccount.Visibility = account is null ? Visibility.Collapsed : Visibility.Visible;
        AccessKeyBox.Visibility = account is null ? Visibility.Visible : Visibility.Collapsed;
        AccessKeyBox.IsEnabled = account is null;
        UriText.IsReadOnly = account is not null;
        ChatAccountChoice.Visibility = Visibility.Collapsed;
        var (label, help) = provider switch
        {
            LlmProvider.OpenAI => ("Continue with ChatGPT", "If OpenAI says a required permission is unavailable, cancel sign-in. Choose another ChatGPT workspace or enter an OpenAI API key below. API billing is separate."),
            LlmProvider.Claude => ("Sign in with browser", "Sign in to Claude Console in your browser, or enter an API key below. On first sign-in, SeaClear downloads Anthropic's sign-in helper. Claude Console uses API billing, not your Claude.ai subscription."),
            LlmProvider.Gemini => ("Choose OAuth file and sign in...", "Select the Desktop OAuth client JSON from your Google Cloud project to start browser sign-in. To connect without this file, enter a Gemini API key below."),
            _ => ("Open xAI API keys", "Sign in to the xAI developer console, create a Grok API key, then paste it below. This does not connect a Grok subscription.")
        };
        ProviderLogin.Content = label;
        ProviderHelp.Visibility = provider is LlmProvider.Gemini or LlmProvider.OpenAI ? Visibility.Visible : Visibility.Collapsed;
        ProviderHelp.Content = provider switch
        {
            LlmProvider.Gemini => "Google setup guide",
            _ => "ChatGPT usage"
        };
        AuthHelp.Text = account is null ? help : $"Using browser sign-in for {provider}. Disconnect to use an API key.";
        if (account is not null && !string.IsNullOrEmpty(profile.AccessKey))
            DisconnectAccount.ToolTip = "Return to the previously entered API key.";
        else
            DisconnectAccount.ClearValue(ToolTipProperty);
        if (provider != LlmProvider.OpenAI)
            return;
        try
        {
            var accounts = service.ChatGpt.Accounts();
            if (accounts.Count == 0)
                return;
            var choices = accounts.Select(a => KeyValuePair.Create(a.Id, a.Label)).ToList();
            choices.Add(KeyValuePair.Create("", "Add another ChatGPT account"));
            ChatAccountChoice.ItemsSource = choices;
            ChatAccountChoice.SelectedValue = account?.ChatGptId ?? "";
            ChatAccountChoice.Visibility = Visibility.Visible;
            if (accounts.FirstOrDefault(a => a.Id == account?.ChatGptId) is { } active)
                AuthHelp.Text = $"Using ChatGPT: {active.Label}. Requests count toward your plan.";
        }
        catch (Exception ex) when (IsAccountError(ex))
        {
            AuthHelp.Text = "Could not read local ChatGPT accounts. You can still configure an API key.";
        }
    }

    private async void ProviderLogin_Click(object sender, RoutedEventArgs e)
    {
        ProviderAuthTask = ChangeAccountAsync(disconnect: false);
        await ProviderAuthTask;
    }

    private void SetBrowserSignIn(CancellationTokenSource? attempt)
    {
        browserSignIn = attempt;
        PendingBrowserSignIn.Visibility = attempt is null ? Visibility.Collapsed : Visibility.Visible;
        ProviderLogin.IsEnabled = ChatAccountChoice.IsEnabled = attempt is null;
    }

    private void CancelBrowser_Click(object sender, RoutedEventArgs e) => CancelBrowserSignIn();
    private void ProfileEdited(object sender, RoutedEventArgs e) => CancelBrowserSignIn();

    private void CancelBrowserSignIn()
    {
        if (browserSignIn is not { } attempt)
            return;
        SetBrowserSignIn(null);
        attempt.Cancel();
        ConnectionStatus.Text = "Sign-in canceled.";
    }

    private async void ModelChoices_Opened(object sender, EventArgs e)
    {
        if (provider != LlmProvider.OpenAI || settings.OpenAI.Account?.ChatGptId is not { } id
            || chatModels.ContainsKey(id) || catalogRequest is not null)
            return;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        catalogRequest = cancel;
        try
        {
            var models = await service.ChatGpt.ModelsAsync(id, cancel.Token);
            if (cancel.IsCancellationRequested || models.Length == 0) return;
            chatModels[id] = models;
            if (provider == LlmProvider.OpenAI && settings.OpenAI.Account?.ChatGptId == id)
            {
                string current = ModelText.Text;
                ModelText.ItemsSource = models;
                ModelText.SelectedValue = current;
                ModelText.Text = current;
            }
        }
        catch (Exception ex) when (IsAccountError(ex) || ex is OperationCanceledException)
        {
            if (IsVisible && provider == LlmProvider.OpenAI && settings.OpenAI.Account?.ChatGptId == id)
                ConnectionStatus.Text = "Could not refresh ChatGPT models. The saved model is unchanged.";
        }
        finally { catalogRequest = null; }
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        ProviderAuthTask = ChangeAccountAsync(disconnect: true);
        await ProviderAuthTask;
    }

    private async void RemoveCredentials_Click(object sender, RoutedEventArgs e)
    {
        if (testing is not null)
            return;
        var selected = provider;
        bool confirmed = ConfirmRemoveCredentials?.Invoke(selected) ??
            MessageBox.Show(this, $"Remove all {selected} API keys and sign-ins stored by SeaClear on this PC? " +
                "This does not revoke access at the provider. Your model and other providers will not change.",
                "Remove credentials", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        if (!confirmed)
            return;
        var previous = ProviderAuthTask;
        CancelBrowserSignIn();
        ProviderAuthTask = RemoveCredentialsAsync(selected, previous);
        await ProviderAuthTask;
    }

    private async Task RemoveCredentialsAsync(LlmProvider selected, Task previous)
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        testing = cancel;
        SetConnectionBusy(true);
        CancelTestButton.Content = "Cancel removal";
        try
        {
            await previous.WaitAsync(cancel.Token);
            await service.ForgetLocalAccountsAsync(selected, cancel.Token);
            store.RemoveCredentials(selected);
            settings = settings.WithProfile(selected, ReadProfile().WithoutCredentials());
            if (selected == LlmProvider.OpenAI)
            {
                catalogRequest?.Cancel();
                chatModels.Clear();
                ChatAccountChoice.ItemsSource = null;
            }
            lastTestedImage = null;
            HideTestImagePopup();
            ResponseText.Clear();
            ShowProfile();
            ConnectionStatus.Text = $"{selected} credentials removed from SeaClear.";
        }
        catch (OperationCanceledException) { ConnectionStatus.Text = "Credential removal did not finish."; }
        catch (Exception ex) when (IsAccountError(ex)) { ConnectionStatus.Text = $"Could not finish removing credentials: {ex.Message}"; }
        finally
        {
            testing = null;
            CancelTestButton.Content = "Cancel test";
            SetConnectionBusy(false);
        }
    }

    private void ProviderHelp_Click(object sender, RoutedEventArgs e)
    {
        string url = provider switch
        {
            LlmProvider.Gemini => "https://ai.google.dev/gemini-api/docs/oauth",
            _ => "https://chatgpt.com/settings/usage"
        };
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Win32Exception) { ConnectionStatus.Text = $"Could not open the browser. Visit {url}."; }
    }

    private async Task ChangeAccountAsync(bool disconnect)
    {
        if (testing is not null || (!disconnect && browserSignIn is not null))
            return;
        CancelBrowserSignIn();
        var draft = ReadProfile();
        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        if (disconnect)
        {
            testing = cancel;
            SetConnectionBusy(true);
            CancelTestButton.Content = "Cancel disconnect";
        }
        else if (provider != LlmProvider.xAI)
            SetBrowserSignIn(cancel);
        lastTestedImage = null;
        HideTestImagePopup();
        ResponseText.Clear();
        try
        {
            if (!disconnect && provider == LlmProvider.xAI)
            {
                Process.Start(new ProcessStartInfo("https://console.x.ai/team/default/api-keys") { UseShellExecute = true });
                ConnectionStatus.Text = "Paste your xAI API key below, then choose Save settings.";
                return;
            }
            if (disconnect)
            {
                if (draft.Account is not { } old)
                    return;
                bool remote = provider switch
                {
                    LlmProvider.OpenAI => await service.ChatGpt.SignOutAsync(old.ChatGptId!, cancel.Token),
                    LlmProvider.Claude => await LogoutClaudeAsync(old.ClaudeCli!, cancel.Token),
                    _ => false
                };
                cancel.Token.ThrowIfCancellationRequested();
                var saved = store.Load();
                if (saved.Profile(provider).Account == old)
                    store.Save(saved.WithProfile(provider, saved.Profile(provider) with { Account = null, ConnectionVerified = null }));
                settings = settings.WithProfile(provider, draft with { Account = null, ConnectionVerified = null });
                ShowProfile();
                ConnectionStatus.Text = remote ? "Disconnected." : provider switch
                {
                    LlmProvider.Gemini => "Disconnected locally. Remove access in your Google account to revoke the grant.",
                    _ => "Disconnected locally. Remote revocation was not confirmed. Check your provider account."
                };
                return;
            }
            if (draft.Uri != LlmConnectionProfile.Default(provider).Uri)
            {
                ConnectionStatus.Text = $"Browser sign-in only works with {LlmConnectionProfile.Default(provider).Uri}. Set the API URI first.";
                return;
            }

            ConnectionStatus.Text = "Waiting for browser authorization...";
            LlmBrowserAccount account;
            if (provider == LlmProvider.OpenAI)
            {
                string? existing = ChatAccountChoice.SelectedValue as string;
                var chat = await service.ChatGpt.ConnectAsync(string.IsNullOrEmpty(existing) ? null : existing, cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                var models = await service.ChatGpt.ModelsAsync(chat.Id, cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                if (models.Length == 0)
                    throw new InvalidDataException("This ChatGPT account has no models available to SeaClear.");
                chatModels[chat.Id] = models;
                if (!models.Any(m => m.Key == draft.Model))
                    draft = draft with { Model = models[0].Key };
                account = new(ChatGptId: chat.Id);
            }
            else if (provider == LlmProvider.Gemini)
            {
                var file = PickAuthFile("Choose Google Desktop OAuth client JSON", "Desktop OAuth client (*.json)|*.json");
                if (file is null)
                {
                    ConnectionStatus.Text = "Google sign-in canceled.";
                    return;
                }
                account = new(Gemini: await service.ConnectGeminiAsync(file, cancel.Token));
            }
            else if (provider == LlmProvider.Claude)
            {
                ConnectionStatus.Text = "Your browser will open for Claude Console sign-in once the helper is ready.";
                account = new(ClaudeCli: await service.ConnectClaudeAsync(cancel.Token));
            }
            else
                throw new InvalidOperationException("This provider does not support browser sign-in.");

            cancel.Token.ThrowIfCancellationRequested();
            SetBrowserSignIn(null);
            settings = settings.WithProfile(provider, draft with { Account = account, ConnectionVerified = null });
            ShowProfile();
            ConnectionStatus.Text = $"Signed in to {provider}. Save settings to use this connection next time.";
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(browserSignIn, cancel) || disconnect)
                ConnectionStatus.Text = "Provider authorization canceled or timed out.";
        }
        catch (Exception ex) when (IsAccountError(ex))
        {
            if (!cancel.IsCancellationRequested)
                ConnectionStatus.Text = ex is HttpRequestException ? "Could not reach the provider. Check your network and try again." : ex.Message;
        }
        finally
        {
            if (ReferenceEquals(browserSignIn, cancel))
                SetBrowserSignIn(null);
            if (disconnect)
            {
                testing = null;
                CancelTestButton.Content = "Cancel test";
                SetConnectionBusy(false);
            }
        }
    }

    private async Task<bool> LogoutClaudeAsync(string exe, CancellationToken token)
    {
        try { await service.ClaudeAuthAsync(exe, "logout", token); return true; }
        catch (Exception ex) when (IsAccountError(ex)) { return false; }
    }

    private string? PickAuthFile(string title, string filter)
    {
        var picker = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        return picker.ShowDialog(this) == true ? picker.FileName : null;
    }

    private static bool IsAccountError(Exception ex) => ex is InvalidOperationException or IOException or UnauthorizedAccessException
        or InvalidDataException or CryptographicException or ArgumentException or FormatException or JsonException
        or HttpRequestException or TimeoutException or Win32Exception;

    private void SetConnectionBusy(bool busy)
    {
        ProfileFields.IsEnabled = SaveButton.IsEnabled = MakeDefaultButton.IsEnabled = TestButton.IsEnabled = !busy;
        CancelTestButton.IsEnabled = busy;
    }
}
