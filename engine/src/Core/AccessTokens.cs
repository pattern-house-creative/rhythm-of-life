using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Knowledge;

// The guest's Cloudflare Access sign-in, checked by the engine itself (docs/security.md, The guest door; docs/dev/sharing.md):
// the share container forwards the token Cloudflare put in Cf-Access-Jwt-Assertion, and nothing the container says about it
// is trusted. A token is accepted only when all of this holds, else the guest is not signed in:
// - three base64url parts, at most 8 KiB, its header naming RS256 and a key id;
// - the signature, by one of the team's current keys (https://<team>.cloudflareaccess.com/cdn-cgi/access/certs, fetched
//   over https with no redirect, kept an hour, fetched again for a key id it doesn't know at most once a minute);
// - iss the team's own address, aud naming the configured application (sharing.audience), type app when it says;
// - not expired, not before its time (a minute's leeway for clocks), issued, and lasting at most a day and five minutes
//   from when it was issued (Access is set to keep a sign-in 24 hours; a longer one is refused);
// - an email that is an email. The answer is that email, lower case.
// Tests give it their own keys through `fetch` and their own clock.
public sealed partial class AccessTokens(SharingSettings settings, Func<string, CancellationToken, Task<string>>? fetch = null, TimeProvider? clock = null)
{
    public const int MaxToken = 8192;
    public static readonly TimeSpan Leeway = TimeSpan.FromMinutes(1), LongestLife = TimeSpan.FromDays(1) + TimeSpan.FromMinutes(5);
    static readonly TimeSpan Kept = TimeSpan.FromHours(1), Retry = TimeSpan.FromMinutes(1);
    readonly TimeProvider time = clock ?? TimeProvider.System;
    readonly Func<string, CancellationToken, Task<string>> get = fetch ?? Fetch;
    readonly SemaphoreSlim gate = new(1, 1);
    Dictionary<string, RSAParameters> keys = new(StringComparer.Ordinal);
    DateTimeOffset fetchedAt = DateTimeOffset.MinValue, triedAt = DateTimeOffset.MinValue;

    // The email the token proves, or null when it is not accepted. Keys that can't be fetched answer null too.
    public async Task<string?> Email(string? token, CancellationToken ct)
    {
        if (settings.Issuer is not { } issuer || settings.Audience is not { } audience || settings.Certificates is not { } certificates) return null;
        if (string.IsNullOrEmpty(token) || token.Length > MaxToken) return null;
        var parts = token.Split('.');
        if (parts.Length != 3 || parts.Any(p => p.Length == 0)) return null;
        JsonElement header, payload;
        byte[] signature;
        try
        {
            using (var h = JsonDocument.Parse(Base64Url(parts[0]))) header = h.RootElement.Clone();
            using (var p = JsonDocument.Parse(Base64Url(parts[1]))) payload = p.RootElement.Clone();
            signature = Base64Url(parts[2]);
        }
        catch (Exception e) when (e is FormatException or JsonException or ArgumentException) { return null; }
        if (header.ValueKind != JsonValueKind.Object || payload.ValueKind != JsonValueKind.Object) return null;
        if (Text(header, "alg") != "RS256" || Text(header, "kid") is not { Length: > 0 and <= 200 } kid) return null;
        if (!Claims(payload, issuer, audience, out var email)) return null;
        if (await Key(kid, certificates, ct) is not { } key) return null;
        using var rsa = RSA.Create();
        try { rsa.ImportParameters(key); }
        catch (CryptographicException) { return null; }
        var signed = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
        return rsa.VerifyData(signed, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1) ? email : null;
    }

