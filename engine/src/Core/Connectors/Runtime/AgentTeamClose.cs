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
//
// Closing a goal has a Learn step (migration 137; docs/dev/goals.md, Learn): where its project has a charter, the close
// also takes the owner's answer to "Did this move you toward the vision?" (learn: yes, partly, no, or later for too soon
// to tell, with an optional line), kept in the same transaction as the close (goal_learn), so a refused answer closes
// nothing. A goal closed without it, or whose "too soon to tell" has come round, is answered on its own: {work, learn,
// line?}. Only the app's login answers it: the database refuses an AI client's login whatever the page sends. A no or a
// partly becomes a suggested change of the charter, waiting under Needs you for the owner's Apply.
public sealed partial class AgentTeam
{
    public static readonly string[] LearnAnswers = ["yes", "partly", "no", "later"];
    public const int LearnLineMax = 280;

    async Task<JsonObject> Close(Guid principal, JsonElement change, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        if (change.ValueKind == JsonValueKind.Object && !change.TryGetProperty("summary", out _) && change.TryGetProperty("learn", out _))
            return await Learn(principal, change, readable, ct);
        DashboardWriter.Only(change, "work", "revision", "summary", "learn", "line", "call");
        var work = Id(change, "work", "the work item");
        var revision = Revision(change, "ticket");
        var said = DashboardWriter.Text(change, "summary", MemoryWork.SummaryMax)?.Trim();
        if (string.IsNullOrEmpty(said) || said.Any(char.IsControl))
            throw new DashboardWriteRefused($"summary is one line on what it delivered, at most {MemoryWork.SummaryMax} characters: it is kept as the ticket's summary.");
        // A code ticket of a project that makes public release calls, with none yet, takes the call picked inline (migration 149).
        var call = ReleaseCall(change);
        var (learn, line) = LearnOf(change, required: false);
        await using var c = await source.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        string title;
        int written;
        JsonObject? learned = null;
        try
        {
            await using (var cmd = Command($"SELECT m.content,work_owner_close(@p,m.id,@revision,@summary,@call)->>'revision' FROM memories m WHERE m.id=@work AND {Visible}", readable, c, tx))
            {
                cmd.Parameters.AddWithValue("p", principal);
                cmd.Parameters.AddWithValue("work", work);
                cmd.Parameters.AddWithValue("revision", revision);
                cmd.Parameters.AddWithValue("summary", said);
                cmd.Parameters.Add(new NpgsqlParameter("call", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)call ?? DBNull.Value });
                await using var r = await cmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) throw new DashboardWriteRefused("That work item isn't here.");
                (title, written) = (FirstLine(r.GetString(0), 120), int.Parse(r.GetString(1), System.Globalization.CultureInfo.InvariantCulture));
            }
            if (learn is not null) learned = await Learned(c, tx, principal, work, learn, line, ct);
            await tx.CommitAsync(ct);
        }
        catch (PostgresException e) { throw new DashboardWriteRefused(e.MessageText); }
        var more = new JsonObject { ["work"] = work.ToString("D"), ["revision"] = written };
        if (learned is null) return Done("close", "confirmed", $"Closed {title}: Done.{CallWords(call)}", more);
        more["learn"] = learned;
        return Done("close", "confirmed", $"Closed {title}: Done.{CallWords(call)} {await LearnWords(learned, ct)}", more);
    }

    // {work, learn, line?}: the Learn answer on a Done goal, alone: one closed without it, or whose "too soon to tell" has
    // come round again.
    async Task<JsonObject> Learn(Guid principal, JsonElement change, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        DashboardWriter.Only(change, "work", "learn", "line");
        var work = Id(change, "work", "the goal");
        var (learn, line) = LearnOf(change, required: true);
        await using var c = await source.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        JsonObject learned;
        try
        {
            await using (var cmd = Command($"SELECT 1 FROM memories m WHERE m.id=@work AND {Visible}", readable, c, tx))
            {
                cmd.Parameters.AddWithValue("work", work);
                if (await cmd.ExecuteScalarAsync(ct) is null) throw new DashboardWriteRefused("That goal isn't here.");
            }
            learned = await Learned(c, tx, principal, work, learn!, line, ct);
            await tx.CommitAsync(ct);
        }
        catch (PostgresException e) { throw new DashboardWriteRefused(e.MessageText); }
        var unchanged = learned["unchanged"] is JsonValue u && u.TryGetValue<bool>(out var same) && same;
        return Done("close", unchanged ? "unchanged" : "confirmed", await LearnWords(learned, ct), new JsonObject { ["work"] = work.ToString("D"), ["learn"] = learned });
    }

    // The answer and its line as the write gives them: learn one of LearnAnswers, line one line of at most LearnLineMax
    // characters (left out or blank: none). A line without an answer is refused.
    static (string? Learn, string? Line) LearnOf(JsonElement change, bool required)
    {
        var learn = DashboardWriter.Text(change, "learn", 10);
        var line = DashboardWriter.Text(change, "line", LearnLineMax + 20)?.Trim();
        if (learn is null && (required || !string.IsNullOrEmpty(line)))
            throw new DashboardWriteRefused("learn is the answer to \"Did this move you toward the vision?\": yes, partly, no or later (too soon to tell).");
        if (learn is not null && !LearnAnswers.Contains(learn))
            throw new DashboardWriteRefused("learn is yes, partly, no or later (too soon to tell).");
        if (string.IsNullOrEmpty(line)) line = null;
        else if (line.Length > LearnLineMax || line.Any(char.IsControl))
            throw new DashboardWriteRefused($"line is one optional line of at most {LearnLineMax} characters.");
        return (learn, line);
    }

    // The owner's answer kept (goal_learn, migration 137), in the close's transaction when there is one.
    static async Task<JsonObject> Learned(NpgsqlConnection c, NpgsqlTransaction tx, Guid principal, Guid goal, string learn, string? line, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT goal_learn(@p,@g,@learn,@line,'app')::text", c, tx);
        cmd.Parameters.AddWithValue("p", principal);
        cmd.Parameters.AddWithValue("g", goal);
        cmd.Parameters.AddWithValue("learn", learn);
        cmd.Parameters.AddWithValue("line", (object?)line ?? DBNull.Value);
        return JsonNode.Parse((string)(await cmd.ExecuteScalarAsync(ct))!)!.AsObject();
    }

    // What a kept answer did, in a sentence or two for the page.
    async Task<string> LearnWords(JsonObject learned, CancellationToken ct)
    {
        var slug = (string?)learned["project"]?["slug"];
        var charter = slug is null ? "the project's charter" : $"the {slug} charter";
        switch ((string?)learned["answer"])
        {
            case "yes": return "Kept: it moved you toward the vision.";
            case "later":
                if (learned["askAt"] is JsonValue at && at.TryGetValue<DateTimeOffset>(out var when))
                    return $"Kept: too soon to tell. It asks again on {GrillText.Day(when, await new MemoryStore(source).InstallZone(ct))}.";
                return "Kept: too soon to tell, and it won't ask again.";
        }
        var kept = (string?)learned["answer"] == "no" ? "Kept: it did not move you toward the vision." : "Kept: it moved you only partly toward the vision.";
        return (string?)learned["unsuggested"] switch
        {
            "no_charter" => $"{kept} The project has no charter now, so no change is suggested.",
            "too_long" => $"{kept} {Capital(charter)} has no room for one more line (8000 characters), so no change is suggested.",
            "held" => $"{kept} {Capital(charter)} is held for review, so no change is suggested.",
            _ => $"{kept} A change of {charter} waits under Needs you on Agent Team: Apply adds your answer to its Vision."
                + (learned["replaced"] is not null ? " It replaced the suggestion that was waiting." : ""),
        };
    }

    // The Done goals whose Learn question waits now, for Needs you (goal_learn_state's waits: closed without an answer, or a
    // "too soon to tell" whose day has come), in a project with a charter, of a goal the reader sees: the longest waiting
    // first, at most MaxLearn. Each is {work, graphId, title, project, learn}; one press answers it with {work, learn, line?}.
    public const int MaxLearn = 20;
    async Task<JsonArray> Learning(IReadOnlySet<string>? readable, CancellationToken ct)
    {
        await using var cmd = Command($"""
            SELECT m.id,m.subject_id,m.content,p.slug,s.learn::text FROM memory_projects p
              JOIN memories m ON m.project_id=p.id JOIN memory_work w ON w.memory_id=m.id
              CROSS JOIN LATERAL (SELECT goal_learn_state(m.id) AS learn) s
            WHERE p.id IN (SELECT c.project_id FROM memories c WHERE c.capsule='project' AND c.capsule_slot='charter'
                AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=c.id))
              AND w.state='done' AND {Visible} AND work_goal(w.work_type,m.tags,m.content) AND (s.learn->>'waits')::boolean
            ORDER BY coalesce((s.learn->>'askAt')::timestamptz,m.updated_at),m.id LIMIT {MaxLearn}
            """, readable);
        var found = new JsonArray();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            found.Add(new JsonObject
            {
                ["work"] = r.GetGuid(0).ToString("D"), ["graphId"] = Star(r.GetString(1), r.GetGuid(0)), ["title"] = FirstLine(r.GetString(2)),
                ["project"] = r.GetString(3), ["learn"] = JsonNode.Parse(r.GetString(4)),
            });
        return found;
    }

    // A ticket in Review as a page's Close sees it: Why is null when the owner may close it, else the words a Close sent anyway
    // is refused with; Since is when it entered Review this time (an instant), for how long it has waited there; ReleaseCall
    // whether Close takes its public release call, picked inline (release_call_needed, migration 149).
    public sealed record Closable(string? Why, string? Since, bool ReleaseCall = false);

    // A card's close as the feed gives it: {ok, reason, revision, since, releaseCall}.
    public static JsonObject CloseCard(Closable c, int revision) => new()
    {
        ["ok"] = c.Why is null, ["reason"] = c.Why, ["revision"] = revision, ["since"] = c.Since, ["releaseCall"] = c.ReleaseCall,
    };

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
                (SELECT max(x.revision) FROM memory_work_states x WHERE x.memory_id=t AND x.state IS DISTINCT FROM 'review'),0)),
              release_call_needed(t)
            FROM unnest(@t) t
            """);
        cmd.Parameters.AddWithValue("t", tickets.ToArray());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            found[r.GetGuid(0)] = new(r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(2)),
                !r.IsDBNull(3) && r.GetBoolean(3));
        return found;
    }
}
