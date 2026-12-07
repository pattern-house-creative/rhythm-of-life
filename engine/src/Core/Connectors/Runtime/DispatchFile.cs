using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace Knowledge.Connectors;

// What dispatch_handoff op file needs from the memory tools: their store (with its check for copies, so a filing is
// scored as a save is) and who calls, as the call that saves the ticket names them. Only the MCP tool makes one.
public sealed record Filer(MemoryStore Memories, Guid Caller, string? Client = null);

// dispatch_handoff op file (docs/dev/dispatch.md, Filing what an agent finds; migration 117): the orchestrator or a lead
// files a real problem it hit while working, with its evidence. The caller is the thread its T3 run proves (Handoff), so a
// worker or an outside session cannot file one. Before anything is saved: close open tickets of the project are named,
// and nothing is filed until the agent names each and says why its problem is different (it appends its evidence to the
// same problem instead; D-211 stands: Rhythm merges nothing on a score); a 4th agent-filed ticket that is not a bug and
// that no person reviewed is refused, naming the 3, and the refusal (its words, the evidence, the project) is kept in
// dispatch's log. The ticket is saved in Backlog with the tag agent-filed and recorded as filed (work_agent_file), where
// a bug of a project that ships on its own is approved on its own: both in the decision's own transaction, so a refusal
// at any step leaves no ticket behind and is recorded like any refused decision, and a retry answers the same.
// Inside an approved goal (migration 134; docs/dev/dispatch.md, Goals) the goal's own lead writes its pieces: goal names
// it and done_line the number of the done-line the piece serves. Such a piece counts toward no limit, is linked to its
// goal and is approved by the goal's Good to go, unless it is tagged owner-decision (it asks the owner) or held. One under
// a goal that names no done_line is filed as today: held to the limit, never approved on its own, and listed under Filed by
// agents for the owner. A done_line the goal does not have is refused, so a slip is put right rather than parked.
public sealed partial class Dispatcher
{
    // A filing's whole choice is at most MaxFiledChoiceChars as sent: T3 shows an activity item of at most 16,000 characters
    // whole (T3Runtime.CalledHandoff reads no truncated one), and a choice sent as JSON text is escaped once more inside
    // T3's pretty-printed record of the call, beside Rhythm's answer, so a longer one could never be confirmed.
    public const int MaxFiledChars = 4000, MaxFiledChoiceChars = 6000, FiledLimit = 3, MaxDiffers = 10, MaxFiledTags = 8, MaxWhyChars = 300;
    public const string AgentFiledTag = "agent-filed", OwnerDecisionTag = "owner-decision";
    public static readonly string[] FiledTypes = ["bug", "feature", "improvement", "task"];

    // The words a filing from anyone but the orchestrator or a lead of the project gets, wherever it is refused.
    public const string NotYoursToFile = "Only the orchestrator or a lead of this project files an agent-filed ticket, from its own T3 thread. "
        + "A worker tells its lead; a person files an ordinary ticket.";

    // A choice of op file too long for T3's record of the call to be read whole, in words that say so; or null.
    public static string? FiledChoiceTooLong(int sent) => sent <= MaxFiledChoiceChars ? null
        : $"A filing is at most {MaxFiledChoiceChars} characters as sent ({sent} here), so T3's record of the call can be read whole: "
          + $"keep the evidence shorter (content at most {MaxFiledChars}). Nothing was filed.";
    static readonly JsonSerializerOptions Sent = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    internal static int SentLength(JsonObject choice) => choice.ToJsonString(Sent).Length;

    // A stand-in fault for tests: "record" makes the step that records a filing refuse after the ticket was saved.
    internal static readonly AsyncLocal<string?> FileFault = new();

    // A refusal whose detail dispatch's log keeps beside its words and the project (Decide): the tickets it names.
    static ConnectorRefused Refusal(string words, JsonObject detail)
    {
        var e = new ConnectorRefused(words);
        e.Data["detail"] = detail.ToJsonString();
        return e;
    }

    // A text of several lines: 1 to max characters, no control character but line ends and tabs.
    static string Words(JsonObject choice, string key, int max)
    {
        if (choice[key] is not JsonValue value || !value.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text)
            || text.Trim().Length > max || text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
            throw new ConnectorRefused($"Supply {key}: 1 to {max} characters.");
        return text.Trim().ReplaceLineEndings("\n");
    }

