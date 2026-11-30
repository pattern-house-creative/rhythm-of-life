using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

namespace Knowledge.Cli;

// Each template and its installation receipt commit together. The receipt lives in the backed-up
// database, so restarts and restores also preserve renamed, edited or deliberately removed content.
public static partial class StarterWorkspace
{
    public static bool Available(RhythmConfig config) => MemorySettings.WorkOn(config) && MemorySettings.CapsulesOn(config);

    public const string Usage = "Use starter workspace, starter groceries, starter project <slug>, starter agents <dashboard id> or starter projects <dashboard id> "
        + "(add --replace to install over a page changed since the starter installed it).";

    public static async Task<int> Run(DeployFolder deploy, string[] args, TextWriter output, CancellationToken ct)
    {
        var replace = args.Contains("--replace");
        var plain = args.Where(a => a != "--replace").ToArray();
        if (plain is not (["workspace"] or ["groceries"] or ["project", _] or ["agents", _] or ["projects", _]) || replace && plain[0] is not ("agents" or "projects"))
            throw new ArgumentException(Usage);
        var config = RhythmConfig.Load(deploy.Settings);
        if (!RhythmConfig.Loaded) RhythmConfig.Current = config;
        var project = plain.Length == 2 ? plain[1] : null;
        if (plain[0] == "project" && !Regex.IsMatch(project!, @"\A[a-z0-9][a-z0-9-]{0,63}\z"))
            throw new ArgumentException("Use a project slug of up to 64 lowercase letters, digits and hyphens.");
        if (plain[0] is "agents" or "projects" && !Guid.TryParseExact(project, "D", out _))
            throw new ArgumentException($"Name the {(plain[0] == "agents" ? "Agents" : "Projects")} dashboard by its id (the one in its address, such as 0f1e2d3c-...).");
        if (plain[0] == "groceries" ? !MemorySettings.ToolsOn(config) : !Available(config))
            throw new ArgumentException(plain[0] == "groceries"
                ? "Enable memory.tools in rhythm.yaml and run rhythm up before adding Groceries."
                : "Enable memory.tools, memory.work and memory.capsules in rhythm.yaml and run rhythm up before adding this template.");
        await using var db = NpgsqlDataSource.Create(Engine.EngineConnection());
        await Install(db, config, plain[0], project, output, ct, replace);
        return 0;
    }

    // The version of a packaged page a starter command installs over an existing dashboard, and the note it saves.
    static int Version(string template) => template == "agents" ? AgentsVersion : ProjectsVersion;
    static string PageNote(string template) => template == "agents"
        ? $"Agent Team: Needs you lists each ticket in Review that is yours to close, milestones included, with Close and its one line (starter version {AgentsVersion})."
        : $"Projects: the tickets agents filed, listed on their own with Good to go and Drop (starter version {ProjectsVersion}).";

