using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace Knowledge.Connectors;

// Dispatch's records (migration 106, docs/dev/dispatch.md): one settings row per T3 (dispatch_settings), the leads
// (dispatch_leads), the approvals and the lead each was handed to (work_approvals), and the log of settings changes,
// decisions and notices (dispatch_log). Plain tables the engine's login reads and writes, here only; approvals change only
// through the database's own functions (dispatch_hand, dispatch_unhand, dispatch_end_ticket and the others of 106).

// PageSettings: whether a page may change this T3's ship rules, lead pins and model pool (migration 109; off unless the
// operator turns it on). GrillPrompt: the first message of a session Projects' Grill it starts on a ticket of this T3, with
// {ticket} where the ticket's id goes (migration 114; null: Grill isn't set up here).
public sealed record DispatchSettings(Guid Connection, string Mode, Guid? Board, IReadOnlyList<string> GrantWrites, string? Brief, string? Orchestrator,
    JsonObject ProjectRules, JsonObject? ModelPool, Guid? ChangedBy, DateTimeOffset ChangedAt, string? Reason, bool PageSettings = false, string? GrillPrompt = null)
{
    public const string Off = "off", Paused = "paused", On = "on";
}

public sealed record DispatchLead(Guid Id, Guid Connection, Guid ProjectId, string Project, string? T3Project, Guid? Request, string Title, string? Thread,
    string State, string Source, string? Scope, bool Accepts, string? BaseRef, bool FromOrigin, string? RequestedMode, string? RuntimeMode,
    string? Provider, string? Model, string? Effort, string? Waiting, DateTimeOffset? WaitingUntil, string? Reason, DateTimeOffset CreatedAt,
    bool ProjectLead = false, Guid? ReportsTo = null, string? PickedTarget = null, string? PickedOption = null, string? PoolRevision = null)
{
    public const string Launching = "launching", Running = "running", Held = "held", Closed = "closed";
}

// An approval in force, with the lead it was handed to and its wait for a model.
public sealed record DispatchApproval(Guid Id, Guid Ticket, Guid ProjectId, string Project, Guid Grant, Guid? Lead, DateTimeOffset? HandedAt,
    string? Waiting, DateTimeOffset? WaitingUntil, int Revision);

// What a ticket says now, as dispatch needs it: its state, project, assignee, its live claim (label and when; never its
// id), the grant in force, whether it waits on other work, its tags and the branch of its open lane.
public sealed record DispatchTicket(Guid Item, Guid? ProjectId, string? Project, string State, string? Assignee, string? ClaimLabel, DateTimeOffset? ClaimedAt,
    DateTimeOffset? ClaimExpires, Guid? Grant, int Revision, bool Blocked, IReadOnlyList<string> Tags, string? Branch);

// A session as observation last saw it, with its newest turn and the instance and model that turn used.
public sealed record DispatchSession(string Thread, string Status, string? Provider, string? Model, string? RuntimeMode, bool Gone, string? Run,
    string? RunStatus, int? Ordinal, DateTimeOffset? RunRequestedAt, string? RunProvider = null, string? RunModel = null);

// A notice not told yet, with the thread its role resolves to now (a lead's, or the T3's orchestrator).
public sealed record DispatchNotice(long Id, string Event, Guid? Ticket, int? Revision, string Role, Guid? Lead, string? Thread, string? LeadState,
    string? Summary, JsonObject? Detail, DateTimeOffset At)
{
    internal string? DeliveryAccount { get; init; }
    internal IReadOnlyList<Guid> NamedRelatedTickets { get; init; } = [];
}

public sealed partial class DispatchStore(NpgsqlDataSource source)
{
    public NpgsqlDataSource Source => source;

    // ---- settings ----

    const string SettingsColumns = "connection_id,mode,board,grant_writes,brief,orchestrator,project_rules::text,model_pool::text,changed_by,changed_at,reason,page_settings,grill_prompt";

