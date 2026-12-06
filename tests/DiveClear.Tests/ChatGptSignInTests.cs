using System.Buffers.Text;
using System.Collections.Specialized;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using DiveClear.App;

namespace DiveClear.Tests;

internal static partial class Program
{
    private static async Task RunChatGptSignInTests()
    {
        await TestAsync("ChatGPT registrations keep separate workspace grants, stable host and client IDs, and current models", async () =>
        {
            using var test = new ChatGptIssuer();
            var service = test.Service;
            var a = await service.ConnectAsync(null, default);
            var first = test.Authorization;
            Check(first["client_id"] == "dynamic_agent_client" && first["agent_name_hint"] == "SeaClear" &&
                first["scope"]!.Split(' ').ToHashSet().SetEquals(ChatGptIssuer.Scopes.Split(' ')) &&
                first["response_type"] == "code" && first["code_challenge_method"] == "S256" && first["resource"] == ChatGptIssuer.Resource,
                "The first registration omitted a required parameter.");
            string host = first["ext_agent_host_id"]!;
            Check(Guid.TryParse(host.Replace("urn:uuid:", ""), out _), "Missing stable host identity.");
            string accessA = await service.GetAccessTokenAsync(a.Id, default);
            test.NextClient = "oaiapp_workspace_b";
            var b = await test.NewService().ConnectAsync(null, default);
            Check(a.Id != b.Id && a.Label != b.Label && test.NewService().Accounts().SequenceEqual(new[] { a, b }),
                "The two registrations with the same email and subject were merged or mislabeled.");
            Check(test.Authorization["ext_agent_host_id"] == host && test.Authorization["nonce"] != first["nonce"] &&
                test.Authorization["state"] != first["state"] && test.Authorization["code_challenge"] != first["code_challenge"],
                "The host changed across restarts, or an authorization secret was reused.");
            var models = await service.ModelsAsync(a.Id, default);
            Check(models.Select(x => x.Key).SequenceEqual(["z", "a"]) && models[0].Value == "Zed" && test.ModelBearer == accessA,
                "The account picker did not use the selected account or preserve visibility/order/display names.");
            var profile = LlmConnectionProfile.Default(LlmProvider.OpenAI) with { Model = models[0].Key, Account = new(ChatGptId: a.Id) };
            foreach (bool image in new[] { false, true })
            {
                test.ExpectImage = image;
                var reply = await test.Inference.TestAsync(LlmProvider.OpenAI, profile, "Describe this reef.", default, includeImage: image);
                Check(reply == "Reef [access key redacted]", "The Responses stream did not complete or the caller failed to redact its credential.");
            }
            test.Defect = "models";
            await ThrowsAsync<InvalidDataException>(() => service.ModelsAsync(a.Id, default));
            test.Defect = "";

            string oldHint = test.JwtByClient[a.Id];
            Check(await service.ConnectAsync(a.Id, default) == a && test.Authorization["agent_name_hint"] is null &&
                test.Authorization["client_id"] == a.Id && test.Authorization["id_token_hint"] == oldHint &&
                test.Authorization["login_hint"] == "diver@example.test", "Returning authorization did not use its original registration.");
            test.RevocationFailures = 1;
            Check(await service.SignOutAsync(a.Id, default) && test.Revocations == 2, "Revocation was not retried or confirmed.");
            await ThrowsAsync<InvalidOperationException>(() => service.GetAccessTokenAsync(a.Id, default));
            Check((await service.GetAccessTokenAsync(b.Id, default)).Contains(b.Id) && service.Accounts().Count == 2,
                "Signing out removed a registration or affected the other account.");
            await test.NewService().ConnectAsync(a.Id, default);
            Check(test.Authorization["client_id"] == a.Id && test.Authorization["id_token_hint"] is null &&
                test.Authorization["ext_agent_host_id"] == host, "Signing out discarded the registration or retained a credential hint.");
            foreach (string file in Directory.EnumerateFiles(test.Store))
            {
                string data = Encoding.UTF8.GetString(File.ReadAllBytes(file));
                Check(!data.Contains("synthetic-access") && !data.Contains("synthetic-refresh") && !data.Contains(oldHint) &&
                    !data.Contains("diver@example.test"), "The credential store contains unprotected session data.");
            }
            await test.Inference.ForgetLocalAccountsAsync(LlmProvider.OpenAI, default);
            Check(test.NewService().Accounts().Count == 0, "Removing credentials left ChatGPT registrations on disk.");
            await ThrowsAsync<InvalidOperationException>(() => test.NewService().GetAccessTokenAsync(b.Id, default));
        });

        await TestAsync("ChatGPT validates signed identity before substituting credentials", async () =>
        {
            using var test = new ChatGptIssuer();
            var account = await test.Service.ConnectAsync(null, default);
            string original = await test.Service.GetAccessTokenAsync(account.Id, default);
            foreach (string defect in new[] { "signature", "alg", "issuer", "audience", "azp", "nonce", "expired", "subject", "callback",
                "keys", "key_bytes", "claims_json" })
            {
                test.Defect = defect;
                await ThrowsAsync<InvalidDataException>(() => test.Service.ConnectAsync(account.Id, default));
                Check(await test.Service.GetAccessTokenAsync(account.Id, default) == original,
                    $"The rejected {defect} replaced the prior session.");
            }
        });

        await TestAsync("ChatGPT enforces actual granted scope and reuses the issued ID after an expired code", async () =>
        {
            using var test = new ChatGptIssuer { GrantScopes = "openid email offline_access", SpentCode = true };
            await ThrowsAsync<InvalidOperationException>(() => test.Service.ConnectAsync(null, default));
            var saved = test.Service.Accounts().Single();
            Check(test.Authorization["client_id"] == saved.Id && test.Authorization["agent_name_hint"] is null,
                "Code recovery attempted a duplicate registration.");
            await ThrowsAsync<InvalidOperationException>(() => test.Service.ModelsAsync(saved.Id, default));
            Check(test.ModelBearer is null, "Missing plan permission did not block inference credentials.");
            test.GrantScopes = ChatGptIssuer.Scopes;
            Check(await test.Service.ConnectAsync(saved.Id, default) == saved && test.Authorization["prompt"] == "consent",
                "A scope-denied registration could not enable plan usage.");
        });

        await TestAsync("ChatGPT serializes rotating refreshes across store handles and discards an unconfirmed sign-out locally", async () =>
        {
            using var test = new ChatGptIssuer { ShortLived = true };
            var account = await test.Service.ConnectAsync(null, default);
            test.ShortLived = false;
            string[] tokens = await Task.WhenAll(test.Service.GetAccessTokenAsync(account.Id, default),
                test.NewService().GetAccessTokenAsync(account.Id, default));
            Check(tokens[0] == tokens[1] && test.Refreshes == 1, "Concurrent instances raced or reused a rotated token.");
            Check(await test.NewService().GetAccessTokenAsync(account.Id, default) == tokens[0], "Rotated access was not persisted.");
            test.RevocationFailures = 9;
            Check(!await test.Service.SignOutAsync(account.Id, default) && test.Revocations == 2, "Unconfirmed revocation was reported as successful.");
            await ThrowsAsync<InvalidOperationException>(() => test.NewService().GetAccessTokenAsync(account.Id, default));
            Check(test.Service.Accounts().Single() == account, "An unconfirmed revocation erased its reusable client mapping.");
        });

        await TestAsync("ChatGPT preserves sessions on transient refresh failure but clears terminal grants", async () =>
        {
            using var test = new ChatGptIssuer { ShortLived = true };
            var account = await test.Service.ConnectAsync(null, default);
            test.RefreshError = HttpStatusCode.ServiceUnavailable;
            await ThrowsAsync<InvalidOperationException>(() => test.Service.GetAccessTokenAsync(account.Id, default));
            test.RefreshError = HttpStatusCode.BadRequest;
            await ThrowsAsync<InvalidOperationException>(() => test.Service.GetAccessTokenAsync(account.Id, default));
            await ThrowsAsync<InvalidOperationException>(() => test.Service.GetAccessTokenAsync(account.Id, default));
            Check(test.Refreshes == 2 && test.Service.Accounts().Single() == account,
                "Refresh did not distinguish a transient error from a terminal invalid grant.");
        });

        await TestAsync("ChatGPT replies require completed inference, handle terminal errors, and bound deltas", async () =>
        {
            static async Task<string> Read(string sse)
            {
                using var content = new StringContent(sse, Encoding.UTF8, "text/event-stream");
                return await ChatGptSignIn.ReadReplyAsync(content, default);
            }
            const string delta = "event: response.output_text.delta\r\ndata: {\"type\":\"response.output_text.delta\",\r\ndata: \"delta\":\"🐟\"}\r\n\r\n";
            const string completed = "data: {\"type\":\"response.completed\"}\n\n";
            Check(await Read(": ready\n\n" + delta + delta + completed) == "🐟🐟", "SSE deltas or multiline framing were lost.");
            foreach (string terminal in new[] { "", "data: [DONE]\n\n", "data: {\"type\":\"error\"}\n\n", "data: {\"type\":\"response.incomplete\"}\n\n" })
                await ThrowsAsync<InvalidDataException>(() => Read(delta + terminal));
            try
            {
                await Read(delta + "data: {\"type\":\"response.failed\",\"response\":{\"error\":{\"code\":\"subscription_sharing_usage_limit_exceeded\",\"message\":\"synthetic-secret\"}}}\n\n");
                throw new InvalidOperationException("Partial output was returned after failure.");
            }
            catch (InvalidDataException ex)
            {
                Check(ex.Message.Contains("subscription_sharing_usage_limit_exceeded") && !ex.Message.Contains("synthetic-secret"),
                    "A stream failure lost its structured reason or echoed arbitrary server text.");
            }
            await ThrowsAsync<InvalidDataException>(() => Read($"data: {{\"type\":\"response.output_text.delta\",\"delta\":\"{new string('x', 1024 * 1024 + 1)}\"}}\n\n" + completed));
        });
    }