    bool Claims(JsonElement payload, string issuer, string audience, out string email)
    {
        email = "";
        var now = time.GetUtcNow();
        if (Text(payload, "iss") != issuer) return false;
        var aud = payload.TryGetProperty("aud", out var a) ? a : default;
        if (!(aud.ValueKind == JsonValueKind.String && aud.GetString() == audience
            || aud.ValueKind == JsonValueKind.Array && aud.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.GetString() == audience)))
            return false;
        if (payload.TryGetProperty("type", out var type) && !(type.ValueKind == JsonValueKind.String && type.GetString() == "app")) return false;
        if (Seconds(payload, "exp") is not { } exp || Seconds(payload, "iat") is not { } iat) return false;
        if (now >= exp || iat > now + Leeway || exp - iat > LongestLife || exp <= iat) return false;
        if (payload.TryGetProperty("nbf", out _) && (Seconds(payload, "nbf") is not { } nbf || nbf > now + Leeway)) return false;
        if (Text(payload, "email") is not { } given || given.Length > 254 || !EmailPattern().IsMatch(given)) return false;
        email = given.ToLowerInvariant();
        return true;
    }

    // The key with this id: from what was fetched within the hour, else fetched now (at most once a minute when it is
    // unknown, so a token naming made-up key ids can't make the engine call Cloudflare on every request).
    async Task<RSAParameters?> Key(string kid, string certificates, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (now - fetchedAt < Kept && keys.TryGetValue(kid, out var known)) return known;
        await gate.WaitAsync(ct);
        try
        {
            now = time.GetUtcNow();
            if (now - fetchedAt < Kept && keys.TryGetValue(kid, out known)) return known;
            if (now - triedAt < Retry) return keys.TryGetValue(kid, out known) && now - fetchedAt < Kept + Kept ? known : null;
            triedAt = now;
            try
            {
                keys = Parse(await get(certificates, ct));
                fetchedAt = now;
            }
            catch (Exception e) when (e is HttpRequestException or JsonException or FormatException || e is TaskCanceledException && !ct.IsCancellationRequested)
            {
                // Keys fetched less than two hours ago still serve while Cloudflare can't be reached.
                return keys.TryGetValue(kid, out known) && now - fetchedAt < Kept + Kept ? known : null;
            }
            return keys.TryGetValue(kid, out known) ? known : null;
        }
        finally { gate.Release(); }
    }

    // The RSA keys of a JWKS document ({keys: [{kid, kty: RSA, n, e}]}); anything else in it is left out.
    internal static Dictionary<string, RSAParameters> Parse(string json)
    {
        var found = new Dictionary<string, RSAParameters>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("keys", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new FormatException("no keys");
        foreach (var key in list.EnumerateArray().Take(20))
        {
            if (key.ValueKind != JsonValueKind.Object || Text(key, "kty") != "RSA" || Text(key, "kid") is not { Length: > 0 and <= 200 } kid
                || Text(key, "n") is not { } n || Text(key, "e") is not { } e) continue;
            if (Text(key, "alg") is { } alg && alg != "RS256") continue;
            var modulus = Base64Url(n);
            if (modulus.Length < 256) continue; // under 2048 bits
            found[kid] = new RSAParameters { Modulus = modulus, Exponent = Base64Url(e) };
        }
        return found;
    }

    // One GET over https, no redirect, a short time.
    static readonly HttpClient Client = new(new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5) })
    { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 256 * 1024 };
    static async Task<string> Fetch(string url, CancellationToken ct)
    {
        using var response = await Client.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"status {(int)response.StatusCode}");
        return await response.Content.ReadAsStringAsync(ct);
    }

    static string? Text(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static DateTimeOffset? Seconds(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var s) && s is > 0 and < 253402300799
            ? DateTimeOffset.FromUnixTimeSeconds(s) : null;

    internal static byte[] Base64Url(string text)
    {
        if (text.Length > MaxToken || text.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))) throw new FormatException("not base64url");
        var padded = text.Replace('-', '+').Replace('_', '/');
        padded += (padded.Length % 4) switch { 2 => "==", 3 => "=", 0 => "", _ => throw new FormatException("not base64url") };
        return Convert.FromBase64String(padded);
    }

    [GeneratedRegex(@"^[A-Za-z0-9.!#$%&'*+/=?^_`{|}~-]{1,64}@[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)+$")]
    private static partial Regex EmailPattern();
}
