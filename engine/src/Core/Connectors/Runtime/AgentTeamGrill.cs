using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Relationships;
using Npgsql;
using NpgsqlTypes;

namespace Knowledge.Connectors;

// Projects' Grill it (docs/dev/agent-team.md, Projects; migration 114): a person starts a T3 session on a ticket no agent
// works and nobody approved for dispatch, whose first message is the prompt the install keeps for the ticket's T3 (dispatch_settings.grill_prompt, set on
// the host with rhythm dispatch configure --grill-prompt) with the ticket's id where it says {ticket}. The page sends only
// the ticket and a request id; never the prompt. The session starts through Agent Team's own launch path (one action in
// agent_actions under the page's request id, recorded before it is sent, never sent twice, the ticket its work item so the
// sessions feed shows the session on it), in the T3 project mapped to the ticket's project, on the model a lead of that
// project would get (the pool's first target with usage its lead pin allows) at the permission mode its leads ask for. It
// asks its questions with its question tool, so T3 holds them and Agent Team shows them under Needs you with the ticket.
// One grill per ticket at a time: a second press while one is starting or running answers with that session. The
// memories feed gives each card in Backlog or Ready whether Grill is offered or why not (Grilling), in the words the
// write is refused with; the projects feed says whether Grill is set up on the install at all (GrillSetUp).
public sealed partial class AgentTeam
{
    public const string GrillCommand = "rhythm dispatch configure --grill-prompt \"<text with {ticket}>\"";
    // Only the app's login starts a grill (a person at the page): the write refuses any other first, and the feeds say so.
    public const string GrillAppOnly = "A person starts a grill session from the app.";
    // How long a confirmed grill launch whose session Rhythm has not listed yet counts as starting.
    static readonly TimeSpan GrillSeenWithin = TimeSpan.FromMinutes(10);

    // Whether Grill is set up on this install (the projects feed's grill): a T3 with dispatch settings holds a prompt; else
    // the reason and the command that sets it up (naming the T3 when the install has none, or more than one). Given its
    // reader, the projects feed's answer is not ok for a login other than the app's, in the words the write refuses it with.
    public static async Task<JsonObject> GrillSetUp(NpgsqlDataSource source, bool sessions, CancellationToken ct, Guid? reader = null)
    {
        static JsonObject Answer(string? reason) => new() { ["ok"] = reason is null, ["reason"] = reason };
        if (!sessions) return Answer("Grill starts a T3 session, and agent sessions are off in this install.");
        if (reader is { } p && !await AppLogin(source, p, ct)) return Answer(GrillAppOnly);
        await using var cmd = source.CreateCommand("SELECT count(*),count(*) FILTER (WHERE grill_prompt IS NOT NULL) FROM dispatch_settings");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        var (t3s, set) = (r.GetInt64(0), r.GetInt64(1));
        return set > 0 ? Answer(null)
            : Answer($"Grill isn't set up on this install: {(t3s == 1 ? GrillCommand : GrillCommand.Replace("--grill-prompt", "--connection <T3 connection id> --grill-prompt", StringComparison.Ordinal))}");
    }

    static async Task<bool> AppLogin(NpgsqlDataSource source, Guid principal, CancellationToken ct)
    {
        await using var who = source.CreateCommand("SELECT principal_has_role(@p,ARRAY['app'])");
        who.Parameters.AddWithValue("p", principal);
        return await who.ExecuteScalarAsync(ct) is true;
    }

    // ---- where a ticket's grill starts ----

    // A project's grill: the T3 that dispatches it (dispatch_connection_of), its prompt, the one T3 project mapped to it; or
    // why not, in the words a card shows and the write is refused with.
    sealed record GrillPlace(Connection? Connection, string? Project, string? Prompt, string? Reason);

