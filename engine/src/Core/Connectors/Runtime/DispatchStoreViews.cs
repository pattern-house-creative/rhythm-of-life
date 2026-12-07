using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace Knowledge.Connectors;

// What dispatch shows (docs/dev/dispatch.md, Feeds): a ticket's work.dispatch, a T3's summary, a project's queue, and the
// status of a lead a decision named.
public sealed partial class DispatchStore
{
    // Each open dispatched ticket as Projects, Agent Team and the sessions feed show it: its state (waiting for a lead,
    // handed, launching, held, waiting for a model, working, in review, or only tracking an accepted outcome), the grant in
    // force, its lead and worker, the branch of its open lane, who owns the next action (the orchestrator, the lead, the
    // worker, a person, or capacity) and since when. asking: the threads that hold a question for the owner, whose next action is the person's answer.
    // Never a claim's id, never a ticket's words.
    public async Task<IReadOnlyDictionary<Guid, JsonObject>> Views(IReadOnlyCollection<Guid> items, CancellationToken ct,
        IReadOnlySet<(Guid Connection, string Thread)>? asking = null)
    {
        var found = new Dictionary<Guid, JsonObject>();
        if (items.Count == 0) return found;
        var acting = new List<(Guid Item, Guid? Connection, string? Thread)>();
        await using var db = await source.OpenConnectionAsync(ct);
        foreach (var row in (await Rows(db, """
            SELECT a.ticket,a.grant_id,a.lead,to_char(a.handed_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"') AS handed_at,to_char(a.given_at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"') AS given_at,a.waiting,
              to_char(a.waiting_until AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"') AS waiting_until,w.state AS work,l.state AS lead_state,l.thread,l.connection_id,
              l.waiting AS lead_waiting,to_char(l.waiting_until AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"') AS lead_until,l.reason AS lead_reason,
              EXISTS(SELECT 1 FROM memory_work_claims c WHERE c.memory_id=a.ticket AND c.expires_at>now()) AS claimed,
              (SELECT t.thread_id FROM work_lanes x JOIN agent_threads t ON t.connection_id=x.connection_id AND t.thread_id=ANY(x.threads)
                WHERE x.state='open' AND a.ticket=ANY(x.tickets) AND t.thread_id IS DISTINCT FROM l.thread AND dispatch_thread(x.connection_id,t.thread_id)
                ORDER BY t.first_seen_at DESC LIMIT 1) AS worker,
              (SELECT x.branch FROM work_lanes x WHERE x.state='open' AND a.ticket=ANY(x.tickets) ORDER BY x.opened_at DESC LIMIT 1) AS branch
            FROM work_approvals a JOIN memories m ON m.id=a.ticket AND m.project_id=a.project_id JOIN memory_work w ON w.memory_id=a.ticket
            LEFT JOIN dispatch_leads l ON l.id=a.lead
            WHERE a.ticket=ANY(@ids) AND a.withdrawn_at IS NULL AND w.state NOT IN ('done','cancelled')
            """, ct, ("ids", items.ToArray()))).OfType<JsonObject>())
        {
            var item = (Guid)row["ticket"]!;
            var leadState = (string?)row["lead_state"];
            var work = (string)row["work"]!;
            var claimed = (bool?)row["claimed"] == true;
            string state, next;
            string? reason = null, hold = null;
            JsonNode? until = null;
            if (row["lead"] is null || leadState == DispatchLead.Closed) (state, next) = ("waiting", "orchestrator");
            else if (row["waiting"] is not null) (state, next, reason, until) = ("model", "capacity", (string?)row["waiting"], row["waiting_until"]?.DeepClone());
            // A lead whose launch waits for a Full access sign-in (LeadHeldForSignIn): launching, its lead not started, as
            // any launching lead's ticket (next lead), with why in reason. Not next person: the starter pages read that as
            // a lead's question waiting for the person, and no lead session exists yet.
            else if (leadState == DispatchLead.Launching && (string?)row["lead_waiting"] == T3Runtime.FullAccessLaunch)
                (state, next, reason) = ("launching", "lead", T3Runtime.FullAccessLaunch);
            else if (leadState == DispatchLead.Launching && row["lead_waiting"] is not null)
                (state, next, reason, until) = ("model", "capacity", (string?)row["lead_waiting"], row["lead_until"]?.DeepClone());
            else if (leadState == DispatchLead.Launching) (state, next) = ("launching", "lead");
            else if (leadState == DispatchLead.Held) (state, next, hold, reason) = ("held", "person", "ticket", (string?)row["lead_reason"]);
            else if (work == "review") (state, next) = ("review", "lead");
            else if (claimed) (state, next) = ("working", "worker");
            else (state, next) = ("handed", "lead");
            var connection = row["connection_id"] is { } cid ? (Guid?)cid : null;
            acting.Add((item, connection, (string?)row["thread"]));
            acting.Add((item, connection, (string?)row["worker"]));
            found[item] = new JsonObject
            {
                ["state"] = state, ["hold"] = hold, ["reason"] = reason, ["grant"] = row["grant_id"]?.DeepClone(), ["grantActive"] = true,
                ["lead"] = row["thread"]?.DeepClone(), ["leadId"] = row["lead"]?.DeepClone(), ["worker"] = row["worker"]?.DeepClone(), ["next"] = next,
                ["since"] = (row["handed_at"] ?? row["given_at"])?.DeepClone(), ["waitingUntil"] = until, ["branch"] = row["branch"]?.DeepClone(),
            };
        }
        foreach (var row in (await Rows(db, """
            SELECT o.*,to_char(coalesce(o.written_at,m.updated_at) AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"') AS since FROM work_current_outcomes o JOIN memory_work w ON w.memory_id=o.item
            JOIN memories m ON m.id=o.item
            WHERE o.item=ANY(@ids) AND w.state NOT IN ('done','cancelled') AND o.outcome IS NOT NULL
            """, ct, ("ids", items.ToArray()))).OfType<JsonObject>())
        {
            var item = (Guid)row["item"]!;
            acting.Add((item, row["connection_id"] is { } oc ? (Guid)oc : null, (string?)row["thread"]));
            if (!found.TryGetValue(item, out var view))
                found[item] = view = new JsonObject { ["state"] = "tracking", ["grant"] = row["grant_id"]?.DeepClone(), ["grantActive"] = row["grant_id"] is not null,
                    ["hold"] = null, ["reason"] = null, ["lead"] = null, ["leadId"] = null, ["worker"] = null, ["since"] = row["since"]?.DeepClone(), ["waitingUntil"] = null,
                    ["branch"] = null };
            view["lead"] = row["thread"]?.DeepClone();
            view["leadId"] = row["lead"]?.DeepClone();
            view["outcome"] = row["detail"]?.DeepClone();
            view["outcomeId"] = row["outcome"]?.DeepClone();
            view["answer"] = row["answer"]?.DeepClone();
            if (row["detail"] is JsonObject detail)
            {
                view["next"] = (string?)detail["kind"] switch
                {
                    "verified" when (bool?)row["awaiting_closure"] == true => "person",
                    "person" when row["answer"] is null => "person",
                    "team" => (string?)detail["owner"],
                    _ => "lead"
                };
                if (view["hold"] is null && detail["kind"]?.ToString() == "team")
                {
                    var reason = $"{detail["action"]} · {detail["trigger"]} · Check {detail["checkAt"]}";
                    view["reason"] = reason.Length <= 300 ? reason : reason[..299] + "…";
                }
            }
            else if (view["next"] is null) view["next"] = "lead";
        }
        foreach (var view in found.Values)
            foreach (var key in new[] { "outcome", "outcomeId", "answer" }) view.TryAdd(key, null);
        // A lead or worker whose thread waits on a question for the owner: the next action is the person's answer.
        if (asking is { Count: > 0 })
            foreach (var (item, connection, thread) in acting)
                if (connection is { } c && thread is not null && asking.Contains((c, thread)) && found.TryGetValue(item, out var view))
                    view["next"] = "person";
        // Work its lead has not started, or has not been told of, because the lead's thread waits on the owner's answer: the
        // owner's, with why (docs/dev/dispatch.md, Work behind a question).
        foreach (var row in await Rows(db, $"SELECT DISTINCT b.ticket FROM ({BehindOwner}) b WHERE b.ticket=ANY(@ids)", ct,
            [("ids", items.ToArray()), .. AskingArgs(asking)]))
            if (found.TryGetValue((Guid)row!["ticket"]!, out var behind))
            {
                behind["next"] = "person";
                behind["reason"] = WaitsForOwner;
            }
        // A coordination suggestion belongs to the original approval. Only the local reason is exposed,
        // even when the other participant is visible to a different provider account.
        foreach (var row in await Rows(db, """
            SELECT DISTINCT ON (n.ticket) n.ticket,n.summary,n.at,n.told_at AS contacted
            FROM dispatch_log n JOIN work_approvals a ON a.ticket=n.ticket AND a.withdrawn_at IS NULL
              AND a.lead=n.lead AND a.grant_id::text=n.detail->>'grant'
            WHERE n.event='alignment' AND n.kind='notice' AND n.closed_at IS NULL AND n.ticket=ANY(@ids)
            ORDER BY n.ticket,n.id DESC
            """, ct, ("ids", items.ToArray())))
            if (found.TryGetValue((Guid)row!["ticket"]!, out var aligned))
                aligned["coordination"] = new JsonObject { ["reason"] = row["summary"]?.DeepClone(),
                    ["at"] = row["at"]?.DeepClone(), ["contacted"] = row["contacted"]?.DeepClone() };
        // A ticket an agent filed says so (migration 117): agent, or auto while its approval in force is the one it got on its
        // own and its lead has not given it back. Such a one that waits for a lead asks nothing of the orchestrator: the
        // project's next lead takes it. Undone, approved by a person, or given back, it is the orchestrator's as any other.
        foreach (var (item, filed) in await Dispatcher.Filings(source, found.Keys, ct))
        {
            var view = found[item];
            view["filed"] = (bool?)filed["auto"] == true ? "auto" : "agent";
            if ((bool?)filed["auto"] == true && (string?)view["state"] == "waiting" && (string?)view["next"] == "orchestrator")
                (view["next"], view["reason"]) = ("lead", FiledWaits);
        }
        return found;
    }

