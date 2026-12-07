using System.Text.Json;
using System.Text.Json.Nodes;

namespace Knowledge.Connectors;

public sealed partial class T3Runtime
{
    internal const string ManagedArchive = "managedArchive";

    // Settled here means finished and quiet, never T3's own settled flag: Rhythm never sets that, and T3 often leaves a
    // finished lead's thread unsettled (migration 143). Dispatch's close of the lead and its verified tickets say the work
    // ended; this read says the session has been idle, unused and unheld throughout the grace. Require explicit negative
    // observations for every T3 hold; absent fields on an older server leave the thread for review.
    internal static bool SettledForArchive(JsonElement t, string thread, string project, string? run, DateTimeOffset cutoff)
    {
        bool Is(string key, JsonValueKind kind) => t.TryGetProperty(key, out var v) && v.ValueKind == kind;
        bool Zero(string key) => t.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n == 0;
        return T3Client.Text(t, "threadId") == thread && T3Client.Text(t, "projectId") == project
            && T3Client.Text(t, "creationSource") == "mcp" && T3Client.Text(t, "createdBy") is "agent" or "system"
            && T3Client.Text(t, "status") is "idle" or "completed" && Is("activeRunId", JsonValueKind.Null)
            && t.TryGetProperty("latestRunId", out _) && T3Client.Text(t, "latestRunId") == run
            && At(T3Client.Text(t, "updatedAt")) is { } updated && updated <= cutoff
            && Is("pinned", JsonValueKind.False) && Is("archived", JsonValueKind.False) && Is("snoozed", JsonValueKind.False)
            && Is("blockedOnThreadWait", JsonValueKind.False) && Zero("pendingRequestCount") && Zero("openPullRequestCount")
            && t.TryGetProperty("pendingBackgroundTasks", out var tasks) && tasks.ValueKind == JsonValueKind.Array && tasks.GetArrayLength() == 0;
    }