    async Task<GrillPlace> Place(Guid project, string slug, IReadOnlySet<string>? readable, CancellationToken ct, bool prompted = true)
    {
        Guid? id;
        await using (var cmd = source.CreateCommand("SELECT dispatch_connection_of(@p)"))
        {
            cmd.Parameters.AddWithValue("p", project);
            id = await cmd.ExecuteScalarAsync(ct) as Guid?;
        }
        if (id is not { } connection)
            return new(null, null, null, $"Grill starts in the T3 project mapped to {slug}, and no T3 that dispatches maps it: map it in Settings → Connections.");
        var prompt = (await new DispatchStore(source).Settings(connection, ct))?.GrillPrompt;
        if (!prompted) prompt ??= "";
        if (prompt is null)
            return new(null, null, null, $"Grill isn't set up for this project's T3: {GrillCommand.Replace("--grill-prompt", $"--connection {connection:D} --grill-prompt", StringComparison.Ordinal)}");
        var c = await new ConnectorStore(source).Connection(connection, ct);
        if (c is null || !c.Live || !T3Runtime.Is(c)) return new(null, null, null, "This project's T3 is disconnected: connect it again in Settings → Connections.");
        if (readable is not null && !readable.Contains(c.Subject)) return new(null, null, null, "This project's T3 is not one you can see: its own people start a grill there.");
        var mapped = (c.Settings["projects"] as JsonObject ?? []).Where(p => (string?)p.Value?["collection"] == slug).Select(p => p.Key).ToArray();
        if (mapped.Length != 1) return new(c, null, null, $"More than one T3 project is mapped to {slug}; map one.");
        var launch = T3Runtime.Capabilities(c)["launch"];
        if (launch?["supported"]?.GetValue<bool>() != true) return new(c, mapped[0], null, launch?["reason"]?.GetValue<string>() ?? "This T3 can't launch sessions.");
        if (c.HealthState is not ("ok" or "unchecked")) return new(c, mapped[0], null, $"T3 can't be used now ({c.HealthState}).");
        return new(c, mapped[0], prompt, null);
    }

    // The model a grill session runs on: the one a lead of the project would get now (its lead pin, then the pool's order,
    // the first target with usage), and the permission mode its leads ask for; or why none can run.
    async Task<(PickedTarget? Target, string Mode, string? Reason)> GrillModel(Connection c, Guid project, CancellationToken ct, bool write = true)
    {
        var models = new ModelStore(source);
        var (pool, offer) = await models.Pool(runtime, c, ct, write);
        pool = AccountRouting.Scope(pool, offer, project, "lead");
        var pick = ModelPool.Pick(pool, offer, await models.Limits(c.Id, ct), "lead", await models.LeadPin(project, ct), Now);
        var (mode, _) = await new DispatchStore(source).Mode(project, ct);
        // At its leads' Full access, a sign-in below it can't launch it: the card says why and nothing is sent.
        if (T3Runtime.HeldLaunch(c, mode) is { } held) return (null, mode, held);
        if (pick.Target is { } target) return (target, mode, null);
        var why = pick.Until is { } until
            ? $"Every model a lead of this project may use is out of usage until {ModelPool.Clock(until, runtime.Zone, Now)}: Grill waits for one."
            : $"No model can run a grill session now ({pick.Reason}).";
        return (null, mode, why.Length <= 300 ? why : why[..299] + "…");
    }

    async Task CheckGrillTarget(Connection connection, Guid project, PickedTarget target, CancellationToken ct)
    {
        var models = new ModelStore(source);
        var (pool,offer) = await models.Pool(runtime,connection,ct,write:false);
        if (pool.Routing is null) return;
        var policy = AccountRouting.Scope(pool,offer,project,"lead");
        var pick = ModelPool.Pick(policy,offer,await models.Limits(connection.Id,ct),"lead",null,Now);
        if (pick.Target is not { } allowed || allowed.Instance != target.Instance || allowed.Model != target.Model || allowed.Effort != target.Effort)
            throw new DashboardWriteRefused("The grill launch target changed. Recheck the project's Lead row. " + pick.Reason);
    }

    // ---- a ticket's grill now ----

