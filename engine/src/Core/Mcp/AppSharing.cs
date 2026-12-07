using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Knowledge.Mcp;

// app_sharing (docs/dev/sharing.md): Share on a dashboard and Settings > Sharing, for the app's logins alone, and only
// while sharing.enabled is on; off, the app role is answered as for a tool it does not have (AppEndpoint). Migration 126's
// share_owner checks the caller again: only the app's household login or a signed-in person's own session within its 30
// days (no screen, AI client, reader, plugin, hook or capture token) lists, makes or changes a share, and each sees and
// manages only the shares of dashboards it reads (share_visible). Every answer is {ok: true, ...}, or {ok: false, reason} for a rule
// a person can act on, the reason fit to show. A change kicks the allow-list sync (ShareAccessSync).
public static class AppSharing
{
    public const string Name = "app_sharing";
    public const int MaxEmails = 20;
    static readonly string[] Formats = ["png", "pdf"];
    static readonly string[] Widths = ["phone", "desktop"];
    static readonly string[] Ops = ["status", "list", "make", "add", "remove", "end", "change_end", "confirm", "keep", "changes", "history", "notes", "snapshot"];

    // Sharing's settings while it is on; null while off (or in a context with none, as some tests build).
    public static SharingSettings? On(IServiceProvider? services) => services?.GetService<SharingSettings>() is { On: true } s ? s : null;

    public static object Listing => new
    {
        name = Name,
        description = "Dashboard sharing, for the app's household login or a signed-in person's own session (never a screen's): each sees the shares of dashboards it reads. op status: {address, days, maxDays, allowList}. op list (dashboard optional): the shares, live and waiting first, then those ended in the last 30 days. op make (dashboard, version: the version the person saw, emails, from, and days or ends): shares exactly that version with those people; every newer version waits for confirm. op add (share, emails), remove (share, person), end (share), change_end (share, days or ends), confirm or keep (share, version: the waiting version), changes (share, version: the version guests read, on): lets the share's guests make that version's declared writes, or stops them, history (share, before and email optional): the share's history, 100 entries a page, newest first; next is the before for the page after (null at the oldest); email: that person's entries alone. notes (since optional): first opens. op snapshot (dashboard, version, format: png or pdf, width: phone or desktop): a still snapshot the person saved in the app, noted in the history of the dashboard's share if it has one now, never the image; answers {ok, recorded}. Each answers {ok, share|shares|history and next|notes|recorded} or {ok: false, reason}.",
        inputSchema = new
        {
            type = "object", additionalProperties = false, required = new[] { "op" },
            properties = new
            {
                op = new { type = "string", @enum = Ops },
                dashboard = new { type = "string", format = "uuid" }, share = new { type = "string", format = "uuid" },
                person = new { type = "string", format = "uuid" },
                emails = new { type = "array", minItems = 1, maxItems = MaxEmails, items = new { type = "string", minLength = 3, maxLength = 254 } },
                from = new { type = "string", minLength = 1, maxLength = 60 },
                days = new { type = "integer", minimum = 1, maximum = 365 },
                ends = new { type = "string", format = "date-time" }, since = new { type = "string", format = "date-time" },
                version = new { type = "integer", minimum = 1, maximum = 10000 },
                format = new { type = "string", @enum = Formats }, width = new { type = "string", @enum = Widths },
                on = new { type = "boolean" },
                before = new { type = "integer", minimum = 1 },
                email = new { type = "string", minLength = 3, maxLength = 254 },
            },
        },
        annotations = new { readOnlyHint = false, destructiveHint = false, openWorldHint = false },
    };

