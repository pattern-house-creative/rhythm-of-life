using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Knowledge.Mcp;

// app_members (Members; docs/security.md, Signing in): the Members page, listed and taken only while app.viewers is on,
// and answered only to a current Family admin's own session (403 for every other login, the shared app token's household
// view included). Every answer is {ok: true, ...}, or {ok: false, reason} for a rule a person can act on, the reason fit
// to show. A code it makes is in the answer once and kept nowhere but as its SHA-256.
public static partial class AppMembers
{
    public const string Name = "app_members";
    static readonly string[] Ops = ["list", "invite", "code", "screen_code", "sign_out", "end_screen", "revoke_codes", "remove"];

    public static object Listing => new
    {
        name = Name,
        description = "The Members page, for a Family admin's own session alone (app.viewers on). op list: {people: [{id, status, family, sessions: [{name, created, lastUsed}], codes: [expiry]}], screens: [{name, sessions, codes}]}; no record of anyone's. op invite (person, minutes optional): adds a person from people to Family if needed and makes their one-time sign-in code, {code, expires}, shown once. op code (person, minutes optional): a new sign-in code. op screen_code (screen: a name such as kitchen, minutes optional): a code that opens a screen's session, which reads the Household only. op sign_out (session: a session's name, or person: every session and waiting code of theirs). op end_screen (screen): every session and waiting code of that screen. op revoke_codes (person): their waiting codes. op remove (person): ends their sessions and codes and takes them out of Family once memory scopes have been on. Each answers {ok, ...} or {ok: false, reason}.",
        inputSchema = new
        {
            type = "object", additionalProperties = false, required = new[] { "op" },
            properties = new
            {
                op = new { type = "string", @enum = Ops },
                person = new { type = "string", pattern = "^[a-z][a-z0-9-]{0,31}$" },
                screen = new { type = "string", pattern = "^[a-z0-9][a-z0-9-]{0,23}$" },
                session = new { type = "string", minLength = 1, maxLength = 80 },
                minutes = new { type = "integer", minimum = 1, maximum = ViewerSessions.MaxMinutes },
            },
        },
        annotations = new { readOnlyHint = false, destructiveHint = true, openWorldHint = false },
    };

    static bool Person(string? id) => id is { Length: >= 1 and <= 32 } && PersonPattern().IsMatch(id);
    [GeneratedRegex("^[a-z][a-z0-9-]{0,31}$")] private static partial Regex PersonPattern();

    // Exactly the members each op takes, each of its type and range; anything else is refused before any work.
    public static bool Allowed(JsonElement args)
    {
        if (!args.TryGetProperty("op", out var op) || op.ValueKind != JsonValueKind.String || !Ops.Contains(op.GetString())) return false;
        var names = args.EnumerateObject().Select(x => x.Name).ToArray();
        if (names.Length != names.Distinct(StringComparer.Ordinal).Count()) return false;
        string? Text(string n) => args.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        bool Only(params string[] allowed) => names.All(n => n == "op" || allowed.Contains(n));
        bool Minutes() => !args.TryGetProperty("minutes", out var m)
            || m.ValueKind == JsonValueKind.Number && m.TryGetInt32(out var n) && n is >= 1 and <= ViewerSessions.MaxMinutes;
        return op.GetString() switch
        {
            "list" => Only(),
            "invite" or "code" => Only("person", "minutes") && Person(Text("person")) && Minutes(),
            "screen_code" => Only("screen", "minutes") && ViewerSessions.ScreenName(Text("screen")) && Minutes(),
            "sign_out" => names.Length == 2 && (Text("session") is { Length: >= 1 and <= 80 } || Person(Text("person"))),
            "end_screen" => Only("screen") && ViewerSessions.ScreenName(Text("screen")),
            "revoke_codes" or "remove" => Only("person") && Person(Text("person")),
            _ => false,
        };
    }

    public static async Task<(int, object?)> Call(IServiceProvider services, Guid caller, JsonElement args, CancellationToken ct)
    {
        var db = services.GetRequiredService<Database>();
        var members = new Members(db.Source);
        var sessions = services.GetRequiredService<ViewerSessions>();
        var principals = new Principals(db.Source);
        string? Text(string n) => args.TryGetProperty(n, out var v) ? v.GetString() : null;
        var minutes = args.TryGetProperty("minutes", out var m) ? m.GetInt32() : ViewerSessions.DefaultMinutes;
        try
        {
            await members.Check(caller, ct);
            JsonObject answer;
            switch (args.GetProperty("op").GetString())
            {
                case "list": answer = await members.List(caller, sessions, ct); break;
                case "invite": answer = await members.Invite(caller, Text("person")!, minutes, principals, sessions, ct); break;
                case "code":
                {
                    var (code, expires) = await sessions.Invite(Text("person")!, minutes, ct, AdminActor.App(caller));
                    answer = new JsonObject { ["person"] = Text("person"), ["code"] = code, ["expires"] = expires }; break;
                }
                case "screen_code":
                {
                    var (code, expires) = await sessions.InviteScreen(Text("screen")!, minutes, ct, AdminActor.App(caller));
                    answer = new JsonObject { ["screen"] = Text("screen"), ["code"] = code, ["expires"] = expires }; break;
                }
                case "sign_out":
                {
                    var (ended, removed) = await sessions.Revoke(Text("session"), Text("person"), ct, actor: AdminActor.App(caller));
                    answer = new JsonObject { ["sessions"] = ended, ["codes"] = removed }; break;
                }
                case "end_screen":
                {
                    var (ended, removed) = await sessions.Revoke(null, null, ct, Text("screen"), AdminActor.App(caller));
                    answer = new JsonObject { ["sessions"] = ended, ["codes"] = removed }; break;
                }
                case "revoke_codes":
                {
                    await using var c = await db.Source.OpenConnectionAsync(ct);
                    await using var tx = await c.BeginTransactionAsync(ct);
                    await Members.Check(c, tx, caller, ct);
                    int removed;
                    await using (var gone = Database.Command(c, tx, "DELETE FROM viewer_codes WHERE person_id=@p AND used_at IS NULL", ("p", Text("person"))))
                        removed = await gone.ExecuteNonQueryAsync(ct);
                    await tx.CommitAsync(ct);
                    answer = new JsonObject { ["codes"] = removed }; break;
                }
                default: answer = await members.Remove(caller, Text("person")!, principals, sessions, ct); break;
            }
            answer["ok"] = true;
            return (200, JsonRpc.Result(answer, "The Members page's answer is in structuredContent."));
        }
        catch (ArgumentException e)
        {
            return (200, JsonRpc.Result(new JsonObject { ["ok"] = false, ["reason"] = e.Message }, "The step was refused; reason says why."));
        }
    }
}
