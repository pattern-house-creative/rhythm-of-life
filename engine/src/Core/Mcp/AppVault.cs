using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Knowledge.Mcp;

// app_vault (Vault, migration 139; docs/security.md, Locked things): a person's locked things, for their own signed-in
// session alone, listed and taken only while app.viewers is on. Every other login (the shared app token's household
// view, a screen, another person's session reaching for what is not theirs) is refused, 403, or answered as if nothing
// were there. Every key argument arrives wrapped and every item as ciphertext, made by the person's browser or the
// launcher's own copy of the vault code: the engine checks shapes and sizes and decrypts nothing. Answers are {ok: true,
// ...}, or {ok: false, code, reason} for a step a person can act on, the reason fit to show. Its calls are never logged
// beyond the tool's name (RequestLog), and nothing here writes a log line of its own.
public static partial class AppVault
{
    public const string Name = "app_vault";
    // A call carries at most one file's ciphertext: 5 MiB and its header, base64, inside one JSON-RPC request.
    public const int MaxBody = 7 * 1024 * 1024;
    static readonly string[] Ops = ["status", "setup", "passphrase", "list", "get", "lockable", "lock_note", "lock_file", "remove",
        "recover_people", "recover_start", "recover_issue", "recover_take", "recover_finish"];

    public static object Listing => new
    {
        name = Name,
        description = "A person's locked things, for their own signed-in session alone (app.viewers on, memory scopes on). The app's vault code encrypts in the person's browser; this tool takes and gives only ciphertext and wrapped keys, base64. op status: {person, vault (iterations, salt, wrapped, recoveryKey, revision, since, changed) or null, recovery ({id, publicKey}) or null, mayMakeKit, mayRecover, waiting, items}. op setup (iterations, salt, wrapped, check, recoveryKey, recoveryWrapped, publicKey: only for the household's first vault, a Family admin's): the person's vault, once. op passphrase (revision, iterations, salt, wrapped, check): the same key wrapped under a new passphrase. op list: {items: [{id, kind, size, created, updated, locked}]}. op get (id): {item: {..., ciphertext}}. op lockable (ids: 1 to 100 memory ids): {notes: [{id, lockable, reason}]}, whether each could be locked now and why not. op lock_note (id: a Private memory of theirs, expected: its revision, ciphertext) and op lock_file (id: a Private upload of theirs up to 5 MiB, ciphertext): locked in place, the plain copy and what was made from it removed. op remove (id, confirm: the id): taken out of the vault. A Family admin's recovery: op recover_people, op recover_start (person): that vault's key as wrapped to the recovery key, op recover_issue (person, iterations, package, minutes 5-1440): the key wrapped to a one-time code the admin's browser made. The person's side: op recover_take: the package waiting, or null; op recover_finish (iterations, salt, wrapped, check): a new passphrase.",
        inputSchema = new
        {
            type = "object", additionalProperties = false, required = new[] { "op" },
            properties = new
            {
                op = new { type = "string", @enum = Ops },
                id = new { type = "string", format = "uuid" },
                ids = new { type = "array", minItems = 1, maxItems = 100, items = new { type = "string", format = "uuid" } },
                confirm = new { type = "string", maxLength = 36 },
                person = new { type = "string", pattern = "^[a-z][a-z0-9-]{0,31}$" },
                expected = new { type = "integer", minimum = 1 },
                revision = new { type = "integer", minimum = 1 },
                iterations = new { type = "integer", minimum = Vault.MinIterations, maximum = Vault.MaxIterations },
                minutes = new { type = "integer", minimum = 5, maximum = 1440 },
                salt = new { type = "string", contentEncoding = "base64" },
                wrapped = new { type = "string", contentEncoding = "base64" },
                check = new { type = "string", contentEncoding = "base64" },
                recoveryKey = new { type = "string", format = "uuid" },
                recoveryWrapped = new { type = "string", contentEncoding = "base64" },
                package = new { type = "string", contentEncoding = "base64" },
                ciphertext = new { type = "string", contentEncoding = "base64" },
                publicKey = new
                {
                    type = "object", additionalProperties = false, required = new[] { "kty", "crv", "x", "y" },
                    properties = new
                    {
                        kty = new { type = "string", @enum = new[] { "EC" } }, crv = new { type = "string", @enum = new[] { "P-256" } },
                        x = new { type = "string", pattern = "^[A-Za-z0-9_-]{43}$" }, y = new { type = "string", pattern = "^[A-Za-z0-9_-]{43}$" },
                    },
                },
            },
        },
        annotations = new { readOnlyHint = false, destructiveHint = true, openWorldHint = false },
    };

