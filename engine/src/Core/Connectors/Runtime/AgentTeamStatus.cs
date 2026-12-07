using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Relationships;
using Npgsql;

namespace Knowledge.Connectors;

// A person's own change of a ticket on Projects (docs/dev/agent-team.md, Projects; migration 112): the status menu sets its
// state (Backlog, Ready, Active, Review, Done, Cancelled; Not needed is Cancelled with its line; Done and Cancelled take one
// line, kept as its summary), and Delete cancels it (one already Done or Cancelled keeps its state) and puts it in the
// trash, where Memories brings it back for 14 days. A person's change always goes through, work dispatch holds included:
// the database ends that work first, in the same transaction (an approval handed to a lead, whose lead is told once; a
// live claim; the checks under Needs you on it, a check that covers other tickets raised again on one of them), and the
// answer says what it ended. Only the app's login, at the revision the page read. The projects feed's cards say beforehand what a
// change would end (Statuses), never in a ticket's words. No Undo here: the page asks before it sends.
//
// Public release calls (migration 149): Done on a code ticket of a project that makes the calls, with none yet, takes the
// call picked inline (call: ready, private or pending), set in the same transaction before the ticket moves; the card says
// when one is asked (work.status.releaseCall). The database refuses Done without it, and a call anywhere else.
public sealed partial class AgentTeam
{
    static readonly string[] States = ["backlog", "ready", "active", "review", "done", "cancelled"];
    public static readonly string[] ReleaseCalls = ["ready", "private", "pending"];

    // A call the page picked, or null when it sent none.
    static string? ReleaseCall(JsonElement change) => DashboardWriter.Text(change, "call", 12) is not { } call ? null
        : ReleaseCalls.Contains(call) ? call : throw new DashboardWriteRefused("call is ready, private or pending: the ticket's public release call.");