    // The newest grill of a ticket and whether it is live: its launch still open (starting, or unknown when T3's answer was
    // lost), or confirmed with its session still running or holding a question, or not yet listed by Rhythm.
    // Phase: starting, running or unknown while it is live; null once it is not.
    sealed record GrillNow(Guid Ticket, Guid Request, string State, string? Thread, Guid Connection, JsonObject Target, string? Mode, string? Phase,
        JsonObject? Workspace = null)
    {
        public bool Live => Phase is not null;
        public string Words => About("ticket");
        public string About(string what) => Phase switch
        {
            "running" => $"A grill session is running on this {what}: its questions show under Needs you on Agent Team.",
            "unknown" => $"T3's answer to this {what}'s grill was lost: Rhythm checks the session within a few minutes and never starts it twice.",
            _ => $"A grill session is starting on this {what}.",
        };
    }

    async Task<Dictionary<Guid, GrillNow>> Grills(IReadOnlyCollection<Guid> tickets, CancellationToken ct)
    {
        var found = new Dictionary<Guid, GrillNow>();
        if (tickets.Count == 0) return found;
        await using var cmd = source.CreateCommand("""
            SELECT DISTINCT ON (g.ticket) g.ticket,g.request,a.state,a.receipt->>'threadId',a.connection_id,g.target::text,g.runtime_mode,
              t.thread_id IS NOT NULL,t.gone_at IS NULL AND NOT coalesce(t.archived,false),t.status,coalesce(a.confirmed_at,a.created_at)
            FROM work_grills g JOIN agent_actions a ON a.id=g.request
            LEFT JOIN agent_threads t ON t.connection_id=a.connection_id AND t.thread_id=a.receipt->>'threadId'
            WHERE g.ticket=ANY(@t) ORDER BY g.ticket,g.created_at DESC
            """);
        cmd.Parameters.AddWithValue("t", tickets.ToArray());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var (state, thread, connection) = (r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetGuid(4));
            var (seen, listed, status, at) = (r.GetBoolean(7), r.GetBoolean(8), r.IsDBNull(9) ? null : r.GetString(9), r.GetFieldValue<DateTimeOffset>(10));
            var phase = state switch
            {
                AgentAction.Requested or AgentAction.Queued => "starting",
                AgentAction.Unknown => "unknown",
                AgentAction.Confirmed when thread is not null && !seen && Now - at < GrillSeenWithin => "starting",
                AgentAction.Confirmed when thread is not null && seen && listed && (status is "preparing" or "queued" or "starting" or "running" or "waiting"
                    || runtime.Holding(connection, thread)) => "running",
                _ => null,
            };
            found[r.GetGuid(0)] = new(r.GetGuid(0), r.GetGuid(1), state, thread, connection, JsonNode.Parse(r.GetString(5))!.AsObject(),
                r.IsDBNull(6) ? null : r.GetString(6), phase);
        }
        return found;
    }

    // A launch for the ticket that is no grill and is still open (a person's launch from Agent Team): never started twice.
    async Task<Dictionary<Guid, string>> OpenLaunches(IReadOnlyCollection<Guid> tickets, CancellationToken ct)
    {
        var found = new Dictionary<Guid, string>();
        if (tickets.Count == 0) return found;
        await using var cmd = source.CreateCommand("""
            SELECT DISTINCT ON (a.work_id) a.work_id,a.state FROM agent_actions a
            WHERE a.verb='launch' AND a.work_id=ANY(@t) AND a.state IN ('requested','queued','unknown')
              AND NOT EXISTS(SELECT 1 FROM work_grills g WHERE g.request=a.id)
            ORDER BY a.work_id,a.created_at
            """);
        cmd.Parameters.AddWithValue("t", tickets.ToArray());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) found[r.GetGuid(0)] = $"A launch for this ticket is still {r.GetString(1)}; it is never started twice.";
        return found;
    }

    static JsonObject? Session(GrillNow? g, Connection? c) => g is not { Live: true } ? null : new JsonObject
    {
        ["state"] = g.Phase, ["request"] = g.Request.ToString("D"), ["thread"] = g.Thread,
        ["link"] = g.Thread is not null && c is not null ? T3Runtime.DeepLink(c, g.Thread) : null,
    };

    // Each ticket's grill for the memories feed (work.grill), for the tickets in Backlog or Ready the reader reads: {ok,
    // reason, session}. ok: Grill it starts a session now. Not ok: reason says why, in the words the write is refused with;
    // or a grill of it is starting or running (session: {state starting, running or unknown, request, thread, link}), and
    // reason says so. A reader other than the app's login (an AI client's) is never ok: reason is the write's refusal of
    // it, and a live grill's session is still given. Empty while Grill isn't set up on the install (the projects feed's
    // grill says why).
    public async Task<IReadOnlyDictionary<Guid, JsonObject>> Grilling(Guid principal, IReadOnlySet<string>? readable, IReadOnlyCollection<Guid> tickets,
        CancellationToken ct)
    {
        var found = new Dictionary<Guid, JsonObject>();
        if (tickets.Count == 0 || !(bool)(await GrillSetUp(source, true, ct))["ok"]!) return found;
        var person = await AppLogin(source, principal, ct);
        var rows = new List<(Guid Id, Guid? Project, string? Slug, string? Refused)>();
        await using (var cmd = source.CreateCommand("""
            SELECT m.id,m.project_id,p.slug,work_grill_refusal(m.id) FROM memories m JOIN memory_work w ON w.memory_id=m.id
            LEFT JOIN memory_projects p ON p.id=m.project_id WHERE m.id=ANY(@t) AND w.state IN ('backlog','ready')
            """))
        {
            cmd.Parameters.AddWithValue("t", tickets.ToArray());
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                rows.Add((r.GetGuid(0), r.IsDBNull(1) ? null : r.GetGuid(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3)));
        }
        var ids = rows.Select(x => x.Id).ToArray();
        var grills = await Grills(ids, ct);
        var launches = await OpenLaunches(ids, ct);
        var places = new Dictionary<Guid, GrillPlace>();
        var picks = new Dictionary<Guid, string?>();
        var connections = new Dictionary<Guid, Connection?>();
        static JsonObject Card(string? reason, JsonObject? session = null) => new() { ["ok"] = reason is null && session is null, ["reason"] = reason, ["session"] = session };
        foreach (var (id, project, slug, refused) in rows)
        {
            // A live grill first: the card shows the session running, whatever else changed on the ticket meanwhile.
            if (grills.GetValueOrDefault(id) is { Live: true } live)
            {
                if (!connections.TryGetValue(live.Connection, out var lc)) connections[live.Connection] = lc = await new ConnectorStore(source).Connection(live.Connection, ct);
                found[id] = Card(person ? live.Words : GrillAppOnly, Session(live, lc));
                continue;
            }
            if (!person) { found[id] = Card(GrillAppOnly); continue; }
            if (refused is not null) { found[id] = Card(refused); continue; }
            if (launches.TryGetValue(id, out var open)) { found[id] = Card(open); continue; }
            if (project is not { } p || slug is null) { found[id] = Card("Grill starts in the T3 project mapped to the ticket's project, and this ticket has none."); continue; }
            if (!places.TryGetValue(p, out var place)) places[p] = place = await Place(p, slug, readable, ct);
            if (place.Reason is not null) { found[id] = Card(place.Reason); continue; }
            if (!picks.TryGetValue(p, out var why)) picks[p] = why = (await GrillModel(place.Connection!, p, ct, write: false)).Reason;
            found[id] = Card(why);
        }
        return found;
    }

    // ---- the write ----

    // {work, request, retry?}: start a grill of the ticket, or answer with the one starting or running. request is the
    // action's own id (made once per press by the page); retry true sends again a launch whose answer was lost, under the
    // same request id and sign-in, as it was sent.
    async Task<JsonObject> Grill(Guid principal, Guid? dashboard, int? version, string name, JsonElement change, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        if (change.ValueKind == JsonValueKind.Object && change.TryGetProperty("idea", out _))
            return await GrillIdea(principal, dashboard, version, name, change, readable, ct);
        if (change.ValueKind == JsonValueKind.Object && change.TryGetProperty("decision", out _)) return await LookBack(principal, change, readable, ct);
        DashboardWriter.Only(change, "work", "request", "retry");
        var work = Id(change, "work", "the work item");
        var request = Guid.TryParse(DashboardWriter.Text(change, "request", 36), out var rq) && rq != Guid.Empty ? rq
            : throw new DashboardWriteRefused("request is this action's own id (a UUID the page makes once per action), so a second click is the same action.");
        var retry = change.TryGetProperty("retry", out var again) && again.ValueKind == JsonValueKind.True;
        if (!await AppLogin(source, principal, ct)) throw new DashboardWriteRefused(GrillAppOnly);
        string content, scope, slug;
        Guid? project;
        string? refused;
        await using (var cmd = Command($"""
            SELECT m.content,m.scope,m.project_id,p.slug,work_grill_refusal(m.id) FROM memories m JOIN memory_work w ON w.memory_id=m.id
            LEFT JOIN memory_projects p ON p.id=m.project_id WHERE m.id=@work AND {Visible}
            """, readable))
        {
            cmd.Parameters.AddWithValue("work", work);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new DashboardWriteRefused("That work item isn't here.");
            (content, scope, project, slug, refused) = (r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.IsDBNull(3) ? "" : r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4));
        }
        var title = $"Grill: {(scope == "private" ? "a private ticket" : FirstLine(content, T3Runtime.MaxTitle))}";
        if (title.Length > T3Runtime.MaxTitle) title = title[..(T3Runtime.MaxTitle - 1)] + "…";

        // The same request again (a second click, the page after a restart): answered from its record, unless it is a retry
        // of one whose answer was lost.
        var recorded = await runtime.Agents.Action(request, ct);
        var mine = recorded is null ? null : await GrillOf(request, work, ct);
        if (recorded is not null && (mine is null || recorded.Principal != principal))
            throw new DashboardWriteRefused("That request id belongs to another action.");
        if (recorded is not null && !(retry && recorded.State == AgentAction.Unknown)) return await Answered(recorded, work, null, ct);

        await using var hold = await GrillLock(work, ct);
        if (hold is null) return Done("grill", AgentAction.Requested, "A grill session is starting on this ticket.", new JsonObject { ["work"] = work.ToString("D") });
        // No prompt on the install: the projects feed's own words, as its page shows them in place of every card's Grill.
        if ((string?)(await GrillSetUp(source, true, ct))["reason"] is { } notSetUp) throw new DashboardWriteRefused(notSetUp);
        if (refused is not null) throw new DashboardWriteRefused(refused);
        if (recorded is null && (await Grills([work], ct)).GetValueOrDefault(work) is { Live: true } live)
        {
            var c = await new ConnectorStore(source).Connection(live.Connection, ct);
            return Done("grill", "unchanged", live.Words, new JsonObject
            {
                ["work"] = work.ToString("D"), ["request"] = live.Request.ToString("D"), ["thread"] = live.Thread,
                ["link"] = live.Thread is not null && c is not null ? T3Runtime.DeepLink(c, live.Thread) : null,
            });
        }
        if (recorded is null && (await OpenLaunches([work], ct)).TryGetValue(work, out var open)) throw new DashboardWriteRefused(open);
        if (project is not { } p) throw new DashboardWriteRefused("Grill starts in the T3 project mapped to the ticket's project, and this ticket has none.");
        var place = await Place(p, slug, readable, ct);
        if (place.Reason is not null) throw new DashboardWriteRefused(place.Reason);
        var connection = place.Connection!;
        PickedTarget target;
        string? mode;
        JsonObject? workspace;
        if (mine is not null)
        {
            // A retry is sent on the target, mode and worktree it was first sent with.
            var t = mine.Target;
            target = new((string)t["name"]!, (string)t["instance"]!, (string?)t["driver"], (string)t["model"]!, (string?)t["effort"], (string?)t["option"], (string?)t["poolRevision"]);
            mode = mine.Mode;
            workspace = mine.Workspace;
        }
        else
        {
            var (picked, chosen, why) = await GrillModel(connection, p, ct);
            target = picked ?? throw new DashboardWriteRefused(why!);
            mode = chosen;
            workspace = await GrillWorktree(connection.Id, p, ct);
        }
        if (T3Runtime.HeldLaunch(connection, mode) is { } held) throw new DashboardWriteRefused(held);
        await CheckGrillTarget(connection,p,target,ct);
        var message = place.Prompt!.Replace("{ticket}", work.ToString("D"), StringComparison.Ordinal);
        AgentAction action;
        try
        {
            action = await runtime.LaunchWork(principal, dashboard, version, name, connection, place.Project!, title, message, work, request, retry, target.Selection(), mode,
                workspace, readable, (a, token) => BeginGrill(a, work, target, mode, workspace, token), ct);
        }
        catch (ConnectorRefused e) { throw new DashboardWriteRefused(e.Message); }
        return await Answered(action, work, (connection, target), ct);
    }

    // The worktree a grill session runs in: a new one T3 makes from the base this project's newest lead works from, else from
    // the project checkout's HEAD, so nothing the session does touches the owner's uncommitted work in that checkout.
    async Task<JsonObject> GrillWorktree(Guid connection, Guid project, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT base_ref,from_origin FROM dispatch_leads WHERE connection_id=@c AND project_id=@p AND base_ref IS NOT NULL
            ORDER BY created_at DESC LIMIT 1
            """);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("p", project);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct)
            ? new JsonObject { ["type"] = "worktree", ["baseRef"] = r.GetString(0), ["startFromOrigin"] = r.GetBoolean(1) }
            : new JsonObject { ["type"] = "worktree", ["baseRef"] = "HEAD", ["startFromOrigin"] = false };
    }

    // The grill and its launch action, recorded in one step with the ticket locked (a Good to go or a claim waits on that
    // lock, as its row names the ticket), and work_grill_refusal read again once the lock is held, in a statement of its own
    // so it sees what committed while the lock was awaited: a Good to go or a claim that landed while the person pressed
    // Grill it refuses the grill, and nothing is recorded. Never an action without its grill, so a launch left open by a
    // crash between the two can't block every later grill of the ticket. The lock is work_grill_hold's (migration 115): a
    // row lock needs UPDATE rights, which the engine's own login has on no memory table.
    async Task<bool> BeginGrill(AgentAction action, Guid work, PickedTarget target, string? mode, JsonObject? workspace, CancellationToken ct, bool idea = false)
    {
        await using var c = await source.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await using (var hold = new NpgsqlCommand("SELECT work_grill_hold(@t)", c, tx))
        {
            hold.Parameters.AddWithValue("t", work);
            await hold.ExecuteScalarAsync(ct);
        }
        string? refused;
        await using (var check = new NpgsqlCommand(idea ? "SELECT idea_grill_refusal(@t)" : "SELECT work_grill_refusal(@t)", c, tx))
        {
            check.Parameters.AddWithValue("t", work);
            refused = await check.ExecuteScalarAsync(ct) as string;
        }
        if (refused is not null) throw new ConnectorRefused(refused);
        if (!await AgentStore.Begin(action, c, tx, ct)) return false;
        await using (var keep = new NpgsqlCommand("INSERT INTO work_grills(request,ticket,target,runtime_mode,workspace) VALUES(@r,@t,@g::jsonb,@m,@w::jsonb)", c, tx))
        {
            keep.Parameters.AddWithValue("r", action.Id); keep.Parameters.AddWithValue("t", work);
            keep.Parameters.AddWithValue("g", new JsonObject
            {
                ["name"] = target.Name, ["instance"] = target.Instance, ["driver"] = target.Driver, ["model"] = target.Model, ["effort"] = target.Effort,
                ["option"] = target.Option, ["poolRevision"] = target.PoolRevision,
            }.ToJsonString());
            keep.Parameters.Add(new("m", NpgsqlDbType.Text) { Value = (object?)mode ?? DBNull.Value });
            keep.Parameters.Add(new("w", NpgsqlDbType.Text) { Value = (object?)workspace?.ToJsonString() ?? DBNull.Value });
            await keep.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return true;
    }

    // The grill a request started, read by its request id (one whose launch is no longer live too).
    async Task<GrillNow?> GrillOf(Guid request, Guid work, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT g.ticket,a.state,a.receipt->>'threadId',a.connection_id,g.target::text,g.runtime_mode,g.workspace::text
            FROM work_grills g JOIN agent_actions a ON a.id=g.request WHERE g.request=@r AND g.ticket=@t
            """);
        cmd.Parameters.AddWithValue("r", request); cmd.Parameters.AddWithValue("t", work);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new(r.GetGuid(0), request, r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetGuid(3),
            JsonNode.Parse(r.GetString(4))!.AsObject(), r.IsDBNull(5) ? null : r.GetString(5), null,
            r.IsDBNull(6) ? null : JsonNode.Parse(r.GetString(6))!.AsObject()) : null;
    }

    // A grill launch's outcome in Rhythm's words. T3 refused it, or it failed: refused with T3's reason, and a target whose
    // model options T3 refused is passed over until the pool is saved again (as for a lead's launch).
    async Task<JsonObject> Answered(AgentAction action, Guid work, (Connection Connection, PickedTarget Target)? sent, CancellationToken ct, bool idea = false)
    {
        if (action.State is AgentAction.Refused or AgentAction.Failed)
        {
            if (action.Code == T3Runtime.OptionsRefused && sent is { } s)
            {
                await new ModelStore(source).PassOver(s.Connection.Id, s.Target, ct);
                throw new DashboardWriteRefused($"T3 refused the model options sent by the grill's launch on {s.Target.Name}. Check its option and effort, then save the pool.");
            }
            throw new DashboardWriteRefused(action.Reason ?? "T3 refused the session.");
        }
        var thread = action.Receipt?["threadId"]?.GetValue<string>();
        var c = await new ConnectorStore(source).Connection(action.Connection, ct);
        var summary = action.State switch
        {
            AgentAction.Unknown => "T3's answer was lost: Rhythm checks the session within a few minutes and never starts it twice. Press Grill it again to retry.",
            AgentAction.Confirmed => $"Grill started in T3{(sent is { } on ? $" on {on.Target.Name}" : "")}: its questions show under Needs you on Agent Team.",
            _ => idea ? "A grill session is starting on this idea." : "A grill session is starting on this ticket.",
        };
        return Done("grill", action.State, summary, new JsonObject
        {
            [idea ? "idea" : "work"] = work.ToString("D"), ["request"] = action.Id.ToString("D"), ["thread"] = thread,
            ["link"] = thread is not null && c is not null ? T3Runtime.DeepLink(c, thread) : null,
        });
    }

    // One grill of a ticket at a time: held for the whole write, the launch included; a second press meanwhile is told one
    // is starting.
    async Task<IAsyncDisposable?> GrillLock(Guid ticket, CancellationToken ct)
    {
        var c = await source.OpenConnectionAsync(ct);
        await using (var cmd = new NpgsqlCommand("SELECT pg_try_advisory_lock(hashtextextended('work-grill:'||@t::text,0))", c))
        {
            cmd.Parameters.AddWithValue("t", ticket);
            if (await cmd.ExecuteScalarAsync(ct) is true) return new GrillHeld(c, ticket);
        }
        await c.DisposeAsync();
        return null;
    }

    sealed class GrillHeld(NpgsqlConnection c, Guid ticket) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using var cmd = new NpgsqlCommand("SELECT pg_advisory_unlock(hashtextextended('work-grill:'||@t::text,0))", c);
                cmd.Parameters.AddWithValue("t", ticket);
                await cmd.ExecuteScalarAsync();
            }
            finally { await c.DisposeAsync(); }
        }
    }
}

