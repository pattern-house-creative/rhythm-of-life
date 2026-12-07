using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Adapters;

namespace Knowledge.Relationships;

// What a dashboard's feeds hold right now, read for one reader through its own view of the snapshot and kept nowhere:
// a data star's measurement rows as stored, a star's contents (a memory's or saved record's text, or a document an
// adapter reads from its source in that source's own structure), or the stars linked to one. A star the reader can't
// see, a log of a subject the reader doesn't read, or a source that fails, gives that feed status "unavailable" with a
// reason and leaves the others as they are. Rows are read through the one read predicate (Database.Visible,
// docs/dev/memory.md section 7.3), as the reader. A memories feed names no star: it reads the native memories its reader
// reads that match its filters, through the Memories view's own predicates (MemoryStore.Matching), only with memory.tools
// on, and its work filters and fields only with memory.work on (`settings`, the install's, else the loaded ones).
public sealed class DashboardFeeds(Database db, RelationshipHost host, AdapterRegistry adapters, RhythmConfig? settings = null)
{
    public const int MaxBytes = 3_000_000, MaxRows = 10_000, MaxDayRows = 20_000, MaxText = 200_000;
    public const int PreviewRows = 200, PreviewText = 4_000, PreviewSheetRows = 30, PreviewMemories = 20;
    RhythmConfig Settings => settings ?? RhythmConfig.Current;
    // A memory's preview in a memories feed: the length the app's Memories list cuts it to.
    public const int MemoryPreview = Mcp.AppMemories.ListPreview;
    internal const string MemoriesTooLarge = "Too much data for one dashboard: ask for fewer memories (limit) or narrow the filters.";
    static readonly string Own = $"{Database.Visible()} AND r.relationship_snapshot IS NULL";
    // Each data star's metrics and units, listed once per revision of the star for each reader: listing them reads the
    // provider's whole history, and a rebuild gives the star a new revision whenever they change. A metric first ingested
    // since the last rebuild shows after the next one, as on the map.
    readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid Reader, string Star), (string Revision, (string Metric, string Unit)[] Measured)> measuredBy =
        new();

    // The titles of the stars among `graphIds` this reader can see now.
    public async Task<IReadOnlyDictionary<string, string>> Stars(Guid principal, IEnumerable<string> graphIds, CancellationToken ct)
    {
        var records = Shown((await host.Readable(principal, ct, links: false)).View);
        return graphIds.Distinct(StringComparer.Ordinal).Where(records.ContainsKey).ToDictionary(id => id, id => records[id].Title, StringComparer.Ordinal);
    }

    // `{asOf, feeds: {name: payload}}`. A preview keeps each payload's exact shape with fewer rows and less text. dashboard:
    // the saved dashboard being read, when it is one (a projects feed says whether Good to go works on it); none for a
    // Studio preview or feeds given by hand.
    public async Task<JsonObject> Read(Guid principal, IReadOnlyList<DashboardFeed> feeds, bool preview, CancellationToken ct, Guid? dashboard = null)
    {
        // The map is read only for feeds that name a star: a log and a memories feed read none.
        RelationshipHostConfiguration? config = null;
        var records = new Dictionary<string, DiscoveryRecord>(StringComparer.Ordinal);
        if (feeds.Any(f => f.Kind is not ("log" or "memories" or "projects" or "sessions" or "team")))
        {
            (var view, config) = await host.Readable(principal, ct, links: false);
            records = Shown(view);
        }
        var result = new JsonObject(); var used = 0;
        // Every feed is read at once; the size budget then applies in the dashboard's own order.
        var read = await Task.WhenAll(feeds.Select(f => f.Normalized()).Select(async feed =>
        {
            var record = feed.Kind is "log" or "memories" or "projects" or "sessions" or "team" ? null : records.GetValueOrDefault(feed.Star);
            var payload = feed.Kind == "log" ? await LogFeed(principal, feed, ct)
                : feed.Kind == "projects" ? await Portfolio(principal, dashboard, ct)
                : feed.Kind == "sessions" ? await Sessions(principal, preview, ct)
                : feed.Kind == "team" ? await Team(principal, preview, ct)
                : feed.Kind == "memories" ? await MemoriesFeed(principal, feed, preview, ct)
                : record is null ? Unavailable(feed, null, "This star isn't on the map now.")
                : await One(principal, feed, record, config!, ct);
            return (feed, record, payload: preview && feed.Kind is not ("memories" or "projects" or "sessions" or "team") ? Preview(feed, payload) : payload);
        }));
        foreach (var (feed, record, read1) in read)
        {
            var payload = read1;
            var size = Encoding.UTF8.GetByteCount(payload.ToJsonString());
            if (used + size > MaxBytes)
            {
                payload = feed.Kind == "memories" ? Memories(feed, "unavailable", MemoriesTooLarge)
                    : feed.Kind is "projects" or "sessions" or "team" ? new JsonObject { ["kind"] = feed.Kind, ["status"] = "unavailable", ["asOf"] = Instant(DateTimeOffset.UtcNow), ["reason"] = "Dashboard data limit exceeded." }
                    : Unavailable(feed, record, "Too much data for one dashboard: ask for by day, fewer days or fewer metrics.");
                size = Encoding.UTF8.GetByteCount(payload.ToJsonString());
            }
            used += size;
            result[feed.Name] = payload;
        }
        return new JsonObject { ["asOf"] = Instant(DateTimeOffset.UtcNow), ["feeds"] = result };
    }

    // The agent sessions Rhythm observes in its connected T3 environments, for this reader (docs/dev/agent-sessions.md).
    // With the connector host off, or no environment connected, the feed is unavailable and every other feed reads as before.
    // A read in full (not a launcher card's preview) is someone watching: T3 is observed every 15 seconds for a while.
    async Task<JsonObject> Sessions(Guid principal, bool preview, CancellationToken ct)
    {
        if (adapters.Enabled.OfType<Connectors.ConnectorHost>().FirstOrDefault() is not { } host)
            return new JsonObject { ["kind"] = "sessions", ["status"] = "unavailable", ["asOf"] = Instant(DateTimeOffset.UtcNow),
                ["reason"] = "Agent sessions are off in this install (the connector host is off)." };
        if (!preview) host.Runtime.Watching.Seen();
        try { return await host.Runtime.Feed(await Connectors.ConnectorStatus.Readable(db.Source, principal, ct), ct, reader: principal); }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new JsonObject { ["kind"] = "sessions", ["status"] = "unavailable", ["asOf"] = Instant(DateTimeOffset.UtcNow),
                ["reason"] = "The agent sessions cannot be read right now." };
        }
    }

    // Agent Team's own view for this reader (docs/dev/agent-team.md): decisions to answer, hand-offs, dispatch, Outside T3,
    // the projects' pipelines and the timeline. Without the connector host it is unavailable, like the sessions feed. Read in
    // full, it is someone watching, as the sessions feed is.
    async Task<JsonObject> Team(Guid principal, bool preview, CancellationToken ct)
    {
        if (adapters.Enabled.OfType<Connectors.ConnectorHost>().FirstOrDefault() is not { } host)
            return new JsonObject { ["kind"] = "team", ["status"] = "unavailable", ["asOf"] = Instant(DateTimeOffset.UtcNow),
                ["reason"] = "Agent Team is off in this install (the connector host is off)." };
        if (!preview) host.Runtime.Watching.Seen();
        try { return await new Connectors.AgentTeam(db.Source, host.Runtime).Feed(principal, await Connectors.ConnectorStatus.Readable(db.Source, principal, ct), ct); }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new JsonObject { ["kind"] = "team", ["status"] = "unavailable", ["asOf"] = Instant(DateTimeOffset.UtcNow),
                ["reason"] = "Agent Team cannot be read right now." };
        }
    }

    // A fault the tests stand in for in one of the projects feed's own members ("rules", "goodToGo", "grill"; and "work.grill",
    // the memories feed's grill of each card); null in the engine.
    internal static readonly AsyncLocal<string?> StandInFault = new();

    // The projects a reader's portfolio shows, each with its dispatch rules (AgentTeam.AddRules), and whether Good to go
    // works on the dashboard being read (GoodToGo). Each of those two is read on its own: a fault in one leaves that member
    // out (the page draws a project with no rules without them, and no goodToGo as Good to go not offered here), the projects
    // are still listed, and the fault's kind and words go to the engine's error output, since the page shows nothing of it.
    async Task<JsonObject> Portfolio(Guid principal, Guid? dashboard, CancellationToken ct)
    {
        var payload = new JsonObject { ["kind"] = "projects", ["asOf"] = Instant(DateTimeOffset.UtcNow) };
        if (!MemorySettings.ToolsOn(Settings))
        {
            payload["status"] = "unavailable";
            payload["reason"] = "Collections are unavailable while memory tools are off.";
            return payload;
        }
        try
        {
            var projects = await new MemoryStore(db.Source).Projects(principal, new(PortfolioOnly: true), ct);
            payload["status"] = "ok";
            // Who reads it: the person its reader speaks for, named as a work item names a person it is assigned to, so a
            // page's Yours means the person viewing; null for a reader that speaks for no one (the household view).
            await using (var cmd = db.Source.CreateCommand("SELECT person_id FROM principals WHERE id=@p"))
            {
                cmd.Parameters.AddWithValue("p", principal);
                payload["viewer"] = await cmd.ExecuteScalarAsync(ct) is string person ? new JsonObject { ["kind"] = "person", ["name"] = person } : null;
            }
            var list = new JsonArray([.. projects.Select(p => (JsonNode)new JsonObject
            {
                ["id"] = p.Id, ["slug"] = p.Slug, ["name"] = p.Name,
                ["graphId"] = MemoryStars.ProjectKey(p.Subject, p.Id).GraphId
            })]);
            if (adapters.Enabled.OfType<Connectors.ConnectorHost>().FirstOrDefault() is { } host)
                try
                {
                    await new Connectors.AgentTeam(db.Source, host.Runtime).AddRules(list, principal, await Connectors.ConnectorStatus.Readable(db.Source, principal, ct), ct);
                    if (StandInFault.Value == "rules") throw new InvalidOperationException("A stand-in fault.");
                }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    Console.Error.WriteLine($"The projects feed left out each project's dispatch rules: {e.GetType().Name}: {e.Message}");
                    foreach (var p in list.OfType<JsonObject>()) p.Remove("rules");
                }
            // Each project's charter, its versions and the suggestion waiting for it (migration 132, Charters.cs): read on its
            // own, like the rules; a fault leaves every project without one.
            try
            {
                if (StandInFault.Value == "charter") throw new InvalidOperationException("A stand-in fault.");
                await new Charters(db.Source).AddCharters(list, principal, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Console.Error.WriteLine($"The projects feed left out each project's charter: {e.GetType().Name}: {e.Message}");
                foreach (var p in list.OfType<JsonObject>()) p.Remove("charter");
            }
            // Each project's releases (release history, MemoryReleases.cs): what waits to go out and what went out in each
            // version, as this reader reads them. Read on its own, like the charter; a fault leaves every project without
            // them, which the page says it can't read.
            if (MemorySettings.WorkOn(Settings))
                try
                {
                    if (StandInFault.Value == "releases") throw new InvalidOperationException("A stand-in fault.");
                    var releases = await new MemoryStore(db.Source).Releases(principal, [.. projects.Select(p => p.Id)], ct);
                    foreach (var (p, node) in projects.Zip(list.OfType<JsonObject>()))
                        if (releases.TryGetValue(p.Id, out var r)) node["releases"] = r;
                }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    Console.Error.WriteLine($"The projects feed left out each project's releases: {e.GetType().Name}: {e.Message}");
                    foreach (var p in list.OfType<JsonObject>()) p.Remove("releases");
                }
            payload["projects"] = list;
            try
            {
                if (StandInFault.Value == "goodToGo") throw new InvalidOperationException("A stand-in fault.");
                payload["goodToGo"] = await GoodToGo(dashboard, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Console.Error.WriteLine($"The projects feed left out whether Good to go works here: {e.GetType().Name}: {e.Message}");
                payload.Remove("goodToGo");
            }
            // The grill's record over the look-backs its reader answered (migration 136): read on its own, like goodToGo.
            try
            {
                if (StandInFault.Value == "grillRecord") throw new InvalidOperationException("A stand-in fault.");
                var record = await GrillIdeas.Record(db.Source, principal, ct);
                payload["grillRecord"] = new JsonObject
                {
                    ["counted"] = record.Counted, ["right"] = record.Right, ["tooHarsh"] = record.TooHarsh, ["tooSoft"] = record.TooSoft, ["line"] = record.Line,
                };
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Console.Error.WriteLine($"The projects feed left out the grill's record: {e.GetType().Name}: {e.Message}");
                payload.Remove("grillRecord");
            }
            // Whether Grill it is set up on this install (migration 114): read on its own, like goodToGo.
            try
            {
                if (StandInFault.Value == "grill") throw new InvalidOperationException("A stand-in fault.");
                payload["grill"] = await Connectors.AgentTeam.GrillSetUp(db.Source, adapters.Enabled.OfType<Connectors.ConnectorHost>().Any(), ct, principal);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Console.Error.WriteLine($"The projects feed left out whether Grill is set up: {e.GetType().Name}: {e.Message}");
                payload.Remove("grill");
            }
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            payload["status"] = "unavailable";
            payload["reason"] = "The project collections cannot be read right now.";
        }
        return payload;
    }

    // Whether Good to go on this dashboard approves work (docs/dev/work-layer.md, Approvals): it does only on the Projects
    // board a T3's dispatch names, under a log write to t3-work-dispatch whose name that T3 takes (work_board_choice). ok
    // with the write's name and today's date as the log keeps it; else the reason, word for word, and what fixes it.
    async Task<JsonObject> GoodToGo(Guid? dashboard, CancellationToken ct)
    {
        await using var c = await db.Source.OpenConnectionAsync(ct);
        await using var cmd = new Npgsql.NpgsqlCommand("""
            SELECT install_today()::text,(SELECT count(*) FROM dispatch_settings),
              (SELECT s.grant_writes FROM dispatch_settings s WHERE s.board=@d ORDER BY s.connection_id LIMIT 1),
              (SELECT v.writes::text FROM dashboard_versions v WHERE v.dashboard_id=@d ORDER BY v.version DESC LIMIT 1)
            """, c);
        cmd.Parameters.Add(new("d", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)dashboard ?? DBNull.Value });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        var today = r.GetString(0);
        JsonObject Answer(string? reason, string? write = null) => new() { ["ok"] = reason is null, ["reason"] = reason, ["write"] = write, ["today"] = today };
        if (dashboard is null) return Answer("A preview: Good to go works on the saved page.");
        if (r.GetInt64(1) == 0) return Answer("Dispatch isn't set up on this install, so Good to go isn't offered. Cards show where each ticket stands.");
        if (r.IsDBNull(2))
            return Answer($"Good to go works on the Projects board dispatch uses, and this page is not it. On the engine's host: rhythm dispatch configure --board {dashboard:D}");
        var taken = r.GetFieldValue<string[]>(2);
        var logged = (JsonNode.Parse(r.IsDBNull(3) ? "[]" : r.GetString(3)) as JsonArray ?? []).OfType<JsonObject>()
            .Where(w => (string?)w["kind"] == "log" && (string?)w["target"]?["log"] == "t3-work-dispatch" || (string?)w["log"] == "t3-work-dispatch")
            .Select(w => (string?)w["name"]).OfType<string>().ToArray();
        return logged.FirstOrDefault(taken.Contains) is { } name ? Answer(null, name)
            : Answer($"This page's Good to go write is not one dispatch takes: rhythm dispatch configure --writes {logged.FirstOrDefault() ?? "<its name>"}");
    }

    Dictionary<string, DiscoveryRecord> Shown(SnapshotView view) => view.Records.Where(r => adapters.Shows(r.Key.Provider))
        .GroupBy(r => r.Key.GraphId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

    async Task<JsonObject> One(Guid principal, DashboardFeed feed, DiscoveryRecord record, RelationshipHostConfiguration config, CancellationToken ct)
    {
        try
        {
            return feed.Kind switch
            {
                "data" => await Data(principal, feed, record, config, ct),
                "contents" => CatalogStars.IsData(record.Key) ? Unavailable(feed, record, "A data star's readings come through a data feed.")
                    : adapters.Documents.FirstOrDefault(a => a.Providers.ContainsKey(record.Key.Provider)) is { } source
                        ? await SourceContents(feed, record, source, ct)
                        : await Text(principal, feed, record, ct),
                _ => await Links(principal, feed, record, ct)
            };
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        { return Unavailable(feed, record, "This feed can't be read right now."); }
    }

    static JsonObject Base(DashboardFeed feed, DiscoveryRecord? record, string status) => new()
    {
        ["kind"] = feed.Kind, ["star"] = new JsonObject { ["graphId"] = feed.Star, ["title"] = record?.Title },
        ["status"] = status, ["asOf"] = Instant(DateTimeOffset.UtcNow)
    };
    static JsonObject Unavailable(DashboardFeed feed, DiscoveryRecord? record, string reason)
    {
        var payload = Base(feed, record, "unavailable"); payload["reason"] = reason; return payload;
    }
    static string Instant(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // A data star's rows: each reading as stored (by "reading"), or each day's low, average, high, total and count (by
    // "day"). A sample re-sent under the same key counts once, in its newest revision.
    async Task<JsonObject> Data(Guid principal, DashboardFeed feed, DiscoveryRecord record, RelationshipHostConfiguration config, CancellationToken ct)
    {
        var key = record.Key;
        var catalog = config.Catalog;
        if (!CatalogStars.IsData(key) || key.ExternalId.Split(':') is not [var subject, var group, ..]
            || subject != key.Subject || !catalog.Subjects.Contains(subject))
            return Unavailable(feed, record, "This star has no measurements; read it with contents or links.");
        var provider = key.Account["data:".Length..];
        await using var c = await db.Source.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await Database.Execute(c, tx, "SET TRANSACTION READ ONLY", ct);
        if (record.Revision is not { } revision || !measuredBy.TryGetValue((principal, key.GraphId), out var known) || known.Revision != revision)
        {
            var found = new List<(string Metric, string Unit)>();
            await using (var cmd = Database.Command(c, tx, $"""
                SELECT DISTINCT m.metric,m.unit FROM measurements m JOIN resources r ON r.id=m.resource_id
                WHERE {Own} AND r.subject_id=@s AND r.provider=@p AND r.scope=@scope ORDER BY 1,2 LIMIT 2001
                """, ("s", subject), ("p", provider), ("scope", record.Scope), ("principal", principal)))
            await using (var reader = await cmd.ExecuteReaderAsync(ct))
                while (await reader.ReadAsync(ct)) found.Add((reader.GetString(0), reader.GetString(1)));
            known = (record.Revision ?? "", [.. found]);
            if (record.Revision is not null) { if (measuredBy.Count >= 4000) measuredBy.Clear(); measuredBy[(principal, key.GraphId)] = known; }
        }
        var measured = known.Measured;
        var wanted = measured.Where(m => catalog.Group(provider, m.Metric).Id == group && (feed.Metrics is null || feed.Metrics.Contains(m.Metric))).ToArray();
        var today = RhythmConfig.Current.Today();
        var days = feed.Days!.Value;
        var payload = Base(feed, record, "ok");
        payload["by"] = feed.By; payload["days"] = days;
        payload["from"] = Day(today.AddDays(1 - days)); payload["to"] = Day(today);
        payload["metrics"] = new JsonArray(wanted.Select(m => (JsonNode)new JsonObject {
            ["metric"] = m.Metric, ["label"] = CatalogReader.Label(m.Metric), ["unit"] = m.Unit }).ToArray());
        var rows = new List<JsonObject>(); var records = new JsonObject();
        var reading = feed.By == "reading"; var limit = reading ? MaxRows : MaxDayRows;
        var names = wanted.Select(m => m.Metric).Distinct().ToArray();
        if (names.Length > 0)
        {
            var sql = Picked + (reading ? """
                SELECT p.record,p.kind,p.title,p.record_date,p.metric,p.unit,p.value,p.observed_at,p.local_date FROM picked p
                ORDER BY p.local_date DESC,p.observed_at DESC NULLS LAST,p.metric,p.record LIMIT @limit+1
                """ : """
                SELECT metric,unit,local_date,min(value),avg(value),max(value),sum(value),count(*) FROM picked
                GROUP BY metric,unit,local_date ORDER BY local_date DESC,metric,unit LIMIT @limit+1
                """);
            await using var cmd = Database.Command(c, tx, sql, ("s", subject), ("p", provider), ("scope", record.Scope), ("metrics", names),
                ("from", today.AddDays(1 - days)), ("limit", limit), ("principal", principal));
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                if (reading)
                {
                    var id = reader.GetGuid(0).ToString();
                    if (!records.ContainsKey(id))
                        records[id] = new JsonObject { ["kind"] = reader.GetString(1), ["title"] = reader.GetString(2),
                            ["date"] = reader.IsDBNull(3) ? null : Day(reader.GetFieldValue<DateOnly>(3)) };
                    rows.Add(new JsonObject { ["metric"] = reader.GetString(4), ["unit"] = reader.GetString(5), ["value"] = reader.GetDouble(6),
                        ["at"] = reader.IsDBNull(7) ? null : Instant(reader.GetFieldValue<DateTimeOffset>(7)),
                        ["date"] = Day(reader.GetFieldValue<DateOnly>(8)), ["record"] = id });
                }
                else rows.Add(new JsonObject { ["metric"] = reader.GetString(0), ["unit"] = reader.GetString(1),
                    ["date"] = Day(reader.GetFieldValue<DateOnly>(2)), ["min"] = reader.GetDouble(3), ["mean"] = Math.Round(reader.GetDouble(4), 4),
                    ["max"] = reader.GetDouble(5), ["sum"] = Math.Round(reader.GetDouble(6), 4), ["count"] = reader.GetInt64(7) });
            }
        }
        await tx.CommitAsync(ct);
        // The newest rows are kept when there are too many; the page receives them oldest first.
        var truncated = rows.Count > limit;
        var kept = rows.Take(limit).Reverse().ToArray();
        payload["rows"] = new JsonArray(kept.Select(r => (JsonNode)r).ToArray());
        if (reading)
        {
            var used = kept.Select(r => (string)r["record"]!).ToHashSet(StringComparer.Ordinal);
            foreach (var id in records.Select(r => r.Key).Where(id => !used.Contains(id)).ToArray()) records.Remove(id);
            payload["records"] = records;
        }
        payload["truncated"] = truncated;
        return payload;
    }
    static readonly string Picked = $"""
        WITH picked AS (
          SELECT DISTINCT ON (m.metric,m.unit,r.id,m.sample_key)
            r.id AS record,r.kind,r.title,r.local_date AS record_date,r.checksum,m.metric,m.unit,m.value,m.observed_at,m.local_date
          FROM measurements m JOIN resources r ON r.id=m.resource_id
          WHERE {Own} AND r.subject_id=@s AND r.provider=@p AND r.scope=@scope AND m.metric=ANY(@metrics) AND m.local_date>=@from
          ORDER BY m.metric,m.unit,r.id,m.sample_key,r.source_updated_at DESC NULLS LAST,r.indexed_at DESC
        )

        """;

    // A log's entries, oldest first: numbers with their unit, check-offs and notes, each with its day and when it was
    // written. Entries undone from a dashboard are gone. A log names no star, so the check every other feed makes on its
    // star is made on the log's subject: a reader who doesn't read that subject's log entries gets "unavailable", whether
    // or not the log has any.
    async Task<JsonObject> LogFeed(Guid principal, DashboardFeed feed, CancellationToken ct)
    {
        try
        {
            await using var c = await db.Source.OpenConnectionAsync(ct);
            await using var tx = await c.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            await Database.Execute(c, tx, "SET TRANSACTION READ ONLY", ct);
            await using (var check = Database.Command(c, tx, $"""
                SELECT {Database.Allowed("@s", "'log'", "CASE WHEN @s='household' THEN 'shared' ELSE 'private' END")}
                """, ("s", feed.Subject!), ("principal", principal)))
                if (await check.ExecuteScalarAsync(ct) is not true)
                    return new JsonObject { ["kind"] = "log", ["log"] = feed.Log, ["subject"] = feed.Subject, ["status"] = "unavailable",
                        ["asOf"] = Instant(DateTimeOffset.UtcNow), ["reason"] = "This log belongs to a scope you can't read." };
            var entries = new List<JsonObject>();
            var today = RhythmConfig.Current.Today();
            await using (var cmd = Database.Command(c, tx, $"""
                SELECT r.id,r.local_date,r.metadata->>'type',coalesce(r.metadata->>'note',''),r.indexed_at,m.metric,m.unit,m.value,r.metadata->>'by' FROM resources r
                  LEFT JOIN measurements m ON m.resource_id=r.id AND m.sample_key='value'
                WHERE {Own} AND r.provider='log' AND r.subject_id=@s AND r.metadata->>'log'=@log AND r.local_date>=@from
                ORDER BY r.local_date DESC,r.indexed_at DESC,r.id LIMIT @limit+1
                """, ("s", feed.Subject!), ("log", feed.Log!), ("from", today.AddDays(1 - feed.Days!.Value)), ("limit", MaxRows), ("principal", principal)))
            await using (var reader = await cmd.ExecuteReaderAsync(ct))
                while (await reader.ReadAsync(ct))
                {
                    var entry = new JsonObject { ["id"] = reader.GetGuid(0).ToString(), ["date"] = Day(reader.GetFieldValue<DateOnly>(1)),
                        ["type"] = reader.IsDBNull(2) ? "note" : reader.GetString(2), ["at"] = Instant(reader.GetFieldValue<DateTimeOffset>(4)) };
                    if (!reader.IsDBNull(5))
                    {
                        if ((string?)entry["type"] == "check") entry["check"] = reader.GetString(5);
                        else { entry["metric"] = reader.GetString(5); entry["unit"] = reader.GetString(6); entry["value"] = reader.GetDouble(7); }
                    }
                    if (reader.GetString(3) is { Length: > 0 } note) entry["note"] = note;
                    // Written by a share's guest, someone outside the household (docs/security.md, The guest door): said on
                    // the entry, so a reader, an AI client among them, never takes its note for the household's own words.
                    if (!reader.IsDBNull(8) && reader.GetString(8) == "guest") entry["by"] = "guest";
                    entries.Add(entry);
                }
            await tx.CommitAsync(ct);
            var payload = new JsonObject { ["kind"] = "log", ["log"] = feed.Log, ["subject"] = feed.Subject, ["status"] = "ok",
                ["asOf"] = Instant(DateTimeOffset.UtcNow), ["days"] = feed.Days,
                ["from"] = Day(today.AddDays(1 - feed.Days!.Value)), ["to"] = Day(today) };
            var truncated = entries.Count > MaxRows;
            payload["entries"] = new JsonArray(entries.Take(MaxRows).Reverse().Select(e => (JsonNode)e).ToArray());
            payload["truncated"] = truncated;
            return payload;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new JsonObject { ["kind"] = "log", ["log"] = feed.Log, ["subject"] = feed.Subject, ["status"] = "unavailable",
                ["asOf"] = Instant(DateTimeOffset.UtcNow), ["reason"] = "This log can't be read right now." };
        }
    }

    // The native memories its reader reads that match a memories feed's filters (MemoryMatch, as the app's Memories view
    // lists them), newest first, never one held for review or in the trash, nor, unless its status filter names them, one
    // marked wrong: count (how many match in all), memories (at most limit) and truncated (more match than it gives).
    async Task<JsonObject> MemoriesFeed(Guid principal, DashboardFeed feed, bool preview, CancellationToken ct)
    {
        if (!MemorySettings.ToolsOn(Settings)) return Memories(feed, "unavailable", "Memories are off in this install (memory.tools).");
        var match = feed.Matched();
        var work = MemorySettings.WorkOn(Settings);
        if (match.Worked && !work) return Memories(feed, "unavailable", "Work items are off in this install (memory.work).");
        try
        {
            var limit = feed.Limit!.Value;
            var found = await new MemoryStore(db.Source).Matching(principal, match, preview ? Math.Min(limit, PreviewMemories) : limit,
                feed.FullText == true ? null : MemoryPreview, ct);
            if (found.UnknownProjects.Count > 0)
                return Memories(feed, "unavailable", Reason($"This feed names a project you don't read: {string.Join(", ", found.UnknownProjects)}."));
            var payload = Memories(feed, "ok", null);
            payload["count"] = found.Count;
            // A dispatched work item carries its dispatch: its state, lead and worker, and who owns the next action. Its next
            // action is a person's while its lead or worker waits on a question in its T3 thread.
            var ledger = work ? await new Knowledge.Connectors.DispatchStore(db.Source).Views(
                [.. found.Items.Where(m => m.Memory.Work is not null).Select(m => m.Memory.Id)], ct,
                adapters.Enabled.OfType<Connectors.ConnectorHost>().FirstOrDefault()?.Runtime.Asking()) : new Dictionary<Guid, JsonObject>();
            // A work item in Review says whether the owner may close it from a page, or why not (migration 111).
            var closing = work ? await Connectors.AgentTeam.Closing(db.Source,
                [.. found.Items.Where(m => m.Memory.Work?.State == "review").Select(m => m.Memory.Id)], ct) : new Dictionary<Guid, Connectors.AgentTeam.Closable>();
            // Every work item says whether this reader may change its status from a page, and what a change would end now
            // (migration 112); and what a note on it does: whether this reader may add one, whom it tells, or that it waits on
            // the ticket (migration 113). Each read on its own, as Grill's below: a fault leaves only its part of the cards null.
            IReadOnlyDictionary<Guid, Connectors.AgentTeam.TicketStatus> statuses = new Dictionary<Guid, Connectors.AgentTeam.TicketStatus>();
            IReadOnlyDictionary<Guid, (string Tells, string? Refusal)> noting = new Dictionary<Guid, (string, string?)>();
            Guid[] items = [.. found.Items.Where(m => m.Memory.Work is not null).Select(m => m.Memory.Id)];
            if (work)
            {
                try
                {
                    if (StandInFault.Value == "work.status") throw new InvalidOperationException("A stand-in fault.");
                    statuses = await Connectors.AgentTeam.Statuses(db.Source, principal, items, ct);
                }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    Console.Error.WriteLine($"The memories feed left out each card's status: {e.GetType().Name}: {e.Message}");
                }
                try
                {
                    if (StandInFault.Value == "work.note") throw new InvalidOperationException("A stand-in fault.");
                    noting = await Connectors.AgentTeam.Noting(db.Source, principal, items, ct);
                }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    Console.Error.WriteLine($"The memories feed left out each card's note: {e.GetType().Name}: {e.Message}");
                }
            }
            // A work item in Backlog or Ready says whether Grill it starts a T3 session on it now, or why not (migration 114). Read
            // on its own: a fault leaves every card's grill null, and the rest of the feed as it is.
            var grilling = new Dictionary<Guid, JsonObject>();
            if (work && adapters.Enabled.OfType<Connectors.ConnectorHost>().FirstOrDefault() is { } sessions)
                try
                {
                    if (StandInFault.Value == "work.grill") throw new InvalidOperationException("A stand-in fault.");
                    foreach (var (id, grill) in await new Connectors.AgentTeam(db.Source, sessions.Runtime).Grilling(principal,
                        await Connectors.ConnectorStatus.Readable(db.Source, principal, ct),
                        [.. found.Items.Where(m => m.Memory.Work?.State is "backlog" or "ready").Select(m => m.Memory.Id)], ct))
                        grilling[id] = grill;
                }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    Console.Error.WriteLine($"The memories feed left out each card's grill: {e.GetType().Name}: {e.Message}");
                    grilling.Clear();
                }
            // A ticket the orchestrator or a lead filed says so (migration 117): who, approved on its own or not, and whether it
            // counts toward its project's limit. Read on its own: a fault leaves every card's filed null.
            IReadOnlyDictionary<Guid, JsonObject> filings = new Dictionary<Guid, JsonObject>();
            if (work)
                try { filings = await Connectors.Dispatcher.Filings(db.Source, items, ct); }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    Console.Error.WriteLine($"The memories feed left out each card's filed: {e.GetType().Name}: {e.Message}");
                }
            // A goal says so, with its number of done-lines (migration 134). Read on its own: a fault leaves every card's goal null.
            IReadOnlyDictionary<Guid, int> goals = new Dictionary<Guid, int>();
            if (work)
                try { goals = await new Connectors.DispatchStore(db.Source).Goals(items, ct); }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    Console.Error.WriteLine($"The memories feed left out each card's goal: {e.GetType().Name}: {e.Message}");
                }
            // A goal's report: the checker's newest look of each number and what it found (migration 135). Read on its own too.
            IReadOnlyDictionary<Guid, JsonArray> reports = new Dictionary<Guid, JsonArray>();
            if (work && goals.Count > 0)
                try { reports = await new Connectors.DispatchStore(db.Source).Reports([.. goals.Keys], ct); }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    Console.Error.WriteLine($"The memories feed left out each goal's report: {e.GetType().Name}: {e.Message}");
                }
            // A goal's done-lines, each with where it stands, and its Learn question (migration 137). Read on its own too: a
            // fault leaves each goal's lines empty and its learn null.
            IReadOnlyDictionary<Guid, Connectors.DispatchStore.GoalPage> pages = new Dictionary<Guid, Connectors.DispatchStore.GoalPage>();
            if (work && goals.Count > 0)
                try
                {
                    if (StandInFault.Value == "work.goal") throw new InvalidOperationException("A stand-in fault.");
                    pages = await new Connectors.DispatchStore(db.Source).GoalPages([.. goals.Keys], ct);
                }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    Console.Error.WriteLine($"The memories feed left out each goal's done-lines and Learn question: {e.GetType().Name}: {e.Message}");
                }
            // An idea of the ideas inbox says what its grills ended on and whether Grill it starts one now (migration 136). Read on
            // its own: a fault leaves every card's idea out.
            IReadOnlyDictionary<Guid, JsonObject> ideas = new Dictionary<Guid, JsonObject>();
            Guid[] others = [.. found.Items.Where(m => m.Memory.Work is null).Select(m => m.Memory.Id)];
            if (others.Length > 0)
                try
                {
                    if (StandInFault.Value == "idea") throw new InvalidOperationException("A stand-in fault.");
                    ideas = await Ideas(principal, others, ct);
                }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    Console.Error.WriteLine($"The memories feed left out each idea's grill: {e.GetType().Name}: {e.Message}");
                }
            payload["memories"] = new JsonArray([.. found.Items.Select(m =>
            {
                var item = Memory(m, work, ledger, closing, statuses, noting, grilling, filings, goals, reports, pages);
                if (ideas.TryGetValue(m.Memory.Id, out var idea)) item["idea"] = idea;
                return (JsonNode)item;
            })]);
            payload["truncated"] = found.Count > limit;
            if (found.Items.Count < Math.Min(limit, found.Count)) payload["previewOf"] = Math.Min(limit, found.Count);
            return payload;
        }
        catch (MemoryRefused e) { return Memories(feed, "unavailable", Reason(e.Message)); }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        { return Memories(feed, "unavailable", "These memories can't be read right now."); }
    }
    // Each idea among these memories (GrillIdeas.Ideas): its verdicts, newest first, and whether Grill it starts a grill of it
    // now (AgentTeam.IdeaGrilling; without agent sessions, why not). Other memories are left out.
    async Task<IReadOnlyDictionary<Guid, JsonObject>> Ideas(Guid principal, IReadOnlyCollection<Guid> memories, CancellationToken ct)
    {
        var found = new Dictionary<Guid, JsonObject>();
        var ideas = await GrillIdeas.Ideas(db.Source, principal, memories, ct);
        if (ideas.Count == 0) return found;
        var verdicts = await GrillIdeas.Verdicts(db.Source, [.. ideas], ct);
        IReadOnlyDictionary<Guid, JsonObject> grilling = new Dictionary<Guid, JsonObject>();
        if (adapters.Enabled.OfType<Connectors.ConnectorHost>().FirstOrDefault() is { } sessions)
            grilling = await new Connectors.AgentTeam(db.Source, sessions.Runtime) { GrillTool = MemorySettings.GrillOn(Settings) }
                .IdeaGrilling(principal, await Connectors.ConnectorStatus.Readable(db.Source, principal, ct), [.. ideas], ct);
        foreach (var id in ideas)
            found[id] = new JsonObject
            {
                ["grill"] = grilling.GetValueOrDefault(id)?.DeepClone()
                    ?? new JsonObject { ["ok"] = false, ["reason"] = "Grill starts a T3 session, and agent sessions are off in this install.", ["session"] = null },
                ["verdicts"] = new JsonArray([.. (verdicts.GetValueOrDefault(id) ?? []).Select(v => (JsonNode)GrillIdeas.Json(v))]),
            };
        return found;
    }

    // A memories feed's payload before its memories: its filters as it reads them and its limit.
    static JsonObject Memories(DashboardFeed feed, string status, string? reason)
    {
        var payload = new JsonObject { ["kind"] = "memories", ["status"] = status, ["asOf"] = Instant(DateTimeOffset.UtcNow),
            ["where"] = feed.Matched().ToJson(), ["limit"] = feed.Limit };
        if (reason is not null) payload["reason"] = reason;
        return payload;
    }
    static string Reason(string text) => text.Length <= 300 ? text : text[..299] + "…";

    // One memory as a memories feed gives it: its id and its star's, scope and owner, project (with its star), tags, kind,
    // status, what it is now (current, replaced, ended or retracted: MemoryRecord.State, as the Memories list says it), when
    // it was written and last changed, its due date, a preview of its words as the Memories list cuts it, and
    // for a work item (with memory.work on) its type, state, priority, assignee, claim (who holds it and until when; never
    // the claim's id), whether it is blocked, what it waits on and how far all it depends on has come (how many, and how
    // many of those are done and cancelled), dispatch: where its approval stands with its lead, or null
    // (docs/dev/dispatch.md), and close: for one in Review, whether the owner may close it from a page ({ok, reason: the
    // words a Close is refused with, revision: the one a Close names, since: when it entered Review this time}), else null;
    // status: whether this reader may set
    // its status or delete it from a page, and what that would end ({ok, reason, revision, ends, warning, pieces},
    // migration 112); note: what a note on it does ({tells: whom it tells, or that it waits on the ticket, in the card's
    // words; ok and reason: whether this reader may add one, as the status menu's refusal says; revision: the one a note
    // names}, migration 113); grill: for one in Backlog or Ready, while Grill is set
    // up, whether Grill it starts a T3 session on it now ({ok, reason, session}: AgentTeam.Grilling, migration 114), else
    // null; filed: for one the orchestrator or a lead filed ({by, approved, waiting, at, goal, doneLine}, migrations 117 and
    // 134), else null; and goal: for a goal, a milestone with two to five done-lines ({doneLines, report}, migration 134), else
    // null. report: the fresh checker's newest look of each number (migration 135), [{look, state, findings: [{kind, route,
    // doneLine, rule, why, answer, disputed}]}], empty before its first look. lines: each done-line with where it stands
    // ([{line, text, state: met, unmet, yours or unchecked}], DispatchStore.GoalPages); learn: its Learn question
    // (goal_learn_state, migration 137: {charter, waits, answer, line, at, asks, askAt, suggestion: {id, state}, unsuggested}),
    // null when its project has no charter and it has no answer.
    // Never a hold: a feed gives no held memory.
    static JsonObject Memory(MemoryMatched found, bool work, IReadOnlyDictionary<Guid, JsonObject> ledger, IReadOnlyDictionary<Guid, Connectors.AgentTeam.Closable> closing,
        IReadOnlyDictionary<Guid, Connectors.AgentTeam.TicketStatus> statuses, IReadOnlyDictionary<Guid, (string Tells, string? Refusal)> noting,
        IReadOnlyDictionary<Guid, JsonObject> grilling, IReadOnlyDictionary<Guid, JsonObject>? filings = null, IReadOnlyDictionary<Guid, int>? goals = null,
        IReadOnlyDictionary<Guid, JsonArray>? reports = null, IReadOnlyDictionary<Guid, Connectors.DispatchStore.GoalPage>? pages = null)
    {
        var m = found.Memory;
        return new JsonObject
        {
            ["id"] = m.Id.ToString(), ["graphId"] = MemoryStars.Key(m.Subject, m.Id).GraphId, ["scope"] = m.Scope, ["owner"] = m.Subject,
            ["project"] = m.Project is { } p ? new JsonObject { ["id"] = p.Id.ToString(), ["slug"] = p.Slug, ["name"] = p.Name,
                ["graphId"] = MemoryStars.ProjectKey(m.Subject, p.Id).GraphId } : null,
            ["tags"] = new JsonArray([.. m.Tags.Select(t => (JsonNode)t)]), ["kind"] = m.Kind, ["status"] = m.Status, ["state"] = m.State,
            ["createdAt"] = Instant(m.CreatedAt), ["updatedAt"] = Instant(m.UpdatedAt),
            ["due"] = m.Due is { } d ? new JsonObject { ["at"] = Instant(d.At), ["local"] = d.Local, ["kind"] = d.Kind } : null,
            ["preview"] = m.Content, ["truncated"] = m.Truncated,
            ["work"] = work && m.Work is { } w ? new JsonObject
            {
                ["type"] = w.Type, ["state"] = w.State, ["priority"] = w.Priority,
                ["assignee"] = w.Assignee is { } a ? new JsonObject { ["kind"] = a.Kind, ["name"] = a.Name } : null,
                ["claim"] = w.Claim is { } c ? new JsonObject { ["label"] = c.Label, ["claimedAt"] = Instant(c.ClaimedAt), ["expiresAt"] = Instant(c.ExpiresAt) } : null,
                ["blocked"] = found.Blocked,
                ["blockedBy"] = new JsonArray([.. found.BlockedBy.Select(b => (JsonNode)new JsonObject { ["id"] = b.Id.ToString(),
                    ["graphId"] = MemoryStars.Key(m.Subject, b.Id).GraphId, ["type"] = b.Type, ["state"] = b.State, ["priority"] = b.Priority })]),
                ["dependencies"] = Counted(found.Depends ?? MemoryWorkDepends.None),
                ["dispatch"] = ledger.GetValueOrDefault(m.Id)?.DeepClone(),
                ["close"] = closing.TryGetValue(m.Id, out var shut) ? Connectors.AgentTeam.CloseCard(shut, m.Revision) : null,
                ["status"] = statuses.TryGetValue(m.Id, out var status) ? Connectors.AgentTeam.StatusCard(status, m.Revision) : null,
                ["note"] = noting.TryGetValue(m.Id, out var note)
                    ? new JsonObject { ["ok"] = note.Refusal is null, ["reason"] = note.Refusal, ["tells"] = note.Tells, ["revision"] = m.Revision } : null,
                ["grill"] = grilling.GetValueOrDefault(m.Id)?.DeepClone(),
                ["filed"] = filings?.GetValueOrDefault(m.Id)?.DeepClone(),
                ["goal"] = goals is not null && goals.TryGetValue(m.Id, out var lines)
                    ? new JsonObject
                    {
                        ["doneLines"] = lines, ["report"] = reports?.GetValueOrDefault(m.Id)?.DeepClone() ?? new JsonArray(),
                        ["lines"] = pages?.GetValueOrDefault(m.Id)?.Lines.DeepClone() ?? new JsonArray(),
                        ["learn"] = pages?.GetValueOrDefault(m.Id)?.Learn?.DeepClone(),
                    } : null,
            } : null,
        };
    }

    static JsonObject Counted(MemoryWorkDepends d) => new() { ["total"] = d.Total, ["done"] = d.Done, ["cancelled"] = d.Cancelled };

    // Why feeds a harness gives can't be served in this install, or null: a memories feed with memory.tools off, or one
    // with a work filter with memory.work off. save_dashboard, dashboard_data and Studio refuse them; a saved feed read
    // after the setting changed is unavailable instead.
    public string? Unserved(IReadOnlyList<DashboardFeed> feeds)
    {
        for (var i = 0; i < feeds.Count; i++)
        {
            if (feeds[i].Kind == "projects" && !MemorySettings.ToolsOn(Settings)) return $"feeds[{i}]: collections are off in this install (memory.tools)";
            if (feeds[i].Kind != "memories") continue;
            if (!MemorySettings.ToolsOn(Settings)) return $"feeds[{i}]: a memories feed reads native memories, which are off in this install (memory.tools)";
            if (feeds[i].Matched().Worked && !MemorySettings.WorkOn(Settings)) return $"feeds[{i}].where: work items are off in this install (memory.work)";
        }
        return null;
    }

    // The first memories feed naming a project `principal` doesn't read, in words a save refuses it with, or null.
    public async Task<string?> UnknownProjects(Guid principal, IReadOnlyList<DashboardFeed> feeds, CancellationToken ct)
    {
        var store = new MemoryStore(db.Source);
        for (var i = 0; i < feeds.Count; i++)
        {
            if (feeds[i].Kind != "memories" || feeds[i].Matched().Projects is not { Count: > 0 } named) continue;
            if (await store.UnknownProjects(principal, named, ct) is { Count: > 0 } unknown)
            {
                var known = await store.KnownProjects(principal, 10, ct);
                return $"feeds[{i}].where.project names no project you read: {string.Join(", ", unknown)}"
                    + (known.Count > 0 ? $"; known projects: {string.Join(", ", known)}" : "");
            }
        }
        return null;
    }

    // The most project stars a dashboard is placed beside, as many as the stars one may name.
    public const int MaxProjectStars = 12;
    // The project stars a version that names no star is placed beside on the sky (docs/dev/screens.md 10.12): the
    // projects its memories feeds name in a project filter that is not negated, among those `principal` reads, found as
    // the feed finds them (MemoryStore.NamedProjects), at most MaxProjectStars, by name: `[{graphId, title}]`. None with
    // memory.tools off, where such a feed reads nothing, and none for a filter that leaves projects out, which says what a
    // board is not about.
    public async Task<JsonArray> ProjectStars(Guid principal, IReadOnlyList<DashboardFeed> feeds, CancellationToken ct)
    {
        string[] named = MemorySettings.ToolsOn(Settings)
            ? [.. feeds.Where(f => f.Kind == "memories").Select(f => f.Matched().Project).OfType<MemoryAny<string>>().Where(p => !p.Not)
                .SelectMany(p => p.Values).Distinct(StringComparer.Ordinal)]
            : [];
        var projects = await new MemoryStore(db.Source).NamedProjects(principal, named, ct);
        return new JsonArray([.. projects.Take(MaxProjectStars).Select(p => (JsonNode)new JsonObject
        {
            ["graphId"] = MemoryStars.ProjectKey(p.Subject, p.Id).GraphId,
            // Its star's title (MemoryStars), which the map shows.
            ["title"] = p.Name.Length <= 1000 ? p.Name : p.Name[..999] + "…",
        })]);
    }

    // A memory's current text (read from its source now) or a saved record's text, through the graph's content read.
    async Task<JsonObject> Text(Guid principal, DashboardFeed feed, DiscoveryRecord record, CancellationToken ct)
    {
        var page = await host.Read(principal, null, null, ct, new GraphQuery("content", feed.Star));
        if (page.nodes is not [var node] || node.resource.content is not { } text)
            return Unavailable(feed, record, record.Kind == "memory"
                ? "This memory's text is unavailable right now." : "This star has no text of its own; read it with links.");
        var payload = Base(feed, record, "ok");
        payload["format"] = "text"; payload["title"] = record.Title;
        payload["modifiedAt"] = node.resource.sourceModifiedAt is { } modified ? Instant(modified) : null;
        return Cut(payload, text, page.issues.Any(i => i.reason.StartsWith("Showing the first", StringComparison.Ordinal)));
    }
    static JsonObject Cut(JsonObject payload, string text, bool truncated = false)
    {
        payload["text"] = text.Length > MaxText ? text[..MaxText] : text;
        payload["truncated"] = truncated || text.Length > MaxText;
        return payload;
    }

    // A document an adapter reads from its source: its own format, title and text or sheets, merged into the feed's shape.
    static async Task<JsonObject> SourceContents(DashboardFeed feed, DiscoveryRecord record, IDocumentSource source, CancellationToken ct)
    {
        if (await source.Contents(record, ct) is not { } read) return Unavailable(feed, record, "This document's contents can't be read right now.");
        var payload = Base(feed, record, read["status"]?.GetValue<string>() ?? "ok");
        foreach (var (name, value) in read.ToArray())
            if (name is not ("kind" or "star" or "asOf" or "status")) payload[name] = value?.DeepClone();
        if (payload["text"] is JsonValue text && text.GetValue<string>() is { } body) return Cut(payload, body, payload["truncated"]?.GetValue<bool>() == true);
        return payload;
    }

    // The stars around one, as explore_graph shows them, and the links among them.
    async Task<JsonObject> Links(Guid principal, DashboardFeed feed, DiscoveryRecord record, CancellationToken ct)
    {
        // The star itself comes first and counts toward explore_graph's limit.
        var page = await host.Explore(principal, null, feed.Star, 1, Math.Min(feed.Limit!.Value + 1, GraphExplorer.MaxStars), ct);
        var payload = Base(feed, record, "ok");
        payload["stars"] = JsonSerializer.SerializeToNode(page.stars.Where(s => s.graphId != feed.Star).Take(feed.Limit.Value).ToArray());
        payload["links"] = JsonSerializer.SerializeToNode(page.links);
        payload["truncated"] = page.truncated;
        return payload;
    }

    // The same payload with fewer rows and less text, saying how much there is. A contents feed whose page asked for its
    // whole text (fullText) keeps it, and every sheet row, as the full read gives them: a card that needs the whole
    // document, such as a plan whose weekly schedule starts past the first PreviewText characters, can't work from a cut.
    // It is read once either way, and its size still counts toward the dashboard's MaxBytes; every other feed is cut.
    internal static JsonObject Preview(DashboardFeed feed, JsonObject full)
    {
        if (feed is { Kind: "contents", FullText: true }) return full;
        var payload = (JsonObject)full.DeepClone();
        if (payload["rows"] is JsonArray rows && rows.Count > PreviewRows)
        {
            payload["previewOf"] = rows.Count;
            var kept = rows.Skip(rows.Count - PreviewRows).Select(r => r!.DeepClone()).ToArray();
            payload["rows"] = new JsonArray(kept);
            if (payload["records"] is JsonObject records)
            {
                var used = kept.Select(r => (string?)r!["record"]).ToHashSet(StringComparer.Ordinal);
                foreach (var id in records.Select(r => r.Key).Where(id => !used.Contains(id)).ToArray()) records.Remove(id);
            }
        }
        if (payload["text"] is JsonValue value && value.GetValue<string>() is { Length: > PreviewText } text)
        { payload["previewOf"] = text.Length; payload["text"] = text[..PreviewText]; }
        if (payload["sheets"] is JsonArray sheets)
            foreach (var sheet in sheets.OfType<JsonObject>())
                if (sheet["rows"] is JsonArray tab && tab.Count > PreviewSheetRows)
                { sheet["previewOf"] = tab.Count; sheet["rows"] = new JsonArray(tab.Take(PreviewSheetRows).Select(r => r!.DeepClone()).ToArray()); }
        return payload;
    }
}