    // Why an agent-filed bug approved on its own waits, as Projects and Agent Team say it.
    public const string FiledWaits = "Approved on its own: it waits for this project's lead, and no lead is launched for it";

    // Why work waits behind a lead's question for the owner, as Projects, the queue and the inbox say it.
    public const string WaitsForOwner = "Its lead waits for your answer under Needs you";

    // The threads that ask the owner now: the engine's own read when it has one (asking), else what the last pass recorded
    // (agent_threads.asks_owner_since) for a thread observed in the last five minutes, as the operator's commands see it.
    internal const string Asks = """
        (@recorded AND t.asks_owner_since IS NOT NULL AND t.observed_at>now()-interval '5 minutes'
          OR (t.connection_id,t.thread_id) IN (SELECT x.c,x.t FROM unnest(@asking_c::uuid[],@asking_t::text[]) x(c,t)))
        """;

    internal static (string, object?)[] AskingArgs(IReadOnlySet<(Guid Connection, string Thread)>? asking) =>
    [
        ("recorded", asking is null), ("asking_c", asking?.Select(a => a.Connection).ToArray() ?? []), ("asking_t", asking?.Select(a => a.Thread).ToArray() ?? []),
    ];

    // Each ticket that waits behind a lead's question for the owner: handed to a running lead whose thread asks the owner
    // and not started (Ready, no claim, no lane), or still handed to it and named by a notice not yet told to it.
    internal const string BehindOwner = $"""
        SELECT l.connection_id,l.thread,l.id AS lead,l.project_id,a.ticket
        FROM dispatch_leads l JOIN agent_threads t ON t.connection_id=l.connection_id AND t.thread_id=l.thread
        JOIN work_approvals a ON a.lead=l.id AND a.withdrawn_at IS NULL JOIN memory_work w ON w.memory_id=a.ticket
        WHERE l.state='running' AND {Asks}
          AND w.state='ready' AND (memory_work_claim(a.ticket)).claim_id IS NULL AND (work_lane_of(a.ticket)).id IS NULL
        UNION
        SELECT l.connection_id,l.thread,l.id,l.project_id,n.ticket
        FROM dispatch_leads l JOIN agent_threads t ON t.connection_id=l.connection_id AND t.thread_id=l.thread
        JOIN dispatch_log n ON n.kind='notice' AND n.to_role='lead' AND n.lead=l.id AND n.told_at IS NULL AND n.closed_at IS NULL AND n.ticket IS NOT NULL
        JOIN work_approvals a ON a.ticket=n.ticket AND a.lead=l.id AND a.withdrawn_at IS NULL
        WHERE l.state='running' AND {Asks}
        """;

