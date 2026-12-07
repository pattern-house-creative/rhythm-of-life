using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace Knowledge.Connectors;

public sealed record AgentThread(Guid Connection, string Thread, string Project, string Collection, string? Title, string? Parent,
    string? Relationship, string? CreatedBy, string? CreationSource, string Status, string? Provider, string? Model, string? RuntimeMode,
    string? Branch, string? LatestRun, string? ActiveRun, bool Archived, DateTimeOffset? CreatedAt, DateTimeOffset? UpdatedAt,
    DateTimeOffset FirstSeenAt = default, DateTimeOffset ObservedAt = default, DateTimeOffset? GoneAt = null, bool Settled = false, string? CheckoutKey = null,
    DateTimeOffset? SnoozedUntil = null, bool Read = false, string? FirstProvider = null, string? FirstModel = null, bool WorkerLaunchChecked = false);

public sealed record AgentRun(Guid Connection, string Run, string Thread, int? Ordinal, string Status, string? Provider, string? Model,
    string? ExecutedModel, DateTimeOffset? RequestedAt, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt, DateTimeOffset ObservedAt = default);

// A confirmed launch for a work item: the thread T3 started for it, the action and when it was confirmed.
public sealed record LaunchedWork(Guid Connection, string Thread, Guid Work, Guid Action, DateTimeOffset At);

// A live claim whose label names one live T3 thread (AgentTeam.ClaimThreads): the thread, the work item, the label and
// when it was claimed.
public sealed record ClaimedWork(Guid Connection, string Thread, Guid Work, string Label, DateTimeOffset At);

public sealed record AgentAction(Guid Id, Guid Connection, string Verb, string Target, string? Run, Guid? Work, string Fingerprint,
    string? MessageFingerprint, int SignIn, Guid? Dashboard, int? DashboardVersion, string? WriteName, Guid Principal, string State,
    JsonObject? Receipt, string? Code, string? Reason, int Attempts, DateTimeOffset CreatedAt, DateTimeOffset? SentAt, DateTimeOffset? AnsweredAt,
    DateTimeOffset? ConfirmedAt, DateTimeOffset? CheckedAt, string? Question = null)
{
    public const string Requested = "requested", Queued = "queued", Confirmed = "confirmed", Refused = "refused", Failed = "failed", Unknown = "unknown";
    public bool Open => State is Requested or Queued or Unknown;
}

// A work item as the session view needs it: its state and the claim that holds it now, if any.
public sealed record AgentWork(Guid Id, string Subject, string State, string? ClaimLabel, DateTimeOffset? ClaimExpires);

// The agent session tables (migration 092): plain tables the engine's login reads and writes, read and written only here.
public sealed class AgentStore(NpgsqlDataSource source)
{
    public NpgsqlDataSource Source => source;

    // ---- observation ----

