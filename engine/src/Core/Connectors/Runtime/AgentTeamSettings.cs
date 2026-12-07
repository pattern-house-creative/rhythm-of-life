using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Knowledge.Relationships;
using Npgsql;

namespace Knowledge.Connectors;

// Agent Team's settings, leads and lanes (docs/dev/agent-team.md, Models, A project, Outside T3): the model pool and its
// usage limits for the T3 dispatch runs on, each project's leads and conflicts, the lanes sessions outside T3 work, each
// project's rules, and the writes that change the pool, a limit and a project's rules. Only Rhythm's own words and titles,
// and only what the reader reads. A page may change the pool and a project's ship rule and lead pin only where the
// operator allowed it on the host (dispatch_page_allowed); a limit needs only the page's Allow edits.
public sealed partial class AgentTeam
{
    const string NoDispatch = "Dispatch is not configured for this T3: rhythm dispatch configure --connection <id> sets it up";
    // How long ahead a person may mark a model out of usage.
    public static readonly TimeSpan LongestMark = TimeSpan.FromDays(14);

    // ---- the Models tab ----

    // The pool in force for the T3 dispatch runs on, in its order, with what T3 lists for each target, every live usage limit,
    // when work waits for usage, whether this reader may change the pool here, and that T3's recent moves: the newest
    // RecentMoves of the timeline's own move rows, read apart from the timeline so its bound never pushes one out
    // (docs/dev/model-pool.md, Agent Team).
    async Task<JsonObject> Models(Guid principal, DispatchSettings? k, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        var now = Now;
        static JsonObject Editable(string? reason) => new() { ["ok"] = reason is null, ["reason"] = reason };
        // None for a T3 this reader doesn't read: only why (it is configured, so not the words for one that isn't).
        if (k is null || !await Sees(k.Connection, readable, ct))
            return new JsonObject
            {
                ["connection"] = null, ["auto"] = true, ["revision"] = null, ["targets"] = new JsonArray(), ["orchestrator"] = null, ["orchestratorOn"] = null,
                ["offer"] = new JsonArray(), ["limits"] = new JsonArray(), ["waitsUntil"] = null, ["waitsUntilText"] = null,
                ["editable"] = Editable(k is null ? NoDispatch : Unseen), ["moves"] = new JsonArray(),
            };
        var store = new ModelStore(source);
        var (pool, offer, _) = await store.KeptPool(k.Connection, ct);
        var limits = await store.Limits(k.Connection, ct);
        string? revision;
        try { revision = ModelPool.Stored(k.ModelPool).Revision is var r && r != "none" ? r : null; }
        catch (FormatException) { revision = null; }
        var targets = new JsonArray();
        foreach (var t in pool.Targets)
        {
            var instance = offer.Known ? offer.Instance(t.Instance) : null;
            var model = instance?.Model(t.Model);
            var limit = ModelPool.LimitOn(limits, t.Instance, t.Model, now);
            targets.Add(new JsonObject
            {
                ["name"] = t.Name, ["instance"] = t.Instance, ["instanceLabel"] = instance?.Label, ["model"] = t.Model, ["modelLabel"] = model?.Label,
                ["effort"] = t.Effort, ["option"] = t.Option, ["efforts"] = new JsonArray([.. (t.Option is null ? model?.Efforts ?? [] : model?.Named(t.Option)?.Values ?? []).Select(e => (JsonNode)e)]),
                ["reserve"] = t.Reserve || pool.ReserveInstances.Contains(t.Instance), ["ownReserve"] = t.Reserve, ["pinOnly"] = t.PinOnly,
                // Whether T3 lists it now; null when this T3 does not say what it runs.
                ["offered"] = offer.Known ? instance is { Usable: true } && model is not null : null,
                ["limit"] = limit is null ? null : new JsonObject
                {
                    ["until"] = T3Runtime.Instant(limit.Until), ["untilText"] = ModelPool.Clock(limit.Until, runtime.Zone, now), ["from"] = limit.UntilFrom,
                    ["observedAt"] = T3Runtime.Instant(limit.ObservedAt), ["observedText"] = ModelPool.Clock(limit.ObservedAt, runtime.Zone, now),
                },
                // T3 refused a launch on it for its options: every pick passes it over until the pool is saved again.
                ["passedOver"] = pool.PassedOver.TryGetValue(t.Name, out var passed)
                    ? new JsonObject { ["at"] = T3Runtime.Instant(passed.At), ["atText"] = ModelPool.Clock(passed.At, runtime.Zone, now), ["why"] = passed.Why } : null,
            });
        }
        // The target the orchestrator runs on: its thread's model as T3 last showed it, else the one its pin picks now.
        string? on = null;
        if (k.Orchestrator is { } thread && await runtime.Agents.Thread(k.Connection, thread, ct) is { } seen)
            on = ModelPool.TargetOf(pool, seen.Provider, seen.Model)?.Name;
        var bootstrap = ModelPool.Pick(AccountRouting.Scope(pool,offer,null,"orchestrator"),offer,limits,"orchestrator",
            Pin.Parse(pool.Orchestrator,bare:true),now);
        on ??= bootstrap.Target?.Name;
        // Work waits for usage when every target a lead or a worker may use is out: the earliest time one comes back.
        DateTimeOffset? waits = null;
        foreach (var role in new[] { "lead", "worker" })
            if (ModelPool.Pick(pool, offer, limits, role, null, now) is { Target: null, Until: { } until } && (waits is null || until < waits)) waits = until;
        return new JsonObject
        {
            ["connection"] = k.Connection.ToString("D"), ["auto"] = pool.Auto, ["revision"] = revision, ["targets"] = targets,
            ["reserveInstances"] = new JsonArray([.. pool.ReserveInstances.Select(i => (JsonNode)i)]),
            ["orchestrator"] = pool.Orchestrator, ["orchestratorOn"] = on, ["routing"] = pool.Routing?.DeepClone(),
            ["bootstrap"] = bootstrap.Target is { } b ? Dispatcher.DelegateTarget(b) : null, ["bootstrapReason"] = bootstrap.Reason,
            ["offer"] = new JsonArray([.. (offer.Known ? offer.Instances! : []).Select(i => (JsonNode)new JsonObject
            {
                ["instance"] = i.Id, ["label"] = i.Label, ["family"] = ModelPool.Family(i.Driver), ["usable"] = i.Usable,
                ["models"] = new JsonArray([.. i.Models.Select(m => (JsonNode)new JsonObject
                    { ["id"] = m.Id, ["label"] = m.Label, ["efforts"] = new JsonArray([.. m.Efforts.Select(e => (JsonNode)e)]) })]),
            })]),
            ["limits"] = new JsonArray([.. limits.Where(l => l.Until > now).Select(l => (JsonNode)new JsonObject
            {
                ["target"] = l.Model == "*" ? null : pool.Targets.FirstOrDefault(t => t.Instance == l.Instance && t.Model == l.Model)?.Name,
                ["instance"] = l.Instance, ["instanceLabel"] = offer.Known ? offer.Instance(l.Instance)?.Label : null, ["model"] = l.Model,
                ["until"] = T3Runtime.Instant(l.Until), ["untilText"] = ModelPool.Clock(l.Until, runtime.Zone, now), ["from"] = l.UntilFrom, ["setBy"] = l.SetBy,
                ["observedAt"] = T3Runtime.Instant(l.ObservedAt), ["observedText"] = ModelPool.Clock(l.ObservedAt, runtime.Zone, now),
            })]),
            ["moves"] = new JsonArray([.. (await Moves(readable, (await new ConnectorStore(source).Connections(ct))
                .Where(c => readable is null || readable.Contains(c.Subject)).ToDictionary(c => c.Id), k.Connection, RecentMoves, ct)).Select(m => (JsonNode)m.Item)]),
            ["waitsUntil"] = T3Runtime.Instant(waits), ["waitsUntilText"] = waits is { } w ? ModelPool.Clock(w, runtime.Zone, now) : null,
            ["editable"] = Editable(await new DispatchStore(source).PageAllowed(principal, k.Connection, ct)),
        };
    }

