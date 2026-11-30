using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Knowledge;

// One way to trash a ticket (docs/dev/agent-team.md, One way to trash a ticket). A ticket something still works on (an
// approval in force, a live claim, a check open on it under Needs you) leaves dispatch only through the Projects card's
// Delete (work_owner_state_delete, migration 112), which ends that work first: the approval withdrawn, its lead told once,
// the claim ended, the checks closed. Every other way into the trash, or out of dispatch's sight, looks for that work in its
// own write's transaction, after the write's own checks (so it says nothing of a memory the caller may not change, and a
// replayed answer stands), under the locks the write took:
//
// - a person's bulk Forget in Memories (forget_all) sends such a ticket through Delete itself: the plain forget is taken
//   back to the savepoint before it, and Delete runs at the revision the person saw, in the same transaction;
// - every other way refuses it, in words that point to Delete: the app's single forget (the review queues' Forget this
//   one… and Forget the other, whose rows don't say they are tickets), an AI client's forget and the terminal's; Mark
//   wrong (status deprecated) from anywhere, since it hides the ticket from dispatch and ends nothing; and an AI client's
//   end or replacement of it (update's valid_until, supersede, its plan too), which hide it the same way.
//
// A ticket with nothing to end, and every other memory, keeps the plain way.
public sealed partial class MemoryStore
{
    // Something still works on work item `id` (a column or a parameter): an approval in force (in any project, as the
    // ticket's view in Memories reads it, AgentTeam.PlainForget), a live claim, or a check open on it.
    public static string WorkGoingOn(string id) => $"""
        (EXISTS(SELECT 1 FROM work_approvals x WHERE x.ticket={id} AND x.withdrawn_at IS NULL)
          OR (memory_work_claim({id})).memory_id IS NOT NULL
          OR EXISTS(SELECT 1 FROM work_owner_state_checks({id})))
        """;

