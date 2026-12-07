using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Relationships;
using Npgsql;
using NpgsqlTypes;

namespace Knowledge;

// A protected charter (migration 132; docs/security.md, A project's charter; docs/dev/grill.md, Who may change a
// charter). A project's charter, the fourth slot of its capsule, changes only on its owner's word. An AI client's change of
// one through a login that is not marked as speaking for its person is stored as a suggestion and changes nothing
// (MemoryStore.Suggest, below, which the update, append and set_capsule tools ask first; any login that reads the charter
// may suggest, migration 133); a person who may change the charter applies the stored words with one tap under Needs you
// or on the charter's page (Charters.Apply), or lets them go. Every change of a charter that does land, a marked login's
// or a person's, is noted, so the owner is told under Needs you and can undo it (Charters.Notices), and the charter's page
// lists its versions, each naming the login, its client label and its channel. The database decides all of it (suggest_charter, the guard on memory_events, apply_charter_suggestion): the
// engine only asks and shows. The standing rules for agents (migration 145), the core capsule's agent-rules slot, are
// suggested and applied the same way: a suggestion names its slot (charter, or agent-rules with no project).

// The suggestion an AI client's change became: its id, the charter or the standing rules (or, for a fill, the memory
// offered for the empty slot) at the revision it read, its slot, and the suggestion it replaced, if one was waiting.
// Project: the charter's project; null for the standing rules.
public sealed record CharterSuggestion(Guid Suggestion, Guid Memory, int Revision, string Subject, string Scope, string Status, string Scopes,
    MemoryProjectRef? Project, string Kind, Guid? Replaced, bool Replayed, string Slot = CapsuleSlots.Charter);

// Thrown by the store in place of the write, so the tool answers with the suggestion (MemoryTools.Run).
public sealed class CharterSuggested(CharterSuggestion suggestion) : Exception("Stored as a suggestion for the charter's owner")
{
    public CharterSuggestion Suggestion { get; } = suggestion;
}

public sealed partial class MemoryStore
{
    // An AI client's change of a project's charter or of the standing rules for agents (op update: the change update_memory
    // takes; append: the text; fill: put the memory into its project's empty charter slot; fill_agent_rules: into the empty
    // agent-rules slot) through a login that is not marked: stored as a suggestion, and CharterSuggested says so. Nothing
    // when the call is not one (another channel, a marked login, a memory in neither slot, words it has already): the
    // ordinary write goes on, and the database's guard still stands behind it.
    internal async Task Suggest(Guid principal, Guid memory, string op, string? change, string? text, int? expected, MemoryCall call, CancellationToken ct)
    {
        if (call.Channel != "mcp") return;
        await using var c = await source.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        string? json;
        await using (var cmd = new NpgsqlCommand(
            "SELECT suggest_charter(@principal,@id,@op,@change::jsonb,@text,@expected,@channel,@client,@key)::text", c, tx))
        {
            cmd.Parameters.Add(new("principal", NpgsqlDbType.Uuid) { Value = principal });
            cmd.Parameters.Add(new("id", NpgsqlDbType.Uuid) { Value = memory });
            cmd.Parameters.Add(new("op", NpgsqlDbType.Text) { Value = op });
            cmd.Parameters.Add(new("change", NpgsqlDbType.Text) { Value = (object?)change ?? DBNull.Value });
            cmd.Parameters.Add(new("text", NpgsqlDbType.Text) { Value = (object?)text ?? DBNull.Value });
            cmd.Parameters.Add(new("expected", NpgsqlDbType.Integer) { Value = (object?)expected ?? DBNull.Value });
            cmd.Parameters.Add(new("channel", NpgsqlDbType.Text) { Value = call.Channel });
            cmd.Parameters.Add(new("client", NpgsqlDbType.Text) { Value = (object?)AdminAudit.Client(call.Client) ?? DBNull.Value });
            cmd.Parameters.Add(new("key", NpgsqlDbType.Text) { Value = (object?)call.Key ?? DBNull.Value });
            try { json = await cmd.ExecuteScalarAsync(ct) as string; }
            catch (PostgresException e) when (e.SqlState == "23505" && e.ConstraintName == "charter_suggestions_waiting")
            { throw new MemoryRefused("conflict", "Another suggestion for this charter arrived at the same moment: read the charter again and retry"); }
            catch (PostgresException e) when (Refusal(e) is { } refused) { throw refused; }
        }
        await tx.CommitAsync(ct);
        if (json is null) return;
        using var doc = JsonDocument.Parse(json);
        var o = doc.RootElement;
        // An earlier call with the same key that was an ordinary write: that write answers it again.
        if (!o.TryGetProperty("suggestion", out var made)) return;
        var p = o.GetProperty("project");
        throw new CharterSuggested(new(made.GetGuid(), o.GetProperty("id").GetGuid(), o.GetProperty("revision").GetInt32(),
            o.GetProperty("subject").GetString()!, o.GetProperty("scope").GetString()!, o.GetProperty("status").GetString()!,
            o.GetProperty("scopes").GetString()!, p.ValueKind == JsonValueKind.Object ? new(p.GetProperty("id").GetGuid(), p.GetProperty("slug").GetString()!) : null,
            o.GetProperty("kind").GetString()!, o.TryGetProperty("replaced", out var r) && r.ValueKind == JsonValueKind.String ? r.GetGuid() : null,
            o.TryGetProperty("replayed", out var again) && again.ValueKind == JsonValueKind.True,
            o.TryGetProperty("slot", out var slot) && slot.ValueKind == JsonValueKind.String ? slot.GetString()! : CapsuleSlots.Charter));
    }
}