    // One T3's dispatch as Agent Team shows it (with several, the one with the most open leads): its mode, how many leads
    // are open and held, approvals waiting for a lead or a model, notices not told yet, threads moving to another model and
    // given up on in the last day, leads that run in a lower permission mode than asked, and whether an orchestrator is set.
    public async Task<JsonObject> Summary(CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT s.connection_id,s.mode,
              (SELECT count(*) FROM dispatch_leads l WHERE l.connection_id=s.connection_id AND l.state<>'closed') AS leads,
              (SELECT count(*) FROM dispatch_leads l WHERE l.connection_id=s.connection_id AND l.state='held'),
              (SELECT count(*) FROM dispatch_candidates(s.connection_id))+(SELECT count(*) FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket
                WHERE a.withdrawn_at IS NULL AND a.waiting IS NOT NULL AND w.state NOT IN ('done','cancelled') AND dispatch_connection_of(a.project_id)=s.connection_id),
              (SELECT count(*) FROM dispatch_log n WHERE n.kind='notice' AND n.connection_id=s.connection_id AND n.told_at IS NULL AND n.closed_at IS NULL),
              (SELECT count(*) FROM model_moves WHERE connection_id=s.connection_id AND state IN ('waiting','sent')),
              (SELECT count(*) FROM model_moves WHERE connection_id=s.connection_id AND state='gave_up' AND updated_at>now()-interval '1 day'),
              (SELECT count(*) FROM dispatch_log n WHERE n.kind='notice' AND n.connection_id=s.connection_id AND n.event='mode_capped' AND n.closed_at IS NULL),
              s.orchestrator IS NOT NULL
            FROM dispatch_settings s ORDER BY 3 DESC,s.connection_id LIMIT 1
            """);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct))
            return new JsonObject { ["connection"] = null, ["mode"] = DispatchSettings.Off, ["leads"] = 0, ["held"] = 0, ["waiting"] = 0, ["notices"] = 0,
                ["resuming"] = 0, ["resumesGivenUp"] = 0, ["modesCapped"] = 0, ["orchestratorSet"] = false };
        return new JsonObject
        {
            ["connection"] = r.GetGuid(0).ToString("D"), ["mode"] = r.GetString(1), ["leads"] = r.GetInt64(2), ["held"] = r.GetInt64(3),
            ["waiting"] = r.GetInt64(4), ["notices"] = r.GetInt64(5), ["resuming"] = r.GetInt64(6), ["resumesGivenUp"] = r.GetInt64(7),
            ["modesCapped"] = r.GetInt64(8),
            // Whether its dispatch settings name an orchestrator thread (the sessions feed marks that session).
            ["orchestratorSet"] = r.GetBoolean(9),
        };
    }

    // One project's dispatch, for the operator and the orchestrator: its leads (each with whether it is the project lead,
    // the lead it reports to, and since when its thread asks the owner), approvals waiting for a lead or a model, the
    // approvals by lead with their delivery and who acts next, the notices not told yet, its escalations, cross-project
    // dependencies, started work with no lead, accepted outcomes and the last 50 decisions.
    public async Task<JsonObject> Queue(Guid project, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var p = ("p", (object?)project);
        var asks = AskingArgs(null);
        return new()
        {
            ["leads"] = await Rows(db, """
                SELECT l.id,l.thread,l.state,l.source,l.scope,l.accepts,l.model,l.requested_mode,l.runtime_mode,l.waiting,l.waiting_until,l.reason,
                  EXISTS(SELECT 1 FROM dispatch_routable_leads r WHERE r.id=l.id) AS routable,l.project_lead AS "projectLead",l.reports_to AS "reportsTo",
                  CASE WHEN t.observed_at>now()-interval '5 minutes' THEN t.asks_owner_since END AS "asksOwnerSince"
                FROM dispatch_leads l LEFT JOIN agent_threads t ON t.connection_id=l.connection_id AND t.thread_id=l.thread
                WHERE l.project_id=@p AND l.state<>'closed' ORDER BY l.created_at
                """, ct, p),
            ["waiting"] = await Rows(db, """
                SELECT a.ticket,a.grant_id AS grant,a.handed_at,a.waiting,a.waiting_until,dispatch_ineligible(a.ticket) AS ineligible
                FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket
                WHERE a.project_id=@p AND a.withdrawn_at IS NULL AND (a.lead IS NULL OR a.waiting IS NOT NULL) AND w.state NOT IN ('done','cancelled')
                ORDER BY a.given_at,a.ticket
                """, ct, p),
            ["tickets"] = await Rows(db, $"""
                SELECT a.ticket,a.grant_id AS grant,a.lead,{Delivery} AS delivery,
                  CASE WHEN b.ticket IS NOT NULL THEN 'person' END AS next,CASE WHEN b.ticket IS NOT NULL THEN '{WaitsForOwner}' END AS reason
                FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket
                LEFT JOIN (SELECT DISTINCT x.ticket FROM ({BehindOwner}) x) b ON b.ticket=a.ticket
                WHERE a.project_id=@p AND a.withdrawn_at IS NULL AND a.lead IS NOT NULL ORDER BY a.lead,a.given_at,a.ticket
                """, ct, [p, .. asks]),
            ["notices"] = await Rows(db, $"""
                SELECT n.id,n.event,n.ticket,n.to_role AS to,n.lead,n.summary,n.at,
                  CASE WHEN n.to_role='lead' AND l.state='running' AND {Asks} THEN 'person' END AS next,
                  CASE WHEN n.to_role='lead' AND l.state='running' AND {Asks} THEN '{WaitsForOwner}' END AS reason
                FROM dispatch_log n LEFT JOIN dispatch_leads l ON l.id=n.lead
                LEFT JOIN agent_threads t ON t.connection_id=l.connection_id AND t.thread_id=l.thread
                WHERE n.kind='notice' AND n.told_at IS NULL AND n.closed_at IS NULL AND (l.project_id=@p OR n.detail->>'project'=@p::text
                  OR n.ticket IN (SELECT id FROM memories WHERE project_id=@p))
                ORDER BY n.id
                """, ct, [p, .. asks]),
            ["escalations"] = await Rows(db, """
                SELECT d.decision AS id,d.at,d.choice->>'about' AS about,d.choice->>'lead' AS "from",d.result->>'other' AS other,
                  d.result->>'recipient' AS recipient,d.result->>'why' AS why,
                  (SELECT jsonb_build_object('id',n.id,'event',n.event,'to',n.to_role,'lead',n.lead,'told',n.told_at IS NOT NULL,'closed',n.closed_at IS NOT NULL)
                    FROM dispatch_log n WHERE n.kind='notice' AND n.key='escalation:'||d.decision::text) AS notice,
                  (SELECT jsonb_build_object('id',s.decision,'at',s.at,'by',s.result->>'by','decision',s.choice->>'decision',
                     'told',(SELECT coalesce(jsonb_agg(jsonb_build_object('lead',x.lead,'told',x.told_at IS NOT NULL) ORDER BY x.id),'[]')
                       FROM dispatch_log x WHERE x.kind='notice' AND x.event='settled' AND x.key LIKE 'settled:'||d.decision::text||':%'))
                    FROM dispatch_log s WHERE s.kind='decision' AND s.event='settle' AND s.choice->>'escalation'=d.decision::text LIMIT 1) AS settled
                FROM dispatch_log d WHERE d.kind='decision' AND d.event='escalate' AND d.detail->>'project' IN (SELECT slug FROM memory_projects WHERE id=@p)
                ORDER BY d.at DESC LIMIT 20
                """, ct, p),
            ["dependencies"] = await Rows(db, Dependencies + " AND p.id=@p", ct, p),
            ["gaps"] = await Rows(db, "SELECT g.item,g.approval,g.lead FROM dispatch_owner_gaps g JOIN memories m ON m.id=g.item WHERE m.project_id=@p ORDER BY g.item", ct, p),
            ["accepted"] = await Rows(db, """
                SELECT o.item,o.thread AS lead,o.lead AS lead_id,o.grant_id AS grant,o.outcome,o.detail,o.answer
                FROM work_current_outcomes o JOIN memory_work w ON w.memory_id=o.item WHERE o.project_id=@p AND w.state NOT IN ('done','cancelled')
                  AND o.outcome IS NOT NULL ORDER BY o.item
                """, ct, p),
            ["history"] = await Rows(db, """
                SELECT decision AS id,actor,choice,result,at FROM dispatch_log
                WHERE kind='decision' AND detail->>'project' IN (SELECT slug FROM memory_projects WHERE id=@p) ORDER BY at DESC LIMIT 50
                """, ct, p),
        };
    }

    // Where a handed approval stands, in a decision's answer and the queue.
    internal const string Delivery = """
        CASE WHEN a.withdrawn_at IS NOT NULL THEN 'withdrawn' WHEN w.state='done' THEN 'done' WHEN w.state='review' THEN 'in review'
          WHEN EXISTS(SELECT 1 FROM memory_work_claims c WHERE c.memory_id=a.ticket AND c.expires_at>now()) THEN 'claimed'
          WHEN a.lead IS NULL THEN 'waiting for a lead'
          WHEN EXISTS(SELECT 1 FROM dispatch_log n WHERE n.kind='notice' AND n.event='arrival' AND n.ticket=a.ticket AND n.lead=a.lead
            AND n.told_at IS NOT NULL) THEN 'lead notified'
          ELSE 'handed' END
        """;

    // An approved Ready or Active ticket that waits on a ticket of another project.
    internal const string Dependencies = """
        SELECT m.id AS item,dep.id AS dependency,p2.slug AS other_project,p.id AS project_id,p.slug AS project
        FROM memory_work w JOIN memories m ON m.id=w.memory_id JOIN memory_projects p ON p.id=m.project_id
        JOIN LATERAL memory_work_waiting(m.id) d ON true JOIN memories dep ON dep.id=d.id JOIN memory_projects p2 ON p2.id=dep.project_id
        WHERE m.scope='shared' AND dep.scope='shared' AND p.id<>p2.id AND w.state IN ('ready','active')
          AND memory_work_listed(m.id) AND memory_work_listed(dep.id) AND work_current_grant(m.id) IS NOT NULL
        """;

    // A lead and its T3 run, each with its own evidence; also used by Agent Team.
    internal const string HandoffStatusSql = """
        SELECT l.id AS lead,l.thread,coalesce(t.latest_run_id,a.receipt->>'runId') AS run,
          coalesce(r.executed_model,r.model,l.model) AS model,
          CASE WHEN a.state='refused' THEN 'Launch refused'
            WHEN l.state='held' THEN 'Launch outcome uncertain'
            WHEN l.thread IS NULL AND a.state IN ('unknown','failed') THEN 'Launch outcome uncertain'
            WHEN l.thread IS NULL AND l.state='closed' THEN 'Launch did not start'
            WHEN l.thread IS NULL AND l.waiting IS NOT NULL THEN 'Waiting for a model'
            WHEN l.thread IS NULL THEN 'Waiting for launch'
            WHEN s.state='gave_up' THEN 'Resume needs attention'
            WHEN s.state IN ('waiting','sent') THEN 'Waiting to resume'
            WHEN r.status='failed' THEN 'Run failed'
            WHEN r.status IN ('queued','preparing','starting') THEN 'Waiting for the run to start'
            WHEN s.state='done' AND resumed.receipt->>'runId'=r.run_id AND s.source_run IS DISTINCT FROM r.run_id AND r.started_at IS NOT NULL THEN 'Resumed in the same thread'
            WHEN r.status IN ('interrupted','cancelled','rolled_back') THEN 'Run stopped'
            WHEN r.status='completed' THEN 'Run completed'
            WHEN r.started_at IS NOT NULL OR r.status='running' THEN 'Run started'
            WHEN a.receipt->>'status'='running' AND a.receipt->>'runId' IS NOT NULL THEN 'Run started'
            ELSE 'Thread acknowledged, awaiting run evidence' END AS status,
          r.status AS "runStatus",a.code AS "launchCode"
        FROM dispatch_leads l LEFT JOIN agent_actions a ON a.id=l.request
        LEFT JOIN agent_threads t ON t.connection_id=l.connection_id AND t.thread_id=l.thread
        LEFT JOIN agent_turns r ON r.connection_id=l.connection_id AND r.thread_id=l.thread AND r.run_id=coalesce(t.latest_run_id,a.receipt->>'runId')
        LEFT JOIN LATERAL (SELECT state,source_run,request FROM model_moves
          WHERE connection_id=l.connection_id AND thread=l.thread AND why='limit' AND state NOT IN ('ignored','superseded')
          ORDER BY created_at DESC LIMIT 1) s ON true
        LEFT JOIN agent_actions resumed ON resumed.id=s.request
        """;

    internal async Task<JsonObject> HandoffStatus(Guid lead, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return (await Rows(db, HandoffStatusSql + " WHERE l.id=@id", ct, ("id", lead))).Single()!.AsObject();
    }

    // Each ticket a decision named, with its approval and where it stands.
    internal async Task<JsonArray> Deliveries(IReadOnlyCollection<Guid> tickets, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await Rows(db, $"""
            SELECT t AS ticket,a.grant_id AS grant,coalesce(a.grant_id=work_current_grant(t),false) AS "grantActive",
              CASE WHEN a.id IS NULL THEN 'withdrawn' ELSE {Delivery} END AS delivery
            FROM unnest(@ids::uuid[]) t LEFT JOIN LATERAL (SELECT x.* FROM work_approvals x WHERE x.ticket=t ORDER BY (x.withdrawn_at IS NULL) DESC,x.given_at DESC LIMIT 1) a ON true
            LEFT JOIN memory_work w ON w.memory_id=t ORDER BY t
            """, ct, ("ids", tickets.ToArray()));
    }
}
