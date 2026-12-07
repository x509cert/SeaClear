using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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
        await RunBrowserAuthorizationTests();
        await RunChatGptSignInTests();
        await RunModelCatalogTests();
        Test("LLM config keeps all profiles and selection, encrypts keys, and upgrades older provider configs", () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "llm config", "config.json"));
            var defaults = store.Load();
            var settings = defaults with
            {
                SelectedProvider = LlmProvider.Gemini,
                OpenAI = new("https://openai.example.test/responses", "openai-test-model", "demo-openai-access-key", true),
                Claude = new("https://claude.example.test/messages", "claude-test-model", "demo-claude-access-key", false),
                XAI = new("https://xai.example.test/responses", "grok-4-fast", "demo-xai-access-key", true),
                Gemini = new("https://gemini.example.test/interactions", "gemini-4-argon", "demo-gemini-access-key", true)
            };
            store.Save(settings);
            string json = File.ReadAllText(store.FilePath);
            Check(store.Load() == settings && !json.Contains(settings.OpenAI.AccessKey, StringComparison.Ordinal)
                && !json.Contains(settings.Claude.AccessKey, StringComparison.Ordinal)
                && !json.Contains(settings.XAI.AccessKey, StringComparison.Ordinal)
                && !json.Contains(settings.Gemini.AccessKey, StringComparison.Ordinal)
                && json.Contains("EncryptedAccessKey", StringComparison.Ordinal),
                "Config did not round-trip all profiles and selection without plaintext keys.");
            Throws<ArgumentException>(() => store.Save(settings with { Claude = settings.Claude with { Uri = "http://insecure.example.test" } }));
            Check(File.ReadAllText(store.FilePath) == json, "Invalid settings replaced the saved config.");
            Throws<ArgumentException>(() => store.Save(settings with { XAI = settings.XAI with { Model = "" } }));
            Check(File.ReadAllText(store.FilePath) == json, "An invalid xAI profile replaced the saved config.");
            Throws<ArgumentException>(() => store.Save(settings with { Gemini = settings.Gemini with { Model = "" } }));
            Check(File.ReadAllText(store.FilePath) == json, "An invalid Gemini profile replaced the saved config.");
            var legacy = System.Text.Json.Nodes.JsonNode.Parse(json)!;
            legacy["SelectedProvider"] = "OpenRouter";
            legacy["OpenRouter"] = new System.Text.Json.Nodes.JsonObject { ["EncryptedAccessKey"] = "ignored" };
            ((System.Text.Json.Nodes.JsonObject)legacy["General"]!).Remove("WarnOnUnsavedEdits");
            ((System.Text.Json.Nodes.JsonObject)legacy).Remove("MarineLifeLocations");
            File.WriteAllText(store.FilePath, legacy.ToJsonString());
            var migrated = store.Load();
            Check(migrated == (settings with { SelectedProvider = LlmProvider.OpenAI }) && migrated.General.WarnOnUnsavedEdits,
                "An obsolete default or missing exit preference discarded saved settings.");
            store.Save(migrated);
            Check(!File.ReadAllText(store.FilePath).Contains("OpenRouter"), "The retired provider was written back.");
            store.ChangeMarineLifeLocation("Palau", add: true);
            var withSite = store.Load();
            Check(withSite.MarineLifeLocations.SequenceEqual(["Palau"])
                && (withSite with { MarineLifeLocations = migrated.MarineLifeLocations }) == migrated,
                "Saving the first dive site changed settings from the older config.");
            ((System.Text.Json.Nodes.JsonObject)legacy["OpenAI"]!).Remove("ConnectionVerified");
            ((System.Text.Json.Nodes.JsonObject)legacy["Claude"]!).Remove("ConnectionVerified");
            ((System.Text.Json.Nodes.JsonObject)legacy).Remove("XAI");
            ((System.Text.Json.Nodes.JsonObject)legacy).Remove("Gemini");
            ((System.Text.Json.Nodes.JsonObject)legacy).Remove("OpenRouter");
            legacy["SelectedProvider"] = "Claude";
            File.WriteAllText(store.FilePath, legacy.ToJsonString());
            var loadedLegacy = store.Load();
            Check(loadedLegacy.OpenAI.ConnectionVerified is null && loadedLegacy.Claude.ConnectionVerified is null
                && loadedLegacy.RequestProviders().SequenceEqual(new[] { LlmProvider.Claude })
                && loadedLegacy.OpenAI == (settings.OpenAI with { ConnectionVerified = null })
                && loadedLegacy.Claude == (settings.Claude with { ConnectionVerified = null })
                && loadedLegacy.XAI == defaults.XAI && loadedLegacy.Gemini == defaults.Gemini,
                "Older config files did not retain their selected usable connection.");
            store.Save(loadedLegacy);
            Check(store.Load() == loadedLegacy, "Adding default profiles did not preserve older profiles.");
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

        await TestAsync("OpenAI, Claude, xAI, and Gemini connection tests use their own endpoint, auth and payload, and extract text responses", async () =>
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
                if (calls == 3)
                {
                    Check(request.RequestUri == new Uri("https://xai.example.test/responses")
                        && request.Headers.Authorization?.Scheme == "Bearer"
                        && request.Headers.Authorization.Parameter == "demo-xai-access-key"
                        && !request.Headers.Contains("x-api-key") && root.GetProperty("model").GetString() == "custom-grok"
                        && root.GetProperty("input").GetString() == "Say hello." && !root.GetProperty("store").GetBoolean(),
                        "xAI did not use its own edited endpoint, model, bearer key, or Responses payload.");
                    return LlmReply("""{"output":[{"type":"reasoning","summary":[]},{"type":"message","content":[{"type":"output_text","text":"Hello from Grok"}]}]}""");
                }
                if (calls == 4)
                {
                    Check(request.RequestUri == new Uri("https://gemini.example.test/interactions")
                        && request.Headers.Authorization is null
                        && request.Headers.GetValues("x-goog-api-key").Single() == "demo-gemini-access-key"
                        && root.GetProperty("model").GetString() == "gemini-4-argon"
                        && root.GetProperty("input").GetString() == "Say hello."
                        && root.GetProperty("generation_config").GetProperty("max_output_tokens").GetInt32() > 0
                        && !root.GetProperty("store").GetBoolean(),
                        "Gemini did not use its own endpoint, model, x-goog-api-key header, or Interactions payload.");
                    return LlmReply("""{"steps":[{"type":"thought","content":[{"type":"thought","summary":"ignored"}]},{"type":"model_output","content":[{"type":"text","text":"Hello from Gemini"}]}]}""");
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
            string xai = await service.TestAsync(LlmProvider.xAI,
                new("https://xai.example.test/responses", "custom-grok", "demo-xai-access-key"), "Say hello.", default);
            string gemini = await service.TestAsync(LlmProvider.Gemini,
                new("https://gemini.example.test/interactions", "gemini-4-argon", "demo-gemini-access-key"), "Say hello.", default);
            Check(openai == $"Hello{Environment.NewLine}SeaClear" && claude == "Hello from Claude"
                && xai == "Hello from Grok" && gemini == "Hello from Gemini" && calls == 4,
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

        await TestAsync("Image requests get a longer limit than text requests, and unexpected errors are logged locally", async () =>
        {
            Check(LlmConnectionService.TextTimeout == TimeSpan.FromSeconds(60) && LlmConnectionService.ImageTimeout >= TimeSpan.FromMinutes(3),
                "A long image reply would be cut off, or the connection test waits too long.");
            Check(!DiveClear.App.App.IsInteractive, "The test host was treated as the interactive application.");
            string log = Path.Combine(TemporaryDirectory, "error log", "errors.log");
            Check(DiveClear.App.App.LogUnexpectedError(new InvalidOperationException("first failure"), log) == log
                && DiveClear.App.App.LogUnexpectedError(new IOException("second failure"), log) == log,
                "An unexpected error could not be logged.");
            string text = await File.ReadAllTextAsync(log);
            Check(text.Contains("first failure", StringComparison.Ordinal) && text.Contains("second failure", StringComparison.Ordinal)
                && text.Contains("SeaClear", StringComparison.Ordinal), "The error log lost an entry or its version line.");
            Check(DiveClear.App.App.LogUnexpectedError(new IOException("unwritable"), Path.Combine(log, "inside-a-file.log")) is null,
                "A log that cannot be written was reported as written.");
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

        await TestAsync("The provider form stays compact when enlarged and its response fits above Save settings", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "llm response layout", "config.json"));
            var dialog = new LlmConnectionWindow(store, new LlmConnectionService());
            try
            {
                dialog.Show();
                dialog.ChatAccountChoice.Visibility = Visibility.Visible;
                dialog.DisconnectAccount.Visibility = Visibility.Visible;
                double defaultWidth = 0, defaultResponseY = 0;
                foreach (var size in new[] { new Size(dialog.Width, dialog.Height), new Size(1320, 940), new Size(780, 640), new Size(580, 640) })
                {
                    dialog.Width = size.Width;
                    dialog.Height = size.Height;
                    dialog.ResponseText.Text = string.Join(Environment.NewLine, Enumerable.Repeat("Connection test response.", 40));
                    await Task.Yield();
                    dialog.UpdateLayout();
                    var response = dialog.ResponseText.TransformToAncestor(dialog)
                        .TransformBounds(new Rect(dialog.ResponseText.RenderSize));
                    var save = dialog.SaveButton.TransformToAncestor(dialog)
                        .TransformBounds(new Rect(dialog.SaveButton.RenderSize));
                    var makeDefault = dialog.MakeDefaultButton.TransformToAncestor(dialog)
                        .TransformBounds(new Rect(dialog.MakeDefaultButton.RenderSize));
                    Check(Math.Abs(makeDefault.Top - save.Top) < 1 && save.Left - makeDefault.Right is >= 0 and <= 12,
                        $"Make Default is not beside Save settings at {size}.");
                    Check(response.Height >= 32 && response.Bottom <= save.Top - 6,
                        $"Response box is clipped by Save settings at {size}: response={response}, save={save}.");
                    Check(dialog.ProviderForm.ComputedVerticalScrollBarVisibility != Visibility.Visible,
                        $"The provider form shows a right-hand scrollbar at {size}.");
                    if (size.Width >= 1020)
                    {
                        Check(dialog.ProviderForm.ScrollableHeight < 1, $"The form requires scrolling at {size}.");
                        if (defaultWidth == 0)
                            (defaultWidth, defaultResponseY) = (dialog.UriText.ActualWidth, response.Top);
                        else
                            Check(dialog.UriText.ActualWidth <= defaultWidth + 16 && response.Top <= defaultResponseY + 1,
                                "Enlarging Configure stretched the fields or moved the response away from the test controls.");
                    }
                }
            }
            finally { dialog.Close(); }
        });

        await TestAsync("Dialog text and rich-text scrollbars expose working line arrows in both directions", async () =>
        {
            string lines = string.Join(Environment.NewLine, Enumerable.Repeat(new string('W', 160), 60));
            var text = new TextBox
            {
                Text = lines,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.NoWrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            var richText = new RichTextBox
            {
                Document = new System.Windows.Documents.FlowDocument(new System.Windows.Documents.Paragraph(
                    new System.Windows.Documents.Run(lines))),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            var panel = new Grid();
            panel.RowDefinitions.Add(new RowDefinition());
            panel.RowDefinitions.Add(new RowDefinition());
            panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
            var shortText = new TextBox
            {
                Text = lines,
                AcceptsReturn = true,
                Padding = new Thickness(6, 4, 6, 4),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            Grid.SetRow(richText, 1);
            Grid.SetRow(shortText, 2);
            panel.Children.Add(text);
            panel.Children.Add(richText);
            panel.Children.Add(shortText);
            var dialog = new Window { Width = 420, Height = 320, Content = panel, ShowInTaskbar = false };
            try
            {
                dialog.Show();
                await Task.Yield();
                dialog.UpdateLayout();
                foreach (var control in new Control[] { text, richText })
                {
                    var viewer = FindVisuals<ScrollViewer>(control).First();
                    var bar = FindVisuals<System.Windows.Controls.Primitives.ScrollBar>(control)
                        .Single(value => value.Orientation == Orientation.Vertical);
                    var up = (System.Windows.Controls.Primitives.RepeatButton)bar.Template.FindName("DecreaseLine", bar);
                    var down = (System.Windows.Controls.Primitives.RepeatButton)bar.Template.FindName("IncreaseLine", bar);
                    Check(up is { IsVisible: true, ActualHeight: > 0 } && down is { IsVisible: true, ActualHeight: > 0 }
                        && FindVisuals<System.Windows.Shapes.Path>(up).Any()
                        && FindVisuals<System.Windows.Shapes.Path>(down).Any()
                        && up.Command == System.Windows.Controls.Primitives.ScrollBar.LineUpCommand
                        && down.Command == System.Windows.Controls.Primitives.ScrollBar.LineDownCommand,
                        $"{control.GetType().Name} did not show line-scrolling arrow buttons.");
                    viewer.ScrollToTop();
                    dialog.UpdateLayout();
                    ((System.Windows.Input.RoutedCommand)down.Command).Execute(null, down);
                    dialog.UpdateLayout();
                    Check(viewer.VerticalOffset > 0 && viewer.VerticalOffset < viewer.ViewportHeight,
                        $"{control.GetType().Name} down arrow did not scroll by less than one page.");
                    ((System.Windows.Input.RoutedCommand)up.Command).Execute(null, up);
                    dialog.UpdateLayout();
                    Check(viewer.VerticalOffset == 0, $"{control.GetType().Name} up arrow did not reverse the line scroll.");
                }
                var horizontal = FindVisuals<System.Windows.Controls.Primitives.ScrollBar>(text)
                    .Single(value => value.Orientation == Orientation.Horizontal);
                var left = (System.Windows.Controls.Primitives.RepeatButton)horizontal.Template.FindName("DecreaseLine", horizontal);
                var right = (System.Windows.Controls.Primitives.RepeatButton)horizontal.Template.FindName("IncreaseLine", horizontal);
                Check(left is { IsVisible: true, ActualWidth: > 0 } && right is { IsVisible: true, ActualWidth: > 0 }
                    && left.Command == System.Windows.Controls.Primitives.ScrollBar.LineLeftCommand
                    && right.Command == System.Windows.Controls.Primitives.ScrollBar.LineRightCommand,
                    "Horizontal text scrolling did not have left/right step arrows.");
                var textViewer = FindVisuals<ScrollViewer>(text).First();
                ((System.Windows.Input.RoutedCommand)right.Command).Execute(null, right);
                dialog.UpdateLayout();
                Check(textViewer.HorizontalOffset > 0 && textViewer.HorizontalOffset < textViewer.ViewportWidth,
                    "The right arrow did not scroll horizontally by one step.");
                ((System.Windows.Input.RoutedCommand)left.Command).Execute(null, left);
                dialog.UpdateLayout();
                Check(textViewer.HorizontalOffset == 0, "The left arrow did not reverse the horizontal step.");
                var shortBar = FindVisuals<System.Windows.Controls.Primitives.ScrollBar>(shortText)
                    .Single(value => value.Orientation == Orientation.Vertical);
                var shortUp = (System.Windows.Controls.Primitives.RepeatButton)shortBar.Template.FindName("DecreaseLine", shortBar);
                var shortDown = (System.Windows.Controls.Primitives.RepeatButton)shortBar.Template.FindName("IncreaseLine", shortBar);
                Check(shortUp.IsVisible && shortDown.IsVisible && shortUp.ActualHeight > 0 && shortDown.ActualHeight > 0
                    && shortUp.TranslatePoint(new Point(0, shortUp.ActualHeight), shortBar).Y
                        <= shortDown.TranslatePoint(new Point(), shortBar).Y
                    && shortDown.TranslatePoint(new Point(0, shortDown.ActualHeight), shortBar).Y <= shortBar.ActualHeight,
                    "The line arrows overlapped or extended outside a short dialog text box.");
            }
            finally { dialog.Close(); }
        });

        await TestAsync("LLM dialog offers editable provider models, keeps edits, saves selection and keys, and cancels on close", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "llm dialog", "config.json"));
            using var client = new HttpClient(new LlmTestHandler((_, _) =>
                Task.FromResult(LlmReply("""{"content":[{"type":"text","text":"SeaClear connection successful."}],"output":[{"content":[{"type":"output_text","text":"SeaClear connection successful."}]}]}"""))));
            var dialog = new LlmConnectionWindow(store, new LlmConnectionService(client));
            try
            {
                dialog.Show();
                Check(dialog.UseImageChoice.IsChecked == true && Equals(dialog.UseImageChoice.Content, "Use Image"),
                    "Use Image was not enabled and checked by default.");
                Check(dialog.ModelText.IsEditable && dialog.ModelText.Text == "gpt-6-luna"
                    && dialog.ModelText.Items.Count == 6
                    && dialog.ModelText.Items.Cast<LlmConnectionWindow.ModelChoice>().All(choice => choice.Value.Length > 0),
                    "OpenAI model suggestions, descriptions, or the new default were missing.");
                dialog.ModelText.SelectedValue = "gpt-6.2-sol";
                Check(dialog.ModelText.Text == "gpt-6.2-sol",
                    "Choosing a suggested model put its description into the model ID.");
                dialog.UriText.Text = "https://openai.example.test/responses";
                dialog.ModelText.Text = "openai-test-model";
                dialog.AccessKeyBox.Password = "demo-openai-key";
                dialog.ProviderChoice.SelectedValue = LlmProvider.Claude;
                Check(dialog.ModelText.Text == "claude-open-5-5" && dialog.ModelText.Items.Count == 4
                    && dialog.ModelText.Items.Cast<LlmConnectionWindow.ModelChoice>().All(choice => choice.Key.StartsWith("claude-", StringComparison.Ordinal)),
                    "Claude did not offer its own suggestions or retain its unlisted default as an editable ID.");
                dialog.ModelText.SelectedValue = "claude-opus-5-5";
                Check(dialog.ModelText.Text == "claude-opus-5-5",
                    "Choosing a Claude model did not fill its model ID.");
                dialog.UriText.Text = "https://claude.example.test/messages";
                dialog.ModelText.Text = "claude-test-model";
                dialog.AccessKeyBox.Password = "demo-claude-key";
                dialog.ProviderChoice.SelectedValue = LlmProvider.OpenAI;
                Check(dialog.ModelText.Text == "openai-test-model" && dialog.AccessKeyBox.Password == "demo-openai-key",
                    "Switching providers discarded the unsaved OpenAI fields.");
                dialog.ProviderChoice.SelectedValue = LlmProvider.Claude;
                dialog.TestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.TestTask;
                Check(dialog.ResponseText.Text == "SeaClear connection successful." && !File.Exists(store.FilePath)
                    && dialog.ConnectionStatus.Text.StartsWith("Claude responded successfully in ", StringComparison.Ordinal)
                    && dialog.ConnectionStatus.Text.EndsWith(" s. Save settings to keep this connection.", StringComparison.Ordinal)
                    && dialog.TestButton.IsEnabled && !dialog.CancelTestButton.IsEnabled,
                    "Testing did not show a response with elapsed time, saved implicitly, or left controls disabled.");
                dialog.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(dialog.ConnectionStatus.Text == "Saved all profiles.",
                    "Save status included redundant default LLM details.");
                var saved = store.Load();
                Check(saved.SelectedProvider == LlmProvider.OpenAI && saved.OpenAI.AccessKey == "demo-openai-key"
                    && saved.Claude.Model == "claude-test-model" && saved.Claude.AccessKey == "demo-claude-key"
                    && saved.Claude.ConnectionVerified == true && saved.OpenAI.ConnectionVerified is null,
                    "The dialog did not save both profiles and the selection.");
                dialog.ProviderChoice.SelectedValue = LlmProvider.OpenAI;
                dialog.TestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.TestTask;
                dialog.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(store.Load().RequestProviders().Length == 2, "Successful tests did not persist both working connections.");
                dialog.ModelText.ApplyTemplate();
                var modelEditor = (TextBox)dialog.ModelText.Template.FindName("PART_EditableTextBox", dialog.ModelText);
                modelEditor.Text = "different-model";
                await Task.Yield();
                dialog.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(store.Load().OpenAI.Model == "different-model" && store.Load().OpenAI.ConnectionVerified is null
                    && store.Load().RequestProviders().SequenceEqual(new[] { LlmProvider.Claude }),
                    "Typing a custom model ID was not saved or kept its obsolete verification.");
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
                Check(pending.CancelTestButton.IsEnabled && !pending.ProfileFields.IsEnabled && !pending.MakeDefaultButton.IsEnabled,
                    "Pending test did not enable cancel or disabled default selection.");
                pending.Close();
                await pending.TestTask;
                Check(pending.ConnectionStatus.Text == "Connection test canceled." && pending.MakeDefaultButton.IsEnabled,
                    "Closing did not cancel the pending API request or restore default selection.");
            }
            finally { pending.Close(); }
        });

        Test("Make Default sets and saves the default without closing or making a request, and ordinary saves preserve the default", () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "explicit llm default", "config.json"));
            store.Save(new()
            {
                OpenAI = new("https://openai.example.test/responses", "openai-test", "demo-openai-key", true),
                Claude = new("https://claude.example.test/messages", "claude-test", "demo-claude-key", true)
            });
            int calls = 0;
            using var client = new HttpClient(new LlmTestHandler((_, _) =>
            {
                calls++;
                return Task.FromResult(LlmReply("{}"));
            }));
            var service = new LlmConnectionService(client);
            var dialog = new LlmConnectionWindow(store, service);
            try
            {
                dialog.Show();
                dialog.ProviderChoice.SelectedValue = LlmProvider.Claude;
                dialog.ModelText.SelectedValue = "claude-sonnet-5-5";
                dialog.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(store.Load().SelectedProvider == LlmProvider.OpenAI && store.Load().Claude.Model == "claude-sonnet-5-5",
                    "Saving an alternative profile replaced the default or lost the selected model.");
                var previous = store.Load();
                static string[] Labels(LlmConnectionWindow window)
                {
                    window.UpdateLayout();
                    return FindVisuals<TextBlock>(window.ProviderChoice).Select(text => text.Text).ToArray();
                }
                Check(Labels(dialog).First() == "OpenAI (default)" && !Labels(dialog).Contains("Claude (default)"),
                    "Selecting and saving an alternative profile moved the default marker.");
                dialog.ModelText.Text = "";
                dialog.MakeDefaultButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(dialog.IsVisible && store.Load() == previous,
                    "An invalid default closed the dialog or changed saved settings.");
                dialog.ModelText.Text = "claude-sonnet-5-5";
                dialog.UpdateLayout();
                Check(dialog.ResponseText.ActualHeight >= 60,
                    "The LLM connection dialog had too little room for Response.");
                dialog.Width = dialog.MinWidth;
                dialog.Height = dialog.MinHeight;
                dialog.UpdateLayout();
                Check(dialog.MakeDefaultButton.TranslatePoint(new Point(dialog.MakeDefaultButton.ActualWidth, 0), dialog).X <= dialog.ActualWidth
                    && dialog.ResponseText.ActualHeight >= 60
                    && Math.Abs(dialog.TestButton.TranslatePoint(new Point(), dialog).X
                        - dialog.UseImageChoice.TranslatePoint(new Point(), dialog).X) < 1
                    && Math.Abs(dialog.TestButton.TranslatePoint(new Point(), dialog).X
                        - dialog.ResponseText.TranslatePoint(new Point(), dialog).X) < 1,
                    "Make Default was clipped, Response collapsed, or the test buttons did not align with Use Image and Response.");
                dialog.MakeDefaultButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var saved = store.Load();
                Check(Labels(dialog).First() == "OpenAI" && Labels(dialog).Contains("Claude (default)"),
                    "Making Claude default did not move the marker while keeping OpenAI first.");
                Check(saved.SelectedProvider == LlmProvider.Claude && saved.Claude.Model == "claude-sonnet-5-5"
                    && saved.OpenAI.Model == "openai-test" && saved.Claude.AccessKey == "demo-claude-key"
                    && dialog.IsVisible && calls == 0,
                    "Make Default did not persist while keeping the dialog open, altered the other profile, or sent data.");
            }
            finally { dialog.Close(); }
            var reopened = new LlmConnectionWindow(store, service);
            try
            {
                reopened.Show();
                Check(Equals(reopened.ProviderChoice.SelectedValue, LlmProvider.Claude)
                    && reopened.ModelText.Text == "claude-sonnet-5-5" && calls == 0,
                    "Reopening did not restore the explicit default provider and model, or sent a request.");
                reopened.ProviderChoice.SelectedValue = LlmProvider.OpenAI;
                reopened.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(reopened.IsVisible && store.Load().SelectedProvider == LlmProvider.Claude,
                    "Ordinary saving closed the dialog or changed the explicit default.");
            }
            finally { reopened.Close(); }
        });

        await TestAsync("xAI configuration keeps model overrides, tests its profile, and makes it default without changing other providers", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "xai dialog", "config.json"));
            var original = new LlmConnectionSettings
            {
                OpenAI = new("https://openai.example.test/responses", "openai-test", "demo-openai-key"),
                Claude = new("https://claude.example.test/messages", "claude-test", "demo-claude-key")
            };
            store.Save(original);
            int calls = 0;
            using var client = new HttpClient(new LlmTestHandler(async (request, token) =>
            {
                calls++;
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Check(request.RequestUri == new Uri("https://xai.example.test/responses")
                    && request.Headers.Authorization?.Parameter == "demo-xai-key"
                    && body.RootElement.GetProperty("model").GetString() == "grok-4-fast",
                    "The xAI connection test did not use the displayed profile.");
                return LlmReply("""{"output":[{"content":[{"type":"output_text","text":"Grok connected."}]}]}""");
            }));
            var dialog = new LlmConnectionWindow(store, new LlmConnectionService(client));
            try
            {
                dialog.Show();
                dialog.ProviderChoice.SelectedValue = LlmProvider.xAI;
                Check(dialog.UriText.Text == "https://api.x.ai/v1/responses" && dialog.ModelText.Text == "grok-4-fast"
                    && dialog.ModelText.Items.Cast<LlmConnectionWindow.ModelChoice>().Select(choice => choice.Key)
                        .SequenceEqual(new[] { "grok-4", "grok-4-fast", "grok-2-vision-1212", "grok-3", "grok-3-mini" }),
                    "The xAI endpoint, default, or ordered model suggestions were incorrect.");
                dialog.ModelText.SelectedValue = "grok-2-vision-1212";
                Check(dialog.ModelText.Text == "grok-2-vision-1212", "Selecting an xAI suggestion did not fill only its model ID.");
                dialog.UriText.Text = "https://xai.example.test/responses";
                dialog.ModelText.Text = "custom-grok";
                dialog.AccessKeyBox.Password = "demo-xai-key";
                dialog.ProviderChoice.SelectedValue = LlmProvider.OpenAI;
                dialog.ProviderChoice.SelectedValue = LlmProvider.xAI;
                Check(dialog.ModelText.Text == "custom-grok" && dialog.AccessKeyBox.Password == "demo-xai-key" && calls == 0,
                    "Switching providers lost the xAI override or sent an unexpected request.");
                dialog.ModelText.SelectedValue = "grok-4-fast";
                dialog.TestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.TestTask;
                Check(dialog.ResponseText.Text == "Grok connected." && store.Load() == original,
                    "The xAI test did not show its response or saved changes implicitly.");
                dialog.MakeDefaultButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var saved = store.Load();
                Check(saved.SelectedProvider == LlmProvider.xAI && saved.XAI.Model == "grok-4-fast"
                    && saved.XAI.AccessKey == "demo-xai-key" && saved.XAI.ConnectionVerified == true
                    && saved.OpenAI == original.OpenAI && saved.Claude == original.Claude
                    && dialog.IsVisible && calls == 1,
                    "Making xAI default did not preserve all profiles and test status, stay open, or keep requests explicit.");
            }
            finally { dialog.Close(); }
        });

        await TestAsync("Gemini configuration keeps model overrides, tests its profile, and makes it default without changing other providers", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "gemini dialog", "config.json"));
            var original = new LlmConnectionSettings
            {
                OpenAI = new("https://openai.example.test/responses", "openai-test", "demo-openai-key"),
                Claude = new("https://claude.example.test/messages", "claude-test", "demo-claude-key"),
                XAI = new("https://xai.example.test/responses", "grok-4-fast", "demo-xai-key")
            };
            store.Save(original);
            int calls = 0;
            using var client = new HttpClient(new LlmTestHandler(async (request, token) =>
            {
                calls++;
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Check(request.RequestUri == new Uri("https://gemini.example.test/interactions")
                    && request.Headers.GetValues("x-goog-api-key").Single() == "demo-gemini-key"
                    && body.RootElement.GetProperty("model").GetString() == "gemini-4-argon",
                    "The Gemini connection test did not use the displayed profile.");
                return LlmReply("""{"steps":[{"type":"model_output","content":[{"type":"text","text":"Gemini connected."}]}]}""");
            }));
            var dialog = new LlmConnectionWindow(store, new LlmConnectionService(client));
            try
            {
                dialog.Show();
                dialog.ProviderChoice.SelectedValue = LlmProvider.Gemini;
                Check(dialog.UriText.Text == "https://generativelanguage.googleapis.com/v1/interactions"
                    && dialog.ModelText.Text == "gemini-4-argon"
                    && dialog.ModelText.Items.Cast<LlmConnectionWindow.ModelChoice>().Select(choice => choice.Key)
                        .SequenceEqual(new[] { "gemini-4-carbon", "gemini-4-neon", "gemini-4-hydrogen", "gemini-4-argon", "gemini-3.8-flash", "gemini-3.5-flash-lite" }),
                    "The Gemini endpoint, default, or ordered model suggestions were incorrect.");
                dialog.ModelText.SelectedValue = "gemini-3.5-flash-lite";
                Check(dialog.ModelText.Text == "gemini-3.5-flash-lite", "Selecting a Gemini suggestion did not fill only its model ID.");
                dialog.UriText.Text = "https://gemini.example.test/interactions";
                dialog.ModelText.Text = "custom-gemini";
                dialog.AccessKeyBox.Password = "demo-gemini-key";
                dialog.ProviderChoice.SelectedValue = LlmProvider.OpenAI;
                dialog.ProviderChoice.SelectedValue = LlmProvider.Gemini;
                Check(dialog.ModelText.Text == "custom-gemini" && dialog.AccessKeyBox.Password == "demo-gemini-key" && calls == 0,
                    "Switching providers lost the Gemini override or sent an unexpected request.");
                dialog.ModelText.SelectedValue = "gemini-4-argon";
                dialog.TestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.TestTask;
                Check(dialog.ResponseText.Text == "Gemini connected." && store.Load() == original,
                    "The Gemini test did not show its response or saved changes implicitly.");
                dialog.MakeDefaultButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var saved = store.Load();
                Check(saved.SelectedProvider == LlmProvider.Gemini && saved.Gemini.Model == "gemini-4-argon"
                    && saved.Gemini.AccessKey == "demo-gemini-key" && saved.Gemini.ConnectionVerified == true
                    && saved.OpenAI == original.OpenAI && saved.Claude == original.Claude && saved.XAI == original.XAI
                    && dialog.IsVisible && calls == 1,
                    "Making Gemini default did not preserve all profiles and test status, stay open, or keep requests explicit.");
            }
            finally { dialog.Close(); }
        });

        await TestAsync("Connection test Use Image sends the SeaClear PNG icon by default and supports text-only when unchecked", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "llm use image", "config.json"));
            store.Save(new()
            {
                SelectedProvider = LlmProvider.Gemini,
                OpenAI = new("https://openai.example.test/responses", "gpt-6-luna", "demo-openai-key"),
                Claude = new("https://claude.example.test/messages", "claude-opus-5-5", "demo-claude-key"),
                XAI = new("https://xai.example.test/responses", "grok-4-fast", "demo-xai-key"),
                Gemini = new("https://gemini.example.test/interactions", "gemini-4-argon", "demo-gemini-key")
            });
            byte[] expectedPng = LlmConnectionService.CreateTestImage();
            var receivedImages = new List<(string Host, bool HasImage, string? Mime, int Width, int Height, bool MatchesIcon)>();
            using var client = new HttpClient(new LlmTestHandler(async (request, token) =>
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                var root = body.RootElement;
                string? imageBase64 = null, mime = null;
                if (request.RequestUri!.Host == "claude.example.test")
                {
                    var content = root.GetProperty("messages")[0].GetProperty("content");
                    if (content.ValueKind == JsonValueKind.Array)
                    {
                        var source = content[0].GetProperty("source");
                        mime = source.GetProperty("media_type").GetString();
                        imageBase64 = source.GetProperty("data").GetString();
                    }
                }
                else if (request.RequestUri.Host == "gemini.example.test")
                {
                    var input = root.GetProperty("input");
                    if (input.ValueKind == JsonValueKind.Array)
                    {
                        Check(input[0].GetProperty("type").GetString() == "user_input", "Gemini test image did not use a user_input step.");
                        var imagePart = input[0].GetProperty("content")[1];
                        mime = imagePart.GetProperty("mime_type").GetString();
                        imageBase64 = imagePart.GetProperty("data").GetString();
                    }
                }
                else
                {
                    var input = root.GetProperty("input");
                    if (input.ValueKind == JsonValueKind.Array)
                    {
                        string url = input[0].GetProperty("content")[1].GetProperty("image_url").GetString()!;
                        int comma = url.IndexOf(',');
                        mime = url["data:".Length..url.IndexOf(';')];
                        imageBase64 = url[(comma + 1)..];
                    }
                }
                if (imageBase64 is not null)
                {
                    byte[] raw = Convert.FromBase64String(imageBase64);
                    var decoded = Decode(raw);
                    receivedImages.Add((request.RequestUri.Host, true, mime, decoded.PixelWidth, decoded.PixelHeight, raw.SequenceEqual(expectedPng)));
                }
                else
                    receivedImages.Add((request.RequestUri.Host, false, null, 0, 0, false));
                return LlmReply("""{"content":[{"type":"text","text":"ok"}],"output":[{"content":[{"type":"output_text","text":"ok"}]}],"steps":[{"type":"model_output","content":[{"type":"text","text":"ok"}]}]}""");
            }));
            var dialog = new LlmConnectionWindow(store, new LlmConnectionService(client));
            try
            {
                dialog.Show();
                Check(dialog.UseImageChoice.IsChecked == true
                    && dialog.TestMessage.Text == LlmConnectionService.ImageTestPrompt,
                    "Use Image was not checked by default or did not ask about the image.");
                foreach (var provider in Enum.GetValues<LlmProvider>())
                {
                    dialog.ProviderChoice.SelectedValue = provider;
                    dialog.TestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await dialog.TestTask;
                }
                Check(receivedImages.Count == Enum.GetValues<LlmProvider>().Length && receivedImages.All(item => item.HasImage
                    && item.Mime == "image/png" && item.Width == 512 && item.Height == 512 && item.MatchesIcon),
                    "Use Image did not send the 512x512 SeaClear PNG icon to every provider.");
                dialog.UpdateTestImagePopup(new Point(20, 30));
                Check(dialog.TestImagePopup.IsOpen && dialog.TestImagePreview.Source is System.Windows.Media.Imaging.BitmapSource { PixelWidth: 512, PixelHeight: 512 }
                    && dialog.TestImagePopup.HorizontalOffset == 38 && dialog.TestImagePopup.VerticalOffset == 48,
                    "Hovering Response after a successful image test did not open the mouse-following image popup.");
                dialog.UpdateTestImagePopup(new Point(75, 40));
                Check(dialog.TestImagePopup.IsOpen && dialog.TestImagePopup.HorizontalOffset == 93 && dialog.TestImagePopup.VerticalOffset == 58,
                    "Moving the pointer over Response did not move the image popup.");
                dialog.ResponseText.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0)
                { RoutedEvent = UIElement.MouseLeaveEvent });
                Check(!dialog.TestImagePopup.IsOpen, "Leaving Response did not hide the image popup.");
                dialog.UseImageChoice.IsChecked = false;
                Check(dialog.TestMessage.Text == LlmConnectionService.TestPrompt,
                    "Unchecking Use Image did not restore the text-only default prompt.");
                dialog.TestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.TestTask;
                Check(receivedImages.Count == Enum.GetValues<LlmProvider>().Length + 1 && !receivedImages[^1].HasImage,
                    "Unchecking Use Image still sent an image.");
                dialog.UpdateTestImagePopup(new Point(20, 30));
                Check(!dialog.TestImagePopup.IsOpen, "Hovering Response after a text-only test opened the image popup.");
                dialog.UseImageChoice.IsChecked = true;
                Check(dialog.TestMessage.Text == LlmConnectionService.ImageTestPrompt,
                    "Re-enabling Use Image did not update the prompt to ask about the image.");
                dialog.TestMessage.Text = "Custom image question.";
                dialog.UseImageChoice.IsChecked = false;
                dialog.UseImageChoice.IsChecked = true;
                Check(dialog.TestMessage.Text == "Custom image question.",
                    "Toggling Use Image overwrote a custom test message.");
            }
            finally { dialog.Close(); }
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
                Check(dialog.ResponseText.Text.Contains("HTTP 401", StringComparison.Ordinal)
                    && dialog.ResponseText.Text.Contains("Unauthorized", StringComparison.Ordinal)
                    && dialog.ConnectionStatus.Text == "OpenAI connection test failed."
                    && store.Load().OpenAI.ConnectionVerified == true,
                    "A failed HTTP test did not write its HTTP warning to Response or saved changes without consent.");
                dialog.UpdateTestImagePopup(new Point(15, 15));
                Check(!dialog.TestImagePopup.IsOpen, "A failed HTTP test still opened the image hover popup.");
                dialog.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(store.Load().OpenAI.ConnectionVerified == false && store.Load().RequestProviders()
                    .SequenceEqual(new[] { LlmProvider.Claude }), "The failed provider remained available, or a working alternative was lost.");
            }
            finally { dialog.Close(); }
            using var emptyClient = new HttpClient(new LlmTestHandler((_, _) =>
                Task.FromResult(LlmReply("""{"status":"incomplete","incomplete_details":{"reason":"max_output_tokens"},"output":[]}"""))));
            var emptyDialog = new LlmConnectionWindow(store, new LlmConnectionService(emptyClient));
            try
            {
                emptyDialog.Show();
                emptyDialog.TestButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await emptyDialog.TestTask;
                Check(emptyDialog.ConnectionStatus.Text.Contains("no text response", StringComparison.Ordinal)
                    && emptyDialog.ConnectionStatus.Text.Contains("max_output_tokens", StringComparison.Ordinal)
                    && emptyDialog.TestButton.IsEnabled,
                    "An empty/incomplete response escaped Test Connection's error handling.");
            }
            finally { emptyDialog.Close(); }
        });

        await TestAsync("General saves keyframe visibility with other preferences and retains older choices", async () =>
        {
            string path = Path.Combine(TemporaryDirectory, "advanced preferences", "config.json");
            var store = new LlmConnectionStore(path);
            var window = new MainWindow { ConnectionStore = store };
            try
            {
                await ShowLinkedRgbWindowAsync(window);
                ((Button)window.FindName("LlmConnectionButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var dialog = window.ConnectionWindow!;
                dialog.GeneralTab.IsSelected = true;
                dialog.UpdateLayout();
                Check(dialog.ShowKeyframeOptionsChoice.IsVisible && dialog.ShowKeyframeOptionsChoice.IsChecked == false
                    && !window.Editor.ShowKeyframeOptions && !store.Load().Advanced.ShowKeyframeOptions
                    && dialog.SaveGeneralSettingsButton.IsDefault && !dialog.SaveButton.IsDefault,
                    "Keyframe options were not off by default on General.");
                var before = store.Load();
                Check(dialog.VideoEncoderChoice.SelectedIndex == 0 && window.Editor.UseHardwareEncoding, "Hardware encoding should be the default.");
                dialog.VideoEncoderChoice.SelectedIndex = 1;
                dialog.ShowKeyframeOptionsChoice.IsChecked = true;
                dialog.DefaultUnitsChoice.SelectedIndex = 1;
                Check(window.Editor.UseHardwareEncoding && !window.Editor.ShowKeyframeOptions && store.Load() == before,
                    "Unsaved General edits changed the editor or stored preferences.");
                dialog.SaveGeneralSettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(window.Editor.ShowKeyframeOptions && window.Editor.UnitIndex == 1
                    && !window.Editor.UseHardwareEncoding && window.Editor.UseDirectXExport
                    && store.Load() == (before with { General = before.General with { UseFeet = false, UseHardwareEncoding = false }, Advanced = new(true) }),
                    "General did not apply and save the preferences independently of DirectX color correction.");
                dialog.LlmTab.IsSelected = true;
                dialog.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                dialog.ExportTab.IsSelected = true;
                dialog.SaveExportDefaultsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                store.SaveYouTube(store.Load().YouTube with { DefaultDescription = "Saved separately" });
                Check(store.Load().Advanced.ShowKeyframeOptions && window.Editor.ShowKeyframeOptions,
                    "Saving another Configure section discarded keyframe visibility.");
                dialog.Close();

                var reopened = new LlmConnectionWindow(new LlmConnectionStore(path), new LlmConnectionService());
                try
                {
                    Check(reopened.ShowKeyframeOptionsChoice.IsChecked == true && reopened.VideoEncoderChoice.SelectedIndex == 1,
                        "Reopening Configure did not retain keyframe visibility and software encoding.");
                    reopened.ShowKeyframeOptionsChoice.IsChecked = false;
                    reopened.VideoEncoderChoice.SelectedIndex = 0;
                }
                finally { reopened.Close(); }
                Check(store.Load().Advanced.ShowKeyframeOptions, "Closing Configure saved an unchecked option without consent.");
                var restarted = new MainWindow { ConnectionStore = new LlmConnectionStore(path) };
                try
                {
                    Check(restarted.Editor.ShowKeyframeOptions && !restarted.Editor.UseHardwareEncoding,
                        "The new editor did not use the saved keyframe and encoder preferences.");
                }
                finally { restarted.Close(); }

                ((Button)window.FindName("LlmConnectionButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                dialog = window.ConnectionWindow!;
                dialog.GeneralTab.IsSelected = true;
                dialog.VideoEncoderChoice.SelectedIndex = 0;
                dialog.ShowKeyframeOptionsChoice.IsChecked = false;
                dialog.SaveGeneralSettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!window.Editor.ShowKeyframeOptions && !store.Load().Advanced.ShowKeyframeOptions
                    && window.Editor.UseHardwareEncoding && store.Load().General.UseHardwareEncoding,
                    "Restoring hardware encoding and disabling keyframe options did not apply and persist.");
            }
            finally { window.Close(); }
            var legacy = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            legacy.Remove("Advanced");
            legacy["General"]!.AsObject().Remove("UseHardwareEncoding");
            legacy["General"]!.AsObject().Remove("ShowPixelInspector");
            File.WriteAllText(path, legacy.ToJsonString());
            var olderSettings = new LlmConnectionStore(path).Load();
            Check(!olderSettings.Advanced.ShowKeyframeOptions && olderSettings.General.UseHardwareEncoding && olderSettings.General.ShowPixelInspector,
                "An older config did not retain the defaults for keyframe options, hardware encoding, and hover inspection.");
        });

        await TestAsync("Configure sits outside AI, works without media, and reuses its tabbed dialog", async () =>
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
                    && Equals(button.Content, "Configure") && !button.IsDescendantOf(aiGroup)
                    && identify.IsDescendantOf(aiGroup) && restoration.IsDescendantOf(aiGroup)
                    && Equals(restoration.Content, "Restoration Advice")
                    && identify.IsVisible && !identify.IsEnabled && restoration.IsVisible && !restoration.IsEnabled,
                    "Configure was inside AI, setup required media, or an AI action was misplaced or enabled without media.");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var dialog = window.ConnectionWindow;
                Check(dialog is { IsVisible: true } && dialog.Owner == window, "The connection dialog did not open with its owner.");
                static double Brightness(Brush brush)
                {
                    var color = ((SolidColorBrush)brush).Color;
                    return 0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B;
                }
                static bool Highlighted(TabItem selected, TabItem other) =>
                    Brightness(selected.Background) > Brightness(other.Background)
                    && Brightness(selected.Foreground) < Brightness(selected.Background);
                Check(dialog!.Title == "SeaClear | Configure"
                    && dialog.ConfigurationTabs.Items.Cast<TabItem>().Select(tab => tab.Header).SequenceEqual(new[] { "AI Provider", "YouTube", "Export", "General" })
                    && dialog.LlmTab.IsSelected && dialog.ProviderChoice.IsVisible && !dialog.ClientIdText.IsVisible
                    && Highlighted(dialog.LlmTab, dialog.YouTubeTab),
                    "Configure did not open with separate LLM and YouTube tabs.");
                dialog.UriText.Text = "https://unsaved.example.test/responses";
                dialog.GeneralTab.IsSelected = true;
                dialog.UpdateLayout();
                dialog.DefaultBlurSensitivity.Focus();
                Check(dialog.WarnOnUnsavedEditsChoice.IsChecked == true, "The exit warning was not enabled initially.");
                dialog.WarnOnUnsavedEditsChoice.IsChecked = false;
                Slider.IncreaseSmall.Execute(null, dialog.DefaultBlurSensitivity);
                Check(dialog.DefaultBlurSensitivity.Value == 4.25
                    && dialog.DefaultBlurSensitivityText.Text == $"Normal ({4.25:0.0#})",
                    "Default blur sensitivity did not increase by a quarter step with an exact label.");
                dialog.SaveGeneralSettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(window.ConnectionStore.Load().General is { BlurSensitivity: 4.25, WarnOnUnsavedEdits: false },
                    "The blur sensitivity or exit warning preference was not saved.");
                dialog.YouTubeTab.IsSelected = true;
                dialog.UpdateLayout();
                Check(dialog.ClientIdText.IsVisible && !dialog.ProviderChoice.IsVisible
                    && dialog.SaveYouTubeButton.IsDefault && !dialog.SaveButton.IsDefault
                    && Highlighted(dialog.YouTubeTab, dialog.LlmTab),
                    "Switching tabs did not expose YouTube settings with their own save action.");
                dialog.LlmTab.IsSelected = true;
                dialog.UpdateLayout();
                Check(dialog.UriText.Text == "https://unsaved.example.test/responses"
                    && window.ConnectionStore.Load().OpenAI.Uri != dialog.UriText.Text
                    && Highlighted(dialog.LlmTab, dialog.YouTubeTab),
                    "Switching configuration tabs lost unsaved fields or saved without consent.");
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
