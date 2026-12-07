using System.Text.Json.Nodes;
using Npgsql;

namespace Knowledge.Connectors;

public sealed partial class ModelStore
{
    public async Task<JsonObject?> Choice(Guid id, bool worker, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand(worker
            ? "SELECT model_choice::text FROM work_approvals WHERE id=@id"
            : "SELECT model_choice::text FROM dispatch_leads WHERE id=@id");
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteScalarAsync(ct) is string json ? JsonNode.Parse(json)?.AsObject() : null;
    }

    internal async Task<HashSet<string>> AncillaryAndAssigned(Guid connection,CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT worker FROM dispatch_bound_work WHERE connection_id=@c
            UNION SELECT thread FROM work_goal_looks WHERE connection_id=@c AND state='running' AND thread IS NOT NULL
            UNION SELECT a.receipt->>'threadId' FROM agent_actions a JOIN work_grills g ON g.request=a.id
              WHERE a.connection_id=@c AND a.receipt ? 'threadId'
            """);
        cmd.Parameters.AddWithValue("c",connection);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct)) ids.Add(rows.GetString(0));
        return ids;
    }

    // A worker may share several tickets. Intersect their allowed selections. An assigned
    // worker is covered even before its first claim creates a lane.
    public async Task<(Pool Pool, string? Role)> ForThread(Pool pool, ModelOffer offer, Guid connection, string thread, CancellationToken ct, Guid? exceptTicket = null) =>
        (await ForThreads(pool, offer, connection, [thread], ct, exceptTicket))[thread];

    // ForThread's rows for several threads of one T3 in one statement: each thread's rows together, the threads in the
    // order given, and for one thread a lead's row first, then the orchestrator's, a worker's tickets, a goal look's and
    // a grill's, which is the order ForThread folds them in.
    internal const string ForThreadsSql = """
        SELECT x.t,q.role,q.project_id,q.tags,q.choice,q.resolved FROM unnest(@threads) WITH ORDINALITY x(t,n) CROSS JOIN LATERAL (
          SELECT 1 o,'lead' role,project_id,ARRAY[]::text[] tags,model_choice::text choice,model_resolution::text resolved FROM dispatch_leads
            WHERE connection_id=@c AND thread=x.t AND state='running'
          UNION ALL SELECT 2,'orchestrator',NULL,ARRAY[]::text[],NULL,NULL FROM dispatch_settings WHERE connection_id=@c AND orchestrator=x.t
          UNION ALL SELECT 3,'worker',a.project_id,m.tags,a.model_choice::text,a.model_resolution::text
            FROM work_approvals a JOIN memories m ON m.id=a.ticket JOIN memory_work w ON w.memory_id=m.id
            JOIN dispatch_leads d ON d.id=a.lead
            WHERE d.connection_id=@c AND a.withdrawn_at IS NULL AND a.ticket IS DISTINCT FROM nullif(@except,'')::uuid AND d.state<>'closed' AND w.state IN ('ready','active','review')
              AND (d.thread IS DISTINCT FROM x.t OR EXISTS(SELECT FROM dispatch_bound_work b JOIN memory_work w ON w.memory_id=b.ticket
                  WHERE b.approval=a.id AND b.worker=x.t AND w.state<>'review'))
              AND (EXISTS(SELECT FROM dispatch_bound_work b WHERE b.approval=a.id AND b.worker=x.t)
                OR EXISTS(SELECT FROM work_lanes l WHERE l.connection_id=@c AND l.state='open' AND x.t=ANY(l.threads)
                  AND a.ticket=ANY(l.tickets) AND dispatch_thread(@c,x.t)))
          UNION ALL SELECT 4,'lead',project_id,ARRAY[]::text[],NULL,target::text FROM work_goal_looks WHERE connection_id=@c AND thread=x.t AND state='running'
          UNION ALL SELECT 5,'lead',CASE WHEN a.work_id IS NOT NULL THEN m.project_id ELSE (
              SELECT p.id FROM memory_projects p WHERE p.slug='project-ideas' AND p.subject_id IN (m.subject_id,'household')
              ORDER BY (p.subject_id=m.subject_id) DESC LIMIT 1) END,ARRAY[]::text[],NULL,g.target::text
            FROM work_grills g JOIN memories m ON m.id=g.ticket JOIN agent_actions a ON a.id=g.request WHERE a.connection_id=@c AND a.receipt->>'threadId'=x.t
          ) q ORDER BY x.n,q.o
        """;

    // ForThread for several threads of one T3 in one read: the sessions feed asks for every routed session, and a read
    // for each (planned again every time) was the largest part of that feed's time in the database. A thread with no
    // row keeps the pool it was given and has no role, as ForThread answers.
    public async Task<Dictionary<string, (Pool Pool, string? Role)>> ForThreads(Pool pool, ModelOffer offer, Guid connection, IReadOnlyCollection<string> threads,
        CancellationToken ct, Guid? exceptTicket = null)
    {
        var found = new Dictionary<string, (Pool Pool, string? Role)>(StringComparer.Ordinal);
        foreach (var thread in threads) found[thread] = (pool, null);
        if (pool.Routing is null || found.Count == 0) return found;
        await using var cmd = source.CreateCommand(ForThreadsSql);
        cmd.Parameters.AddWithValue("c", connection);
        cmd.Parameters.Add(new("threads", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text) { Value = found.Keys.ToArray() });
        cmd.Parameters.AddWithValue("except",exceptTicket?.ToString() ?? "");
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var thread = reader.GetString(0);
            var next = AccountRouting.Scope(pool, offer, G(reader, 2), reader.GetString(1), Pin.Of(reader.GetFieldValue<string[]>(3)),
                S(reader, 4) is string json ? JsonNode.Parse(json)?.AsObject() : null) with { LastSelection = S(reader,5) is { } shown ? JsonNode.Parse(shown)?.AsObject() : null };
            // The thread's first row names its role and is its pool; each later row narrows it.
            if (found[thread] is not (var scoped, { } role)) { found[thread] = (next, reader.GetString(1)); continue; }
            var common = from first in scoped.Targets
                         join other in next.Targets on (first.Instance,first.Model) equals (other.Instance,other.Model)
                         where !scoped.FixedEffort || !next.FixedEffort || first.Effort == other.Effort
                         let chosen = next.FixedEffort ? other : first
                         select chosen with { Reserve = first.Reserve || other.Reserve };
            var eligible = common.OrderBy(t => t.Reserve).ToArray();
            found[thread] = (scoped with { Targets = eligible, FixedEffort = scoped.FixedEffort || next.FixedEffort,
                AutomaticTargets = eligible.Where(t => (scoped.AutomaticTargets?.Contains(t.Name) ?? true)
                    && (next.AutomaticTargets?.Contains(t.Name) ?? true)).Select(t => t.Name).ToHashSet(),
                WaitReason = eligible.Length == 0 ? "This thread's tickets have no common eligible account, model and effort." : scoped.WaitReason }, role);
        }
        return found;
    }

    public async Task SaveRouting(Guid principal, Guid connection, Guid? project, string? role, JsonObject value, string? revision, bool page, CancellationToken ct)
    {
        var (pool, offer, _) = await KeptPool(connection, ct);
        if (project is null) AccountRouting.Validate(value, offer, pool.Routing);
        else
        {
            if (role is not ("lead" or "worker")) throw new ConnectorRefused("Choose Lead or Workers.");
            if (pool.Routing is null) throw new ConnectorRefused("Save the global account pools first.");
            AccountRouting.ValidateRow(value, pool.Routing, offer, AccountRouting.Row(pool, project, role));
        }
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var settings = await DispatchStore.Rows(db,"SELECT model_pool, project_rules FROM dispatch_settings WHERE connection_id=@c FOR UPDATE",ct,("c",connection));
        if (settings.Count != 1) throw new ConnectorRefused("Configure dispatch for the connection first.");
        var before = settings[0]!["model_pool"] as JsonObject;
        if (ModelPool.Stored(before).Revision != (revision ?? "none") || !JsonNode.DeepEquals(before?["routing"],pool.Routing))
            throw new ConnectorRefused(AgentTeam.StalePool);
        if (page && (await DispatchStore.Rows(db, "SELECT dispatch_page_allowed(@p,@c) why",ct,("p",principal),("c",connection)))[0]!["why"] is JsonNode denied)
            throw new ConnectorRefused(denied.ToString());
        if (project is Guid pid)
        {
            var valid = await DispatchStore.Rows(db, """
                SELECT id FROM memory_projects WHERE id=@p AND NOT held AND status='active'
                  AND (NOT @page OR dispatch_page_project(@p,@c) IS NULL) AND NOT EXISTS(SELECT FROM dispatch_settings
                    WHERE connection_id<>@c AND project_rules ? (@p::text))
                """,ct,("p",pid),("c",connection),("page",page));
            if (valid.Count != 1) throw new ConnectorRefused("This project cannot change its routing on this connection.");
            await DispatchStore.Write(db, """
                UPDATE dispatch_settings SET project_rules=project_rules||jsonb_build_object(@project::text,
                  (coalesce(project_rules->(@project::text),'{}')-@role::text)||jsonb_build_object(@role::text||'Route',@v::jsonb))
                WHERE connection_id=@c
                """,ct,("project",pid),("role",role!),("v",value.ToJsonString()),("c",connection));
        }
        else
            await DispatchStore.Write(db,"UPDATE dispatch_settings SET model_pool=coalesce(model_pool,'{}')||jsonb_build_object('routing',@v::jsonb),refused_options='{}' WHERE connection_id=@c",
                ct,("v",value.ToJsonString()),("c",connection));
        await DispatchStore.Write(db, """
            WITH changed AS (UPDATE dispatch_settings SET changed_by=@by,changed_at=now(),model_pool=(CASE WHEN @r='global' THEN model_pool-'legacyAuto' ELSE model_pool END-'legacyImport')||jsonb_build_object('savedAt',
              to_char(greatest(clock_timestamp(),(model_pool->>'savedAt')::timestamptz+interval '1 millisecond') AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS.MS"Z"'))
              WHERE connection_id=@c RETURNING mode)
            INSERT INTO dispatch_log(principal_id,event,mode,connection_id,detail) SELECT @by,'configured',mode,@c,
              jsonb_build_object('project',@p::text,'role',@r::text,'setting','account routing') FROM changed
            """,ct,("by",principal),("c",connection),("p",project?.ToString()??""),("r",role??"global"));
        await tx.CommitAsync(ct);
    }
}
