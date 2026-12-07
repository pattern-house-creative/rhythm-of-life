using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Adapters;
using Knowledge.Connectors;
using Knowledge.Relationships;
using Npgsql;

namespace Knowledge.Mcp;

// A ticket's own view in the Memories view (docs/dev/agent-team.md, A ticket in Memories; docs/dev/memory.md, section 7.2):
// the Projects card's controls on one work item, through the app's login. op ticket reads what the card gets from the
// projects feed for it (AgentTeam.Controls: work.status, work.close, work.note, work.grill and the feed's grill), for a
// work item this reader reads (the store's get decides, so a held one gets the card's words why not). The writes are the
// card's own team writes with the card's change, sent through AgentTeam itself (FromMemories): ticket_status the status
// menu ({work, revision, state, summary?}: work_owner_state), ticket_delete its Delete and the view's Forget… on a ticket
// ({work, revision, delete: true}: work_owner_state_delete), ticket_close Close (work_owner_close), ticket_note the note
// (work_owner_note) and ticket_grill Grill it ({work, request, retry?}). Only with memory.work on, as release_claim.
// Status, delete, close and note touch only the database, so they work with the connector host (agent sessions) off too
// (AgentTeam.DatabaseOnly); Grill it needs T3 and is then refused in the projects feed's words. A refusal of the card's
// write is {ok: false, code: refused, reason: its words}.
public static partial class AppMemories
{
    public static readonly string[] TicketWrites = ["ticket_status", "ticket_delete", "ticket_close", "ticket_note", "ticket_grill"];

    // The card's team over this install: with the connector host's T3 runtime, or without agent sessions the database's only.
    static AgentTeam Team(NpgsqlDataSource source, AdapterRegistry? adapters) =>
        adapters?.Enabled.OfType<ConnectorHost>().FirstOrDefault() is { } host ? new AgentTeam(source, host.Runtime) : AgentTeam.DatabaseOnly(source);

    static void WorkItemsOn(IServiceProvider services)
    {
        if (!MemoryTools.WorkOn(services)) throw new ArgumentException("Work items are off in this install (memory.work)");
    }

    // op ticket: {ticket: {id, revision, state, status, close, note, grill, grillSetUp, forget}}.
    static async Task<JsonObject> Ticket(IServiceProvider services, MemoryStore store, Guid principal, Guid id, AdapterRegistry? adapters, CancellationToken ct)
    {
        WorkItemsOn(services);
        var m = await store.Get(principal, id, ct) ?? throw Unknown();
        if (m.Work is not { } work) throw new MemoryRefused("invalid", "This memory is no work item.");
        var source = services.GetRequiredService<Database>().Source;
        var readable = await ConnectorStatus.Readable(source, principal, ct);
        return new() { ["ticket"] = await Team(source, adapters).Controls(principal, m.Id, work.State, m.Revision, readable, ct) };
    }

    // The ticket writes: the card's change, made from the op's members (id the work, expected the revision the view read),
    // through the card's write. {op, id, state, summary, revision, request}: state the write's (confirmed or unchanged; a
    // grill's launch state), summary Rhythm's words of what it did (and ended), revision the ticket's after it, request a
    // grill's request id.
    static async Task<JsonObject> TicketWrite(IServiceProvider services, Guid principal, string op, JsonElement args, AdapterRegistry? adapters,
        CancellationToken ct)
    {
        WorkItemsOn(services);
        var id = Guid.Parse(args.GetProperty("id").GetString()!).ToString("D");
        int Expected() => args.GetProperty("expected").GetInt32();
        string Text(string name) => args.GetProperty(name).GetString()!;
        var change = op switch
        {
            "ticket_status" => args.TryGetProperty("summary", out _)
                ? new JsonObject { ["work"] = id, ["revision"] = Expected(), ["state"] = Text("state"), ["summary"] = Text("summary") }
                : new JsonObject { ["work"] = id, ["revision"] = Expected(), ["state"] = Text("state") },
            "ticket_delete" => new JsonObject { ["work"] = id, ["revision"] = Expected(), ["delete"] = true },
            "ticket_close" => new JsonObject { ["work"] = id, ["revision"] = Expected(), ["summary"] = Text("summary") },
            "ticket_note" => new JsonObject { ["work"] = id, ["revision"] = Expected(), ["text"] = Text("text") },
            _ => args.TryGetProperty("retry", out _)
                ? new JsonObject { ["work"] = id, ["request"] = Text("request"), ["retry"] = true }
                : new JsonObject { ["work"] = id, ["request"] = Text("request") },
        };
        // The public release call picked inline (migration 149), passed on as the card's own write takes it.
        if (op is "ticket_status" or "ticket_close" && args.TryGetProperty("call", out _)) change["call"] = Text("call");
        var verb = op == "ticket_delete" ? "status" : op["ticket_".Length..];
        try
        {
            var source = services.GetRequiredService<Database>().Source;
            var readable = await ConnectorStatus.Readable(source, principal, ct);
            var acted = await Team(source, adapters).FromMemories(principal, verb, JsonSerializer.SerializeToElement(change), readable, ct);
            return new()
            {
                ["op"] = op, ["id"] = id, ["state"] = (string?)acted["state"], ["summary"] = (string?)acted["summary"],
                ["revision"] = (int?)acted["revision"], ["request"] = (string?)acted["request"],
            };
        }
        catch (DashboardWriteRefused refused) { throw new MemoryRefused("refused", refused.Message.Length <= 500 ? refused.Message : refused.Message[..499] + "…"); }
    }
}
