using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace DiveClear.App;

internal sealed partial class LlmConnectionService
{
    internal static bool IsKnownImageModel(LlmProvider provider, string model) =>
        IsPhotoEditModel(provider, model) || (provider switch
        {
            LlmProvider.OpenAI => model.StartsWith("dall-e-", StringComparison.OrdinalIgnoreCase),
            LlmProvider.Gemini => model.StartsWith("imagen-", StringComparison.OrdinalIgnoreCase),
            LlmProvider.xAI => model.StartsWith("grok-2-image", StringComparison.OrdinalIgnoreCase),
            _ => false
        });

    internal async Task<LlmModelInfo[]> ListModelsAsync(LlmProvider provider, LlmConnectionProfile profile, CancellationToken token)
    {
        var endpoint = profile.Validate(provider, requireKey: true);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TextTimeout);
        if (provider == LlmProvider.OpenAI && profile.Account?.ChatGptId is { } account)
            return await ChatGpt.ModelsAsync(account, limit.Token);

        bool gemini = provider == LlmProvider.Gemini;
        var catalog = gemini && endpoint.AbsoluteUri == LlmConnectionProfile.Default(provider).Uri
            ? new Uri(endpoint, "/v1beta/models") : new Uri(endpoint, "models");
        string key = await RequestKeyAsync(provider, profile, limit.Token);
        var models = new Dictionary<string, LlmModelInfo>(StringComparer.Ordinal);
        var fetchedAt = DateTimeOffset.UtcNow;
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        for (int page = 0; page < 64; page++)
        {
            var uri = cursor is null ? catalog : new UriBuilder(catalog)
            {
                Query = $"{(gemini ? "pageToken" : "after_id")}={Uri.EscapeDataString(cursor)}"
            }.Uri;
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (profile.Account is null && (gemini || provider == LlmProvider.Claude))
                request.Headers.Add(gemini ? "x-goog-api-key" : "x-api-key", key);
            else
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            if (provider == LlmProvider.Claude)
                request.Headers.Add("anthropic-version", "2026-10-21");
            if (profile.Account?.Gemini is { } grant)
                request.Headers.Add("x-goog-user-project", grant.ProjectId);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException("Could not list models.", null, response.StatusCode);
            await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024, limit.Token);
            using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: limit.Token);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(gemini ? "models" : "data", out var entries)
                || entries.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("The provider did not return a model list.");
            foreach (var entry in entries.EnumerateArray())
            {
                string? id = Text(entry, gemini ? "name" : "id");
                if (gemini && id?.StartsWith("models/", StringComparison.Ordinal) == true)
                    id = id["models/".Length..];
                if (string.IsNullOrWhiteSpace(id) || id.Length > 512 || id.Any(char.IsControl))
                    continue;
                string label = Text(entry, "description") ?? Text(entry, gemini ? "displayName" : "display_name")
                    ?? Text(entry, "owned_by") ?? provider.ToString();
                var date = provider == LlmProvider.Claude ? Date(entry, "created_at") : UnixDate(entry, "created");
                string? methods = entry.TryGetProperty("supportedGenerationMethods", out var supported)
                    && supported.ValueKind == JsonValueKind.Array
                    ? string.Join(", ", supported.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String)
                        .Select(value => value.GetString())) : null;
                models.TryAdd(id, new LlmModelInfo(id, label[..Math.Min(label.Length, 320)],
                    ModelDate: date,
                    DateKind: provider == LlmProvider.Claude ? "Released" : "Created",
                    FetchedAt: fetchedAt,
                    InputTokenLimit: Limit(entry, gemini ? "inputTokenLimit" : provider == LlmProvider.Claude ? "max_input_tokens" : "context_length"),
                    OutputTokenLimit: Limit(entry, gemini ? "outputTokenLimit" : "max_tokens"),
                    ImageInput: Capability(entry, "image_input"),
                    ImageOutput: Capability(entry, "image_output"),
                    Version: Text(entry, "version"),
                    Lifecycle: Text(entry, "lifecycle"),
                    RetiresAt: Date(entry, provider == LlmProvider.Claude ? "retires_at" : "shutdown_date"),
                    Methods: methods,
                    InputPricePerMillion: provider == LlmProvider.xAI ? Price(entry, "prompt_text_token_price") : null,
                    OutputPricePerMillion: provider == LlmProvider.xAI ? Price(entry, "completion_text_token_price") : null));
            }
            bool moreClaude = provider == LlmProvider.Claude && root.TryGetProperty("has_more", out var more) && more.GetBoolean();
            cursor = gemini ? Text(root, "nextPageToken") : moreClaude ? Text(root, "last_id") : null;
            if (string.IsNullOrEmpty(cursor) && !moreClaude)
                return models.Count > 0 ? [.. models.Values] : throw new InvalidDataException("The provider returned no models.");
            if (string.IsNullOrWhiteSpace(cursor) || !cursors.Add(cursor))
                break;
        }
        throw new InvalidDataException("The provider returned an incomplete model list.");

        static string? Text(JsonElement obj, string name) => obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        static long? Limit(JsonElement obj, string name) => obj.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long count) && count > 0 ? count : null;

        static decimal? Price(JsonElement obj, string name) => obj.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out decimal price) && price >= 0
                ? price / 10_000m : null; // xAI quotes token prices in USD cents per 100 million tokens.

        static bool? Capability(JsonElement obj, string name) => obj.TryGetProperty("capabilities", out var capabilities)
            && capabilities.ValueKind == JsonValueKind.Object && capabilities.TryGetProperty(name, out var feature)
            && feature.ValueKind == JsonValueKind.Object && feature.TryGetProperty("supported", out var value)
            && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

        static DateTimeOffset? Date(JsonElement obj, string name) =>
            DateTimeOffset.TryParse(Text(obj, name), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) && date.Year > 1970 ? date : null;

        static DateTimeOffset? UnixDate(JsonElement obj, string name)
        {
            if (!obj.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out long seconds)
                || seconds <= 0 || seconds > 253402300799)
                return null;
            var date = DateTimeOffset.FromUnixTimeSeconds(seconds);
            return date.Year > 1970 ? date : null;
        }
    }
}
