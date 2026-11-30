using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Adapters;

namespace Knowledge.Connectors;

// app_connectors: Settings → Connections (docs/dev/connectors.md). The connector host's own app tool, listed
// only while the host is on. With no op (or op list), every connector and live connection the caller reads, with health
// and data age apart (ConnectorStatus). The other ops change one connection of an installed provider: connect (checks a
// key and binds the connection to the account it opens, paused until turned on), check, mode (paused, observe or
// operate), rename, rotate (a new key for the same account) and disconnect. A connection rhythm.yaml manages is shown
// and checked, never changed here. A key goes in and never comes back out.
//
// A T3 environment (docs/dev/agent-sessions.md) connects with T3's own sign-in instead of a key: signin (connector t3,
// label, subject, address, and back, the app's own address, when T3 may send the browser back to it) answers T3's
// approval page; finish (signIn, returned: the address T3 sent the browser to) binds the environment; reauth
// (connection, back) signs in again for the same environment; projects (connection) lists its
// T3 projects live with their mappings; map (connection, project, collection, empty to remove) maps one to a collection.
public static class AppConnectors
{
    public const string Name = "app_connectors";
    static readonly string[] Ops = ["list", "connect", "check", "mode", "rename", "rotate", "disconnect", "signin", "reauth", "finish", "projects", "map"];

    public static AppTool Tool(ConnectorHost host) => new(Name,
        "Settings → Connections lists each connector this install knows (installed providers with their version and "
        + "protocol, built-in account adapters and ingest plugins, configured or not) and each live connection the caller reads, "
        + "with its health (state, reason, when checked) apart from its data's age (when last synced, how many records, the "
        + "newest reading) and its recent actions' outcomes. op connect (connector, label, subject, credential) checks a key with "
        + "an installed provider and makes a connection bound to the account it opens, paused until turned on; check (connection) "
        + "checks one now; mode (connection, mode: paused, observe or operate); rename (connection, label); rotate (connection, "
        + "credential) takes a new key that opens the same account; disconnect (connection) stops it and forgets its key. A "
        + "connection rhythm.yaml manages is never changed here. A T3 environment signs in instead: signin (connector t3, label, subject, "
        + "address, and optional back: the app's own address, https or http on this computer, for T3 to send the browser back to) answers "
        + "{ok, signIn: {id, url, expiresAt, redirect}}, the approval page to open and where T3 then sends the browser; finish (signIn, "
        + "returned: the address T3 sent the browser to) binds the environment, paused; reauth (connection, optional back) signs in again; "
        + "projects (connection) lists its T3 projects and "
        + "their collections; map (connection, project, collection, empty to remove). Answers {ok, connection} or {ok: false, reason}; a key "
        + "or token is never returned.",
        new
        {
            type = "object", additionalProperties = false,
            properties = new
            {
                op = new { type = "string", @enum = Ops },
                connector = new { type = "string", pattern = "^[a-z][a-z0-9-]{1,30}$" },
                connection = new { type = "string", format = "uuid" },
                label = new { type = "string", minLength = 1, maxLength = 60 },
                subject = new { type = "string", minLength = 1, maxLength = 32 },
                credential = new { type = "string", minLength = 1, maxLength = ConnectorCredentials.MaxLength },
                mode = new { type = "string", @enum = new[] { Connection.Paused, Connection.Observe, Connection.Operate } },
                address = new { type = "string", minLength = 1, maxLength = 500 },
                back = new { type = "string", minLength = 1, maxLength = 300 },
                signIn = new { type = "string", format = "uuid" },
                returned = new { type = "string", minLength = 1, maxLength = 4000 },
                project = new { type = "string", minLength = 1, maxLength = 200 },
                collection = new { type = "string", maxLength = 80 },
            },
        },
        ReadOnly: false, Allowed, (principal, args, ct) => Call(host, principal, args, ct),
        "Connectors and connections are in structuredContent.");

