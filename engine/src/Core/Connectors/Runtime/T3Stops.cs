using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Knowledge.Connectors;

// Why a session's last run stopped, for Agent Team (docs/dev/agent-team.md, What an agent is doing): a session whose last
// run failed because its account or model is out of usage is drawn at its usage limit, never as stuck; any other failure
// is stuck. The source is Rhythm's own reading of that run's terminal items in T3 (RunFailure: T3's usage-limit notice,
// its "Usage limit reached" error mark, else usage words), the reading the model pool already makes:
// - a thread dispatch follows has its stop recorded by the model pool (model_moves, why limit, on that run; ignored when it
//   was no usage limit);
// - any other thread's failed run is read the same way by the minute's observation, once a run per engine process, at most
//   StopReads a pass out of the pass's own read limit (MaxDetailReads), newest first, and kept in memory only (never stored;
//   a restart reads it again). A reading that finds no terminal item is read again after 1, then 2 minutes, then counts as
//   no usage limit.
// When usage is back: the stop's own time (its move's wait, its notice's reset, a time its words name), else the model
// pool's live limit on the account and model the run used (the account's limit, *, too), else T3's snooze of the thread.
public sealed partial class T3Runtime
{
    // At most this many failed runs are read a pass, out of the pass's own MaxDetailReads; an inconclusive reading (no terminal
    // item yet) is read again after 1, then 2 minutes, and after StopTries readings counts as no usage limit.
    public const int StopReads = 4, StopTries = 3;
    // Each thread's last failed run as read: its reading, how many readings it took, and when to read it again (null: never).
    readonly ConcurrentDictionary<(Guid Connection, string Thread), (string Run, RunStop Stop, int Tries, DateTimeOffset? Next)> stops = new();

    // The failed runs this pass reads, newest first, at most StopReads: not read yet, or inconclusive and due again; never one
    // the model pool read already (a followed thread's stop).
    async Task<IReadOnlyList<AgentThread>> PlanStops(Guid connection, IReadOnlyList<AgentThread> threads, CancellationToken ct)
    {
        var now = Now;
        var failed = threads.Where(t => t.Status == "failed" && t.LatestRun is { } run
                && !(stops.TryGetValue((connection, t.Thread), out var seen) && seen.Run == run && (seen.Next is not { } next || next > now))
                && (t.UpdatedAt is not { } updated || now - updated <= ReadOnceWithin))
            .OrderByDescending(t => t.UpdatedAt ?? DateTimeOffset.MinValue).ToArray();
        if (failed.Length == 0) return [];
        var classified = (await LimitStops([connection], [.. failed.Select(t => new AgentRun(connection, t.LatestRun!, t.Thread, null, "failed", null, null, null, null, null, null))], ct))
            .Keys.Select(k => k.Run).ToHashSet(StringComparer.Ordinal);
        return [.. failed.Where(t => !classified.Contains(t.LatestRun!)).Take(StopReads)];
    }

    async Task ReadStops(Connection connection, T3Session session, IReadOnlyList<AgentThread> planned, CancellationToken ct)
    {
        var now = Now;
        foreach (var t in planned)
        {
            try
            {
                var stop = await RunFailure(session, t.Thread, t.LatestRun!, ct);
                var key = (connection.Id, t.Thread);
                var tries = (stops.TryGetValue(key, out var seen) && seen.Run == t.LatestRun ? seen.Tries : 0) + 1;
                // Conclusive: kept. Inconclusive: read again later, as T3 may still be writing its error, then kept as no limit.
                stops[key] = (t.LatestRun!, stop, tries, stop.Limited is null && tries < StopTries ? now.AddMinutes(1 << (tries - 1)) : null);
            }
            catch (Exception e) when (e is ConnectorRefused or RuntimeCallFailed) { return; }
        }
    }

    // The model pool's reading of these runs' stops (model_moves, why limit), by T3 and run: its state (ignored when it was no
    // usage limit) and until when it waits.
    async Task<IReadOnlyDictionary<(Guid Connection, string Run), (string State, DateTimeOffset? Until)>> LimitStops(Guid[] connections, IReadOnlyList<AgentRun> runs,
        CancellationToken ct)
    {
        var found = new Dictionary<(Guid, string), (string, DateTimeOffset?)>();
        var failed = runs.Where(r => r.Status == "failed").Select(r => r.Run).Distinct().ToArray();
        if (failed.Length == 0) return found;
        await using var cmd = agents.Source.CreateCommand("""
            SELECT connection_id,source_run,state,until FROM model_moves WHERE connection_id=ANY(@c) AND why='limit' AND source_run=ANY(@r)
            ORDER BY created_at
            """);
        cmd.Parameters.AddWithValue("c", connections); cmd.Parameters.AddWithValue("r", failed);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            found[(r.GetGuid(0), r.GetString(1))] = (r.GetString(2), r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3));
        return found;
    }

    // A session at its usage limit: {until, untilText, from} (until null when Rhythm doesn't know when usage is back), or null
    // when its last run did not fail on one.
    JsonObject? LimitOf(Connection c, AgentThread t, AgentRun? latest, IReadOnlyDictionary<(Guid Connection, string Run), (string State, DateTimeOffset? Until)> moved,
        IReadOnlyList<ModelLimit> limits, DateTimeOffset now)
    {
        var run = latest?.Run ?? t.LatestRun;
        if (run is null || t.Archived || t.GoneAt is not null || Running.Contains(t.Status) || (latest?.Status ?? t.Status) != "failed" && t.Status != "failed") return null;
        DateTimeOffset? until = null;
        string? from = null;
        if (moved.TryGetValue((c.Id, run), out var m))
        {
            if (m.State == ModelMove.Ignored) return null;
            until = m.Until;
        }
        else if (stops.TryGetValue((c.Id, t.Thread), out var s) && s.Run == run && s.Stop.Limited == true)
            (until, from) = s.Stop.NoticeReset is { } notice ? (notice, "notice") : s.Stop.WordsReset is { } words ? (words, "words") : ((DateTimeOffset?)null, (string?)null);
        else return null;
        // The model pool's live limit on the account and model the run used: when usage is back, and where that time came from.
        var instance = latest?.Provider ?? t.Provider;
        var model = latest?.Model ?? t.Model;
        if (limits.Where(l => l.Instance == instance && (l.Model == model || l.Model == "*") && l.Until > now).MaxBy(l => l.Until) is { } live
            && (until is null || from is null))
            (until, from) = (until ?? live.Until, live.UntilFrom);
        if (until is null && Snoozed(c.Id, t.Thread) is { } snoozed && snoozed > now) (until, from) = (snoozed, "snooze");
        // A reset already past: usage is back, and nothing has continued the session yet.
        if (until is { } past && past <= now) (until, from) = (null, null);
        return new JsonObject { ["until"] = Instant(until), ["untilText"] = until is { } u ? ModelPool.Clock(u, Zone, now) : null, ["from"] = from };
    }
}
