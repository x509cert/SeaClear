using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;

namespace DiveClear.App;

internal sealed record BrowserGrant(string RedirectUri, string Verifier, string Code, string? ClientId);
internal sealed record GeminiGrant(string ClientId, string ClientSecret, string ProjectId, string RefreshToken);

internal static class BrowserAuthorization
{
    internal static async Task<BrowserGrant> AuthorizeAsync(Func<string, string, string, Uri> buildUri, Action<Uri> openBrowser,
        string callbackPath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string state = Base64Url(RandomNumberGenerator.GetBytes(32));
        string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(5));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var callback = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}{callbackPath}");
        openBrowser(buildUri(callback.AbsoluteUri, state, challenge));
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(limit.Token);
            using var stream = client.GetStream();
            byte[] buffer = new byte[16384];
            int count = 0;
            while (count < buffer.Length && buffer.AsSpan(0, count).IndexOf("\r\n\r\n"u8) < 0)
            {
                int n = await stream.ReadAsync(buffer.AsMemory(count), limit.Token);
                if (n == 0) break;
                count += n;
            }
            int end = buffer.AsSpan(0, count).IndexOf("\r\n"u8);
            string[] line = end < 0 ? [] : Encoding.ASCII.GetString(buffer, 0, end).Split(' ');
            Uri? uri = null;
            bool valid = count < buffer.Length && line.Length == 3 && line[0] == "GET" && line[1].StartsWith('/')
                && Uri.TryCreate(callback.GetLeftPart(UriPartial.Authority) + line[1], UriKind.Absolute, out uri)
                && uri.AbsolutePath == callbackPath;
            if (!valid)
            {
                await ReplyAsync(stream, "404 Not Found", "Not found.", limit.Token);
                continue;
            }
            var query = HttpUtility.ParseQueryString(uri!.Query);
            if (query["state"] != state || query["error"] is not null || query.GetValues("code") is not [var code]
                || string.IsNullOrWhiteSpace(code) || query.GetValues("client_id") is { Length: > 1 })
            {
                await ReplyAsync(stream, "400 Bad Request", "Authorization did not complete. Return to SeaClear.", limit.Token);
                throw new InvalidDataException(query["error"] == "access_denied" ? "Authorization was declined." : "Invalid provider authorization callback.");
            }
            await ReplyAsync(stream, "200 OK", "Return to SeaClear to finish connecting. You can close this tab.", limit.Token);
            return new(callback.AbsoluteUri, verifier, code, query["client_id"]);
        }
    }

    private static Task ReplyAsync(NetworkStream stream, string status, string text, CancellationToken token) =>
        stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/plain\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\nContent-Length: {text.Length}\r\n\r\n{text}"), token).AsTask();

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static async Task<GeminiGrant> ConnectGeminiAsync(string clientFile, HttpClient http, Action<Uri> openBrowser, CancellationToken token)
    {
        if (new FileInfo(clientFile).Length > 64 * 1024)
            throw new InvalidDataException("Choose a Google Desktop OAuth client JSON file.");
        using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(clientFile, token));
        if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("installed", out var desktop))
            throw new InvalidDataException("Choose a Desktop app client JSON, not a web client or service account.");
        string id = Required(desktop, "client_id"), secret = Required(desktop, "client_secret"), project = Required(desktop, "project_id");
        if (!project.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            throw new InvalidDataException("Invalid Google Cloud project ID.");
        var grant = await AuthorizeAsync((redirect, state, challenge) => new Uri(
            $"https://accounts.google.com/o/oauth2/v2/auth?response_type=code&access_type=offline&prompt=consent&client_id={Uri.EscapeDataString(id)}" +
            $"&scope={Uri.EscapeDataString("https://www.googleapis.com/auth/cloud-platform")}&redirect_uri={Uri.EscapeDataString(redirect)}" +
            $"&state={state}&code_challenge={challenge}&code_challenge_method=S256"), openBrowser, "/callback", token);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = id,
            ["client_secret"] = secret,
            ["code"] = grant.Code,
            ["code_verifier"] = grant.Verifier,
            ["redirect_uri"] = grant.RedirectUri
        });
        string refresh = await ExchangeAsync(http, "https://oauth2.googleapis.com/token", form, "refresh_token", token);
        return new(id, secret, project, refresh);
    }

    internal static async Task<string> RefreshGeminiAsync(GeminiGrant grant, HttpClient http, CancellationToken token)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = grant.ClientId,
            ["client_secret"] = grant.ClientSecret,
            ["refresh_token"] = grant.RefreshToken
        });
        return await ExchangeAsync(http, "https://oauth2.googleapis.com/token", form, "access_token", token);
    }

    private static async Task<string> ExchangeAsync(HttpClient http, string url, HttpContent body, string field, CancellationToken token)
    {
        using var response = await http.PostAsync(url, body, token);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Provider authorization failed (HTTP {(int)response.StatusCode}). Check the account and sign in again.");
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        return Required(json.RootElement, field);
    }

    private static string Required(JsonElement obj, string field) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String
        && v.GetString() is { Length: > 0 } value && !value.Any(char.IsWhiteSpace)
            ? value : throw new InvalidDataException($"Missing or invalid {field} in provider credentials.");
}
