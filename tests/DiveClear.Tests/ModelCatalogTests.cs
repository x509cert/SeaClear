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
            using var client = new HttpClient(new LlmTestHandler((request, token) =>
            {
                calls++;
                var uri = request.RequestUri!;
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
                        "" => """{"data":[{"id":"claude-one","display_name":"Claude One"}],"has_more":true,"last_id":"next/one"}""",
                        "?after_id=next%2Fone" => """{"data":[{"id":"claude-two","display_name":"Claude Two"}],"has_more":false}""",
                        _ => throw new InvalidOperationException("Unexpected Claude cursor.")
                    };
                }
                else if (uri.Host == "generativelanguage.googleapis.com")
                {
                    Check(uri.AbsolutePath == "/v1beta/models" && request.Headers.GetValues("x-goog-api-key").Single() == saved.Gemini.AccessKey,
                        "Gemini catalog route or authentication was incorrect.");
                    json = uri.Query switch
                    {
                        "" => """{"models":[{"name":"models/gem-test","description":"First Gemini"}],"nextPageToken":"x+y"}""",
                        "?pageToken=x%2By" => """{"models":[{"name":"models/gem-next","displayName":"Next Gemini"}]}""",
                        _ => throw new InvalidOperationException("Unexpected Gemini page token.")
                    };
                }
                else
                {
                    bool openai = uri.Host == "api.openai.com";
                    Check((openai || uri.Host == "api.x.ai") && uri.AbsolutePath == "/v1/models"
                        && request.Headers.Authorization?.Parameter == (openai ? saved.OpenAI : saved.XAI).AccessKey,
                        "OpenAI-compatible catalog route or bearer credential was incorrect.");
                    json = openai ? """{"data":[{"id":"open-test","owned_by":"OpenAI"}]}"""
                        : """{"data":[{"id":"grok-test","owned_by":"xAI"}]}""";
                }
                return Task.FromResult(LlmReply(json));
            }));
            var service = new LlmConnectionService(client);
            var dialog = new LlmConnectionWindow(store, service);
            try
            {
                dialog.Show();
                dialog.ProviderChoice.SelectedValue = LlmProvider.Claude;
                dialog.ModelText.Text = "my-unsaved-model";
                dialog.ModelText.IsDropDownOpen = true;
                await dialog.ModelUpdateTask;
                dialog.ModelText.IsDropDownOpen = false;
                Check(calls == 2 && dialog.ModelText.Items.Cast<KeyValuePair<string, string>>().Select(x => x.Value)
                    .SequenceEqual(["Claude One", "Claude Two"]) && dialog.ModelText.Text == "my-unsaved-model",
                    "First use failed to discover the full Claude catalog or replaced the typed model.");
                denyClaude = true;
                dialog.GeneralTab.IsSelected = true;
                dialog.UpdateModelsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.ModelUpdateTask;
                Check(calls == 7 && dialog.ModelCatalogStatus.Text.Contains("403") && dialog.ModelCatalogStatus.Text.Contains("Gemini: 2 models")
                    && dialog.ModelText.Text == "my-unsaved-model" && store.Load() == saved, "An update changed settings, or a provider failure blocked others.");
            }
            finally { dialog.Close(); }

            var reopened = new LlmConnectionWindow(store, service);
            try
            {
                reopened.Show();
                foreach (var (provider, ids) in new (LlmProvider, string[])[]
                {
                    (LlmProvider.Claude, ["claude-one", "claude-two"]), (LlmProvider.Gemini, ["gem-test", "gem-next"]),
                    (LlmProvider.OpenAI, ["open-test"]), (LlmProvider.xAI, ["grok-test"])
                })
                {
                    reopened.ProviderChoice.SelectedValue = provider;
                    reopened.ModelText.IsDropDownOpen = true;
                    await reopened.ModelUpdateTask;
                    reopened.ModelText.IsDropDownOpen = false;
                    Check(reopened.ModelText.Items.Cast<KeyValuePair<string, string>>().Select(x => x.Key).SequenceEqual(ids)
                        && reopened.ModelText.Text == saved.Profile(provider).Model && calls == 7, $"The cached {provider} list or selected model was lost.");
                }
                reopened.AccessKeyBox.Password = "different-unsaved-key";
                reopened.ModelText.IsDropDownOpen = true;
                await reopened.ModelUpdateTask;
                Check(calls == 7 && !reopened.ModelText.Items.Cast<KeyValuePair<string, string>>().Any(m => m.Key == "grok-test"),
                    "The picker used a different account's cache or contacted an unsaved endpoint.");
            }
            finally { reopened.Close(); }
        });
    }
}
