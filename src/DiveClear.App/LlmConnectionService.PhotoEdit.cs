using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace DiveClear.App;

internal sealed partial class LlmConnectionService
{
    internal sealed record PhotoEditTarget(LlmProvider Provider, Uri Endpoint, string Model, bool OpenAiImageEdit = false);

    // Provider catalogs list IDs, not a reliable edit capability. Suggest native edit families, not vision/chat models.
    internal static bool IsPhotoEditModel(LlmProvider provider, string model) => provider switch
    {
        LlmProvider.OpenAI => model.StartsWith("gpt-image-", StringComparison.OrdinalIgnoreCase)
            || model.Equals("chatgpt-image-latest", StringComparison.OrdinalIgnoreCase),
        LlmProvider.Gemini => model.StartsWith("nano-banana", StringComparison.OrdinalIgnoreCase)
            || model.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase) && (model.Contains("-image", StringComparison.OrdinalIgnoreCase)
                || model.Contains("-nano-banana", StringComparison.OrdinalIgnoreCase)),
        LlmProvider.xAI => model.StartsWith("grok-imagine-image", StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    internal static PhotoEditTarget GetPhotoEditTarget(LlmProvider provider, LlmConnectionProfile profile, string? imageModel = null)
    {
        var endpoint = profile.Validate(provider, requireKey: true);
        string model = imageModel?.Trim() ?? profile.Model.Trim();
        if (model.Length is 0 or > 512 || model.Any(char.IsControl))
            throw new ArgumentException("Enter an image model ID.");
        return provider switch
        {
            LlmProvider.OpenAI when profile.Account is null && (IsPhotoEditModel(provider, model) || model != profile.Model.Trim())
                => new(provider, new Uri(endpoint, "images/edits"), model, OpenAiImageEdit: true),
            LlmProvider.OpenAI when profile.Account is null => new(provider, endpoint, model),
            LlmProvider.OpenAI => throw new NotSupportedException("ChatGPT plan sign-in does not support image generation in SeaClear. Use an OpenAI API key or choose Gemini or xAI as the default."),
            LlmProvider.Gemini => new(provider, endpoint, imageModel is not null || IsPhotoEditModel(provider, model) ? model : "gemini-nano-banana-2.1"),
            LlmProvider.xAI when endpoint.AbsolutePath.EndsWith("/responses", StringComparison.Ordinal)
                => new(provider, new UriBuilder(endpoint) { Path = endpoint.AbsolutePath[..^"responses".Length] + "images/edits" }.Uri,
                    imageModel is not null || IsPhotoEditModel(provider, model) ? model : "grok-imagine-image-2.0"),
            LlmProvider.xAI => throw new NotSupportedException("Set the xAI API URI to its Responses endpoint so SeaClear can locate its image editor."),
            _ => throw new NotSupportedException("Claude can analyze photos but cannot return an edited image. Choose OpenAI with an API key, Gemini, or xAI as the default.")
        };
    }

    internal async Task<BitmapSource> RebalancePhotoAsync(LlmProvider provider, LlmConnectionProfile profile, string prompt,
        byte[] originalPng, CancellationToken token, string? imageModel = null)
    {
        var target = GetPhotoEditTarget(provider, profile, imageModel);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(ImageTimeout);
        var ct = deadline.Token;
        try
        {
            string data = target.OpenAiImageEdit ? "" : Convert.ToBase64String(originalPng);
            string uri = $"data:image/png;base64,{data}";
            using var request = new HttpRequestMessage(HttpMethod.Post, target.Endpoint);
            string key = profile.AccessKey.Trim();
            if (provider == LlmProvider.Gemini && profile.Account?.Gemini is { } account)
            {
                key = await BrowserAuthorization.RefreshGeminiAsync(account, http, ct).ConfigureAwait(false);
                request.Headers.Add("x-goog-user-project", account.ProjectId);
            }
            if (provider == LlmProvider.Gemini && profile.Account is null)
                request.Headers.Add("x-goog-api-key", key);
            else
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            if (provider == LlmProvider.Gemini)
                request.Headers.Add("Api-Revision", "2026-05-20");
            request.Content = provider switch
            {
                LlmProvider.OpenAI when target.OpenAiImageEdit => CreateImageEditForm(target.Model, prompt, originalPng),
                LlmProvider.OpenAI => JsonContent.Create(new
                {
                    model = target.Model,
                    store = false,
                    input = new[] { new { role = "user", content = new object[] {
                        new { type = "input_text", text = prompt }, new { type = "input_image", image_url = uri, detail = "high" } } } },
                    tools = new[] { new { type = "image_generation", action = "edit", output_format = "png" } },
                    tool_choice = new { type = "image_generation" }
                }),
                LlmProvider.Gemini => JsonContent.Create(new
                {
                    model = target.Model,
                    store = false,
                    input = new object[] { new { type = "text", text = prompt }, new { type = "image", mime_type = "image/png", data } }
                }),
                LlmProvider.xAI => JsonContent.Create(new
                {
                    model = target.Model,
                    prompt,
                    image = new { type = "image_url", url = uri },
                    response_format = "b64_json"
                }),
                _ => throw new NotSupportedException()
            };
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"{provider} rejected the image edit (HTTP {(int)response.StatusCode}). Check image model access, billing, and the configured endpoint.");
            // Image replies routinely exceed the small limit used for text responses.
            await response.Content.LoadIntoBufferAsync(32 * 1024 * 1024, ct).ConfigureAwait(false);
            using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("status", out var status) && !status.ValueEquals("completed"))
                throw new InvalidDataException("The provider did not complete the image edit.");
            static IEnumerable<JsonElement> Items(JsonElement obj, string name) =>
                obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array
                    ? array.EnumerateArray() : [];
            static bool Is(JsonElement item, string type) => item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty("type", out var kind) && kind.ValueEquals(type);
            var images = provider switch
            {
                LlmProvider.OpenAI when !target.OpenAiImageEdit => Items(root, "output").Where(x => Is(x, "image_generation_call")
                    && (!x.TryGetProperty("status", out var state) || state.ValueEquals("completed"))),
                LlmProvider.Gemini => Items(root, "steps").Where(x => Is(x, "model_output")).SelectMany(x => Items(x, "content"))
                    .Concat(Items(root, "outputs")).Where(x => Is(x, "image")),
                _ => Items(root, "data")
            };
            string field = provider == LlmProvider.OpenAI && !target.OpenAiImageEdit ? "result" : provider == LlmProvider.Gemini ? "data" : "b64_json";
            foreach (var item in images)
                if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty(field, out var encoded)
                    && encoded.ValueKind == JsonValueKind.String && encoded.TryGetBytesFromBase64(out var bytes))
                {
                    ct.ThrowIfCancellationRequested();
                    return AiPhotoCorrection.DecodeImage(bytes);
                }
            throw new InvalidDataException("The provider returned no edited image. Nothing was saved.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("The provider did not finish editing the photo within five minutes.");
        }
    }

    private static MultipartFormDataContent CreateImageEditForm(string model, string prompt, byte[] png)
    {
        var image = new ByteArrayContent(png);
        image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        return new MultipartFormDataContent
        {
            { new StringContent(model), "model" },
            { new StringContent(prompt), "prompt" },
            { image, "image", "preview.png" }
        };
    }
}