    private sealed class ChatGptIssuer : HttpMessageHandler
    {
        public const string Scopes = "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct";
        public const string Resource = "https://api.openai.com/v1";
        private const string Issuer = "https://auth.openai.com";
        private readonly RSA signing = RSA.Create(2048);
        private readonly HttpClient http;
        private readonly HttpClient loopback = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) };
        private readonly List<Task<HttpResponseMessage>> callbacks = [];
        private readonly Dictionary<string, string> latestRefresh = [];
        private int serial;
        public string Store { get; } = Path.Combine("artifacts", "tests", "chatgpt-" + Guid.NewGuid().ToString("N"));
        public Dictionary<string, string> JwtByClient { get; } = [];
        public NameValueCollection Authorization { get; private set; } = new();
        public LlmConnectionService Inference { get; }
        public ChatGptSignIn Service => Inference.ChatGpt;
        public string GrantScopes = Scopes, NextClient = "oaiapp_workspace_a", Defect = "";
        public HttpStatusCode? RefreshError;
        public string? ModelBearer;
        public bool ShortLived, SpentCode, ExpectImage;
        public int Refreshes, Revocations, RevocationFailures;

        public ChatGptIssuer()
        {
            http = new HttpClient(this, disposeHandler: false);
            Inference = new(http, Store, OpenBrowser);
        }

        public ChatGptSignIn NewService() => new(Store, http, OpenBrowser);

        private void OpenBrowser(Uri uri)
        {
            Check(uri.GetLeftPart(UriPartial.Path) == Issuer + "/api/accounts/authorize", "Browser opened an unexpected endpoint.");
            var query = Authorization = HttpUtility.ParseQueryString(uri.Query);
            var redirect = new Uri(query["redirect_uri"]!);
            Check(redirect.Scheme == "http" && redirect.Host == "127.0.0.1" && redirect.AbsolutePath == "/auth/callback",
                "Refusing a non-loopback or unexpected callback.");
            string issued = Defect == "callback" ? "&client_id=oaiapp_wrong" :
                query["client_id"] == "dynamic_agent_client" ? "&client_id=" + NextClient : "";
            callbacks.Add(loopback.GetAsync(redirect.AbsoluteUri + "?code=synthetic-code&state=" + Uri.EscapeDataString(query["state"]!) + issued));
        }

        private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) => new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
        };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            switch (request.RequestUri!.AbsoluteUri)
            {
                case Issuer + "/.well-known/jwks.json":
                    if (Defect == "keys")
                        return Json(new { missing_keys = true });
                    var key = signing.ExportParameters(false);
                    return Json(new { keys = new[] { new { kid = "synthetic", kty = "RSA", alg = "RS256", use = "sig", n = Defect == "key_bytes" ? "A" : Base64Url.EncodeToString(key.Modulus!), e = Base64Url.EncodeToString(key.Exponent!) } } });
                case Issuer + "/.well-known/openid-configuration":
                    return Json(new { issuer = Issuer, revocation_endpoint = Issuer + "/fixture/revoke" });
                case Resource + "/models":
                    ModelBearer = request.Headers.Authorization?.Parameter;
                    Check(request.Headers.Authorization?.Scheme == "Bearer" && request.Method == HttpMethod.Get, "Missing model authorization.");
                    if (Defect == "models")
                        return Json(new { data = Array.Empty<object>() });
                    return Json(new
                    {
                        models = new[] {
                            new { visibility = "list", slug = "z", display_name = "Zed" },
                            new { visibility = "hide", slug = "h", display_name = "Hidden" },
                            new { visibility = "list", slug = "a", display_name = "Ay" } }
                    });
                case Resource + "/responses":
                    Check(request.Method == HttpMethod.Post && request.Headers.Authorization?.Scheme == "Bearer" &&
                        ModelBearer is not null && request.Headers.Authorization.Parameter == ModelBearer,
                        "ChatGPT inference did not use the selected account's bearer.");
                    using (var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)))
                    {
                        var root = body.RootElement;
                        Check(root.GetProperty("store").ValueKind == JsonValueKind.False && root.GetProperty("stream").ValueKind == JsonValueKind.True &&
                            !root.TryGetProperty("max_output_tokens", out _) && root.GetProperty("model").GetString() == "z",
                            "ChatGPT inference request did not follow the preview contract.");
                        var input = root.GetProperty("input").EnumerateArray().Single();
                        var content = input.GetProperty("content");
                        Check(input.GetProperty("role").GetString() == "user", "The input did not use a user message.");
                        if (ExpectImage)
                        {
                            var parts = content.EnumerateArray().ToArray();
                            Check(parts.Length == 2 && parts[0].GetProperty("type").GetString() == "input_text" &&
                                parts[0].GetProperty("text").GetString() == "Describe this reef." &&
                                parts[1].GetProperty("type").GetString() == "input_image" &&
                                parts[1].GetProperty("image_url").GetString()!.StartsWith("data:image/png;base64,iVBOR", StringComparison.Ordinal),
                                "The ChatGPT image request lost the text or image.");
                        }
                        else
                            Check(content.GetString() == "Describe this reef.", "The ChatGPT text request lost its prompt.");
                    }
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("data: " + JsonSerializer.Serialize(new { type = "response.output_text.delta", delta = "Reef " + ModelBearer }) +
                            "\n\ndata: {\"type\":\"response.completed\"}\n\n", Encoding.UTF8, "text/event-stream")
                    };
                case Issuer + "/api/accounts/oauth/token":
                case Issuer + "/fixture/revoke":
                    break;
                default:
                    throw new InvalidOperationException("Unexpected destination in synthetic OAuth exchange.");
            }
            Check(request.Method == HttpMethod.Post && request.Content?.Headers.ContentType?.MediaType == "application/x-www-form-urlencoded",
                "OAuth token/revocation requests must be posted as forms.");
            var form = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(cancellationToken));
            string id = form["client_id"]!;
            Check(id != "dynamic_agent_client" && form["client_secret"] is null, "Unexpected client credentials.");
            if (request.RequestUri.AbsolutePath == "/fixture/revoke")
            {
                Revocations++;
                Check(form["token_type_hint"] == "refresh_token" && form["token"] == latestRefresh[id], "Wrong revocation token or account.");
                return new HttpResponseMessage(Revocations <= RevocationFailures ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
            }
            Check(form["resource"] == Resource, "Wrong token resource.");
            if (form["grant_type"] == "refresh_token")
            {
                Refreshes++;
                Check(form["refresh_token"] == latestRefresh[id] && form["scope"] is null, "Wrong refresh token or scope.");
                await Task.Delay(80, cancellationToken);
                if (RefreshError is { } status)
                    return Json(new { error = "invalid_grant" }, status);
            }
            else
            {
                Check(form["grant_type"] == "authorization_code" && form["code"] == "synthetic-code" &&
                    form["redirect_uri"] == Authorization["redirect_uri"] &&
                    Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]!))) == Authorization["code_challenge"],
                    "Exchange was not bound to the browser redirect and PKCE verifier.");
                if (SpentCode)
                {
                    SpentCode = false;
                    return Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest);
                }
                JwtByClient[id] = Sign(id);
            }
            serial++;
            latestRefresh[id] = $"synthetic-refresh-{id}-{serial}";
            return Json(new
            {
                token_type = "Bearer",
                expires_in = ShortLived ? 5 : 3600,
                scope = GrantScopes,
                access_token = $"synthetic-access-{id}-{serial}",
                refresh_token = latestRefresh[id],
                id_token = JwtByClient[id]
            });
        }

        private string Sign(string clientId)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var claims = new Dictionary<string, object?>
            {
                ["iss"] = Defect == "issuer" ? "https://other.example.test" : Issuer,
                ["aud"] = Defect switch { "audience" => "oaiapp_wrong", "azp" => new[] { "oaiapp_other", clientId }, _ => clientId },
                ["exp"] = now + (Defect == "expired" ? -3600 : 3600),
                ["iat"] = now,
                ["nonce"] = Defect == "nonce" ? "wrong" : Authorization["nonce"],
                ["sub"] = Defect == "subject" ? "other-diver" : "synthetic-diver",
                ["email"] = "diver@example.test"
            };
            string header = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new { alg = Defect == "alg" ? "none" : "RS256", kid = "synthetic" }));
            string input = header + "." + Base64Url.EncodeToString(Defect == "claims_json" ? "{"u8.ToArray() : JsonSerializer.SerializeToUtf8Bytes(claims));
            byte[] signature = signing.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            if (Defect == "signature")
                signature[0] ^= 1;
            return input + "." + Base64Url.EncodeToString(signature);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try
                {
                    foreach (var callback in callbacks)
                        callback.GetAwaiter().GetResult().Dispose();
                }
                finally
                {
                    loopback.Dispose();
                    http.Dispose();
                    signing.Dispose();
                    if (Directory.Exists(Store))
                        Directory.Delete(Store, recursive: true);
                }
            }
            base.Dispose(disposing);
        }
    }
}
