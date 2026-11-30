using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Knowledge.Adapters;
using Knowledge.Relationships;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Knowledge.Connectors;

// The connector host's own clock, beside the scheduler's (docs/dev/connectors.md):
// - at start, each built-in adapter that reads an outside account (IConnectionCheck) and each ingest plugin rhythm.yaml
//   turns on is imported as a connection, once, and every start brings its mode in line with the settings file, which
//   stays its one writer;
// - each minute, open action requests are read back (ConnectorHost.Recover) and an applied dashboard action whose answer
//   was lost is recorded in that dashboard's history, so its Undo works; a built-in adapter's last listing is kept with
//   its connection;
// - each minute, each T3 connection that is on is observed and its open session actions are read back
//   (T3Runtime.ObserveAll, Reconcile; docs/dev/agent-sessions.md), then dispatch follows and hands over approved
//   work when it is on (Dispatcher.Tick; docs/dev/dispatch.md);
// - while someone watches Agent Team (a team or sessions feed read in full within the last 90 seconds, T3Runtime.Watching),
//   T3 is observed again every 15 seconds between those minutes, in a quick pass (ObserveAll quick, then Reconcile): one
//   observation at a time, never into the next minute's work (Run); everything else stays once a minute;
// - every 15 minutes, and once at start, each connection that is on is checked: health, apart from data age.
public sealed class ConnectorJobs(AdapterRegistry registry, Database db, RhythmConfig config, DashboardStore dashboards, EngineState state,
    ILogger<ConnectorJobs> log) : BackgroundService
{
    public static readonly TimeSpan Tick = TimeSpan.FromMinutes(1), HealthEvery = TimeSpan.FromMinutes(15), WatchedEvery = TimeSpan.FromSeconds(15);
    readonly ConcurrentDictionary<string, (int? Records, string? Failure)> listings = new(StringComparer.Ordinal);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (registry.Enabled.OfType<ConnectorHost>().FirstOrDefault() is not { } host) return;
        registry.Listed = (adapter, records, failure) => { if (adapter is not ConnectorHost) listings[adapter.Name] = (records, failure); };
        while (!stop.IsCancellationRequested && !await Up(stop)) await Wait(TimeSpan.FromSeconds(10), stop);
        await Guard("connector import", () => Import(registry, config, host.Store, stop), stop);
        var checkedAt = DateTimeOffset.MinValue;
        await Run(async () =>
        {
            await Guard("connector listings", () => Flush(host.Store, stop), stop);
            await Guard("connector read-backs", async () =>
            {
                var settled = await host.Recover((request, outcome) => Record(host, dashboards, request, outcome, stop), stop);
                foreach (var request in await Unrecorded(host.Store, stop)) await Record(host, dashboards, request, null, stop);
                if (settled > 0) log.LogInformation("Connector read-backs settled {Count} requests", settled);
            }, stop);
        },
        // T3 environments: each connection that is on is observed, then every open session action is read back.
        quick => Guard("agent sessions", async () =>
        {
            await host.Runtime.ObserveAll(stop, quick);
            var confirmed = await host.Runtime.Reconcile(stop);
            if (confirmed > 0) log.LogInformation("Agent session read-backs settled {Count} actions", confirmed);
        }, stop),
        async () =>
        {
            await Guard("dispatch", async () =>
            {
                var pass = await host.Dispatch.Tick(stop);
                if (pass.Launched + pass.Handed + pass.Notices + pass.Issued > 0)
                    log.LogInformation("Dispatch {Outcome}: handed {Handed}, launched {Launched}, renewed {Renewed}, notices {Notices}, issued {Issued}",
                        pass.Outcome, pass.Handed, pass.Launched, pass.Renewed, pass.Notices, pass.Issued);
            }, stop);
            if (DateTimeOffset.UtcNow - checkedAt >= HealthEvery)
            {
                checkedAt = DateTimeOffset.UtcNow;
                await Guard("connector health", () => Checks(host, stop), stop);
            }
        }, () => host.Runtime.Watching.Watched, LoopClock.System, stop);
    }

    // The loop's clock: the system's, or a test's own.
    internal sealed record LoopClock(Func<DateTimeOffset> Now, Func<TimeSpan, CancellationToken, Task> Wait)
    {
        public static readonly LoopClock System = new(() => DateTimeOffset.UtcNow, ConnectorJobs.Wait);
    }

    // The loop after start, a tick at a time: the minute's work before the observation (listings, read-backs), the
    // observation, the work after it (dispatch, health); then the rest of the tick. While watched() says someone watches
    // Agent Team, T3 is observed again, quick, at each WatchedEvery beat of that rest (three a minute). Every observation is
    // made here, one after another, so no two run at once. A beat the last observation ran past is skipped, and so is one
    // where that observation's length says a pass would run into the next tick: the passes never pile up behind a slow T3,
    // and the next tick comes when it would have (only a pass slower than the one before it can hold it up, by the
    // difference). Unwatched, the rest is the minute's wait, as before.
    internal static async Task Run(Func<Task> before, Func<bool, Task> observe, Func<Task> after, Func<bool> watched, LoopClock clock,
        CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            await before();
            var took = await Timed(() => observe(false), clock);
            await after();
            var start = clock.Now();
            var due = start + Tick;
            for (var beat = start + WatchedEvery; beat < due && !stop.IsCancellationRequested; beat += WatchedEvery)
            {
                var now = clock.Now();
                if (now > beat || beat + took > due) continue;
                await clock.Wait(beat - now, stop);
                if (!stop.IsCancellationRequested && watched()) took = await Timed(() => observe(true), clock);
            }
            var left = due - clock.Now();
            if (left > TimeSpan.Zero && !stop.IsCancellationRequested) await clock.Wait(left, stop);
        }
    }

    static async Task<TimeSpan> Timed(Func<Task> work, LoopClock clock)
    {
        var started = clock.Now();
        await work();
        return clock.Now() - started;
    }

    async Task<bool> Up(CancellationToken stop)
    {
        try { return state.Ready && await db.Current(stop); }
        catch (Exception e) when (e is NpgsqlException or TimeoutException or InvalidOperationException) { return false; }
    }

    // One row per account adapter and plugin the settings turn on, made once; the settings' mode now on every one.
    public static async Task Import(AdapterRegistry registry, RhythmConfig config, ConnectorStore store, CancellationToken ct)
    {
        foreach (var adapter in registry.Enabled.OfType<IConnectionCheck>())
        {
            var mode = adapter is IDashboardWriter writer && writer.WriteKinds.Count > 0 ? Connection.Operate : Connection.Observe;
            await store.Import(adapter.Name, Connection.Adapter, config.Adapter(adapter.Name).Owner ?? RhythmConfig.Household,
                Title(adapter.Name), adapter.Account, mode, ct);
        }
        foreach (var (name, plugin) in config.Plugins.Where(p => p.Value.Enabled))
            await store.Import(name, Connection.Plugin, plugin.Subjects.Count == 1 ? plugin.Subjects[0] : RhythmConfig.Household, name, null,
                Connection.Observe, ct);
        // Turned off in the settings since: paused, never removed (the row keeps its id and history).
        await using var cmd = store.Source.CreateCommand("""
            UPDATE connector_connections SET mode='paused',updated_at=now()
            WHERE origin IN ('adapter','plugin') AND mode<>'paused' AND NOT connector=ANY(@on)
            """);
        cmd.Parameters.AddWithValue("on", registry.Enabled.OfType<IConnectionCheck>().Select(a => a.Name)
            .Concat(config.Plugins.Where(p => p.Value.Enabled).Select(p => p.Key)).ToArray());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    static string Title(string adapter)
    {
        try { return Knowledge.Cli.AdapterDescriptor.Load().FirstOrDefault(d => d.Name == adapter)?.Title ?? adapter; }
        catch (Exception e) when (e is not OperationCanceledException) { return adapter; }
    }

    async Task Flush(ConnectorStore store, CancellationToken ct)
    {
        if (listings.IsEmpty) return;
        var imported = (await store.Connections(ct)).Where(c => c.Origin == Connection.Adapter && c.Live).ToDictionary(c => c.Connector, StringComparer.Ordinal);
        foreach (var name in listings.Keys.ToArray())
            if (listings.TryRemove(name, out var outcome) && imported.TryGetValue(name, out var connection))
                await store.Listed(connection.Id, outcome.Records, outcome.Failure is null ? null : $"Its last listing failed ({outcome.Failure}).", ct);
    }

    async Task Checks(ConnectorHost host, CancellationToken ct)
    {
        foreach (var connection in await host.Store.Connections(ct))
        {
            if (!connection.Live || connection.Mode == Connection.Paused) continue;
            try { await host.Check(connection.Id, null, ct); }
            catch (ConnectorRefused) { }
        }
    }

    // Applied requests of a dashboard action whose history has no row for them yet: the answer was lost (and read back),
    // or the engine stopped between the answer and the record.
    public static async Task<IReadOnlyList<ConnectorRequest>> Unrecorded(ConnectorStore store, CancellationToken ct)
    {
        await using var cmd = store.Source.CreateCommand("""
            SELECT r.id FROM connector_requests r
            WHERE r.state='applied' AND r.dashboard_id IS NOT NULL AND r.undoes IS NULL AND r.write_id IS NULL
              AND r.created_at<now()-interval '2 minutes' AND r.settled_at>now()-interval '1 day'
              AND NOT EXISTS(SELECT 1 FROM dashboard_writes w WHERE w.kind='action' AND w.target->>'requestId'=r.id::text)
            ORDER BY r.created_at LIMIT 20
            """);
        var ids = new List<Guid>();
        await using (var reader = await cmd.ExecuteReaderAsync(ct)) while (await reader.ReadAsync(ct)) ids.Add(reader.GetGuid(0));
        var found = new List<ConnectorRequest>();
        foreach (var id in ids) if (await store.Request(id, ct) is { } request) found.Add(request);
        return found;
    }

    // Records an applied dashboard action in its dashboard's history, as the answer would have, so Undo works.
    public static async Task Record(ConnectorHost host, DashboardStore dashboards, ConnectorRequest request, ActionOutcome? outcome, CancellationToken ct)
    {
        if (request.Dashboard is not { } dashboard || request.DashboardVersion is not { } version || request.WriteName is not { } name
            || request.Undoes is not null) return;
        var settled = outcome is null ? request : await host.Store.Request(request.Id, ct) ?? request;
        if (await host.Describe(settled, ct) is not { } described || settled.After is not { } after) return;
        var (target, summary) = described;
        await using (var exists = host.Store.Source.CreateCommand("SELECT EXISTS(SELECT 1 FROM dashboard_writes WHERE kind='action' AND target->>'requestId'=@r)"))
        {
            exists.Parameters.AddWithValue("r", request.Id.ToString("D"));
            if (await exists.ExecuteScalarAsync(ct) is true) return;
        }
        try
        {
            var written = JsonNode.Parse(await dashboards.Record(request.Principal, dashboard, version, name, target, summary, settled.Before, after, ct));
            if (written?["id"]?.GetValue<string>() is { } id && Guid.TryParse(id, out var write)) await host.Store.Written(request.Id, write, ct);
        }
        // The dashboard, its version or its edits are gone since: the action stands at the source, recorded on the request.
        catch (PostgresException e) when (e.SqlState is "42501" or "22023" or "P0002") { }
    }

    async Task Guard(string job, Func<Task> work, CancellationToken stop)
    {
        try { await work(); }
        catch (Exception e) when (e is not OperationCanceledException || !stop.IsCancellationRequested)
        { log.LogWarning("{Job} failed ({Kind})", job, e.GetType().Name); }
    }

    static async Task Wait(TimeSpan delay, CancellationToken stop)
    {
        try { await Task.Delay(delay, stop); } catch (OperationCanceledException) { }
    }
}
