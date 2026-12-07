using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using Npgsql;

namespace Knowledge.Mcp;

// The shared AI account (docs/security.md, The shared AI account; docs/dev/family-accounts.md section 4 (a)): a harness
// token made with rhythm token create <name> --shared-account for the one AI account a household's adults share. It holds
// no person. Each call names the adult the AI takes to be typing in the speaker argument every tool takes, which the AI
// fills from the household's speaker cue (a secret word, say), and the engine reads and writes as that adult: their
// Private and the Household, never two adults' Private in one call. A call that names nobody, and every other method
// (tools/list, resources, prompts), acts for the owner. Rhythm cannot tell who is typing, so this is a convenience, not
// protection, which the tool descriptions say plainly.
//
// Once Family has ever been filled (a membership row, or the first start with memory scopes on, Principals.JoinedKey), the
// adults are the current people in Family, admins first and then by when they joined, and the owner is the one current
// Family admin. With none, or more than one (two admins, or the admin suspended), there is no owner: a tools/call that
// names nobody is refused (403, "Name the speaker"), and so is every other method that reads anything; only a handshake,
// ping and tools/list, which read nothing, are served then, as the first adult. Before Family was ever filled (memory
// scopes never on, so nothing is Private), the adults are the current people rhythm.yaml lists, and the owner is the
// first of them. A removed or former member is never an adult, and the listed order never stands in for Family's.
//
// Each adult is served by a login of the token's own (migration 126, principals.delegate_of), made here on first use:
// role harness, bound to that adult, holding no token anyone has, refused at the door (Principals.TokenCurrent), and
// disabled with the token (Principals.Revoke), with the adult's suspension, or by rhythm token revoke --all. The token is what the write limit counts (WriteLimit) and what the log names; each call
// also logs the adult it acted for (RequestLog.ActedFor), never its arguments.
public static class SharedAccount
{
    public const string Speaker = "speaker";
    static readonly object TokenKey = new(), AdultsKey = new();

    public sealed record Adults(IReadOnlyList<string> Ids, string? Owner);

    // What a call may do with no adult named and no owner: the handshake, ping and the tool list, which read nothing.
    static bool ReadsNothing(JsonObject call) => (string?)(call["method"] as JsonValue) is { } method
        && (method is "initialize" or "ping" or "tools/list" || method.StartsWith("notifications/", StringComparison.Ordinal));

    // Whether this request came through a shared-account token's door, and that token.
    public static Guid? Token(HttpContext? context) => context?.Items[TokenKey] as Guid?;
    internal static bool Active(IServiceProvider? services) => Token(services?.GetService<IHttpContextAccessor>()?.HttpContext) is not null;
    static Adults? Known(IServiceProvider? services) => services?.GetService<IHttpContextAccessor>()?.HttpContext?.Items[AdultsKey] as Adults;

    public static async Task Forward(HttpContext context, Caller caller, RequestDelegate next, RequestLog? log)
    {
        // Stateless Streamable HTTP: every call is a POST; a GET or DELETE would have no adult to act for.
        if (!HttpMethods.IsPost(context.Request.Method)) { log?.Refused(405, "method_not_allowed", "harness"); context.Response.StatusCode = 405; return; }
        var source = context.RequestServices.GetRequiredService<Database>().Source;
        await HarnessDoor.Forward(context, next, log, async body =>
        {
            var ct = context.RequestAborted;
            if (Parse(body) is not { } call)
            { await JsonRpc.Refuse(context, 400, null, "invalid_arguments", "The body is not one JSON-RPC request."); return null; }
            if (!Take(call, out var named))
            {
                log?.Refused(400, "speaker_invalid", "harness");
                await JsonRpc.Refuse(context, 400, Id(call), "invalid_arguments", "speaker is the id of one adult of this household, as text."); return null;
            }
            var adults = await Of(source, ct);
            var person = named ?? adults.Owner ?? (ReadsNothing(call) && adults.Ids.Count > 0 ? adults.Ids[0] : null);
            if (person is null && adults.Ids.Count > 0)
            {
                log?.Refused(403, "speaker_needed", "harness");
                await JsonRpc.Refuse(context, 403, Id(call), "forbidden", "Name the speaker: this shared account has no single owner "
                    + $"(one current Family admin), so every call names the adult typing, one of: {string.Join(", ", adults.Ids)}."); return null;
            }
            if (person is null || !adults.Ids.Contains(person))
            {
                log?.Refused(403, "speaker_unknown", "harness");
                await JsonRpc.Refuse(context, 403, Id(call), "forbidden", person is null
                    ? "This household has no current adult for the shared account to act for (people in rhythm.yaml, rhythm family add)."
                    : $"{person} is not a current adult of this household; speaker names one of: {string.Join(", ", adults.Ids)}."); return null;
            }
            if (await Delegate(source, caller, person, ct) is not { } login)
            { await JsonRpc.Refuse(context, 401, Id(call), "unauthorized", "Token missing or unknown."); return null; }
            context.Items[TokenKey] = caller.Id;
            context.Items[AdultsKey] = adults;
            context.Items["principal"] = login;
            log?.ActedFor(caller.Id, login, person, named is not null);
            return JsonSerializer.SerializeToUtf8Bytes(call);
        });
    }

