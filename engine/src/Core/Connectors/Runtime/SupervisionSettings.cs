using System.Text.Json.Nodes;

namespace Knowledge.Connectors;

// Proactive supervision's settings (docs/dev/dispatch.md, Proactive supervision): the orchestrator's periodic reviews and
// automatic archive of finished managed sessions. Two ways change them under the same rules: the operator's command
// (rhythm dispatch supervision) and Agent Team's switches (the page's dispatch write, AgentTeamSupervision.cs), a person's
// app login where page settings allow it (dispatch_page_allowed). An agent's login is refused both. The one-exact-thread
// archive stays the operator's.
public sealed partial class DispatchStore
{
    public const int ReviewMinutesLeast = 10, ReviewMinutesMost = 10080, GraceMinutesLeast = 1, GraceMinutesMost = 525600, GraceAllSessions = 1440;

    public async Task SetSupervision(Guid principal, Guid connection, bool? review, int? cadence, string? archive, int? grace, CancellationToken ct)
    {
        if (cadence is < ReviewMinutesLeast or > ReviewMinutesMost || grace is < GraceMinutesLeast or > GraceMinutesMost)
            throw new ConnectorRefused("Review cadence is 10–10080 minutes; archive grace is 1–525600 minutes.");
        if (archive is not null && (string.IsNullOrWhiteSpace(archive) || archive.Length > 400 || archive.Any(char.IsControl)))
            throw new ConnectorRefused("Archive takes off, all, or one exact managed thread id.");
        await using var db = await source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Write(db, "SELECT pg_advisory_xact_lock(hashtextextended('rhythm-dispatch:'||@c::text,0))", ct, ("c", connection));
        // Who asks: the operator, or a person's app login on a page (page: why it may not, or null). Any other login (an
        // agent's, a system login that is not the operator) is refused as before.
        var row = (await Rows(db, """
            SELECT archive_enabled,archive_minutes,archive_only,
              EXISTS(SELECT FROM principals WHERE id=@p AND enabled AND role='system' AND name='dispatch-operator') AS operator,
              EXISTS(SELECT FROM principals WHERE id=@p AND enabled AND role='app') AS app,dispatch_page_allowed(@p,@c) AS page
            FROM dispatch_settings s WHERE connection_id=@c FOR UPDATE
            """, ct, ("c", connection), ("p", principal))).FirstOrDefault();
        var by = row is null ? null : (bool)row["operator"]! ? "operator" : (bool)row["app"]! ? "page" : null;
        if (row is null || by is null)
            throw new ConnectorRefused("Only the host operator, or a person on Agent Team where page settings allow it, configures supervision on an existing dispatch connection.");
        if (by == "page" && (string?)row["page"] is { } why) throw new ConnectorRefused(why);
        if (by == "page" && archive is not (null or "all" or "off"))
            throw new ConnectorRefused("Automatic archive of one exact session is set on the engine's host: rhythm dispatch supervision --archive <thread>.");
        bool enabled = archive is null ? (bool)row["archive_enabled"]! : archive != "off";
        var only = archive switch { null => (string?)row["archive_only"], "all" or "off" => null, _ => archive };
        if (enabled && only is null && (grace ?? (int)row["archive_minutes"]!) < GraceAllSessions)
            throw new ConnectorRefused("Automatic archive across sessions needs at least one day of grace. A shorter grace requires one exact session.");
        await Write(db, """
            UPDATE dispatch_settings SET review_enabled=coalesce(@review,review_enabled),review_minutes=coalesce(@cadence,review_minutes),
              review_next=CASE WHEN @review::boolean IS NOT NULL OR @cadence::integer IS NOT NULL THEN NULL ELSE review_next END,
              archive_enabled=@enabled,archive_minutes=coalesce(@grace,archive_minutes),archive_only=@only
            WHERE connection_id=@c
            """, ct, ("review",review), ("cadence",cadence), ("enabled",enabled), ("grace",grace), ("only",only), ("c",connection));
        if (review == false)
            await Write(db, """
                UPDATE dispatch_log SET closed_at=now(),closed_by=@p WHERE connection_id=@c AND event IN ('supervision','alignment')
                  AND kind='notice' AND told_at IS NULL AND closed_at IS NULL
                """, ct, ("c",connection), ("p",principal));
        await Write(db, """
            INSERT INTO dispatch_log(connection_id,principal_id,event,detail)
            SELECT connection_id,@p,'supervision_settings',jsonb_build_object('review',review_enabled,'minutes',review_minutes,
              'archive',archive_enabled,'only',archive_only,'grace',archive_minutes,'by',@by::text) FROM dispatch_settings WHERE connection_id=@c
            """, ct, ("p",principal), ("c",connection), ("by",by));
        await tx.CommitAsync(ct);
    }

    internal async Task<JsonArray> HygieneHistory(Guid connection, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await Rows(db, """
            SELECT h.thread_id AS thread,h.reason,h.checked_at AS at,
              CASE WHEN a.state='confirmed' AND NOT t.archived AND t.gone_at IS NULL THEN 'restored' ELSE a.state END AS state,
              (a.state='confirmed' AND t.archived AND NOT EXISTS(SELECT FROM agent_actions back WHERE back.connection_id=h.connection_id
                AND back.target=h.thread_id AND back.verb='unarchive' AND back.created_at>a.created_at
                AND back.state IN ('confirmed','requested','queued','unknown'))) AS undo
            FROM dispatch_hygiene h JOIN agent_threads t USING(connection_id,thread_id)
            JOIN connector_connections c ON c.id=h.connection_id AND c.settings->'projects'->t.project_id->>'collection'=t.collection
            JOIN memory_projects p ON p.slug=t.collection AND p.subject_id='household' AND NOT p.held AND p.status='active'
            LEFT JOIN agent_actions a ON a.connection_id=h.connection_id AND a.target=h.thread_id AND a.write_name='managedArchive'
            WHERE h.connection_id=@c AND dispatch_connection_of(p.id)=h.connection_id
            ORDER BY (a.state='confirmed' AND t.archived) DESC NULLS LAST,h.checked_at DESC
            """, ct, ("c", connection));
    }

    public async Task<JsonObject> SupervisionStatus(Guid connection, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return (await Rows(db, """
            SELECT s.review_enabled AS enabled,s.review_minutes AS minutes,s.archive_enabled AS archive,s.archive_only AS "archiveOnly",
              s.archive_minutes AS grace,s.review_next AS "next",sent.told_at AS sent,assessment.at AS reviewed,assessment.choice->>'finding' AS finding,
              EXISTS(SELECT FROM dispatch_log n WHERE n.connection_id=s.connection_id AND n.event='supervision'
                AND n.told_at IS NULL AND n.closed_at IS NULL) AS pending
            FROM dispatch_settings s
            LEFT JOIN LATERAL (SELECT n.told_at FROM dispatch_log n WHERE n.connection_id=s.connection_id AND n.event='supervision'
              AND n.told_at IS NOT NULL ORDER BY n.id DESC LIMIT 1) sent ON true
            LEFT JOIN LATERAL (SELECT d.at,d.choice FROM dispatch_log d WHERE d.connection_id=s.connection_id AND d.kind='decision'
              AND d.event='assessment' ORDER BY d.id DESC LIMIT 1) assessment ON true
            WHERE s.connection_id=@c
            """, ct, ("c",connection))).OfType<JsonObject>().Single();
    }
}

