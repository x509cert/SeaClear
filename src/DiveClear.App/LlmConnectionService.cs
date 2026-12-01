using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiveClear.App;

internal sealed class LlmConnectionService(HttpClient? client = null)
{
    internal const string TestPrompt = "Reply with exactly: \"SeaClear connection successful using \" and then add the model name.";
    internal const string ImageTestPrompt = "Reply with \"SeaClear connection successful using \" followed by the model name, then briefly describe the attached image.";
    /// <summary>A text-only request, such as a connection test, answers within seconds.</summary>
    internal static readonly TimeSpan TextTimeout = TimeSpan.FromSeconds(60);
    /// <summary>An image request can ask for a long reply, which slower or reasoning models take minutes to write.</summary>
    internal static readonly TimeSpan ImageTimeout = TimeSpan.FromMinutes(5);
    private static readonly HttpClient SharedClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        // Each request sets its own limit, because one limit cannot suit both kinds of request.
        Timeout = Timeout.InfiniteTimeSpan,
        MaxResponseContentBufferSize = 1024 * 1024
    };
    private static readonly Lazy<byte[]> TestImage = new(CreateTestImage);
    private static readonly Lazy<BitmapSource> TestImageBitmap = new(() =>
    {
        using var stream = new MemoryStream(TestImage.Value, writable: false);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        frame.Freeze();
        return frame;
    });
    private readonly HttpClient http = client ?? SharedClient;

    internal static BitmapSource GetTestImageBitmap() => TestImageBitmap.Value;

    internal static byte[] CreateTestImage()
    {
        var resource = Application.GetResourceStream(new Uri("pack://application:,,,/SeaClear;component/Assets/SeaClear.png"))
            ?? throw new InvalidOperationException("The SeaClear icon resource is missing.");
        using var stream = resource.Stream;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    internal Task<string> TestAsync(LlmProvider provider, LlmConnectionProfile profile, string prompt, CancellationToken token,
        bool includeImage = false) =>
        SendAsync(provider, profile, prompt, includeImage ? TestImage.Value : null, token, "image/png");

    internal Task<string> IdentifyAsync(LlmProvider provider, LlmConnectionProfile profile, IdentifyPrompt prompt, CancellationToken token) =>
        SendAsync(provider, profile, prompt.Markdown, prompt.ImageJpeg, token);

    internal Task<string> RestoreAsync(LlmProvider provider, LlmConnectionProfile profile, LlmPrompt prompt, CancellationToken token)
    {
        byte[] image = LlmPromptService.Encode(new JpegBitmapEncoder { QualityLevel = 92 },
            new FormatConvertedBitmap(prompt.Composite, PixelFormats.Bgr24, null, 0));
        return SendAsync(provider, profile, prompt.Markdown, image, token);
    }

    private async Task<string> SendAsync(LlmProvider provider, LlmConnectionProfile profile, string prompt, byte[]? image,
        CancellationToken token, string imageMimeType = "image/jpeg")
    {
        var endpoint = profile.Validate(requireKey: true);
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Enter a test message.");
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        string key = profile.AccessKey.Trim();
        string? imageData = image is null ? null : Convert.ToBase64String(image);
        switch (provider)
        {
            case LlmProvider.OpenAI:
            case LlmProvider.xAI:
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                object input = imageData is null ? prompt : new[]
                {
                    new
                    {
                        role = "user",
                        content = new object[]
                        {
                            new { type = "input_text", text = prompt },
                            new { type = "input_image", image_url = $"data:{imageMimeType};base64,{imageData}", detail = "high" }
                        }
                    }
                };
                request.Content = JsonContent.Create(new { model = profile.Model.Trim(), input, max_output_tokens = image is null ? 2048 : 16384, store = false });
                break;
            case LlmProvider.Claude:
                request.Headers.Add("x-api-key", key);
                request.Headers.Add("anthropic-version", "2026-10-21");
                request.Content = JsonContent.Create(new
                {
                    model = profile.Model.Trim(),
                    max_tokens = image is null ? 1024 : 8192,
                    messages = new[]
                    {
                        new
                        {
                            role = "user",
                            content = imageData is null ? (object)prompt : new object[]
                            {
                                new { type = "image", source = new { type = "base64", media_type = imageMimeType, data = imageData } },
                                new { type = "text", text = prompt }
                            }
                        }
                    }
                });
                break;
            case LlmProvider.Gemini:
                request.Headers.Add("x-goog-api-key", key);
                object geminiInput = imageData is null ? prompt : new[]
                {
                    new
                    {
                        type = "user_input",
                        content = new object[]
                        {
                            new { type = "text", text = prompt },
                            new { type = "image", data = imageData, mime_type = imageMimeType }
                        }
                    }
                };
                request.Content = JsonContent.Create(new
                {
                    model = profile.Model.Trim(),
                    input = geminiInput,
                    generation_config = new { max_output_tokens = image is null ? 2048 : 16384 },
                    store = false
                });
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(provider));
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(image is null ? TextTimeout : ImageTimeout);
        try
        {
            using var response = await http.SendAsync(request, limit.Token);
            string body = await response.Content.ReadAsStringAsync(limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                string message = response.StatusCode switch
                {
                    System.Net.HttpStatusCode.Unauthorized => "The access key was rejected.",
                    System.Net.HttpStatusCode.Forbidden => "This key cannot access the requested model or endpoint.",
                    System.Net.HttpStatusCode.NotFound => "Check the API URI and model ID.",
                    System.Net.HttpStatusCode.TooManyRequests => "Rate limit or API quota reached. Check billing and try later.",
                    _ => "The provider rejected the request."
                };
                try
                {
                    using var error = JsonDocument.Parse(body);
                    if (error.RootElement.ValueKind == JsonValueKind.Object
                        && error.RootElement.TryGetProperty("error", out var detail) && detail.ValueKind == JsonValueKind.Object
                        && detail.TryGetProperty("message", out var text) && text.ValueKind == JsonValueKind.String)
                        message += " " + text.GetString();
                }
                catch (JsonException) { }
                message = Redact(message, key);
                throw new InvalidOperationException($"HTTP {(int)response.StatusCode}: {message[..Math.Min(message.Length, 1000)]}");
            }

            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("The API did not return the expected response format. Check the endpoint.");
            var texts = new List<string>();
            void ReadText(JsonElement content, string type)
            {
                if (content.ValueKind != JsonValueKind.Array)
                    return;
                foreach (var block in content.EnumerateArray())
                    if (block.ValueKind == JsonValueKind.Object
                        && block.TryGetProperty("type", out var kind) && kind.ValueKind == JsonValueKind.String && kind.GetString() == type
                        && block.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                        texts.Add(text.GetString()!);
            }
            switch (provider)
            {
                case LlmProvider.Claude:
                    if (json.RootElement.TryGetProperty("content", out var content))
                        ReadText(content, "text");
                    break;
                case LlmProvider.OpenAI:
                case LlmProvider.xAI:
                    if (json.RootElement.TryGetProperty("output", out var output) && output.ValueKind == JsonValueKind.Array)
                        foreach (var item in output.EnumerateArray())
                            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("content", out var blocks))
                                ReadText(blocks, "output_text");
                    break;
                case LlmProvider.Gemini:
                    if (json.RootElement.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var step in steps.EnumerateArray())
                            if (step.ValueKind == JsonValueKind.Object
                                && step.TryGetProperty("type", out var stepType) && stepType.ValueKind == JsonValueKind.String
                                && stepType.GetString() == "model_output"
                                && step.TryGetProperty("content", out var stepContent))
                                ReadText(stepContent, "text");
                    }
                    else if (json.RootElement.TryGetProperty("outputs", out var outputs))
                        ReadText(outputs, "text");
                    break;
            }
            string result = string.Join(Environment.NewLine, texts).Trim();
            if (result.Length == 0)
            {
                string? detail = null;
                if (json.RootElement.TryGetProperty("incomplete_details", out var incomplete)
                    && incomplete.ValueKind == JsonValueKind.Object
                    && incomplete.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.String
                    && reason.GetString() is { Length: > 0 } incompleteReason)
                    detail = $" ({incompleteReason})";
                else if (json.RootElement.TryGetProperty("status", out var status)
                    && status.ValueKind == JsonValueKind.String && status.GetString() is { Length: > 0 } state
                    && !string.Equals(state, "completed", StringComparison.OrdinalIgnoreCase))
                    detail = $" (status: {state})";
                else if (json.RootElement.TryGetProperty("stop_reason", out var stopReason)
                    && stopReason.ValueKind == JsonValueKind.String && stopReason.GetString() is { Length: > 0 } stop)
                    detail = $" (stop_reason: {stop})";
                throw new InvalidDataException($"The API returned no text response{detail}. Check the model ID or try again.");
            }
            return Redact(result, key);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException(image is null
                ? "The LLM did not respond within the connection timeout. Check the URI and try again."
                : "The LLM did not finish its reply within 5 minutes. Try again, or choose a faster model in Configure > LLM.");
        }
    }

    private static string Redact(string text, string key) => text.Replace(key, "[access key redacted]", StringComparison.Ordinal);
}