    // A close ticket the filing names, and why its problem is different from that one.
    sealed record Differs(Guid Ticket, string Why);

    static IReadOnlyList<Differs> DiffersFrom(JsonObject choice)
    {
        if (choice["differs"] is null) return [];
        if (choice["differs"] is not JsonArray { Count: <= MaxDiffers } list)
            throw new ConnectorRefused($"differs is a list of at most {MaxDiffers} {{ticket, why}}: each close ticket and why yours is different.");
        var named = new List<Differs>();
        foreach (var item in list)
        {
            if (item is not JsonObject o || !Guid.TryParse((string?)o["ticket"], out var ticket) || ticket == Guid.Empty)
                throw new ConnectorRefused("Each of differs names a ticket by its id and why yours is different: {ticket, why}.");
            var why = Field(o, "why", MaxWhyChars);
            if (named.All(n => n.Ticket != ticket)) named.Add(new(ticket, why));
        }
        return named;
    }

    static string[] FiledTags(JsonObject choice)
    {
        if (choice["tags"] is null) return [];
        if (choice["tags"] is not JsonArray { Count: <= MaxFiledTags } list || list.Any(t => t is not JsonValue v || !v.TryGetValue<string>(out _)))
            throw new ConnectorRefused($"tags is a list of at most {MaxFiledTags} tags.");
        var tags = list.Select(t => ((string)t!).Trim().ToLowerInvariant()).Where(t => t.Length > 0).Distinct().ToArray();
        if (tags.Any(t => t is "task" or AgentFiledTag || t.StartsWith("model:", StringComparison.Ordinal) || t.StartsWith("model-require:", StringComparison.Ordinal)
            || t.StartsWith("lead-scope:", StringComparison.Ordinal)))
            throw new ConnectorRefused("A filing takes no task tag, no agent-filed tag (Rhythm adds it), no model pin (the owner's) and no lead-scope tag "
                + "(an agent-filed bug goes to this project's lead).");
        return tags;
    }

    static string FirstLine(string? text, int max = 80)
    {
        var line = (text ?? "").Split('\n', 2)[0].Trim();
        return line.Length <= max ? line : line[..(max - 1)] + "…";
    }