    internal static async Task Install(NpgsqlDataSource db, RhythmConfig config, string template, string? project, TextWriter output, CancellationToken ct,
        bool replace = false)
    {
        var page = template is "agents" or "projects";
        var key = "starter." + (project is null ? template : page ? $"{template}.{Version(template)}.{project}" : "project." +
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(project)))[..32]);
        if (await new Principals(db).HasSetting(key, ct)) return;
        var person = await TerminalLogin.For(db, config.FirstPerson, ct);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        async Task<object?> Query(string sql, params (string, object?)[] args)
        {
            await using var cmd = Database.Command(conn, tx, sql, args);
            return await cmd.ExecuteScalarAsync(ct);
        }
        await Query("SELECT pg_advisory_xact_lock(hashtextextended('rhythm.starter',0))");
        // A page's receipt is written once its version is saved, with the SHA-256 of the page it saved.
        if (page ? await Query("SELECT 1 FROM install_settings WHERE key=@k", ("k", key)) is not null
            : await Query("INSERT INTO install_settings(key,value) VALUES(@k,'1') ON CONFLICT DO NOTHING RETURNING 1", ("k", key)) is null)
            return;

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
            var draft = Draft(asset);
            if (await Query("""
                SELECT 1 FROM dashboards d JOIN LATERAL
                  (SELECT title FROM dashboard_versions WHERE dashboard_id=d.id ORDER BY version DESC LIMIT 1) v ON true
                WHERE d.subject_id='household' AND lower(v.title)=lower(@title) LIMIT 1
                """, ("title", draft.Title)) is not null) return;
            var version = JsonSerializer.Serialize(new { draft.Title, draft.Description, draft.Html, draft.Note,
                feeds = draft.Feeds.Select(f => f.Normalized()), writes = (draft.Writes ?? []).Select(w => w.Normalized()),
                stars = Array.Empty<DashboardStar>() }, DashboardDraft.Json);
            await Query("SELECT save_dashboard(@p,NULL,NULL,@version::jsonb,ARRAY[]::text[])", ("p", person), ("version", version));
        }

        switch (template)
        {
            case "workspace":
                await Note(null, "workspace-guide", "Use Projects for work and ideas. Agents shows claims, reviews, activity and handoffs. Read the project's capsule before starting; keep the work item current and leave verification there.", "principles");
                await Note("agent-handoffs", "handoff-guide", "Read open handoffs tagged handoff in this project. For verified shared work, append a short session, agent and result to the ACTIVITY log of coding agents. Keep private work in its own scope. Put unfinished ticket work on its own item.", "current-state");
                await Note("agent-handoffs", "agent-activity-log", "ACTIVITY log of coding agents");
                await Note("project-ideas", "inbox-guide", "Save potential projects here. When an idea has an outcome and a way to verify it, create a work item for it.");
                await ProjectCapsule("first-project");
                await Board("projects");
                await Board("agents");
                break;
            case "project":
                await ProjectCapsule(project!);
                break;
            case "agents" or "projects":
            {
                // The packaged Agent Team or Projects page as a new version of an existing dashboard: the same id and title,
                // its earlier versions kept. Once per dashboard and template version (the receipt), and only over a page
                // the starter put there and nobody changed since, unless --replace.
                var board = Guid.ParseExact(project!, "D");
                string title, html, note; int number; Guid savedBy;
                await using (var cmd = Database.Command(conn, tx, """
                    SELECT v.title,v.html,v.note,v.version,v.saved_by FROM dashboards d
                    JOIN LATERAL (SELECT * FROM dashboard_versions WHERE dashboard_id=d.id ORDER BY version DESC LIMIT 1) v ON true
                    WHERE d.id=@d AND d.subject_id='household'
                    """, ("d", board)))
                await using (var r = await cmd.ExecuteReaderAsync(ct))
                {
                    if (!await r.ReadAsync(ct)) throw new ArgumentException("No shared dashboard has that id.");
                    (title, html, note, number, savedBy) = (r.GetString(0), r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2), r.GetInt32(3), r.GetGuid(4));
                }
                if (!replace)
                {
                    // The newest receipt of an earlier version for this dashboard: the page's hash from this release on,
                    // '1' before it.
                    var receipt = await Query("""
                        SELECT value FROM install_settings WHERE key LIKE @prefix||'%' AND key LIKE '%.'||@id AND split_part(key,'.',3) ~ '^[0-9]+$'
                        ORDER BY split_part(key,'.',3)::int DESC LIMIT 1
                        """, ("prefix", $"starter.{template}."), ("id", board.ToString("D"))) as string;
                    var unchanged = receipt is { Length: 64 } ? Hash(html) == receipt : StarterNote().IsMatch(note) && savedBy == person;
                    if (!unchanged)
                        throw new ArgumentException($"This dashboard was changed after the starter installed it (its newest version is {number}, \"{note}\"): "
                            + $"add --replace to install starter version {Version(template)} over it (its versions are kept), or port the change by hand");
                }
                var draft = Draft(template);
                var version = JsonSerializer.Serialize(new { Title = title, draft.Description, draft.Html, Note = PageNote(template),
                    feeds = draft.Feeds.Select(f => f.Normalized()), writes = (draft.Writes ?? []).Select(w => w.Normalized()),
                    stars = Array.Empty<DashboardStar>() }, DashboardDraft.Json);
                await Query("SELECT save_dashboard(@p,@d,NULL,@version::jsonb,ARRAY[]::text[])", ("p", person), ("d", board), ("version", version));
                var saved = (string)(await Query("SELECT html FROM dashboard_versions WHERE dashboard_id=@d ORDER BY version DESC LIMIT 1", ("d", board)))!;
                if (await Query("INSERT INTO install_settings(key,value) VALUES(@k,@v) ON CONFLICT DO NOTHING RETURNING 1", ("k", key), ("v", Hash(saved))) is null)
                    return;
                break;
            }
            case "groceries":
                await Note("groceries", "grocery-list-guide", "Add what you need and mark items purchased as you shop. This shared list is stored in Rhythm.");
                await Board("groceries");
                break;
            default: throw new ArgumentException("Unknown starter template.");
        }
        await tx.CommitAsync(ct);
        output.WriteLine(template == "workspace" ? "Projects (including Ideas) and Agents are available in Dashboards."
            : template == "groceries" ? "Groceries is available in Dashboards. Open Dashboard settings and turn on Allow edits to use the shared list."
            : template == "agents" ? $"Agent Team (starter version {AgentsVersion}) is the newest version of that dashboard. Select Allow edits on it to use its controls."
            : template == "projects" ? $"Projects (starter version {ProjectsVersion}) is the newest version of that dashboard. Select Allow edits on it to use Good to go, Close, the status menu, notes and Grill it; "
                + "dispatch takes it from the board it names (rhythm dispatch configure --board <this dashboard's id>)."
            : $"The project capsule for {project} is ready.");
    }

    // The versions of the packaged Agents and Projects pages; each is installed over an existing dashboard once.
    public const int AgentsVersion = 16;
    public const int ProjectsVersion = 5;

    static string Hash(string html) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(html)));

    // The notes the starter itself has saved on a page, in every release before page hashes were kept.
    [GeneratedRegex(@"\A(Installed from (Rhythm starter version \d+|the Rhythm starter templates, version \d+)\b.*|(Agent Team|Projects): .+ \(starter version \d+\)\.)\z")]
    private static partial Regex StarterNote();

    // A packaged starter dashboard: its manifest, and its page after the shared style.
    internal static DashboardDraft Draft(string asset)
    {
        // A page that opts into its own launcher preview starts with the app's marker (launcherPreviewModel.ts), which the
        // launcher reads only at the very start of the saved page: it leads, before the shared style.
        var page = Asset(asset + ".html");
        var marker = LauncherMarker().Match(page);
        var draft = JsonSerializer.Deserialize<DashboardDraft>(Asset(asset + ".json"), DashboardDraft.Json)! with
            { Html = marker.Success ? marker.Value.TrimStart() + Asset("style.html") + page[marker.Length..] : Asset("style.html") + page };
        return draft.Problem() is { } problem ? throw new ConfigException("Invalid starter dashboard: " + problem) : draft;
    }

    [GeneratedRegex(@"\A\s*<meta\s+name=""rhythm-launcher-preview""\s+content=""1""\s*/?>\s*", RegexOptions.IgnoreCase)]
    private static partial Regex LauncherMarker();

    static string Asset(string filename)
    {
        using var stream = typeof(StarterWorkspace).Assembly.GetManifestResourceStream("Knowledge.Starter." + filename)
            ?? throw new ConfigException($"Missing packaged starter template {filename}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