    // One listing's threads, as observed now: inserted or brought up to date, never a prompt or a message.
    public async Task Observed(Guid connection, IReadOnlyList<AgentThread> threads, CancellationToken ct)
    {
        await using var c = await source.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(c);
        foreach (var t in threads)
        {
            var cmd = new NpgsqlBatchCommand("""
                INSERT INTO agent_threads(connection_id,thread_id,project_id,collection,title,parent_thread_id,relationship,created_by,creation_source,
                  status,provider,model,runtime_mode,branch,latest_run_id,active_run_id,archived,created_at,updated_at,settled,checkout_key,first_provider,first_model)
                VALUES(@c,@t,@p,@col,@title,@parent,@rel,@by,@src,@st,@prov,@model,@mode,@branch,@latest,@active,@arch,@created,@updated,@settled,nullif(@iso::text,''),
                  CASE WHEN @model IS NOT NULL THEN @prov END,CASE WHEN @prov IS NOT NULL THEN @model END)
                ON CONFLICT(connection_id,thread_id) DO UPDATE SET project_id=excluded.project_id,collection=excluded.collection,title=excluded.title,
                  parent_thread_id=excluded.parent_thread_id,relationship=excluded.relationship,created_by=excluded.created_by,
                  creation_source=excluded.creation_source,status=excluded.status,provider=excluded.provider,model=excluded.model,
                  runtime_mode=excluded.runtime_mode,branch=coalesce(excluded.branch,agent_threads.branch),latest_run_id=excluded.latest_run_id,
                  active_run_id=CASE WHEN @read OR excluded.status NOT IN ('preparing','queued','starting','running','waiting') THEN excluded.active_run_id
                    ELSE agent_threads.active_run_id END,settled=excluded.settled,checkout_key=CASE WHEN @iso::text IS NULL THEN agent_threads.checkout_key ELSE nullif(@iso,'') END,archived=excluded.archived,created_at=excluded.created_at,updated_at=excluded.updated_at,
                  observed_at=now(),gone_at=NULL,first_provider=coalesce(agent_threads.first_provider,excluded.first_provider),
                  first_model=coalesce(agent_threads.first_model,excluded.first_model)
                """);
            Add(cmd, "c", connection); Add(cmd, "t", t.Thread); Add(cmd, "p", t.Project); Add(cmd, "col", t.Collection); Add(cmd, "title", t.Title);
            Add(cmd, "parent", t.Parent); Add(cmd, "rel", t.Relationship); Add(cmd, "by", t.CreatedBy); Add(cmd, "src", t.CreationSource);
            Add(cmd, "st", t.Status); Add(cmd, "prov", t.Provider); Add(cmd, "model", t.Model); Add(cmd, "mode", t.RuntimeMode);
            Add(cmd, "branch", t.Branch); Add(cmd, "latest", t.LatestRun); Add(cmd, "active", t.ActiveRun); Add(cmd, "arch", t.Archived);
            Typed(cmd, "iso", NpgsqlDbType.Text, t.CheckoutKey); Add(cmd, "settled", t.Settled); Add(cmd, "read", t.Read); Add(cmd, "created", t.CreatedAt); Add(cmd, "updated", t.UpdatedAt);
            batch.BatchCommands.Add(cmd);
        }
        if (batch.BatchCommands.Count > 0) await batch.ExecuteNonQueryAsync(ct);
    }

    // After a whole listing: a thread it no longer names is gone (kept, marked), and one whose project is no longer
    // mapped leaves with its runs.
    public async Task Listed(Guid connection, IReadOnlyCollection<string> seen, IReadOnlyCollection<string> mapped, bool whole, CancellationToken ct)
    {
        await using var c = await source.OpenConnectionAsync(ct);
        await using (var drop = new NpgsqlCommand("DELETE FROM agent_threads WHERE connection_id=@c AND NOT project_id=ANY(@m)", c))
        { drop.Parameters.AddWithValue("c", connection); drop.Parameters.AddWithValue("m", mapped.ToArray()); await drop.ExecuteNonQueryAsync(ct); }
        if (!whole) return;
        await using var gone = new NpgsqlCommand("""
            UPDATE agent_threads SET gone_at=now() WHERE connection_id=@c AND gone_at IS NULL AND NOT thread_id=ANY(@s)
            """, c);
        gone.Parameters.AddWithValue("c", connection); gone.Parameters.AddWithValue("s", seen.ToArray());
        await gone.ExecuteNonQueryAsync(ct);
    }

