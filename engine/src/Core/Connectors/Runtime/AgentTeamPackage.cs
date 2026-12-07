using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Relationships;
using Npgsql;

namespace Knowledge.Connectors;

// Package these, on Projects' Releases view (docs/dev/agent-team.md, The Releases view): a person's one
// press files one release ticket for a target's waiting tickets (MemoryStore.Package), in Backlog, linking each of them.
// The page then sends the board's Good to go write for it, so its approval is the same one any ticket gets on Projects and
// dispatch hands it on: the press approves the packaging only, and the ticket's words say publishing waits for the owner's
// explicit approval under Needs you. Only the app's login. While that target's release ticket is open, a press files
// nothing and names it, with whether its Good to go is in force (the page sends it when it is not). No new record kind, no
// pipeline and no approval of its own.
public sealed partial class AgentTeam
{
    async Task<JsonObject> Package(Guid principal, JsonElement change, CancellationToken ct)
    {
        DashboardWriter.Only(change, "project", "target", "tickets", "request");
        var project = Id(change, "project", "the project");
        var target = DashboardWriter.Text(change, "target", 40) ?? throw new DashboardWriteRefused("target is the release target, public-github.");
        var request = Id(change, "request", "this press");
        if (!change.TryGetProperty("tickets", out var listed) || listed.ValueKind != JsonValueKind.Array || listed.GetArrayLength() is < 1 or > ReleaseRecord.MaxWaiting)
            throw new DashboardWriteRefused($"tickets is the list of waiting tickets this page shows: 1 to {ReleaseRecord.MaxWaiting} ids.");
        var tickets = new HashSet<Guid>();
        foreach (var t in listed.EnumerateArray())
            tickets.Add(t.ValueKind == JsonValueKind.String && Guid.TryParse(t.GetString(), out var id) ? id
                : throw new DashboardWriteRefused("tickets is a list of the waiting tickets' ids."));
        ReleaseFiled filed;
        try { filed = await new MemoryStore(source).Package(principal, project, target, tickets, request, ct); }
        catch (MemoryRefused e) { throw new DashboardWriteRefused(e.Message); }
        catch (PostgresException e) { throw new DashboardWriteRefused(e.MessageText); }
        var more = new JsonObject
        {
            ["work"] = filed.Work.ToString("D"), ["revision"] = filed.Revision, ["project"] = filed.Slug, ["filed"] = filed.Filed,
            ["approved"] = filed.Approved, ["tickets"] = filed.Tickets,
        };
        return filed.Filed
            ? Done("package", "confirmed", $"Filed {filed.Title}.", more)
            : Done("package", "unchanged", $"Nothing new was filed: {filed.Title} is still open{(filed.Approved ? " and approved" : "")}.", more);
    }
}
