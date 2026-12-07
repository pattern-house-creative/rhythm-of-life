using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace Knowledge.Connectors;

// Notices (docs/dev/dispatch.md, Notices and wakes): rows of dispatch_log addressed to a role, told once.
public sealed partial class DispatchStore
{
    // One notice, once per key (dispatch_notice): its id, or null when that key was written already.
    public async Task<long?> Notice(Guid connection, string @event, Guid? ticket, string role, Guid? lead, int? revision, string? summary, string key,
        CancellationToken ct, DateTimeOffset? due = null, string? run = null, Guid? outcome = null)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await Notice(db, connection, @event, ticket, role, lead, revision, summary, key, ct, due, run, outcome);
    }

    internal static async Task<long?> Notice(NpgsqlConnection db, Guid connection, string @event, Guid? ticket, string role, Guid? lead, int? revision,
        string? summary, string key, CancellationToken ct, DateTimeOffset? due = null, string? run = null, Guid? outcome = null)
    {
        await using var cmd = new NpgsqlCommand("SELECT dispatch_notice(@c,@e,@t,@role,@l,@rev,@s,@k,@due,@run,@o)", db);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("e", @event);
        cmd.Parameters.Add(new("t", NpgsqlDbType.Uuid) { Value = (object?)ticket ?? DBNull.Value });
        cmd.Parameters.AddWithValue("role", role);
        cmd.Parameters.Add(new("l", NpgsqlDbType.Uuid) { Value = (object?)lead ?? DBNull.Value });
        cmd.Parameters.Add(new("rev", NpgsqlDbType.Integer) { Value = (object?)revision ?? DBNull.Value });
        cmd.Parameters.Add(new("s", NpgsqlDbType.Text) { Value = (object?)summary ?? DBNull.Value });
        cmd.Parameters.AddWithValue("k", key.Length <= 200 ? key : key[..200]);
        cmd.Parameters.Add(new("due", NpgsqlDbType.TimestampTz) { Value = (object?)due ?? DBNull.Value });
        cmd.Parameters.Add(new("run", NpgsqlDbType.Text) { Value = (object?)run ?? DBNull.Value });
        cmd.Parameters.Add(new("o", NpgsqlDbType.Uuid) { Value = (object?)outcome ?? DBNull.Value });
        return await cmd.ExecuteScalarAsync(ct) is long id ? id : null;
    }

    // One notice with what it names (dispatch_log.detail), written together: its id, or null when that key was written
    // already. A blocked move's notice names the background tasks T3 lists (ModelMoves, TellBlocked).
    public async Task<long?> NoticeWith(Guid connection, string @event, Guid? ticket, string role, Guid? lead, int? revision, string? summary, string key,
        JsonObject detail, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var id = await Notice(db, connection, @event, ticket, role, lead, revision, summary, key, ct);
        if (id is { } n) await Write(db, "UPDATE dispatch_log SET detail=@d::jsonb WHERE id=@n", ct, ("d", detail.ToJsonString()), ("n", n));
        await tx.CommitAsync(ct);
        return id;
    }

    // The notices of a T3 not told yet and due, oldest first, each with the thread its role resolves to now: a lead's own
    // thread (none while it launches), the orchestrator's; a person's are never woken.
    public async Task<IReadOnlyList<DispatchNotice>> Untold(Guid connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT n.id,n.event,n.ticket,n.revision,n.to_role,n.lead,CASE n.to_role WHEN 'lead' THEN l.thread WHEN 'orchestrator' THEN s.orchestrator END,
              l.state,n.summary,n.detail::text,n.at
            FROM dispatch_log n LEFT JOIN dispatch_settings s ON s.connection_id=n.connection_id LEFT JOIN dispatch_leads l ON l.id=n.lead
            WHERE n.kind='notice' AND n.told_at IS NULL AND n.closed_at IS NULL AND n.connection_id=@c AND n.to_role<>'person'
              AND (n.due_at IS NULL OR n.due_at<=now())
            ORDER BY n.id
            """);
        cmd.Parameters.AddWithValue("c", connection);
        var found = new List<DispatchNotice>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            found.Add(new(r.GetInt64(0), r.GetString(1), G(r, 2), r.IsDBNull(3) ? null : r.GetInt32(3), r.GetString(4), G(r, 5), S(r, 6), S(r, 7), S(r, 8),
                S(r, 9) is { } d ? JsonNode.Parse(d) as JsonObject : null, r.GetFieldValue<DateTimeOffset>(10)));
        return found;
    }

    // Told: a message naming them went out and was not refused.
    public async Task Told(IReadOnlyCollection<long> notices, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            WITH told AS (
              UPDATE dispatch_log SET told_at=now() WHERE id=ANY(@ids) AND kind='notice' AND told_at IS NULL RETURNING connection_id,event
            ) UPDATE dispatch_settings SET review_next=now()+make_interval(mins=>review_minutes)
              WHERE connection_id IN (SELECT connection_id FROM told WHERE event='supervision')
            """);
        cmd.Parameters.AddWithValue("ids", notices.ToArray());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // Closed: no longer to be told (resolved, superseded, reaching nobody, or acknowledged by a person).
    public async Task<int> Close(IReadOnlyCollection<long> notices, Guid? principal, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("UPDATE dispatch_log SET closed_at=now(),closed_by=@p WHERE id=ANY(@ids) AND kind='notice' AND closed_at IS NULL");
        cmd.Parameters.AddWithValue("ids", notices.ToArray());
        cmd.Parameters.Add(new("p", NpgsqlDbType.Uuid) { Value = (object?)principal ?? DBNull.Value });
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    // The notices for a person (and, with all, every open one): what dispatch inbox lists. One not told because its lead's
    // thread waits on the owner's answer says so (next person, with why).
    public async Task<IReadOnlyList<JsonObject>> Inbox(bool all, int limit, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"""
            SELECT (jsonb_build_object('id',n.id,'event',n.event,'ticket',n.ticket,'to',n.to_role,'lead',n.lead,'revision',n.revision,'summary',n.summary,
              'at',to_char(n.at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"'),'told',n.told_at IS NOT NULL,'closed',n.closed_at IS NOT NULL)
              ||CASE WHEN n.to_role='lead' AND n.told_at IS NULL AND l.state='running' AND {Asks}
                THEN jsonb_build_object('next','person','reason','{WaitsForOwner}') ELSE jsonb_build_object() END)::text
            FROM dispatch_log n LEFT JOIN dispatch_leads l ON l.id=n.lead LEFT JOIN agent_threads t ON t.connection_id=l.connection_id AND t.thread_id=l.thread
            WHERE n.kind='notice' AND n.closed_at IS NULL AND (n.to_role='person' OR @all AND n.told_at IS NULL) ORDER BY n.id DESC LIMIT @n
            """);
        cmd.Parameters.AddWithValue("all", all); cmd.Parameters.AddWithValue("n", limit);
        foreach (var (name, value) in AskingArgs(null)) cmd.Parameters.AddWithValue(name, value!);
        var found = new List<JsonObject>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) found.Add((JsonObject)JsonNode.Parse(r.GetString(0))!);
        return found;
    }

    public Task<int> Ack(Guid principal, IReadOnlyCollection<long> notices, CancellationToken ct) => Close(notices, principal, ct);

    // ---- wakes ----

    // One thread's wake, held across passes and engines from its interval check to its record: a session-level advisory
    // lock on a connection of its own, or null when another pass holds it.
    public async Task<IAsyncDisposable?> WakeLock(Guid connection, string thread, CancellationToken ct)
    {
        var c = await source.OpenConnectionAsync(ct);
        await using (var cmd = new NpgsqlCommand("SELECT pg_try_advisory_lock(hashtextextended('rhythm-dispatch-wake:'||@c||':'||@t,0))", c))
        {
            cmd.Parameters.AddWithValue("c", connection.ToString("D")); cmd.Parameters.AddWithValue("t", thread);
            if (await cmd.ExecuteScalarAsync(ct) is true) return new Held(c, connection, thread);
        }
        await c.DisposeAsync();
        return null;
    }

    sealed class Held(NpgsqlConnection c, Guid connection, string thread) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using var cmd = new NpgsqlCommand("SELECT pg_advisory_unlock(hashtextextended('rhythm-dispatch-wake:'||@c||':'||@t,0))", c);
                cmd.Parameters.AddWithValue("c", connection.ToString("D")); cmd.Parameters.AddWithValue("t", thread);
                await cmd.ExecuteScalarAsync();
            }
            finally { await c.DisposeAsync(); }
        }
    }

    // How many of dispatch's wakes of this thread T3 or Rhythm refused or that failed: a retry of the same notices goes out
    // under a new request id once the last one is refused (nothing was delivered).
    public async Task<int> WakeAttempts(Guid connection, string thread, Guid principal, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT count(*) FROM agent_actions WHERE connection_id=@c AND target=@t AND verb='steer' AND principal_id=@p AND state IN ('refused','failed')
            """);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", thread); cmd.Parameters.AddWithValue("p", principal);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    // A wake sent but never confirmed for this long ends (failed, unconfirmed), so it never blocks the thread's later wakes,
    // nor a person's controls on it, for good.
    public async Task ExpireWakes(Guid connection, string thread, Guid principal, TimeSpan after, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            UPDATE agent_actions SET state='failed',code='unconfirmed',checked_at=now(),
              reason='Dispatch never saw this wake in the session; later wakes go out as usual.'
            WHERE connection_id=@c AND target=@t AND verb='steer' AND principal_id=@p AND state IN ('requested','queued','unknown')
              AND sent_at IS NOT NULL AND created_at<now()-@w
            """);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", thread); cmd.Parameters.AddWithValue("p", principal);
        cmd.Parameters.AddWithValue("w", after);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // Whether dispatch sent this session a message within the window: wakes of one thread stay at least that far apart.
    public async Task<bool> RecentWake(Guid connection, string thread, Guid principal, TimeSpan within, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT EXISTS(SELECT 1 FROM agent_actions WHERE connection_id=@c AND target=@t AND verb='steer' AND principal_id=@p AND created_at>now()-@w)
            """);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", thread); cmd.Parameters.AddWithValue("p", principal);
        cmd.Parameters.AddWithValue("w", within);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    // The open project lead a lead answers to: the one it reports to, else (a lead of before 107, or one whose project lead
    // closed) its project's; none for a project lead itself.
    static async Task<Guid?> ProjectLeadOf(NpgsqlConnection db, Guid lead, CancellationToken ct) =>
        (await Rows(db, """
            SELECT coalesce((SELECT r.id FROM dispatch_leads r WHERE r.id=l.reports_to AND r.state<>'closed'),
              (SELECT p.id FROM dispatch_leads p WHERE p.connection_id=l.connection_id AND p.project_id=l.project_id AND p.project_lead AND p.state<>'closed'
                AND p.id<>l.id)) AS pl
            FROM dispatch_leads l WHERE l.id=@l AND NOT l.project_lead
            """, ct, ("l", lead))).FirstOrDefault()?["pl"] is { } to ? (Guid)to : null;

    // ---- accepted work (098) ----

    // One bounded first wake per gap. Escalation waits until a different lead run has actually ended after that wake. A
    // worker receipt is never proof of progress. asking: the threads that hold a question for the owner now; a lead whose
    // thread waits on the owner's answer has no gap. A lead whose thread is gone or archived (or that T3 never showed) is
    // unavailable and escalated at once; a settled one is not: each row is a ticket it holds, unfinished, and a message
    // still reaches a settled thread (docs/dev/dispatch.md, Leads), so it is nudged and escalated as any other. The same
    // holds for a worker of its lane that runs with its thread settled: it is working.
    public async Task CheckAcceptedWork(Guid connection, CancellationToken ct, IReadOnlySet<(Guid Connection, string Thread)>? asking = null,
        DateTimeOffset? now = null)
    {
        var at = now ?? DateTimeOffset.UtcNow;
        await using var db = await source.OpenConnectionAsync(ct);
        var candidates = await Rows(db, """
            SELECT o.item,o.lead,m.revision,o.outcome,o.detail,o.answer,o.thread,t.latest_run_id AS run,
              t.thread_id IS NULL OR t.archived OR t.gone_at IS NOT NULL AS unavailable,
              t.active_run_id IS NULL AND t.status IN ('completed','failed','interrupted','idle','cancelled')
                AND (t.latest_run_id IS NOT NULL OR o.detail->>'kind'='team') AS ended,
              o.detail->>'kind'='team' AND (o.detail->>'checkAt')::timestamptz<=now() AS due,
              k.orchestrator,
              EXISTS(SELECT 1 FROM work_lanes lane JOIN agent_threads worker ON worker.connection_id=o.connection_id AND worker.thread_id=ANY(lane.threads)
                WHERE lane.state='open' AND o.item=ANY(lane.tickets) AND worker.thread_id<>o.thread AND dispatch_thread(o.connection_id,worker.thread_id)
                AND worker.gone_at IS NULL AND NOT worker.archived
                AND worker.observed_at>now()-interval '5 minutes' AND (worker.active_run_id IS NOT NULL OR worker.status IN
                  ('preparing','queued','starting','running','waiting'))) AS working
            FROM work_current_outcomes o JOIN dispatch_settings k ON k.connection_id=o.connection_id
            JOIN memory_work w ON w.memory_id=o.item JOIN memories m ON m.id=o.item
            LEFT JOIN agent_threads t ON t.connection_id=o.connection_id AND t.thread_id=o.thread
            WHERE o.connection_id=@c AND w.state IN ('ready','active','review') AND NOT o.awaiting_closure
              -- Work its lead took up: an outcome reported, or started (Active, Review, or Ready again in its lane).
              AND (o.outcome IS NOT NULL OR w.state IN ('active','review') OR (work_lane_of(o.item)).id IS NOT NULL)
              AND (t.observed_at>now()-interval '5 minutes' OR t.thread_id IS NULL OR t.gone_at IS NOT NULL OR t.archived)
              AND greatest(t.updated_at,o.written_at,CASE WHEN t.thread_id IS NULL THEN m.updated_at END)<now()-interval '2 minutes'
              AND NOT EXISTS(SELECT 1 FROM agent_actions act WHERE act.connection_id=o.connection_id AND act.target=o.thread
                AND act.verb='steer' AND (act.created_at>now()-interval '2 minutes'
                  OR act.state IN ('requested','queued','unknown') AND act.created_at>now()-interval '10 minutes'))
              AND NOT EXISTS(SELECT 1 FROM model_moves r WHERE r.connection_id=o.connection_id AND r.thread=o.thread
                 AND r.why='limit' AND r.state IN ('waiting','sent'))
              -- Held while the only one who may report it is a stopped worker (116): a live dispatched claim holds the ticket,
              -- and the thread holding it (the one Rhythm found, else a worker of the ticket's lane that stopped after the claim
              -- was made) waits for a usage-limit move or a reset. Nobody else can report under that claim, and no lead takes
              -- it over.
              AND NOT EXISTS(SELECT 1 FROM memory_work_claims c
                LEFT JOIN dispatch_claim_threads h ON h.claim_id=c.claim_id AND h.memory_id=c.memory_id AND h.connection_id=o.connection_id AND h.thread IS NOT NULL
                JOIN model_moves r ON r.connection_id=o.connection_id AND r.why='limit' AND r.role='worker' AND r.state IN ('waiting','sent')
                  AND r.thread<>o.thread AND (r.thread=h.thread OR h.thread IS NULL AND c.claimed_at<=r.created_at AND EXISTS(SELECT 1 FROM work_lanes lane
                    WHERE lane.state='open' AND o.item=ANY(lane.tickets) AND r.thread=ANY(lane.threads)))
                WHERE c.memory_id=o.item AND c.expires_at>now() AND c.label LIKE 'T3 dispatch/%')
            """, ct, ("c", connection));
        foreach (var row in candidates.OfType<JsonObject>())
        {
            var kind = (string?)row["detail"]?["kind"];
            if (asking is { Count: > 0 } && (string?)row["thread"] is { } asker && asking.Contains((connection, asker))) continue;
            if (kind == "person" && row["answer"] is null || kind == "team" && (bool?)row["due"] != true) continue;
            var unavailable = (bool?)row["unavailable"] == true;
            if (!unavailable && ((bool?)row["ended"] != true || (bool?)row["working"] == true)) continue;
            var item = (Guid)row["item"]!;
            var lead = (Guid)row["lead"]!;
            var gap = kind == "team" ? "team_check" : "missing_outcome";
            // Stable within a single ownership and outcome: repeated observations and concurrent passes contend on the
            // notice's unique key, never on a new message.
            var previous = await Rows(db, """
                SELECT q.event,q.told_at,q.source_run FROM dispatch_log q JOIN work_current_outcomes o ON o.item=q.ticket
                WHERE q.kind='notice' AND q.ticket=@i AND q.lead=o.lead
                 AND (q.outcome IS NOT DISTINCT FROM o.outcome OR q.told_at IS NOT NULL AND EXISTS(
                   SELECT 1 FROM work_receipts old WHERE old.id=q.outcome AND old.episode=o.episode))
                 AND q.event IN ('missing_outcome','team_check','owner_answer') ORDER BY q.id DESC LIMIT 1
                """, ct, ("i", item));
            if (previous.FirstOrDefault() is JsonObject prior && !unavailable)
            {
                if (prior["told_at"] is null || (string?)prior["source_run"] == (string?)row["run"]) continue;
                // A run already in progress before delivery cannot be the retry.
                var after = await Rows(db, """
                    SELECT 1 FROM agent_turns WHERE connection_id=@c AND thread_id=@t AND run_id=@r
                      AND completed_at>=@when AND coalesce(started_at,requested_at)>=@when-interval '3 seconds'
                    """, ct, ("c", connection), ("t", (string)row["thread"]!), ("r", (string?)row["run"] ?? ""), ("when", (DateTimeOffset)prior["told_at"]!));
                if (after.Count == 0) continue;
                unavailable = (string?)prior["event"] != "owner_answer";
            }
            // The escalation goes to the stuck lead's project lead when it reports to an available one (D43; a lead of
            // before 107 to its project's), else to the orchestrator.
            Guid? projectLead = null;
            if (unavailable && await ProjectLeadOf(db, lead, ct) is { } reports && await Lead(reports, ct) is { } pl
                && (await Available(pl, at, ct)).Available)
                projectLead = pl.Id;
            if (unavailable && projectLead is null && string.IsNullOrWhiteSpace((string?)row["orchestrator"])) continue;
            var kindNow = unavailable ? "lead_escalation" : gap;
            var made = (await Rows(db, """
                SELECT dispatch_notice(o.connection_id,@kind,o.item,@role,coalesce(@to::uuid,o.lead),m.revision,NULL,
                  @kind||':'||o.item||':'||replace(o.lead::text,'-','')||':'||coalesce(o.episode::text,'initial'),NULL,nullif(@run,''),o.outcome) AS id
                FROM work_current_outcomes o JOIN memories m ON m.id=o.item JOIN memory_work w ON w.memory_id=o.item
                WHERE o.item=@i AND m.revision=@rev AND w.state IN ('ready','active','review')
                  AND coalesce(o.outcome::text,'')=@outcome AND o.lead=@lead AND o.connection_id=@c
                """, ct, ("kind", kindNow), ("role", !unavailable || projectLead is not null ? "lead" : "orchestrator"), ("run", (string?)row["run"] ?? ""),
                ("to", (object?)projectLead ?? DBNull.Value), ("i", item), ("rev", (int)row["revision"]!), ("outcome", (string?)row["outcome"] ?? ""), ("lead", lead),
                ("c", connection))).FirstOrDefault()?["id"];
            if (projectLead is not null && made is not null)
                await Write(db, "UPDATE dispatch_log SET detail=jsonb_build_object('from',@from::text) WHERE id=@n", ct, ("from", lead.ToString("D")), ("n", (long)made));
        }
    }
}