    // One JSON-RPC object, each member named once at the top, in params and in arguments (as the SDK will read it).
    static JsonObject? Parse(byte[] body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (!JsonRpc.Unique(root)) return null;
            if (root.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object
                && (!JsonRpc.Unique(p) || p.TryGetProperty("arguments", out var a) && a.ValueKind == JsonValueKind.Object && !JsonRpc.Unique(a))) return null;
            return JsonNode.Parse(root.GetRawText()) as JsonObject;
        }
        catch (JsonException) { return null; }
    }

    // A tools/call's speaker, taken out of its arguments so the tool sees exactly what it takes; null when it names none
    // (and for every other method). False for a speaker that is not one short id.
    static bool Take(JsonObject call, out string? named)
    {
        named = null;
        if ((string?)(call["method"] as JsonValue) != "tools/call" || call["params"] is not JsonObject p || p["arguments"] is not JsonObject args
            || !args.ContainsKey(Speaker)) return true;
        var value = args[Speaker];
        args.Remove(Speaker);
        if (value is not JsonValue v || !v.TryGetValue<string>(out var text) || text.Length is < 1 or > 32) return false;
        named = text;
        return true;
    }

    static JsonElement? Id(JsonObject call) => JsonSerializer.SerializeToElement(new JsonObject { ["id"] = call["id"]?.DeepClone() });

    // The household's adults, admins first, and the owner (above): Family's current people once Family was ever filled,
    // the one current admin their owner; before that, the current people rhythm.yaml lists, the first their owner.
    public static async Task<Adults> Of(NpgsqlDataSource source, CancellationToken ct)
    {
        var ids = new List<string>();
        var admins = new List<string>();
        var filled = false;
        await using var cmd = source.CreateCommand($"""
            WITH filled AS (SELECT EXISTS(SELECT 1 FROM memberships) OR EXISTS(SELECT 1 FROM install_settings WHERE key='{Principals.JoinedKey}') AS v),
              family AS (SELECT s.id,0::bigint AS listed,(m.role<>'admin')::int AS admin,m.added_at FROM memberships m
                JOIN subjects s ON s.id=m.person_id AND s.kind='person' AND s.status='current' WHERE (SELECT v FROM filled)),
              listed AS (SELECT l.id,l.n AS listed,1 AS admin,NULL::timestamptz AS added_at
                FROM unnest(string_to_array((SELECT value FROM install_settings WHERE key='{Principals.ListedKey}'),',')) WITH ORDINALITY l(id,n)
                JOIN subjects s ON s.id=l.id AND s.kind='person' AND s.status='current' WHERE NOT (SELECT v FROM filled))
            SELECT id,admin=0,(SELECT v FROM filled) FROM (SELECT * FROM family UNION ALL SELECT * FROM listed) a
              ORDER BY admin,added_at NULLS LAST,listed,id
            """);
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct))
            {
                ids.Add(reader.GetString(0));
                if (reader.GetBoolean(1)) admins.Add(reader.GetString(0));
                filled = reader.GetBoolean(2);
            }
        var owner = filled ? admins.Count == 1 ? admins[0] : null : ids.Count > 0 ? ids[0] : null;
        return new(ids, owner);
    }

    // The token's login for `person`, made now if it has none: null once the token is no longer an enabled shared-account
    // token (revoked meanwhile) or the person is no longer current. One maker at a time per token and person, the token's
    // and the person's rows held while it is made, so a revocation or a suspension that starts now disables what this makes.
    static async Task<Guid?> Delegate(NpgsqlDataSource source, Caller token, string person, CancellationToken ct)
    {
        const string Find = "SELECT id FROM principals WHERE delegate_of=@t AND person_id=@p AND enabled";
        await using var c = await source.OpenConnectionAsync(ct);
        await using (var find = Database.Command(c, null, Find, ("t", token.Id), ("p", person)))
            if (await find.ExecuteScalarAsync(ct) is Guid existing) return existing;
        await using var tx = await c.BeginTransactionAsync(ct);
        await AdminAudit.As(c, tx, new AdminActor("mcp", token.Id), ct);
        await using (var gate = Database.Command(c, tx, "SELECT pg_advisory_xact_lock(hashtextextended('shared-account:'||@t||':'||@p,0))", ("t", token.Id.ToString()), ("p", person)))
            await gate.ExecuteNonQueryAsync(ct);
        await using (var held = Database.Command(c, tx, """
            SELECT EXISTS(SELECT 1 FROM principals WHERE id=@t AND enabled AND shared_account FOR SHARE)
              AND EXISTS(SELECT 1 FROM subjects WHERE id=@p AND kind='person' AND status='current' FOR SHARE)
            """, ("t", token.Id), ("p", person)))
            if (await held.ExecuteScalarAsync(ct) is not true) return null;
        await using (var again = Database.Command(c, tx, Find, ("t", token.Id), ("p", person)))
            if (await again.ExecuteScalarAsync(ct) is Guid made) { await tx.CommitAsync(ct); return made; }
        // Named <token>/<person>: a token's own name never has a '/', so it never takes one of these.
        var id = Guid.NewGuid();
        await using (var insert = Database.Command(c, tx, "INSERT INTO principals(id,name,token_hash,role,person_id,delegate_of) VALUES(@id,@n,@h,'harness',@p,@t)",
            ("id", id), ("n", $"{token.Name}/{person}"), ("h", Hashing.Hash(RandomNumberGenerator.GetBytes(32))), ("p", person), ("t", token.Id)))
            await insert.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return id;
    }

    // tools/list through the door: every tool also takes speaker, which names the adults and says what it does.
    public static ListToolsResult Listed(ListToolsResult result, IServiceProvider? services)
    {
        if (!Active(services) || Known(services) is not { Ids.Count: > 0 } adults) return result;
        var description = Describe(adults);
        result.Tools = [.. result.Tools.Select(tool =>
        {
            var copy = JsonSerializer.Deserialize<Tool>(JsonSerializer.SerializeToElement(tool, ModelContextProtocol.McpJsonUtilities.DefaultOptions),
                ModelContextProtocol.McpJsonUtilities.DefaultOptions)!;
            var schema = JsonNode.Parse(tool.InputSchema.GetRawText()) as JsonObject ?? new JsonObject { ["type"] = "object" };
            if (schema["properties"] is not JsonObject properties) schema["properties"] = properties = new JsonObject();
            properties[Speaker] = new JsonObject
            {
                ["type"] = "string", ["enum"] = new JsonArray([.. adults.Ids.Select(id => (JsonNode?)id)]), ["description"] = description,
            };
            copy.InputSchema = JsonSerializer.SerializeToElement(schema);
            return copy;
        })];
        return result;
    }

    static string LeaveOut(Adults adults) => adults.Owner is { } owner
        ? $"leave it out for the owner, {owner}"
        : "name it on every call: this account has no single owner, so a call that names no one is refused";

    static string Describe(Adults adults) =>
        $"The adult typing now, by the household's speaker cue (their secret word, say); {LeaveOut(adults)}. "
        + "Rhythm reads and writes as that adult: their Private things and the Household's. It cannot check who is typing: "
        + "this shared account is a convenience, not protection.";

    // What a client is told when it connects through the door (beside the memory instructions, when there are any).
    public static string? Instructions(IServiceProvider? services) => Active(services) && Known(services) is { Ids.Count: > 0 } adults
        ? "This is a household's shared AI account. Every tool takes speaker: the id of the adult typing now ("
            + string.Join(", ", adults.Ids) + "), by the speaker cue the household uses, such as a secret word; "
            + LeaveOut(adults) + ". Each call reads and writes as that one adult: their Private things and the "
            + "Household's. Rhythm cannot check who is typing, so this is a convenience, not protection."
        : null;
}
