using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Knowledge.Relationships;
using Npgsql;

namespace Knowledge;

// A project's releases (docs/dev/agent-team.md, The Releases view): what waits to go out, and what went
// out in each version, read from the records Rhythm already keeps. No release table of its own. A release is a versioned
// delivery to one target:
// - Public GitHub and the Play Store: one release ticket per version, a work item of the project tagged `release` plus its
//   target's tag (public-release, google-play). Its words carry its record, one labelled line each (Version, Released,
//   Commit, Tag, CI run, Store read-back, Artifact, Link, Notes, Verification; the last of a label wins, Notes add up), and
//   it links each ticket it shipped as drawn_from. Open (not Done) it is the version being packaged; Done it went out.
// - The launcher APK: the verified report of the ticket that shipped it, the `launcher-apk` entry of its verified.checks,
//   whose evidence starts with the version ("0.1.27 (code 28) ..."). No release ticket per APK.
// A target's waiting queue is its ready tag: public-release-ready for Public GitHub; the APK ships with its ticket and the
// Play Store has none. Each is read for this reader through the memories' one read predicate (Database.Visible), in the
// projects asked about only: nothing of another project, and nothing Private or Household the reader may not read. A
// missing detail is null, which the page shows as "not recorded"; nothing is made up.
public sealed record ReleaseTarget(string Key, string Name, string? Tag, string? Ready, string? Shipped);

// What a release ticket's words record (ReleaseRecord.Read).
public sealed record ReleaseFields(string? Version, int? Code, string? Released, string? Commit, string? Tag, string? Ci, string? ReadBack,
    string? Artifact, string? Link, IReadOnlyList<string> Notes, string? Verification);

public static partial class ReleaseRecord
{
    public const string Tag = "release", ApkCheck = "launcher-apk";
    // The public release calls that keep a ticket out of every queue, whatever ready tag is beside them (migration 149).
    public static readonly string[] HeldCalls = ["public-release-private", "public-release-pending"];
    public static readonly IReadOnlyList<ReleaseTarget> Targets =
    [
        new("public-github", "Public GitHub", "public-release", "public-release-ready", "public-release-shipped"),
        new("launcher-apk", "Launcher APK", null, null, null),
        new("play-store", "Play Store", "google-play", null, null),
    ];
    public static ReleaseTarget? Target(string key) => Targets.FirstOrDefault(t => t.Key == key);
    // The most of each a project's releases give: versions and waiting tickets per target, notes per version, and the
    // characters of one recorded value.
    public const int MaxVersions = 50, MaxWaiting = 100, MaxNotes = 8, MaxValue = 300, MaxTitle = 200;

