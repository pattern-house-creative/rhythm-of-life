using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Relationships;
using Npgsql;

namespace Knowledge.Connectors;

// Grill it on an idea (docs/dev/grill.md, An idea; migration 136). A person presses Grill it on an idea in Projects' ideas
// inbox and a T3 session starts in the ideas folder: the T3 project mapped to project-ideas, a plain folder, at its root
// (no worktree: there is no code to keep apart), on the model a lead of project-ideas would get, at the permission mode its
// leads ask for. Its first message is Rhythm's own, not the install's ticket prompt: it points the session at Rhythm's grill
// tool with the idea's id, which hands it the grill's instructions and says to keep the verdict with grill_verdict, so the
// session asks its questions with its question tool and they wait under Needs you on Agent Team. The launch is a grill as a
// ticket's is (114's work_grills, its ticket the idea's id; one at a time; recorded before it is sent, never sent twice), with
// no work item on its action. It needs the grill tool, so memory.grill on (GrillTool). An idea that went ahead is grilled as
// its project, never again as an idea.
//
// A verdict's look-back is answered on the idea's card through the same write: {decision, revision, answer}, kept as the
// ledger's outcome of the verdict's decision (record_memory_outcome), by a person at the app.
public sealed partial class AgentTeam
{
    public const string IdeasProject = "project-ideas";
    public const string IdeaGrillOff = "Grill it on an idea hands the session Rhythm's grill tool, which is off in this install (memory.grill).";
    public const string LookBackAppOnly = "A person answers a look-back from the app.";

    // Whether this install's MCP lists the grill tool and grill_verdict (memory.grill on beside memory.tools): an idea's
    // grill needs both. Set by whoever makes this team from the install's settings.
    public bool GrillTool { get; init; }

    // The first message of an idea's grill session: Rhythm's own words, the idea's id in them.
    public static string IdeaGrillMessage(Guid idea) =>
        $"Grill the idea {idea:D} from Rhythm's ideas inbox. Call Rhythm's grill tool with idea_id {idea:D} and follow the instructions it answers, "
        + "from the first question to the verdict, which you keep with Rhythm's grill_verdict tool once the person has decided. Ask the person each "
        + "question with your question tool, so it waits for them under Needs you on Agent Team. This folder is a plain ideas folder: change no file in it.";

    // ---- where an idea's grill starts ----

    // The ideas folder: the project project-ideas of the idea's own (its project when it is in it, else the one of the idea's
    // subject, else the household's), and the T3 project mapped to it on the T3 that dispatches it; or why not.
    async Task<(Guid? Project, GrillPlace Place)> IdeaPlace(string subject, Guid? project, string? slug, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        Guid? ideas = slug == IdeasProject ? project : null;
        if (ideas is null)
        {
            await using var cmd = source.CreateCommand("""
                SELECT p.id FROM memory_projects p WHERE p.slug=@slug AND (p.subject_id=@s OR p.subject_id='household')
                ORDER BY p.subject_id=@s DESC LIMIT 1
                """);
            cmd.Parameters.AddWithValue("slug", IdeasProject); cmd.Parameters.AddWithValue("s", subject);
            ideas = await cmd.ExecuteScalarAsync(ct) as Guid?;
        }
        if (ideas is not { } p)
            return (null, new(null, null, null, $"Grill starts in the ideas folder: the T3 project mapped to {IdeasProject}, and there is no project {IdeasProject} yet. Make it, then map a plain folder to it in Settings → Connections."));
        return (p, await Place(p, IdeasProject, readable, ct, prompted: false));
    }

