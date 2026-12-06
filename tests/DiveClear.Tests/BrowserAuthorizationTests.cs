using System.Collections.Specialized;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DiveClear.App;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task RunBrowserAuthorizationTests()
    {
        await TestAsync("Pending sign-in grays only the provider labels and keeps Cancel available; Escape and retry preserve edits", async () =>
        {
            string dir = Path.Combine(TemporaryDirectory, "abandoned-login");
            var store = new LlmConnectionStore(Path.Combine(dir, "config.json"));
            var openings = new List<Uri>();
            using var http = new HttpClient(new LlmTestHandler((_, _) => throw new Exception("Unexpected token exchange.")));
            var dialog = new LlmConnectionWindow(store, new LlmConnectionService(http, dir, openings.Add));
            try
            {
                dialog.Show();
                dialog.Width = dialog.MinWidth;
                dialog.Height = dialog.MinHeight;
                dialog.AccessKeyBox.Password = "draft-key";
                dialog.UpdateLayout();
                var tiles = dialog.ProviderChoice.Items.Cast<object>()
                    .Select(item => (ListBoxItem)dialog.ProviderChoice.ItemContainerGenerator.ContainerFromItem(item))
                    .Select(tile => (Tile: tile, tile.Background, tile.Foreground)).ToArray();
                dialog.ProviderLogin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var first = dialog.ProviderAuthTask;
                dialog.UpdateLayout();
                Check(!first.IsCompleted && !dialog.ProviderChoice.IsEnabled
                    && tiles.All(t => !t.Tile.IsEnabled && t.Tile.Opacity == 1 && t.Tile.Background == t.Background && t.Tile.Foreground != t.Foreground)
                    && dialog.AccessKeyBox.IsEnabled && dialog.SaveButton.IsEnabled
                    && dialog.CancelBrowserButton.IsVisible && dialog.CancelBrowserButton.IsEnabled,
                    "Waiting for a browser callback disabled the editor or hid the sign-in cancel action.");
                var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(dialog)!, 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                dialog.RaiseEvent(escape);
                Check(escape.Handled && dialog.IsVisible && dialog.ProviderLogin.IsEnabled && dialog.ProviderChoice.IsEnabled && !dialog.CancelBrowserButton.IsVisible
                    && tiles.All(t => t.Tile.IsEnabled && t.Tile.Foreground == t.Foreground),
                    "Escape closed Configure or did not release the sign-in immediately.");
                dialog.ProviderLogin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var retry = dialog.ProviderAuthTask;
                await first.WaitAsync(TimeSpan.FromSeconds(5));
                Check(openings.Count == 2 && !retry.IsCompleted && dialog.CancelBrowserButton.IsVisible,
                    "Finishing the abandoned attempt replaced the active retry.");
                dialog.CancelBrowserButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await retry.WaitAsync(TimeSpan.FromSeconds(5));
                Check(dialog.ProviderChoice.IsEnabled, "Cancel sign-in did not unlock the provider list.");
                dialog.ProviderChoice.SelectedValue = LlmProvider.Claude;
                Check(dialog.ProfileTitle.Text.Contains("Claude") && !dialog.CancelBrowserButton.IsVisible && !File.Exists(store.FilePath),
                    "Switching did not abandon sign-in or saved a profile unexpectedly.");
                dialog.ProviderChoice.SelectedValue = LlmProvider.OpenAI;
                dialog.ProviderLogin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                dialog.CancelBrowserButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.ProviderAuthTask.WaitAsync(TimeSpan.FromSeconds(5));
                Check(dialog.AccessKeyBox.Password == "draft-key" && dialog.ProviderLogin.IsEnabled,
                    "Cancel sign-in lost the API key draft or prevented retry.");
            }
            finally { dialog.Close(); }
        });

        await TestAsync("OAuth replaces the key field visually and disconnect restores the saved API key", async () =>
        {
            string dir = Path.Combine(TemporaryDirectory, "oauth-key-field");
            var store = new LlmConnectionStore(Path.Combine(dir, "config.json"));
            var settings = new LlmConnectionSettings { SelectedProvider = LlmProvider.Gemini };
            store.Save(settings with
            {
                Gemini = settings.Gemini with
                {
                    AccessKey = "test-fallback-key",
                    ConnectionVerified = true,
                    Account = new(Gemini: new("id", "secret", "project", "refresh"))
                }
            });
            var dialog = new LlmConnectionWindow(store, new LlmConnectionService(authDirectory: dir));
            try
            {
                dialog.Show();
                Check(!dialog.AccessKeyBox.IsVisible && dialog.OAuthKeyNotice.IsVisible
                    && dialog.OAuthKeyNotice.Text == "No key needed. You're signed in." && dialog.OAuthKeyNotice.IsReadOnly,
                    "OAuth did not replace the password field with the read-only notice.");
                dialog.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                dialog.DisconnectAccount.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.ProviderAuthTask;
                Check(!dialog.OAuthKeyNotice.IsVisible && dialog.AccessKeyBox.IsVisible && dialog.AccessKeyBox.IsEnabled
                    && dialog.AccessKeyBox.Password == "test-fallback-key" && store.Load().Gemini.AccessKey == "test-fallback-key",
                    "The OAuth notice replaced the fallback key or remained visible after disconnect.");
            }
            finally { dialog.Close(); }
        });

        await TestAsync("Remove credentials clears only the chosen provider without saving drafts or requiring another save", async () =>
        {
            string dir = Path.Combine(TemporaryDirectory, "forget-provider");
            var store = new LlmConnectionStore(Path.Combine(dir, "config.json"));
            var original = new LlmConnectionSettings { SelectedProvider = LlmProvider.Gemini, YouTube = new("client", "secret", "refresh") };
            foreach (var p in Enum.GetValues<LlmProvider>())
                original = original.WithProfile(p, original.Profile(p) with { AccessKey = $"test-{p}", ConnectionVerified = true });
            original = original with { Gemini = original.Gemini with { Account = new(Gemini: new("id", "secret", "project", "refresh")) } };
            store.Save(original);
            var claudeTokens = Directory.CreateDirectory(Path.Combine(dir, "ClaudeConsole", "credentials"));
            string cliToken = Path.Combine(claudeTokens.FullName, "default.json");
            File.WriteAllText(cliToken, "{}");
            var dialog = new LlmConnectionWindow(store, new LlmConnectionService(authDirectory: dir));
            try
            {
                dialog.Show();
                dialog.ModelText.Text = "unsaved-gemini-model";
                var expected = original;
                foreach (var p in Enum.GetValues<LlmProvider>())
                {
                    dialog.ProviderChoice.SelectedValue = p;
                    dialog.ConfirmRemoveCredentials = _ => false;
                    dialog.RemoveCredentialsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(store.Load() == expected, "Declining removal modified saved profiles.");
                    dialog.ConfirmRemoveCredentials = value => value == p;
                    dialog.RemoveCredentialsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await dialog.ProviderAuthTask;
                    expected = expected.WithProfile(p, original.Profile(p) with { AccessKey = "", Account = null, ConnectionVerified = null });
                    Check(store.Load() == expected && dialog.AccessKeyBox.Password == "" && dialog.AccessKeyBox.IsEnabled
                        && File.Exists(cliToken) == expected.ConfiguredProviders().Contains(LlmProvider.Claude),
                        "Removal did not isolate the selected key, browser account, verification, and CLI tokens.");
                }
                dialog.ProviderChoice.SelectedValue = LlmProvider.Gemini;
                Check(dialog.ModelText.Text == "unsaved-gemini-model" && store.Load().Gemini.Model == original.Gemini.Model,
                    "Credential removal discarded or published unrelated draft edits.");
            }
            finally { dialog.Close(); }
        });

        await TestAsync("Claude browser sign-in verifies and reuses its helper without opening a file picker or saving credentials implicitly", async () =>
        {
            string dir = Path.Combine(TemporaryDirectory, "claude-browser");
            byte[] payload = "test helper, not executable"u8.ToArray();
            using var archive = new MemoryStream();
            using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
            using (var entry = zip.CreateEntry("ant.exe").Open())
                entry.Write(payload);
            byte[] package = archive.ToArray();
            var helper = new ClaudeConsoleHelper("arm64", Convert.ToHexString(SHA256.HashData(package)), Convert.ToHexString(SHA256.HashData(payload)));
            bool corrupt = true;
            int downloads = 0, logins = 0;
            using var http = new HttpClient(new LlmTestHandler((_, _) =>
            {
                downloads++;
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                { Content = new ByteArrayContent(corrupt ? payload : package) });
            }));
            var store = new LlmConnectionStore(Path.Combine(dir, "config.json"));
            var service = new LlmConnectionService(authDirectory: dir, prepareClaude: (directory, token) => helper.PrepareAsync(directory, token, http),
                runClaude: (exe, directory, action, _) =>
                {
                    Check(directory == dir && action == "login" && File.ReadAllBytes(exe).SequenceEqual(payload), "Unexpected Claude helper or action.");
                    Interlocked.Increment(ref logins);
                    return Task.FromResult("");
                });
            var dialog = new LlmConnectionWindow(store, service);
            try
            {
                dialog.Show();
                dialog.ProviderChoice.SelectedValue = LlmProvider.Claude;
                dialog.ProviderLogin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.ProviderAuthTask;
                Check(logins == 0 && dialog.AccessKeyBox.IsEnabled && dialog.ConnectionStatus.Text.Contains("checksum"),
                    "An invalid download started login or disabled the API-key fallback.");
                corrupt = false;
                for (int i = 0; i < 2; i++)
                {
                    dialog.ProviderLogin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await dialog.ProviderAuthTask;
                }
                Check(downloads == 2 && logins == 2 && dialog.DisconnectAccount.IsVisible && dialog.ProviderChoice.IsEnabled && !File.Exists(store.FilePath),
                    "Retry did not connect, fetched the helper again, or saved credentials before Save settings.");
                dialog.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var saved = store.Load();
                Check(saved.SelectedProvider == LlmProvider.OpenAI && File.Exists(saved.Claude.Account?.ClaudeCli),
                    "Saving the Claude account lost its helper or changed the default provider.");
            }
            finally { dialog.Close(); }
        });

        await TestAsync("Claude Console obtains a workspace bearer token only for the official Messages endpoint", async () =>
        {
            string path = Path.Combine(TemporaryDirectory, "ant.exe");
            int reads = 0, sends = 0;
            using var http = new HttpClient(new LlmTestHandler((request, _) =>
            {
                sends++;
                Check(request.RequestUri!.AbsoluteUri == "https://api.anthropic.com/v1/messages" && !request.Headers.Contains("x-api-key")
                    && request.Headers.Authorization?.Parameter == "workspace-token", "Claude did not use the Console bearer token.");
                return Task.FromResult(LlmReply("""{"content":[{"type":"text","text":"ok"}]}"""));
            }));
            var service = new LlmConnectionService(http, TemporaryDirectory, runClaude: (exe, directory, action, _) =>
            {
                reads++;
                Check(exe == path && directory == TemporaryDirectory && action == "token", "Claude used a different CLI or requested sign-in implicitly.");
                return Task.FromResult("workspace-token");
            });
            var profile = LlmConnectionProfile.Default(LlmProvider.Claude) with { Account = new(ClaudeCli: path), AccessKey = "saved-key" };
            await ThrowsAsync<ArgumentException>(() => service.TestAsync(LlmProvider.Claude, profile with { Uri = "https://other.example.test/" }, "hi", default));
            Check(await service.TestAsync(LlmProvider.Claude, profile, "hi", default) == "ok" && reads == 1 && sends == 1,
                "The invalid endpoint obtained a token or the request used the saved API key instead.");
        });

        await TestAsync("Gemini OAuth exchanges PKCE, encrypts the grant, and sends a bearer token only to Google", async () =>
        {
            string file = Path.Combine(TemporaryDirectory, "google-desktop-test.json");
            File.WriteAllText(file, """{"installed":{"client_id":"sample-id","client_secret":"sample-secret","project_id":"test-project","token_uri":"https://ignored.example.test"}}""");
            NameValueCollection? authorize = null;
            int exchanges = 0, refreshes = 0, tests = 0;
            using var callback = new HttpClient();
            using var http = new HttpClient(new LlmTestHandler(async (request, token) =>
            {
                if (request.RequestUri!.Host == "oauth2.googleapis.com")
                {
                    var form = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(token));
                    if (form["grant_type"] == "authorization_code")
                    {
                        exchanges++;
                        string challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]!)))
                            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
                        Check(authorize!["state"]?.Length >= 32 && form["code"] == "sample-code" && challenge == authorize["code_challenge"]
                            && authorize["code_challenge_method"] == "S256" && form["redirect_uri"] == authorize["redirect_uri"]
                            && form["client_secret"] == "sample-secret" && !authorize.AllKeys.Contains("client_secret"),
                            "Google sign-in did not bind the callback and verifier to this attempt.");
                        return LlmReply("""{"refresh_token":"sample-refresh"}""");
                    }
                    refreshes++;
                    Check(form["refresh_token"] == "sample-refresh", "Wrong Google grant was renewed.");
                    return LlmReply("""{"access_token":"sample-bearer"}""");
                }
                tests++;
                Check(request.RequestUri.Host == "generativelanguage.googleapis.com" && !request.Headers.Contains("x-goog-api-key")
                    && request.Headers.GetValues("x-goog-user-project").Single() == "test-project"
                    && request.Headers.Authorization?.Parameter == "sample-bearer", "Gemini OAuth did not use the correct bearer token and quota project.");
                return LlmReply("""{"steps":[{"type":"model_output","content":[{"type":"text","text":"ok"}]}]}""");
            }));
            Task<string>? callbackResult = null;
            var service = new LlmConnectionService(http, TemporaryDirectory, uri =>
            {
                Check(uri.Host == "accounts.google.com", "Incorrect Gemini authorization origin.");
                authorize = HttpUtility.ParseQueryString(uri.Query);
                callbackResult = callback.GetStringAsync($"{authorize["redirect_uri"]}?code=sample-code&state={authorize["state"]}");
            });
            var grant = await service.ConnectGeminiAsync(file, default);
            await callbackResult!;
            var profile = LlmConnectionProfile.Default(LlmProvider.Gemini) with { Account = new(Gemini: grant) };
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "google-signin", "config.json"));
            store.Save(new() { SelectedProvider = LlmProvider.Gemini, Gemini = profile });
            string config = File.ReadAllText(store.FilePath);
            Check(!config.Contains(grant.RefreshToken) && !config.Contains(grant.ClientSecret) && store.Load().ConfiguredProviders().Contains(LlmProvider.Gemini),
                "Google grant was not encrypted or not usable without a pasted key.");
            await ThrowsAsync<ArgumentException>(() => service.TestAsync(LlmProvider.Gemini, profile with { Uri = "https://other.example.test" }, "hi", default));
            Check(await service.TestAsync(LlmProvider.Gemini, store.Load().Gemini, "hi", default) == "ok"
                && exchanges == 1 && refreshes == 1 && tests == 1, "Unexpected token refresh or inference call.");
        });

        await TestAsync("Browser grants reject a wrong state or declined consent", async () =>
        {
            using var callback = new HttpClient();
            static Uri Callback(string redirect, string state, string challenge) => new($"{redirect}?state={state}");
            foreach (bool denied in new[] { true, false })
            {
                Task<HttpResponseMessage>? reply = null;
                await ThrowsAsync<InvalidDataException>(() => BrowserAuthorization.AuthorizeAsync(Callback, uri =>
                {
                    var query = HttpUtility.ParseQueryString(uri.Query);
                    string suffix = denied ? $"error=access_denied&state={query["state"]}" : "code=sample-code&state=wrong";
                    reply = callback.GetAsync($"{uri.GetLeftPart(UriPartial.Path)}?{suffix}");
                }, "/callback", default));
                using var response = await reply!;
                Check(!response.IsSuccessStatusCode, "Invalid callback reported success.");
            }
            using var cancel = new CancellationTokenSource();
            await ThrowsAsync<OperationCanceledException>(() => BrowserAuthorization.AuthorizeAsync(Callback, _ => cancel.Cancel(), "/callback", cancel.Token));
        });
    }
}
