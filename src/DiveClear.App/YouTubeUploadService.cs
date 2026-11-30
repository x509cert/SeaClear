using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DiveClear.App;

internal sealed record YouTubeUploadMetadata(
    string Title,
    string Description,
    string[] Tags,
    YouTubePrivacy Privacy,
    bool MadeForKids = false)
{
    internal const int MaxTitleLength = 100;

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Title))
            throw new ArgumentException("Enter a video title before uploading.");
        if (Title.Trim().Length > MaxTitleLength)
            throw new ArgumentException($"YouTube titles must be {MaxTitleLength} characters or fewer.");
        if (!Enum.IsDefined(Privacy))
            throw new ArgumentException("Select Unlisted, Private, or Public.");
    }

    internal static string[] ParseTags(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];
        return text.Split([',', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(tag => tag.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}

internal readonly record struct YouTubeUploadProgress(long BytesSent, long TotalBytes)
{
    internal double Fraction => TotalBytes <= 0 ? 0 : Math.Clamp(BytesSent / (double)TotalBytes, 0, 1);
}

internal sealed record YouTubeUploadResult(
    string VideoId,
    string WatchUrl,
    string OpenWatchUrl,
    string StudioUrl,
    YouTubePrivacy RequestedPrivacy,
    string EffectivePrivacy);

internal sealed class YouTubeUploadService(
    HttpClient? client = null,
    Action<Uri>? openBrowser = null,
    int chunkSize = YouTubeUploadService.DefaultChunkSize)
{
    internal const int DefaultChunkSize = 4 * 1024 * 1024;
    internal const string AuthorizationEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    internal const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    internal const string ChannelsEndpoint = "https://www.googleapis.com/youtube/v3/channels?part=snippet&mine=true";
    internal const string UserInfoEndpoint = "https://www.googleapis.com/oauth2/v2/userinfo";
    internal const string ResumableUploadEndpoint = "https://www.googleapis.com/upload/youtube/v3/videos?uploadType=resumable&part=snippet,status";
    internal const string Scopes = "https://www.googleapis.com/auth/youtube.upload https://www.googleapis.com/auth/youtube.readonly https://www.googleapis.com/auth/userinfo.email";

    internal static readonly TimeSpan AuthTimeout = TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(2);

    private static readonly HttpClient SharedClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan,
        MaxResponseContentBufferSize = 1024 * 1024
    };

    private readonly HttpClient http = client ?? SharedClient;
    private readonly Action<Uri> openBrowser = openBrowser ?? LaunchBrowser;
    private readonly int chunkSize = chunkSize > 0 ? chunkSize : throw new ArgumentOutOfRangeException(nameof(chunkSize));

    internal async Task<YouTubeConnectionSettings> SignInAsync(YouTubeConnectionSettings current, CancellationToken token)
    {
        current.Validate(requireClient: true, requireSignIn: false);
        string clientId = current.ClientId.Trim();
        string clientSecret = current.ClientSecret.Trim();
        string codeVerifier = CreateUrlSafeToken(32);
        string codeChallenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
        string state = CreateUrlSafeToken(24);

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string redirectUri = $"http://127.0.0.1:{port}/callback";

        var authUri = BuildAuthorizationUri(clientId, redirectUri, state, codeChallenge);
        openBrowser(authUri);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(AuthTimeout);

        string code;
        try
        {
            code = await WaitForOAuthCallbackAsync(listener, state, limit.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("Timed out waiting for Google sign-in in the browser.");
        }

        var (accessToken, refreshToken) = await ExchangeAuthorizationCodeAsync(
            clientId, clientSecret, code, codeVerifier, redirectUri, token);
        string effectiveRefreshToken = string.IsNullOrWhiteSpace(refreshToken) ? current.RefreshToken.Trim() : refreshToken;
        if (string.IsNullOrWhiteSpace(effectiveRefreshToken))
            throw new InvalidDataException("Google did not return a refresh token. Remove SeaClear from your Google account permissions and sign in again.");

        string channelTitle = await TryFetchChannelTitleAsync(accessToken, token);
        string accountEmail = await TryFetchAccountEmailAsync(accessToken, token);
        return current with
        {
            ClientId = clientId,
            ClientSecret = clientSecret,
            RefreshToken = effectiveRefreshToken,
            ChannelTitle = string.IsNullOrWhiteSpace(channelTitle) ? "Connected YouTube account" : channelTitle,
            AccountEmail = accountEmail
        };
    }

    internal async Task<YouTubeUploadResult> UploadAsync(
        YouTubeConnectionSettings settings,
        string videoPath,
        YouTubeUploadMetadata metadata,
        IProgress<YouTubeUploadProgress>? progress,
        CancellationToken token)
    {
        settings.Validate(requireClient: true, requireSignIn: true);
        metadata.Validate();
        if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath))
            throw new FileNotFoundException("The video file could not be found.", videoPath);

        var fileInfo = new FileInfo(videoPath);
        if (fileInfo.Length <= 0)
            throw new InvalidDataException("The video file is empty.");

        string accessToken = await RefreshAccessTokenAsync(settings, token);
        string mimeType = VideoMimeType(videoPath);
        Uri uploadUri = await StartResumableSessionAsync(accessToken, metadata, fileInfo.Length, mimeType, token);

        progress?.Report(new(0, fileInfo.Length));
        await using var stream = new FileStream(videoPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 128 * 1024, useAsync: true);
        byte[] buffer = new byte[Math.Min(chunkSize, fileInfo.Length)];
        long offset = 0;

        while (offset < fileInfo.Length)
        {
            token.ThrowIfCancellationRequested();
            int read = await ReadFullChunkAsync(stream, buffer, token);
            if (read <= 0)
                throw new IOException("The video file ended before all bytes were uploaded.");

            long end = offset + read - 1;
            using var request = new HttpRequestMessage(HttpMethod.Put, uploadUri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            var content = new ByteArrayContent(buffer, 0, read);
            content.Headers.ContentType = new MediaTypeHeaderValue(mimeType);
            content.Headers.ContentRange = new ContentRangeHeaderValue(offset, end, fileInfo.Length);
            request.Content = content;

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(RequestTimeout);
            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(request, limit.Token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException("Uploading a video chunk to YouTube timed out.");
            }

            using (response)
            {
                offset += read;
                progress?.Report(new(offset, fileInfo.Length));

                if ((int)response.StatusCode == 308)
                {
                    if (offset >= fileInfo.Length)
                        throw new InvalidDataException("YouTube reported an incomplete upload after receiving the final chunk.");
                    continue;
                }

                string body = await response.Content.ReadAsStringAsync(limit.Token);
                if (!response.IsSuccessStatusCode)
                    throw CreateApiError("YouTube rejected the video upload.", response.StatusCode, body, settings.ClientSecret, settings.RefreshToken, accessToken);

                return ParseUploadResult(body, metadata.Privacy, settings.AccountEmail);
            }
        }

        throw new InvalidDataException("YouTube did not return a video ID after receiving the file.");
    }

    internal static Uri BuildAuthorizationUri(string clientId, string redirectUri, string state, string codeChallenge)
    {
        var query = string.Join("&",
            $"client_id={Uri.EscapeDataString(clientId)}",
            $"redirect_uri={Uri.EscapeDataString(redirectUri)}",
            "response_type=code",
            $"scope={Uri.EscapeDataString(Scopes)}",
            "access_type=offline",
            $"prompt={Uri.EscapeDataString("select_account consent")}",
            $"state={Uri.EscapeDataString(state)}",
            $"code_challenge={Uri.EscapeDataString(codeChallenge)}",
            "code_challenge_method=S256");
        return new Uri($"{AuthorizationEndpoint}?{query}");
    }

    internal static string VideoMimeType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" => "video/mp4",
        ".mov" => "video/quicktime",
        ".mkv" => "video/x-matroska",
        ".avi" => "video/x-msvideo",
        ".webm" => "video/webm",
        _ => "application/octet-stream"
    };

    private async Task<(string AccessToken, string? RefreshToken)> ExchangeAuthorizationCodeAsync(
        string clientId, string clientSecret, string code, string codeVerifier, string redirectUri, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["code"] = code,
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["redirect_uri"] = redirectUri,
                ["grant_type"] = "authorization_code",
                ["code_verifier"] = codeVerifier
            })
        };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(RequestTimeout);
        using var response = await SendWithTimeoutAsync(request, limit.Token, token, "Exchanging Google authorization code timed out.");
        string body = await response.Content.ReadAsStringAsync(limit.Token);
        if (!response.IsSuccessStatusCode)
            throw CreateApiError("Google rejected the sign-in token exchange.", response.StatusCode, body, clientSecret);

        using var document = JsonDocument.Parse(body);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("access_token", out var accessProp)
            || accessProp.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(accessProp.GetString()))
            throw new InvalidDataException("Google returned no access token.");

        string? refresh = document.RootElement.TryGetProperty("refresh_token", out var refreshProp)
            && refreshProp.ValueKind == JsonValueKind.String ? refreshProp.GetString() : null;
        return (accessProp.GetString()!, refresh);
    }

    private async Task<string> RefreshAccessTokenAsync(YouTubeConnectionSettings settings, CancellationToken token)
    {
        string clientId = settings.ClientId.Trim();
        string clientSecret = settings.ClientSecret.Trim();
        string refreshToken = settings.RefreshToken.Trim();
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["refresh_token"] = refreshToken,
                ["grant_type"] = "refresh_token"
            })
        };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(RequestTimeout);
        using var response = await SendWithTimeoutAsync(request, limit.Token, token, "Refreshing the YouTube access token timed out.");
        string body = await response.Content.ReadAsStringAsync(limit.Token);
        if (!response.IsSuccessStatusCode)
        {
            if (body.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Your YouTube sign-in expired or was revoked. Click Sign in with Google to reconnect.");
            throw CreateApiError("Could not refresh your YouTube sign-in.", response.StatusCode, body, clientSecret, refreshToken);
        }

        using var document = JsonDocument.Parse(body);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("access_token", out var accessProp)
            || accessProp.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(accessProp.GetString()))
            throw new InvalidDataException("Google returned no access token when refreshing credentials.");
        return accessProp.GetString()!;
    }

    private async Task<string> TryFetchChannelTitleAsync(string accessToken, CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ChannelsEndpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(RequestTimeout);
            using var response = await SendWithTimeoutAsync(request, limit.Token, token, "Reading YouTube channel info timed out.");
            if (!response.IsSuccessStatusCode)
                return "";
            string body = await response.Content.ReadAsStringAsync(limit.Token);
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
                && items.GetArrayLength() > 0
                && items[0].TryGetProperty("snippet", out var snippet) && snippet.ValueKind == JsonValueKind.Object
                && snippet.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String)
                return title.GetString()?.Trim() ?? "";
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TimeoutException)
        {
            // Channel display name is optional; sign-in still succeeded.
        }
        return "";
    }

    private async Task<string> TryFetchAccountEmailAsync(string accessToken, CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, UserInfoEndpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(RequestTimeout);
            using var response = await SendWithTimeoutAsync(request, limit.Token, token, "Reading Google account email timed out.");
            if (!response.IsSuccessStatusCode)
                return "";
            string body = await response.Content.ReadAsStringAsync(limit.Token);
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("email", out var email) && email.ValueKind == JsonValueKind.String)
                return email.GetString()?.Trim() ?? "";
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TimeoutException)
        {
            // Account email is optional; sign-in still succeeded.
        }
        return "";
    }

    private async Task<Uri> StartResumableSessionAsync(
        string accessToken, YouTubeUploadMetadata metadata, long fileLength, string mimeType, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ResumableUploadEndpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Add("X-Upload-Content-Length", fileLength.ToString(System.Globalization.CultureInfo.InvariantCulture));
        request.Headers.Add("X-Upload-Content-Type", mimeType);
        request.Content = JsonContent.Create(new
        {
            snippet = new
            {
                title = metadata.Title.Trim(),
                description = metadata.Description?.Trim() ?? "",
                tags = metadata.Tags,
                categoryId = "22"
            },
            status = new
            {
                privacyStatus = metadata.Privacy.ToString().ToLowerInvariant(),
                selfDeclaredMadeForKids = metadata.MadeForKids
            }
        });

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(RequestTimeout);
        using var response = await SendWithTimeoutAsync(request, limit.Token, token, "Starting the YouTube upload timed out.");
        if (!response.IsSuccessStatusCode)
        {
            string body = await response.Content.ReadAsStringAsync(limit.Token);
            throw CreateApiError("YouTube rejected the upload request.", response.StatusCode, body, accessToken);
        }

        Uri? location = response.Headers.Location;
        if (location is null || !location.IsAbsoluteUri || location.Scheme != Uri.UriSchemeHttps
            || location.UserInfo.Length != 0 || location.Fragment.Length != 0)
            throw new InvalidDataException("YouTube did not return a valid HTTPS resumable upload URL.");
        return location;
    }

    private static YouTubeUploadResult ParseUploadResult(string body, YouTubePrivacy requestedPrivacy, string? accountEmail)
    {
        using var document = JsonDocument.Parse(body);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("id", out var idProp)
            || idProp.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(idProp.GetString()))
            throw new InvalidDataException("YouTube completed the upload without returning a video ID.");

        string videoId = idProp.GetString()!.Trim();
        string effectivePrivacy = requestedPrivacy.ToString().ToLowerInvariant();
        if (document.RootElement.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.Object
            && status.TryGetProperty("privacyStatus", out var privacyProp) && privacyProp.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(privacyProp.GetString()))
            effectivePrivacy = privacyProp.GetString()!.Trim().ToLowerInvariant();

        string encodedId = Uri.EscapeDataString(videoId);
        string watchUrl = $"https://youtu.be/{encodedId}";
        string email = (accountEmail ?? "").Trim();
        string openWatchUrl = email.Length > 0
            ? $"https://www.youtube.com/watch?v={encodedId}&authuser={Uri.EscapeDataString(email)}"
            : watchUrl;
        string studioUrl = email.Length > 0
            ? $"https://studio.youtube.com/video/{encodedId}/edit?authuser={Uri.EscapeDataString(email)}"
            : $"https://studio.youtube.com/video/{encodedId}/edit";
        return new YouTubeUploadResult(
            videoId,
            watchUrl,
            openWatchUrl,
            studioUrl,
            requestedPrivacy,
            effectivePrivacy);
    }

    private async Task<HttpResponseMessage> SendWithTimeoutAsync(
        HttpRequestMessage request, CancellationToken limitToken, CancellationToken callerToken, string timeoutMessage)
    {
        try
        {
            return await http.SendAsync(request, limitToken);
        }
        catch (OperationCanceledException) when (!callerToken.IsCancellationRequested)
        {
            throw new TimeoutException(timeoutMessage);
        }
    }

    private static async Task<int> ReadFullChunkAsync(Stream stream, byte[] buffer, CancellationToken token)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), token);
            if (read == 0)
                break;
            total += read;
        }
        return total;
    }

    private static async Task<string> WaitForOAuthCallbackAsync(TcpListener listener, string expectedState, CancellationToken token)
    {
        while (true)
        {
            using var tcp = await listener.AcceptTcpClientAsync(token);
            using var stream = tcp.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            string? requestLine = await reader.ReadLineAsync(token);
            if (string.IsNullOrWhiteSpace(requestLine))
                continue;
            string? line;
            while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(token))) { }

            string[] parts = requestLine.Split(' ');
            if (parts.Length < 2 || !string.Equals(parts[0], "GET", StringComparison.OrdinalIgnoreCase))
            {
                await WriteHttpResponseAsync(stream, "405 Method Not Allowed", "Method not allowed.", token);
                continue;
            }

            if (!Uri.TryCreate("http://127.0.0.1" + parts[1], UriKind.Absolute, out var requestUri)
                || !string.Equals(requestUri.AbsolutePath, "/callback", StringComparison.OrdinalIgnoreCase))
            {
                await WriteHttpResponseAsync(stream, "404 Not Found", "Not found.", token);
                continue;
            }

            var query = ParseQueryString(requestUri.Query);
            if (query.TryGetValue("error", out string? oauthError) && !string.IsNullOrWhiteSpace(oauthError))
            {
                string description = query.TryGetValue("error_description", out string? desc) && !string.IsNullOrWhiteSpace(desc)
                    ? $": {desc}" : "";
                await WriteHttpResponseAsync(stream, "200 OK",
                    "<html><body style=\"font-family:Segoe UI,sans-serif;background:#14232D;color:#E8F0F4;padding:32px\"><h2>Sign-in canceled</h2><p>You can close this tab and return to SeaClear.</p></body></html>",
                    token);
                throw new InvalidOperationException($"Google sign-in was not completed ({oauthError}{description}).");
            }

            if (!query.TryGetValue("state", out string? returnedState)
                || !FixedEquals(returnedState, expectedState)
                || !query.TryGetValue("code", out string? code)
                || string.IsNullOrWhiteSpace(code))
            {
                await WriteHttpResponseAsync(stream, "400 Bad Request",
                    "<html><body style=\"font-family:Segoe UI,sans-serif;background:#14232D;color:#E8F0F4;padding:32px\"><h2>Invalid sign-in callback</h2><p>Return to SeaClear and try again.</p></body></html>",
                    token);
                throw new InvalidDataException("The Google sign-in callback did not match the expected security state.");
            }

            await WriteHttpResponseAsync(stream, "200 OK",
                "<html><body style=\"font-family:Segoe UI,sans-serif;background:#14232D;color:#E8F0F4;padding:32px\"><h2>SeaClear is connected to YouTube</h2><p>You can close this tab and return to SeaClear.</p></body></html>",
                token);
            return code;
        }
    }

    private static async Task WriteHttpResponseAsync(NetworkStream stream, string status, string html, CancellationToken token)
    {
        byte[] body = Encoding.UTF8.GetBytes(html);
        string header = $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes, token);
        await stream.WriteAsync(body, token);
        await stream.FlushAsync(token);
    }

    private static Dictionary<string, string> ParseQueryString(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(query))
            return result;
        foreach (string pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int separator = pair.IndexOf('=');
            string key = separator < 0 ? pair : pair[..separator];
            string value = separator < 0 ? "" : pair[(separator + 1)..];
            result[Uri.UnescapeDataString(key.Replace('+', ' '))] = Uri.UnescapeDataString(value.Replace('+', ' '));
        }
        return result;
    }

    private static InvalidOperationException CreateApiError(string summary, HttpStatusCode status, string body, params string[] secrets)
    {
        string detail = "";
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (document.RootElement.TryGetProperty("error_description", out var desc) && desc.ValueKind == JsonValueKind.String)
                    detail = desc.GetString() ?? "";
                else if (document.RootElement.TryGetProperty("error", out var error))
                {
                    if (error.ValueKind == JsonValueKind.String)
                        detail = error.GetString() ?? "";
                    else if (error.ValueKind == JsonValueKind.Object
                        && error.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String)
                        detail = msg.GetString() ?? "";
                }
            }
        }
        catch (JsonException) { }

        string message = $"{summary} (HTTP {(int)status})" + (string.IsNullOrWhiteSpace(detail) ? "" : $" {detail}");
        foreach (string secret in secrets)
            if (!string.IsNullOrWhiteSpace(secret))
                message = message.Replace(secret, "[redacted]", StringComparison.Ordinal);
        return new InvalidOperationException(message);
    }

    private static bool FixedEquals(string a, string b)
    {
        byte[] left = Encoding.UTF8.GetBytes(a);
        byte[] right = Encoding.UTF8.GetBytes(b);
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }

    private static string CreateUrlSafeToken(int byteCount) => Base64Url(RandomNumberGenerator.GetBytes(byteCount));

    private static string Base64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static void LaunchBrowser(Uri uri) =>
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
}