public sealed partial class T3Runtime
{
    // A person's launch for a ticket, or for an idea with no work item (an idea's Grill it, AgentTeamIdeas.cs), on a model the
    // engine chose (Projects' Grill it, AgentTeamGrill.cs): the session write
    // launch's own path (Act) with a model selection and a permission mode. Recorded in agent_actions under the page's
    // request id before it is sent, with the dashboard that asked and the ticket as its work item (so the sessions feed
    // shows the session on it once T3 confirms it), checked as a launch for a work item is (Eligible), and sent once with
    // that id as T3's clientRequestId, in the worktree given. The same request id again answers from the record; retry
    // sends again one whose answer was lost, only under the sign-in it was sent with and only exactly as it was sent. begin
    // records the action (with what goes with it, in one step) before it is sent: false when it was recorded already.
    internal async Task<AgentAction> LaunchWork(Guid principal, Guid? dashboard, int? version, string name, Connection connection, string project, string title,
        string message, Guid? work, Guid request, bool retry, JsonObject model, string? runtimeMode, JsonObject? workspace, IReadOnlySet<string>? readable,
        Func<AgentAction, CancellationToken, Task<bool>> begin, CancellationToken ct)
    {
        if (runtimeMode is not null && !RuntimeModes.Contains(runtimeMode)) throw new ConnectorRefused("Unknown runtime mode.");
        if (!Is(connection) || !connection.Live) throw new ConnectorRefused("That is not a live T3 connection.");
        if (!(connection.Settings["projects"]?[project]?["collection"] is JsonValue)) throw new ConnectorRefused("That T3 project isn't mapped to a collection here.");
        if (title.Length is 0 or > MaxTitle || title.Contains('\n')) throw new ConnectorRefused($"A session's name is 1-{MaxTitle} characters on one line.");
        if (message.Trim().Length is 0 or > MaxBrief) throw new ConnectorRefused($"A launch's instructions are 1-{MaxBrief} characters.");
        var fingerprint = Hash(JsonSerializer.Serialize(new { verb = "launch", target = project, run = (string?)null, message, title, work,
            model = model.ToJsonString(), runtimeMode, workspace = workspace?.ToJsonString() }));
        // Nothing asking for Full access is sent under a sign-in below it, a retry included (HeldLaunch).
        var held = HeldLaunch(connection, runtimeMode);
        if (await agents.Action(request, ct) is { } existing)
        {
            if (existing.Connection != connection.Id || existing.Verb != "launch" || existing.Target != project || existing.Work != work || existing.Principal != principal)
                throw new ConnectorRefused("That request id belongs to another action.");
            if (!(retry && existing.State == AgentAction.Unknown)) return existing;
            if (existing.Fingerprint != fingerprint)
                throw new ConnectorRefused("The prompt or the session's name changed since this launch was sent, so a retry could start a second session. "
                    + "It stays unknown until Rhythm sees the session in T3.");
            if (existing.SignIn != SignIn(connection))
                throw new ConnectorRefused("Rhythm signed in to T3 again since this was sent, and T3 matches a retried request only within the sign-in "
                    + "it was sent under, so a retry could do it twice. It stays unknown until Rhythm sees the session in T3.");
            if (held is not null) throw new ConnectorRefused(held);
            return await Send(connection, existing, message, title, ct, model, runtimeMode, workspace);
        }
        if (await Eligible(connection, "launch", null, work, readable, Now, ct) is { } reason) throw new ConnectorRefused(reason);
        if (held is not null) throw new ConnectorRefused(held);
        var action = new AgentAction(request, connection.Id, "launch", project, null, work, fingerprint, Hash(message.Trim()), SignIn(connection),
            dashboard, version, name, principal, AgentAction.Requested, null, null, null, 0, Now, null, null, null, null);
        if (!await begin(action, ct)) return (await agents.Action(request, ct))!;
        return await Send(connection, (await agents.Action(request, ct))!, message, title, ct, model, runtimeMode, workspace);
    }
}