    async Task<JsonObject> File(NpgsqlConnection db, Connection connection, DispatchSettings k, Guid projectId, string project, string actor, Guid id,
        JsonObject d, Filer? filer, CancellationToken ct)
    {
        if (filer is null) throw new ConnectorRefused("An agent-filed ticket is filed with dispatch_handoff from a T3 thread: " + NotYoursToFile);
        // Who files: the orchestrator (no lead named) or an open lead of this project, each from its own thread.
        Guid? lead = null;
        if (d["lead"] is null)
        {
            if (k.Orchestrator != actor) throw new ConnectorRefused(NotYoursToFile);
        }
        else
        {
            lead = Id(d, "lead");
            if ((await DispatchStore.Rows(db, """
                SELECT 1 FROM dispatch_leads WHERE id=@l AND connection_id=@c AND project_id=@p AND state<>'closed' AND thread=@t
                """, ct, ("l", lead.Value), ("c", connection.Id), ("p", projectId), ("t", actor))).Count == 0)
                throw new ConnectorRefused(NotYoursToFile);
        }
        var type = Field(d, "work_type", 20).ToLowerInvariant();
        if (!FiledTypes.Contains(type)) throw new ConnectorRefused("work_type is bug, feature, improvement or task.");
        var content = Words(d, "content", MaxFiledChars);
        int? priority = null;
        if (d["priority"] is not null)
            priority = d["priority"] is JsonValue p && p.TryGetValue<int>(out var rank) && rank is >= 1 and <= 4 ? rank
                : throw new ConnectorRefused("priority is 1 (first) to 4 (last).");
        var tags = FiledTags(d);
        var differs = DiffersFrom(d);
        var (goal, line) = await GoalOf(db, projectId, lead, d, ct);
        var subject = (string?)(await DispatchStore.Rows(db, "SELECT subject_id FROM memory_projects WHERE id=@p", ct, ("p", projectId)))[0]!["subject_id"];
        if (subject != RhythmConfig.Household)
            throw new ConnectorRefused("Dispatch works the household's shared tickets: this project is a person's own, so nothing is filed here.");

        if (FiledChoiceTooLong(SentLength(d)) is { } tooLong) throw new ConnectorRefused(tooLong);

        // Close open tickets of the project, as a save would flag them: each must be named in differs with why it differs.
        var check = filer.Memories.Check ?? new DuplicateCheck(null, 1);
        var near = await check.OpenWork(db, projectId, content, ct);
        var unnamed = near.Where(n => n.Id != goal && differs.All(x => x.Ticket != n.Id)).ToArray();
        if (unnamed.Length > 0)
            throw Refusal("Close open tickets in this project: " + string.Join("; ", await Named(db, unnamed.Select(n => n.Id), ct))
                + ". Nothing was filed. If yours is the same problem, append your evidence to that ticket; if it is different, "
                + "file again with differs naming each of them and why yours is different.",
                new JsonObject { ["near"] = new JsonArray([.. unnamed.Select(n => (JsonNode)n.Id.ToString("D"))]) });
        // The limit: agent-filed tickets of the project that are not bugs and that no person reviewed. A goal's piece that
        // names its done-line counts toward none.
        if (type != "bug" && line is null)
        {
            var waiting = (await DispatchStore.Rows(db, "SELECT ticket FROM work_agent_filed_waiting(@p)", ct, ("p", projectId)))
                .Select(r => (Guid)r!["ticket"]!).ToArray();
            if (waiting.Length >= FiledLimit) throw AtLimit(waiting, await Named(db, waiting, ct));
        }

        // The ticket and its record, in the decision's transaction (under dispatch's lock for this T3, so no other filing of
        // the project runs between the checks above and the record): a refusal at either rolls both back.
        var words = differs.Count == 0 ? content
            : content + "\n\n" + string.Join("\n", differs.Select(x => $"Differs from {x.Ticket:D}: {x.Why}"));
        var draft = new MemoryDraft(words, [.. tags, AgentFiledTag], "shared", null, null, null, project, "dispatch");
        (Guid Id, int Revision, bool Held) saved;
        try { saved = await filer.Memories.CreateWorkIn(db, filer.Caller, draft, type, priority, new MemoryCall("mcp", filer.Client, $"dispatch-file:{id:N}"), ct); }
        catch (MemoryRefused e) { throw new ConnectorRefused(e.Message); }
        var ticket = saved.Id;
        var principal = await principals.System(PrincipalName, ct);
        JsonObject filed;
        try
        {
            if (FileFault.Value == "record")
                await DispatchStore.Write(db, "DO $$ BEGIN RAISE EXCEPTION 'A stand-in refusal of the record' USING ERRCODE='22023'; END $$", ct);
            filed = (await DispatchStore.Rows(db, "SELECT work_agent_file(@principal,@t,@d,@c,@by,@l::uuid,@thread,@differs::jsonb,@g::uuid,@line::integer) AS r", ct,
                ("principal", principal), ("t", ticket), ("d", id), ("c", connection.Id), ("by", lead is null ? "orchestrator" : "lead"),
                ("l", lead), ("thread", actor), ("g", goal), ("line", line),
                ("differs", new JsonArray([.. differs.Select(x => (JsonNode)new JsonObject { ["ticket"] = x.Ticket.ToString("D"), ["why"] = x.Why })]).ToJsonString())))[0]!["r"]!.AsObject();
        }
        catch (PostgresException e) when (e.SqlState == "22023")
        {
            // The database refused the record (its limit, or a ticket that is no new filing): the transaction is spent and
            // rolls back with the ticket, so the refusal names the open ids as the hint gives them, without their lines.
            if (e.Hint is { Length: > 0 } hint && e.MessageText.StartsWith("This project has", StringComparison.Ordinal)
                && hint.Split(',').All(x => Guid.TryParse(x, out _)))
            {
                var open = hint.Split(',').Select(Guid.Parse).ToArray();
                throw AtLimit(open, [.. open.Select(x => x.ToString("D"))]);
            }
            throw new ConnectorRefused($"This filing was refused: {e.MessageText}. Nothing was filed.");
        }
        return new()
        {
            ["filed"] = ticket, ["tickets"] = new JsonArray((JsonNode)ticket), ["type"] = type, ["state"] = (string?)filed["state"] ?? MemoryWork.Backlog,
            ["approved"] = (bool?)filed["approved"] == true, ["grant"] = filed["grant"]?.DeepClone(), ["by"] = lead is null ? "orchestrator" : "lead",
            ["lead"] = lead?.ToString("D"), ["hold"] = saved.Held,
            ["differs"] = new JsonArray([.. differs.Select(x => (JsonNode)x.Ticket.ToString("D"))]),
            ["goal"] = goal?.ToString("D"), ["done_line"] = (bool?)filed["doneLine"] == true ? line : null, ["source"] = filed["source"]?.DeepClone(),
            ["asks"] = tags.Contains(OwnerDecisionTag),
        };
    }