    // Exact byte lengths of each wrapped value (139's formats), and the largest ciphertext.
    static readonly Dictionary<string, int> Sizes = new(StringComparer.Ordinal)
    {
        ["salt"] = 16, ["wrapped"] = 61, ["check"] = 32, ["recoveryWrapped"] = 126, ["package"] = 77,
    };
    static readonly Dictionary<string, string[]> Members = new(StringComparer.Ordinal)
    {
        ["status"] = [], ["list"] = [], ["recover_people"] = [], ["recover_take"] = [],
        ["setup"] = ["iterations", "salt", "wrapped", "check", "recoveryKey", "recoveryWrapped", "publicKey?"],
        ["passphrase"] = ["revision", "iterations", "salt", "wrapped", "check"],
        ["get"] = ["id"], ["lockable"] = ["ids"], ["lock_note"] = ["id", "expected", "ciphertext"], ["lock_file"] = ["id", "ciphertext"],
        ["remove"] = ["id", "confirm"], ["recover_start"] = ["person"],
        ["recover_issue"] = ["person", "iterations", "package", "minutes"],
        ["recover_finish"] = ["iterations", "salt", "wrapped", "check"],
    };

    [GeneratedRegex("^[a-z][a-z0-9-]{0,31}$")] private static partial Regex PersonPattern();

    static byte[]? Base64(JsonElement value, int? exact, int max)
    {
        if (value.ValueKind != JsonValueKind.String) return null;
        var text = value.GetString()!;
        if (text.Length == 0 || text.Length > (max + 2) / 3 * 4) return null;
        var bytes = new byte[text.Length / 4 * 3 + 3];
        if (!Convert.TryFromBase64String(text, bytes, out var written)) return null;
        if (exact is { } n ? written != n : written < 1 || written > max) return null;
        return bytes[..written];
    }

