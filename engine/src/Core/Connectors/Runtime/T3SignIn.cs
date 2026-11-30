using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Knowledge.Adapters;

namespace Knowledge.Connectors;

// A sign-in begun and not yet finished: what the code exchange needs, held in this engine's memory only, for ten minutes.
// The verifier never leaves the engine; the person carries only the authorization page's address and, back, the address
// it sent them to.
public sealed record T3PendingSignIn(Guid Id, Uri Endpoint, string Issuer, string TokenEndpoint, string? RevocationEndpoint,
    string ClientId, string Redirect, string Verifier, string State, string Subject, string Label, Guid? Connection, DateTimeOffset Expires);

// What a finished sign-in gave: the bearer token, when it ends, whether T3 granted operating access or read only, and its
// level as the token answer's scope tells it (Level): read-only, below-full or full.
public sealed record T3Grant(string Token, DateTimeOffset? Expires, bool Operate, string? RevocationEndpoint, string Level = "read-only");

// T3's own sign-in for an outside MCP client (docs/dev/agent-sessions.md): OAuth 2.1 authorization code with PKCE (S256),
// the server found from the MCP address by its protected-resource metadata, a client registered without a secret, and a
// redirect T3 sends the person's browser to after they approve. When the app gives its own address (back: https, or http
// on this computer, as T3 allows), that is the redirect, naming the sign-in (?rhythm-t3-sign-in=<id>), and the app
// finishes the sign-in by itself from the address it was sent back to. Otherwise it is a loopback address that is not
// served, and the person pastes that address back into Connections, as `claude mcp login --no-browser` does; nothing
// listens there and Rhythm opens no port. Either way the code in the address is single-use, expires in a minute and is
// worthless without this engine's verifier, and the state and issuer in it must be this sign-in's.
public sealed class T3SignIn(HttpMessageHandler? handler = null, TimeProvider? clock = null)
{
    public const string Redirect = "http://localhost/rhythm/t3-signed-in";
    // The member of the app's own address that names the sign-in T3 sends the browser back for.
    public const string Returns = "rhythm-t3-sign-in";
    public static readonly TimeSpan Lasts = TimeSpan.FromMinutes(10);
    readonly HttpClient http = AdapterHttp.Client(handler, TimeSpan.FromSeconds(30));
    readonly TimeProvider time = clock ?? TimeProvider.System;
    readonly ConcurrentDictionary<Guid, T3PendingSignIn> pending = new();