    // Only the engine pass calls this. It cannot name a thread, interrupt a run, withdraw a grant,
    // close a lane or end a claim. The owner's connection policy chooses the eligible set.
    internal async Task ArchiveSettled(Guid principal, Connection connection, CancellationToken ct)
    {
        if (Capabilities(connection)["archive"]?["supported"]?.GetValue<bool>() != true || Stale(connection, Now)
            || connection.HealthState is not ("ok" or "unchecked")) return;
        await using var db = await agents.Source.OpenConnectionAsync(ct);
        if ((await DispatchStore.Rows(db, "SELECT 1 FROM dispatch_settings WHERE connection_id=@c AND mode='on' AND archive_enabled",
            ct, ("c", connection.Id))).Count == 0) return;
        await ListForReview(db, connection.Id, ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await DispatchStore.Write(db, "SELECT pg_advisory_xact_lock(hashtextextended('rhythm-dispatch:'||@c::text,0))", ct, ("c", connection.Id));
        var policy = await DispatchStore.Rows(db, """
            SELECT archive_minutes FROM dispatch_settings WHERE connection_id=@c AND mode='on' AND archive_enabled FOR UPDATE
            """, ct, ("c", connection.Id));
        if (policy.Count == 0) return;
        // A session read in T3 in the last half hour waits; one only listed for review is read at once when it qualifies.
        var rows = await DispatchStore.Rows(db, """
            SELECT v.* FROM dispatch_archive_candidates v LEFT JOIN dispatch_hygiene h USING(connection_id,thread_id)
            WHERE v.connection_id=@c AND (h.checked_at IS NULL OR h.kind<>'read' OR h.checked_at<now()-interval '30 minutes')
            ORDER BY v.last_activity,v.thread_id LIMIT 1
            """, ct, ("c", connection.Id));
        if (rows.FirstOrDefault() is not { } row) return;
        var thread = (string)row["thread_id"]!;
        var project = (string)row["project_id"]!;
        var grace = (int)row["archive_minutes"]!;
        string? reason = null;
        JsonElement read = default;
        try
        {
            read = await t3.Call(await Session(connection, ct), "t3_thread_read", new JsonObject
                { ["threadId"] = thread, ["limit"] = 1, ["maxCharsPerItem"] = 1, ["runLimit"] = 1 }, ct);
        }
        catch (Exception e) when (e is RuntimeCallFailed or ConnectorRefused)
        { reason = "Review manually: T3 could not confirm the exact session."; }
        // The lead's own thread, or a session its tree started: T3 must still show it under the same parent.
        if (read.ValueKind != JsonValueKind.Object || !read.TryGetProperty("thread", out var fresh) || fresh.ValueKind != JsonValueKind.Object
            || !InLead(read, project, (string?)row["parent_thread"] ?? (string)row["lead_thread"]!, thread)
            || !SettledForArchive(fresh, thread, project, (string?)row["latest_run_id"], Now.AddMinutes(-grace)))
            reason ??= "Review manually: T3 did not confirm an idle, unused session throughout the grace period.";
        else if (T3Client.Text(fresh, "runtimeMode") is not { } mode || AboveSignIn(connection, mode) || Holding(connection.Id, thread)
            || T3Client.Text(fresh, "providerInstanceId") != (string?)row["provider"] || T3Client.Text(fresh, "model") != (string?)row["model"])
            reason = "Review manually: the session's account, permission or human wait changed.";
        else if (ModelPool.LimitOn(await new ModelStore(agents.Source).Limits(connection.Id, ct), (string?)row["provider"] ?? "",
            (string?)row["model"] ?? "", Now) is not null)
            reason = "Waiting for account capacity.";
        else
        {
            var held = await Holdings([connection.Id], await agents.Claimed([connection.Id], null, ct), ct, db: db);
            if (held.ContainsKey((connection.Id, thread))) reason = "The session still holds work.";
        }
        var scope = await DispatchStore.Rows(db, """
            SELECT thread_id FROM dispatch_archive_candidates WHERE connection_id=@c AND thread_id=@t AND project_id=@p
            """, ct, ("c", connection.Id), ("t", thread), ("p", project));
        if (scope.Count == 0) reason = "The session's work or permissions changed.";
        // Commit the action record before sending, while the outer transaction keeps this
        // connection's dispatch and settings locks through the T3 call. Pause, reassignment
        // and reappointment serialize with the final decision.
        await using var journal = await agents.Source.OpenConnectionAsync(ct);
        await using var record = await journal.BeginTransactionAsync(ct);
        await DispatchStore.Write(journal, """
            INSERT INTO dispatch_hygiene(connection_id,thread_id,checked_at,reason,kind) VALUES(@c,@t,now(),@reason,'read')
            ON CONFLICT(connection_id,thread_id) DO UPDATE SET checked_at=now(),reason=excluded.reason,kind='read'
            """, ct, ("c", connection.Id), ("t", thread), ("reason", reason ?? $"Idle and unused for at least {grace} minutes; its managed work is finished."));
        if (reason is not null) { await record.CommitAsync(ct); return; }

        var action = new AgentAction(Guid.NewGuid(), connection.Id, "archive", thread, null, null, Fingerprint("archive", thread),
            null, SignIn(connection), null, null, ManagedArchive, principal, AgentAction.Requested, null, null, null, 0, Now, null, null, null, null);
        if (!await AgentStore.Begin(action, journal, record, ct)) return;
        await record.CommitAsync(ct);
        // The usual single-send action record, confirmation and lost-response readback. Undo uses
        // the existing app archive write. A restored session is permanently exempt from automatic archival.
        await Send(connection, action, null, null, ct);
        await tx.CommitAsync(ct);
    }

    // A finished session of a closed lead's tree that the records cannot prove safe is listed under Session hygiene with
    // its reason (kind listed), for a person to archive by hand; a listing whose reason has gone is taken off. It writes
    // nothing remote, and is committed before the pass takes its lock, so a listing never waits on a T3 call.
    static async Task ListForReview(Npgsql.NpgsqlConnection db, Guid connection, CancellationToken ct)
    {
        await DispatchStore.Write(db, """
            INSERT INTO dispatch_hygiene(connection_id,thread_id,checked_at,reason,kind)
            SELECT connection_id,thread_id,now(),reason,'listed' FROM dispatch_archive_sessions WHERE connection_id=@c AND hold='review'
            ON CONFLICT(connection_id,thread_id) DO UPDATE SET checked_at=now(),reason=excluded.reason,kind='listed'
              WHERE dispatch_hygiene.kind<>'listed' OR dispatch_hygiene.reason<>excluded.reason
            """, ct, ("c", connection));
        await DispatchStore.Write(db, """
            DELETE FROM dispatch_hygiene h WHERE h.connection_id=@c AND h.kind='listed' AND NOT EXISTS(SELECT FROM dispatch_archive_sessions v
              WHERE v.connection_id=h.connection_id AND v.thread_id=h.thread_id AND v.hold='review')
            """, ct, ("c", connection));
    }
}

