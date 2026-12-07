using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Knowledge.Relationships;
using Npgsql;

namespace Knowledge.Cli;

// Each template and its installation receipt commit together. The receipt lives in the backed-up
// database, so restarts and restores also preserve renamed, edited or deliberately removed content.
public static partial class StarterWorkspace
{
    public static bool Available(RhythmConfig config) => MemorySettings.WorkOn(config) && MemorySettings.CapsulesOn(config);

    public const string Usage = "Use starter workspace, starter groceries, starter project <slug>, starter agents <dashboard id>, starter tower, starter planets, "
        + "starter projects [<dashboard id>] (add --replace to install over a page changed since the starter installed it), "
        + "starter projects consolidate <Projects id> <duplicate id> [--dry-run] [--replace] [--retire], or starter projects unmerge <duplicate id> [--dry-run].";

    public static async Task<int> Run(DeployFolder deploy, string[] args, TextWriter output, CancellationToken ct)
    {
        string[] flags = ["--replace", "--dry-run", "--retire"];
        var (replace, dry, retire) = (args.Contains("--replace"), args.Contains("--dry-run"), args.Contains("--retire"));
        var plain = args.Where(a => !flags.Contains(a)).ToArray();
        var merging = plain is ["projects", "consolidate", _, _] or ["projects", "unmerge", _];
        if (!merging && plain is not (["workspace"] or ["groceries"] or ["project", _] or ["agents", _] or ["tower"] or ["planets"] or ["projects"] or ["projects", _])
            || replace && plain[0] is not ("agents" or "tower" or "planets" or "projects")
            || (dry || retire) && !merging || retire && plain[1] != "consolidate" || replace && merging && plain[1] == "unmerge")
            throw new ArgumentException(Usage);
        var config = RhythmConfig.Load(deploy.Settings);
        if (!RhythmConfig.Loaded) RhythmConfig.Current = config;
        var project = plain.Length == 2 ? plain[1] : null;
        if (plain[0] == "project" && !Regex.IsMatch(project!, @"\A[a-z0-9][a-z0-9-]{0,63}\z"))
            throw new ArgumentException("Use a project slug of up to 64 lowercase letters, digits and hyphens.");
        string[] ids = merging ? plain[2..] : plain[0] == "agents" || plain[0] == "projects" && project is not null ? [project!] : [];
        if (ids.Any(id => !Guid.TryParseExact(id, "D", out _)))
            throw new ArgumentException($"Name the {(plain[0] == "agents" ? "Agents" : "Projects")} dashboard by its id (the one in its address, such as 0f1e2d3c-...).");
        if (plain[0] == "groceries" ? !MemorySettings.ToolsOn(config) : !Available(config))
            throw new ArgumentException(plain[0] == "groceries"
                ? "Enable memory.tools in rhythm.yaml and run rhythm up before adding Groceries."
                : "Enable memory.tools, memory.work and memory.capsules in rhythm.yaml and run rhythm up before adding this template.");
        await using var db = NpgsqlDataSource.Create(Engine.EngineConnection());
        if (merging && plain[1] == "consolidate")
            await Consolidate(db, config, Guid.ParseExact(ids[0], "D"), Guid.ParseExact(ids[1], "D"), replace, retire, dry, output, ct);
        else if (merging)
            await Unmerge(db, config, Guid.ParseExact(ids[0], "D"), dry, output, ct);
        else
            await Install(db, config, plain[0], project, output, ct, replace);
        return 0;
    }

    // The version of a packaged page a starter command installs over an existing dashboard, and the note it saves. Agent
    // Team's views (agents, the Sky; tower, the Tower; planets, the Planets) share one core and one version.
    static int Version(string template) => TeamViews.Contains(template) ? AgentsVersion : ProjectsVersion;
    static string PageNote(string template) => template switch
    {
        "agents" => $"Agent Team: the Sky, one of its views built from one shared core, with a View row to the others (starter version {AgentsVersion}).",
        "tower" => $"Agent Team: the Tower, one of its views built from one shared core, with a View row to the others (starter version {AgentsVersion}).",
        "planets" => $"Agent Team: the Planets, one of its views built from one shared core, with a View row to the others (starter version {AgentsVersion}).",
        _ => $"Projects: Work shows what waits on you first, as one list on a phone and four columns on a wide page, with filters that combine and are remembered on the device; Grill it is back on the idea cards; a page the phone had to drop comes back at the same view and ticket (starter version {ProjectsVersion}).",
    };
    // The title the Sky takes over a dashboard the starter named Agents before Agent Team had views; any other title stays.
    const string FormerAgentsTitle = "Agents";

