using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Relationships;
using Npgsql;

namespace Knowledge.Connectors;

// The owner's Close on Projects (docs/dev/agent-team.md, Projects; migration 111): a ticket in Review that is the owner's
// to close, a milestone above all, marked Done with one line on what it delivered, kept as its summary. The database
// decides (work_owner_close): only the app's login, at the revision the page read, and never a ticket a check, a claim,
// its lead or unfinished pieces close instead, refused in the words the projects feed gives the page (Closing). No Undo
// here: the page waits a few seconds with Undo before it sends.
public sealed partial class AgentTeam
{
    async Task<JsonObject> Close(Guid principal, JsonElement change, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        DashboardWriter.Only(change, "work", "revision", "summary");
        var work = Id(change, "work", "the work item");
        var revision = Revision(change, "ticket");
        var said = DashboardWriter.Text(change, "summary", MemoryWork.SummaryMax)?.Trim();
        if (string.IsNullOrEmpty(said) || said.Any(char.IsControl))
            throw new DashboardWriteRefused($"summary is one line on what it delivered, at most {MemoryWork.SummaryMax} characters: it is kept as the ticket's summary.");
        await using var cmd = Command($"SELECT m.content,work_owner_close(@p,m.id,@revision,@summary)->>'revision' FROM memories m WHERE m.id=@work AND {Visible}", readable);
        cmd.Parameters.AddWithValue("p", principal);
        cmd.Parameters.AddWithValue("work", work);
        cmd.Parameters.AddWithValue("revision", revision);
        cmd.Parameters.AddWithValue("summary", said);
        try
        {
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new DashboardWriteRefused("That work item isn't here.");
            var (title, written) = (FirstLine(r.GetString(0), 120), int.Parse(r.GetString(1), System.Globalization.CultureInfo.InvariantCulture));
            return Done("close", "confirmed", $"Closed {title}: Done.", new JsonObject { ["work"] = work.ToString("D"), ["revision"] = written });
        }
        catch (PostgresException e) { throw new DashboardWriteRefused(e.MessageText); }
    }

    // A ticket in Review as a page's Close sees it: Why is null when the owner may close it, else the words a Close sent anyway
    // is refused with; Since is when it entered Review this time (an instant), for how long it has waited there.
    public sealed record Closable(string? Why, string? Since);

    // Whether the owner may close each of these tickets from a page (work_owner_close_refusal), for the projects feed's
    // cards in Review, and since when each has been in Review: the first revision of its newest unbroken run in Review
    // (memory_work_states keeps a row for each revision that set or changed its type, state or priority), so a note, a
    // priority or a receipt since does not move it, and a ticket that left Review and came back counts from its return.
    public static async Task<IReadOnlyDictionary<Guid, Closable>> Closing(NpgsqlDataSource source, IReadOnlyCollection<Guid> tickets, CancellationToken ct)
    {
        var found = new Dictionary<Guid, Closable>();
        if (tickets.Count == 0) return found;
        await using var cmd = source.CreateCommand("""
            SELECT t,work_owner_close_refusal(t),
              (SELECT min(s.recorded_at) FROM memory_work_states s WHERE s.memory_id=t AND s.revision>coalesce(
                (SELECT max(x.revision) FROM memory_work_states x WHERE x.memory_id=t AND x.state IS DISTINCT FROM 'review'),0))
            FROM unnest(@t) t
            """);
        cmd.Parameters.AddWithValue("t", tickets.ToArray());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            found[r.GetGuid(0)] = new(r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(2)));
        return found;
    }
}