    // Exactly the members each op takes, each of its type and range; anything else is refused before any work.
    public static bool Allowed(JsonElement args)
    {
        if (!args.TryGetProperty("op", out var op) || op.ValueKind != JsonValueKind.String || !Ops.Contains(op.GetString())) return false;
        var names = args.EnumerateObject().Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        if (names.Count != args.EnumerateObject().Count()) return false;
        bool Only(params string[] allowed) => names.All(n => n == "op" || allowed.Contains(n));
        bool Has(params string[] needed) => needed.All(names.Contains);
        var ok = op.GetString() switch
        {
            "status" => Only(),
            "list" => Only("dashboard"),
            "make" => Only("dashboard", "version", "emails", "from", "days", "ends") && Has("dashboard", "version", "emails", "from")
                && names.Contains("days") != names.Contains("ends"),
            "add" => Only("share", "emails") && Has("share", "emails"),
            "remove" => Only("share", "person") && Has("share", "person"),
            "end" => Only("share") && Has("share"),
            "history" => Only("share", "before", "email") && Has("share"),
            "change_end" => Only("share", "days", "ends") && Has("share") && names.Contains("days") != names.Contains("ends"),
            "confirm" or "keep" => Only("share", "version") && Has("share", "version"),
            "changes" => Only("share", "version", "on") && Has("share", "version", "on"),
            "notes" => Only("since"),
            "snapshot" => Only("dashboard", "version", "format", "width") && Has("dashboard", "version", "format", "width"),
            _ => false,
        };
        if (!ok) return false;
        foreach (var x in args.EnumerateObject())
        {
            var v = x.Value;
            var fits = x.Name switch
            {
                "op" => true,
                "dashboard" or "share" or "person" => Uuid(v) is not null,
                "emails" => v.ValueKind == JsonValueKind.Array && v.GetArrayLength() is >= 1 and <= MaxEmails
                    && v.EnumerateArray().All(e => e.ValueKind == JsonValueKind.String && e.GetString()!.Length is >= 3 and <= 254),
                "from" => v.ValueKind == JsonValueKind.String && v.GetString()!.Trim().Length is >= 1 and <= 60 && !v.GetString()!.Any(char.IsControl),
                "days" => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var d) && d is >= 1 and <= 365,
                "version" => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n is >= 1 and <= 10000,
                "ends" or "since" => v.ValueKind == JsonValueKind.String && Instant(v.GetString()) is not null,
                "format" => v.ValueKind == JsonValueKind.String && Formats.Contains(v.GetString()),
                "width" => v.ValueKind == JsonValueKind.String && Widths.Contains(v.GetString()),
                "on" => v.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "before" => v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var b) && b is >= 1 and <= 9_007_199_254_740_991,
                "email" => v.ValueKind == JsonValueKind.String && v.GetString()!.Trim().Length is >= 3 and <= 254 && !v.GetString()!.Any(char.IsControl),
                _ => false,
            };
            if (!fits) return false;
        }
        return true;
    }

    public static async Task<(int, object?)> Call(IServiceProvider services, SharingSettings settings, Guid principal, JsonElement args, CancellationToken ct)
    {
        var store = services.GetRequiredService<ShareStore>();
        var sync = services.GetService<ShareAccessSync>();
        var op = args.GetProperty("op").GetString()!;
        static (int, object?) Answer(JsonObject content, string text) { content["ok"] = true; return (200, JsonRpc.Result(content, text)); }
        JsonObject Shared(JsonObject share) => new() { ["share"] = ShareStore.Linked(share, settings) };
        Guid Id(string name) => Uuid(args.GetProperty(name))!.Value;
        try
        {
            switch (op)
            {
                case "status":
                {
                    var allow = sync?.Current ?? new ShareAccessSync.Status("off", null, null);
                    // The caller must be the app's own login, as for every other op.
                    await store.List(principal, Guid.Empty, ct);
                    return Answer(new JsonObject
                    {
                        ["address"] = settings.Address, ["days"] = settings.Days, ["maxDays"] = settings.MaxDays,
                        ["allowList"] = new JsonObject { ["state"] = allow.State, ["checkedAt"] = allow.CheckedAt?.UtcDateTime.ToString("O", CultureInfo.InvariantCulture), ["reason"] = allow.Reason },
                    }, "Sharing's settings are in structuredContent.");
                }
                case "list":
                {
                    var list = await store.List(principal, args.TryGetProperty("dashboard", out _) ? Id("dashboard") : null, ct);
                    foreach (var share in list.OfType<JsonObject>()) ShareStore.Linked(share, settings);
                    return Answer(new JsonObject { ["shares"] = list }, $"{list.Count} shares; they are in structuredContent.");
                }
                case "history":
                {
                    var page = await store.History(principal, Id("share"), args.TryGetProperty("before", out var before) ? before.GetInt64() : null,
                        args.TryGetProperty("email", out var email) ? email.GetString()!.Trim() : null, ct);
                    return Answer(new JsonObject { ["history"] = page["history"]?.DeepClone() ?? new JsonArray(), ["next"] = page["next"]?.DeepClone() },
                        "The share's history is in structuredContent.");
                }
                case "notes":
                {
                    var notes = await store.Notes(principal, args.TryGetProperty("since", out var since) ? Instant(since.GetString()) : null, ct);
                    return Answer(new JsonObject { ["notes"] = notes }, $"{notes.Count} first opens; they are in structuredContent.");
                }
                case "snapshot":
                {
                    var recorded = await store.Snapshot(principal, Id("dashboard"), args.GetProperty("version").GetInt32(),
                        args.GetProperty("format").GetString()!, args.GetProperty("width").GetString()!, ct);
                    return Answer(new JsonObject { ["recorded"] = recorded },
                        recorded ? "Noted in the share's history." : "The dashboard has no share now; nothing was noted.");
                }
            }
            JsonObject changed = op switch
            {
                "make" => await store.Make(principal, Id("dashboard"), args.GetProperty("version").GetInt32(), Emails(args),
                    args.GetProperty("from").GetString()!.Trim(), Ends(args, settings), ct),
                "add" => await store.Add(principal, Id("share"), Emails(args), ct),
                "remove" => await store.Remove(principal, Id("share"), Id("person"), ct),
                "end" => await store.End(principal, Id("share"), ct),
                "change_end" => await store.ChangeEnd(principal, Id("share"), Ends(args, settings), ct),
                "confirm" => await store.Confirm(principal, Id("share"), args.GetProperty("version").GetInt32(), ct),
                "changes" => await store.Changes(principal, Id("share"), args.GetProperty("version").GetInt32(), args.GetProperty("on").GetBoolean(), ct),
                _ => await store.Keep(principal, Id("share"), args.GetProperty("version").GetInt32(), ct),
            };
            sync?.Kick();
            return Answer(Shared(changed), "The share is in structuredContent.");
        }
        catch (ShareRefused e) { return (200, JsonRpc.Result(new { ok = false, reason = e.Message }, e.Message)); }
        catch (UnauthorizedAccessException) { return (403, null); }
    }

    static IReadOnlyList<string> Emails(JsonElement args) => [.. args.GetProperty("emails").EnumerateArray().Select(e => e.GetString()!)];

    // A share's end: days from now, or the instant given, at most maxDays from now (a picked date's end of day counts as
    // that day); refused in words otherwise.
    static DateTimeOffset Ends(JsonElement args, SharingSettings settings)
    {
        var now = DateTimeOffset.UtcNow;
        if (args.TryGetProperty("days", out var d))
        {
            var days = d.GetInt32();
            if (days > settings.MaxDays) throw new ShareRefused($"A share lasts at most {settings.MaxDays} days on this install.");
            return now.AddDays(days);
        }
        var ends = Instant(args.GetProperty("ends").GetString())!.Value;
        if (ends <= now) throw new ShareRefused("A share ends in the future.");
        if (ends > now.AddDays(settings.MaxDays).AddHours(24)) throw new ShareRefused($"A share lasts at most {settings.MaxDays} days on this install.");
        return ends;
    }

    static Guid? Uuid(JsonElement v) => v.ValueKind == JsonValueKind.String && Guid.TryParseExact(v.GetString(), "D", out var g) && g != Guid.Empty ? g : null;
    static DateTimeOffset? Instant(string? text) => text is { Length: >= 10 and <= 40 }
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at) ? at : null;
}