    // The goal a filing is written under and the done-line it names (choice goal and done_line): only a lead files under a
    // goal; it must be a goal of this project (a milestone with two to five done-lines) whose Good to go is in force and
    // handed to that lead, and the done-line one it has. No goal: (null, null). The database checks the same again
    // (work_agent_file), under the goal's row lock.
    static async Task<(Guid? Goal, int? Line)> GoalOf(NpgsqlConnection db, Guid projectId, Guid? lead, JsonObject d, CancellationToken ct)
    {
        if (d["goal"] is null)
            return d["done_line"] is null ? (null, null)
                : throw new ConnectorRefused("done_line goes with goal: the goal the piece serves and the number of its done-line.");
        var goal = Id(d, "goal");
        if (lead is null) throw new ConnectorRefused("Only the lead a goal is handed to writes its pieces: name your lead.");
        int? line = null;
        if (d["done_line"] is not null)
            line = d["done_line"] is JsonValue v && v.TryGetValue<int>(out var n) && n is >= 1 and <= 5 ? n
                : throw new ConnectorRefused("done_line is the number of the goal's done-line the piece serves, 1 to 5.");
        var rows = await DispatchStore.Rows(db, """
            SELECT work_goal_item(m.id) AS goal,cardinality(work_done_lines(m.content)) AS lines,w.state,
              (SELECT a.lead FROM work_approvals a WHERE a.ticket=m.id AND a.withdrawn_at IS NULL) AS lead
            FROM memories m JOIN memory_work w ON w.memory_id=m.id WHERE m.id=@g AND m.project_id=@p AND m.hold IS NULL
            """, ct, ("g", goal), ("p", projectId));
        if (rows.Count == 0 || (bool?)rows[0]!["goal"] != true)
            throw new ConnectorRefused("That is no goal of this project (a milestone with two to five done-lines). Nothing was filed.");
        var g = rows[0]!;
        if ((string?)g["state"] is not ("ready" or "active") || g["lead"] is null)
            throw new ConnectorRefused("That goal has no Good to go in force now, or it is in Review or finished. Nothing was filed.");
        if ((Guid)g["lead"]! != lead.Value) throw new ConnectorRefused("Only the lead that goal is handed to writes its pieces. Nothing was filed.");
        var lines = (int)g["lines"]!;
        if (line > lines) throw new ConnectorRefused($"That goal has {lines} done-lines: done_line is one of 1 to {lines}. Nothing was filed.");
        return (goal, line);
    }

    static ConnectorRefused AtLimit(IReadOnlyList<Guid> waiting, IReadOnlyList<string> named) =>
        Refusal($"This project has {waiting.Count} agent-filed tickets waiting for a person's review: {string.Join("; ", named)}. "
            + "Nothing was filed, and dispatch's log keeps your finding. Add it to one of them only when it is the same problem; "
            + "otherwise put it in your report_work receipt, never on an unrelated ticket.",
            new JsonObject { ["limit"] = new JsonArray([.. waiting.Select(t => (JsonNode)t.ToString("D"))]) });

    // Each ticket by its id and its first line, as the refusal names them.
    static async Task<IReadOnlyList<string>> Named(NpgsqlConnection db, IEnumerable<Guid> tickets, CancellationToken ct)
    {
        var ids = tickets.ToArray();
        var rows = await DispatchStore.Rows(db, "SELECT m.id,m.content FROM memories m WHERE m.id=ANY(@ids)", ct, ("ids", ids));
        return [.. ids.Select(t => rows.OfType<JsonObject>().FirstOrDefault(r => (Guid)r["id"]! == t) is { } r
            ? $"{t:D} ({FirstLine((string?)r["content"])})" : t.ToString("D"))];
    }