    // Each idea's grill for the memories feed (idea.grill): {ok, reason, session}, in the words the write is refused with,
    // as a ticket's (Grilling). ideas: memories that are ideas the reader reads.
    public async Task<IReadOnlyDictionary<Guid, JsonObject>> IdeaGrilling(Guid principal, IReadOnlySet<string>? readable, IReadOnlyCollection<Guid> ideas,
        CancellationToken ct)
    {
        var found = new Dictionary<Guid, JsonObject>();
        if (ideas.Count == 0) return found;
        var person = await AppLogin(source, principal, ct);
        var rows = new List<(Guid Id, string Subject, Guid? Project, string? Slug, string? Refused)>();
        await using (var cmd = source.CreateCommand("""
            SELECT m.id,m.subject_id,m.project_id,p.slug,idea_grill_refusal(m.id) FROM memories m LEFT JOIN memory_projects p ON p.id=m.project_id
            WHERE m.id=ANY(@t)
            """))
        {
            cmd.Parameters.AddWithValue("t", ideas.ToArray());
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                rows.Add((r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4)));
        }
        var grills = await Grills([.. rows.Select(x => x.Id)], ct);
        var places = new Dictionary<string, (Guid? Project, GrillPlace Place)>();
        var picks = new Dictionary<Guid, string?>();
        var connections = new Dictionary<Guid, Connection?>();
        static JsonObject Card(string? reason, JsonObject? session = null) => new() { ["ok"] = reason is null && session is null, ["reason"] = reason, ["session"] = session };
        foreach (var (id, subject, project, slug, refused) in rows)
        {
            if (grills.GetValueOrDefault(id) is { Live: true } live)
            {
                if (!connections.TryGetValue(live.Connection, out var lc)) connections[live.Connection] = lc = await new ConnectorStore(source).Connection(live.Connection, ct);
                found[id] = Card(person ? live.About("idea") : GrillAppOnly, Session(live, lc));
                continue;
            }
            if (!person) { found[id] = Card(GrillAppOnly); continue; }
            if (!GrillTool) { found[id] = Card(IdeaGrillOff); continue; }
            if (refused is not null) { found[id] = Card(refused); continue; }
            var key = slug == IdeasProject && project is { } own ? own.ToString("D") : subject;
            if (!places.TryGetValue(key, out var at)) places[key] = at = await IdeaPlace(subject, project, slug, readable, ct);
            if (at.Place.Reason is not null) { found[id] = Card(at.Place.Reason); continue; }
            var p = at.Project!.Value;
            if (!picks.TryGetValue(p, out var why)) picks[p] = why = (await GrillModel(at.Place.Connection!, p, ct, write: false)).Reason;
            found[id] = Card(why);
        }
        return found;
    }

    // ---- the writes ----

    // {idea, request, retry?}: start a grill of the idea, or answer with the one starting or running; as a ticket's.
    async Task<JsonObject> GrillIdea(Guid principal, Guid? dashboard, int? version, string name, JsonElement change, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        DashboardWriter.Only(change, "idea", "request", "retry");
        var idea = Id(change, "idea", "the idea");
        var request = Guid.TryParse(DashboardWriter.Text(change, "request", 36), out var rq) && rq != Guid.Empty ? rq
            : throw new DashboardWriteRefused("request is this action's own id (a UUID the page makes once per action), so a second click is the same action.");
        var retry = change.TryGetProperty("retry", out var again) && again.ValueKind == JsonValueKind.True;
        if (!await AppLogin(source, principal, ct)) throw new DashboardWriteRefused(GrillAppOnly);
        string content, scope, subject;
        Guid? project;
        string? slug, refused;
        await using (var cmd = Command($"""
            SELECT m.content,m.scope,m.subject_id,m.project_id,p.slug,idea_grill_refusal(m.id) FROM memories m
            LEFT JOIN memory_projects p ON p.id=m.project_id WHERE m.id=@idea AND {Visible}
            """, readable))
        {
            cmd.Parameters.AddWithValue("idea", idea);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new DashboardWriteRefused("That idea isn't here.");
            (content, scope, subject, project, slug, refused) = (r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3),
                r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5));
        }
        var title = $"Grill: {(scope == "private" ? "a private idea" : FirstLine(content.TrimStart('#', ' '), T3Runtime.MaxTitle))}";
        if (title.Length > T3Runtime.MaxTitle) title = title[..(T3Runtime.MaxTitle - 1)] + "…";

        var recorded = await runtime.Agents.Action(request, ct);
        var mine = recorded is null ? null : await GrillOf(request, idea, ct);
        if (recorded is not null && (mine is null || recorded.Principal != principal))
            throw new DashboardWriteRefused("That request id belongs to another action.");
        if (recorded is not null && !(retry && recorded.State == AgentAction.Unknown)) return await Answered(recorded, idea, null, ct, idea: true);

        await using var hold = await GrillLock(idea, ct);
        if (hold is null) return Done("grill", AgentAction.Requested, "A grill session is starting on this idea.", new JsonObject { ["idea"] = idea.ToString("D") });
        if (!GrillTool) throw new DashboardWriteRefused(IdeaGrillOff);
        if (refused is not null) throw new DashboardWriteRefused(refused);
        if (recorded is null && (await Grills([idea], ct)).GetValueOrDefault(idea) is { Live: true } live)
        {
            var lc = await new ConnectorStore(source).Connection(live.Connection, ct);
            return Done("grill", "unchanged", live.About("idea"), new JsonObject
            {
                ["idea"] = idea.ToString("D"), ["request"] = live.Request.ToString("D"), ["thread"] = live.Thread,
                ["link"] = live.Thread is not null && lc is not null ? T3Runtime.DeepLink(lc, live.Thread) : null,
            });
        }
        var (ideas, place) = await IdeaPlace(subject, project, slug, readable, ct);
        if (place.Reason is not null) throw new DashboardWriteRefused(place.Reason);
        var connection = place.Connection!;
        PickedTarget target;
        string? mode;
        if (mine is not null)
        {
            var t = mine.Target;
            target = new((string)t["name"]!, (string)t["instance"]!, (string?)t["driver"], (string)t["model"]!, (string?)t["effort"], (string?)t["option"], (string?)t["poolRevision"]);
            mode = mine.Mode;
        }
        else
        {
            var (picked, chosen, why) = await GrillModel(connection, ideas!.Value, ct);
            target = picked ?? throw new DashboardWriteRefused(why!);
            mode = chosen;
        }
        if (T3Runtime.HeldLaunch(connection, mode) is { } held) throw new DashboardWriteRefused(held);
        await CheckGrillTarget(connection,ideas!.Value,target,ct);
        AgentAction action;
        try
        {
            // At the folder's root, as check 4 found T3 launches in a plain folder (a worktree there is refused).
            action = await runtime.LaunchWork(principal, dashboard, version, name, connection, place.Project!, title, IdeaGrillMessage(idea), null, request, retry,
                target.Selection(), mode, null, readable, (a, token) => BeginGrill(a, idea, target, mode, null, token, idea: true), ct);
        }
        catch (ConnectorRefused e) { throw new DashboardWriteRefused(e.Message); }
        return await Answered(action, idea, (connection, target), ct, idea: true);
    }

    // {decision, revision, answer}: the person's answer to a verdict's look-back, kept as its decision's outcome. A go is
    // answered right (it worked out), wrong (it did not) or unknown (not yet: asked again later); a park or a drop right
    // (leaving it was right) or unknown; test first only unknown, as the test's result is taken by grilling the idea again.
    async Task<JsonObject> LookBack(Guid principal, JsonElement change, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        DashboardWriter.Only(change, "decision", "revision", "answer");
        var decision = Id(change, "decision", "the verdict's decision");
        var revision = Revision(change, "verdict's decision");
        var answer = DashboardWriter.Text(change, "answer", 10) ?? throw new DashboardWriteRefused("answer is right, wrong or unknown.");
        if (!await AppLogin(source, principal, ct)) throw new DashboardWriteRefused(LookBackAppOnly);
        Guid idea;
        string decided;
        bool settled;
        await using (var cmd = Command($"""
            SELECT v.idea,v.decided,v.settled_by IS NOT NULL FROM grill_verdicts v JOIN memories m ON m.id=v.decision WHERE v.decision=@d AND {Visible}
            """, readable))
        {
            cmd.Parameters.AddWithValue("d", decision);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new DashboardWriteRefused("That verdict isn't here.");
            (idea, decided, settled) = (r.GetGuid(0), r.GetString(1), r.GetBoolean(2));
        }
        if (settled) throw new DashboardWriteRefused("A newer verdict on this idea settled that one: its look-back is over.");
        string[] allowed = decided switch { "go" => ["right", "wrong", "unknown"], "test_first" => ["unknown"], _ => ["right", "unknown"] };
        if (!allowed.Contains(answer))
            throw new DashboardWriteRefused(decided switch
            {
                "go" => "A go's look-back is answered right, wrong or unknown (not yet).",
                "test_first" => "A test's look-back is answered by grilling the idea again (Grill it), or unknown (not yet).",
                _ => "A parked or dropped idea's look-back is answered by grilling it again (Grill it), right (leave it) or unknown (not yet).",
            });
        MemoryOutcome kept;
        try { kept = await new MemoryStore(source).RecordOutcome(principal, decision, answer, revision, new MemoryCall("app"), ct); }
        catch (MemoryRefused e) { throw new DashboardWriteRefused(e.Message); }
        var zone = await new MemoryStore(source).InstallZone(ct);
        var summary = answer switch
        {
            "right" when decided == "go" => "Kept: going ahead worked out. It counts toward the grill's record.",
            "right" => "Kept: leaving it was right. The idea stays as it is.",
            "wrong" => "Kept: going ahead did not work out. It counts toward the grill's record.",
            _ => kept.ReviewAt is { } at ? $"Kept: not yet. It asks again on {GrillText.Day(at, zone)}." : "Kept: not yet, and it won't ask again.",
        };
        return Done("grill", "confirmed", summary, new JsonObject
        {
            ["decision"] = decision.ToString("D"), ["idea"] = idea.ToString("D"), ["answer"] = answer, ["revision"] = kept.Write.Revision,
            ["reviewAt"] = kept.ReviewAt?.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture),
        });
    }
}