    // ---- a project's leads and conflicts ----

    // Each project the reader reads with an open lead or an approval waiting: its leads (the project lead first, each with
    // the lead it answers to, its first ticket, the target it runs on and whether it waits), its conflicts of the last seven
    // days (Rhythm's words only, never a reason) and the approvals that wait for a lead or a model.
    async Task<JsonArray> Leadership(IReadOnlySet<string>? readable, CancellationToken ct)
    {
        var projects = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        JsonObject Of(string slug) => projects.TryGetValue(slug, out var p) ? p
            : projects[slug] = new JsonObject { ["project"] = slug, ["leads"] = new JsonArray(), ["escalations"] = new JsonArray(), ["waiting"] = new JsonArray() };
        var pools = new Dictionary<Guid, Pool>();
        async Task<Pool> PoolOf(Guid connection) => pools.TryGetValue(connection, out var p) ? p : pools[connection] = (await new ModelStore(source).KeptPool(connection, ct)).Pool;
        // The rows are read and the reader closed (its connection back in the pool) before each lead's pool is read. Closed once:
        // Npgsql reuses one reader per pooled connection, so a second close after the pool reads could close another read's
        // reader on that connection and hand the connection out twice.
        var rows = new List<(string Slug, Guid Connection, string? Provider, string? Model, JsonObject Lead)>();
        await using (var leads = Command($"""
            SELECT l.id,l.thread,l.title,l.project_lead,l.reports_to,l.state,l.waiting_until,
              CASE WHEN t.observed_at>now()-interval '5 minutes' THEN t.asks_owner_since END,p.slug,l.connection_id,t.provider,t.model,
              w.id,w.subject_id,w.content,(SELECT count(*) FROM work_approvals a WHERE a.lead=l.id AND a.withdrawn_at IS NULL)
            FROM dispatch_leads l JOIN memory_projects p ON p.id=l.project_id
            LEFT JOIN agent_threads t ON t.connection_id=l.connection_id AND t.thread_id=l.thread
            LEFT JOIN LATERAL (SELECT m.id,m.subject_id,m.content FROM work_approvals a JOIN memories m ON m.id=a.ticket
              WHERE a.lead=l.id AND a.withdrawn_at IS NULL AND {Visible} ORDER BY a.handed_at,a.ticket LIMIT 1) w ON true
            WHERE l.state<>'closed' AND (@all OR p.subject_id=ANY(@subjects))
            ORDER BY p.slug,l.project_lead DESC,l.created_at
            """, readable))
        await using (var r = await leads.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
            {
                var held = r.GetString(5) == DispatchLead.Held;
                rows.Add((r.GetString(8), r.GetGuid(9), r.IsDBNull(10) ? null : r.GetString(10), r.IsDBNull(11) ? null : r.GetString(11), new JsonObject
                {
                    ["id"] = r.GetGuid(0).ToString("D"), ["thread"] = r.IsDBNull(1) ? null : r.GetString(1), ["title"] = r.GetString(2),
                    ["projectLead"] = r.GetBoolean(3), ["reportsTo"] = r.IsDBNull(4) ? null : r.GetGuid(4).ToString("D"), ["state"] = r.GetString(5),
                    ["held"] = held, ["heldWhy"] = held ? "waits for a person" : null,
                    ["waitingUntil"] = r.IsDBNull(6) ? null : T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(6)),
                    ["asksOwner"] = !r.IsDBNull(7), ["asksOwnerSince"] = r.IsDBNull(7) ? null : T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(7)),
                    ["ticket"] = r.IsDBNull(12) ? null : new JsonObject
                        { ["work"] = r.GetGuid(12).ToString("D"), ["graphId"] = Star(r.GetString(13), r.GetGuid(12)), ["title"] = FirstLine(r.GetString(14)) },
                    ["tickets"] = r.GetInt64(15),
                }));
            }
        }
        foreach (var (slug, connection, provider, model, lead) in rows)
        {
            lead["target"] = provider is null ? null : ModelPool.TargetOf(await PoolOf(connection), provider, model)?.Name;
            Of(slug)["leads"]!.AsArray().Add(lead);
        }
        await using (var escalations = Command("""
            SELECT d.decision,d.at,d.choice->>'about',d.choice->>'lead',d.result->>'other',d.result->>'recipient',d.detail->>'project',
              (SELECT title FROM dispatch_leads WHERE id::text=d.choice->>'lead'),(SELECT title FROM dispatch_leads WHERE id::text=d.result->>'other'),
              s.at,CASE WHEN s.actor=(SELECT k.orchestrator FROM dispatch_settings k WHERE k.connection_id=d.connection_id) THEN 'orchestrator' ELSE 'project_lead' END,
              (SELECT count(*) FROM dispatch_log x WHERE x.kind='notice' AND x.event='settled' AND x.key LIKE 'settled:'||d.decision::text||':%' AND x.told_at IS NOT NULL),
              n.event,n.closed_at IS NOT NULL
            FROM dispatch_log d JOIN connector_connections c ON c.id=d.connection_id AND (@all OR c.subject_id=ANY(@subjects))
            LEFT JOIN LATERAL (SELECT s.at,s.actor FROM dispatch_log s WHERE s.kind='decision' AND s.event='settle' AND s.choice->>'escalation'=d.decision::text
              ORDER BY s.at LIMIT 1) s ON true
            LEFT JOIN LATERAL (SELECT n.event,n.closed_at FROM dispatch_log n WHERE n.kind='notice' AND n.key='escalation:'||d.decision::text LIMIT 1) n ON true
            WHERE d.kind='decision' AND d.event='escalate' AND d.at>now()-interval '7 days' AND d.detail->>'project' IS NOT NULL
            ORDER BY d.at DESC LIMIT 60
            """, readable))
        await using (var r = await escalations.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
            {
                var (about, recipient, notice) = (r.IsDBNull(2) ? "conflict" : r.GetString(2), r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(12) ? null : r.GetString(12));
                var settled = !r.IsDBNull(9);
                var state = settled ? "settled" : !r.IsDBNull(13) && r.GetBoolean(13) ? "closed" : "open";
                // Where it went, in Rhythm's words.
                var with = about == "release" ? "Release step: with the orchestrator"
                    : about == "owner" ? "for you to decide in its thread"
                    : notice == "lead_unavailable" ? "the project lead was unavailable: with the orchestrator to replace it"
                    : recipient is "project_lead" or "self" ? "with the project lead"
                    : "across projects: with the orchestrator";
                Of(r.GetString(6))["escalations"]!.AsArray().Add(new JsonObject
                {
                    ["id"] = r.GetGuid(0).ToString("D"), ["at"] = T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(1)), ["about"] = about,
                    ["from"] = r.IsDBNull(3) ? null : r.GetString(3), ["fromTitle"] = r.IsDBNull(7) ? null : r.GetString(7),
                    ["other"] = r.IsDBNull(4) ? null : r.GetString(4), ["otherTitle"] = r.IsDBNull(8) ? null : r.GetString(8),
                    ["recipient"] = recipient, ["with"] = with, ["state"] = state,
                    ["settledAt"] = settled ? T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(9)) : null, ["settledBy"] = settled ? r.GetString(10) : null,
                    ["told"] = r.GetInt64(11),
                });
            }
        await using (var waiting = Command($"""
            SELECT p.slug,m.id,m.subject_id,m.content,a.given_at,a.waiting_until,a.lead IS NULL,a.waiting IS NOT NULL
            FROM work_approvals a JOIN memories m ON m.id=a.ticket AND m.project_id=a.project_id JOIN memory_work w ON w.memory_id=a.ticket
            JOIN memory_projects p ON p.id=a.project_id
            WHERE a.withdrawn_at IS NULL AND (a.lead IS NULL OR a.waiting IS NOT NULL) AND w.state NOT IN ('done','cancelled') AND {Visible}
            ORDER BY p.slug,a.given_at,a.ticket LIMIT 200
            """, readable))
        await using (var r = await waiting.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                Of(r.GetString(0))["waiting"]!.AsArray().Add(new JsonObject
                {
                    ["work"] = r.GetGuid(1).ToString("D"), ["graphId"] = Star(r.GetString(2), r.GetGuid(1)), ["title"] = FirstLine(r.GetString(3)),
                    ["since"] = T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(4)),
                    ["until"] = r.IsDBNull(5) ? null : T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(5)),
                    ["untilText"] = r.IsDBNull(5) ? null : ModelPool.Clock(r.GetFieldValue<DateTimeOffset>(5), runtime.Zone, Now),
                    ["why"] = r.GetBoolean(7) ? "waits for a model" : "no lead yet",
                });
        // Only the projects the reader reads: an escalation names its project by slug, so it is kept when its project is.
        var mine = new HashSet<string>(StringComparer.Ordinal);
        await using (var readableProjects = Command("SELECT slug FROM memory_projects WHERE (@all OR subject_id=ANY(@subjects))", readable))
        await using (var r = await readableProjects.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) mine.Add(r.GetString(0));
        return new JsonArray([.. projects.Values.Where(p => mine.Contains((string)p["project"]!)
                && (p["leads"]!.AsArray().Count > 0 || p["waiting"]!.AsArray().Count > 0 || p["escalations"]!.AsArray().Count > 0))
            .OrderBy(p => (string)p["project"]!, StringComparer.Ordinal).Select(p => (JsonNode)p)]);
    }

    // ---- outside T3: lanes ----

    // The open lanes dispatch does not work (work_lane_dispatched: no ticket of theirs was handed to a lead), newest first,
    // at most 20: each with its branch and project, its tickets the reader reads (state, and the person's check of outside
    // work on them), the live claims on them that are no dispatched claim and no claim of a session in T3 (a launched one's,
    // or one whose label names one live T3 thread), how many receipts it holds and the last one's time, and each hooked
    // claim that ran out with its ticket Active (docs/dev/agent-team.md, Outside T3).
    async Task<JsonArray> OutsideLanes(IReadOnlySet<string>? readable, CancellationToken ct)
    {
        var lanes = new List<(Guid Id, JsonObject Lane)>();
        await using (var cmd = Command("""
            SELECT l.id,l.branch,p.slug,l.opened_at,(SELECT count(*) FROM work_receipts x WHERE x.lane=l.id AND x.source='agent'),
              (SELECT max(x.written_at) FROM work_receipts x WHERE x.lane=l.id AND x.source='agent')
            FROM work_lanes l JOIN memory_projects p ON p.id=l.project_id
            WHERE l.state='open' AND NOT work_lane_dispatched(l.id) AND (@all OR p.subject_id=ANY(@subjects))
            ORDER BY l.opened_at DESC,l.id LIMIT 20
            """, readable))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                lanes.Add((r.GetGuid(0), new JsonObject
                {
                    ["branch"] = r.GetString(1), ["project"] = r.GetString(2), ["openedAt"] = T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(3)),
                    ["tickets"] = new JsonArray(), ["claims"] = new JsonArray(), ["receipts"] = r.GetInt64(4),
                    ["lastReceiptAt"] = r.IsDBNull(5) ? null : T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(5)), ["ranOut"] = new JsonArray(),
                }));
        foreach (var (id, lane) in lanes)
        {
            await using var tickets = Command($"""
                SELECT m.id,m.subject_id,m.content,w.state,
                  (SELECT CASE WHEN q.answer IS NULL THEN 'open' WHEN q.answer='B' THEN 'notWorking' END FROM work_receipts q
                    WHERE q.source='outside' AND q.kind='check'
                      AND EXISTS(SELECT 1 FROM work_receipts y WHERE y.report=(q.detail->'outside'->>'closing')::uuid AND y.ticket=m.id AND y.kind='closing')
                      AND NOT EXISTS(SELECT 1 FROM work_receipts sp WHERE sp.ticket=q.ticket AND sp.detail->'supersedes' ? q.id::text)
                    ORDER BY q.sequence DESC LIMIT 1),
                  c.label,c.expires_at,c.expires_at>now(),
                  CASE WHEN {RanOut} THEN c.expires_at END,
                  c.label IS NOT NULL AND ({LaunchedInT3} OR c.expires_at>now() AND {ClaimedInT3})
                FROM work_lanes l CROSS JOIN unnest(l.tickets) WITH ORDINALITY x(t,o) JOIN memories m ON m.id=x.t JOIN memory_work w ON w.memory_id=m.id
                LEFT JOIN memory_work_claims c ON c.memory_id=m.id
                WHERE l.id=@lane AND {Visible} ORDER BY x.o
                """, readable);
            tickets.Parameters.AddWithValue("lane", id);
            await using var r = await tickets.ExecuteReaderAsync(ct);
            var inT3 = 0;
            while (await r.ReadAsync(ct))
            {
                var work = r.GetGuid(0).ToString("D");
                lane["tickets"]!.AsArray().Add(new JsonObject
                {
                    ["work"] = work, ["graphId"] = Star(r.GetString(1), r.GetGuid(0)), ["title"] = FirstLine(r.GetString(2)), ["state"] = r.GetString(3),
                    ["check"] = r.IsDBNull(4) ? null : r.GetString(4),
                    ["claimedUntil"] = !r.IsDBNull(7) && r.GetBoolean(7) ? T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(6)) : null,
                });
                // A claim of a session Agent Team launched, or a live one whose label names one live T3 thread, is that T3
                // session's, not outside T3 (LaunchedInT3 and ClaimedInT3, as Outside).
                if (r.GetBoolean(9)) { inT3++; continue; }
                if (!r.IsDBNull(5) && !r.IsDBNull(7) && r.GetBoolean(7) && !r.GetString(5).StartsWith("T3 dispatch/", StringComparison.Ordinal))
                {
                    var (session, agent) = Who(r.GetString(5));
                    lane["claims"]!.AsArray().Add(new JsonObject
                    {
                        ["work"] = work, ["label"] = r.GetString(5), ["session"] = session, ["agent"] = agent, ["hooked"] = Hooked(r.GetString(5)),
                        ["until"] = T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(6)),
                    });
                }
                if (!r.IsDBNull(8)) lane["ranOut"]!.AsArray().Add(new JsonObject { ["work"] = work, ["at"] = T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(8)) });
            }
            // A lane left with no claim to list, live or ran out, because its claims are those of sessions in T3 is those
            // sessions' lane: it is not listed while their threads are.
            if (inT3 > 0 && lane["claims"]!.AsArray().Count == 0 && lane["ranOut"]!.AsArray().Count == 0) lane["hidden"] = true;
        }
        return new JsonArray([.. lanes.Where(l => l.Lane["hidden"] is null).Select(l => (JsonNode)l.Lane)]);
    }

    // ---- a project's rules ----

    // Each project's rules on the T3 that keeps them (else the one dispatch runs on): its ship rule, the types approved in
    // advance, its leads' pin and permission mode, the pool's targets a pin may name, and whether this reader may change
    // the ship rule and the pin here (auto-approval and the permission mode are the host's).
    internal async Task AddRules(JsonArray projects, Guid principal, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        var store = new DispatchStore(source);
        var all = await store.AllSettings(ct);
        var pools = new Dictionary<Guid, IReadOnlyList<string>>();
        var allowed = new Dictionary<Guid, string?>();
        var catalogs = new Dictionary<Guid, JsonObject>();
        foreach (var p in projects.OfType<JsonObject>())
        {
            var slug = (string)p["slug"]!;
            var (id, keeper, resting) = await RulesHome(source, slug, all, readable, ct);
            var rules = id is { } pid && keeper is not null ? keeper.ProjectRules[pid.ToString("D")] as JsonObject : null;
            string? reason;
            IReadOnlyList<string> targets = [];
            if (resting is not null) reason = resting;
            else if (keeper is null) reason = NoDispatch;
            // The T3 that keeps its rules is one this reader reads, as for the pool and a limit (Settings).
            else if (!await Sees(keeper.Connection, readable, ct)) reason = Unseen;
            else
            {
                if (!allowed.TryGetValue(keeper.Connection, out reason)) allowed[keeper.Connection] = reason = await store.PageAllowed(principal, keeper.Connection, ct);
                // Only the T3 that dispatches the project takes its rules from a page (dispatch_page_project).
                reason ??= await store.PageProject(id!.Value, keeper.Connection, ct);
                if (!pools.TryGetValue(keeper.Connection, out targets!))
                {
                    var (pool, offer, _) = await new ModelStore(source).KeptPool(keeper.Connection, ct);
                    pools[keeper.Connection] = targets = [.. pool.Targets.Select(t => t.Name)];
                    if (pool.Routing is not null) catalogs[keeper.Connection] = new JsonObject
                    {
                        ["pools"] = pool.Routing["pools"]?.DeepClone(), ["defaultPool"] = pool.Routing["defaultPool"]?.DeepClone(),
                        ["revision"] = pool.Revision, ["accounts"] = offer.Json()["providers"]?.DeepClone()
                    };
                }
            }
            JsonNode? DisplayRole(string role)
            {
                if (resting is not null || reason == Unseen) return null;
                if (rules?[role+"Route"] is JsonObject row) return row.DeepClone();
                return (string?)rules?[role] is { } pin ? new JsonObject { ["source"]="legacy", ["mode"]="auto", ["legacyPin"]=pin } : AccountRouting.DefaultRow();
            }
            p["rules"] = new JsonObject
            {
                ["ship"] = (bool?)rules?["ship"] == true,
                ["autoApprove"] = new JsonArray([.. (rules?["autoApprove"] as JsonArray ?? []).Select(t => (JsonNode?)t?.DeepClone())]),
                ["lead"] = (string?)rules?["lead"], ["worker"] = (string?)rules?["worker"], ["mode"] = (string?)rules?["mode"],
                ["editable"] = new JsonObject { ["ok"] = reason is null, ["reason"] = reason },
                ["targets"] = new JsonArray([.. targets.Select(t => (JsonNode)t)]),
                ["routing"] = keeper is not null && resting is null && reason != Unseen ? catalogs.GetValueOrDefault(keeper.Connection)?.DeepClone() : null,
                ["leadRoute"] = DisplayRole("lead"),
                ["workerRoute"] = DisplayRole("worker"),
            };
        }
    }

    // The project a slug names for this reader (an active one first, the household's before the reader's own) and the T3
    // that keeps its rules: the one whose rules name it, else the one that dispatches it, else the only T3 with dispatch
    // settings (null when there is none or several). A project held for review or archived changes no rule from a page,
    // and Resting says why in words true of it.
    internal static async Task<(Guid? Project, DispatchSettings? Keeper, string? Resting)> RulesHome(NpgsqlDataSource source, string slug, IReadOnlyList<DispatchSettings> all,
        IReadOnlySet<string>? readable, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT id,held,status FROM memory_projects WHERE slug=@slug AND (@all OR subject_id=ANY(@subjects))
            ORDER BY (status='active' AND NOT held) DESC,(subject_id='household') DESC,created_at LIMIT 1
            """);
        cmd.Parameters.AddWithValue("all", readable is null);
        cmd.Parameters.AddWithValue("subjects", (readable ?? new HashSet<string>()).ToArray());
        cmd.Parameters.AddWithValue("slug", slug);
        Guid id; string? resting;
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) return (null, null, null);
            id = r.GetGuid(0);
            resting = r.GetBoolean(1) ? HeldProject : r.GetString(2) != "active" ? ArchivedProject : null;
        }
        var home = await new DispatchStore(source).ConnectionOf(id, ct);
        var keeper = all.FirstOrDefault(k => k.ProjectRules.ContainsKey(id.ToString("D"))) ?? all.FirstOrDefault(k => k.Connection == home)
            ?? (all.Count == 1 ? all[0] : null);
        return (id, keeper, resting);
    }

    public const string Unseen = "This T3 is not one you can see: its own people change it.";
    public const string HeldProject = "This project is held for review: its rules change here once a person releases it.";
    public const string ArchivedProject = "This project is archived: its rules change here once it is restored.";

    // Whether this reader reads the T3 (its connection's owner), as every page write about a T3 asks.
    async Task<bool> Sees(Guid connection, IReadOnlySet<string>? readable, CancellationToken ct) =>
        readable is null || await new ConnectorStore(source).Connection(connection, ct) is { } owner && readable.Contains(owner.Subject);

    // ---- the writes: pool, limit, rules ----

    // The T3 a write names ({connection}), else the only T3 with dispatch settings; refused for a T3 the reader does not read.
    async Task<DispatchSettings> Settings(JsonElement change, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        Guid? named = DashboardWriter.Text(change, "connection", 36) is { } c ? Guid.TryParse(c, out var id) ? id
            : throw new DashboardWriteRefused("connection is the T3 connection's id.") : null;
        DispatchSettings k;
        try { k = await new DispatchStore(source).Only(named, ct); }
        catch (ConnectorRefused e) { throw new DashboardWriteRefused(e.Message); }
        if (!await Sees(k.Connection, readable, ct)) throw new DashboardWriteRefused(Unseen);
        return k;
    }

    public const string StalePool = "The pool changed since this page read it. Reload, then try again.";

    // The model pool, saved from the Models tab ({connection?, revision, pool}): pool is exactly what rhythm dispatch pool
    // set reads (ModelPool.Parse), checked against what T3 lists as pool set checks it, and revision the saved pool's
    // savedAt as the page read it (null when none was saved). Only where page settings allow it.
    async Task<JsonObject> Pool(Guid principal, JsonElement change, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        DashboardWriter.Only(change, "connection", "revision", "pool", "search");
        var k = await Settings(change, readable, ct);
        if (await new DispatchStore(source).PageAllowed(principal, k.Connection, ct) is { } reason) throw new DashboardWriteRefused(reason);
        if (DashboardWriter.Text(change,"search",120) is { } query && !string.IsNullOrWhiteSpace(query))
        {
            if (await new ConnectorStore(source).Connection(k.Connection,ct) is not { Live:true } live)
                throw new DashboardWriteRefused("The T3 connection is unavailable.");
            try { await runtime.DiscoverModels(live,query,ct); }
            catch (ConnectorRefused e) { throw new DashboardWriteRefused(e.Message); }
            return Done("pool","confirmed","Connected model catalog refreshed.");
        }
        if (!change.TryGetProperty("revision", out var rev) || rev.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            throw new DashboardWriteRefused("revision is the pool's revision this page read (models.revision), or null when none was saved.");
        var expected = rev.ValueKind == JsonValueKind.String ? rev.GetString() : null;
        if (!change.TryGetProperty("pool", out var given) || given.ValueKind != JsonValueKind.Object)
            throw new DashboardWriteRefused("pool is the pool as rhythm dispatch pool set reads it: {targets, reserveInstances, orchestrator}.");
        if (given.TryGetProperty("pools",out _))
        {
            try { await new ModelStore(source).SaveRouting(principal,k.Connection,null,null,JsonNode.Parse(given.GetRawText())!.AsObject(),expected,true,ct); }
            catch (ConnectorRefused e) { throw new DashboardWriteRefused(e.Message); }
            return Done("pool","confirmed","Account pools and orchestrator saved.");
        }
        IReadOnlyList<PoolTarget> targets; IReadOnlyList<string> reserve; string? orchestrator;
        try { (targets, reserve, orchestrator) = ModelPool.Parse(given.GetRawText()); }
        catch (FormatException e) { throw new DashboardWriteRefused($"Nothing was saved: {e.Message}"); }
        var models = new ModelStore(source);
        var (kept, offer, _) = await models.KeptPool(k.Connection, ct);
        IReadOnlyList<string> warnings;
        var listed = targets.Count > 0;
        try { (targets, warnings) = ModelPool.Check(listed ? targets : kept.Targets, orchestrator, offer); }
        catch (FormatException e) { throw new DashboardWriteRefused($"Nothing was saved: {e.Message}"); }
        try { await models.SavePool(principal, k.Connection, listed ? targets : null, reserve, orchestrator, ct, by: "page", expected: (true, expected)); }
        catch (ConnectorRefused e) { throw new DashboardWriteRefused(e.Message); }
        var (saved, _, _) = await models.KeptPool(k.Connection, ct);
        var last = saved.Targets.Where(t => t.Reserve || saved.ReserveInstances.Contains(t.Instance)).Select(t => t.Name).ToArray();
        var summary = $"Pool saved: {saved.Targets.Count} target{(saved.Targets.Count == 1 ? "" : "s")}"
            + (last.Length > 0 ? $", {string.Join(" and ", last)} kept for last." : ".")
            + string.Concat(warnings.Select(w => " " + w));
        return Done("pool", "confirmed", summary, new JsonObject
        {
            ["connection"] = k.Connection.ToString("D"), ["revision"] = ModelPool.Stored(await models.Column(k.Connection, ct)).Revision,
            ["warnings"] = new JsonArray([.. warnings.Select(w => (JsonNode)w)]),
        });
    }

    [GeneratedRegex(@"(Z|[+-]\d{2}:\d{2})$")] private static partial Regex WithOffset();

    // A usage limit marked or cleared from the Models tab ({connection?, target | instance and model, until | clear: true}):
    // target is the pool's (clearing it ends its instance's whole-instance limit too), instance and model as T3 lists them
    // (model * for every model of the instance); until a time with its offset, in the future and at most 14 days away.
    async Task<JsonObject> Limit(Guid principal, JsonElement change, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        DashboardWriter.Only(change, "connection", "target", "instance", "model", "until", "clear");
        var k = await Settings(change, readable, ct);
        var models = new ModelStore(source);
        var (pool, _, _) = await models.KeptPool(k.Connection, ct);
        string instance, name; IReadOnlyList<string> keys;
        if (DashboardWriter.Text(change, "target", 40) is { } named)
        {
            var t = pool.Targets.FirstOrDefault(x => x.Name == named)
                ?? throw new DashboardWriteRefused($"target is one of the pool's targets: {string.Join(", ", pool.Targets.Select(x => x.Name))}.");
            (instance, keys, name) = (t.Instance, [t.Model, "*"], t.Name);
        }
        else
        {
            instance = DashboardWriter.Text(change, "instance", 80) is { } i && ModelPool.InstancePattern().IsMatch(i) ? i
                : throw new DashboardWriteRefused("Name a target of the pool, or instance and model as T3 lists them.");
            var model = DashboardWriter.Text(change, "model", 120) is { } m && (m == "*" || ModelPool.ModelPattern().IsMatch(m)) ? m
                : throw new DashboardWriteRefused("model is a model id as T3 lists it, or * for every model of the instance.");
            (keys, name) = ([model], $"{instance}:{model}");
        }
        var clear = change.TryGetProperty("clear", out var c) && c.ValueKind == JsonValueKind.True;
        var untilText = DashboardWriter.Text(change, "until", 40);
        if (clear == (untilText is not null))
            throw new DashboardWriteRefused("Give until (when it is out until, with its offset, such as 2026-12-01T15:00+01:00) or clear: true.");
        if (clear)
        {
            var ended = await models.ClearLimit(k.Connection, instance, keys, principal, ct);
            return Done("limit", ended > 0 ? "confirmed" : "unchanged", ended > 0 ? $"{name}'s limit cleared." : $"{name} has no limit to clear.",
                new JsonObject { ["connection"] = k.Connection.ToString("D"), ["target"] = name });
        }
        if (!WithOffset().IsMatch(untilText!) || !DateTimeOffset.TryParse(untilText, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var until))
            throw new DashboardWriteRefused("until is a time with its offset, such as 2026-12-01T15:00+01:00.");
        var now = Now;
        if (until <= now) throw new DashboardWriteRefused("until is in the future.");
        if (until > now + LongestMark) throw new DashboardWriteRefused("until is at most 14 days away.");
        var set = await models.Limit(k.Connection, instance, keys[0], null, until.ToUniversalTime(), "owner", 0, null, null, "owner", principal, ct);
        return Done("limit", "confirmed", $"{name} marked out until {ModelPool.Clock(set, runtime.Zone, now)}.",
            new JsonObject { ["connection"] = k.Connection.ToString("D"), ["target"] = name, ["until"] = T3Runtime.Instant(set) });
    }

    // A project's ship rule, its leads' pin or its workers' pin, from a page ({project, ship?, lead?, worker?}):
    // dispatch_set_rules as an app login, which takes them only where page settings allow it, and never auto-approval or
    // the permission mode. lead and worker are each model:<target> (falls back), model-require:<target> (only it, and
    // waits), or "" for the pool's order.
    async Task<JsonObject> Rules(Guid principal, JsonElement change, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        DashboardWriter.Only(change, "project", "ship", "lead", "worker", "role", "policy", "revision");
        var slug = DashboardWriter.Text(change, "project", 64) is { } s && Regex.IsMatch(s, "^[a-z0-9][a-z0-9-]{0,63}$") ? s
            : throw new DashboardWriteRefused("project is the project's slug, as the feed gives it.");
        bool? ship = change.TryGetProperty("ship", out var sh) ? sh.ValueKind switch
        {
            JsonValueKind.True => true, JsonValueKind.False => false,
            _ => throw new DashboardWriteRefused("ship is true or false."),
        } : null;
        string? PinText(string name) => change.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString()
            : throw new DashboardWriteRefused($"{name} is model:<target>, model-require:<target>, or \"\" for the pool's order.") : null;
        var lead = PinText("lead");
        var worker = PinText("worker");
        if (ship is null && lead is null && worker is null && !change.TryGetProperty("policy",out _)) throw new DashboardWriteRefused("Change ship, lead or worker.");
        var store = new DispatchStore(source);
        var (project, keeper, resting) = await RulesHome(source, slug, await store.AllSettings(ct), readable, ct);
        if (project is null) throw new DashboardWriteRefused("That project isn't here.");
        if (resting is not null) throw new DashboardWriteRefused(resting);
        if (keeper is null) throw new DashboardWriteRefused(NoDispatch);
        if (!await Sees(keeper.Connection, readable, ct)) throw new DashboardWriteRefused(Unseen);
        if (change.TryGetProperty("policy",out var policy))
        {
            if (policy.ValueKind != JsonValueKind.Object || ship is not null || lead is not null || worker is not null)
                throw new DashboardWriteRefused("Save one role at a time.");
            try { await new ModelStore(source).SaveRouting(principal,keeper.Connection,project,DashboardWriter.Text(change,"role",10),
                JsonNode.Parse(policy.GetRawText())!.AsObject(),DashboardWriter.Text(change,"revision",80),true,ct); }
            catch (ConnectorRefused e) { throw new DashboardWriteRefused(e.Message); }
            return Done("rules","confirmed","Role accounts and model saved.");
        }
        if (keeper.ModelPool?["routing"] is not null && (bool?)keeper.ModelPool["legacyImport"] != true && (lead is not null || worker is not null))
            throw new DashboardWriteRefused("Choose accounts and model in the role row.");
        Pool? pool = null;
        async Task<Pin?> Checked(string name, string? text)
        {
            if (text is not { Length: > 0 }) return null;
            var pin = Pin.Parse(text) is { } p && (text.StartsWith(Pin.Prefer, StringComparison.Ordinal) || text.StartsWith(Pin.Requires, StringComparison.Ordinal)) ? p
                : throw new DashboardWriteRefused($"{name} is model:<target>, model-require:<target>, or \"\" for the pool's order.");
            pool ??= (await new ModelStore(source).KeptPool(keeper.Connection, ct)).Pool;
            return ModelPool.Resolve(pool.Targets, pin.Name) is null ? throw new DashboardWriteRefused($"{pin.Name} names no target or family of the pool.") : pin;
        }
        var leadPin = await Checked("lead", lead);
        var workerPin = await Checked("worker", worker);
        await using (var cmd = source.CreateCommand("SELECT dispatch_set_rules(@p,@c,@project,@ship,NULL,@lead,NULL,@worker)"))
        {
            cmd.Parameters.AddWithValue("p", principal); cmd.Parameters.AddWithValue("c", keeper.Connection); cmd.Parameters.AddWithValue("project", project.Value);
            cmd.Parameters.Add(new("ship", NpgsqlTypes.NpgsqlDbType.Boolean) { Value = (object?)ship ?? DBNull.Value });
            cmd.Parameters.Add(new("lead", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)lead ?? DBNull.Value });
            cmd.Parameters.Add(new("worker", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)worker ?? DBNull.Value });
            try { await cmd.ExecuteNonQueryAsync(ct); }
            catch (PostgresException e) { throw new DashboardWriteRefused(e.MessageText); }
        }
        var said = new List<string>();
        if (ship is { } on) said.Add(on ? $"{slug}: its lead may now merge and deploy without asking." : $"{slug}: you merge and deploy; its lead asks you.");
        static string Runs(string slug, string who, Pin? pin) => pin is null ? $"{slug}: its {who} run on the pool's order."
            : pin.Require ? $"{slug}: its {who} run on {pin.Name} only, and wait for it." : $"{slug}: its {who} run on {pin.Name}, falling back.";
        if (lead is not null) said.Add(Runs(slug, "leads", leadPin));
        if (worker is not null) said.Add(Runs(slug, "workers", workerPin) + (workerPin is null ? "" : " A ticket's own pin still comes first."));
        return Done("rules", "confirmed", string.Join(" ", said), new JsonObject { ["project"] = slug });
    }

    // The two switches a grill sets on its owner's go (migration 132; the set_project_rules tool): a project's ship rule and
    // its leads' permission mode, from a chat on a login marked as speaking for its person, on the T3 that keeps the
    // project's rules. Any other AI client's login is refused both, before anything is read; the database refuses it too
    // (dispatch_set_rules). The rules event says by owner_chat, with the client's label.
    public const string NotMarked = "A project's ship rule and permission mode are set on its owner's word, through a login marked as speaking for them, or by the owner on Projects or the engine's host: this login is not marked";

    internal static async Task<(Guid Project, string Slug, JsonObject Rules)> ChatRules(NpgsqlDataSource source, Guid principal, string slug, bool? ship,
        string? mode, string? client, CancellationToken ct)
    {
        await using (var marked = source.CreateCommand("SELECT principal_marked(@p,@client)"))
        {
            marked.Parameters.AddWithValue("p", principal);
            marked.Parameters.Add(new("client", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)client ?? DBNull.Value });
            if (await marked.ExecuteScalarAsync(ct) is not true) throw new MemoryRefused("forbidden", NotMarked);
        }
        if (ship is null && mode is null) throw new MemoryRefused("invalid", "Name ship, mode or both.");
        if (!Regex.IsMatch(slug, "^[a-z0-9][a-z0-9-]{0,63}$")) throw new MemoryRefused("invalid", "project is a project's slug, from list_projects.");
        var readable = await ConnectorStatus.Readable(source, principal, ct);
        var (project, keeper, resting) = await RulesHome(source, slug, await new DispatchStore(source).AllSettings(ct), readable, ct);
        if (project is null) throw new MemoryRefused("invalid", "No project by that slug that you read: list_projects names them.");
        if (resting is not null) throw new MemoryRefused("invalid", resting);
        if (keeper is null) throw new MemoryRefused("invalid", NoDispatch);
        if (readable is not null && (await new ConnectorStore(source).Connection(keeper.Connection, ct) is not { } owner || !readable.Contains(owner.Subject)))
            throw new MemoryRefused("forbidden", Unseen);
        await using var cmd = source.CreateCommand("SELECT dispatch_set_rules(@p,@c,@project,@ship,NULL,NULL,@mode,NULL,@client)::text");
        cmd.Parameters.AddWithValue("p", principal);
        cmd.Parameters.AddWithValue("c", keeper.Connection);
        cmd.Parameters.AddWithValue("project", project.Value);
        cmd.Parameters.Add(new("ship", NpgsqlTypes.NpgsqlDbType.Boolean) { Value = (object?)ship ?? DBNull.Value });
        cmd.Parameters.Add(new("mode", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)mode ?? DBNull.Value });
        cmd.Parameters.Add(new("client", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)client ?? DBNull.Value });
        try
        {
            var answer = JsonNode.Parse((string)(await cmd.ExecuteScalarAsync(ct))!)!.AsObject();
            return (project.Value, slug, answer["rules"]!.AsObject());
        }
        catch (PostgresException e) when (MemoryStore.Refusal(e) is { } refused) { throw refused; }
    }
}
