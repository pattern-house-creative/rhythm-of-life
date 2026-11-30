using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Relationships;
using Npgsql;

namespace Knowledge.Connectors;

// A note on a ticket from Projects (docs/dev/agent-team.md, Projects; migration 113): a few lines in the person's own
// words, added to the ticket memory itself as a dated update (what append writes), as the app's login. No new kind of
// record. The database decides (work_owner_note): only the app's login, at the revision the page read; the words are
// screened as any memory's are, and a note that would hold the ticket for review is refused, nothing saved, so a note
// never stops the work on a ticket. When dispatch has a lead on the ticket, that lead gets one `note` notice in Rhythm's
// words, never the note's, told at its next wake (DispatcherWake.cs); a ticket no agent works, or one a session Rhythm
// can't reach holds, tells nobody: the note waits on the ticket. The projects feed says which, on each card (Noting).
public sealed partial class AgentTeam
{
    // The most a note holds, in characters: a few lines.
    public const int NoteMax = 1000;

    async Task<JsonObject> Note(Guid principal, JsonElement change, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        DashboardWriter.Only(change, "work", "revision", "text");
        var work = Id(change, "work", "the work item");
        var revision = Revision(change, "ticket");
        var said = DashboardWriter.Text(change, "text", NoteMax)?.Trim();
        if (string.IsNullOrEmpty(said))
            throw new DashboardWriteRefused($"text is the note: a few lines in your own words, at most {NoteMax} characters.");
        // What the note does is read first, as the card read it: who it tells, or that it waits on the ticket.
        await using var cmd = Command($"""
            SELECT m.content,work_owner_note_tells(m.id),work_owner_note(@p,m.id,@revision,@text)::text FROM memories m WHERE m.id=@work AND {Visible}
            """, readable);
        cmd.Parameters.AddWithValue("p", principal);
        cmd.Parameters.AddWithValue("work", work);
        cmd.Parameters.AddWithValue("revision", revision);
        cmd.Parameters.AddWithValue("text", said);
        try
        {
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new DashboardWriteRefused("That work item isn't here.");
            var (title, tells, written) = (FirstLine(r.GetString(0), 120), r.GetString(1), JsonNode.Parse(r.GetString(2))!.AsObject());
            var lead = written["lead"] is not null;
            var named = title.Length > 0 && title[^1] is '.' or '!' or '?' ? title : title + ".";
            return Done("note", "confirmed", $"Note added to {named} {tells}", new JsonObject
            {
                ["work"] = work.ToString("D"), ["revision"] = (int)written["revision"]!, ["leadTold"] = lead,
            });
        }
        // A note that would hold the ticket for review is not saved (migration 113): its words say why, and how to say it.
        catch (PostgresException e) when (e.SqlState == "22023" && e.Hint is { Length: > 0 } held && e.MessageText.StartsWith("This note would hold", StringComparison.Ordinal))
        {
            throw new DashboardWriteRefused($"Nothing was saved: this note would hold the ticket for review ({MemoryHolds.Why(held)}), and a held ticket "
                + "stops the work on it. Say it in other words.");
        }
        catch (PostgresException e) { throw new DashboardWriteRefused(e.MessageText); }
    }

    // What a note on each of these tickets does (work_owner_note_tells), for the projects feed's cards: who is told and
    // when, or that nobody is and the note waits on the ticket; and whether this reader may add one at all, or why not, in
    // the words the status menu gives (work_owner_state_refusal: the app's login, a ticket it may change). Never the
    // ticket's words or a claim's id.
    public static async Task<IReadOnlyDictionary<Guid, (string Tells, string? Refusal)>> Noting(NpgsqlDataSource source, Guid principal,
        IReadOnlyCollection<Guid> tickets, CancellationToken ct)
    {
        var found = new Dictionary<Guid, (string, string?)>();
        if (tickets.Count == 0) return found;
        await using var cmd = source.CreateCommand("SELECT t,work_owner_note_tells(t),work_owner_state_refusal(@p,t) FROM unnest(@t) t");
        cmd.Parameters.AddWithValue("p", principal);
        cmd.Parameters.AddWithValue("t", tickets.ToArray());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) found[r.GetGuid(0)] = (r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2));
        return found;
    }
}
