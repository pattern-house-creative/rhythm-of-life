using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Relationships;
using Npgsql;

namespace Knowledge.Connectors;

// A ticket's own view in the app's Memories (docs/dev/agent-team.md, A ticket in Memories): the Projects card's controls
// on one ticket, offered and refused where the card offers and refuses them, in the same words, through the same writes.
// Controls reads for one ticket exactly what the projects feed gives its card (work.status, work.close, work.note,
// work.grill, and the feed's grill: whether Grill is set up on the install), from the same functions (Statuses, Closing,
// Noting, Grilling, GrillSetUp). Memories also opens a ticket no feed lists (held for review, marked wrong or ended), which
// every write refuses: there each control is refused in the status menu's words, and forget says whether the plain forget
// is its way to the trash (nothing left to end). FromMemories takes the card's own change for status (with delete for the
// trash), close, note and grill and sends it through the card's write itself (Status, Close, Note, Grill), so the database
// decides as it does for the card (migrations 111 to 115): only the app's login, at the revision the view read. Status,
// Close and Note touch only the database, so a team without agent sessions (DatabaseOnly) offers them too; Grill needs T3.
// A grill from Memories has no page behind it: its launch is recorded with no dashboard and the write name MemoriesWrite,
// which keeps it a person's launch (one Rhythm sends itself through LaunchFor names no write). Good to go stays on the
// Projects board.
public sealed partial class AgentTeam
{
    // The write name a person's grill from Memories is recorded under (agent_actions.write_name), as a page's is under its
    // declared write's name.
    public const string MemoriesWrite = "memories";
    public static readonly string[] MemoriesVerbs = ["status", "close", "note", "grill"];
    // What a write answers for a ticket it can't see (Status, Close, Note and Grill read it through Visible).
    const string NotHere = "That work item isn't here.";

    // A team for an install without agent sessions (the connector host off): the ticket writes that touch only the database
    // (status, delete, close, note), which never use the T3 runtime. Grill is refused, and Controls reads no grill.
    public static AgentTeam DatabaseOnly(NpgsqlDataSource source) => new(source, null!);
    bool HasSessions => runtime is not null;

    // What the projects feed's card carries for this ticket, read now for this reader: {id, revision, state, status, close,
    // note, grill, grillSetUp, forget}. close only in Review, grill only in Backlog or Ready while Grill is set up (else
    // null), as the feed gives them; each part read on its own, so a fault leaves only that part null, as in the feed. A
    // ticket the writes can't see gets every control refused in the status menu's words (a live grill's session still
    // given). forget: the plain forget is this ticket's way to the trash (PlainForget).
    public async Task<JsonObject> Controls(Guid principal, Guid ticket, string state, int revision, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        async Task<JsonObject?> Part(string name, Func<Task<JsonObject?>> read)
        {
            try { return await read(); }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Console.Error.WriteLine($"The ticket's controls left out its {name}: {e.GetType().Name}: {e.Message}");
                return null;
            }
        }
        var status = await Part("status", async () => (await Statuses(source, principal, [ticket], ct)).TryGetValue(ticket, out var s) ? StatusCard(s, revision) : null);
        var close = state != "review" ? null : await Part("close", async () => (await Closing(source, [ticket], ct)).TryGetValue(ticket, out var c)
            ? new JsonObject { ["ok"] = c.Why is null, ["reason"] = c.Why, ["revision"] = revision, ["since"] = c.Since } : null);
        var note = await Part("note", async () => (await Noting(source, principal, [ticket], ct)).TryGetValue(ticket, out var n)
            ? new JsonObject { ["ok"] = n.Refusal is null, ["reason"] = n.Refusal, ["tells"] = n.Tells, ["revision"] = revision } : null);
        var grill = !HasSessions || state is not ("backlog" or "ready") ? null
            : await Part("grill", async () => (await Grilling(principal, readable, [ticket], ct)).GetValueOrDefault(ticket));
        var setUp = await Part("grill set-up", async () => await GrillSetUp(source, HasSessions, ct, principal));
        // A ticket held for review, marked wrong or ended is in no feed, and each write refuses it: Close and Grill it, whose
        // own refusals don't look at that, are refused here in the status menu's words, as the status menu and the note are.
        bool visible;
        await using (var cmd = Command($"SELECT EXISTS(SELECT 1 FROM memories m WHERE m.id=@t AND {Visible})", readable))
        {
            cmd.Parameters.AddWithValue("t", ticket);
            visible = await cmd.ExecuteScalarAsync(ct) is true;
        }
        if (!visible)
        {
            var why = (string?)status?["reason"] ?? NotHere;
            foreach (var part in new[] { status, close, note, grill })
                if (part is not null) { part["ok"] = false; part["reason"] = why; }
        }
        return new JsonObject
        {
            ["id"] = ticket.ToString("D"), ["revision"] = revision, ["state"] = state,
            ["status"] = status, ["close"] = close, ["note"] = note, ["grill"] = grill?.DeepClone(), ["grillSetUp"] = setUp,
            ["forget"] = await PlainForget(source, ticket, ct),
        };
    }

    // Whether the plain forget is this ticket's way to the trash: the card's Delete refuses it (held for review, marked wrong
    // or ended) and there is nothing to end, no approval in force, no live claim and no open check, so a plain forget
    // leaves nothing working on a trashed ticket. Otherwise its way is Delete, or none until it is released or set right.
    // Nothing to end is the store's own test (MemoryStore.WorkGoingOn), which refuses a plain forget of any other ticket.
    public static async Task<bool> PlainForget(NpgsqlDataSource source, Guid ticket, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"""
            SELECT (m.hold IS NOT NULL OR m.status='deprecated' OR m.valid_until<=now()) AND NOT {MemoryStore.WorkGoingOn("m.id")}
            FROM memories m JOIN memory_work w ON w.memory_id=m.id WHERE m.id=@t
            """);
        cmd.Parameters.AddWithValue("t", ticket);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    // The card's change through the card's own write: status {work, revision, state, summary?} or {work, revision, delete},
    // close {work, revision, summary}, note {work, revision, text}, grill {work, request, retry?}. The answer is the write's.
    // Without agent sessions Grill is refused in the projects feed's words.
    public async Task<JsonObject> FromMemories(Guid principal, string verb, JsonElement change, IReadOnlySet<string>? readable, CancellationToken ct) => verb switch
    {
        "status" => await Status(principal, change, readable, ct),
        "close" => await Close(principal, change, readable, ct),
        "note" => await Note(principal, change, readable, ct),
        "grill" when !HasSessions => throw new DashboardWriteRefused((string)(await GrillSetUp(source, false, ct))["reason"]!),
        "grill" => await Grill(principal, null, null, MemoriesWrite, change, readable, ct),
        _ => throw new DashboardWriteRefused($"A ticket's write from Memories is {string.Join(", ", MemoriesVerbs)}."),
    };
}