// A person's side: the suggestions waiting and the notices not yet seen (Needs you), a project's charter with its versions
// and its waiting suggestion (the charter's page on Projects), and the person's taps: apply, not now, seen, put back. Words
// go to a person only: a reader that is not the app's own login (an AI client reading a feed through Rhythm's tools) gets
// each entry without them, as Agent Team's questions are served.
public sealed class Charters(NpgsqlDataSource source)
{
    public const int MaxSuggestions = 20, MaxNotices = 10, MaxVersions = 12;
    public static readonly TimeSpan NoticeFor = TimeSpan.FromDays(30);

    // Events that change nothing a capsule serves (the guard lets them pass and notes none), left out of a charter's versions.
    const string Quiet = "('flagged','unflagged','flags_cleared','duplicate_flagged','confirmed','contradiction_proposed','contradiction_settled','work_claimed','work_released')";

    public async Task<bool> IsPerson(Guid principal, CancellationToken ct)
    {
        await using var who = source.CreateCommand("SELECT coalesce((SELECT role='app' AND enabled FROM principals WHERE id=@p),false)");
        who.Parameters.AddWithValue("p", principal);
        return await who.ExecuteScalarAsync(ct) is true;
    }

    // Who made a change or a suggestion, as the page names it: the login's name, its role, the person it speaks for, the
    // client label the call gave (the client's own word) and the channel.
    static JsonObject By(NpgsqlDataReader r, int login, int role, int person, int client, int channel) => new()
    {
        ["login"] = r.IsDBNull(login) ? null : r.GetString(login),
        ["role"] = r.IsDBNull(role) ? null : r.GetString(role),
        ["person"] = r.IsDBNull(person) ? null : RhythmConfig.Current.DisplayName(r.GetString(person)),
        ["client"] = r.IsDBNull(client) ? null : r.GetString(client),
        ["channel"] = channel < 0 || r.IsDBNull(channel) ? null : r.GetString(channel),
    };

