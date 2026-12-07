using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using DiveClear.App;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task RunModelCatalogTests()
    {
        await TestAsync("Update Models discovers all saved catalogs, preserves drafts, and keeps working lists offline", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "model lists", "config.json"));
            var saved = new LlmConnectionSettings();
            foreach (var p in Enum.GetValues<LlmProvider>())
                saved = saved.WithProfile(p, saved.Profile(p) with { AccessKey = $"secret-test-{p}" });
            store.Save(saved);
            bool denyClaude = false;
            int calls = 0;
            LlmConnectionWindow? activeDialog = null;
            var loading = new HashSet<LlmProvider>();
            using var client = new HttpClient(new LlmTestHandler((request, token) =>
            {
                calls++;
                var uri = request.RequestUri!;
                var requestProvider = uri.Host switch
                {
                    "api.openai.com" => LlmProvider.OpenAI,
                    "api.anthropic.com" => LlmProvider.Claude,
                    "api.x.ai" => LlmProvider.xAI,
                    _ => LlmProvider.Gemini
                };
                Check(activeDialog is not null && activeDialog.ModelCatalogStatus.Text.Contains($"Loading {requestProvider} models")
                    && !activeDialog.UpdateModelsButton.IsEnabled,
                    "Model discovery started without showing which provider was loading in the shared status row.");
                loading.Add(requestProvider);
                Check(request.Method == HttpMethod.Get && request.Content is null && !uri.Query.Contains("secret"),
                    "Model discovery sent content or exposed credentials in the URI.");
                string json;
                if (uri.Host == "api.anthropic.com")
                {
                    Check(uri.AbsolutePath == "/v1/models" && request.Headers.GetValues("x-api-key").Single() == saved.Claude.AccessKey
                        && request.Headers.Contains("anthropic-version"), "Claude model authentication or path was incorrect.");
                    if (denyClaude) return Task.FromResult(LlmReply("{}", HttpStatusCode.Forbidden));
                    json = uri.Query switch
                    {
                        "" => """{"data":[{"id":"claude-one","display_name":"Claude One","created_at":"2026-10-01T00:00:00Z","max_input_tokens":200000,"max_tokens":64000,"capabilities":{"image_input":{"supported":true}},"lifecycle":"deprecated","retires_at":"2027-01-01T00:00:00Z"}],"has_more":true,"last_id":"next/one"}""",
                        "?after_id=next%2Fone" => """{"data":[{"id":"claude-two","display_name":"Claude Two","created_at":"1970-01-01T00:00:00Z","capabilities":{"image_input":{"supported":false}}}],"has_more":false}""",
                        _ => throw new InvalidOperationException("Unexpected Claude cursor.")
                    };
                }
                else if (uri.Host == "generativelanguage.googleapis.com")
                {
                    Check(uri.AbsolutePath == "/v1beta/models" && request.Headers.GetValues("x-goog-api-key").Single() == saved.Gemini.AccessKey,
                        "Gemini catalog route or authentication was incorrect.");
                    json = uri.Query switch
                    {
                        "" => """{"models":[{"name":"models/gem-test","description":"First Gemini","version":"001","inputTokenLimit":1048576,"outputTokenLimit":65536,"supportedGenerationMethods":["generateContent","countTokens"]}],"nextPageToken":"x+y"}""",
                        "?pageToken=x%2By" => """{"models":[{"name":"models/gemini-test-image","displayName":"Image Gemini"}]}""",
                        _ => throw new InvalidOperationException("Unexpected Gemini page token.")
                    };
                }
                else
                {
                    bool openai = uri.Host == "api.openai.com";
                    Check((openai || uri.Host == "api.x.ai") && uri.AbsolutePath == "/v1/models"
                        && request.Headers.Authorization?.Parameter == (openai ? saved.OpenAI : saved.XAI).AccessKey,
                        "OpenAI-compatible catalog route or bearer credential was incorrect.");
                    json = openai ? """{"data":[{"id":"open-test","owned_by":"OpenAI","created":1767225600,"shutdown_date":"2027-01-01"},{"id":"gpt-image-test","created":9223372036854775807,"context_length":-5},{"id":"embedding-test"},{"id":"dall-e-3"}]}"""
                        : """{"data":[{"id":"grok-test","owned_by":"xAI","created":1767225600,"context_length":131072,"prompt_text_token_price":12500,"completion_text_token_price":25000},{"id":"grok-imagine-image-test"}]}""";
                }
                return Task.FromResult(LlmReply(json));
            }));
            var service = new LlmConnectionService(client);
            var dialog = new LlmConnectionWindow(store, service);
            activeDialog = dialog;
            try
            {
                dialog.Show();
                dialog.Width = dialog.MinWidth;
                dialog.Height = dialog.MinHeight;
                dialog.UpdateLayout();
                var tools = (DockPanel)dialog.FindName("ModelCatalogTools");
                Check(tools.IsVisible && ReferenceEquals(tools.Parent, dialog.LlmTab.Content)
                    && !tools.IsDescendantOf(dialog.ProviderForm)
                    && FindVisuals<Button>(dialog).Count(button => Equals(button.Content, "Update Models")) == 1
                    && dialog.UpdateModelsButton.TranslatePoint(new Point(dialog.UpdateModelsButton.ActualWidth, 0), dialog).X <= dialog.ActualWidth
                    && tools.TranslatePoint(new Point(0, tools.ActualHeight), dialog).Y <= dialog.ProviderForm.TranslatePoint(new Point(), dialog).Y,
                    "Update Models should be a single, unclipped global row above the provider panes.");
                dialog.ProviderChoice.SelectedValue = LlmProvider.Claude;
                dialog.ModelText.Text = "my-unsaved-model";
                dialog.ModelText.IsDropDownOpen = true;
                await dialog.ModelUpdateTask;
                dialog.ModelText.IsDropDownOpen = false;
                Check(calls == 2 && dialog.ModelText.Items.Cast<LlmConnectionWindow.ModelChoice>().Select(x => x.Value)
                    .SequenceEqual(["Claude One", "Claude Two"]) && dialog.ModelText.Text == "my-unsaved-model",
                    "First use failed to discover the full Claude catalog or replaced the typed model.");
                denyClaude = true;
                dialog.LlmTab.IsSelected = true;
                dialog.UpdateModelsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.ModelUpdateTask;
                Check(calls == 7 && dialog.ModelCatalogStatus.Text.Contains("403") && dialog.ModelCatalogStatus.Text.Contains("Gemini: 2 models")
                    && dialog.ModelText.Text == "my-unsaved-model" && store.Load() == saved
                    && loading.SetEquals(Enum.GetValues<LlmProvider>()), "An update changed settings, skipped a saved provider, or a provider failure blocked others.");
            }
            finally { dialog.Close(); }

            var reopened = new LlmConnectionWindow(store, service);
            activeDialog = reopened;
            try
            {
                reopened.Show();
                foreach (var (provider, ids) in new (LlmProvider, string[])[]
                {
                    (LlmProvider.Claude, ["claude-one", "claude-two"]), (LlmProvider.Gemini, ["gemini-test-image", "gem-test"]),
                    (LlmProvider.OpenAI, ["gpt-image-test", "dall-e-3", "open-test", "embedding-test"]), (LlmProvider.xAI, ["grok-imagine-image-test", "grok-test"])
                })
                {
                    reopened.ProviderChoice.SelectedValue = provider;
                    Check(reopened.UpdateModelsButton.IsVisible && reopened.ModelCatalogStatus.IsVisible
                        && !reopened.UpdateModelsButton.IsDescendantOf(reopened.ProviderForm),
                        $"The shared model update controls disappeared into the {provider} pane.");
                    reopened.ModelText.IsDropDownOpen = true;
                    await reopened.ModelUpdateTask;
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    reopened.UpdateLayout();
                    for (int i = 0; i < ids.Length; i++)
                    {
                        var item = (ComboBoxItem)reopened.ModelText.ItemContainerGenerator.ContainerFromIndex(i);
                        var badge = FindVisuals<TextBlock>(item).Single(text => text.Text == "Image model");
                        var choice = (LlmConnectionWindow.ModelChoice)item.DataContext;
                        bool image = ids[i] is "gpt-image-test" or "dall-e-3" or "gemini-test-image" or "grok-imagine-image-test";
                        Check(badge.Visibility == (image ? Visibility.Visible : Visibility.Collapsed),
                            $"The {ids[i]} model was not correctly highlighted as a known image model.");
                        Check(FindVisuals<TextBlock>(item).Any(text => text.Text == choice.MetadataSummary)
                            && choice.Details.Contains("Catalog fetched:") && choice.Details.Contains("not training-data cutoffs"),
                            "A model's metadata or honest date provenance was missing from its row or tooltip.");
                    }
                    var catalog = new ModelCatalogCache(store.FilePath).Read(provider, saved.Profile(provider))!;
                    switch (provider)
                    {
                        case LlmProvider.Claude:
                            Check(catalog[0].Summary.Contains("Released 2026-10-01") && catalog[0].ImageInput == true
                                && catalog[0].InputTokenLimit == 200000 && catalog[0].OutputTokenLimit == 64000
                                && catalog[0].Summary.Contains("deprecated") && catalog[0].Summary.Contains("Retires 2027-01-01")
                                && catalog[1].ModelDate is null && catalog[1].Summary.Contains("No image input"),
                                "Claude release dates, capabilities, lifecycle or token limits were lost or fabricated.");
                            break;
                        case LlmProvider.Gemini:
                            Check(catalog[0].ModelDate is null && catalog[0].Summary.Contains("Model date not supplied")
                                && catalog[0].Version == "001" && catalog[0].InputTokenLimit == 1048576 && catalog[0].OutputTokenLimit == 65536
                                && catalog[0].Details.Contains("generateContent, countTokens"),
                                "Gemini limits, version or methods were lost, or an unavailable model date was invented.");
                            break;
                        case LlmProvider.OpenAI:
                            Check(catalog[0].Summary.Contains("Created 2026-01-01") && catalog[0].Summary.Contains("Retires 2027-01-01")
                                && catalog[1].ModelDate is null && catalog[1].InputTokenLimit is null,
                                "OpenAI creation/shutdown dates or malformed optional metadata were mishandled.");
                            break;
                        case LlmProvider.xAI:
                            Check(catalog[0].Summary.Contains("Created 2026-01-01") && catalog[0].InputTokenLimit == 131072
                                && catalog[0].InputPricePerMillion == 1.25m && catalog[0].OutputPricePerMillion == 2.5m
                                && catalog[0].Details.Contains("1.25 USD per 1M tokens"),
                                "xAI dates, context limits or token-price units were incorrect.");
                            break;
                    }
                    reopened.ModelText.IsDropDownOpen = false;
                    Check(reopened.ModelText.Items.Cast<LlmConnectionWindow.ModelChoice>().Select(x => x.Key).SequenceEqual(ids)
                        && reopened.ModelText.Text == saved.Profile(provider).Model && calls == 7,
                        $"The {provider} list did not keep image models first, preserve provider order within groups, or retain the selected model.");
                }
                reopened.AccessKeyBox.Password = "different-unsaved-key";
                reopened.ModelText.IsDropDownOpen = true;
                await reopened.ModelUpdateTask;
                Check(calls == 7 && !reopened.ModelText.Items.Cast<LlmConnectionWindow.ModelChoice>().Any(m => m.Key == "grok-test"),
                    "The picker used a different account's cache or contacted an unsaved endpoint.");
            }
            finally { reopened.Close(); }
        });
        await TestAsync("Model updates report unconfigured providers without contacting them", async () =>
        {
            var store = new LlmConnectionStore(Path.Combine(TemporaryDirectory, "partial model lists", "config.json"));
            var saved = new LlmConnectionSettings();
            store.Save(saved with { OpenAI = saved.OpenAI with { AccessKey = "test-key" } });
            int calls = 0;
            using var client = new HttpClient(new LlmTestHandler((request, token) =>
            {
                calls++;
                Check(request.RequestUri!.Host == "api.openai.com", "A model update contacted an unconfigured provider.");
                return Task.FromResult(LlmReply("""{"data":[{"id":"text-only"},{"id":"dall-e-3"}]}"""));
            }));
            var dialog = new LlmConnectionWindow(store, new LlmConnectionService(client));
            try
            {
                dialog.Show();
                dialog.UpdateModelsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(dialog.ModelCatalogStatus.Text.Contains("Loading OpenAI models") && !dialog.UpdateModelsButton.IsEnabled,
                    "A model refresh did not announce loading before starting the provider request.");
                await dialog.ModelUpdateTask;
                Check(calls == 1 && dialog.ModelCatalogStatus.Text.Contains("OpenAI: 2 models")
                    && new[] { "Claude", "xAI", "Gemini" }.All(provider =>
                        dialog.ModelCatalogStatus.Text.Contains($"{provider}: not configured; skipped"))
                    && dialog.UpdateModelsButton.IsEnabled,
                    "The model update did not report all providers or restore its button.");
            }
            finally { dialog.Close(); }
        });
        Test("Model metadata cache preserves older lists and round-trips richer catalogs per connection", () =>
        {
            string path = Path.Combine(TemporaryDirectory, "model metadata", "config.json");
            var cache = new ModelCatalogCache(path);
            var profile = LlmConnectionProfile.Default(LlmProvider.OpenAI) with { AccessKey = "test-key" };
            var model = new LlmModelInfo("model-id", "Description",
                ModelDate: new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero), DateKind: "Created",
                FetchedAt: DateTimeOffset.UtcNow, InputTokenLimit: 200000, ImageInput: true);
            cache.Write(LlmProvider.OpenAI, profile, [model]);
            Check(cache.Read(LlmProvider.OpenAI, profile)!.Single() == model
                && cache.Read(LlmProvider.OpenAI, profile with { AccessKey = "other-key" }) is null,
                "Metadata was lost on disk or reused for another connection.");
            string file = Directory.GetFiles(Path.Combine(Path.GetDirectoryName(path)!, "ModelCatalogs")).Single();
            File.WriteAllText(file, """[{"Key":"old-model","Value":"Old display name"}]""");
            var legacy = cache.Read(LlmProvider.OpenAI, profile)!.Single();
            Check(legacy.Key == "old-model" && legacy.Value == "Old display name" && legacy.ModelDate is null
                && legacy.FetchedAt is null && legacy.Summary == "Model date not supplied",
                "Older model lists stopped working or gained invented metadata.");
        });
    }
}