    // Each of these tickets an agent filed, as Projects' cards and Agent Team show it (work.filed): who filed it (the
    // orchestrator or a lead); approved, whether it was approved on its own when filed (history); auto, whether that
    // approval is the one in force now and not given back by its lead, the only one that waits for a lead without asking
    // the orchestrator; waiting, whether it counts toward its project's limit now; projectWaiting, how many of its project
    // do (from the engine, so a page that shows part of the work still counts them all); when it was filed; and goal and
    // doneLine (migration 134): the goal a lead filed it under, and whether it named one of that goal's done-lines (a piece,
    // which waits under Filed by agents only when it names none). Never the evidence's words, the done-line's or the thread.
    public static async Task<IReadOnlyDictionary<Guid, JsonObject>> Filings(NpgsqlDataSource source, IReadOnlyCollection<Guid> tickets, CancellationToken ct)
    {
        var found = new Dictionary<Guid, JsonObject>();
        if (tickets.Count == 0) return found;
        await using var cmd = source.CreateCommand("""
            SELECT f.ticket,f.filed_by,f.approved,EXISTS(SELECT 1 FROM memories m,work_agent_filed_waiting(m.project_id) x WHERE m.id=f.ticket AND x.ticket=f.ticket),
              to_char(f.filed_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"'),
              EXISTS(SELECT 1 FROM work_approvals a WHERE a.ticket=f.ticket AND a.source='filed' AND a.withdrawn_at IS NULL AND a.given_back_at IS NULL
                AND a.grant_id=work_current_grant(f.ticket)),
              (SELECT count(*) FROM memories m,work_agent_filed_waiting(m.project_id) x WHERE m.id=f.ticket)::integer,
              f.goal,f.serves IS NOT NULL
            FROM work_agent_filings f WHERE f.ticket=ANY(@t)
            """);
        cmd.Parameters.AddWithValue("t", tickets.ToArray());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            found[r.GetGuid(0)] = new()
            {
                ["by"] = r.GetString(1), ["approved"] = r.GetBoolean(2), ["auto"] = r.GetBoolean(5), ["waiting"] = r.GetBoolean(3),
                ["projectWaiting"] = r.GetInt32(6), ["at"] = r.GetString(4),
                ["goal"] = r.IsDBNull(7) ? null : r.GetGuid(7).ToString("D"), ["doneLine"] = r.GetBoolean(8),
            };
        return found;
    }

    // What the answer says of a filing.
    static string FiledWords(JsonObject decision) => ((bool?)decision["approved"] == true, (string?)decision["type"], decision["goal"] is not null,
        decision["done_line"] is not null) switch
    {
        (true, _, true, _) => $"Filed under goal {decision["goal"]} for its done-line {decision["done_line"]} and approved by the goal's Good to go: "
            + $"ticket {decision["filed"]} is Ready, with an approval of its own that names the goal. It comes back to you to hand to a worker, as any approved ticket, "
            + "once the checker's first look at the goal is in (a goal approved before the checker has none): ask for that look with op look (goal, look 1) once you have written every piece.",
        (false, _, true, true) => $"Filed under goal {decision["goal"]} for its done-line {decision["done_line"]}: ticket {decision["filed"]} is in Backlog. "
            + ((bool?)decision["asks"] == true ? "It asks the owner (owner-decision), so it waits for the owner's Good to go while the rest of the goal goes on."
                : "Its words are held for review, so it waits for the owner."),
        (false, _, true, false) => $"Filed under goal {decision["goal"]} but naming none of its done-lines: ticket {decision["filed"]} is not started. "
            + "It waits in Backlog under Filed by agents for the owner's review, held to the limit of 3 like any agent-filed ticket.",
        (true, _, _, _) => $"Filed and approved on its own: bug {decision["filed"]} is Ready for this project's lead, marked agent-filed.",
        (false, "bug", _, _) => $"Filed: bug {decision["filed"]} is in Backlog, marked agent-filed. This project's lead may not merge and deploy without asking, so it waits for the owner's Good to go.",
        _ => $"Filed: ticket {decision["filed"]} is in Backlog, marked agent-filed. It waits for the owner's Good to go.",
    };
}
