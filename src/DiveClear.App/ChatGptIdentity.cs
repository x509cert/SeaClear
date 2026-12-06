using System.Buffers.Text;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DiveClear.App;

internal sealed partial class ChatGptSignIn
{
    private static readonly JsonDocumentOptions StrictJson = new() { AllowDuplicateProperties = false, MaxDepth = 48 };
    private static string? Text(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static string Required(JsonElement parent, string name) =>
        Text(parent, name) is { } s && !string.IsNullOrWhiteSpace(s) ? s :
            throw new InvalidDataException($"OpenAI did not return the required {name} field.");

    private static JsonElement.ArrayEnumerator RequiredArray(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray() : throw new InvalidDataException($"OpenAI did not return a {name} array.");

    private static bool Number(JsonElement parent, string name, out long number)
    {
        number = 0;
        return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v) &&
            v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out number);
    }

    private async Task<(string Subject, string? Email)> VerifyIdentityAsync(string jwt, string clientId, string nonce, CancellationToken token)
    {
        try { return await ReadSignedIdentityAsync(jwt, clientId, nonce, token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is JsonException or FormatException or CryptographicException or ArgumentException)
        {
            throw new InvalidDataException("OpenAI returned an invalid ID token or signing key.");
        }
    }

    private async Task<(string Subject, string? Email)> ReadSignedIdentityAsync(string jwt, string clientId, string nonce, CancellationToken token)
    {
        static InvalidDataException Invalid() => new("OpenAI's ID token could not be verified.");
        static byte[] Decode(string part) => part.Length != 0 && part.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? Base64Url.DecodeFromChars(part) : throw Invalid();

        if (jwt.Length > 65536)
            throw Invalid();
        string[] parts = jwt.Split('.');
        if (parts.Length != 3)
            throw Invalid();
        using var header = JsonDocument.Parse(Decode(parts[0]), StrictJson);
        var h = header.RootElement;
        var kid = Required(h, "kid");
        if (Text(h, "alg") != "RS256" || h.TryGetProperty("crit", out _) || h.TryGetProperty("b64", out _))
            throw Invalid();

        using var request = new HttpRequestMessage(HttpMethod.Get, Issuer + "/.well-known/jwks.json");
        using var jwks = await JsonAsync(request, token).ConfigureAwait(false);
        var matching = RequiredArray(jwks.RootElement, "keys").Where(k => Text(k, "kid") == kid).Take(2).ToArray();
        if (matching.Length != 1)
            throw Invalid();
        var key = matching[0];
        if (Text(key, "kty") != "RSA" || (key.TryGetProperty("alg", out _) && Text(key, "alg") != "RS256")
            || (key.TryGetProperty("use", out _) && Text(key, "use") != "sig")
            || (key.TryGetProperty("key_ops", out var ops) && (ops.ValueKind != JsonValueKind.Array ||
                !ops.EnumerateArray().Any(op => op.ValueKind == JsonValueKind.String && op.GetString() == "verify"))))
            throw Invalid();
        byte[] n = Decode(Required(key, "n"));
        byte[] e = Decode(Required(key, "e"));
        if (n.Length is < 256 or > 1024 || n[0] == 0 || (n.Length == 256 && n[0] < 128) || e.Length is < 1 or > 8)
            throw Invalid();
        using var rsa = RSA.Create(new RSAParameters { Modulus = n, Exponent = e });
        if (rsa.KeySize < 2048 || !rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), Decode(parts[2]),
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw Invalid();

        using var payload = JsonDocument.Parse(Decode(parts[1]), StrictJson);
        var p = payload.RootElement;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (Text(p, "iss") != Issuer || !Number(p, "exp", out var exp) || exp <= now || !Number(p, "iat", out var iat)
            || iat > now + 5 || exp <= iat || (p.TryGetProperty("nbf", out _) && (!Number(p, "nbf", out var nbf) || nbf > now + 5))
            || (p.TryGetProperty("sid", out _) && string.IsNullOrWhiteSpace(Text(p, "sid")))
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Required(p, "nonce")), Encoding.UTF8.GetBytes(nonce)))
            throw Invalid();
        if (!p.TryGetProperty("aud", out var aud))
            throw Invalid();
        string?[] audiences = aud.ValueKind switch
        {
            JsonValueKind.String => [aud.GetString()],
            JsonValueKind.Array => aud.EnumerateArray().Select(a => a.ValueKind == JsonValueKind.String ? a.GetString() : null).ToArray(),
            _ => []
        };
        if (!audiences.Contains(clientId) || audiences.Any(string.IsNullOrWhiteSpace)
            || ((audiences.Length > 1 || p.TryGetProperty("azp", out _)) && Text(p, "azp") != clientId))
            throw Invalid();
        return (Required(p, "sub"), Text(p, "email"));
    }
}
