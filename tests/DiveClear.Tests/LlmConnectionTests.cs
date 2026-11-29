using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using DiveClear.App;

namespace DiveClear.Tests;

internal static partial class Program
{
    private sealed class LlmTestHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }

    private static HttpResponseMessage LlmReply(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static async Task RunLlmConnectionTests()
    {
        Test("LLM config keeps both profiles and selection, encrypts keys, and preserves saved data on validation failure", () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "llm config", "config.json"));
            var defaults = store.Load();
            var settings = defaults with
            {
                SelectedProvider = LlmProvider.Claude,
                OpenAI = new("https://openai.example.test/responses", "openai-test-model", "demo-openai-access-key", true),
                Claude = new("https://claude.example.test/messages", "claude-test-model", "demo-claude-access-key", false)
            };
            store.Save(settings);
            string json = File.ReadAllText(store.FilePath);
            Check(store.Load() == settings && !json.Contains(settings.OpenAI.AccessKey, StringComparison.Ordinal)
                && !json.Contains(settings.Claude.AccessKey, StringComparison.Ordinal)
                && json.Contains("EncryptedAccessKey", StringComparison.Ordinal),
                "Config did not round-trip both profiles and selection without plaintext keys.");
            Throws<ArgumentException>(() => store.Save(settings with { Claude = settings.Claude with { Uri = "http://insecure.example.test" } }));
            Check(File.ReadAllText(store.FilePath) == json, "Invalid settings replaced the saved config.");
            var legacy = System.Text.Json.Nodes.JsonNode.Parse(json)!;
            ((System.Text.Json.Nodes.JsonObject)legacy["OpenAI"]!).Remove("ConnectionVerified");
            ((System.Text.Json.Nodes.JsonObject)legacy["Claude"]!).Remove("ConnectionVerified");
            File.WriteAllText(store.FilePath, legacy.ToJsonString());
            var loadedLegacy = store.Load();
            Check(loadedLegacy.OpenAI.ConnectionVerified is null && loadedLegacy.Claude.ConnectionVerified is null
                && loadedLegacy.RequestProviders().SequenceEqual(new[] { LlmProvider.Claude }),
                "Older config files did not retain their selected usable connection.");
            store.Save(defaults);
            Check(store.Load() == defaults, "An empty access key did not round-trip.");
            File.WriteAllText(store.FilePath, "{broken");
            Throws<JsonException>(() => store.Load());
        });

        Test("Request providers exclude failed or untested alternatives and retain legacy selected connections", () =>
        {
            var settings = new LlmConnectionSettings
            {
                OpenAI = new("https://openai.example.test/responses", "openai-test", "demo-openai-key", true),
                Claude = new("https://claude.example.test/messages", "claude-test", "demo-claude-key", true)
            };
            Check(settings.RequestProviders().SequenceEqual(new[] { LlmProvider.OpenAI, LlmProvider.Claude }),
                "Both working connections were not offered.");
            foreach (bool? status in new bool?[] { false, null })
                Check((settings with { Claude = settings.Claude with { ConnectionVerified = status } })
                    .RequestProviders().SequenceEqual(new[] { LlmProvider.OpenAI }), "A failed or untested alternative was offered.");
            Check((settings with { Claude = settings.Claude with { AccessKey = "" } }).RequestProviders()
                .SequenceEqual(new[] { LlmProvider.OpenAI }), "A connection without an access key was offered.");
            var legacy = settings with
            {
                OpenAI = settings.OpenAI with { ConnectionVerified = null },
                Claude = settings.Claude with { ConnectionVerified = null }
            };
            Check(legacy.RequestProviders().SequenceEqual(new[] { LlmProvider.OpenAI })
                && (legacy with { OpenAI = legacy.OpenAI with { ConnectionVerified = false } }).RequestProviders().Length == 0,
                "An older selected connection stopped working, or a known failed connection was retained.");
        });

        await TestAsync("OpenAI and Claude connection tests use their own endpoint, auth and payload, and extract text responses", async () =>
        {
            int calls = 0;
            using var client = new HttpClient(new LlmTestHandler(async (request, token) =>
            {
                calls++;
                Check(request.Method == HttpMethod.Post, "Connection test was not a POST.");
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                var root = body.RootElement;
                if (calls == 1)
                {
                    Check(request.RequestUri == new Uri("https://openai.example.test/responses")
                        && request.Headers.Authorization?.Scheme == "Bearer"
                        && request.Headers.Authorization.Parameter == "demo-openai-access-key"
                        && !request.Headers.Contains("x-api-key") && root.GetProperty("model").GetString() == "openai-test-model"
                        && root.GetProperty("input").GetString() == "Say hello." && !root.GetProperty("store").GetBoolean(),
                        "OpenAI did not use the edited URI/model, bearer key, or test message.");
                    return LlmReply("""{"output":[{"type":"reasoning","summary":[]},{"type":"message","content":[{"type":"output_text","text":"Hello"},{"type":"output_text","text":"SeaClear"}]}]}""");
                }
                Check(request.RequestUri == new Uri("https://claude.example.test/messages")
                    && request.Headers.Authorization is null && request.Headers.GetValues("x-api-key").Single() == "demo-claude-access-key"
                    && request.Headers.GetValues("anthropic-version").Single() == "2026-10-21"
                    && root.GetProperty("model").GetString() == "claude-test-model" && root.GetProperty("max_tokens").GetInt32() > 0
                    && root.GetProperty("messages")[0].GetProperty("role").GetString() == "user"
                    && root.GetProperty("messages")[0].GetProperty("content").GetString() == "Say hello.",
                    "Claude did not use its own URI/model, headers, or Messages payload.");
                return LlmReply("""{"content":[{"type":"thinking","thinking":"ignored"},{"type":"text","text":"Hello from Claude"}]}""");
            }));
            var service = new LlmConnectionService(client);
            string openai = await service.TestAsync(LlmProvider.OpenAI,
                new("https://openai.example.test/responses", "openai-test-model", "demo-openai-access-key"), "Say hello.", default);
            string claude = await service.TestAsync(LlmProvider.Claude,
                new("https://claude.example.test/messages", "claude-test-model", "demo-claude-access-key"), "Say hello.", default);
            Check(openai == $"Hello{Environment.NewLine}SeaClear" && claude == "Hello from Claude" && calls == 2,
                "Provider text was missing, or the connection test sent extra requests.");
        });

        await TestAsync("LLM connection tests reject missing credentials and unsafe URIs before sending and report API errors without keys", async () =>
        {
            int calls = 0;
            using var client = new HttpClient(new LlmTestHandler((_, _) =>
            {
                calls++;
                return Task.FromResult(LlmReply("""{"error":{"message":"Rejected demo-access-key"}}""", HttpStatusCode.Unauthorized));
            }));
            var service = new LlmConnectionService(client);
            var profile = new LlmConnectionProfile("https://api.example.test/responses", "test-model", "demo-access-key");
            foreach (var invalid in new[]
            {
                profile with { Uri = "http://api.example.test/responses" },
                profile with { Uri = "https://user:password@api.example.test/responses" },
                profile with { AccessKey = "" },
                profile with { AccessKey = "key\r\ninjection" },
                profile with { Model = "" }
            })
                await ThrowsAsync<ArgumentException>(() => service.TestAsync(LlmProvider.OpenAI, invalid, "Hello", default));
            Check(calls == 0, "Invalid connection data was transmitted.");
            bool rejected = false;
            try { await service.TestAsync(LlmProvider.OpenAI, profile, "Hello", default); }
            catch (InvalidOperationException ex)
            {
                rejected = true;
                Check(ex.Message.Contains("HTTP 401", StringComparison.Ordinal)
                    && !ex.Message.Contains(profile.AccessKey, StringComparison.Ordinal), "API errors exposed the key or hid the HTTP status.");
            }
            Check(rejected && calls == 1, "An authentication error was accepted or automatically retried.");
        });

        await TestAsync("LLM tests reject empty or invalid responses and distinguish timeout from cancellation", async () =>
        {
            var profile = new LlmConnectionProfile("https://api.example.test/messages", "test-model", "demo-key");
            foreach (string json in new[] { """{"content":[]}""", "[]", """{"content":[{"type":42,"text":"Unexpected"}]}""" })
            {
                using var empty = new HttpClient(new LlmTestHandler((_, _) => Task.FromResult(LlmReply(json))));
                await ThrowsAsync<InvalidDataException>(() => new LlmConnectionService(empty).TestAsync(LlmProvider.Claude, profile, "Hello", default));
            }
            using var invalid = new HttpClient(new LlmTestHandler((_, _) => Task.FromResult(LlmReply("not json"))));
            await ThrowsAsync<JsonException>(() => new LlmConnectionService(invalid).TestAsync(LlmProvider.Claude, profile, "Hello", default));
            using var timeout = new HttpClient(new LlmTestHandler((_, _) => Task.FromException<HttpResponseMessage>(new TaskCanceledException())));
            await ThrowsAsync<TimeoutException>(() => new LlmConnectionService(timeout).TestAsync(LlmProvider.Claude, profile, "Hello", default));
            using var blocked = new HttpClient(new LlmTestHandler(async (_, token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return LlmReply("{}");
            }));
            using var cancel = new CancellationTokenSource();
            var test = new LlmConnectionService(blocked).TestAsync(LlmProvider.Claude, profile, "Hello", cancel.Token);
            cancel.Cancel();
            await ThrowsAsync<OperationCanceledException>(() => test);
        });

        await TestAsync("LLM dialog keeps edits across providers, saves selection and keys, shows a response, and cancels on close", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "llm dialog", "config.json"));
            using var client = new HttpClient(new LlmTestHandler((_, _) =>
                Task.FromResult(LlmReply("""{"content":[{"type":"text","text":"SeaClear connection successful."}],"output":[{"content":[{"type":"output_text","text":"SeaClear connection successful."}]}]}"""))));
            var dialog = new LlmConnectionWindow(store, new LlmConnectionService(client));
            try
            {
                dialog.Show();
                dialog.UriText.Text = "https://openai.example.test/responses";
                dialog.ModelText.Text = "openai-test-model";
                dialog.AccessKeyBox.Password = "demo-openai-key";
                dialog.ProviderChoice.SelectedItem = LlmProvider.Claude;
                dialog.UriText.Text = "https://claude.example.test/messages";
                dialog.ModelText.Text = "claude-test-model";
                dialog.AccessKeyBox.Password = "demo-claude-key";
                dialog.ProviderChoice.SelectedItem = LlmProvider.OpenAI;
                Check(dialog.ModelText.Text == "openai-test-model" && dialog.AccessKeyBox.Password == "demo-openai-key",
                    "Switching providers discarded the unsaved OpenAI fields.");
                dialog.ProviderChoice.SelectedItem = LlmProvider.Claude;
                dialog.TestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.TestTask;
                Check(dialog.ResponseText.Text == "SeaClear connection successful." && !File.Exists(store.FilePath)
                    && dialog.TestButton.IsEnabled && !dialog.CancelTestButton.IsEnabled,
                    "Testing did not show a response, saved implicitly, or left controls disabled.");
                dialog.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var saved = store.Load();
                Check(saved.SelectedProvider == LlmProvider.Claude && saved.OpenAI.AccessKey == "demo-openai-key"
                    && saved.Claude.Model == "claude-test-model" && saved.Claude.AccessKey == "demo-claude-key"
                    && saved.Claude.ConnectionVerified == true && saved.OpenAI.ConnectionVerified is null,
                    "The dialog did not save both profiles and the selection.");
                dialog.ProviderChoice.SelectedItem = LlmProvider.OpenAI;
                dialog.TestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.TestTask;
                dialog.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(store.Load().RequestProviders().Length == 2, "Successful tests did not persist both working connections.");
                dialog.ModelText.Text = "different-model";
                dialog.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(store.Load().OpenAI.ConnectionVerified is null && store.Load().RequestProviders()
                    .SequenceEqual(new[] { LlmProvider.Claude }), "Changing a tested model kept its obsolete verification.");
            }
            finally { dialog.Close(); }
            using var blocked = new HttpClient(new LlmTestHandler(async (_, token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return LlmReply("{}");
            }));
            var pending = new LlmConnectionWindow(store, new LlmConnectionService(blocked));
            try
            {
                pending.Show();
                pending.TestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(pending.CancelTestButton.IsEnabled && !pending.ProfileFields.IsEnabled, "Pending test did not enable cancel.");
                pending.Close();
                await pending.TestTask;
                Check(pending.ConnectionStatus.Text == "Connection test canceled.", "Closing did not cancel the pending API request.");
            }
            finally { pending.Close(); }
        });

        await TestAsync("A failed saved connection test removes only that provider from request choices", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "llm failed test", "config.json"));
            store.Save(new()
            {
                OpenAI = new("https://openai.example.test/responses", "openai-test", "demo-openai-key", true),
                Claude = new("https://claude.example.test/messages", "claude-test", "demo-claude-key", true)
            });
            using var client = new HttpClient(new LlmTestHandler((_, _) =>
                Task.FromResult(LlmReply("""{"error":{"message":"Unauthorized"}}""", HttpStatusCode.Unauthorized))));
            var dialog = new LlmConnectionWindow(store, new LlmConnectionService(client));
            try
            {
                dialog.Show();
                dialog.TestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.TestTask;
                Check(store.Load().OpenAI.ConnectionVerified == true, "Testing saved changes without consent.");
                dialog.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(store.Load().OpenAI.ConnectionVerified == false && store.Load().RequestProviders()
                    .SequenceEqual(new[] { LlmProvider.Claude }), "The failed provider remained available, or a working alternative was lost.");
            }
            finally { dialog.Close(); }
        });

        await TestAsync("AI group configures LLMs without media, supports standalone photos, and reuses its owned dialog", async () =>
        {
            var window = new MainWindow
            {
                ConnectionStore = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "header llm", "config.json"))
            };
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                var button = (Button)window.FindName("LlmConnectionButton");
                var aiGroup = (Border)window.FindName("AiGroup");
                var identify = (Button)window.FindName("IdentifyButton");
                var restoration = (Button)window.FindName("LlmPromptButton");
                Check(window.Editor.IsEmpty && aiGroup.IsVisible && button.IsVisible && button.IsEnabled
                    && Equals(button.Content, "Configure LLM") && button.IsDescendantOf(aiGroup)
                    && identify.IsVisible && !identify.IsEnabled && restoration.IsVisible && !restoration.IsEnabled,
                    "The AI group was missing, connection setup required media, or a media action was enabled without media.");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var dialog = window.ConnectionWindow;
                Check(dialog is { IsVisible: true } && dialog.Owner == window, "The connection dialog did not open with its owner.");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(window.OwnedWindows.OfType<LlmConnectionWindow>().Count() == 1, "A second connection dialog opened.");
                await window.Editor.LoadAsync(CreateFixture("ai-header-standalone.png", 32, 24));
                await WaitForPreview(window.Editor);
                Check(!((Border)window.FindName("FilesGroup")).IsVisible && aiGroup.IsVisible
                    && identify.IsVisible && identify.IsEnabled && restoration.IsVisible && restoration.IsEnabled,
                    "AI actions were unavailable for a standalone photo without a folder.");
                window.Close();
                Check(!dialog!.IsVisible && window.ConnectionWindow is null, "The connection dialog survived its owner's close.");
            }
            finally { window.Close(); }
        });
    }
}
