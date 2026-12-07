using System.Text.Json.Nodes;
using Npgsql;

namespace Knowledge;

// The Members page (docs/dev/family-accounts.md section 4 (e); docs/security.md, Signing in): the household admin's own
// session invites and removes members, makes and revokes sign-in codes and screen codes, and lists each member's sessions
// with Sign out. Only a current Family admin's own session, a person's within its 30 days, opens it: the shared app
// token's household view, a screen, another member's session, an AI client and every other login are refused (403), and
// every step checks that again in its own transaction. It shows people, their Family role, their sessions and waiting
// codes, never a record: nothing anyone keeps Private, nor anything of Family's. The host commands (rhythm family,
// rhythm viewer) stay; each step here is recorded in the admin audit as the admin's own login (AdminActor.App).
public sealed class Members(NpgsqlDataSource source)
{
    // Whether `login` is a current Family admin's own session: an enabled app login bound to a current person who is an
    // admin, within its 30 days, never a screen's. Refused (UnauthorizedAccessException, a 403) otherwise.
    public static async Task Check(NpgsqlConnection c, NpgsqlTransaction? tx, Guid login, CancellationToken ct)
    {
        await using var cmd = Database.Command(c, tx, $"""
            SELECT EXISTS(SELECT 1 FROM principals p JOIN subjects s ON s.id=p.person_id AND s.kind='person' AND s.status='current'
              JOIN memberships m ON m.person_id=p.person_id AND m.role='admin'
              WHERE p.id=@l AND p.enabled AND p.role='app' AND NOT p.screen AND {ViewerSessions.Current})
            """, ("l", login));
        if (await cmd.ExecuteScalarAsync(ct) is not true)
            throw new UnauthorizedAccessException("The Members page opens only for a Family admin's own session");
    }

    public async Task Check(Guid login, CancellationToken ct)
    {
        await using var c = await source.OpenConnectionAsync(ct);
        await Check(c, null, login, ct);
    }

    // Everyone the install knows, with their status and Family role, their open sessions (name, when made and last used)
    // and when their waiting codes end; then the screens' open sessions and waiting screen codes. Sessions past their 30
    // days are not listed (ViewerSessions.List disables them first).
    public async Task<JsonObject> List(Guid caller, ViewerSessions sessions, CancellationToken ct)
    {
        await Check(caller, ct);
        var (open, _) = await sessions.List(ct);
        var people = new JsonArray();
        await using var c = await source.OpenConnectionAsync(ct);
        var codes = new List<(string? Person, string? Screen, DateTimeOffset Expires)>();
        await using (var cmd = Database.Command(c, null, """
            SELECT person_id,screen_name,expires_at FROM viewer_codes WHERE used_at IS NULL AND expires_at>now() ORDER BY expires_at
            """))
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct))
                codes.Add((reader.IsDBNull(0) ? null : reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2)));
        await using (var cmd = Database.Command(c, null, """
            SELECT s.id,s.status,m.role FROM subjects s LEFT JOIN memberships m ON m.person_id=s.id WHERE s.kind='person' ORDER BY s.id
            """))
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct))
            {
                var id = reader.GetString(0);
                people.Add(new JsonObject
                {
                    ["id"] = id, ["status"] = reader.GetString(1), ["family"] = reader.IsDBNull(2) ? null : reader.GetString(2),
                    ["sessions"] = Sessions(open.Where(s => s.PersonStatus != "screen" && s.Person == id)),
                    ["codes"] = new JsonArray([.. codes.Where(x => x.Person == id).Select(x => (JsonNode?)JsonValue.Create(x.Expires))]),
                });
            }
        var screens = new JsonArray();
        foreach (var name in open.Where(s => s.PersonStatus == "screen").Select(s => s.Person)
                     .Concat(codes.Where(x => x.Screen is not null).Select(x => x.Screen!)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            screens.Add(new JsonObject
            {
                ["name"] = name,
                ["sessions"] = Sessions(open.Where(s => s.PersonStatus == "screen" && s.Person == name)),
                ["codes"] = new JsonArray([.. codes.Where(x => x.Screen == name).Select(x => (JsonNode?)JsonValue.Create(x.Expires))]),
            });
        return new JsonObject { ["people"] = people, ["screens"] = screens };
    }

    static JsonArray Sessions(IEnumerable<ViewerSessions.Session> sessions) => new([.. sessions.Select(s => (JsonNode?)new JsonObject
    {
        ["name"] = s.Name, ["created"] = s.Created, ["lastUsed"] = s.LastUsed is { } at ? JsonValue.Create(at) : null,
    })]);

    // A member invited: they join Family if they are not in it (as rhythm family add does), and a one-time code is made
    // for them, shown once. Only a person the install knows from people in rhythm.yaml (the operator lists them there),
    // and only a current one: a suspended person is refused before they join, so a refused invite changes nothing.
    public async Task<JsonObject> Invite(Guid caller, string person, int minutes, Principals principals, ViewerSessions sessions, CancellationToken ct)
    {
        if (minutes is < 1 or > ViewerSessions.MaxMinutes) throw new ArgumentException($"minutes is 1-{ViewerSessions.MaxMinutes}");
        var (added, _) = await principals.Join(person, ct, AdminActor.App(caller), current: true);
        var (code, expires) = await sessions.Invite(person, minutes, ct, AdminActor.App(caller));
        return new JsonObject { ["person"] = person, ["joined"] = added, ["code"] = code, ["expires"] = expires };
    }

    // A member removed: their sessions end and their unused codes go at once; they leave Family (an admin role with it)
    // when that stands: with memory scopes on, or once the switch's first start has been (as rhythm family remove).
    // Otherwise they stay in Family, which the answer says (left false). An admin can't remove themselves.
    public async Task<JsonObject> Remove(Guid caller, string person, Principals principals, ViewerSessions sessions, CancellationToken ct)
    {
        await using (var c = await source.OpenConnectionAsync(ct))
        await using (var self = Database.Command(c, null, "SELECT person_id FROM principals WHERE id=@c", ("c", caller)))
            if (await self.ExecuteScalarAsync(ct) as string == person) throw new ArgumentException("You can't remove yourself: another admin, or the operator on the host, can");
        var off = await principals.Mode(ct) == "off";
        if (off && !await principals.Joined(ct))
        {
            var (ended, removed) = await sessions.Revoke(null, person, ct, actor: AdminActor.App(caller));
            return new JsonObject { ["person"] = person, ["left"] = false, ["sessions"] = ended, ["codes"] = removed };
        }
        var (role, _) = await principals.Leave(person, ct, AdminActor.App(caller));
        return new JsonObject { ["person"] = person, ["left"] = role is not null };
    }
}