    // A labelled line, at the start of a line or of a dated update ("[Update 2026-12-05]: Version: 0.1.0-alpha.6").
    [GeneratedRegex(@"^(?:\[Update [^\]]{1,32}\]:\s*)?(Version|Released|Commit|Tag|CI run|Store read-back|Artifact|Link|Notes?|Verification):[ \t]*(\S.*?)\s*$",
        RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex Labelled();
    // A version as people write one: 0.1.0-alpha.5, v0.1.27, 0.22.1/code35, 0.1.27 (code 28).
    [GeneratedRegex(@"(?<![\w.])v?(\d+\.\d+(?:\.\d+)*(?:-[0-9A-Za-z]+(?:\.[0-9A-Za-z]+)*)?)(?:\s*/\s*code\s*(\d{1,9})|\s*\(code\s*(\d{1,9})\))?",
        RegexOptions.IgnoreCase)]
    private static partial Regex Versioned();

    // The record a release ticket's words carry, with its Done summary as the last place its version is looked for: a
    // Version line, else the first version its title names, else its summary's.
    public static ReleaseFields Read(string content, string? summary)
    {
        string? version = null, released = null, commit = null, tag = null, ci = null, readBack = null, artifact = null, link = null, verification = null;
        int? code = null;
        var notes = new List<string>();
        foreach (Match m in Labelled().Matches(content))
        {
            var value = Cut(m.Groups[2].Value, MaxValue);
            switch (m.Groups[1].Value.ToLowerInvariant())
            {
                case "version": (version, code) = Version(value) is { } v ? (v.Version, v.Code) : (value, null); break;
                case "released": released = value; break;
                case "commit": commit = value; break;
                case "tag": tag = value; break;
                case "ci run": ci = value; break;
                case "store read-back": readBack = value; break;
                case "artifact": artifact = value; break;
                case "link": link = value; break;
                case "verification": verification = value; break;
                default:
                    if (notes.Count < MaxNotes && !notes.Contains(value)) notes.Add(value);
                    break;
            }
        }
        if (version is null && (Version(Title(content)) ?? (summary is null ? null : Version(summary))) is { } found) (version, code) = (found.Version, found.Code);
        return new(version, code, released, commit, tag, ci, readBack, artifact, link, notes, verification);
    }

    // The first version these words name, with its version code when they give one.
    public static (string Version, int? Code)? Version(string words)
    {
        var m = Versioned().Match(words);
        if (!m.Success) return null;
        var code = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value : null;
        return (m.Groups[1].Value, code is null ? null : int.Parse(code, System.Globalization.CultureInfo.InvariantCulture));
    }

    // The version a launcher-apk check's evidence starts with, or null when it starts with none (an older report).
    public static (string Version, int? Code)? ApkVersion(string evidence)
    {
        var trimmed = evidence.TrimStart();
        var m = Versioned().Match(trimmed);
        return m.Success && m.Index == 0 ? Version(trimmed) : null;
    }

    public static string Title(string content) => Cut(content.Split('\n', 2)[0].Trim(), MaxTitle);
    static string Cut(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    // The words of the release ticket Package these files for a target's waiting tickets: plain words for the person and the
    // team, naming each ticket by its id only (their own words stay on them, linked), what the press approves (the
    // packaging) and what it does not (publishing), and the record its version takes once it ships.
    public static string Words(ReleaseTarget target, IReadOnlyList<Guid> tickets) => string.Join("\n", [
        $"Release: {target.Name}, {tickets.Count} ticket{(tickets.Count == 1 ? "" : "s")} waiting to go out",
        "",
        "Filed with Package these on Projects. The press is Good to go for the packaging only: cut the candidate, run the checks and "
            + "write the release notes. Publishing waits for the owner's explicit approval, asked under Needs you, as the project's own rules "
            + "say: nothing is pushed, tagged, uploaded or published before it.",
        "",
        $"Target: {target.Name} (tags {Tag} and {target.Tag}). The tickets waiting ({target.Ready}), each linked from this ticket as drawn_from:",
        .. tickets.Select(t => t.ToString("D")),
        "",
        "Once it ships, its record goes on this ticket, one line each: Version, Released (the date), Commit, Tag, CI run, Notes (short "
            + "plain lines) and Verification. A ticket that does not ship in it is unlinked, and the shipped ones move from "
            + $"{target.Ready} to {target.Shipped}.",
    ]);
}

// What Package these did: the release ticket it filed, or the one already open for the target (Filed false), its revision,
// whether its Good to go is in force, its first line, its project's slug and how many tickets it links.
public sealed record ReleaseFiled(Guid Work, int Revision, bool Filed, bool Approved, string Title, string Slug, int Tickets);

public sealed partial class MemoryStore
{
    // A memory the reader reads now, as every read path reads it, and in none of the states a feed leaves out: held for
    // review, in the trash, marked wrong or ended. `m` is the memory, `r` its resources row (From's join).
    static string Readable(string m, string r) => $"""
        {Database.Visible(r)} AND {m}.hold IS NULL AND {m}.status<>'deprecated' AND ({m}.valid_until IS NULL OR {m}.valid_until>now())
          AND NOT EXISTS(SELECT 1 FROM memory_trash x WHERE x.memory_id={m}.id)
        """;
    static string Resource(string m, string r) =>
        $"JOIN resources {r} ON {r}.id={m}.id AND {r}.provider='memory' AND {r}.relationship_snapshot IS NULL AND {r}.external_id={m}.id::text";

    // The releases of each of these projects (the reader's portfolio), for the projects feed: {targets: [{key, name, queue,
    // waiting, packaging, versions}]}, a target listed when it has any of them, or, for the launcher APK, when a ticket of the
    // project names launcher-apk among its completion checks (it ships through its tickets). waiting: the tickets tagged
    // its ready tag, but cancelled ones; null for a target with no queue. packaging: its release tickets not Done yet (the
    // newest first). versions: its versions, the newest first.
    public async Task<IReadOnlyDictionary<Guid, JsonObject>> Releases(Guid principal, IReadOnlyCollection<Guid> projects, CancellationToken ct)
    {
        var found = new Dictionary<Guid, JsonObject>();
        if (projects.Count == 0) return found;
        var ids = projects.ToArray();
        var tagged = ReleaseRecord.Targets.Where(t => t.Tag is not null).ToArray();
        var queued = ReleaseRecord.Targets.Where(t => t.Ready is not null).ToArray();
        await using var c = await source.OpenConnectionAsync(ct);

        // The release tickets, Done or not (but cancelled), with their Done summary and when they last became Done.
        var tickets = new List<(Guid Id, string Subject, Guid Project, string[] Tags, string Content, string State, DateTimeOffset Created, string? Summary,
            DateTimeOffset? DoneAt, bool Approved)>();
        await using (var cmd = Database.Command(c, null, $"""
            SELECT m.id,m.subject_id,m.project_id,m.tags,m.content,w.state,m.created_at,
              CASE WHEN w.state='done' THEN (SELECT e.detail->>'summary' FROM memory_events e WHERE e.memory_id=m.id AND e.event='work_changed'
                AND e.revision=(SELECT max(s.revision) FROM memory_work_states s WHERE s.memory_id=m.id AND s.revision<=m.revision) ORDER BY e.id DESC LIMIT 1) END,
              CASE WHEN w.state='done' THEN (SELECT min(s.recorded_at) FROM memory_work_states s WHERE s.memory_id=m.id AND s.state='done'
                AND NOT EXISTS(SELECT 1 FROM memory_work_states n WHERE n.memory_id=m.id AND n.revision>s.revision AND n.state IS DISTINCT FROM 'done')) END,
              work_current_grant(m.id) IS NOT NULL
            FROM memories m {Resource("m", "r")} JOIN memory_work w ON w.memory_id=m.id
            WHERE m.project_id=ANY(@projects) AND m.tags @> ARRAY[@release]::text[] AND m.tags && @tags AND w.state<>'cancelled' AND {Readable("m", "r")}
            ORDER BY m.created_at DESC,m.id LIMIT @max
            """, ("principal", principal), ("projects", ids), ("release", ReleaseRecord.Tag), ("tags", tagged.Select(t => t.Tag!).ToArray()),
            ("max", ReleaseRecord.MaxVersions * ids.Length * tagged.Length)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                tickets.Add((r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetFieldValue<string[]>(3), r.GetString(4), r.GetString(5),
                    r.GetFieldValue<DateTimeOffset>(6), r.IsDBNull(7) ? null : r.GetString(7), r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8), r.GetBoolean(9)));

        // The tickets each release ticket shipped: those it links as drawn_from (a person's or an AI client's link, never a
        // suggestion), each one the reader reads.
        var shipped = new Dictionary<Guid, List<JsonObject>>();
        if (tickets.Count > 0)
            await using (var cmd = Database.Command(c, null, $"""
                SELECT l.source_id,t.id,t.subject_id,t.content,w.state,w.work_type
                FROM made_links l JOIN memories t ON t.id=l.target_id {Resource("t", "tr")} LEFT JOIN memory_work w ON w.memory_id=t.id
                WHERE l.source_id=ANY(@releases) AND l.type='drawn_from' AND l.lifecycle='active' AND l.verification<>'suggested' AND {Readable("t", "tr")}
                ORDER BY l.source_id,t.created_at,t.id
                """, ("principal", principal), ("releases", tickets.Select(t => t.Id).ToArray())))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct))
                {
                    var list = shipped.TryGetValue(r.GetGuid(0), out var l) ? l : shipped[r.GetGuid(0)] = [];
                    if (list.Count < ReleaseRecord.MaxWaiting)
                        list.Add(Ticket(r.GetGuid(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5)));
                }

        // The tickets waiting in each target's queue: tagged its ready tag, not its shipped one (a shipped ticket went out,
        // whatever tag was left beside it), not called private or pending (whatever ready tag is beside the call), and not
        // cancelled.
        var waiting = new Dictionary<(Guid Project, string Target), List<JsonObject>>();
        foreach (var t in queued)
            await using (var cmd = Database.Command(c, null, $"""
                SELECT m.project_id,m.id,m.subject_id,m.content,w.state,w.work_type
                FROM memories m {Resource("m", "r")} JOIN memory_work w ON w.memory_id=m.id
                WHERE m.project_id=ANY(@projects) AND m.tags @> ARRAY[@ready]::text[] AND NOT m.tags @> ARRAY[@shipped]::text[]
                  AND NOT m.tags && @held::text[] AND w.state<>'cancelled' AND {Readable("m", "r")}
                ORDER BY m.created_at,m.id
                """, ("principal", principal), ("projects", ids), ("ready", t.Ready!), ("shipped", t.Shipped!), ("held", ReleaseRecord.HeldCalls)))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct))
                {
                    var key = (r.GetGuid(0), t.Key);
                    var list = waiting.TryGetValue(key, out var l) ? l : waiting[key] = [];
                    if (list.Count < ReleaseRecord.MaxWaiting) list.Add(Ticket(r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)));
                }