    async Task<JsonObject> Status(Guid principal, JsonElement change, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        DashboardWriter.Only(change, "work", "revision", "state", "summary", "delete", "call");
        var work = Id(change, "work", "the work item");
        var revision = Revision(change, "ticket");
        var delete = change.TryGetProperty("delete", out var d) && (d.ValueKind == JsonValueKind.True ? true
            : throw new DashboardWriteRefused("delete is true, to move the ticket to the trash."));
        string? state = null, said = null;
        var call = ReleaseCall(change);
        if (delete)
        {
            if (change.TryGetProperty("state", out _) || change.TryGetProperty("summary", out _) || call is not null)
                throw new DashboardWriteRefused("Delete takes the ticket and its revision only: no state, summary or call.");
        }
        else
        {
            state = DashboardWriter.Text(change, "state", 12) is { } s && States.Contains(s) ? s
                : throw new DashboardWriteRefused("state is backlog, ready, active, review, done or cancelled.");
            said = DashboardWriter.Text(change, "summary", MemoryWork.SummaryMax)?.Trim();
            if (state is "done" or "cancelled")
            {
                if (string.IsNullOrEmpty(said) || said.Any(char.IsControl))
                    throw new DashboardWriteRefused($"summary is one line on what it delivered or why it was dropped, at most {MemoryWork.SummaryMax} characters: it is kept as the ticket's summary.");
            }
            else if (said is not null) throw new DashboardWriteRefused("A summary goes with Done or Cancelled only.");
            if (call is not null && state != "done") throw new DashboardWriteRefused("A public release call goes with Done only.");
        }
        await using var cmd = Command(delete
            ? $"SELECT m.content,work_owner_state_delete(@p,m.id,@revision)::text FROM memories m WHERE m.id=@work AND {Visible}"
            : $"SELECT m.content,work_owner_state(@p,m.id,@revision,@state,@summary,@call)::text FROM memories m WHERE m.id=@work AND {Visible}", readable);
        cmd.Parameters.AddWithValue("p", principal);
        cmd.Parameters.AddWithValue("work", work);
        cmd.Parameters.AddWithValue("revision", revision);
        if (!delete)
        {
            cmd.Parameters.AddWithValue("state", state!);
            cmd.Parameters.Add(new NpgsqlParameter("summary", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)said ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("call", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)call ?? DBNull.Value });
        }
        try
        {
            string title; JsonObject reply;
            await using (var r = await cmd.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct)) throw new DashboardWriteRefused("That work item isn't here.");
                (title, reply) = (FirstLine(r.GetString(0), 120).TrimEnd('.'), JsonNode.Parse(r.GetString(1))!.AsObject());
            }
            var written = (int)reply["revision"]!;
            var ended = reply["ended"] as JsonObject;
            var more = new JsonObject { ["work"] = work.ToString("D"), ["revision"] = written, ["ended"] = ended?.DeepClone() };
            if (delete)
            {
                more["trashed"] = true;
                more["cancelled"] = (bool?)reply["cancelled"] == true;
                return Done("status", "confirmed", $"{((bool?)reply["cancelled"] == true ? "Cancelled and moved" : "Moved")} to the trash: {title}. Memories brings it back for {(int)reply["trashDays"]!} days.{Ended(ended)}", more);
            }
            if ((bool?)reply["unchanged"] == true)
            {
                more["to"] = (string)reply["state"]!;
                return Done("status", "unchanged", $"{Named((string)reply["state"]!)} already: {title}.", more);
            }
            more["to"] = state;
            return Done("status", "confirmed", $"Set to {Named(state!)}: {title}.{CallWords(call)}{Ended(ended)}", more);
        }
        catch (PostgresException e) { throw new DashboardWriteRefused(e.MessageText); }
    }

    static string Named(string state) => state == "review" ? "In review" : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(state);

    // The public release call a Done or a Close set, after its first sentence; nothing when it set none.
    internal static string CallWords(string? call) => call switch
    {
        "ready" => " Its public release call: ready, so it waits in the Releases queue.",
        "private" => " Its public release call: keep private.",
        "pending" => " Its public release call: pending, for the project lead to settle at its next batch.",
        _ => "",
    };

    // What the change ended, in Rhythm's words, after its first sentence; nothing when it ended nothing.
    static string Ended(JsonObject? ended)
    {
        if (ended is null) return "";
        var said = new List<string>();
        if ((bool?)ended["approvalWithdrawn"] == true)
            said.Add((bool?)ended["handed"] != true ? "its Good to go is withdrawn"
                : (bool?)ended["whenResumed"] == true ? "its lead's work ended, and the lead is told when dispatch resumes"
                : (bool?)ended["leadTold"] == true ? "its lead's work ended, and the lead is told" : "its dispatch ended");
        if ((bool?)ended["claimEnded"] == true) said.Add("the session's claim ended");
        if ((int?)ended["checksClosed"] is int n && n > 0) said.Add(n == 1 ? "its check under Needs you is closed" : $"its {n} checks under Needs you are closed");
        if ((int?)ended["checksRaised"] is int raised && raised > 0)
            said.Add(raised == 1 ? "the other tickets it covered keep that check" : "the other tickets they covered keep those checks");
        if (said.Count == 0) return "";
        var text = string.Join("; ", said);
        return " " + char.ToUpperInvariant(text[0]) + text[1..] + ".";
    }

    // Whether this reader may change each ticket from a page (work_owner_state_refusal: null when it may, else the words a
    // status write is refused with), what a change would end now (work_owner_state_ends), and whether Done asks for its public
    // release call (release_call_needed, migration 149), for the projects feed's cards.
    public sealed record TicketStatus(string? Refusal, JsonObject? Ends, bool ReleaseCall = false);

    public static async Task<IReadOnlyDictionary<Guid, TicketStatus>> Statuses(NpgsqlDataSource source, Guid principal, IReadOnlyCollection<Guid> tickets,
        CancellationToken ct)
    {
        var found = new Dictionary<Guid, TicketStatus>();
        if (tickets.Count == 0) return found;
        await using var cmd = source.CreateCommand("SELECT t,work_owner_state_refusal(@p,t),work_owner_state_ends(t)::text,release_call_needed(t) FROM unnest(@t) t");
        cmd.Parameters.AddWithValue("p", principal);
        cmd.Parameters.AddWithValue("t", tickets.ToArray());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            found[r.GetGuid(0)] = new(r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : JsonNode.Parse(r.GetString(2))!.AsObject(),
                !r.IsDBNull(3) && r.GetBoolean(3));
        return found;
    }

    // A card's status as the feed gives it: {ok, reason, revision, ends, warning, pieces, releaseCall}; releaseCall true when
    // Done takes the ticket's public release call, picked inline.
    public static JsonObject StatusCard(TicketStatus s, int revision) => new()
    {
        ["ok"] = s.Refusal is null, ["reason"] = s.Refusal, ["revision"] = revision,
        ["ends"] = s.Ends?["ends"]?.DeepClone() ?? new JsonArray(), ["warning"] = s.Ends?["warning"]?.DeepClone(), ["pieces"] = s.Ends?["pieces"]?.DeepClone(),
        ["releaseCall"] = s.ReleaseCall,
    };
}
