using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiveClear.App;

internal sealed class LlmConnectionService(HttpClient? client = null)
{
    internal const string TestPrompt = "Reply with exactly: \"SeaClear connection successful using \" and then add the model name.";
    internal const string ImageTestPrompt = "Reply with \"SeaClear connection successful using \" followed by the model name, then briefly describe the attached image.";
    private static readonly HttpClient SharedClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(60),
        MaxResponseContentBufferSize = 1024 * 1024
    };
    private static readonly Lazy<byte[]> TestImage = new(CreateTestImage);
    private readonly HttpClient http = client ?? SharedClient;

    internal static byte[] CreateTestImage()
    {
        const int width = 64, height = 64;
        byte[] pixels = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int dx = x - width / 2, dy = y - height / 2;
                bool disc = dx * dx + dy * dy <= 18 * 18;
                int i = (y * width + x) * 3;
                // BGR24: orange-red disc on a deep ocean-blue background.
                pixels[i] = disc ? (byte)48 : (byte)96;
                pixels[i + 1] = disc ? (byte)100 : (byte)61;
                pixels[i + 2] = disc ? (byte)240 : (byte)11;
            }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, width * 3);
        bitmap.Freeze();
        return LlmPromptService.Encode(new JpegBitmapEncoder { QualityLevel = 90 }, bitmap);
    }

    internal Task<string> TestAsync(LlmProvider provider, LlmConnectionProfile profile, string prompt, CancellationToken token,
        bool includeImage = false) =>
        SendAsync(provider, profile, prompt, includeImage ? TestImage.Value : null, token);

    internal Task<string> IdentifyAsync(LlmProvider provider, LlmConnectionProfile profile, IdentifyPrompt prompt, CancellationToken token) =>
        SendAsync(provider, profile, prompt.Markdown, prompt.ImageJpeg, token);

    internal Task<string> RestoreAsync(LlmProvider provider, LlmConnectionProfile profile, LlmPrompt prompt, CancellationToken token)
    {
        byte[] image = LlmPromptService.Encode(new JpegBitmapEncoder { QualityLevel = 92 },
            new FormatConvertedBitmap(prompt.Composite, PixelFormats.Bgr24, null, 0));
        return SendAsync(provider, profile, prompt.Markdown, image, token);
    }

    private async Task<string> SendAsync(LlmProvider provider, LlmConnectionProfile profile, string prompt, byte[]? image, CancellationToken token)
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
                            new { type = "input_image", image_url = $"data:image/jpeg;base64,{imageData}", detail = "high" }
                        }
                    }
                };
                request.Content = JsonContent.Create(new { model = profile.Model.Trim(), input, max_output_tokens = image is null ? 2048 : 4096, store = false });
                break;
            case LlmProvider.Claude:
                request.Headers.Add("x-api-key", key);
                request.Headers.Add("anthropic-version", "2026-10-21");
                request.Content = JsonContent.Create(new
                {
                    model = profile.Model.Trim(),
                    max_tokens = image is null ? 1024 : 4096,
                    messages = new[]
                    {
                        new
                        {
                            role = "user",
                            content = imageData is null ? (object)prompt : new object[]
                            {
                                new { type = "image", source = new { type = "base64", media_type = "image/jpeg", data = imageData } },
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
                            new { type = "image", data = imageData, mime_type = "image/jpeg" }
                        }
                    }
                };
                request.Content = JsonContent.Create(new
                {
                    model = profile.Model.Trim(),
                    input = geminiInput,
                    generation_config = new { max_output_tokens = image is null ? 2048 : 4096 },
                    store = false
                });
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(provider));
        }

        try
        {
            using var response = await http.SendAsync(request, token);
            string body = await response.Content.ReadAsStringAsync(token);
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
                throw new InvalidDataException("The API returned no text response. Check the model ID or try a simpler test message.");
            return Redact(result, key);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("The LLM did not respond within the connection timeout. Check the URI and try again.");
        }
    }

    private static string Redact(string text, string key) => text.Replace(key, "[access key redacted]", StringComparison.Ordinal);
}