        // The launcher builds: each verified report whose launcher-apk evidence starts with a version, one version per
        // project with every ticket that shipped in it, as late as its last report.
        var builds = new Dictionary<(Guid Project, string Version), (int? Code, DateTimeOffset At, string Evidence, List<JsonObject> Tickets)>();
        await using (var cmd = Database.Command(c, null, $"""
            SELECT m.project_id,m.id,m.subject_id,m.content,w.state,w.work_type,q.detail->'checks'->>@check,q.written_at
            FROM work_receipts q JOIN memories m ON m.id=q.ticket {Resource("m", "r")} JOIN memory_work w ON w.memory_id=m.id
            WHERE q.outcome_kind='verified' AND jsonb_typeof(q.detail->'checks')='object' AND jsonb_typeof(q.detail->'checks'->@check)='string'
              AND m.project_id=ANY(@projects) AND {Readable("m", "r")}
            ORDER BY q.written_at,q.sequence
            """, ("principal", principal), ("projects", ids), ("check", ReleaseRecord.ApkCheck)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
            {
                var evidence = r.GetString(6);
                if (ReleaseRecord.ApkVersion(evidence) is not { } v) continue;
                var key = (r.GetGuid(0), v.Version);
                var at = r.GetFieldValue<DateTimeOffset>(7);
                var ticket = Ticket(r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5));
                if (builds.TryGetValue(key, out var b))
                {
                    if (!b.Tickets.Any(x => (string?)x["id"] == (string?)ticket["id"]) && b.Tickets.Count < ReleaseRecord.MaxWaiting) b.Tickets.Add(ticket);
                    builds[key] = (v.Code ?? b.Code, at, evidence, b.Tickets);
                }
                else builds[key] = (v.Code, at, evidence, [ticket]);
            }

        // The projects whose tickets name launcher-apk among their completion checks: they ship the launcher APK.
        var apk = new HashSet<Guid>();
        await using (var cmd = Database.Command(c, null, $"""
            SELECT p FROM unnest(@projects) p WHERE EXISTS(SELECT 1 FROM memories m {Resource("m", "r")} JOIN memory_work w ON w.memory_id=m.id
              WHERE m.project_id=p AND strpos(m.content,@check)>0 AND m.content ~ ('Completion checks v1:[^\n]*' || @check) AND {Readable("m", "r")})
            """, ("principal", principal), ("projects", ids), ("check", ReleaseRecord.ApkCheck)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) apk.Add(r.GetGuid(0));

        foreach (var project in ids)
        {
            var targets = new JsonArray();
            foreach (var t in ReleaseRecord.Targets)
            {
                var versions = new List<(DateTimeOffset At, JsonObject Version)>();
                var packaging = new JsonArray();
                if (t.Tag is not null)
                    foreach (var x in tickets.Where(x => x.Project == project && x.Tags.Contains(t.Tag)))
                    {
                        var ticket = Ticket(x.Id, x.Subject, x.Content, x.State, "task");
                        if (x.State != MemoryWork.Done)
                        {
                            ticket["approved"] = x.Approved;
                            packaging.Add(ticket);
                            continue;
                        }
                        var f = ReleaseRecord.Read(x.Content, x.Summary);
                        var at = x.DoneAt ?? x.Created;
                        versions.Add((at, new JsonObject
                        {
                            ["id"] = x.Id.ToString("D"), ["graphId"] = MemoryStars.Key(x.Subject, x.Id).GraphId, ["title"] = ReleaseRecord.Title(x.Content),
                            ["version"] = f.Version, ["code"] = f.Code, ["released"] = f.Released, ["at"] = ReleaseAt(at), ["summary"] = x.Summary,
                            ["commit"] = f.Commit, ["tag"] = f.Tag, ["ci"] = f.Ci, ["readBack"] = f.ReadBack, ["artifact"] = f.Artifact, ["link"] = f.Link,
                            ["notes"] = new JsonArray([.. f.Notes.Select(n => (JsonNode)n)]), ["verification"] = f.Verification,
                            ["tickets"] = shipped.TryGetValue(x.Id, out var list) ? new JsonArray([.. list.Select(j => (JsonNode)j.DeepClone())]) : null,
                        }));
                    }
                if (t.Key == "launcher-apk")
                    foreach (var ((p, version), b) in builds.Where(b => b.Key.Project == project))
                        versions.Add((b.At, new JsonObject
                        {
                            ["id"] = null, ["graphId"] = null, ["title"] = null, ["version"] = version, ["code"] = b.Code, ["released"] = null,
                            ["at"] = ReleaseAt(b.At), ["summary"] = null, ["commit"] = null, ["tag"] = null, ["ci"] = null, ["readBack"] = null,
                            ["artifact"] = null, ["link"] = null, ["notes"] = new JsonArray(), ["verification"] = ReleaseRecord.Title(b.Evidence),
                            ["tickets"] = new JsonArray([.. b.Tickets.Select(j => (JsonNode)j.DeepClone())]),
                        }));
                var queue = t.Ready is null ? null : waiting.TryGetValue((project, t.Key), out var w) ? w : [];
                var listed = versions.Count > 0 || packaging.Count > 0 || queue is { Count: > 0 } || t.Key == "launcher-apk" && apk.Contains(project);
                if (!listed) continue;
                targets.Add(new JsonObject
                {
                    ["key"] = t.Key, ["name"] = t.Name, ["queue"] = t.Ready, ["shipped"] = t.Shipped,
                    ["waiting"] = queue is null ? null : new JsonArray([.. queue.Select(j => (JsonNode)j.DeepClone())]),
                    ["packaging"] = packaging,
                    ["versions"] = new JsonArray([.. versions.OrderByDescending(v => v.At).Take(ReleaseRecord.MaxVersions).Select(v => (JsonNode)v.Version)]),
                });
            }
            found[project] = new JsonObject { ["targets"] = targets };
        }
        return found;
    }

    // A ticket as the Releases view lists it: its id and star (Open memory, or its card on the board), its first line, and
    // where it stands.
    static JsonObject Ticket(Guid id, string subject, string content, string? state, string? type) => new()
    {
        ["id"] = id.ToString("D"), ["graphId"] = MemoryStars.Key(subject, id).GraphId, ["title"] = ReleaseRecord.Title(content), ["state"] = state, ["type"] = type,
    };

    // Package these (Projects' Releases view; the team write package, AgentTeamPackage.cs): one release ticket for a target's
    // waiting tickets, filed by a person on the app, in the target's project, tagged `release` plus the target's tag, in
    // Backlog, linking each waiting ticket as drawn_from, all in one transaction under a lock on the project and target. The
    // page then approves it through the board's own Good to go write, so dispatch hands it on as any approved ticket. While a
    // release ticket of that target is open (not Done or Cancelled), nothing new is filed: the answer names that one. `asked`
    // is the waiting list the page showed; a list that changed since is refused, so the press files what the person saw.
    public async Task<ReleaseFiled> Package(Guid principal, Guid project, string target, IReadOnlyCollection<Guid> asked, Guid request, CancellationToken ct)
    {
        if (ReleaseRecord.Target(target) is not { Tag: not null, Ready: not null } t)
            throw new MemoryRefused("invalid", "target is public-github: Package these files a release for a target with a waiting queue.");
        await using var c = await source.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        async Task<List<object?[]>> Rows(string sql, params (string, object?)[] args)
        {
            await using var cmd = Database.Command(c, tx, sql, [("principal", principal), .. args]);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            var rows = new List<object?[]>();
            while (await r.ReadAsync(ct))
            {
                var row = new object?[r.FieldCount];
                for (var i = 0; i < r.FieldCount; i++) row[i] = r.IsDBNull(i) ? null : r.GetValue(i);
                rows.Add(row);
            }
            return rows;
        }
        if ((await Rows("SELECT principal_has_role(@principal,ARRAY['app'])"))[0][0] is not true)
            throw new MemoryRefused("forbidden", "A person presses Package these, on Projects in the app.");
        var named = await Rows($"SELECT p.slug,p.subject_id FROM memory_projects p WHERE p.id=@project AND {ProjectListed()}", ("project", project));
        if (named.Count == 0) throw new MemoryRefused("unknown_project", "That project isn't one you read.");
        var (slug, subject) = ((string)named[0][0]!, (string)named[0][1]!);
        // A Household project's tickets are the household's shared ones (a person's own project is private).
        if (subject != RhythmConfig.Household)
            throw new MemoryRefused("invalid", "Package these files a release in a Household project: dispatch works the household's shared tickets.");
        await Rows("SELECT pg_advisory_xact_lock(hashtextextended('rhythm-release:' || @project::text || ':' || @target,0))", ("project", project), ("target", t.Key));
        // A release ticket of this target still open: the second press files nothing.
        var open = await Rows($"""
            SELECT m.id,m.revision,m.content,work_current_grant(m.id) IS NOT NULL FROM memories m JOIN memory_work w ON w.memory_id=m.id
            WHERE m.project_id=@project AND m.tags @> ARRAY[@release,@tag]::text[] AND w.state NOT IN ('done','cancelled') AND m.status<>'deprecated'
              AND (m.valid_until IS NULL OR m.valid_until>now()) AND NOT EXISTS(SELECT 1 FROM memory_trash x WHERE x.memory_id=m.id)
            ORDER BY m.created_at DESC,m.id LIMIT 1
            """, ("project", project), ("release", ReleaseRecord.Tag), ("tag", t.Tag));
        if (open.Count > 0)
        {
            await tx.CommitAsync(ct);
            return new((Guid)open[0][0]!, (int)open[0][1]!, false, (bool)open[0][3]!, ReleaseRecord.Title((string)open[0][2]!), slug, 0);
        }
        var waiting = (await Rows($"""
            SELECT m.id FROM memories m {Resource("m", "r")} JOIN memory_work w ON w.memory_id=m.id
            WHERE m.project_id=@project AND m.tags @> ARRAY[@ready]::text[] AND NOT m.tags @> ARRAY[@shipped]::text[]
              AND NOT m.tags && @held::text[] AND w.state<>'cancelled' AND {Readable("m", "r")}
            ORDER BY m.created_at,m.id LIMIT @max
            """, ("project", project), ("ready", t.Ready), ("shipped", t.Shipped), ("held", ReleaseRecord.HeldCalls), ("max", ReleaseRecord.MaxWaiting))).Select(r => (Guid)r[0]!).ToList();
        if (waiting.Count == 0) throw new MemoryRefused("invalid", $"Nothing waits to go out to {t.Name} in this project, so nothing was filed.");
        if (!waiting.ToHashSet().SetEquals(asked))
            throw new MemoryRefused("conflict", $"The tickets waiting for {t.Name} changed since this page read them, so nothing was filed: look at the list again, then press Package these.");
        var draft = new MemoryDraft(ReleaseRecord.Words(t, waiting), [ReleaseRecord.Tag, t.Tag], "shared", null, null, null, slug, "projects", project);
        var (id, revision, held) = await CreateWorkIn(c, principal, draft, "task", null, new MemoryCall("app", null, $"package-{request:N}"), ct);
        if (held) throw new MemoryRefused("held", "Nothing was filed: its words would be held for review.");
        foreach (var ticket in waiting)
            await Rows("SELECT link_memories(@principal,@source,@ticket,'drawn_from',NULL,'app',NULL,false)", ("source", id), ("ticket", ticket));
        await tx.CommitAsync(ct);
        return new(id, revision, true, false, ReleaseRecord.Title(draft.Content), slug, waiting.Count);
    }

    static string ReleaseAt(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
}
