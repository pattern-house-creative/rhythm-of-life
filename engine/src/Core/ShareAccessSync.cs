using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Knowledge;

// The Cloudflare Access allow-list, kept matched to the shares (docs/dev/sharing.md; docs/security.md, The guest door):
// only the emails a live share names may get Cloudflare's one-time code, so a stranger never reaches the share container
// nor takes one of the account's sign-in seats. The engine holds a Cloudflare API token limited to Access settings, in
// secrets/adapters/sharing_cloudflare_key, and changes one thing with it: the include list of the reusable Access policy
// sharing.cloudflare names (one rule per email; with no guest, one address that can receive no mail, since a policy
// needs a rule). It runs a minute after the engine starts, soon after a person changes a share (Kick), and every ten
// minutes, which also drops the people of shares past their end.
//
// That token could change any Access application or policy of the account (Access: Apps and Policies, Edit), the one in
// front of the household's own app included. So before any change the engine proves the policy is the share's alone, and
// changes nothing otherwise: it must be a reusable Allow policy; every Access application that uses it must be the share
// application (its AUD tag sharing.audience, its every domain the share address's host), and at least one must, every
// page of the account's applications read (by total_pages, or while a page comes back full) and each application's policies
// listed, the count found equal to the policy's own app_count; and it must hold nothing Rhythm does not know (mfa_config,
// connection_rules or any other setting), which a change could drop.
// What it sends back is the policy as it was read but the include list.
//
// Without sharing on, sharing.cloudflare's account and policy, or the key file, it does nothing and says so (state off):
// Cloudflare's list is then kept by hand. The engine checks every read whatever this list says. A failure is kept as the
// state Settings > Sharing shows, in words an owner can act on; nothing it meets, an answer of any shape included, stops
// the engine. The key, the emails and Cloudflare's text are never logged.
public sealed class ShareAccessSync(SharingSettings settings, ShareStore shares, ILogger<ShareAccessSync>? log = null,
    HttpMessageHandler? handler = null, string? keyFile = null, TimeProvider? clock = null) : BackgroundService
{
    public const string Nobody = "no-guests@sharing.invalid";
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(10);
    // The policy's fields a PUT sends back as they were read; Rhythm changes include alone.
    static readonly string[] Kept = ["exclude", "require", "session_duration", "approval_required", "approval_groups", "isolation_required",
        "purpose_justification_required", "purpose_justification_prompt"];
    // Every field a policy may hold for Rhythm to change it: what it sends back, what it changes, and Cloudflare's own
    // record of it. A policy holding any other (non-empty) field is left as it is.
    static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        "id", "uid", "name", "decision", "include", "created_at", "updated_at", "reusable", "app_count", "precedence",
        "exclude", "require", "session_duration", "approval_required", "approval_groups", "isolation_required",
        "purpose_justification_required", "purpose_justification_prompt",
    };
    const string Api = "https://api.cloudflare.com/client/v4";
    const int MostPages = 50, PerPage = 50;

    public sealed record Status(string State, DateTimeOffset? CheckedAt, string? Reason);

    readonly string key = keyFile ?? new AdapterSettings("sharing", new Dictionary<string, object?>()).SecretFile("cloudflare_key")!;
    readonly TimeProvider time = clock ?? TimeProvider.System;
    readonly HttpClient client = new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(10) })
    { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
    readonly SemaphoreSlim kicked = new(0, 1);
    volatile Status state = new("off", null, null);

    public Status Current => Configured(out _) ? state : new("off", null, null);

    // A person changed a share: sync soon, once, however many changes come together.
    public void Kick()
    {
        try { kicked.Release(); } catch (SemaphoreFullException) { }
    }

    bool Configured(out string token)
    {
        token = "";
        if (!settings.On || !settings.SyncNamed) return false;
        try
        {
            if (!File.Exists(key)) return false;
            token = File.ReadAllText(key).Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        return token.Length is >= 20 and <= 400 && token.All(c => c is > ' ' and < '\u007f');
    }

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(1), time, stopping); }
        catch (OperationCanceledException) { return; }
        while (!stopping.IsCancellationRequested)
        {
            // Sync answers every failure as a state; anything else that escapes it still never stops the engine.
            try { await Sync(stopping); }
            catch (Exception e) when (!stopping.IsCancellationRequested)
            {
                log?.LogWarning("share-allow-list: the sync stopped ({Kind})", e.GetType().Name);
                state = new("failing", time.GetUtcNow(), "The allow-list sync stopped unexpectedly; the engine tries again within ten minutes.");
            }
            catch (Exception) { return; }
            try { await kicked.WaitAsync(Every, stopping); await Task.Delay(TimeSpan.FromSeconds(3), time, stopping); }
            catch (OperationCanceledException) { return; }
        }
    }

    // One pass: the policy's include list made to match the live shares' people, once the policy is proved the share's
    // alone. The state it ends in.
    public async Task<Status> Sync(CancellationToken ct)
    {
        if (!Configured(out var token)) return state = new("off", null, null);
        var now = time.GetUtcNow();
        Status Failing(string reason) => state = new("failing", now, reason);
        try
        {
            var emails = await shares.GuestEmails(ct);
            var url = $"{Api}/accounts/{settings.CloudflareAccount}/access/policies/{settings.CloudflarePolicy}";
            if (await Send(HttpMethod.Get, url, token, null, ct) is not JsonObject read)
                return Failing("Cloudflare did not answer with the policy; check sharing.cloudflare and the key's Access permission.");
            if (Text(read["decision"]) != "allow") return Failing("The Access policy sharing.cloudflare names is not an Allow policy; Rhythm changed nothing.");
            if (read["reusable"]?.GetValueKind() != JsonValueKind.True)
                return Failing("The Access policy sharing.cloudflare names is not a reusable policy; make a reusable Allow policy used by the share application alone. Rhythm changed nothing.");
            var unknown = read.Where(f => !Known.Contains(f.Key) && Holds(f.Value)).Select(f => f.Key).Order(StringComparer.Ordinal).ToList();
            if (unknown.Count > 0)
                return Failing($"The Access policy holds settings Rhythm does not change ({string.Join(", ", unknown.Take(5))}), which a change could drop; Rhythm changed nothing. Use a plain policy for the share application alone.");
            var (users, unlisted) = await Users(token, ct);
            if (unlisted is not null) return Failing(unlisted);
            if (users!.Count == 0)
                return Failing("No Access application uses the policy sharing.cloudflare names; attach it to the share application. Rhythm changed nothing.");
            // Cloudflare's own count of the applications that use the policy must be the count found, so none was missed.
            if (read["app_count"] is not JsonValue counted || !counted.TryGetValue<int>(out var appCount) || appCount < 1)
                return Failing("Cloudflare did not say how many applications use the policy sharing.cloudflare names; Rhythm changed nothing.");
            if (appCount != users.Count)
                return Failing($"Cloudflare says {appCount} applications use the policy sharing.cloudflare names, but Rhythm found {users.Count}; make a reusable policy used by the share application alone. Rhythm changed nothing.");
            if (users.Any(app => !ShareApp(app)))
                return Failing("The Access policy sharing.cloudflare names is used by an application other than the share address's (another AUD tag or domain); make a reusable policy used by the share application alone. Rhythm changed nothing.");
            var wanted = (emails.Count == 0 ? [Nobody] : emails).Order(StringComparer.Ordinal).ToList();
            var have = (read["include"] as JsonArray ?? []).Select(r => Text(r?["email"]?["email"])).ToList();
            if (have.All(e => e is not null) && have.Select(e => e!.ToLowerInvariant()).Order(StringComparer.Ordinal).SequenceEqual(wanted))
                return state = new("ok", now, null);
            var body = new JsonObject
            {
                ["name"] = Text(read["name"]) ?? "Rhythm share guests",
                ["decision"] = "allow",
                ["include"] = new JsonArray([.. wanted.Select(e => (JsonNode)new JsonObject { ["email"] = new JsonObject { ["email"] = e } })]),
            };
            foreach (var name in Kept) if (read[name] is { } value) body[name] = value.DeepClone();
            if (await Send(HttpMethod.Put, url, token, body, ct) is null)
                return Failing("Cloudflare refused the change to the Access policy; check the key's Access permission.");
            log?.LogInformation("share-allow-list synced: {Count} guest(s)", emails.Count);
            return state = new("ok", now, null);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log?.LogWarning("share-allow-list: the sync failed ({Kind})", e.GetType().Name);
            return Failing(e is Npgsql.NpgsqlException or TimeoutException
                ? "The database is not answering; the engine tries again within ten minutes."
                : e is HttpRequestException or TaskCanceledException
                    ? "Cloudflare could not be reached; the engine tries again within ten minutes."
                    : "Cloudflare answered in a shape Rhythm does not know; Rhythm changed nothing.");
        }
    }

    // Every Access application of the account that uses the policy, page by page: up to total_pages when Cloudflare gives a
    // usable one, else while a page comes back full. Or why the list can't be trusted: a page that can't be read, an entry
    // that is no application or lists no policies (it can't be told apart from one that uses the policy), or more pages
    // than an account of this size has.
    async Task<(List<JsonObject>? Users, string? Problem)> Users(string token, CancellationToken ct)
    {
        const string unread = "Cloudflare did not list the account's Access applications; check the key's Access permission. Rhythm changed nothing.";
        var users = new List<JsonObject>();
        for (var page = 1; page <= MostPages; page++)
        {
            var answer = await SendWhole(HttpMethod.Get, $"{Api}/accounts/{settings.CloudflareAccount}/access/apps?page={page}&per_page={PerPage}", token, ct);
            if (answer?["result"] is not JsonArray apps) return (null, unread);
            foreach (var entry in apps)
            {
                if (entry is not JsonObject app || app["policies"] is not JsonArray policies)
                    return (null, "Cloudflare listed an Access application without its policies, so Rhythm can't tell which use the policy; Rhythm changed nothing.");
                if (policies.Any(p => (p is JsonObject o ? Text(o["id"]) : Text(p)) == settings.CloudflarePolicy)) users.Add(app);
            }
            var pages = answer["result_info"]?["total_pages"] is JsonValue total && total.TryGetValue<int>(out var n) && n >= 1 ? n : (int?)null;
            if (pages is { } last ? page >= last : apps.Count < PerPage) return (users, null);
        }
        return (null, unread);
    }

    // The share application: the AUD tag sharing.audience, and every domain it guards the share address's host.
    bool ShareApp(JsonObject app)
    {
        if (Text(app["aud"]) != settings.Audience) return false;
        var host = new Uri(settings.Address!).Host;
        var domains = new List<string?> { Text(app["domain"]) };
        domains.AddRange((app["self_hosted_domains"] as JsonArray ?? []).Select(Text));
        domains.AddRange((app["destinations"] as JsonArray ?? []).Select(d => Text(d?["uri"])));
        // A domain missing or of another shape counts as another host.
        return domains.All(d => d is not null && HostOf(d) == host);
    }

    // A domain as Access writes one (share.example.invalid, share.example.invalid/path, or with a scheme): its host.
    static string HostOf(string domain)
    {
        var d = domain.Trim();
        var scheme = d.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) d = d[(scheme + 3)..];
        var end = d.IndexOfAny(['/', ':', '?', '#']);
        return (end >= 0 ? d[..end] : d).TrimEnd('.').ToLowerInvariant();
    }

    static string? Text(JsonNode? node) => node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;
    // Whether a field holds anything: null, false, "", [] and {} do not.
    static bool Holds(JsonNode? node) => node switch
    {
        null => false,
        JsonArray a => a.Count > 0,
        JsonObject o => o.Count > 0,
        JsonValue v => v.GetValueKind() switch { JsonValueKind.Null or JsonValueKind.False => false, JsonValueKind.String => v.GetValue<string>().Length > 0, _ => true },
        _ => true,
    };

    // One call to Cloudflare's API: its result object, or null for anything but a successful answer.
    async Task<JsonObject?> Send(HttpMethod method, string url, string token, JsonObject? body, CancellationToken ct) =>
        (await SendWhole(method, url, token, ct, body))?["result"] as JsonObject;

    // One call to Cloudflare's API: the whole answer, or null for anything but a successful one.
    async Task<JsonObject?> SendWhole(HttpMethod method, string url, string token, CancellationToken ct, JsonObject? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            log?.LogWarning("share-allow-list: Cloudflare answered {Status} to {Method}", (int)response.StatusCode, method.Method);
            return null;
        }
        var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct)) as JsonObject;
        return answer?["success"]?.GetValueKind() == JsonValueKind.True ? answer : null;
    }
}
