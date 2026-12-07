using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Knowledge.Adapters;
using Knowledge.Relationships;
using Npgsql;
using NpgsqlTypes;

namespace Knowledge;

// The sharing section of rhythm.yaml (docs/configuration.md; docs/dev/sharing.md). sharing.enabled is off on every install
// and absent or empty means off: then there is no POST /share route (Engine.ShareRoute), no app_sharing for the app
// (AppEndpoint), no Share item and no allow-list sync, and the other keys are only checked for their shape. On needs the
// share address (what guests open), the Cloudflare Zero Trust team (whose sign-ins the engine accepts) and the Access
// application's AUD tag (the one application they must be made for). days is a new share's default length and maxDays the
// longest any share may run from when its end is set. cloudflare {account, policy} names the reusable Access policy the
// engine keeps matched to the shares' people, with the key in secrets/adapters/sharing_cloudflare_key (ShareAccessSync);
// without both values and the file the sync does nothing.
public sealed partial record SharingSettings(bool On, string? Address, string? Team, string? Audience, int Days, int MaxDays,
    string? CloudflareAccount, string? CloudflarePolicy)
{
    public static readonly SharingSettings Off = new(false, null, null, null, 30, 365, null, null);

    // Where a Cloudflare Access sign-in for this team comes from, and where its keys are published.
    public string? Issuer => Team is null ? null : $"https://{Team}.cloudflareaccess.com";
    public string? Certificates => Issuer is null ? null : $"{Issuer}/cdn-cgi/access/certs";
    // A share's link: the share address and the share's id.
    public string? Link(Guid share) => Address is null ? null : $"{Address}/s/{share:D}";
    // Whether the allow-list sync has its two settings (the key file is checked when it runs).
    public bool SyncNamed => CloudflareAccount is not null && CloudflarePolicy is not null;

    public static SharingSettings From(RhythmConfig config) =>
        Read(config, out var problem) is { } read && problem is null ? read : throw new ConfigException(problem!);

    // What is wrong with the section, in words that name the key; null when it is valid.
    public static string? Refusal(RhythmConfig config)
    {
        Read(config, out var problem);
        return problem;
    }

    static SharingSettings? Read(RhythmConfig config, out string? problem)
    {
        problem = null;
        var s = config.Sharing;
        if (s is null) return Off;
        var on = s.Enabled switch { null or "" or "off" => false, "on" => true, _ => (bool?)null };
        if (on is null) { problem = "sharing.enabled is off or on (docs/configuration.md)"; return null; }
        string? address = null;
        if (s.Address is not null && (address = Origin(s.Address)) is null)
        { problem = "sharing.address is the share address: https and a host name, no path (https://share.example.invalid)"; return null; }
        if (s.Team is not null && !TeamPattern().IsMatch(s.Team))
        { problem = "sharing.team is the Cloudflare Zero Trust team name: lower case letters, digits or '-'"; return null; }
        if (s.Audience is not null && !AudiencePattern().IsMatch(s.Audience))
        { problem = "sharing.audience is the Access application's AUD tag: 64 lower-case hexadecimal characters"; return null; }
        if (s.Days is < 1 or > 365 || s.MaxDays is < 1 or > 365 || s.Days > s.MaxDays)
        { problem = "sharing.days and sharing.maxDays are 1-365 days, and days at most maxDays"; return null; }
        var cloudflare = s.Cloudflare;
        if (cloudflare is not null)
        {
            if (cloudflare.Account is null != (cloudflare.Policy is null))
            { problem = "sharing.cloudflare names both account and policy, or neither"; return null; }
            if (cloudflare.Account is not null && !AccountPattern().IsMatch(cloudflare.Account))
            { problem = "sharing.cloudflare.account is the Cloudflare account id: 32 lower-case hexadecimal characters"; return null; }
            if (cloudflare.Policy is not null && !PolicyPattern().IsMatch(cloudflare.Policy))
            { problem = "sharing.cloudflare.policy is the Access policy's id, a UUID in lower case"; return null; }
        }
        if (on == true && (address is null || s.Team is null || s.Audience is null))
        { problem = "sharing.enabled: on needs sharing.address, sharing.team and sharing.audience (docs/configuration.md, Sharing)"; return null; }
        return new(on.Value, address, s.Team, s.Audience, s.Days, s.MaxDays, cloudflare?.Account, cloudflare?.Policy);
    }

    // https://host[:port], from an address with no user, path, query or fragment; null for anything else.
    internal static string? Origin(string address)
    {
        if (address.Length > 300 || !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length > 0 || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0
            || uri.HostNameType != UriHostNameType.Dns || !address.TrimEnd('/').Equals(uri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
            return null;
        return uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,62}$")] private static partial Regex TeamPattern();
    [GeneratedRegex("^[0-9a-f]{64}$")] private static partial Regex AudiencePattern();
    [GeneratedRegex("^[0-9a-f]{32}$")] private static partial Regex AccountPattern();
    [GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")] private static partial Regex PolicyPattern();
}

// A refusal a person can act on, in the database's own words (a share that has ended, an address that is not one).
public sealed class ShareRefused(string message) : Exception(message);
// A guest's write the engine would not make, in words the guest's page shows; nothing was changed. A guest is told one of a
// few fixed sentences for what an adapter or the database refused (docs/dev/sharing.md, Guest changes), never their own
// words, which can name a file and say how the install is set up.
public sealed class GuestRefused(string message) : Exception(message)
{
    public const string NotAllowed = "That change isn't allowed now, so nothing was written.";
    public const string NotTaken = "That change isn't one this page's write takes, so nothing was written.";
    public const string NotNow = "That change can't be made right now, so nothing was written. Try again later.";
    public const string NotMade = "That change couldn't be made, so nothing was written.";
    public const string Stale = "The file changed after this page read it, so nothing was written. Read the page again, then try once more.";
    public const string Unknown = "It isn't known whether that change reached the file. It's listed for the person who shared this; read the page again before trying again.";
    public const string Unrecorded = "That change reached the file but couldn't be recorded. It's listed for the person who shared this.";
    // What a guest is told for an adapter's refusal.
    public static string For(DashboardWriteRefused e) => e is DashboardWriteUnknown ? Unknown : e.Stale ? Stale : NotMade;
}

// The shares, through migration 122's functions alone: the owner's (the app's own login) and the door's (a share-door
// login). The functions check the caller's role first; the engine's login writes none of the share tables itself.
public sealed class ShareStore(NpgsqlDataSource source)
{
    // A refusal fit to show, from the functions' own words; any other database error goes up as it is.
    static Exception Refusal(PostgresException e) => e.SqlState switch
    {
        "42501" => new UnauthorizedAccessException(e.MessageText),
        "22023" or "P0002" or "55000" or "23505" => new ShareRefused(e.MessageText.EndsWith('.') ? e.MessageText : e.MessageText + "."),
        _ => e,
    };

    async Task<JsonNode?> Call(string sql, CancellationToken ct, params (string Name, NpgsqlDbType Type, object? Value)[] args)
    {
        await using var cmd = source.CreateCommand(sql);
        foreach (var (name, type, value) in args) cmd.Parameters.Add(new(name, type) { Value = value ?? DBNull.Value });
        try { return await cmd.ExecuteScalarAsync(ct) is string text ? JsonNode.Parse(text) : null; }
        catch (PostgresException e) when (Refusal(e) is not PostgresException) { throw Refusal(e); }
    }

    static (string, NpgsqlDbType, object?) Id(string name, Guid? value) => (name, NpgsqlDbType.Uuid, value);

    // A share of exactly `version`, the one the person saw: every newer version waits for their Confirm.
    public async Task<JsonObject> Make(Guid principal, Guid dashboard, int version, IReadOnlyList<string> emails, string from, DateTimeOffset ends,
        CancellationToken ct) =>
        (await Call("SELECT share_make(@p,@d,@v,@e,@f,@t)::text", ct, Id("p", principal), Id("d", dashboard), ("v", NpgsqlDbType.Integer, version),
            ("e", NpgsqlDbType.Array | NpgsqlDbType.Text, emails.ToArray()), ("f", NpgsqlDbType.Text, from), ("t", NpgsqlDbType.TimestampTz, ends.UtcDateTime)))!.AsObject();
    public async Task<JsonObject> Add(Guid principal, Guid share, IReadOnlyList<string> emails, CancellationToken ct) =>
        (await Call("SELECT share_add(@p,@s,@e)::text", ct, Id("p", principal), Id("s", share), ("e", NpgsqlDbType.Array | NpgsqlDbType.Text, emails.ToArray())))!.AsObject();
    public async Task<JsonObject> Remove(Guid principal, Guid share, Guid person, CancellationToken ct) =>
        (await Call("SELECT share_remove(@p,@s,@x)::text", ct, Id("p", principal), Id("s", share), Id("x", person)))!.AsObject();
    public async Task<JsonObject> End(Guid principal, Guid share, CancellationToken ct) =>
        (await Call("SELECT share_end(@p,@s)::text", ct, Id("p", principal), Id("s", share)))!.AsObject();
    public async Task<JsonObject> ChangeEnd(Guid principal, Guid share, DateTimeOffset ends, CancellationToken ct) =>
        (await Call("SELECT share_change_end(@p,@s,@t)::text", ct, Id("p", principal), Id("s", share), ("t", NpgsqlDbType.TimestampTz, ends.UtcDateTime)))!.AsObject();
    public async Task<JsonObject> Confirm(Guid principal, Guid share, int version, CancellationToken ct) =>
        (await Call("SELECT share_confirm(@p,@s,@v)::text", ct, Id("p", principal), Id("s", share), ("v", NpgsqlDbType.Integer, version)))!.AsObject();
    public async Task<JsonObject> Keep(Guid principal, Guid share, int version, CancellationToken ct) =>
        (await Call("SELECT share_keep(@p,@s,@v)::text", ct, Id("p", principal), Id("s", share), ("v", NpgsqlDbType.Integer, version)))!.AsObject();
    public async Task<JsonArray> List(Guid principal, Guid? dashboard, CancellationToken ct) =>
        (await Call("SELECT share_list(@p,@d)::text", ct, Id("p", principal), Id("d", dashboard)))!.AsArray();
    // A share's history a page at a time (migration 125's share_history_page): {history, next}, next the cursor for the
    // page after (null at the oldest); email, that person's entries alone.
    public async Task<JsonObject> History(Guid principal, Guid share, long? before, string? email, CancellationToken ct) =>
        (await Call("SELECT share_history_page(@p,@s,@b,@e)::text", ct, Id("p", principal), Id("s", share), ("b", NpgsqlDbType.Bigint, before),
            ("e", NpgsqlDbType.Text, email)))!.AsObject();
    public async Task<JsonArray> Notes(Guid principal, DateTimeOffset? since, CancellationToken ct) =>
        (await Call("SELECT share_notes(@p,@t)::text", ct, Id("p", principal), ("t", NpgsqlDbType.TimestampTz, since?.UtcDateTime)))!.AsArray();
    // A still snapshot saved in the app (migration 125): noted in the dashboard's share's history when it has one now,
    // never the image. True when it was noted.
    public async Task<bool> Snapshot(Guid principal, Guid dashboard, int version, string format, string width, CancellationToken ct) =>
        (await Call("SELECT share_snapshot(@p,@d,@v,@f,@w)::text", ct, Id("p", principal), Id("d", dashboard), ("v", NpgsqlDbType.Integer, version),
            ("f", NpgsqlDbType.Text, format), ("w", NpgsqlDbType.Text, width)))!["recorded"]!.GetValue<bool>();

    // Guest changes (migration 125): the switch a person sets for a share, for the version guests read (the one they saw).
    public async Task<JsonObject> Changes(Guid principal, Guid share, int version, bool on, CancellationToken ct) =>
        (await Call("SELECT share_changes(@p,@s,@v,@o)::text", ct, Id("p", principal), Id("s", share), ("v", NpgsqlDbType.Integer, version),
            ("o", NpgsqlDbType.Boolean, on)))!.AsObject();

    // The door's reads: this email's live shares, and one share opened for it (null: unknown or not naming it).
    public async Task<JsonArray> DoorList(Guid door, string email, CancellationToken ct) =>
        (await Call("SELECT share_door_list(@p,@e)::text", ct, Id("p", door), ("e", NpgsqlDbType.Text, email)))!.AsArray();
    public async Task<JsonObject?> DoorOpen(Guid door, Guid share, string email, string op, CancellationToken ct) =>
        (await Call("SELECT share_door_open(@p,@s,@e,@o)::text", ct, Id("p", door), Id("s", share), ("e", NpgsqlDbType.Text, email), ("o", NpgsqlDbType.Text, op)))?.AsObject();

    // The door's writes (migration 125; docs/dev/sharing.md, Guest changes). Each answers {state, ...} (null: unknown or not
    // naming the email, as a read). Whether the guest page may offer changes; the check alone; a log write whole; a Sheet
    // or Doc write's start (which checks the share, the person, the switch, the kinds, the declaration and Allow edits
    // again), then its record once Google made it (against the declaration kept at its start), its refusal when Google made
    // nothing, or the note that its outcome is unknown. A refusal a guest can be shown comes back as GuestRefused, in one of
    // its fixed sentences.
    public async Task<bool> DoorChanges(Guid door, Guid share, string email, CancellationToken ct) =>
        (bool?)await Call("SELECT to_jsonb(share_door_changes(@p,@s,@e))::text", ct, Id("p", door), Id("s", share), ("e", NpgsqlDbType.Text, email)) == true;
    public async Task<JsonObject?> DoorWrite(Guid door, Guid share, string email, Guid request, string name, string ask, CancellationToken ct) =>
        (await Write("SELECT share_door_write(@p,@s,@e,@r,@n,@a)::text", ct, Id("p", door), Id("s", share), ("e", NpgsqlDbType.Text, email),
            Id("r", request), ("n", NpgsqlDbType.Text, name), ("a", NpgsqlDbType.Text, ask)))?.AsObject();
    public async Task<JsonObject?> DoorWriteLog(Guid door, Guid share, string email, Guid request, string name, string ask, JsonObject entry,
        string[]? stars, CancellationToken ct) =>
        (await Write("SELECT share_door_write_log(@p,@s,@e,@r,@n,@a,@x::jsonb,@stars)::text", ct, Id("p", door), Id("s", share),
            ("e", NpgsqlDbType.Text, email), Id("r", request), ("n", NpgsqlDbType.Text, name), ("a", NpgsqlDbType.Text, ask),
            ("x", NpgsqlDbType.Text, entry.ToJsonString()), Stars(stars)))?.AsObject();
    public async Task<JsonObject?> DoorWriteStart(Guid door, Guid share, string email, Guid request, string name, string ask, string[]? stars,
        CancellationToken ct) =>
        (await Write("SELECT share_door_write_start(@p,@s,@e,@r,@n,@a,@stars)::text", ct, Id("p", door), Id("s", share),
            ("e", NpgsqlDbType.Text, email), Id("r", request), ("n", NpgsqlDbType.Text, name), ("a", NpgsqlDbType.Text, ask), Stars(stars)))?.AsObject();
    public async Task<JsonObject> DoorWriteRecord(Guid door, Guid share, string email, Guid request, WriteOutcome outcome, CancellationToken ct) =>
        (await Write("SELECT share_door_write_record(@p,@s,@e,@r,@t::jsonb,@summary,@b::jsonb,@x::jsonb)::text", ct, Id("p", door),
            Id("s", share), ("e", NpgsqlDbType.Text, email), Id("r", request), ("t", NpgsqlDbType.Text, outcome.Target.ToJsonString()),
            ("summary", NpgsqlDbType.Text, DashboardStore.Shortened(outcome.Summary)), ("b", NpgsqlDbType.Text, outcome.Before?.ToJsonString() ?? "null"),
            ("x", NpgsqlDbType.Text, outcome.After.ToJsonString())))!.AsObject();
    public async Task<JsonObject> DoorWriteFailed(Guid door, Guid share, string email, Guid request, string reason, CancellationToken ct) =>
        (await Write("SELECT share_door_write_failed(@p,@s,@e,@r,@why)::text", ct, Id("p", door), Id("s", share), ("e", NpgsqlDbType.Text, email),
            Id("r", request), ("why", NpgsqlDbType.Text, reason)))!.AsObject();
    public async Task<JsonObject> DoorWriteUnknown(Guid door, Guid share, string email, Guid request, CancellationToken ct) =>
        (await Write("SELECT share_door_write_unknown(@p,@s,@e,@r)::text", ct, Id("p", door), Id("s", share), ("e", NpgsqlDbType.Text, email),
            Id("r", request)))!.AsObject();

    static (string, NpgsqlDbType, object?) Stars(string[]? stars) => ("stars", NpgsqlDbType.Array | NpgsqlDbType.Text, stars);

    // A guest's write: a refusal of the write itself (the declaration, Allow edits, the log's rules, the scope) is one the
    // page shows, in GuestRefused's fixed sentences: not allowed now, not a change the write takes, or not now. The share
    // door's own role check is never one: it goes up as forbidden.
    async Task<JsonNode?> Write(string sql, CancellationToken ct, params (string Name, NpgsqlDbType Type, object? Value)[] args)
    {
        await using var cmd = source.CreateCommand(sql);
        foreach (var (name, type, value) in args) cmd.Parameters.Add(new(name, type) { Value = value ?? DBNull.Value });
        try { return await cmd.ExecuteScalarAsync(ct) is string text ? JsonNode.Parse(text) : null; }
        catch (PostgresException e) when (e.SqlState == "42501" && e.MessageText.StartsWith("Writing to shares", StringComparison.Ordinal)
            || e.SqlState == "42501" && e.MessageText.StartsWith("Reading shares", StringComparison.Ordinal))
        { throw new UnauthorizedAccessException(e.MessageText); }
        catch (PostgresException e) when (e.SqlState is "42501" or "P0002" or "55000" or "22023" or "22P02" or "22P05" or "22007" or "22008"
            or "22001" or "23502" or "23514")
        { throw new GuestRefused(e.SqlState switch { "42501" => GuestRefused.NotAllowed, "P0002" or "55000" => GuestRefused.NotNow, _ => GuestRefused.NotTaken }); }
    }

    // Every email a live share names now (the allow-list sync's).
    public async Task<IReadOnlyList<string>> GuestEmails(CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT share_guest_emails()");
        return await cmd.ExecuteScalarAsync(ct) is string[] emails ? emails : [];
    }

    // Whether the dashboard has a share that is not ended (its guests then read the approved version alone).
    public async Task<bool> Shared(Guid dashboard, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT EXISTS(SELECT 1 FROM dashboard_shares s WHERE s.dashboard_id=@d AND NOT share_ended(s))");
        cmd.Parameters.AddWithValue("d", dashboard);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    // A share as the app shows it, with its link.
    public static JsonObject Linked(JsonObject share, SharingSettings settings)
    {
        if (share["id"]?.GetValue<string>() is { } id && Guid.TryParse(id, out var g)) share["link"] = settings.Link(g);
        return share;
    }
}

// What a guest is sent of a dashboard's feeds: the same payloads the app reads, without what is never served to a guest.
// Every string that is a web address (http or https, from its first character, case aside) is taken out wherever it is, as
// a member's value or an array's item, at any depth; and so is a string under a member that names one (link, url, href,
// sourceUrl, source_url, deepLink). A T3 session's or a thread's link, a document's source or a calendar's address never
// reaches the page, which then has no address to name. An address inside prose (a sentence that mentions one) stays: it is
// text the page shows, not a link the app opens.
public static class GuestFeeds
{
    static readonly HashSet<string> Addresses = new(StringComparer.Ordinal) { "link", "url", "href", "sourceUrl", "source_url", "deepLink" };

    public static JsonObject Strip(JsonObject read)
    {
        Walk(read);
        return read;
    }

    // A string that is itself a web address: http:// or https:// at its start, once leading white space is put aside.
    public static bool IsAddress(string text)
    {
        var t = text.AsSpan().TrimStart();
        return t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    }

    static bool Text(JsonNode? node, out string text)
    {
        text = "";
        if (node is not JsonValue v || v.GetValueKind() != JsonValueKind.String) return false;
        text = v.GetValue<string>();
        return true;
    }

    static void Walk(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var name in o.Where(p => Text(p.Value, out var text) && (Addresses.Contains(p.Key) || IsAddress(text))).Select(p => p.Key).ToList())
                    o.Remove(name);
                foreach (var (_, child) in o) Walk(child);
                break;
            case JsonArray a:
                for (var i = a.Count - 1; i >= 0; i--)
                    if (Text(a[i], out var text) && IsAddress(text)) a.RemoveAt(i);
                foreach (var child in a) Walk(child);
                break;
        }
    }
}