    // The threads of a connection that hold a question for the owner now, as the pass just read them (docs/dev/dispatch.md,
    // Work behind a question): each keeps the time it was first seen asking, and every other thread of the connection clears
    // it. The operator's commands, which run apart from the engine, read it here.
    public async Task Asking(Guid connection, IReadOnlyCollection<string> threads, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            UPDATE agent_threads SET asks_owner_since=CASE WHEN thread_id=ANY(@t) THEN now() END
            WHERE connection_id=@c AND (thread_id=ANY(@t) AND asks_owner_since IS NULL OR NOT thread_id=ANY(@t) AND asks_owner_since IS NOT NULL)
            """);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", threads.ToArray());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // A connection's threads leave with it (disconnect), so nothing of an environment no longer connected is kept.
    public async Task Forget(Guid connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("DELETE FROM agent_threads WHERE connection_id=@c");
        cmd.Parameters.AddWithValue("c", connection);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task Runs(Guid connection, IReadOnlyList<AgentRun> runs, CancellationToken ct)
    {
        if (runs.Count == 0) return;
        await using var c = await source.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(c);
        foreach (var r in runs)
        {
            var cmd = new NpgsqlBatchCommand("""
                INSERT INTO agent_turns(connection_id,run_id,thread_id,ordinal,status,provider,model,executed_model,requested_at,started_at,completed_at)
                SELECT @c,@r,@t,@o,@st,@prov,@model,@exec,@req,@start,@done WHERE EXISTS
                  (SELECT 1 FROM agent_threads WHERE connection_id=@c AND thread_id=@t)
                ON CONFLICT(connection_id,run_id) DO UPDATE SET ordinal=excluded.ordinal,status=excluded.status,provider=excluded.provider,
                  model=excluded.model,executed_model=excluded.executed_model,requested_at=excluded.requested_at,started_at=excluded.started_at,
                  completed_at=excluded.completed_at,observed_at=now()
                """);
            Add(cmd, "c", connection); Add(cmd, "r", r.Run); Add(cmd, "t", r.Thread); Add(cmd, "o", r.Ordinal); Add(cmd, "st", r.Status);
            Add(cmd, "prov", r.Provider); Add(cmd, "model", r.Model); Add(cmd, "exec", r.ExecutedModel); Add(cmd, "req", r.RequestedAt);
            Add(cmd, "start", r.StartedAt); Add(cmd, "done", r.CompletedAt);
            batch.BatchCommands.Add(cmd);
        }
        await batch.ExecuteNonQueryAsync(ct);
    }

    const string ThreadColumns = """
        connection_id,thread_id,project_id,collection,title,parent_thread_id,relationship,created_by,creation_source,status,provider,model,
        runtime_mode,branch,latest_run_id,active_run_id,archived,created_at,updated_at,first_seen_at,observed_at,gone_at,settled,checkout_key,first_provider,first_model,worker_launch_checked
        """;

    static AgentThread ReadThread(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), S(r, 4), S(r, 5), S(r, 6),
        S(r, 7), S(r, 8), r.GetString(9), S(r, 10), S(r, 11), S(r, 12), S(r, 13), S(r, 14), S(r, 15), r.GetBoolean(16), T(r, 17), T(r, 18),
        r.GetFieldValue<DateTimeOffset>(19), r.GetFieldValue<DateTimeOffset>(20), T(r, 21), r.GetBoolean(22), S(r, 23),
        FirstProvider: S(r, 24), FirstModel: S(r, 25), WorkerLaunchChecked: r.GetBoolean(26));

    // The newest threads of these connections, by the runtime's last update.
    // One thread's state as a read of it shows now, between listings (an interrupt's readback).
    // latestRun: the newest run the read shows, kept when it names none.
    public async Task Status(Guid connection, string thread, string status, string? activeRun, string? latestRun, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            UPDATE agent_threads SET status=@s,active_run_id=@a,latest_run_id=coalesce(@l,latest_run_id),observed_at=now()
            WHERE connection_id=@c AND thread_id=@t AND gone_at IS NULL
            """);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", thread); cmd.Parameters.AddWithValue("s", status);
        cmd.Parameters.Add(new("a", NpgsqlDbType.Text) { Value = (object?)activeRun ?? DBNull.Value });
        cmd.Parameters.Add(new("l", NpgsqlDbType.Text) { Value = (object?)latestRun ?? DBNull.Value });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // A thread T3 archived or unarchived as it answered (Agent Team's Archive and its Undo): kept so at once, until the next
    // listing says the same (T3 lists no archived thread, so it is then gone; unarchived, it is listed again).
    public async Task Archived(Guid connection, string thread, bool archived, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            UPDATE agent_threads SET archived=@a,gone_at=CASE WHEN @a THEN gone_at END WHERE connection_id=@c AND thread_id=@t
            """);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", thread); cmd.Parameters.AddWithValue("a", archived);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<AgentThread>> Threads(IReadOnlyCollection<Guid> connections, int limit, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"""
            SELECT {ThreadColumns} FROM agent_threads WHERE connection_id=ANY(@c)
            ORDER BY gone_at IS NOT NULL, coalesce(updated_at,observed_at) DESC, thread_id LIMIT @n
            """);
        cmd.Parameters.AddWithValue("c", connections.ToArray()); cmd.Parameters.AddWithValue("n", limit);
        var found = new List<AgentThread>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) found.Add(ReadThread(reader));
        return found;
    }

    public async Task<AgentThread?> Thread(Guid connection, string thread, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"SELECT {ThreadColumns} FROM agent_threads WHERE connection_id=@c AND thread_id=@t");
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", thread);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadThread(reader) : null;
    }

    // Each thread's newest runs, at most `each` a thread.
    public async Task<IReadOnlyList<AgentRun>> RunsOf(Guid connection, IReadOnlyCollection<string> threads, int each, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT connection_id,run_id,thread_id,ordinal,status,provider,model,executed_model,requested_at,started_at,completed_at,observed_at FROM (
              SELECT r.*,row_number() OVER (PARTITION BY thread_id ORDER BY ordinal DESC NULLS LAST,requested_at DESC NULLS LAST) n
              FROM agent_turns r WHERE connection_id=@c AND thread_id=ANY(@t)) x WHERE n<=@each ORDER BY thread_id,ordinal DESC NULLS LAST
            """);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", threads.ToArray()); cmd.Parameters.AddWithValue("each", each);
        var found = new List<AgentRun>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            found.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetInt32(3), reader.GetString(4),
                S(reader, 5), S(reader, 6), S(reader, 7), T(reader, 8), T(reader, 9), T(reader, 10), reader.GetFieldValue<DateTimeOffset>(11)));
        return found;
    }

    public async Task<AgentRun?> Run(Guid connection, string run, CancellationToken ct) =>
        (await RunsById(connection, [run], ct)).FirstOrDefault();

    public async Task<IReadOnlyList<AgentRun>> RunsById(Guid connection, IReadOnlyCollection<string> runs, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT connection_id,run_id,thread_id,ordinal,status,provider,model,executed_model,requested_at,started_at,completed_at,observed_at
            FROM agent_turns WHERE connection_id=@c AND run_id=ANY(@r)
            """);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("r", runs.ToArray());
        var found = new List<AgentRun>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            found.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetInt32(3), reader.GetString(4),
                S(reader, 5), S(reader, 6), S(reader, 7), T(reader, 8), T(reader, 9), T(reader, 10), reader.GetFieldValue<DateTimeOffset>(11)));
        return found;
    }

    // The threads Rhythm holds, by id with the runtime's own update time, state and whether it is archived: to read again
    // only what changed.
    public async Task<IReadOnlyDictionary<string, (DateTimeOffset? Updated, string Status, bool Archived)>> Known(Guid connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT thread_id,updated_at,status,archived FROM agent_threads WHERE connection_id=@c");
        cmd.Parameters.AddWithValue("c", connection);
        var found = new Dictionary<string, (DateTimeOffset?, string, bool)>(StringComparer.Ordinal);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) found[reader.GetString(0)] = (T(reader, 1), reader.GetString(2), reader.GetBoolean(3));
        return found;
    }

    // ---- the work a launch was for ----

    // The work items Agent Team launched a session for (docs/dev/agent-sessions.md, What is stored): each confirmed launch
    // that names one, with the thread T3 started, on these T3s, newest first. A session's ticket is its lane's, else this.
    public async Task<IReadOnlyList<LaunchedWork>> Launched(IReadOnlyCollection<Guid> connections, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT connection_id,receipt->>'threadId',work_id,id,coalesce(confirmed_at,created_at) FROM agent_actions
            WHERE connection_id=ANY(@c) AND verb='launch' AND state='confirmed' AND work_id IS NOT NULL AND receipt->>'threadId' IS NOT NULL
            ORDER BY coalesce(confirmed_at,created_at) DESC,id
            """);
        cmd.Parameters.AddWithValue("c", connections.ToArray());
        var found = new List<LaunchedWork>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            found.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetFieldValue<DateTimeOffset>(4)));
        return found;
    }

    // The live claims whose label names exactly one live thread of a T3 this reader reads (docs/dev/agent-team.md,
    // Outside T3; AgentTeam.ClaimThreads, the rule Outside T3 leaves them out by), on these T3s, oldest claim first: the
    // session that holds each is in T3, and works on its ticket. readable: the subjects the reader reads, null for all.
    public async Task<IReadOnlyList<ClaimedWork>> Claimed(IReadOnlyCollection<Guid> connections, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"""
            SELECT x.connection_id,x.thread_id,c.memory_id,c.label,c.claimed_at FROM memory_work_claims c
              CROSS JOIN LATERAL (SELECT count(*) AS n,(array_agg(named.connection_id))[1] AS connection_id,(array_agg(named.thread_id))[1] AS thread_id
                FROM ({AgentTeam.ClaimThreads}) named) x
            WHERE c.expires_at>now() AND x.n=1 AND x.connection_id=ANY(@c)
            ORDER BY c.claimed_at,c.memory_id
            """);
        cmd.Parameters.AddWithValue("c", connections.ToArray());
        cmd.Parameters.AddWithValue("all", readable is null);
        cmd.Parameters.AddWithValue("subjects", (readable ?? new HashSet<string>()).ToArray());
        var found = new List<ClaimedWork>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            found.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(4)));
        return found;
    }

    // The work items among `ids` with their state and live claim, and their subject (who may read them).
    public async Task<IReadOnlyDictionary<Guid, AgentWork>> Work(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return new Dictionary<Guid, AgentWork>();
        await using var cmd = source.CreateCommand("""
            SELECT w.memory_id,m.subject_id,w.state,c.label,c.expires_at FROM memory_work w JOIN memories m ON m.id=w.memory_id
            LEFT JOIN memory_work_claims c ON c.memory_id=w.memory_id AND c.expires_at>now()
            WHERE w.memory_id=ANY(@ids) AND m.status<>'deprecated' AND m.hold IS NULL
            """);
        cmd.Parameters.AddWithValue("ids", ids.ToArray());
        var found = new Dictionary<Guid, AgentWork>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            found[reader.GetGuid(0)] = new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), S(reader, 3), T(reader, 4));
        return found;
    }

    // ---- actions ----

    const string ActionColumns = """
        id,connection_id,verb,target,run_id,work_id,fingerprint,message_fingerprint,sign_in,dashboard_id,dashboard_version,write_name,principal_id,
        state,receipt::text,code,reason,attempts,created_at,sent_at,answered_at,confirmed_at,checked_at,question
        """;

    static AgentAction ReadAction(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), S(r, 4),
        r.IsDBNull(5) ? null : r.GetGuid(5), r.GetString(6), S(r, 7), r.GetInt32(8), r.IsDBNull(9) ? null : r.GetGuid(9),
        r.IsDBNull(10) ? null : r.GetInt32(10), S(r, 11), r.GetGuid(12), r.GetString(13), r.IsDBNull(14) ? null : JsonNode.Parse(r.GetString(14)) as JsonObject,
        S(r, 15), S(r, 16), r.GetInt32(17), r.GetFieldValue<DateTimeOffset>(18), T(r, 19), T(r, 20), T(r, 21), T(r, 22), S(r, 23));

    // Records an action before anything is sent. False when its request id is already recorded: the caller then reads
    // that one, so a second click or a retry is the same logical action. An answer names the T3 request it answers
    // (question); a second live answer to one question is refused by agent_actions_answer_once (23505).
    public async Task<bool> Begin(AgentAction a, CancellationToken ct)
    {
        await using var cmd = Beginning(a, source.CreateCommand(BeginSql));
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    // The same, in the caller's transaction, so a write that must be recorded with the action (a grill: AgentTeamGrill.cs)
    // is recorded in one step with it.
    public static async Task<bool> Begin(AgentAction a, NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var cmd = Beginning(a, new NpgsqlCommand(BeginSql, c, tx));
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    const string BeginSql = """
            INSERT INTO agent_actions(id,connection_id,verb,target,run_id,work_id,fingerprint,message_fingerprint,sign_in,dashboard_id,dashboard_version,
              write_name,principal_id,state,question)
            VALUES(@id,@c,@v,@t,@r,@w,@f,@mf,@s,@d,@dv,@wn,@p,'requested',@q) ON CONFLICT(id) DO NOTHING
            """;

    static NpgsqlCommand Beginning(AgentAction a, NpgsqlCommand cmd)
    {
        cmd.Parameters.AddWithValue("id", a.Id); cmd.Parameters.AddWithValue("c", a.Connection); cmd.Parameters.AddWithValue("v", a.Verb);
        cmd.Parameters.AddWithValue("t", a.Target);
        cmd.Parameters.Add(new NpgsqlParameter("r", NpgsqlDbType.Text) { Value = (object?)a.Run ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("w", NpgsqlDbType.Uuid) { Value = (object?)a.Work ?? DBNull.Value });
        cmd.Parameters.AddWithValue("f", a.Fingerprint);
        cmd.Parameters.Add(new NpgsqlParameter("mf", NpgsqlDbType.Text) { Value = (object?)a.MessageFingerprint ?? DBNull.Value });
        cmd.Parameters.AddWithValue("s", a.SignIn);
        cmd.Parameters.Add(new NpgsqlParameter("d", NpgsqlDbType.Uuid) { Value = (object?)a.Dashboard ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("dv", NpgsqlDbType.Integer) { Value = (object?)a.DashboardVersion ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("wn", NpgsqlDbType.Text) { Value = (object?)a.WriteName ?? DBNull.Value });
        cmd.Parameters.AddWithValue("p", a.Principal);
        cmd.Parameters.Add(new NpgsqlParameter("q", NpgsqlDbType.Text) { Value = (object?)a.Question ?? DBNull.Value });
        return cmd;
    }

    // Only a native sender holding its session/lead lock may rebuild an action that
    // never reached T3. The same id can then carry the current grants after a restart.
    public async Task<bool> RefreshUnsent(AgentAction action, CancellationToken ct)
    {
        await using var cmd=source.CreateCommand("""
            UPDATE agent_actions SET fingerprint=@f,message_fingerprint=@m
            WHERE id=@id AND connection_id=@c AND principal_id=@p AND sign_in=@sign AND verb=@v AND target=@t
              AND sent_at IS NULL AND attempts=0 AND state IN ('requested','unknown')
            """);
        cmd.Parameters.AddWithValue("id",action.Id); cmd.Parameters.AddWithValue("c",action.Connection);
        cmd.Parameters.AddWithValue("p",action.Principal); cmd.Parameters.AddWithValue("sign",action.SignIn);
        cmd.Parameters.AddWithValue("v",action.Verb); cmd.Parameters.AddWithValue("t",action.Target);
        cmd.Parameters.AddWithValue("f",action.Fingerprint); cmd.Parameters.AddWithValue("m",action.MessageFingerprint!);
        return await cmd.ExecuteNonQueryAsync(ct)==1;
    }

    // Marks an attempt sent, once per send. Refused (false) when the action is no longer open.
    public async Task<bool> Sending(Guid id, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            UPDATE agent_actions SET sent_at=coalesce(sent_at,now()),attempts=attempts+1 WHERE id=@id AND state IN ('requested','unknown')
            """);
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    // Settles or moves an action: only an open one changes. A receipt given is kept; confirmed sets when.
    public async Task<bool> Settle(Guid id, string state, JsonObject? receipt, string? code, string? reason, CancellationToken ct, bool answered = false)
    {
        await using var cmd = source.CreateCommand("""
            UPDATE agent_actions SET state=@s,receipt=coalesce(@rc::jsonb,receipt),code=@code,reason=@reason,
              answered_at=CASE WHEN @answered THEN coalesce(answered_at,now()) ELSE answered_at END,
              confirmed_at=CASE WHEN @s='confirmed' THEN now() ELSE confirmed_at END,checked_at=now()
            WHERE id=@id AND state IN ('requested','queued','unknown')
            """);
        cmd.Parameters.AddWithValue("id", id); cmd.Parameters.AddWithValue("s", state); cmd.Parameters.AddWithValue("answered", answered);
        cmd.Parameters.Add(new NpgsqlParameter("rc", NpgsqlDbType.Text) { Value = (object?)receipt?.ToJsonString() ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("code", NpgsqlDbType.Text) { Value = (object?)code ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("reason", NpgsqlDbType.Text) { Value = (object?)Shortened(reason) ?? DBNull.Value });
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task Checked(Guid id, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("UPDATE agent_actions SET checked_at=now() WHERE id=@id");
        cmd.Parameters.AddWithValue("id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<AgentAction?> Action(Guid id, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"SELECT {ActionColumns} FROM agent_actions WHERE id=@id");
        cmd.Parameters.AddWithValue("id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadAction(reader) : null;
    }

    // Open actions: requested past `olderThan` (an engine that stopped mid-call), queued, or unknown; oldest first. An
    // answer to a question, an archive and its Undo are read back only `olderThan` after they were sent: T3 takes no request
    // id for them and may still be applying one, and a read-back that came too soon would refuse one that lands.
    public async Task<IReadOnlyList<AgentAction>> Open(TimeSpan olderThan, int limit, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"""
            SELECT {ActionColumns} FROM agent_actions
            WHERE state IN ('queued','unknown') AND NOT (verb IN ('answer','archive','unarchive') AND coalesce(sent_at,created_at)>=now()-@age)
              OR state='requested' AND created_at<now()-@age
            ORDER BY created_at LIMIT @n
            """);
        cmd.Parameters.AddWithValue("age", olderThan); cmd.Parameters.AddWithValue("n", limit);
        return await Actions(cmd, ct);
    }

    // The newest actions of these connections, newest first.
    public async Task<IReadOnlyList<AgentAction>> Recent(IReadOnlyCollection<Guid> connections, int limit, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"""
            SELECT {ActionColumns} FROM agent_actions WHERE connection_id=ANY(@c) ORDER BY created_at DESC LIMIT @n
            """);
        cmd.Parameters.AddWithValue("c", connections.ToArray()); cmd.Parameters.AddWithValue("n", limit);
        return await Actions(cmd, ct);
    }

    // The open actions on one target (a thread, or a project for a launch), and the open launches for one work item.
    public async Task<IReadOnlyList<AgentAction>> OpenOn(Guid connection, string? target, Guid? work, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"""
            SELECT {ActionColumns} FROM agent_actions WHERE connection_id=@c AND state IN ('requested','queued','unknown')
              AND (@t::text IS NOT NULL AND target=@t OR @w::uuid IS NOT NULL AND work_id=@w AND verb='launch') ORDER BY created_at
            """);
        cmd.Parameters.AddWithValue("c", connection);
        cmd.Parameters.Add(new NpgsqlParameter("t", NpgsqlDbType.Text) { Value = (object?)target ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("w", NpgsqlDbType.Uuid) { Value = (object?)work ?? DBNull.Value });
        return await Actions(cmd, ct);
    }

    static async Task<IReadOnlyList<AgentAction>> Actions(NpgsqlCommand cmd, CancellationToken ct)
    {
        var found = new List<AgentAction>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) found.Add(ReadAction(reader));
        return found;
    }

    // Typed, so a missing value is a null of its column's type.
    static void Add(NpgsqlBatchCommand cmd, string name, string? value) => Typed(cmd, name, NpgsqlDbType.Text, value);
    static void Add(NpgsqlBatchCommand cmd, string name, int? value) => Typed(cmd, name, NpgsqlDbType.Integer, value);
    static void Add(NpgsqlBatchCommand cmd, string name, DateTimeOffset? value) => Typed(cmd, name, NpgsqlDbType.TimestampTz, value);
    static void Add(NpgsqlBatchCommand cmd, string name, Guid value) => Typed(cmd, name, NpgsqlDbType.Uuid, value);
    static void Add(NpgsqlBatchCommand cmd, string name, bool value) => Typed(cmd, name, NpgsqlDbType.Boolean, value);
    static void Typed(NpgsqlBatchCommand cmd, string name, NpgsqlDbType type, object? value) =>
        cmd.Parameters.Add(new NpgsqlParameter(name, type) { Value = value ?? DBNull.Value });
    static string? S(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    static DateTimeOffset? T(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateTimeOffset>(i);
    static string? Shortened(string? text) => text is null ? null : new string([.. text.Take(300).Select(c => char.IsControl(c) ? ' ' : c)]);
}