    internal static async Task Install(NpgsqlDataSource db, RhythmConfig config, string template, string? project, TextWriter output, CancellationToken ct,
        bool replace = false, RelationshipHost? map = null)
    {
        // The Tower's, the Planets' and Projects' receipts name the dashboard each made or installed over, which is found
        // under the lock below: `starter projects <id>` must name that one.
        var page = template == "agents" || template == "projects" && project is not null;
        var found = Made.Contains(template) || template == "projects";
        if (page) project = Guid.ParseExact(project!, "D").ToString("D");
        var key = "starter." + (project is null ? template : page ? $"{template}.{Version(template)}.{project}" : "project." +
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(project)))[..32]);
        if (!found && await new Principals(db).HasSetting(key, ct)) return;
        await using var s = await Locked.Open(db, config, map, ct);
        Task<object?> Query(string sql, params (string, object?)[] args) => s.Query(sql, args);
        // A page's receipt is written once its version is saved, with the SHA-256 of the page it saved.
        if (!found && (page ? await Query("SELECT 1 FROM install_settings WHERE key=@k", ("k", key)) is not null
            : await Query("INSERT INTO install_settings(key,value) VALUES(@k,'1') ON CONFLICT DO NOTHING RETURNING 1", ("k", key)) is null))
            return;
        var person = s.Person;

        async Task Note(string? slug, string tag, string content, string? slot = null)
        {
            var kind = slug is null ? "core" : "project";
            // Respect the operator's records, including capsule sources still awaiting confirmation.
            if (await Query("""
                SELECT 1 FROM memories m LEFT JOIN memory_projects p ON p.id=m.project_id
                WHERE m.subject_id='household' AND (coalesce(p.slug,'')=@slug OR EXISTS
                    (SELECT 1 FROM memory_project_aliases a WHERE a.project_id=p.id AND a.alias=@slug))
                  AND NOT EXISTS (SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id)
                  AND ((@slot<>'' AND m.capsule=@kind AND m.capsule_slot=@slot)
                    OR (@slot='' AND (@tag=ANY(m.tags) OR (@tag='agent-activity-log' AND m.content LIKE 'ACTIVITY log of coding agents%'))))
                LIMIT 1
                """, ("slug", slug ?? ""), ("tag", tag), ("slot", slot ?? ""), ("kind", kind)) is not null) return;
            var draft = JsonSerializer.Serialize(new { content, tags = new[] { tag }, scope = "shared", kind = "semantic", project = slug, source = "rhythm-starter" });
            var id = (Guid)(await Query("SELECT (create_memory(@p,@draft::jsonb,'cli','rhythm')->>'id')::uuid",
                ("p", person), ("draft", draft)))!;
            await Query("SELECT set_memory_status(@p,@id,'canonical',NULL,'cli','rhythm')", ("p", person), ("id", id));
            if (slot is not null)
                await Query("SELECT set_memory_capsule(@p,@id,@kind,@slot,NULL,'cli','rhythm')",
                    ("p", person), ("id", id), ("kind", kind), ("slot", slot));
        }

        async Task ProjectCapsule(string slug)
        {
            await Note(slug, "project-guide", "Project context: record the outcome, source of truth and how to verify the work here. The Projects dashboard shows this project's live work.", "current-state");
            await Note(slug, "project-guide", "Decisions: record agreed choices and why they were made here.", "decisions");
            await Note(slug, "project-guide", "Open questions: record choices that need an owner's answer here.", "open-questions");
            await Query("""
                SELECT update_memory_project(@p,p.id,'{"show_in_projects":true}'::jsonb,NULL,'cli','rhythm')
                FROM memory_projects p WHERE p.subject_id='household'
                  AND (p.slug=@slug OR EXISTS (SELECT 1 FROM memory_project_aliases a WHERE a.project_id=p.id AND a.alias=@slug))
                """, ("p", person), ("slug", slug));
        }

        async Task Board(string asset)
        {
            if (await Query("""
                SELECT 1 FROM dashboards d JOIN LATERAL
                  (SELECT title FROM dashboard_versions WHERE dashboard_id=d.id ORDER BY version DESC LIMIT 1) v ON true
                WHERE d.subject_id='household' AND lower(v.title)=lower(@title) LIMIT 1
                """, ("title", Draft(asset).Title)) is not null) return;
            var made = await New(s, asset);
            // Agent Team's views carry a receipt, so Agent Team's View row finds each view and a later starter version
            // installs over it.
            if (TeamViews.Contains(asset)) await Receipt(s, asset, made);
        }

        // What a page install names in its answer: the dashboard, its title, and whether the install made it.
        var (board, title, created) = (Guid.Empty, "", false);
        var kept = Array.Empty<string>();
        switch (template)
        {
            case "workspace":
                await Note(null, "workspace-guide", "Use Projects for work and ideas. Agents shows claims, reviews, activity and handoffs. Read the project's capsule before starting; keep the work item current and leave verification there.", "principles");
                await Note("agent-handoffs", "handoff-guide", "Read open handoffs tagged handoff in this project. For verified shared work, append a short session, agent and result to the ACTIVITY log of coding agents. Keep private work in its own scope. Put unfinished ticket work on its own item.", "current-state");
                await Note("agent-handoffs", "agent-activity-log", "ACTIVITY log of coding agents");
                await Note("project-ideas", "inbox-guide", "Save potential projects here. When an idea has an outcome and a way to verify it, create a work item for it.");
                await ProjectCapsule("first-project");
                // Projects is the install's one Projects dashboard (Canonical): made when there is none, installed over when
                // the starter put it there and nobody changed it since, and otherwise left as it is.
                if (await Canonical(s) is not { } projects)
                    await Receipt(s, "projects", await New(s, "projects"));
                else if (!await Received(s, projects))
                    try { (_, kept) = await Over(s, "projects", projects, false); await Receipt(s, "projects", projects); }
                    catch (ArgumentException e) { output.WriteLine($"Projects ({projects:D}) is left as it is: {e.Message}."); }
                await Board("agents");
                await Board("tower");
                await Board("planets");
                break;
            case "project":
                await ProjectCapsule(project!);
                break;
            case "agents":
            {
                // The packaged Agent Team view (the Sky) as a new version of an existing dashboard. Once per dashboard and
                // template version (the receipt).
                board = Guid.ParseExact(project!, "D");
                (title, _) = await Over(s, template, board, replace);
                if (!await Receipt(s, template, board)) return;
                break;
            }
            case "projects":
            {
                // Projects: the install's one Projects dashboard (Canonical), made by the first install when there is none
                // and installed over by every later one, once per starter version. Named by id, it must be that one.
                var canonical = await Canonical(s);
                if (project is null && canonical is null)
                {
                    board = await New(s, template);
                    (title, created) = (Draft(template).Title, true);
                    await Receipt(s, template, board);
                    break;
                }
                board = project is null ? canonical!.Value : Guid.ParseExact(project, "D");
                if (canonical is { } one && one != board)
                    throw new ArgumentException($"This install's Projects is {one:D} (the board dispatch names, else the newest one the starter installed): "
                        + $"install over it with starter projects {one:D}, or bring this one's references over to it and retire it with "
                        + $"starter projects consolidate {one:D} {board:D} --dry-run");
                if (await Received(s, board))
                {
                    output.WriteLine($"Projects ({board:D}) has starter version {ProjectsVersion} already.");
                    return;
                }
                (title, kept) = await Over(s, template, board, replace);
                if (!await Receipt(s, template, board)) return;
                break;
            }
            case "tower" or "planets":
            {
                // The Tower or the Planets: a dashboard of its own, made by the first install and installed over by every later
                // one (the newest of its receipts whose dashboard is still here), once per starter version.
                if (await Newest(s, template) is { } view)
                {
                    board = view;
                    if (await s.Query("SELECT 1 FROM install_settings WHERE key=@k", ("k", $"starter.{template}.{AgentsVersion}.{view:D}")) is not null)
                    {
                        output.WriteLine($"{Draft(template).Title} ({view:D}) has starter version {AgentsVersion} already.");
                        return;
                    }
                    (title, _) = await Over(s, template, view, replace);
                }
                else
                {
                    board = await New(s, template);
                    (title, created) = (Draft(template).Title, true);
                }
                if (!await Receipt(s, template, board)) return;
                break;
            }
            case "groceries":
                await Note("groceries", "grocery-list-guide", "Add what you need and mark items purchased as you shop. This shared list is stored in Rhythm.");
                await Board("groceries");
                break;
            default: throw new ArgumentException("Unknown starter template.");
        }
        await s.Commit();
        var sources = kept.Length == 0 ? "" : $" It keeps the dashboard's own source feed{(kept.Length == 1 ? "" : "s")} {string.Join(", ", kept)}, shown under Ideas as sources.";
        output.WriteLine(template == "workspace" ? "Projects (including Ideas), Agents · Sky, Agents · Tower and Agents · Planets are available in Dashboards."
            : template == "groceries" ? "Groceries is available in Dashboards. Open Dashboard settings and turn on Allow edits to use the shared list."
            : template == "agents" ? $"Agent Team's Sky (starter version {AgentsVersion}) is the newest version of that dashboard, titled \"{title}\". It declares the "
                + "writes version 16 did, so Allow edits stays as it was; where it is off, select Allow edits on it to use its controls."
            : Made.Contains(template) ? created
                ? $"Agent Team's {Named(template)} (starter version {AgentsVersion}) is a new dashboard, \"{title}\" ({board:D}). Select Allow edits on it to use its controls."
                : $"Agent Team's {Named(template)} (starter version {AgentsVersion}) is the newest version of its dashboard, \"{title}\" ({board:D}). Allow edits stays as it was."
            : template == "projects" ? (created ? $"Projects (starter version {ProjectsVersion}) is a new dashboard, \"{title}\" ({board:D})."
                    : $"Projects (starter version {ProjectsVersion}) is the newest version of \"{title}\" ({board:D}).{sources}")
                + " Select Allow edits on it to use Good to go, Close, the status menu, notes, Grill it, the charter's taps and Package these; "
                + $"dispatch takes it from the board it names (rhythm dispatch configure --board {board:D})."
            : $"The project capsule for {project} is ready.");
    }

    // The install's one Projects dashboard (docs/dev/agent-team.md, One Projects dashboard): the board dispatch names, else
    // the dashboard of the newest Projects receipt still here, else the oldest Household dashboard titled Projects; null
    // when there is none. Test dashboards are never it. Dispatch naming more than one board is refused: which is Projects
    // is then the owner's to say (rhythm dispatch configure --board).
    internal static async Task<Guid?> Canonical(Locked s)
    {
        var boards = (await s.Rows("""
            SELECT DISTINCT k.board FROM dispatch_settings k JOIN dashboards d ON d.id=k.board
            WHERE d.subject_id='household' AND NOT d.test ORDER BY k.board
            """)).Select(r => (Guid)r[0]!).ToArray();
        if (boards.Length > 1)
            throw new ArgumentException($"Dispatch names {boards.Length} Projects boards ({string.Join(", ", boards.Select(b => b.ToString("D")))}): "
                + "point every connection at the one to keep (rhythm dispatch configure --connection <id> --board <id>), then run this again");
        if (boards.Length == 1) return boards[0];
        return await Newest(s, "projects") ?? await s.Query("""
            SELECT d.id FROM dashboards d JOIN LATERAL
              (SELECT title FROM dashboard_versions WHERE dashboard_id=d.id ORDER BY version DESC LIMIT 1) v ON true
            WHERE d.subject_id='household' AND NOT d.test AND lower(v.title)='projects' ORDER BY d.created_at,d.id LIMIT 1
            """) as Guid?;
    }

    // The dashboard of a template's newest receipt that is still here, in the Household: the one a later install goes over.
    static async Task<Guid?> Newest(Locked s, string template) => await s.Query("""
        SELECT d.id FROM install_settings s JOIN dashboards d ON d.id::text=split_part(s.key,'.',4)
        WHERE split_part(s.key,'.',1)='starter' AND split_part(s.key,'.',2)=@t AND split_part(s.key,'.',3) ~ '^[0-9]+$'
          AND d.subject_id='household' AND NOT d.test
        ORDER BY split_part(s.key,'.',3)::int DESC,d.updated_at DESC LIMIT 1
        """, ("t", template)) as Guid?;

    // Whether Projects has this release's starter version already (its receipt).
    static async Task<bool> Received(Locked s, Guid board) =>
        await s.Query("SELECT 1 FROM install_settings WHERE key=@k", ("k", $"starter.projects.{ProjectsVersion}.{board:D}")) is not null;

    // A receipt of a page the starter saved: its template, version and dashboard, with the SHA-256 of the page as saved.
    static async Task<bool> Receipt(Locked s, string template, Guid board)
    {
        var saved = (string)(await s.Query("SELECT html FROM dashboard_versions WHERE dashboard_id=@d ORDER BY version DESC LIMIT 1", ("d", board)))!;
        return await s.Query("INSERT INTO install_settings(key,value) VALUES(@k,@v) ON CONFLICT DO NOTHING RETURNING 1",
            ("k", $"starter.{template}.{Version(template)}.{board:D}"), ("v", Hash(saved))) is not null;
    }

    // A packaged page as a new dashboard of the Household (household: true, migration 127): with memory scopes on a person's
    // new dashboard lands Private, which a starter page is not.
    static async Task<Guid> New(Locked s, string asset)
    {
        var draft = Draft(asset);
        var version = JsonSerializer.Serialize(new { draft.Title, draft.Description, draft.Html, draft.Note,
            feeds = draft.Feeds.Select(f => f.Normalized()), writes = (draft.Writes ?? []).Select(w => w.Normalized()),
            stars = Array.Empty<DashboardStar>(), household = true }, DashboardDraft.Json);
        var saved = (string)(await s.Query("SELECT save_dashboard(@p,NULL,NULL,@version::jsonb,ARRAY[]::text[])::text", ("p", s.Person), ("version", version)))!;
        return Guid.Parse((string)JsonNode.Parse(saved)!["id"]!);
    }

    // A packaged page as the next version of an existing dashboard: the same id, its earlier versions kept; only over a page
    // the starter put there and nobody changed since, unless `replace`. The Sky renames a dashboard the starter named Agents;
    // every other title stays. Projects keeps the dashboard's own contents feeds that its template does not declare, and the
    // stars they read: the sources an install's Projects shows under Ideas (a document the household keeps about its
    // projects, say), read from its own records, never written into the template. Answers the title and the feeds kept.
    static async Task<(string Title, string[] Kept)> Over(Locked s, string template, Guid board, bool replace)
    {
        var row = (await s.Rows("""
            SELECT v.title,v.html,v.note,v.version,v.saved_by,v.feeds::text,v.stars::text FROM dashboards d
            JOIN LATERAL (SELECT * FROM dashboard_versions WHERE dashboard_id=d.id ORDER BY version DESC LIMIT 1) v ON true
            WHERE d.id=@d AND d.subject_id='household'
            """, ("d", board))).FirstOrDefault() ?? throw new ArgumentException("No shared dashboard has that id.");
        var (title, html, note, number, savedBy) = ((string)row[0]!, (string)row[1]!, (string?)row[2] ?? "", (int)row[3]!, (Guid)row[4]!);
        if (!replace)
        {
            // The newest receipt of an earlier version for this dashboard: the page's hash from this release on, '1' before it.
            var receipt = await s.Query("""
                SELECT value FROM install_settings WHERE key LIKE @prefix||'%' AND key LIKE '%.'||@id AND split_part(key,'.',3) ~ '^[0-9]+$'
                ORDER BY split_part(key,'.',3)::int DESC LIMIT 1
                """, ("prefix", $"starter.{template}."), ("id", board.ToString("D"))) as string;
            var unchanged = receipt is { Length: 64 } ? Hash(html) == receipt : StarterNote().IsMatch(note) && savedBy == s.Person;
            if (!unchanged)
                throw new ArgumentException($"This dashboard was changed after the starter installed it (its newest version is {number}, \"{note}\"): "
                    + $"add --replace to install starter version {Version(template)} over it (its versions are kept), or port the change by hand");
        }
        var draft = Draft(template);
        var feeds = draft.Feeds.Select(f => f.Normalized()).ToList();
        var own = JsonSerializer.Deserialize<DashboardFeed[]>((string)row[5]!, DashboardDraft.Json)!;
        var cited = JsonSerializer.Deserialize<DashboardStar[]>((string)row[6]!, DashboardDraft.Json)!;
        var stars = new List<DashboardStar>();
        var kept = new List<string>();
        if (template == "projects")
            foreach (var feed in own.Where(f => f.Kind == "contents" && feeds.All(t => t.Name != f.Name)).Take(DashboardDraft.MaxFeeds - feeds.Count))
            {
                feeds.Add(feed);
                kept.Add(feed.Name);
                if (stars.All(x => x.GraphId != feed.Star)) stars.Add(cited.FirstOrDefault(x => x.GraphId == feed.Star) ?? new(feed.Star, feed.Name));
            }
        // With memory scopes on, the terminal names the stars it reads now: the ones this dashboard cites, to find it, and
        // the ones it keeps, to cite them.
        var (readable, scopes) = await s.Citing([.. cited.Select(x => x.GraphId), .. stars.Select(x => x.GraphId)], stars.Select(x => x.GraphId));
        if (readable is not null && feeds.FirstOrDefault(f => kept.Contains(f.Name) && !readable.Contains(f.Star)) is { } unread)
            throw new ArgumentException($"The dashboard's own feed \"{unread.Name}\" reads a star the first person's terminal login can't read now, so the "
                + "install would drop it: run it again once the engine has built the map and that star is readable, or remove the feed from the dashboard first");
        var named = template == "agents" && string.Equals(title, FormerAgentsTitle, StringComparison.OrdinalIgnoreCase) ? draft.Title : title;
        var version = JsonSerializer.SerializeToNode(new { Title = named, draft.Description, draft.Html, Note = PageNote(template),
            feeds, writes = (draft.Writes ?? []).Select(w => w.Normalized()), stars }, DashboardDraft.Json)!.AsObject();
        if (scopes is not null) version["cited"] = scopes;
        await s.Query("SELECT save_dashboard(@p,@d,NULL,@version::jsonb,@s::text[])", ("p", s.Person), ("d", board), ("version", version.ToJsonString()),
            ("s", readable ?? Array.Empty<string>()));
        return (named, [.. kept]);
    }

    // One starter run: its transaction under the starter's lock, as the terminal login of the install's first person, with
    // the map read only when a dashboard it saves cites a star (MemoryCommands.TerminalMap).
    internal sealed class Locked : IAsyncDisposable
    {
        readonly NpgsqlDataSource db;
        readonly RhythmConfig config;
        readonly NpgsqlConnection conn;
        readonly NpgsqlTransaction tx;
        readonly CancellationToken ct;
        RelationshipHost? map;
        public Guid Person { get; }

        Locked(NpgsqlDataSource db, RhythmConfig config, NpgsqlConnection conn, NpgsqlTransaction tx, Guid person, RelationshipHost? map, CancellationToken ct) =>
            (this.db, this.config, this.conn, this.tx, Person, this.map, this.ct) = (db, config, conn, tx, person, map, ct);

        public static async Task<Locked> Open(NpgsqlDataSource db, RhythmConfig config, RelationshipHost? map, CancellationToken ct)
        {
            var person = await TerminalLogin.For(db, config.FirstPerson, ct);
            var conn = await db.OpenConnectionAsync(ct);
            var tx = await conn.BeginTransactionAsync(ct);
            var locked = new Locked(db, config, conn, tx, person, map, ct);
            await locked.Query("SELECT pg_advisory_xact_lock(hashtextextended('rhythm.starter',0))");
            return locked;
        }

        public async Task<object?> Query(string sql, params (string, object?)[] args)
        {
            await using var cmd = Database.Command(conn, tx, sql, args);
            return await cmd.ExecuteScalarAsync(ct);
        }

        public async Task<List<object?[]>> Rows(string sql, params (string, object?)[] args)
        {
            await using var cmd = Database.Command(conn, tx, sql, args);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            var rows = new List<object?[]>();
            while (await r.ReadAsync(ct))
            {
                var values = new object?[r.FieldCount];
                for (var i = 0; i < values.Length; i++) values[i] = r.IsDBNull(i) ? null : r.GetValue(i);
                rows.Add(values);
            }
            return rows;
        }

        // The stars the terminal reads now and, with scopes on, what citing `cite` lands in (DerivedScopes.Citing); null
        // with scopes off. The map is read only when `named` holds a star.
        public async Task<(string[]? Stars, JsonArray? Cited)> Citing(IReadOnlyCollection<string> named, IEnumerable<string> cite)
        {
            var host = named.Count == 0 ? null : map ??= await MemoryCommands.TerminalMap(db, config, ct);
            return await new DerivedScopes(db, host).Citing(Person, cite, ct);
        }

        public Task Commit() => tx.CommitAsync(ct);
        public Task Rollback() => tx.RollbackAsync(ct);

        public async ValueTask DisposeAsync()
        {
            await tx.DisposeAsync();
            await conn.DisposeAsync();
        }
    }

    // The versions of the packaged Agents and Projects pages; each is installed over an existing dashboard once.
    public const int AgentsVersion = 31;
    public const int ProjectsVersion = 22;

    static string Hash(string html) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(html)));

    // The notes the starter itself has saved on a page, in every release before page hashes were kept.
    [GeneratedRegex(@"\A(Installed from (Rhythm starter version \d+|the Rhythm starter templates, version \d+)\b.*|(Agent Team|Projects): .+ \(starter version \d+\)\.)\z")]
    private static partial Regex StarterNote();

    // Agent Team's views: each is a page of its own, its view put into the one shared core (Compose). The Sky is installed over
    // the Agents dashboard; each of the others (Made) is a dashboard of its own, which its first install makes.
    public static readonly string[] TeamViews = ["agents", "tower", "planets"];
    static readonly string[] Made = ["tower", "planets"];
    static string Named(string template) => template == "planets" ? "Planets" : "Tower";

    // A packaged starter dashboard: its manifest, and its page after the shared style.
    internal static DashboardDraft Draft(string asset)
    {
        // A page that opts into its own launcher preview starts with the app's marker (launcherPreviewModel.ts), which the
        // launcher reads only at the very start of the saved page: it leads, before the shared style.
        var page = TeamViews.Contains(asset) ? Compose(PackCore(Asset("team-core.html")), Asset(asset + ".html")) : Asset(asset + ".html");
        page = page.Replace("/* account role controls */", Asset("account-roles.js"), StringComparison.Ordinal);
        var marker = LauncherMarker().Match(page);
        var draft = JsonSerializer.Deserialize<DashboardDraft>(Asset(asset + ".json"), DashboardDraft.Json)! with
            { Html = marker.Success ? marker.Value.TrimStart() + Asset("style.html") + page[marker.Length..] : Asset("style.html") + page };
        return draft.Problem() is { } problem ? throw new ConfigException("Invalid starter dashboard: " + problem) : draft;
    }

    // A source note starts with "// @source " and continues through consecutive comment lines.
    // Keep the documentation beside the shared code without shipping it to every phone.
    [GeneratedRegex(@"^[ \t]*// @source [^\r\n]*(?:\r?\n[ \t]*// [^\r\n]*)*", RegexOptions.Multiline)]
    private static partial Regex SourceNotes();
    internal static string PackCore(string core) => SourceNotes().Replace(core, "");

    [GeneratedRegex(@"\A\s*<meta\s+name=""rhythm-launcher-preview""\s+content=""1""\s*/?>\s*", RegexOptions.IgnoreCase)]
    private static partial Regex LauncherMarker();

    // The core's three slots, each a line of its own: the view's style, its picture's markup and its script go there.
    public static readonly (string Part, string Slot)[] Slots = [("style", "/* view style */"), ("picture", "<!-- view picture -->"), ("script", "/* view script */")];

    // A view of Agent Team put into the shared core (docs/dev/agent-team.md, Its views, from one core): each slot line of
    // the core becomes the view's part, so the core is in every view's page once, the same. A view is one <style>, its
    // picture's markup, then one <script>, and nothing else (scripts/starter-page.mjs does the same for the page tests).
    internal static string Compose(string core, string view)
    {
        var m = ViewParts().Match(view);
        if (!m.Success || Regex.IsMatch(m.Groups[2].Value, "</?(style|script)>") || m.Groups[1].Value.Contains("<style>") || m.Groups[1].Value.Contains("</style>")
            || m.Groups[3].Value.Contains("<script>") || m.Groups[3].Value.Contains("</script>"))
            throw new ConfigException("A view is one <style>, its picture's markup, then one <script>, and nothing else.");
        var lines = core.Split('\n');
        foreach (var (part, slot) in Slots)
        {
            var at = Enumerable.Range(0, lines.Length).Where(i => lines[i].Trim() == slot).ToArray();
            if (at.Length != 1) throw new ConfigException($"The core holds the slot {slot} once, not {at.Length} times.");
            lines[at[0]] = m.Groups[part switch { "style" => 1, "picture" => 2, _ => 3 }].Value;
        }
        return string.Join('\n', lines);
    }

    [GeneratedRegex(@"\A\s*<style>\n?([\s\S]*?)\n?</style>\n?([\s\S]*?)\n?<script>\n?([\s\S]*?)\n?</script>\s*\z")]
    private static partial Regex ViewParts();

    static string Asset(string filename)
    {
        using var stream = typeof(StarterWorkspace).Assembly.GetManifestResourceStream("Knowledge.Starter." + filename)
            ?? throw new ConfigException($"Missing packaged starter template {filename}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