    static DispatchSettings ReadSettings(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), G(r, 2), r.GetFieldValue<string[]>(3), S(r, 4), S(r, 5),
        JsonNode.Parse(r.GetString(6)) as JsonObject ?? [], S(r, 7) is { } pool ? JsonNode.Parse(pool) as JsonObject : null, G(r, 8),
        r.GetFieldValue<DateTimeOffset>(9), S(r, 10), r.GetBoolean(11), S(r, 12));

    // Why a page may not change this T3's ship rules, lead pins and model pool now, or null (dispatch_page_allowed,
    // docs/dev/agent-team.md, Settings from a page).
    public async Task<string?> PageAllowed(Guid principal, Guid connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT dispatch_page_allowed(@p,@c)");
        cmd.Parameters.AddWithValue("p", principal); cmd.Parameters.AddWithValue("c", connection);
        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    // Why a page on this T3 may not change the project's rules (another T3 dispatches it, or none does), or null.
    public async Task<string?> PageProject(Guid project, Guid connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT dispatch_page_project(@project,@c)");
        cmd.Parameters.AddWithValue("project", project); cmd.Parameters.AddWithValue("c", connection);
        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    // The T3 that dispatches a project (dispatch_connection_of), or null.
    public async Task<Guid?> ConnectionOf(Guid project, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT dispatch_connection_of(@project)");
        cmd.Parameters.AddWithValue("project", project);
        return await cmd.ExecuteScalarAsync(ct) as Guid?;
    }

    public async Task<DispatchSettings?> Settings(Guid connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"SELECT {SettingsColumns} FROM dispatch_settings WHERE connection_id=@c");
        cmd.Parameters.AddWithValue("c", connection);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadSettings(r) : null;
    }

    public async Task<IReadOnlyList<DispatchSettings>> AllSettings(CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"SELECT {SettingsColumns} FROM dispatch_settings ORDER BY connection_id");
        var found = new List<DispatchSettings>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) found.Add(ReadSettings(r));
        return found;
    }

    // The T3 a command or a write names, or the only one with settings.
    public async Task<DispatchSettings> Only(Guid? connection, CancellationToken ct)
    {
        if (connection is { } named)
            return await Settings(named, ct) ?? throw new ConnectorRefused("Dispatch is not configured for that T3: rhythm dispatch configure --connection <id> sets it up.");
        var all = await AllSettings(ct);
        return all.Count switch
        {
            0 => throw new ConnectorRefused("Dispatch is not configured: rhythm dispatch configure --connection <id> sets it up for a T3."),
            1 => all[0],
            _ => throw new ConnectorRefused("More than one T3 dispatches: name one with --connection <id> (dispatch status lists them)."),
        };
    }

    // A T3's row: made (mode off) or changed. Its board, brief and Good to go writes never change while dispatch is on there;
    // whether a page may change its settings (pageSettings) and Grill's prompt (grillPrompt, or clearGrill) may.
    public async Task<DispatchSettings> Configure(Guid principal, Guid connection, Guid? board, string? brief, bool clearBrief, IReadOnlyList<string>? grantWrites,
        CancellationToken ct, bool? pageSettings = null, string? grillPrompt = null, bool clearGrill = false)
    {
        if (grillPrompt is not null) grillPrompt = GrillPrompt(grillPrompt);
        if (brief is not null && (brief.Length > 1500 || brief.Any(ch => char.IsControl(ch) && ch is not '\n')))
            throw new ConnectorRefused("A brief is at most 1500 characters.");
        if (grantWrites is not null && (grantWrites.Count is 0 or > 8 || grantWrites.Any(w => w.Length is 0 or > 40)))
            throw new ConnectorRefused("Name 1-8 write names of the Projects board's Good to go log.");
        await using var c = await source.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await Write(c, "SELECT pg_advisory_xact_lock(hashtextextended('rhythm-dispatch:'||@c::text,0))", ct, ("c", connection));
        await using (var exists = new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM connector_connections WHERE id=@c AND origin='runtime' AND connector='t3' AND mode<>'disconnected')", c, tx)
            { Parameters = { new("c", connection) } })
            if (await exists.ExecuteScalarAsync(ct) is not true) throw new ConnectorRefused("No connected T3 environment has that id.");
        await using (var on = new NpgsqlCommand("SELECT mode FROM dispatch_settings WHERE connection_id=@c FOR UPDATE", c, tx) { Parameters = { new("c", connection) } })
            if (await on.ExecuteScalarAsync(ct) is DispatchSettings.On && (board is not null || brief is not null || clearBrief || grantWrites is not null))
                throw new ConnectorRefused("Pause dispatch on this T3 before changing its board or brief.");
        if (board is { } b)
            await using (var exists = new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM dashboards WHERE id=@b)", c, tx) { Parameters = { new("b", b) } })
                if (await exists.ExecuteScalarAsync(ct) is not true) throw new ConnectorRefused("No dashboard has that id.");
        await using (var set = new NpgsqlCommand("""
            INSERT INTO dispatch_settings(connection_id,board,brief,grant_writes,page_settings,grill_prompt,changed_by,changed_at)
            VALUES(@c,@b,CASE WHEN @clear THEN NULL ELSE @brief END,coalesce(@w,ARRAY['setDispatch','handoffDispatch']),coalesce(@ps,false),
              CASE WHEN @cg THEN NULL ELSE @gp END,@p,now())
            ON CONFLICT(connection_id) DO UPDATE SET board=coalesce(@b,dispatch_settings.board),
              brief=CASE WHEN @clear THEN NULL ELSE coalesce(@brief,dispatch_settings.brief) END,
              grant_writes=coalesce(@w,dispatch_settings.grant_writes),page_settings=coalesce(@ps,dispatch_settings.page_settings),
              grill_prompt=CASE WHEN @cg THEN NULL ELSE coalesce(@gp,dispatch_settings.grill_prompt) END,changed_by=@p,changed_at=now();
            INSERT INTO dispatch_log(principal_id,event,mode,connection_id,detail)
              SELECT @p,'configured',mode,connection_id,jsonb_build_object('board',board,'brief',brief IS NOT NULL,'grantWrites',to_jsonb(grant_writes),
                'pageSettings',page_settings,'grillPrompt',grill_prompt IS NOT NULL)
              FROM dispatch_settings WHERE connection_id=@c
            """, c, tx))
        {
            set.Parameters.AddWithValue("c", connection);
            set.Parameters.Add(new("b", NpgsqlDbType.Uuid) { Value = (object?)board ?? DBNull.Value });
            set.Parameters.Add(new("brief", NpgsqlDbType.Text) { Value = (object?)brief ?? DBNull.Value });
            set.Parameters.Add(new("w", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = (object?)grantWrites?.ToArray() ?? DBNull.Value });
            set.Parameters.AddWithValue("clear", clearBrief);
            set.Parameters.Add(new("ps", NpgsqlDbType.Boolean) { Value = (object?)pageSettings ?? DBNull.Value });
            set.Parameters.Add(new("gp", NpgsqlDbType.Text) { Value = (object?)grillPrompt ?? DBNull.Value });
            set.Parameters.AddWithValue("cg", clearGrill);
            set.Parameters.AddWithValue("p", principal);
            await set.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return (await Settings(connection, ct))!;
    }

    // Grill's prompt as the column keeps it (migration 114): line ends as \n, at most 4000 characters, no control character but
    // a line end or a tab, and {ticket} at least once, where the ticket's id goes; with every id put in, it is still a
    // launch's first message (T3Runtime.MaxBrief).
    public const int GrillPromptMax = 4000;
    public static string GrillPrompt(string text)
    {
        var prompt = text.Replace("\r\n", "\n").Trim();
        if (prompt.Length is 0 or > GrillPromptMax || prompt.Any(ch => char.IsControl(ch) && ch is not ('\n' or '\t'))
            || prompt.Replace("{ticket}", Guid.Empty.ToString("D")).Length > T3Runtime.MaxBrief)
            throw new ConnectorRefused($"A grill prompt is 1-{GrillPromptMax} characters of text.");
        if (!prompt.Contains("{ticket}", StringComparison.Ordinal))
            throw new ConnectorRefused("A grill prompt names the ticket with {ticket}, where its id goes.");
        return prompt;
    }

    // The mode of one T3's dispatch (dispatch_set_mode, its refusals as they are).
    public async Task<DispatchSettings> SetMode(Guid principal, Guid connection, string mode, string? reason, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT connection_id FROM dispatch_set_mode(@p,@c,@m,@r)");
        cmd.Parameters.AddWithValue("p", principal); cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("m", mode);
        cmd.Parameters.Add(new("r", NpgsqlDbType.Text) { Value = (object?)reason ?? DBNull.Value });
        try { await cmd.ExecuteScalarAsync(ct); }
        catch (PostgresException e) when (e.SqlState is "22023" or "42501") { throw new ConnectorRefused(e.MessageText); }
        return (await Settings(connection, ct))!;
    }

    // The orchestrator's thread (null: none), set by the operator.
    public async Task SetOrchestrator(Guid principal, Guid connection, string? thread, CancellationToken ct)
    {
        if (thread is not null && (thread.Length is 0 or > 400 || thread.Any(char.IsControl))) throw new ConnectorRefused("Name the orchestrator's thread by its id.");
        await using var cmd = source.CreateCommand("""
            WITH k AS (UPDATE dispatch_settings SET orchestrator=@t,changed_by=@p,changed_at=now() WHERE connection_id=@c RETURNING mode)
            INSERT INTO dispatch_log(principal_id,event,mode,connection_id,detail) SELECT @p,'orchestrator',mode,@c,jsonb_build_object('thread',@t::text) FROM k
            """);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("p", principal);
        cmd.Parameters.Add(new("t", NpgsqlDbType.Text) { Value = (object?)thread ?? DBNull.Value });
        if (await cmd.ExecuteNonQueryAsync(ct) == 0) throw new ConnectorRefused("Dispatch is not configured for that T3.");
    }

    // One event of the log.
    public async Task Log(Guid? principal, Guid? connection, string @event, string? reason, JsonObject? detail, CancellationToken ct, Guid? ticket = null,
        Guid? lead = null)
    {
        await using var cmd = source.CreateCommand("""
            INSERT INTO dispatch_log(principal_id,event,mode,reason,detail,connection_id,ticket,lead)
            VALUES(@p,@e,(SELECT mode FROM dispatch_settings WHERE connection_id=@c),@r,@d::jsonb,@c,@t,@l)
            """);
        cmd.Parameters.Add(new("p", NpgsqlDbType.Uuid) { Value = (object?)principal ?? DBNull.Value });
        cmd.Parameters.AddWithValue("e", @event);
        cmd.Parameters.Add(new("r", NpgsqlDbType.Text) { Value = (object?)Cut(reason) ?? DBNull.Value });
        cmd.Parameters.Add(new("d", NpgsqlDbType.Text) { Value = (object?)detail?.ToJsonString() ?? DBNull.Value });
        cmd.Parameters.Add(new("c", NpgsqlDbType.Uuid) { Value = (object?)connection ?? DBNull.Value });
        cmd.Parameters.Add(new("t", NpgsqlDbType.Uuid) { Value = (object?)ticket ?? DBNull.Value });
        cmd.Parameters.Add(new("l", NpgsqlDbType.Uuid) { Value = (object?)lead ?? DBNull.Value });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<JsonObject>> Events(Guid? connection, int limit, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT jsonb_build_object('at',to_char(at AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"'),'event',event,'mode',mode,'reason',reason,'detail',detail)::text
            FROM dispatch_log WHERE kind='event' AND (@c::uuid IS NULL OR connection_id=@c) ORDER BY id DESC LIMIT @n
            """);
        cmd.Parameters.Add(new("c", NpgsqlDbType.Uuid) { Value = (object?)connection ?? DBNull.Value });
        cmd.Parameters.AddWithValue("n", limit);
        var found = new List<JsonObject>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) found.Add((JsonObject)JsonNode.Parse(r.GetString(0))!);
        return found;
    }

    // ---- leads ----

    const string LeadColumns = """
        l.id,l.connection_id,l.project_id,p.slug,l.t3_project,l.request,l.title,l.thread,l.state,l.source,l.scope,l.accepts,l.base_ref,l.from_origin,
        l.requested_mode,l.runtime_mode,l.provider,l.model,l.effort,l.waiting,l.waiting_until,l.reason,l.created_at,l.project_lead,l.reports_to,
        l.picked_target,l.picked_option,l.pool_revision
        """;

    static DispatchLead ReadLead(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3), S(r, 4), G(r, 5), r.GetString(6), S(r, 7),
        r.GetString(8), r.GetString(9), S(r, 10), r.GetBoolean(11), S(r, 12), r.GetBoolean(13), S(r, 14), S(r, 15), S(r, 16), S(r, 17), S(r, 18), S(r, 19),
        T(r, 20), S(r, 21), r.GetFieldValue<DateTimeOffset>(22), r.GetBoolean(23), G(r, 24), S(r, 25), S(r, 26), S(r, 27));

    public async Task<IReadOnlyList<DispatchLead>> Leads(Guid? connection, bool openOnly, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"""
            SELECT {LeadColumns} FROM dispatch_leads l JOIN memory_projects p ON p.id=l.project_id
            WHERE (@c::uuid IS NULL OR l.connection_id=@c) AND (NOT @open OR l.state<>'closed') ORDER BY l.created_at DESC,l.id
            """);
        cmd.Parameters.Add(new("c", NpgsqlDbType.Uuid) { Value = (object?)connection ?? DBNull.Value });
        cmd.Parameters.AddWithValue("open", openOnly);
        var found = new List<DispatchLead>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) found.Add(ReadLead(r));
        return found;
    }

    public async Task<DispatchLead?> Lead(Guid id, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"SELECT {LeadColumns} FROM dispatch_leads l JOIN memory_projects p ON p.id=l.project_id WHERE l.id=@id");
        cmd.Parameters.AddWithValue("id", id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadLead(r) : null;
    }

    // The threads of these leads (null while one has none).
    public async Task<IReadOnlyDictionary<Guid, string?>> LeadThreads(IReadOnlyCollection<Guid> leads, CancellationToken ct)
    {
        var found = new Dictionary<Guid, string?>();
        if (leads.Count == 0) return found;
        await using var cmd = source.CreateCommand("SELECT id,thread FROM dispatch_leads WHERE id=ANY(@l)");
        cmd.Parameters.AddWithValue("l", leads.ToArray());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) found[r.GetGuid(0)] = S(r, 1);
        return found;
    }

    public async Task LeadStarted(Guid lead, string thread, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            UPDATE dispatch_leads SET state='running',thread=@t,waiting=NULL,waiting_until=NULL,reason=NULL WHERE id=@l AND state IN ('launching','held')
            """);
        cmd.Parameters.AddWithValue("l", lead); cmd.Parameters.AddWithValue("t", thread);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task CloseLead(Guid lead, string? reason, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            UPDATE dispatch_leads SET state='closed',closed_at=now(),reason=coalesce(@r,reason),waiting=NULL,waiting_until=NULL WHERE id=@l AND state<>'closed'
            """);
        cmd.Parameters.AddWithValue("l", lead); cmd.Parameters.Add(new("r", NpgsqlDbType.Text) { Value = (object?)Cut(reason) ?? DBNull.Value });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // A lead whose launch outcome is unknown: held with why, its approvals kept, never launched twice.
    public async Task Hold(Guid lead, string reason, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            WITH l AS (UPDATE dispatch_leads SET state='held',reason=@r WHERE id=@l AND state IN ('launching','held') AND reason IS DISTINCT FROM @r
              RETURNING id,connection_id)
            INSERT INTO dispatch_log(event,mode,reason,connection_id,lead,detail)
              SELECT 'held',(SELECT mode FROM dispatch_settings WHERE connection_id=l.connection_id),@r,l.connection_id,l.id,jsonb_build_object('lead',l.id) FROM l
            """);
        cmd.Parameters.AddWithValue("l", lead); cmd.Parameters.AddWithValue("r", Cut(reason)!);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // A launching lead waits for a model: why and until when (null clears it).
    public async Task LeadWaiting(Guid lead, string? waiting, DateTimeOffset? until, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("UPDATE dispatch_leads SET waiting=@w,waiting_until=@u WHERE id=@l AND state='launching'");
        cmd.Parameters.AddWithValue("l", lead);
        cmd.Parameters.Add(new("w", NpgsqlDbType.Text) { Value = (object?)Cut(waiting) ?? DBNull.Value });
        cmd.Parameters.Add(new("u", NpgsqlDbType.TimestampTz) { Value = (object?)until ?? DBNull.Value });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // A launching lead whose launch needs a Full access sign-in (T3Runtime.HeldLaunch): it waits with why and no time,
    // and a new hold is logged once (event waiting), so dispatch status names it. True when it is new.
    public async Task<bool> LeadHeldForSignIn(Guid lead, string reason, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            WITH l AS (UPDATE dispatch_leads SET waiting=@r,waiting_until=NULL WHERE id=@l AND state='launching' AND waiting IS DISTINCT FROM @r
              RETURNING id,connection_id)
            INSERT INTO dispatch_log(event,mode,reason,connection_id,lead,detail)
              SELECT 'waiting',(SELECT mode FROM dispatch_settings WHERE connection_id=l.connection_id),@r,l.connection_id,l.id,jsonb_build_object('lead',l.id) FROM l
            """);
        cmd.Parameters.AddWithValue("l", lead); cmd.Parameters.AddWithValue("r", Cut(reason)!);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    public async Task LeadMode(Guid lead, string requested, string? observed, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("UPDATE dispatch_leads SET requested_mode=coalesce(requested_mode,@q),runtime_mode=coalesce(@o,runtime_mode) WHERE id=@l");
        cmd.Parameters.AddWithValue("l", lead); cmd.Parameters.AddWithValue("q", requested);
        cmd.Parameters.Add(new("o", NpgsqlDbType.Text) { Value = (object?)observed ?? DBNull.Value });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // Each running lead's requested mode and the mode observation saw it run in.
    public async Task<IReadOnlyList<(Guid Lead, string Thread, string Requested, string? Observed)>> LeadModes(Guid connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT l.id,l.thread,l.requested_mode,t.runtime_mode FROM dispatch_leads l
            JOIN agent_threads t ON t.connection_id=l.connection_id AND t.thread_id=l.thread
            WHERE l.connection_id=@c AND l.state='running' AND l.requested_mode IS NOT NULL ORDER BY l.id
            """);
        cmd.Parameters.AddWithValue("c", connection);
        var found = new List<(Guid, string, string, string?)>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) found.Add((r.GetGuid(0), r.GetString(1), r.GetString(2), S(r, 3)));
        return found;
    }

    // ---- approvals ----

    const string ApprovalColumns = "a.id,a.ticket,a.project_id,p.slug,a.grant_id,a.lead,a.handed_at,a.waiting,a.waiting_until,m.revision";

    static DispatchApproval ReadApproval(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3), r.GetGuid(4), G(r, 5), T(r, 6),
        S(r, 7), T(r, 8), r.GetInt32(9));

    // The approvals in force a lead was handed, oldest first.
    public async Task<IReadOnlyList<DispatchApproval>> Approvals(Guid lead, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"""
            SELECT {ApprovalColumns} FROM work_approvals a JOIN memories m ON m.id=a.ticket JOIN memory_projects p ON p.id=a.project_id
            WHERE a.lead=@l AND a.withdrawn_at IS NULL ORDER BY a.given_at,a.ticket
            """);
        cmd.Parameters.AddWithValue("l", lead);
        var found = new List<DispatchApproval>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) found.Add(ReadApproval(r));
        return found;
    }

    // The approval in force of each ticket named.
    public async Task<IReadOnlyDictionary<Guid, DispatchApproval>> ApprovalsOf(IReadOnlyCollection<Guid> tickets, CancellationToken ct)
    {
        var found = new Dictionary<Guid, DispatchApproval>();
        if (tickets.Count == 0) return found;
        await using var cmd = source.CreateCommand($"""
            SELECT {ApprovalColumns} FROM work_approvals a JOIN memories m ON m.id=a.ticket JOIN memory_projects p ON p.id=a.project_id
            WHERE a.ticket=ANY(@t) AND a.withdrawn_at IS NULL AND a.project_id=m.project_id
            """);
        cmd.Parameters.AddWithValue("t", tickets.ToArray());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) { var a = ReadApproval(r); found[a.Ticket] = a; }
        return found;
    }

    public async Task<Guid?> CurrentGrant(Guid item, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT work_current_grant(@i)");
        cmd.Parameters.AddWithValue("i", item);
        return await cmd.ExecuteScalarAsync(ct) is Guid g ? g : null;
    }

    public async Task<string?> Ineligible(Guid item, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT dispatch_ineligible(@i)");
        cmd.Parameters.AddWithValue("i", item);
        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    // The approvals of this T3's projects waiting to be handed to a lead (dispatch_candidates), oldest first.
    public async Task<IReadOnlyList<(Guid Ticket, Guid Approval, Guid ProjectId, string Project, Guid Grant, int Revision, DateTimeOffset? HandedAt)>> Candidates(
        Guid connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT ticket,approval,project_id,project,grant_id,revision,handed_at FROM dispatch_candidates(@c)");
        cmd.Parameters.AddWithValue("c", connection);
        var found = new List<(Guid, Guid, Guid, string, Guid, int, DateTimeOffset?)>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) found.Add((r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3), r.GetGuid(4), r.GetInt32(5), T(r, 6)));
        return found;
    }

    public async Task<IReadOnlyDictionary<Guid, DispatchTicket>> Tickets(IReadOnlyCollection<Guid> items, CancellationToken ct)
    {
        var found = new Dictionary<Guid, DispatchTicket>();
        if (items.Count == 0) return found;
        await using var cmd = source.CreateCommand("""
            SELECT w.memory_id,m.project_id,p.slug,w.state,coalesce(w.assignee_person,w.assignee_label),c.label,c.claimed_at,c.expires_at,
              work_current_grant(w.memory_id),m.revision,EXISTS(SELECT 1 FROM memory_work_waiting(w.memory_id)),m.tags,(work_lane_of(w.memory_id)).branch
            FROM memory_work w JOIN memories m ON m.id=w.memory_id LEFT JOIN memory_projects p ON p.id=m.project_id
            LEFT JOIN memory_work_claims c ON c.memory_id=w.memory_id AND c.expires_at>now()
            WHERE w.memory_id=ANY(@ids)
            """);
        cmd.Parameters.AddWithValue("ids", items.ToArray());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            found[r.GetGuid(0)] = new(r.GetGuid(0), G(r, 1), S(r, 2), r.GetString(3), S(r, 4), S(r, 5), T(r, 6), T(r, 7), G(r, 8), r.GetInt32(9), r.GetBoolean(10),
                r.GetFieldValue<string[]>(11), S(r, 12));
        return found;
    }

    // An approval handed to a lead (dispatch_hand): whether it changed.
    public static async Task<bool> Hand(NpgsqlConnection db, Guid principal, Guid ticket, Guid lead, string how, CancellationToken ct)
    {
        await using var cmd = Sql(db, "SELECT dispatch_hand(@p,@t,@l,@h)", ("p", principal), ("t", ticket), ("l", lead), ("h", how));
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    public async Task<bool> Hand(Guid principal, Guid ticket, Guid lead, string how, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await Hand(db, principal, ticket, lead, how, ct);
    }

    // hold: its lead gave it back (propose), so admission leaves it to the orchestrator until it is handed again.
    public static async Task<bool> Unhand(NpgsqlConnection db, Guid principal, Guid ticket, string reason, CancellationToken ct, bool hold = false)
    {
        await using var cmd = Sql(db, "SELECT dispatch_unhand(@p,@t,@r,@h)", ("p", principal), ("t", ticket), ("r", reason), ("h", hold));
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    public async Task<bool> Unhand(Guid principal, Guid ticket, string reason, CancellationToken ct, bool hold = false)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await Unhand(db, principal, ticket, reason, ct, hold);
    }

    // An approval's arrival waits for a model (why and until when), or no longer (null).
    public async Task Wait(Guid principal, Guid ticket, string? waiting, DateTimeOffset? until, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT dispatch_wait(@p,@t,@w,@u)");
        cmd.Parameters.AddWithValue("p", principal); cmd.Parameters.AddWithValue("t", ticket);
        cmd.Parameters.Add(new("w", NpgsqlDbType.Text) { Value = (object?)waiting ?? DBNull.Value });
        cmd.Parameters.Add(new("u", NpgsqlDbType.TimestampTz) { Value = (object?)until ?? DBNull.Value });
        await cmd.ExecuteScalarAsync(ct);
    }

    // The terminal ends a dispatched ticket (dispatch_end_ticket): what it changed.
    public async Task<JsonObject> EndTicket(Guid principal, Guid ticket, string reason, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT dispatch_end_ticket(@p,@t,@r)::text");
        cmd.Parameters.AddWithValue("p", principal); cmd.Parameters.AddWithValue("t", ticket); cmd.Parameters.AddWithValue("r", reason);
        try { return JsonNode.Parse((string)(await cmd.ExecuteScalarAsync(ct))!)!.AsObject(); }
        catch (PostgresException e) when (e.SqlState is "22023" or "42501") { throw new ConnectorRefused(e.MessageText); }
    }

    // The terminal ends a lead: closed with why; its open launch settled as released; its unstarted approvals given back (the
    // next pass hands them again or asks the orchestrator); its started ones keep it, closed, as a gap the orchestrator
    // routes; its untold notices closed. A second end changes nothing.
    public async Task<JsonObject> EndLead(Guid principal, Guid lead, string reason, CancellationToken ct, string by = "Ended by a person")
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var row = await Lead(lead, ct) ?? throw new ConnectorRefused("No such lead or ticket.");
        if (row.State == DispatchLead.Closed) return new JsonObject { ["lead"] = lead, ["ended"] = false, ["reason"] = "Nothing to end: that lead is closed already." };
        await Write(db, "SELECT pg_advisory_xact_lock(hashtextextended('rhythm-dispatch:'||@c::text,0))", ct, ("c", row.Connection));
        var (moved, closed) = await Retire(db, principal, lead, reason, null, by, ct, closeNotices: false);
        var given = 0;
        foreach (var a in await Rows(db, """
            SELECT a.ticket FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket
            WHERE a.lead=@l AND a.withdrawn_at IS NULL AND w.state NOT IN ('active','review') AND (memory_work_claim(a.ticket)).claim_id IS NULL
              AND (work_lane_of(a.ticket)).id IS NULL ORDER BY a.ticket
            """, ct, ("l", lead)))
            if (await Unhand(db, principal, (Guid)a!["ticket"]!, $"Its lead was ended: {reason}", ct)) given++;
        closed += await Write(db, $"UPDATE dispatch_log SET closed_at=now(),closed_by=@p WHERE kind='notice' AND lead=@l AND told_at IS NULL AND closed_at IS NULL AND {KeptEscalation}",
            ct, ("l", lead), ("p", principal));
        await Write(db, """
            INSERT INTO dispatch_log(principal_id,event,mode,connection_id,lead,reason,detail)
            SELECT @p,'ended',(SELECT mode FROM dispatch_settings WHERE connection_id=l.connection_id),l.connection_id,l.id,left(@r,300),
              jsonb_build_object('lead',l.id,'givenBack',@n) FROM dispatch_leads l WHERE l.id=@l
            """, ct, ("p", principal), ("l", lead), ("r", reason), ("n", given));
        await tx.CommitAsync(ct);
        return new JsonObject { ["lead"] = lead, ["ended"] = true, ["givenBack"] = given, ["noticesClosed"] = closed, ["escalationsMoved"] = moved };
    }

    // A sweep of an ended lead's untold notices keeps each escalation that is with the orchestrator, the lead's own (just sent
    // on) and those it raised: it ends only when every lead it names is closed (MoveEscalations).
    const string KeptEscalation = "NOT (to_role='orchestrator' AND key LIKE 'escalation:%')";

    // A lead ended (dispatch end) or replaced: closed with why; its open launch settled as released (if T3 did start a
    // session, its work is not followed); the escalations it holds sent on (to its successor, else to the orchestrator);
    // with closeNotices, its other untold notices closed (escalations with the orchestrator kept). Returns how many
    // escalations it sent on and how many notices it closed; escalations, when given, gets the decision id of each conflict
    // it sent on.
    internal static async Task<(int Moved, int Closed)> Retire(NpgsqlConnection db, Guid principal, Guid lead, string reason, Guid? successor, string by,
        CancellationToken ct, bool closeNotices = true, List<Guid>? escalations = null)
    {
        var connection = (Guid)(await Rows(db, "SELECT connection_id FROM dispatch_leads WHERE id=@l", ct, ("l", lead)))[0]!["connection_id"]!;
        await Write(db, """
            UPDATE dispatch_leads SET state='closed',closed_at=now(),reason=left(@r,300),waiting=NULL,waiting_until=NULL WHERE id=@l AND state<>'closed';
            UPDATE agent_actions SET state='failed',code='released',reason=@by::text||' in dispatch; if T3 did start a session, its work is not followed.',
              checked_at=now(),receipt=coalesce(receipt,'{}'::jsonb)||jsonb_build_object('releasedBy',@p::text)
            WHERE id=(SELECT request FROM dispatch_leads WHERE id=@l) AND state IN ('requested','queued','unknown')
            """, ct, ("l", lead), ("r", reason), ("p", principal), ("by", by));
        var sent = await ForwardEscalations(db, connection, lead, successor, ct);
        escalations?.AddRange(sent.OfType<Guid>());
        var moved = sent.Count;
        return (moved, closeNotices
            ? await Write(db, $"UPDATE dispatch_log SET closed_at=now(),closed_by=@p WHERE kind='notice' AND lead=@l AND told_at IS NULL AND closed_at IS NULL AND {KeptEscalation}",
                ct, ("l", lead), ("p", principal))
            : 0);
    }

    // The escalations held by a lead that is closed now, or whose thread is gone, archived, or settled while it holds no
    // unfinished ticket (a conflict sent to it, or 098's escalation) are never lost: with a successor (the project lead that replaced it) they go to it, untold;
    // else to the orchestrator, untold, as the unavailable-project-lead case (a conflict becomes lead_unavailable, naming
    // that lead and why), addressed by the lead that raised it. Told or not, while not settled. lead: that one lead, else
    // every such lead of the T3 (the pass). Returns each one moved: its escalation's decision id (null for 098's escalation,
    // which has none).
    internal static async Task<IReadOnlyList<Guid?>> ForwardEscalations(NpgsqlConnection db, Guid connection, Guid? lead, Guid? successor, CancellationToken ct) =>
        await Returned(db, $$"""
            UPDATE dispatch_log n SET told_at=NULL,
              to_role=CASE WHEN @s::uuid IS NULL THEN 'orchestrator' ELSE 'lead' END,
              event=CASE WHEN @s::uuid IS NULL AND n.event='conflict' THEN 'lead_unavailable' ELSE n.event END,
              lead=coalesce(@s::uuid,nullif(n.detail->>'from','')::uuid,n.lead),
              detail=coalesce(n.detail,'{}'::jsonb)||CASE WHEN @s::uuid IS NULL
                THEN jsonb_build_object('projectLead',n.lead::text,'why','its project lead '||n.lead::text||' is unavailable: '||x.why,'forwardedFrom',n.lead::text)
                ELSE jsonb_build_object('projectLead',@s::text,'forwardedFrom',n.lead::text) END
            FROM (SELECT l.id,CASE WHEN l.state='closed' THEN 'it is closed' WHEN t.gone_at IS NOT NULL THEN 'its thread is gone from T3'
                    WHEN t.archived THEN 'its thread is archived'
                    WHEN t.settled AND NOT {{HoldsWork("l.id")}} THEN 'its thread is settled and it holds no unfinished ticket' END AS why
                  FROM dispatch_leads l LEFT JOIN agent_threads t ON t.connection_id=l.connection_id AND t.thread_id=l.thread
                  WHERE l.connection_id=@c AND (@l::uuid IS NULL OR l.id=@l::uuid)) x
            WHERE n.kind='notice' AND n.closed_at IS NULL AND n.to_role='lead' AND n.connection_id=@c
              -- Only what release B sends a project lead: a conflict (keyed by its escalation), or 098's escalation routed to it.
              AND (n.event='conflict' AND n.key LIKE 'escalation:%' OR n.event='lead_escalation' AND n.detail ? 'from')
              AND x.id=n.lead AND x.why IS NOT NULL
            RETURNING CASE WHEN n.key LIKE 'escalation:%' THEN substring(n.key from 12)::uuid END
            """, ct, ("c", connection), ("l", (object?)lead ?? DBNull.Value), ("s", (object?)successor ?? DBNull.Value));

    // Once a pass: escalations held by a lead that closed or whose thread is gone, archived, or settled while it holds no
    // unfinished ticket go on to the orchestrator; an escalation every lead it names (who raised it, and the other lead) is closed is closed by itself,
    // since nobody is left to settle it.
    public async Task MoveEscalations(Guid connection, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await ForwardEscalations(db, connection, null, null, ct);
        await Write(db, """
            UPDATE dispatch_log n SET closed_at=now(),reason='Every lead it names is closed: nobody is left to settle it.'
            WHERE n.kind='notice' AND n.closed_at IS NULL AND n.connection_id=@c AND n.key LIKE 'escalation:%'
              AND n.event IN ('conflict','release','lead_unavailable')
              AND NOT EXISTS(SELECT 1 FROM dispatch_leads x WHERE x.state<>'closed'
                AND x.id IN (nullif(n.detail->>'from','')::uuid,nullif(n.detail->>'other','')::uuid))
            """, ct, ("c", connection));
    }

    // The launching leads that could never start (none of their tickets is Ready with no claim or assignee: each started,
    // claimed or finished) and sent no launch, made more than a wait ago.
    public async Task<IReadOnlyList<Guid>> Unstartable(Guid connection, TimeSpan wait, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return [.. (await Rows(db, $"""
            SELECT l.id FROM dispatch_leads l WHERE l.connection_id=@c AND l.state='launching' AND l.created_at<now()-@w
              AND NOT EXISTS(SELECT 1 FROM agent_actions s WHERE s.id=l.request AND s.sent_at IS NOT NULL)
              AND NOT EXISTS(SELECT 1 FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket
                WHERE a.lead=l.id AND a.withdrawn_at IS NULL AND {ReadyWork})
            ORDER BY l.created_at
            """, ct, ("c", connection), ("w", wait))).Select(r => (Guid)r!["id"]!)];
    }

    // A ticket a lead's launch could start: the approval in force, Ready, no assignee or live claim (one waiting on other
    // work starts once that is done). StartableWork: and waiting on nothing, as LaunchLead reads it now. Over
    // work_approvals a and memory_work w.
    internal const string ReadyWork = """
        a.grant_id=work_current_grant(a.ticket) AND w.state='ready' AND w.assignee_person IS NULL AND w.assignee_label IS NULL
          AND NOT EXISTS(SELECT 1 FROM memory_work_claims c WHERE c.memory_id=a.ticket AND c.expires_at>now())
        """;
    internal const string StartableWork = ReadyWork + " AND NOT EXISTS(SELECT 1 FROM memory_work_waiting(a.ticket))";

    // Whether a lead holds an unfinished ticket: an approval in force handed to it whose ticket is not Done or Cancelled (the
    // test that keeps a lead open, Dispatcher.CloseFinished). While it does, its T3 thread being settled keeps it from
    // nothing: a message still reaches a settled thread (docs/dev/dispatch.md, Leads; migration 123's view reads the same).
    // lead: the SQL naming the lead's id.
    internal static string HoldsWork(string lead) => $"""
        EXISTS(SELECT 1 FROM work_approvals ha JOIN memory_work hw ON hw.memory_id=ha.ticket
          WHERE ha.lead={lead} AND ha.withdrawn_at IS NULL AND hw.state NOT IN ('done','cancelled'))
        """;

    internal static async Task<bool> Holds(NpgsqlConnection db, Guid lead, CancellationToken ct) =>
        (bool?)(await Rows(db, $"SELECT {HoldsWork("@l")} AS holds", ct, ("l", lead)))[0]?["holds"] == true;

    // Whether a lead holds a ticket its launch can start.
    internal static async Task<bool> CanStart(NpgsqlConnection db, Guid lead, CancellationToken ct) =>
        (await Rows(db, $"""
            SELECT 1 FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket WHERE a.lead=@l AND a.withdrawn_at IS NULL AND {StartableWork} LIMIT 1
            """, ct, ("l", lead))).Count > 0;

    // A held lead settled by the thread a person found T3 started for it.
    public async Task<bool> Bind(Guid principal, Guid lead, string thread, CancellationToken ct)
    {
        if (thread.Length is 0 or > 400 || thread.Any(char.IsControl)) throw new ConnectorRefused("Name the lead's thread by its id.");
        await using var cmd = source.CreateCommand("""
            WITH l AS (UPDATE dispatch_leads SET state='running',thread=@t,reason=NULL,waiting=NULL,waiting_until=NULL WHERE id=@l AND state='held'
              RETURNING id,connection_id)
            INSERT INTO dispatch_log(principal_id,event,mode,connection_id,lead,detail)
              SELECT @p,'bound',(SELECT mode FROM dispatch_settings WHERE connection_id=l.connection_id),l.connection_id,l.id,jsonb_build_object('thread',@t::text) FROM l
            """);
        cmd.Parameters.AddWithValue("l", lead); cmd.Parameters.AddWithValue("t", thread); cmd.Parameters.AddWithValue("p", principal);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
    }

    // The owner appoints a lead by hand (dispatch_appoint_owner): the lead's id. Its place in the project is set in the same
    // transaction (Relate): a lead it makes, or an older open one it reuses that has none, gets one; one that has one keeps it.
    public async Task<Guid> AppointOwner(Guid principal, Guid connection, Guid ticket, int revision, string thread, string reference, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT dispatch_appoint_owner(@p,@c,@t,@rev,@th,@ref)", db);
        cmd.Parameters.AddWithValue("p", principal); cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", ticket);
        cmd.Parameters.AddWithValue("rev", revision); cmd.Parameters.AddWithValue("th", thread); cmd.Parameters.AddWithValue("ref", reference);
        Guid lead;
        try { lead = (Guid)(await cmd.ExecuteScalarAsync(ct))!; }
        catch (PostgresException e) when (e.SqlState is "22023" or "42501") { throw new ConnectorRefused(e.MessageText); }
        await Relate(db, lead, ct);
        await tx.CommitAsync(ct);
        return lead;
    }

    // ---- the project lead (docs/dev/dispatch.md, The project lead) ----

    // A lead's place in its project, set in the transaction that makes it: the first open lead of a project on a T3 is its
    // project lead (event project_lead), every later one reports to it. A lead that has either keeps it, so a retry or a
    // reused row changes nothing; an open lead made before migration 107 (neither) gets one now. Under the project's lock,
    // and the unique index keeps two open project leads of one project apart even across two engines.
    internal static async Task Relate(NpgsqlConnection db, Guid lead, CancellationToken ct)
    {
        var row = (await Rows(db, "SELECT connection_id,project_id FROM dispatch_leads WHERE id=@l AND state<>'closed'", ct, ("l", lead))).FirstOrDefault()
            ?? throw new ConnectorRefused("That lead is closed.");
        await Write(db, "SELECT pg_advisory_xact_lock(hashtextextended('rhythm-dispatch-project:'||@c::text||':'||@p::text,0))", ct,
            ("c", (Guid)row["connection_id"]!), ("p", (Guid)row["project_id"]!));
        await Write(db, """
            WITH me AS (SELECT id,connection_id,project_id FROM dispatch_leads WHERE id=@l AND state<>'closed' AND NOT project_lead AND reports_to IS NULL FOR UPDATE),
              pl AS (SELECT x.id FROM dispatch_leads x JOIN me ON x.connection_id=me.connection_id AND x.project_id=me.project_id
                WHERE x.project_lead AND x.state<>'closed' AND x.id<>me.id),
              made AS (UPDATE dispatch_leads l SET project_lead=NOT EXISTS(SELECT 1 FROM pl),reports_to=(SELECT id FROM pl)
                FROM me WHERE l.id=me.id RETURNING l.id,l.connection_id,l.project_id,l.project_lead)
            INSERT INTO dispatch_log(event,mode,connection_id,lead,detail)
            SELECT 'project_lead',(SELECT mode FROM dispatch_settings WHERE connection_id=m.connection_id),m.connection_id,m.id,
              jsonb_build_object('lead',m.id,'project',m.project_id) FROM made m WHERE m.project_lead
            """, ct, ("l", lead));
        // A new project lead also takes the project's open leads whose project lead closed.
        await Write(db, """
            UPDATE dispatch_leads r SET reports_to=me.id FROM dispatch_leads me
            WHERE me.id=@l AND me.project_lead AND me.state<>'closed' AND r.connection_id=me.connection_id AND r.project_id=me.project_id
              AND r.state<>'closed' AND r.id<>me.id AND EXISTS(SELECT 1 FROM dispatch_leads x WHERE x.id=r.reports_to AND x.state='closed')
            """, ct, ("l", lead));
    }

    // The project lead of a project on a T3: its open one, else the newest lead that was one (closed since), else null.
    public async Task<DispatchLead?> ProjectLead(Guid connection, Guid project, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"""
            SELECT {LeadColumns} FROM dispatch_leads l JOIN memory_projects p ON p.id=l.project_id
            WHERE l.connection_id=@c AND l.project_id=@p AND l.project_lead ORDER BY (l.state<>'closed') DESC,l.created_at DESC,l.id LIMIT 1
            """);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("p", project);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadLead(r) : null;
    }

    // Whether a project lead can take a conflict now, and if not why: closed or held, its thread gone, archived, or settled
    // while it holds no unfinished ticket, or not observed in the last five minutes. One launching, waiting for usage or
    // holding a question for the owner is available: its notice waits for it.
    public async Task<(bool Available, string? Why)> Available(DispatchLead lead, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        var t = lead.Thread is { } thread
            ? (await Rows(db, "SELECT gone_at IS NOT NULL AS gone,archived,settled,observed_at FROM agent_threads WHERE connection_id=@c AND thread_id=@t", ct,
                ("c", lead.Connection), ("t", thread))).FirstOrDefault() as JsonObject
            : null;
        var why = DispatchRouting.Unavailable(lead.State, lead.Thread is null ? null : new DispatchRouting.ThreadSeen(
            t is null, (bool?)t?["gone"] == true, (bool?)t?["archived"] == true, (bool?)t?["settled"] == true, (DateTimeOffset?)t?["observed_at"]), now,
            lead.State != DispatchLead.Launching || await CanStart(db, lead.Id, ct), await Holds(db, lead.Id, ct));
        return (why is null, why);
    }

    // ---- the pass's database steps ----

    // dispatch_follow: Review, interruptions, waits and renewals of one T3's dispatched tickets, each told once.
    public async Task<JsonObject> Follow(Guid principal, Guid connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT dispatch_follow(@p,@c)::text");
        cmd.Parameters.AddWithValue("p", principal); cmd.Parameters.AddWithValue("c", connection);
        return JsonNode.Parse((string)(await cmd.ExecuteScalarAsync(ct))!)!.AsObject();
    }

    // The threads each open lane of this T3 is worked in, as observed (work_lane_observe).
    public async Task ObserveLanes(Guid connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT work_lane_observe(@c)");
        cmd.Parameters.AddWithValue("c", connection);
        await cmd.ExecuteScalarAsync(ct);
    }

    // dispatch_pin_breach: how many claims a require pin's backstop ended.
    public async Task<int> PinBreach(Guid principal, Guid connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT dispatch_pin_breach(@p,@c)");
        cmd.Parameters.AddWithValue("p", principal); cmd.Parameters.AddWithValue("c", connection);
        return (int)(await cmd.ExecuteScalarAsync(ct))!;
    }

    // dispatch_renew of one ticket: renewed, or why not.
    public async Task<string> Renew(Guid principal, Guid connection, Guid ticket, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT dispatch_renew(@p,@c,@t)");
        cmd.Parameters.AddWithValue("p", principal); cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", ticket);
        return (string)(await cmd.ExecuteScalarAsync(ct))!;
    }

    // Auto-approval of one T3's projects (dispatch_auto_approve): how many it approved; none unless dispatch is on there.
    public async Task<int> AutoApprove(Guid connection, CancellationToken ct)
    {
        await using var c = await source.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT dispatch_auto_approve(@c)", c, tx) { Parameters = { new("c", connection) } };
        try
        {
            var issued = (int)(await cmd.ExecuteScalarAsync(ct))!;
            await tx.CommitAsync(ct);
            return issued;
        }
        catch (PostgresException e) when (e.SqlState == "22023") { return 0; }
    }

    // ---- the project's rules ----

    // A project's rules as one T3 keeps them, by project id.
    public async Task<JsonObject> Rules(Guid? connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT coalesce(jsonb_object_agg(r.key,r.value),'{}')::text FROM dispatch_settings s CROSS JOIN LATERAL jsonb_each(s.project_rules) r
            WHERE @c::uuid IS NULL OR s.connection_id=@c
            """);
        cmd.Parameters.Add(new("c", NpgsqlDbType.Uuid) { Value = (object?)connection ?? DBNull.Value });
        return JsonNode.Parse((string)(await cmd.ExecuteScalarAsync(ct))!)!.AsObject();
    }

    // The permission mode a project's leads ask for: full-access unless its rule says lower; with what set it.
    public async Task<(string Mode, string Source)> Mode(Guid project, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT dispatch_rule(@p,'mode')#>>'{}'");
        cmd.Parameters.AddWithValue("p", project);
        return await cmd.ExecuteScalarAsync(ct) is string mode && Array.IndexOf(T3Runtime.RuntimeModes, mode) >= 0 ? (mode, "rule") : ("full-access", "default");
    }

    // Whether a project's lead may merge and deploy without asking (its rule; absent means no).
    public async Task<bool> Ship(Guid project, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT coalesce(dispatch_rule(@p,'ship')='true'::jsonb,false)");
        cmd.Parameters.AddWithValue("p", project);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    // The ship rule of a ticket's project, or none for a ticket in no project.
    public async Task<bool?> ShipFor(Guid item, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT coalesce(dispatch_rule(m.project_id,'ship')='true'::jsonb,false) FROM memories m WHERE m.id=@i AND m.project_id IS NOT NULL");
        cmd.Parameters.AddWithValue("i", item);
        return await cmd.ExecuteScalarAsync(ct) is bool b ? b : null;
    }

    // The projects of one slug (two subjects may each have one).
    public async Task<IReadOnlyList<Guid>> ProjectsNamed(string slug, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT id FROM memory_projects WHERE slug=@s ORDER BY created_at,id");
        cmd.Parameters.AddWithValue("s", slug);
        var found = new List<Guid>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) found.Add(r.GetGuid(0));
        return found;
    }

    // ---- sessions ----

    // A session's observed state and its newest turn.
    public async Task<DispatchSession?> Session(Guid connection, string thread, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT t.thread_id,t.status,t.provider,t.model,t.runtime_mode,t.gone_at IS NOT NULL OR t.archived,r.run_id,r.status,r.ordinal,r.requested_at,
              r.provider,r.model
            FROM agent_threads t LEFT JOIN LATERAL (SELECT * FROM agent_turns x WHERE x.connection_id=t.connection_id AND x.thread_id=t.thread_id
              ORDER BY x.ordinal DESC NULLS LAST,x.requested_at DESC NULLS LAST LIMIT 1) r ON true
            WHERE t.connection_id=@c AND t.thread_id=@t
            """);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", thread);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new(r.GetString(0), r.GetString(1), S(r, 2), S(r, 3), S(r, 4), r.GetBoolean(5), S(r, 6), S(r, 7),
            r.IsDBNull(8) ? null : r.GetInt32(8), T(r, 9), S(r, 10), S(r, 11)) : null;
    }

    // A turn's place in its session and how it ended, as observed.
    public async Task<(int? Ordinal, string Status)?> RunOf(Guid connection, string run, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT ordinal,status FROM agent_turns WHERE connection_id=@c AND run_id=@r");
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("r", run);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? (r.IsDBNull(0) ? null : r.GetInt32(0), r.GetString(1)) : null;
    }

    // The approvals a followed thread's work carries: a lead's own, a worker's (the dispatched tickets of the open lanes it
    // works in), each with its lead.
    public async Task<IReadOnlyList<(Guid Ticket, Guid Lead, int Revision)>> Carried(string role, string thread, Guid connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT DISTINCT a.ticket,a.lead,m.revision FROM work_approvals a JOIN dispatch_leads l ON l.id=a.lead JOIN memories m ON m.id=a.ticket
            WHERE a.withdrawn_at IS NULL AND l.connection_id=@c AND l.state<>'closed' AND (
              @role='lead' AND l.thread=@t
              OR @role='worker' AND dispatch_thread(@c,@t)
                AND EXISTS(SELECT 1 FROM work_lanes x WHERE x.state='open' AND x.connection_id=@c AND @t=ANY(x.threads) AND a.ticket=ANY(x.tickets)))
            ORDER BY a.ticket
            """);
        cmd.Parameters.AddWithValue("role", role); cmd.Parameters.AddWithValue("t", thread); cmd.Parameters.AddWithValue("c", connection);
        var found = new List<(Guid, Guid, int)>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) found.Add((r.GetGuid(0), r.GetGuid(1), r.GetInt32(2)));
        return found;
    }

    // The tickets in Review among these that a worker thread reworks: the ticket's claim now is a dispatched claim that
    // thread made (as Rhythm read it from T3), or, its thread not read yet, one made before the thread's open usage-limit
    // move while the thread works the ticket's lane (as migration 116 holds a nudge for it). A claim's end does not end the
    // rework (the worker claims again when it is continued); a lead's own verifying claim, or no claim (a closing report
    // ends it), is no rework.
    public async Task<IReadOnlySet<Guid>> Reworked(Guid connection, string thread, IReadOnlyCollection<Guid> tickets, CancellationToken ct)
    {
        var found = new HashSet<Guid>();
        if (tickets.Count == 0) return found;
        await using var cmd = source.CreateCommand("""
            SELECT c.memory_id FROM memory_work_claims c JOIN memory_work w ON w.memory_id=c.memory_id AND w.state='review'
            LEFT JOIN dispatch_claim_threads h ON h.claim_id=c.claim_id AND h.memory_id=c.memory_id AND h.connection_id=@c AND h.thread IS NOT NULL
            WHERE c.memory_id=ANY(@ids) AND c.label LIKE 'T3 dispatch/%'
              AND (h.thread=@t OR h.thread IS NULL
                AND EXISTS(SELECT 1 FROM model_moves r WHERE r.connection_id=@c AND r.thread=@t AND r.role='worker' AND r.why='limit'
                  AND r.state IN ('waiting','sent') AND c.claimed_at<=r.created_at)
                AND EXISTS(SELECT 1 FROM work_lanes l WHERE l.state='open' AND l.connection_id=@c AND c.memory_id=ANY(l.tickets) AND @t=ANY(l.threads)))
            """);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", thread); cmd.Parameters.AddWithValue("ids", tickets.ToArray());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) found.Add(r.GetGuid(0));
        return found;
    }

    // ---- helpers ----

    internal static NpgsqlCommand Sql(NpgsqlConnection db, string sql, params (string Name, object? Value)[] args)
    {
        var command = new NpgsqlCommand(sql, db);
        foreach (var (name, value) in args) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    internal static async Task<int> Write(NpgsqlConnection db, string sql, CancellationToken ct, params (string, object?)[] args)
    {
        await using var cmd = Sql(db, sql, args);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    // A write that returns one uuid (or null) per row it changed.
    internal static async Task<IReadOnlyList<Guid?>> Returned(NpgsqlConnection db, string sql, CancellationToken ct, params (string, object?)[] args)
    {
        await using var cmd = Sql(db, sql, args);
        var found = new List<Guid?>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) found.Add(r.IsDBNull(0) ? null : r.GetGuid(0));
        return found;
    }

    internal static async Task<JsonArray> Rows(NpgsqlConnection db, string sql, CancellationToken ct, params (string, object?)[] args)
    {
        await using var cmd = Sql(db, $"SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]')::text FROM ({sql}) q", args);
        return JsonNode.Parse((string)(await cmd.ExecuteScalarAsync(ct))!)!.AsArray();
    }

    internal static string? Cut(string? text) => text is null ? null : text.Length <= 300 ? text
        : text[..(char.IsHighSurrogate(text[298]) ? 298 : 299)] + "…";
    static string? S(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    static Guid? G(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetGuid(i);
    static DateTimeOffset? T(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateTimeOffset>(i);
}