    // Whether something still works on memory id: a work item first (every other memory, the common case, is answered
    // without reading the work layer), then the work on it.
    static async Task<bool> Working(NpgsqlConnection c, NpgsqlTransaction tx, Guid id, CancellationToken ct)
    {
        await using (var item = new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM memory_work w WHERE w.memory_id=@id)", c, tx))
        {
            item.Parameters.AddWithValue("id", id);
            if (await item.ExecuteScalarAsync(ct) is not true) return false;
        }
        await using var cmd = new NpgsqlCommand($"SELECT {WorkGoingOn("@id")}", c, tx);
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    // What a plain way would do to such a ticket: move it to the trash, mark it wrong, or end or replace it.
    internal enum TicketWay { Forget, MarkWrong, End }

    // The words a plain way answers such a ticket with, each pointing to Delete. A person in the app opens the ticket: its
    // view's Forget… is Delete, and its status menu sets Cancelled. A person at the terminal is pointed to the app. An AI
    // client leaves it to a person (needs_person): an agent never ends a lead's work or withdraws a Good to go.
    internal static MemoryRefused Working(MemoryCall call, TicketWay way)
    {
        const string Work = "This ticket has work going on (an approval in force, a live claim or an open check)";
        var then = way == TicketWay.MarkWrong ? "mark it wrong" : "end or replace it";
        return call.Channel switch
        {
            "app" => new("refused", way == TicketWay.Forget
                ? "This ticket has work going on: open it and choose Forget…, which deletes it as Projects does and ends that work first"
                : $"This ticket has work going on: Delete it, or set it Cancelled, from its own view or on Projects, which ends that work first. Then {then} if it still is"),
            "mcp" => new("needs_person", way == TicketWay.Forget
                ? $"{Work}: only a person moves it to the trash, with Delete on Projects or Forget… on the ticket's view in Memories, which ends that work first"
                : $"{Work}: only a person ends that work, with Delete or Cancelled on Projects or on the ticket's view in Memories, and then {(way == TicketWay.MarkWrong ? "marks it wrong" : "ends or replaces it")}"),
            _ => new("refused", way == TicketWay.Forget
                ? $"{Work}: Delete it in the app (on Projects, or Forget… on the ticket's view in Memories), which ends that work first"
                : $"{Work}: Delete it, or set it Cancelled, in the app (on Projects or the ticket's view in Memories), which ends that work first. Then {then} if it still is"),
        };
    }

    // After forget_memory, in its transaction: a ticket something still works on is refused, or with endWork goes through
    // Delete at the revision the forget saw. Delete's own refusals stand: one changed since is conflict, and one Delete
    // won't take now (held for review, marked wrong or ended, which only its view's words explain) is working.
    async Task<JsonDocument> TicketForgotten(NpgsqlConnection c, NpgsqlTransaction tx, Guid principal, Guid memory, MemoryCall call, bool endWork,
        JsonDocument written, CancellationToken ct)
    {
        if (Flag(written.RootElement, "replayed") || !await Working(c, tx, memory, ct)) return written;
        var revision = written.RootElement.GetProperty("revision").GetInt32();
        written.Dispose();
        if (!endWork) throw Working(call, TicketWay.Forget);
        await tx.RollbackAsync(BeforeTrashing, ct);
        await using var cmd = new NpgsqlCommand("SELECT work_owner_state_delete(@principal,@id,@revision)::text", c, tx);
        cmd.Parameters.Add(new NpgsqlParameter("principal", NpgsqlDbType.Uuid) { Value = principal });
        cmd.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = memory });
        cmd.Parameters.Add(new NpgsqlParameter("revision", NpgsqlDbType.Integer) { Value = revision });
        try { return JsonDocument.Parse((string)(await cmd.ExecuteScalarAsync(ct))!); }
        catch (PostgresException e) when (Refusal(e) is { } refused)
        {
            throw refused.Code == "invalid" ? new MemoryRefused(Kept, refused.Message) : refused;
        }
    }

    // A forget of several: a ticket something still works on that Delete won't take now stays where it is.
    public const string Kept = "working";

    // After set_memory_status to deprecated, in its transaction: a ticket something still works on is refused, which takes
    // the change back. Unchanged (marked wrong already) and a replayed answer stand.
    static async Task TicketMarkedWrong(NpgsqlConnection c, NpgsqlTransaction tx, Guid memory, MemoryCall call, JsonElement written, CancellationToken ct)
    {
        if (Flag(written, "unchanged") || Flag(written, "replayed")) return;
        if (await Working(c, tx, memory, ct)) throw Working(call, TicketWay.MarkWrong);
    }

    // After set_memory_validity, in its transaction: a ticket the change leaves ended (valid_until passed), something still
    // working on it, is refused, which takes the change back. Unchanged and a replayed answer stand.
    static async Task TicketEnded(NpgsqlConnection c, NpgsqlTransaction tx, Guid memory, MemoryCall call, JsonElement written, CancellationToken ct)
    {
        if (Flag(written, "unchanged") || Flag(written, "replayed")) return;
        await using var cmd = new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM memories m WHERE m.id=@id AND m.valid_until<=now())", c, tx);
        cmd.Parameters.AddWithValue("id", memory);
        if (await cmd.ExecuteScalarAsync(ct) is true && await Working(c, tx, memory, ct)) throw Working(call, TicketWay.End);
    }

    // After supersede_memory, in its transaction: a plan, or a supersede applied, that would replace a ticket something still
    // works on is refused (a plan too, so no confirmation is handed out that could only be refused). Unchanged stands.
    static async Task TicketReplaced(NpgsqlConnection c, NpgsqlTransaction tx, Guid replaces, string action, MemoryCall call, CancellationToken ct)
    {
        if (action is "plan" or "superseded" && await Working(c, tx, replaces, ct)) throw Working(call, TicketWay.End);
    }
}