    // Exactly the members each op takes, each of its type and size; anything else is refused before any work.
    public static bool Allowed(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("op", out var op) || op.ValueKind != JsonValueKind.String
            || !Members.TryGetValue(op.GetString()!, out var members)) return false;
        var names = args.EnumerateObject().Select(x => x.Name).ToArray();
        if (names.Length != names.Distinct(StringComparer.Ordinal).Count()) return false;
        var required = members.Where(m => !m.EndsWith('?')).ToArray();
        var optional = members.Where(m => m.EndsWith('?')).Select(m => m[..^1]).ToArray();
        if (!required.All(names.Contains) || !names.All(n => n == "op" || required.Contains(n) || optional.Contains(n))) return false;
        foreach (var property in args.EnumerateObject())
        {
            var v = property.Value;
            var ok = property.Name switch
            {
                "op" => true,
                "id" or "recoveryKey" => v.ValueKind == JsonValueKind.String && Guid.TryParseExact(v.GetString(), "D", out _),
                "ids" => v.ValueKind == JsonValueKind.Array && v.GetArrayLength() is >= 1 and <= 100
                    && v.EnumerateArray().All(x => x.ValueKind == JsonValueKind.String && Guid.TryParseExact(x.GetString(), "D", out _)),
                "confirm" => v.ValueKind == JsonValueKind.String && v.GetString()!.Length is >= 1 and <= 36,
                "person" => v.ValueKind == JsonValueKind.String && PersonPattern().IsMatch(v.GetString()!),
                "expected" or "revision" => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var r) && r >= 1,
                "iterations" => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) && i is >= Vault.MinIterations and <= Vault.MaxIterations,
                "minutes" => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var m) && m is >= 5 and <= 1440,
                "ciphertext" => Base64(v, null, op.GetString() == "lock_note" ? Vault.NoteMax : Vault.FileMax) is not null,
                "publicKey" => v.ValueKind == JsonValueKind.Object && PublicKey(v) is not null,
                _ when Sizes.TryGetValue(property.Name, out var size) => Base64(v, size, size) is not null,
                _ => false,
            };
            if (!ok) return false;
        }
        return true;
    }

    static JsonObject? PublicKey(JsonElement v)
    {
        try { var key = JsonNode.Parse(v.GetRawText())!.AsObject(); Vault.PublicKey(key); return key; }
        catch (Exception e) when (e is VaultRefused or InvalidOperationException or JsonException) { return null; }
    }

    public static async Task<(int, object?)> Call(IServiceProvider services, Guid caller, JsonElement args, CancellationToken ct)
    {
        var db = services.GetRequiredService<Database>();
        var vault = new Vault(db.Source, services.GetService<Archive>());
        string Text(string n) => args.GetProperty(n).GetString()!;
        int Int(string n) => args.GetProperty(n).GetInt32();
        Guid Id(string n) => Guid.ParseExact(Text(n), "D");
        byte[] Bytes(string n) => Base64(args.GetProperty(n), Sizes.TryGetValue(n, out var s) ? s : null,
            Sizes.TryGetValue(n, out var t) ? t : Vault.FileMax)!;
        try
        {
            JsonObject answer;
            switch (args.GetProperty("op").GetString())
            {
                case "status": answer = Object(await vault.Status(caller, ct)); break;
                case "setup":
                    answer = Object(await vault.Setup(caller, Int("iterations"), Bytes("salt"), Bytes("wrapped"), Bytes("check"), Id("recoveryKey"),
                        Bytes("recoveryWrapped"), args.TryGetProperty("publicKey", out var key) ? PublicKey(key) : null, ct));
                    break;
                case "passphrase":
                    answer = Object(await vault.Passphrase(caller, Int("revision"), Int("iterations"), Bytes("salt"), Bytes("wrapped"), Bytes("check"), ct));
                    break;
                case "list": answer = new JsonObject { ["items"] = (await vault.List(caller, ct))?.DeepClone() ?? new JsonArray() }; break;
                case "get":
                    if (await vault.Item(caller, Id("id"), ct) is not { } item)
                        return Refused("unknown", "Nothing of yours is locked with that id.");
                    answer = new JsonObject { ["item"] = item.DeepClone() };
                    break;
                case "lockable":
                    answer = new JsonObject { ["notes"] = (await vault.Lockable(caller,
                        [.. args.GetProperty("ids").EnumerateArray().Select(x => Guid.ParseExact(x.GetString()!, "D"))], ct))?.DeepClone() };
                    break;
                case "lock_note":
                    answer = new JsonObject { ["item"] = (await vault.LockMemory(caller, Id("id"), Int("expected"), Bytes("ciphertext"), ct))?.DeepClone() };
                    await Rebuild(services, ct);
                    break;
                case "lock_file":
                    answer = Object(await vault.LockDocument(caller, Id("id"), Bytes("ciphertext"), ct));
                    await Rebuild(services, ct);
                    break;
                case "remove": answer = Object(await vault.Remove(caller, Id("id"), Text("confirm"), ct)); break;
                case "recover_people": answer = new JsonObject { ["people"] = (await vault.RecoverPeople(caller, ct))?.DeepClone() ?? new JsonArray() }; break;
                case "recover_start": answer = Object(await vault.RecoverStart(caller, Text("person"), ct)); break;
                case "recover_issue":
                    answer = Object(await vault.RecoverIssue(caller, Text("person"), Int("iterations"), Bytes("package"), Int("minutes"), ct));
                    break;
                case "recover_take": answer = new JsonObject { ["recovery"] = (await vault.RecoverTake(caller, ct))?.DeepClone() }; break;
                default:
                    answer = Object(await vault.RecoverFinish(caller, Int("iterations"), Bytes("salt"), Bytes("wrapped"), Bytes("check"), ct));
                    break;
            }
            answer["ok"] = true;
            return (200, JsonRpc.Result(answer, "The vault's answer is in structuredContent."));
        }
        catch (VaultRefused e) { return Refused(e.Code, e.Message); }
    }

    static (int, object?) Refused(string code, string reason) =>
        (200, JsonRpc.Result(new JsonObject { ["ok"] = false, ["code"] = code, ["reason"] = reason }, "The step was refused; reason says why."));

    static JsonObject Object(JsonNode? node) => node?.DeepClone() as JsonObject ?? new JsonObject();

    // What was locked leaves the map at once (its stars are gone and nothing serves them); the next rebuild is asked for
    // too, so the map's own pass agrees soon.
    static async Task Rebuild(IServiceProvider services, CancellationToken ct)
    {
        if (services.GetService<RefreshRequests>() is { } refresh) await refresh.Queue(ct);
    }
}
