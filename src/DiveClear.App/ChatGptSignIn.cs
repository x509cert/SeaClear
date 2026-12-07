using System.Buffers.Text;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace DiveClear.App;

internal sealed partial class ChatGptSignIn(string directory, HttpClient http, Action<Uri> openBrowser)
{
    private const string Issuer = "https://auth.openai.com";
    private const string Resource = "https://api.openai.com/v1";
    private const string Dynamic = "dynamic_agent_client";
    private const string PlanScope = "chatgpt.tokens.use.direct";
    private const string Scopes = "openid profile email offline_access resource.invoke " + PlanScope;
    private const string TokenEndpoint = Issuer + "/api/accounts/oauth/token";

    internal async Task<ChatGptAccount> ConnectAsync(string? existingId, CancellationToken token)
    {
        string host;
        Registration? selected;
        using (await LockAsync(token).ConfigureAwait(false))
        {
            var state = Load();
            if (state is null)
            {
                state = new("urn:uuid:" + Guid.NewGuid().ToString("D"), []);
                Save(state);
            }
            host = state.Host;
            selected = existingId is null ? null : state.Find(existingId);
        }

        string clientId = selected?.ClientId ?? Dynamic;
        for (int attempt = 0; ; attempt++)
        {
            string nonce = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
            Uri Authorize(string redirect, string state, string challenge)
            {
                var query = new Dictionary<string, string>
                {
                    ["client_id"] = clientId,
                    ["ext_agent_host_id"] = host,
                    ["response_type"] = "code",
                    ["redirect_uri"] = redirect,
                    ["scope"] = Scopes,
                    ["resource"] = Resource,
                    ["state"] = state,
                    ["nonce"] = nonce,
                    ["code_challenge_method"] = "S256",
                    ["code_challenge"] = challenge
                };
                if (clientId == Dynamic)
                    query["agent_name_hint"] = "SeaClear";
                else
                {
                    if (selected?.Session is { } previous)
                    {
                        query["id_token_hint"] = previous.IdToken;
                        if (!previous.HasPermission)
                            query["prompt"] = "consent";
                    }
                    if (!string.IsNullOrWhiteSpace(selected?.Email))
                        query["login_hint"] = selected.Email;
                }
                return new Uri(Issuer + "/api/accounts/authorize?" +
                    string.Join('&', query.Select(p => p.Key + "=" + Uri.EscapeDataString(p.Value))));
            }
            void Open(Uri uri)
            {
                try { openBrowser(uri); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Shell launch errors can quote the entire URL, including an ID-token hint.
                    throw new InvalidOperationException("Could not open the browser for ChatGPT sign-in.");
                }
            }

            var grant = await BrowserAuthorization.AuthorizeAsync(Authorize, Open, "/auth/callback", token).ConfigureAwait(false);
            if (clientId == Dynamic)
            {
                if (string.IsNullOrWhiteSpace(grant.ClientId) || grant.ClientId == Dynamic || grant.ClientId.Length > 512
                    || grant.ClientId.Any(c => c <= ' ' || c >= 127))
                    throw new InvalidDataException("OpenAI did not issue a client ID for this registration.");
                clientId = grant.ClientId;
            }
            else if (grant.ClientId is not null && grant.ClientId != clientId)
                throw new InvalidDataException("The callback did not match the selected ChatGPT registration.");

            using var writeLock = await LockAsync(token).ConfigureAwait(false);
            var saved = Load();
            if (saved is null || saved.Host != host || saved.Accounts.GetValueOrDefault(clientId)?.Revision != selected?.Revision)
                throw new InvalidOperationException("This ChatGPT registration changed during sign-in. Try again.");

            using var exchange = Form(TokenEndpoint, new()
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = clientId,
                ["code"] = grant.Code,
                ["code_verifier"] = grant.Verifier,
                ["redirect_uri"] = grant.RedirectUri,
                ["resource"] = Resource
            });
            JsonDocument response;
            try { response = await JsonAsync(exchange, token).ConfigureAwait(false); }
            catch (OpenAiFailure ex) when (attempt == 0 && ex.Code == "invalid_grant" && ex.Status == HttpStatusCode.BadRequest)
            {
                // A spent/expired code needs fresh state, PKCE and nonce, but not a second registration.
                continue;
            }
            using (response)
            {
                var body = response.RootElement;
                string jwt = Required(body, "id_token");
                var (subject, email) = await VerifyIdentityAsync(jwt, clientId, nonce, token).ConfigureAwait(false);
                if (selected is not null && subject != selected.Subject)
                    throw new InvalidDataException("The signed-in identity does not match the selected ChatGPT registration.");
                var credentials = ReadCredentials(body, jwt, previousScopes: null);
                string label = selected?.Label ?? $"{(string.IsNullOrWhiteSpace(email) ? "ChatGPT" : email)} (account {saved.Accounts.Count + 1})";
                Registration account = new(clientId, subject, email, label, Guid.NewGuid(), credentials);
                token.ThrowIfCancellationRequested();
                saved.Accounts[clientId] = account;
                Save(saved);
                RequirePermission(credentials);
                return account.Display();
            }
        }
    }

    internal async Task<string> GetAccessTokenAsync(string id, CancellationToken token)
    {
        using var writeLock = await LockAsync(token).ConfigureAwait(false);
        var state = Load() ?? throw SignInRequired();
        var account = state.Find(id);
        var session = account.Session ?? throw SignInRequired();
        RequirePermission(session);
        if (session.Expires > DateTimeOffset.UtcNow.AddMinutes(1) ||
            (session.Refresh is null && session.Expires > DateTimeOffset.UtcNow))
            return session.Access;
        if (session.Refresh is null)
            throw SignInRequired();
        using var request = Form(TokenEndpoint, new()
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = id,
            ["refresh_token"] = session.Refresh,
            ["resource"] = Resource
        });
        try
        {
            // Once rotation starts, finish the bounded exchange and publish the replacement even if the caller cancels.
            using var response = await JsonAsync(request, CancellationToken.None).ConfigureAwait(false);
            // The originally validated ID token remains a valid account hint even after expiry.
            var updated = ReadCredentials(response.RootElement, session.IdToken, session.Scopes);
            state.Accounts[id] = account with { Session = updated };
            Save(state);
            token.ThrowIfCancellationRequested();
            RequirePermission(updated);
            return updated.Access;
        }
        catch (OpenAiFailure ex) when ((ex.Status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized) &&
            (ex.Code is "invalid_grant" or "invalid_refresh_token" or "token_expired" or "refresh_token_expired"
                or "refresh_token_invalidated" or "refresh_token_reused"))
        {
            state.Accounts[id] = account with { Session = null, Revision = Guid.NewGuid() };
            Save(state);
            throw SignInRequired();
        }
    }

    private static InvalidOperationException SignInRequired() => new("Sign in again to use this ChatGPT account.");

    private static void RequirePermission(Credentials session)
    {
        if (!session.HasPermission)
            throw new InvalidOperationException("OpenAI did not grant permission to use this ChatGPT plan. Choose an eligible workspace or enter a separately billed OpenAI API key.");
    }

    private static Credentials ReadCredentials(JsonElement body, string idToken, string? previousScopes)
    {
        if (!string.Equals(Required(body, "token_type"), "Bearer", StringComparison.OrdinalIgnoreCase) ||
            !Number(body, "expires_in", out var seconds) || seconds is <= 0 or > int.MaxValue)
            throw new InvalidDataException("OpenAI returned an invalid token type or lifetime.");
        string scopes = body.TryGetProperty("scope", out _) ? Text(body, "scope") ?? "" : previousScopes ?? "";
        string? refresh = Text(body, "refresh_token");
        if (string.IsNullOrWhiteSpace(refresh))
        {
            if (previousScopes is not null || scopes.Split(' ').Contains("offline_access"))
                throw new InvalidDataException("OpenAI did not return the required refresh token. Sign in again.");
            refresh = null;
        }
        string access = Required(body, "access_token");
        if (access.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '.' or '_' or '~' or '+' or '/' or '=')))
            throw new InvalidDataException("OpenAI returned an invalid bearer token.");
        return new(access, refresh, idToken, scopes, DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    internal async Task<LlmModelInfo[]> ModelsAsync(string id, CancellationToken token)
    {
        string access = await GetAccessTokenAsync(id, token).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Get, Resource + "/models");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var response = await JsonAsync(request, token).ConfigureAwait(false);
        return RequiredArray(response.RootElement, "models").Where(m => Required(m, "visibility") == "list")
            .Select(m => new LlmModelInfo(Required(m, "slug"), Required(m, "display_name"),
                FetchedAt: DateTimeOffset.UtcNow)).ToArray();
    }

    internal async Task<bool> SignOutAsync(string id, CancellationToken token)
    {
        using var writeLock = await LockAsync(token).ConfigureAwait(false);
        var state = Load() ?? throw SignInRequired();
        var account = state.Find(id);
        try
        {
            if (account.Session?.Refresh is not { } refresh)
                return false;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using var discovery = new HttpRequestMessage(HttpMethod.Get, Issuer + "/.well-known/openid-configuration");
                    using var metadata = await JsonAsync(discovery, token).ConfigureAwait(false);
                    if (Text(metadata.RootElement, "issuer") != Issuer ||
                        !Uri.TryCreate(Text(metadata.RootElement, "revocation_endpoint"), UriKind.Absolute, out var endpoint) ||
                        endpoint.GetLeftPart(UriPartial.Authority) != Issuer || endpoint.UserInfo.Length != 0 || endpoint.Fragment.Length != 0)
                        return false;
                    using var revoke = Form(endpoint.AbsoluteUri, new()
                    {
                        ["token"] = refresh,
                        ["token_type_hint"] = "refresh_token",
                        ["client_id"] = id
                    });
                    using var deadline = Deadline(token);
                    using var result = await http.SendAsync(revoke, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
                    if (result.StatusCode == HttpStatusCode.OK)
                    {
                        await result.Content.LoadIntoBufferAsync(1024, deadline.Token).ConfigureAwait(false);
                        return (await result.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false)).Length == 0;
                    }
                    if ((int)result.StatusCode < 500)
                        return false;
                }
                catch (OpenAiFailure ex) when ((int)ex.Status < 500) { return false; }
                catch (Exception ex) when (ex is JsonException or InvalidDataException) { return false; }
                catch (Exception ex) when (!token.IsCancellationRequested &&
                    ex is HttpRequestException or IOException or OpenAiFailure or OperationCanceledException)
                { }
                if (attempt == 0)
                    await Task.Delay(350, token).ConfigureAwait(false);
            }
            return false;
        }
        finally
        {
            state.Accounts[id] = account with { Session = null, Revision = Guid.NewGuid() };
            Save(state);
        }
    }

    private static HttpRequestMessage Form(string uri, Dictionary<string, string> fields) =>
        new(HttpMethod.Post, uri) { Content = new FormUrlEncodedContent(fields) };

    private static CancellationTokenSource Deadline(CancellationToken token)
    {
        var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        return limit;
    }

    private sealed class OpenAiFailure(HttpStatusCode status, string? code)
        : InvalidOperationException($"OpenAI returned HTTP {(int)status}.")
    {
        public HttpStatusCode Status => status;
        public string? Code => code;
    }

    private async Task<JsonDocument> JsonAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var limit = Deadline(token);
        using var result = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        await result.Content.LoadIntoBufferAsync(1024 * 1024, limit.Token).ConfigureAwait(false);
        using var stream = await result.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        if (result.StatusCode == HttpStatusCode.OK)
        {
            try { return await JsonDocument.ParseAsync(stream, StrictJson, limit.Token).ConfigureAwait(false); }
            catch (JsonException) { throw new InvalidDataException("OpenAI returned an invalid JSON document."); }
        }
        string? code = null;
        try
        {
            using var error = await JsonDocument.ParseAsync(stream, StrictJson, limit.Token).ConfigureAwait(false);
            code = Text(error.RootElement, "error");
            if (code is null && error.RootElement.ValueKind == JsonValueKind.Object && error.RootElement.TryGetProperty("error", out var detail))
                code = Text(detail, "code");
        }
        catch (JsonException) { }
        // Do not expose a token endpoint's arbitrary response text to logs or UI.
        throw new OpenAiFailure(result.StatusCode, code);
    }
}