    // Exactly the members each op takes.
    public static bool Allowed(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object) return false;
        var names = args.EnumerateObject().Select(p => p.Name).ToArray();
        if (names.Distinct().Count() != names.Length) return false;
        var op = args.TryGetProperty("op", out var o) ? o.ValueKind == JsonValueKind.String ? o.GetString() : null : "list";
        string[]? members = op switch
        {
            "list" => ["op"],
            "connect" => ["op", "connector", "label", "subject", "credential"],
            "check" or "disconnect" => ["op", "connection"],
            "mode" => ["op", "connection", "mode"],
            "rename" => ["op", "connection", "label"],
            "rotate" => ["op", "connection", "credential"],
            "signin" => ["op", "connector", "label", "subject", "address"],
            "reauth" or "projects" => ["op", "connection"],
            "finish" => ["op", "signIn", "returned"],
            "map" => ["op", "connection", "project", "collection"],
            _ => null,
        };
        // The app's own address, which signin and reauth may also take.
        string[] optional = op is "signin" or "reauth" ? ["back"] : [];
        if (members is null || names.Any(n => !members.Contains(n) && !optional.Contains(n))) return false;
        if (op != "list" && members.Concat(optional.Where(names.Contains))
            .Any(m => !args.TryGetProperty(m, out var v) || v.ValueKind != JsonValueKind.String)) return false;
        if (op == "signin" && args.GetProperty("connector").GetString() != T3Runtime.Connector) return false;
        bool Text(string name, int max) => !args.TryGetProperty(name, out var v) || v.GetString()!.Length is > 0 && v.GetString()!.Length <= max;
        return (!args.TryGetProperty("connection", out var c) || Guid.TryParseExact(c.GetString(), "D", out _))
            && (!args.TryGetProperty("connector", out var k) || ConnectorProtocol.Id().IsMatch(k.GetString()!))
            && (!args.TryGetProperty("mode", out var m) || m.GetString() is Connection.Paused or Connection.Observe or Connection.Operate)
            && (!args.TryGetProperty("signIn", out var si) || Guid.TryParseExact(si.GetString(), "D", out _))
            && Text("label", 60) && Text("subject", 32) && Text("credential", ConnectorCredentials.MaxLength)
            && Text("address", 500) && Text("back", 300) && Text("returned", 4000) && Text("project", 200)
            && (!args.TryGetProperty("collection", out var col) || col.GetString()!.Length <= 80);
    }

    public static async Task<JsonObject> Call(ConnectorHost host, Guid principal, JsonElement args, CancellationToken ct)
    {
        var source = host.Store.Source;
        var readable = await ConnectorStatus.Readable(source, principal, ct);
        var op = args.TryGetProperty("op", out var o) ? o.GetString()! : "list";
        if (op == "list") return await ConnectorStatus.Overview(source, host.Config, readable, ct);
        string Arg(string name) => args.GetProperty(name).GetString()!;
        string? Maybe(string name) => args.TryGetProperty(name, out var v) ? v.GetString() : null;
        try
        {
            Connection changed;
            var runtime = host.Runtime;
            if (op == "signin")
            {
                var subject = Arg("subject");
                if (readable is not null && !readable.Contains(subject) || !host.Config.IsSubject(subject))
                    throw new ConnectorRefused("Whose it is must be someone this login reads.");
                var (id, url, expires, redirect) = await runtime.StartSignIn(Arg("address"), subject, Arg("label"), null, Maybe("back"), ct);
                return SignIn(op, id, url, expires, redirect);
            }
            if (op == "finish")
            {
                var signIn = Guid.Parse(Arg("signIn"));
                if (runtime.Pending(signIn) is { } pending && readable is not null && !readable.Contains(pending.Subject))
                    throw new ConnectorRefused("No such sign-in.");
                changed = await runtime.FinishSignIn(signIn, Arg("returned"), principal, ct);
                return await Shown(host, readable, op, changed, ct);
            }
            if (op == "connect")
            {
                var subject = Arg("subject");
                if (readable is not null && !readable.Contains(subject)) throw new ConnectorRefused("Whose it is must be someone this login reads.");
                changed = await host.Connect(Arg("connector"), subject, Arg("label"), Arg("credential"), principal, ct);
            }
            else
            {
                var id = Guid.Parse(Arg("connection"));
                var connection = await host.Store.Connection(id, ct);
                if (connection is null || !connection.Live || readable is not null && !readable.Contains(connection.Subject))
                    throw new ConnectorRefused("No such connection.");
                if (op == "reauth")
                {
                    var (signIn, url, expires, redirect) = await runtime.Reauthorize(id, Maybe("back"), ct);
                    return SignIn(op, signIn, url, expires, redirect);
                }
                if (op == "projects")
                    return new JsonObject { ["ok"] = true, ["op"] = op, ["projects"] = await runtime.Projects(id, ct) };
                if (op == "map")
                {
                    var collections = (await new MemoryStore(source).Projects(principal, new(), ct)).Select(p => p.Slug).ToHashSet(StringComparer.Ordinal);
                    var collection = Arg("collection").Trim();
                    changed = await runtime.Map(id, Arg("project"), collection.Length == 0 ? null : collection, collections, principal, ct);
                    return await Shown(host, readable, op, changed, ct);
                }
                changed = op switch
                {
                    "check" => await host.Check(id, principal, ct),
                    "mode" => await host.SetMode(id, Arg("mode"), principal, ct),
                    "rename" => await host.Rename(id, Arg("label"), principal, ct),
                    "rotate" => await host.Rotate(id, Arg("credential"), principal, ct),
                    _ => await host.Disconnect(id, principal, ct),
                };
            }
            return await Shown(host, readable, op, changed, ct);
        }
        catch (ConnectorRefused e) { return new JsonObject { ["ok"] = false, ["op"] = op, ["reason"] = e.Message }; }
    }

    static async Task<JsonObject> Shown(ConnectorHost host, IReadOnlySet<string>? readable, string op, Connection changed, CancellationToken ct)
    {
        var overview = await ConnectorStatus.Overview(host.Store.Source, host.Config, readable, ct);
        var shown = overview["connections"]!.AsArray().FirstOrDefault(c => c?["id"]?.GetValue<string>() == changed.Id.ToString("D"));
        return new JsonObject
        {
            ["ok"] = true, ["op"] = op, ["connection"] = shown?.DeepClone(),
            ["disconnected"] = changed.Live ? null : true,
        };
    }

    // T3's approval page for a sign-in begun now, how long it can be finished, and where T3 then sends the browser: the
    // app's own address, or the loopback address the person pastes back.
    static JsonObject SignIn(string op, Guid id, string url, DateTimeOffset expires, string redirect) => new()
    {
        ["ok"] = true, ["op"] = op,
        ["signIn"] = new JsonObject { ["id"] = id.ToString("D"), ["url"] = url, ["expiresAt"] = T3Runtime.Instant(expires), ["redirect"] = redirect },
    };
}
