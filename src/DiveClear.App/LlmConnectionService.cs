using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DiveClear.App;

internal sealed partial class LlmConnectionService(HttpClient? client = null, string? authDirectory = null, Action<Uri>? launchBrowser = null,
    Func<string, string, string, CancellationToken, Task<string>>? runClaude = null,
    Func<string, CancellationToken, Task<string>>? prepareClaude = null)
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
    private static readonly string DefaultAuthDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SeaClear", "Accounts");
    private static void LaunchBrowser(Uri uri) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    internal ChatGptSignIn ChatGpt { get; } = new(authDirectory ?? DefaultAuthDirectory, client ?? SharedClient, launchBrowser ?? LaunchBrowser);

    internal Task<GeminiGrant> ConnectGeminiAsync(string file, CancellationToken token) =>
        BrowserAuthorization.ConnectGeminiAsync(file, http, launchBrowser ?? LaunchBrowser, token);
    internal Task<string> ClaudeAuthAsync(string executable, string action, CancellationToken token) =>
        (runClaude ?? ClaudeConsoleSignIn.RunAsync)(executable, authDirectory ?? DefaultAuthDirectory, action, token);

    private async Task<string> RequestKeyAsync(LlmProvider provider, LlmConnectionProfile profile, CancellationToken token) =>
        profile.Account switch
        {
            null => profile.AccessKey.Trim(),
            _ when provider == LlmProvider.OpenAI => await ChatGpt.GetAccessTokenAsync(profile.Account.ChatGptId!, token),
            _ when provider == LlmProvider.Claude => await ClaudeAuthAsync(profile.Account.ClaudeCli!, "token", token),
            _ when provider == LlmProvider.Gemini => await BrowserAuthorization.RefreshGeminiAsync(profile.Account.Gemini!, http, token),
            _ => throw new ArgumentException("This provider does not support browser sign-in.")
        };

    internal async Task<string> ConnectClaudeAsync(CancellationToken token)
    {
        string directory = authDirectory ?? DefaultAuthDirectory;
        string exe = await (prepareClaude is null ? ClaudeConsoleHelper.ForWindows().PrepareAsync(directory, token)
            : prepareClaude(directory, token)).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        await ClaudeAuthAsync(exe, "login", token).ConfigureAwait(false);
        return exe;
    }

    internal async Task ForgetLocalAccountsAsync(LlmProvider provider, CancellationToken token)
    {
        if (provider == LlmProvider.OpenAI)
            await ChatGpt.ForgetAccountsAsync(token);
        else if (provider == LlmProvider.Claude)
        {
            // ant keeps one token file per profile in this SeaClear-only configuration directory.
            var credentials = new DirectoryInfo(Path.Combine(authDirectory ?? DefaultAuthDirectory, "ClaudeConsole", "credentials"));
            if (credentials.Exists)
            {
                if (credentials.Attributes.HasFlag(FileAttributes.ReparsePoint) || credentials.Parent!.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Cannot clear a redirected Claude Console credentials directory.");
                foreach (var file in credentials.EnumerateFiles("*.json", SearchOption.TopDirectoryOnly))
                    file.Delete();
            }
        }
    }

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
        SendAsync(provider, profile, prompt, includeImage ? [TestImage.Value] : [], token, "image/png");

    internal Task<string> IdentifyAsync(LlmProvider provider, LlmConnectionProfile profile, IdentifyPrompt prompt, CancellationToken token) =>
        SendAsync(provider, profile, prompt.Markdown, [prompt.ImageJpeg], token);

    internal Task<string> CritiqueAsync(LlmProvider provider, LlmConnectionProfile profile, string prompt,
        CritiquePrompt media, IProgress<int> upload, CancellationToken token) =>
        SendAsync(provider, profile, prompt, media.Frames.Select(frame => frame.Jpeg).ToArray(), token, upload: upload);

    internal Task<string> RestoreAsync(LlmProvider provider, LlmConnectionProfile profile, LlmPrompt prompt, CancellationToken token)
    {
        byte[] image = LlmPromptService.Encode(new JpegBitmapEncoder { QualityLevel = 92 },
            new FormatConvertedBitmap(prompt.Composite, PixelFormats.Bgr24, null, 0));
        return SendAsync(provider, profile, prompt.Markdown, [image], token);
    }

    private async Task<string> SendAsync(LlmProvider provider, LlmConnectionProfile profile, string prompt, byte[][] images,
        CancellationToken token, string imageMimeType = "image/jpeg", IProgress<int>? upload = null)
    {
        var endpoint = profile.Validate(provider, requireKey: true);
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Enter a test message.");
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        bool textOnly = images.Length == 0;
        limit.CancelAfter(textOnly ? TextTimeout : ImageTimeout);
        string key;
        try
        {
            key = await RequestKeyAsync(provider, profile, limit.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("Renewing your provider sign-in timed out.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or UnauthorizedAccessException
            or System.Security.Cryptography.CryptographicException or FormatException)
        {
            throw new InvalidOperationException("Could not read your provider credentials. Open Configure and sign in again.");
        }
        bool chatPlan = profile.Account is not null && provider == LlmProvider.OpenAI;
        switch (provider)
        {
            case LlmProvider.OpenAI:
            case LlmProvider.xAI:
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                object input = textOnly ? prompt : new[]
                {
                    new
                    {
                        role = "user",
                        content = (object[])
                        [
                            new { type = "input_text", text = prompt },
                            .. images.Select(image => new { type = "input_image", image_url = $"data:{imageMimeType};base64,{Convert.ToBase64String(image)}", detail = "high" })
                        ]
                    }
                };
                if (chatPlan && textOnly)
                    input = new[] { new { role = "user", content = prompt } };
                request.Content = chatPlan
                    ? JsonContent.Create(new { model = profile.Model.Trim(), input, store = false, stream = true })
                    : JsonContent.Create(new { model = profile.Model.Trim(), input, max_output_tokens = textOnly ? 2048 : 16384, store = false });
                break;
            case LlmProvider.Claude:
                if (profile.Account is null)
                    request.Headers.Add("x-api-key", key);
                else
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                request.Headers.Add("anthropic-version", "2026-10-21");
                request.Content = JsonContent.Create(new
                {
                    model = profile.Model.Trim(),
                    max_tokens = textOnly ? 1024 : 8192,
                    messages = new[]
                    {
                        new
                        {
                            role = "user",
                            content = textOnly ? (object)prompt : (object[])
                            [
                                .. images.Select(image => new { type = "image", source = new { type = "base64", media_type = imageMimeType, data = image } }),
                                new { type = "text", text = prompt }
                            ]
                        }
                    }
                });
                break;
            case LlmProvider.Gemini:
                if (profile.Account is null)
                    request.Headers.Add("x-goog-api-key", key);
                else
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                    request.Headers.Add("x-goog-user-project", profile.Account.Gemini!.ProjectId);
                }
                object geminiInput = textOnly ? prompt : new[]
                {
                    new
                    {
                        type = "user_input",
                        content = (object[])
                        [
                            new { type = "text", text = prompt },
                            .. images.Select(image => new { type = "image", data = image, mime_type = imageMimeType })
                        ]
                    }
                };
                request.Content = JsonContent.Create(new
                {
                    model = profile.Model.Trim(),
                    input = geminiInput,
                    generation_config = new { max_output_tokens = textOnly ? 2048 : 16384 },
                    store = false
                });
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(provider));
        }

        HttpStatusCode? receivedStatus = null;
        try
        {
            if (upload is not null)
            {
                using var jsonContent = request.Content;
                byte[] bytes = await jsonContent.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);
                request.Content = new UploadContent(bytes, upload);
                request.Content.Headers.ContentType = jsonContent.Headers.ContentType;
            }
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            receivedStatus = response.StatusCode;
            if (chatPlan && response.IsSuccessStatusCode)
                return Redact(await ChatGptSignIn.ReadReplyAsync(response.Content, limit.Token), key);

            // Gemini image models can interleave the text we need with a multi-megabyte inline image.
            bool allowImageReply = provider == LlmProvider.Gemini && !textOnly && response.IsSuccessStatusCode;
            int replyLimitMiB = allowImageReply ? 16 : 1;
            try
            {
                await response.Content.LoadIntoBufferAsync(replyLimitMiB * 1024 * 1024, limit.Token).ConfigureAwait(false);
            }
            catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
            {
                throw new InvalidDataException($"HTTP {(int)response.StatusCode}: {provider} responded, but its reply exceeded SeaClear's {replyLimitMiB} MiB limit."
                    + (allowImageReply ? " Choose a Gemini model for image understanding rather than image generation in Configure > AI Provider." : ""), ex);
            }
            using var body = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                string message = response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => profile.Account is null ? "The access key was rejected." : "The provider rejected this sign-in. Reconnect your account.",
                    HttpStatusCode.Forbidden => "This key cannot access the requested model or endpoint.",
                    HttpStatusCode.NotFound => "Check the API URI and model ID.",
                    HttpStatusCode.RequestEntityTooLarge => "The request was too large for this endpoint.",
                    HttpStatusCode.TooManyRequests => "Rate limit or API quota reached. Check billing and try later.",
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
            bool returnedImage = false;
            void ReadText(JsonElement content, string type)
            {
                if (content.ValueKind != JsonValueKind.Array)
                    return;
                foreach (var block in content.EnumerateArray())
                {
                    if (block.ValueKind != JsonValueKind.Object
                        || !block.TryGetProperty("type", out var kind) || kind.ValueKind != JsonValueKind.String)
                        continue;
                    if (kind.ValueEquals(type) && block.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                        texts.Add(text.GetString()!);
                    else if (provider == LlmProvider.Gemini && kind.ValueEquals("image"))
                        returnedImage = true;
                }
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
                if (returnedImage)
                    throw new InvalidDataException("Gemini returned an image without text. In Configure > AI Provider, choose and save a Gemini model for image understanding rather than image generation.");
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
            throw new TimeoutException(textOnly
                ? "The LLM did not respond within the connection timeout. Check the URI and try again."
                : "The LLM did not finish its reply within 5 minutes. Try again, or choose a faster model in Configure > LLM.");
        }
        catch (HttpRequestException ex)
        {
            string reason = ex.GetBaseException() switch
            {
                System.Net.Sockets.SocketException socket => socket.SocketErrorCode.ToString(),
                HttpIOException io => io.HttpRequestError.ToString(),
                _ => ex.HttpRequestError.ToString()
            };
            throw new InvalidOperationException(receivedStatus is { } status
                ? $"HTTP {(int)status}: {provider} responded, but its reply could not be read ({reason})."
                : $"No HTTP response was received from {provider} ({reason}).", ex);
        }
    }

    private sealed class UploadContent(byte[] bytes, IProgress<int> progress) : HttpContent
    {
        protected override bool TryComputeLength(out long length)
        {
            length = bytes.Length;
            return true;
        }

        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context, CancellationToken token)
        {
            int sent = 0;
            while (sent < bytes.Length)
            {
                int count = Math.Min(64 * 1024, bytes.Length - sent);
                await stream.WriteAsync(bytes.AsMemory(sent, count), token).ConfigureAwait(false);
                sent += count;
                progress.Report((int)(sent * 100L / bytes.Length));
            }
        }
    }

    private static string Redact(string text, string key) => text.Replace(key, "[access key redacted]", StringComparison.Ordinal);
}