    // Discovers the environment's sign-in, registers Rhythm as a client and answers the page to open. back: the app's own
    // address (Back checks it), for T3 to send the browser back to; null for the address to paste.
    public async Task<(T3PendingSignIn SignIn, string Url)> Start(Uri endpoint, string subject, string label, Guid? connection, Uri? back,
        CancellationToken ct)
    {
        foreach (var old in pending.Values.Where(p => p.Expires <= time.GetUtcNow())) pending.TryRemove(old.Id, out _);
        var origin = new Uri(endpoint.GetLeftPart(UriPartial.Authority));
        var resource = await Json(new Uri(origin, "/.well-known/oauth-protected-resource" + endpoint.AbsolutePath), ct)
            ?? await Json(new Uri(origin, "/.well-known/oauth-protected-resource"), ct)
            ?? throw new RuntimeCallFailed(RuntimeCallFailed.Refused, "That address offers no T3 sign-in (no protected-resource metadata).", "no_metadata");
        var issuer = resource.TryGetProperty("authorization_servers", out var servers) && servers.ValueKind == JsonValueKind.Array
            && servers.GetArrayLength() > 0 && servers[0].ValueKind == JsonValueKind.String ? servers[0].GetString()! : origin.ToString().TrimEnd('/');
        var issuerUri = Same(origin, issuer, "its sign-in server");
        var server = await Json(new Uri(issuerUri, "/.well-known/oauth-authorization-server"), ct)
            ?? throw new RuntimeCallFailed(RuntimeCallFailed.Refused, "That address offers no T3 sign-in (no authorization-server metadata).", "no_metadata");
        string Endpoint(string name) => T3Client.Text(server, name) is { } e ? Same(origin, e, name).ToString()
            : throw new RuntimeCallFailed(RuntimeCallFailed.Refused, $"T3's sign-in names no {name}.", "no_metadata");
        if (!server.TryGetProperty("code_challenge_methods_supported", out var methods) || methods.ValueKind != JsonValueKind.Array
            || !methods.EnumerateArray().Any(m => m.ValueKind == JsonValueKind.String && m.GetString() == "S256"))
            throw new RuntimeCallFailed(RuntimeCallFailed.Refused, "T3's sign-in does not offer PKCE with S256.", "no_pkce");
        var authorize = Endpoint("authorization_endpoint");
        var token = Endpoint("token_endpoint");
        var register = Endpoint("registration_endpoint");
        var revoke = T3Client.Text(server, "revocation_endpoint") is { } r ? Same(origin, r, "revocation_endpoint").ToString() : null;
        var scopes = server.TryGetProperty("scopes_supported", out var s) && s.ValueKind == JsonValueKind.Array
            ? string.Join(' ', s.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Where(x => x.Length <= 64).Take(10))
            : "";

        var signInId = Guid.NewGuid();
        var redirect = back is null ? Redirect : $"{back.GetLeftPart(UriPartial.Authority)}/?{Returns}={signInId:D}";
        using var registration = new HttpRequestMessage(HttpMethod.Post, register)
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                client_name = "Rhythm of Life", redirect_uris = new[] { redirect }, grant_types = new[] { "authorization_code" },
                response_types = new[] { "code" }, token_endpoint_auth_method = "none",
            }), Encoding.UTF8, "application/json"),
        };
        var client = await Send(registration, ct);
        var clientId = T3Client.Text(client, "client_id") is { Length: > 0 and <= 10_240 } id ? id
            : throw new RuntimeCallFailed(RuntimeCallFailed.Invalid, "T3's sign-in registered no client.");

        var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        var state = Base64Url(RandomNumberGenerator.GetBytes(24));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var signIn = new T3PendingSignIn(signInId, endpoint, issuerUri.ToString().TrimEnd('/'), token, revoke, clientId, redirect, verifier, state,
            subject, label, connection, time.GetUtcNow() + Lasts);
        pending[signIn.Id] = signIn;
        var query = new Dictionary<string, string>
        {
            ["response_type"] = "code", ["client_id"] = clientId, ["redirect_uri"] = redirect, ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256", ["state"] = state, ["resource"] = endpoint.ToString(),
        };
        if (scopes.Length > 0) query["scope"] = scopes;
        return (signIn, authorize + "?" + string.Join("&", query.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}")));
    }

    public T3PendingSignIn? Pending(Guid id) =>
        pending.TryGetValue(id, out var found) && found.Expires > time.GetUtcNow() ? found : null;

    // Finishes a sign-in from the address T3 sent the person's browser to: its state must be this sign-in's, its issuer
    // T3's, and the code is exchanged once with this engine's verifier.
    public async Task<(T3PendingSignIn SignIn, T3Grant Grant)> Finish(Guid id, string returned, CancellationToken ct)
    {
        if (!pending.TryRemove(id, out var signIn) || signIn.Expires <= time.GetUtcNow())
            throw new RuntimeCallFailed(RuntimeCallFailed.Refused, "That sign-in has ended. Start it again.", "sign_in_ended");
        if (!Uri.TryCreate(returned.Trim(), UriKind.Absolute, out var back) || !Returned(signIn, back))
            throw new RuntimeCallFailed(RuntimeCallFailed.Refused, $"Paste the whole address your browser ended on; it starts {signIn.Redirect}.", "not_the_redirect");
        var query = System.Web.HttpUtility.ParseQueryString(back.Query);
        if (query["state"] != signIn.State) throw new RuntimeCallFailed(RuntimeCallFailed.Refused, "That address belongs to another sign-in.", "state_mismatch");
        if (query["iss"] is { } iss && iss.TrimEnd('/') != signIn.Issuer)
            throw new RuntimeCallFailed(RuntimeCallFailed.Refused, "That address came from another sign-in server.", "issuer_mismatch");
        if (query["error"] is { } error)
            throw new RuntimeCallFailed(RuntimeCallFailed.Refused, error == "access_denied" ? "The sign-in was declined in T3." : "T3 ended the sign-in without approving it.",
                System.Text.RegularExpressions.Regex.IsMatch(error, "^[a-z_]{1,40}$") ? error : "refused");
        var code = query["code"] is { Length: > 0 and <= 2000 } c ? c : throw new RuntimeCallFailed(RuntimeCallFailed.Refused, "That address carries no sign-in code.", "no_code");
        using var exchange = new HttpRequestMessage(HttpMethod.Post, signIn.TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = signIn.Redirect, ["client_id"] = signIn.ClientId,
                ["code_verifier"] = signIn.Verifier, ["resource"] = signIn.Endpoint.ToString(),
            }),
        };
        var answer = await Send(exchange, ct);
        var token = T3Client.Text(answer, "access_token") is { } t && ConnectorCredentials.Valid(t) ? t
            : throw new RuntimeCallFailed(RuntimeCallFailed.Invalid, "T3's sign-in answered no token.");
        if (!string.Equals(T3Client.Text(answer, "token_type"), "bearer", StringComparison.OrdinalIgnoreCase))
            throw new RuntimeCallFailed(RuntimeCallFailed.Invalid, "T3's sign-in answered a token Rhythm cannot send.");
        DateTimeOffset? expires = answer.TryGetProperty("expires_in", out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out var seconds) && seconds > 0
            ? time.GetUtcNow().AddSeconds(Math.Min(seconds, 400L * 24 * 3600)) : null;
        var scopes = (T3Client.Text(answer, "scope") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return (signIn, new T3Grant(token, expires, scopes.Any(x => x.EndsWith(":operate", StringComparison.Ordinal)), signIn.RevocationEndpoint, Level(scopes)));
    }

    // The level a token answer's scope says (T3 v0.1.13 mcpClientScopes, the same in v0.1.11): Read only is
    // orchestration:read alone; Full access adds settings:write and source-control:write to orchestration:operate; Supervised,
    // Auto-accept edits and Auto all answer orchestration:read orchestration:operate, so here they are one level, below-full.
    public static string Level(IReadOnlyCollection<string> scopes) =>
        !scopes.Any(x => x.EndsWith(":operate", StringComparison.Ordinal)) ? "read-only"
        : scopes.Contains("settings:write") && scopes.Contains("source-control:write") ? "full" : "below-full";

    // T3 acknowledges revocation even for a grant it already ended.
    public async Task<bool> Revoke(string? endpoint, string token, CancellationToken ct)
    {
        if (endpoint is null) return false;
        try
        {
            var form = new Dictionary<string, string> { ["token"] = token, ["token_type_hint"] = "access_token" };
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new FormUrlEncodedContent(form) };
            using var response = await http.SendAsync(request, ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or IOException || e is TaskCanceledException && !ct.IsCancellationRequested)
        { return false; }
    }

    // The app's own address T3 may send the browser back to: https, or http on this computer (T3 registers no other), its
    // root alone, with no user, query or fragment in it.
    public static Uri? Back(string? address)
    {
        if (address is null) return null;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var back) || back.UserInfo.Length > 0 || back.Query.Length > 0 || back.Fragment.Length > 0
            || back.AbsolutePath != "/" || !(back.Scheme == Uri.UriSchemeHttps || back.Scheme == Uri.UriSchemeHttp && back.IsLoopback))
            throw new RuntimeCallFailed(RuntimeCallFailed.Refused, "Rhythm's own address for T3 to send you back to is https, or http on this computer.", "bad_return");
        return back;
    }

    // The address T3 sent the browser to is this sign-in's redirect: the same scheme, host and path, and on the app's own
    // address the same sign-in named in it.
    static bool Returned(T3PendingSignIn signIn, Uri back)
    {
        var own = new Uri(signIn.Redirect);
        if (back.GetLeftPart(UriPartial.Path) != own.GetLeftPart(UriPartial.Path)) return false;
        var named = System.Web.HttpUtility.ParseQueryString(own.Query)[Returns];
        return named is null || System.Web.HttpUtility.ParseQueryString(back.Query)[Returns] == named;
    }

    // A sign-in endpoint must stay on the environment's own host: Rhythm never follows T3's metadata elsewhere.
    static Uri Same(Uri origin, string address, string what) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == origin.Scheme && uri.Authority == origin.Authority && uri.UserInfo.Length == 0
            ? uri : throw new RuntimeCallFailed(RuntimeCallFailed.Refused, $"T3's {what} is on another host; Rhythm signs in only on the environment's own.", "foreign_endpoint");

    async Task<JsonElement?> Json(Uri address, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, ct); }
        catch (Exception e) when (e is HttpRequestException or IOException || e is TaskCanceledException && !ct.IsCancellationRequested)
        { throw new RuntimeCallFailed(RuntimeCallFailed.Unreachable, "T3 did not answer at that address."); }
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (!response.IsSuccessStatusCode) throw new RuntimeCallFailed(RuntimeCallFailed.Refused, "T3 refused the sign-in discovery.", "discovery_refused");
            return Parse(await AdapterHttp.Read(response, 256 * 1024, ct));
        }
    }

    async Task<JsonElement> Send(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, ct); }
        catch (Exception e) when (e is HttpRequestException or IOException || e is TaskCanceledException && !ct.IsCancellationRequested)
        { throw new RuntimeCallFailed(RuntimeCallFailed.Unreachable, "T3's sign-in did not answer."); }
        using (response)
        {
            var body = Parse(await AdapterHttp.Read(response, 256 * 1024, ct));
            if (response.IsSuccessStatusCode) return body;
            var error = T3Client.Text(body, "error");
            throw new RuntimeCallFailed(RuntimeCallFailed.Refused, error == "invalid_grant"
                ? "T3 did not accept that sign-in code (it is used once and lasts a minute). Start the sign-in again."
                : "T3's sign-in refused the request.", error is not null && System.Text.RegularExpressions.Regex.IsMatch(error, "^[a-z_]{1,40}$") ? error : "refused");
        }
    }

    static JsonElement Parse(byte[] bytes)
    {
        try { var root = JsonDocument.Parse(bytes).RootElement; return root.ValueKind == JsonValueKind.Object ? root.Clone() : throw T3Client.Invalid("a sign-in answer is an object"); }
        catch (JsonException) { throw T3Client.Invalid("a sign-in answer is JSON"); }
    }

    static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