    // The suggestions waiting on charters this reader reads, newest first, and on the standing rules for agents (slot
    // agent-rules, project null; never when a project is asked for): the project, the charter (or the memory offered for
    // its empty slot), the words before and the words it would leave, who suggested it, whether it can still land as it
    // was read (current: the charter is still at the revision it read), and whether this reader may apply it (mayApply: a
    // person who may change that memory, as apply_charter_suggestion asks through the ordinary writers; with per-person
    // scopes on, of a Family memory a person wrote, its author or a Family admin). Any login that reads the charter may
    // suggest new words for it (migration 133), so not every reader may apply what waits.
    public async Task<JsonArray> Waiting(Guid principal, bool person, CancellationToken ct, Guid? project = null)
    {
        await using var cmd = source.CreateCommand($"""
            SELECT s.id,s.project_id,p.slug,p.name,s.kind,s.memory_id,s.subject_id,s.base_revision,s.before_words,s.words,s.suggested_at,
              a.name,a.role,a.person_id,s.client,
              m.revision=s.base_revision AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id)
                AND (s.kind='words')=(m.capsule IS NOT DISTINCT FROM CASE s.slot WHEN 'charter' THEN 'project' ELSE 'core' END
                  AND m.capsule_slot IS NOT DISTINCT FROM s.slot) AS current,
              @person AND memory_may_change(@p,m.subject_id,m.author_id,scopes_on()) AS may_apply,s.slot
            FROM charter_suggestions s LEFT JOIN memory_projects p ON p.id=s.project_id JOIN memories m ON m.id=s.memory_id
              LEFT JOIN principals a ON a.id=s.principal_id
            WHERE s.state='waiting' AND reads_subject(@p,s.subject_id) AND (@project::uuid IS NULL OR s.project_id=@project)
            ORDER BY s.suggested_at DESC LIMIT {MaxSuggestions}
            """);
        cmd.Parameters.AddWithValue("p", principal);
        cmd.Parameters.AddWithValue("person", person);
        cmd.Parameters.Add(new("project", NpgsqlDbType.Uuid) { Value = (object?)project ?? DBNull.Value });
        var list = new JsonArray();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new JsonObject
            {
                ["id"] = r.GetGuid(0).ToString("D"), ["kind"] = r.GetString(4), ["slot"] = r.GetString(17),
                ["project"] = r.IsDBNull(1) ? null
                    : new JsonObject { ["id"] = r.GetGuid(1).ToString("D"), ["slug"] = r.GetString(2), ["name"] = r.GetString(3) },
                ["memory"] = r.GetGuid(5).ToString("D"), ["graphId"] = MemoryStars.Key(r.GetString(6), r.GetGuid(5)).GraphId,
                ["revision"] = r.GetInt32(7),
                ["before"] = person && !r.IsDBNull(8) ? r.GetString(8) : null, ["words"] = person ? r.GetString(9) : null,
                ["at"] = Instant(r.GetFieldValue<DateTimeOffset>(10)), ["by"] = By(r, 11, 12, 13, 14, -1), ["current"] = r.GetBoolean(15),
                ["mayApply"] = r.GetBoolean(16),
            });
        return list;
    }

    // The changes of charters this reader reads that it has not marked seen, in the last NoticeFor, newest first, leaving
    // out the reader's own and those its person made by hand on the app or at the terminal (they know; a chat's change on a
    // login marked for them is told, since no card came before it): which charter, what changed (the words before and
    // after, to a person), who changed it, and whether Undo still puts back the version before (the change is still the
    // charter's newest).
    public async Task<JsonArray> Notices(Guid principal, bool person, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"""
            SELECT n.id,n.memory_id,n.subject_id,n.project_id,p.slug,p.name,n.revision,n.event,n.channel,n.client,a.name,a.role,a.person_id,n.at,
              n.suggestion IS NOT NULL,m.revision=n.revision AND n.revision>1 AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id),
              CASE WHEN m.revision=n.revision THEN m.content ELSE (SELECT v.content FROM memory_versions v WHERE v.memory_id=m.id AND v.revision=n.revision) END,
              (SELECT v.content FROM memory_versions v WHERE v.memory_id=m.id AND v.revision=n.revision-1)
            FROM charter_notices n JOIN memories m ON m.id=n.memory_id LEFT JOIN memory_projects p ON p.id=n.project_id
              LEFT JOIN principals a ON a.id=n.principal_id
            WHERE reads_subject(@p,n.subject_id) AND n.principal_id IS DISTINCT FROM @p AND n.at>now()-@window
              AND NOT (n.channel IN ('app','cli') AND a.person_id IS NOT NULL AND a.person_id=(SELECT q.person_id FROM principals q WHERE q.id=@p))
              AND NOT EXISTS(SELECT 1 FROM charter_notices_seen x WHERE x.notice=n.id
                AND x.person_id=(SELECT coalesce(q.person_id,'household') FROM principals q WHERE q.id=@p))
            ORDER BY n.id DESC LIMIT {MaxNotices}
            """);
        cmd.Parameters.AddWithValue("p", principal);
        cmd.Parameters.AddWithValue("window", NoticeFor);
        var list = new JsonArray();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new JsonObject
            {
                ["id"] = r.GetInt64(0), ["memory"] = r.GetGuid(1).ToString("D"), ["graphId"] = MemoryStars.Key(r.GetString(2), r.GetGuid(1)).GraphId,
                ["project"] = r.IsDBNull(3) ? null : new JsonObject { ["id"] = r.GetGuid(3).ToString("D"), ["slug"] = r.GetString(4), ["name"] = r.GetString(5) },
                ["revision"] = r.GetInt32(6), ["event"] = r.GetString(7), ["what"] = What(r.GetString(7)),
                ["by"] = By(r, 10, 11, 12, 9, 8), ["at"] = Instant(r.GetFieldValue<DateTimeOffset>(13)), ["applied"] = r.GetBoolean(14),
                ["canUndo"] = r.GetBoolean(15),
                ["after"] = person && !r.IsDBNull(16) ? r.GetString(16) : null, ["before"] = person && !r.IsDBNull(17) ? r.GetString(17) : null,
            });
        return list;
    }

    // A change of a charter in a few words, by its event.
    public static string What(string ev) => ev switch
    {
        "created" or "imported" => "wrote it",
        "updated" or "appended" => "changed its words",
        "reverted" => "put back an earlier version",
        "capsule_changed" => "changed which memory is the charter",
        "status_changed" => "changed whether it is confirmed",
        "validity_changed" => "changed when it is true",
        "superseded" or "replaced" => "replaced it",
        "trashed" or "forget" => "moved it to the trash",
        "restored" => "brought it back",
        "shared" or "unshared" => "moved it to another scope",
        "released" => "let it out of review",
        _ => "changed it",
    };

    // A project's charter for its page (Projects): the memory in its charter slot, its revision and words, its versions
    // (newest first, MaxVersions of them: each its revision, when, what changed, who changed it and, to a person, its
    // words, which Put back restores), and the suggestion waiting for it. Null when the project has none and none waits.
    // A person may put a second memory in the slot (the capsule then leaves both out): the page shows the one changed last
    // and says how many others fill it (others).
    public async Task<JsonObject?> Page(Guid principal, Guid project, bool person, CancellationToken ct)
    {
        // The reader is disposed once, at the end of its block, before anything else is read. Npgsql hands the same reader
        // object to the next command on its pooled connection, so a reader disposed by hand and again later closes whichever
        // command holds that connection then: the projects feed reads beside the board's other feeds at once, and one of
        // them hung.
        (Guid Memory, int Revision, string Subject, string Words, long Others)? slot = null;
        await using (var cmd = source.CreateCommand("""
            SELECT m.id,m.revision,m.subject_id,m.content,count(*) OVER () - 1 FROM memories m
            WHERE m.project_id=@project AND m.capsule='project' AND m.capsule_slot='charter' AND reads_subject(@p,m.subject_id)
              AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id)
            ORDER BY m.updated_at DESC,m.id LIMIT 1
            """))
        {
            cmd.Parameters.AddWithValue("p", principal);
            cmd.Parameters.AddWithValue("project", project);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
                slot = (r.GetGuid(0), r.GetInt32(1), r.GetString(2), r.GetString(3), r.GetInt64(4));
        }
        if (slot is not { } charter)
        {
            var waiting = await Waiting(principal, person, ct, project);
            return waiting.Count == 0 ? null
                : new JsonObject { ["memory"] = null, ["others"] = 0, ["suggestion"] = waiting[0]!.DeepClone(), ["versions"] = new JsonArray() };
        }
        var (memory, revision, subject, words, others) = charter;
        var versions = new JsonArray();
        await using (var cmd = source.CreateCommand($"""
            SELECT DISTINCT ON (e.revision) e.revision,e.event,e.at,e.channel,e.client,a.name,a.role,a.person_id,
              CASE WHEN e.revision=@revision THEN NULL ELSE v.content END,v.content IS NOT NULL OR e.revision=@revision
            FROM memory_events e LEFT JOIN memory_versions v ON v.memory_id=e.memory_id AND v.revision=e.revision
              LEFT JOIN principals a ON a.id=e.principal_id
            WHERE e.memory_id=@m AND e.revision IS NOT NULL AND e.event NOT IN {Quiet}
            ORDER BY e.revision DESC,e.id DESC LIMIT {MaxVersions}
            """))
        {
            cmd.Parameters.AddWithValue("m", memory);
            cmd.Parameters.AddWithValue("revision", revision);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var at = r.GetInt32(0);
                versions.Add(new JsonObject
                {
                    ["revision"] = at, ["current"] = at == revision, ["event"] = r.GetString(1), ["what"] = What(r.GetString(1)),
                    ["at"] = Instant(r.GetFieldValue<DateTimeOffset>(2)), ["by"] = By(r, 5, 6, 7, 4, 3),
                    ["words"] = !person ? null : at == revision ? words : r.IsDBNull(8) ? null : r.GetString(8),
                    ["kept"] = r.GetBoolean(9),
                });
            }
        }
        // The suggestion for this memory first, else the project's newest (a fill, or one for another memory in the slot).
        var waitingNow = await Waiting(principal, person, ct, project);
        var shown = waitingNow.FirstOrDefault(w => (string?)w!["memory"] == memory.ToString("D")) ?? waitingNow.FirstOrDefault();
        return new JsonObject
        {
            ["memory"] = memory.ToString("D"), ["graphId"] = MemoryStars.Key(subject, memory).GraphId, ["revision"] = revision,
            ["words"] = person ? words : null, ["others"] = others, ["versions"] = versions,
            ["suggestion"] = shown?.DeepClone(),
        };
    }

    // Each project's charter on the portfolio (DashboardFeeds.Portfolio): {charter} on each project that has one or a
    // suggestion waiting for one.
    public async Task AddCharters(JsonArray projects, Guid principal, CancellationToken ct)
    {
        var person = await IsPerson(principal, ct);
        foreach (var p in projects.OfType<JsonObject>())
            if (ProjectId(p["id"]) is { } id && await Page(principal, id, person, ct) is { } charter) p["charter"] = charter;
    }

    // A project's id as a feed holds it: a Guid value, or its text.
    static Guid? ProjectId(JsonNode? node) => node is JsonValue v
        ? v.TryGetValue<Guid>(out var id) || v.TryGetValue<string>(out var text) && Guid.TryParse(text, out id) ? id : null
        : null;

    // ---- a person's taps ----

    // Apply a waiting suggestion: its stored words, exactly, while the charter is still at the revision it read (a fill: the
    // memory into the project's empty charter slot). The database refuses an AI client's login, a suggestion already decided
    // and a charter changed since.
    public Task<JsonElement> Apply(Guid principal, Guid suggestion, string channel, string? client, CancellationToken ct) =>
        Call("SELECT apply_charter_suggestion(@p,@s,@channel,@client)::text", principal, suggestion, channel, client, ct);

    public Task<JsonElement> Dismiss(Guid principal, Guid suggestion, string channel, string? client, CancellationToken ct) =>
        Call("SELECT dismiss_charter_suggestion(@p,@s,@channel,@client)::text", principal, suggestion, channel, client, ct);

    async Task<JsonElement> Call(string sql, Guid principal, Guid suggestion, string channel, string? client, CancellationToken ct)
    {
        await using var c = await source.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        string json;
        await using (var cmd = new NpgsqlCommand(sql, c, tx))
        {
            cmd.Parameters.Add(new("p", NpgsqlDbType.Uuid) { Value = principal });
            cmd.Parameters.Add(new("s", NpgsqlDbType.Uuid) { Value = suggestion });
            cmd.Parameters.Add(new("channel", NpgsqlDbType.Text) { Value = channel });
            cmd.Parameters.Add(new("client", NpgsqlDbType.Text) { Value = (object?)AdminAudit.Client(client) ?? DBNull.Value });
            try { json = (string)(await cmd.ExecuteScalarAsync(ct))!; }
            catch (PostgresException e) when (e.SqlState == "P0002") { throw new MemoryRefused("unknown", e.MessageText); }
            catch (PostgresException e) when (MemoryStore.Refusal(e) is { } refused) { throw refused; }
        }
        await tx.CommitAsync(ct);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    // A notice seen: once per person (the household's shared app login counts as the household).
    public async Task<bool> Seen(Guid principal, long notice, string channel, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT see_charter_notice(@p,@n,@channel)");
        cmd.Parameters.AddWithValue("p", principal);
        cmd.Parameters.AddWithValue("n", notice);
        cmd.Parameters.AddWithValue("channel", channel);
        try { return await cmd.ExecuteScalarAsync(ct) is true; }
        catch (PostgresException e) when (e.SqlState == "P0002") { throw new MemoryRefused("unknown", e.MessageText); }
        catch (PostgresException e) when (MemoryStore.Refusal(e) is { } refused) { throw refused; }
    }

    // Undo a notice's change, or put back a version from the charter's page: the memory's own undo, back to `to` (the
    // version before, when null), while the charter is still at the revision the page read.
    public Task<MemoryWrite> PutBack(Guid principal, Guid memory, int? to, int expected, MemoryCall call, CancellationToken ct) =>
        new MemoryStore(source).Undo(principal, memory, to, expected, call, ct);

    // The notice a change of a charter at this revision made, for an Undo pressed on it: its memory and revision, for a
    // reader who reads it.
    public async Task<(Guid Memory, int Revision)?> Notice(Guid principal, long notice, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT memory_id,revision FROM charter_notices WHERE id=@n AND reads_subject(@p,subject_id)");
        cmd.Parameters.AddWithValue("p", principal);
        cmd.Parameters.AddWithValue("n", notice);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? (r.GetGuid(0), r.GetInt32(1)) : null;
    }

    static string Instant(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
}
