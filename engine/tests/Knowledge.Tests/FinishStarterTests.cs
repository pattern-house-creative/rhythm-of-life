using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Knowledge.Cli;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// The starter commands of version 24 and 9 (harness/starter-workspace.md): `starter agents <id>` installs Agent Team's
// Sky, version 24, over a page the starter put there and nobody changed since (its receipt's page hash, or, for a receipt
// from before hashes, the starter's own note saved by the terminal login), naming it Agents · Sky where the starter had
// named it Agents; `starter tower` and `starter planets` each make an Agent Team view a dashboard of its own, then install
// over the one they made; and `starter projects <id>` Projects version 9; each once per dashboard and version, its earlier
// versions kept. Over a
// changed page they refuse in their own words, changing nothing, unless --replace. And each starter manifest declares only
// writes the engine takes. Every dashboard and person is made up.
[Collection(SharedStateCollection.Name)]
public class StarterCommandTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    static RhythmConfig Config => MemoryToolSettings.With("tools: on, work: on, capsules: on");

    // A version saved as a starter of an earlier release saved its page: the packaged feeds and writes, the given page and note.
    async Task<(Guid Id, int Version)> Save(Guid principal, Guid? board, string title, string html, string note, string page = "agents")
    {
        var draft = StarterWorkspace.Draft(page);
        var version = JsonSerializer.Serialize(new { Title = title, draft.Description, Html = html, Note = note,
            feeds = draft.Feeds.Select(f => f.Normalized()), writes = (draft.Writes ?? []).Select(w => w.Normalized()),
            stars = Array.Empty<DashboardStar>() }, DashboardDraft.Json);
        var saved = JsonDocument.Parse((string)(await MemoryRows.Scalar(fixture.Source, "SELECT save_dashboard(@p,@d,NULL,@v::jsonb,ARRAY[]::text[])::text",
            ("p", principal), ("d", board), ("v", version)))!).RootElement;
        return (saved.GetProperty("id").GetGuid(), saved.GetProperty("version").GetInt32());
    }

    async Task<(int Version, string Note, string Html)> Newest(Guid board)
    {
        var row = (string)(await MemoryRows.Scalar(fixture.Source,
            "SELECT version||'|'||note FROM dashboard_versions WHERE dashboard_id=@d ORDER BY version DESC LIMIT 1", ("d", board)))!;
        var html = (string)(await MemoryRows.Scalar(fixture.Source, "SELECT html FROM dashboard_versions WHERE dashboard_id=@d ORDER BY version DESC LIMIT 1", ("d", board)))!;
        return (int.Parse(row[..row.IndexOf('|')]), row[(row.IndexOf('|') + 1)..], html);
    }

    Task Install(string template, Guid board, bool replace = false) =>
        StarterWorkspace.Install(fixture.Source, Config, template, board.ToString("D"), TextWriter.Null, default, replace);

    static string Hash(string html) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(html)));

    [PostgresFact] public async Task StarterAgents_InstallsTheNewestVersion_OverUnchangedVersion11()
    {
        var terminal = await TerminalLogin.For(fixture.Source, Config.FirstPerson, default);
        // Version 11 as the starter installed it, with a receipt for that page.
        var (board, _) = await Save(terminal, null, "DEMO Agents", "<p>DEMO version 11</p>", "Agent Team: a Tower tab beside the Sky, and milestones as constellations (starter version 11).");
        await MemoryRows.Run(fixture.Source, "INSERT INTO install_settings(key,value) VALUES(@k,@v)", ("k", $"starter.agents.11.{board:D}"), ("v", Hash("<p>DEMO version 11</p>")));
        await Install("agents", board);
        var (version, note, html) = await Newest(board);
        Assert.Equal((2, "Agent Team: the Sky, one of its views built from one shared core, with a View row to the others (starter version 31)."), (version, note));
        Assert.Equal(StarterWorkspace.Draft("agents").Html, html);
        // Its receipt keeps the hash of the page it saved; a second run installs nothing.
        Assert.Equal(Hash(html), await MemoryRows.Scalar(fixture.Source, "SELECT value FROM install_settings WHERE key=@k", ("k", $"starter.agents.{StarterWorkspace.AgentsVersion}.{board:D}")));
        await Install("agents", board);
        Assert.Equal(2, (await Newest(board)).Version);
        // The title stays the dashboard's own.
        Assert.Equal("DEMO Agents", await MemoryRows.Scalar(fixture.Source, "SELECT title FROM dashboard_versions WHERE dashboard_id=@d AND version=2", ("d", board)));
        // One the starter named Agents is the Sky now, its id kept; its writes are version 16's, so Allow edits holds.
        var (named, _) = await Save(terminal, null, "Agents", "<p>DEMO version 16</p>", "Agent Team: Needs you lists each ticket in Review that is yours to close, milestones included, with Close and its one line (starter version 16).");
        await MemoryRows.Run(fixture.Source, "INSERT INTO install_settings(key,value) VALUES(@k,@v)", ("k", $"starter.agents.16.{named:D}"), ("v", Hash("<p>DEMO version 16</p>")));
        var before = (string)(await MemoryRows.Scalar(fixture.Source, "SELECT writes::text FROM dashboard_versions WHERE dashboard_id=@d AND version=1", ("d", named)))!;
        await Install("agents", named);
        Assert.Equal(("Agents · Sky", before), ((string)(await MemoryRows.Scalar(fixture.Source, "SELECT title FROM dashboard_versions WHERE dashboard_id=@d AND version=2", ("d", named)))!,
            (string)(await MemoryRows.Scalar(fixture.Source, "SELECT writes::text FROM dashboard_versions WHERE dashboard_id=@d AND version=2", ("d", named)))!));
    }

    // `starter tower` and `starter planets`: the first run makes Agents · Tower (Agents · Planets), a dashboard of its own with
    // its receipt; a run of the same version again installs nothing; a later version goes over the one it made, its id,
    // title and versions kept, and only over a page nobody changed since, unless --replace; with its dashboard deleted, the
    // next run makes a new one. Each finds only its own: the Planets' runs never touch the Tower.
    [PostgresFact] public async Task StarterTower_MakesItsDashboard_ThenInstallsOverTheOneItMade() => await MadeView("tower", "Tower");

    [PostgresFact] public async Task StarterPlanets_MakesItsDashboard_ThenInstallsOverTheOneItMade() => await MadeView("planets", "Planets");

    async Task MadeView(string template, string name)
    {
        var v = StarterWorkspace.AgentsVersion;
        async Task<string> Run(bool replace = false)
        {
            var said = new StringWriter();
            await StarterWorkspace.Install(fixture.Source, Config, template, null, said, default, replace);
            return said.ToString().Trim();
        }
        Guid? Made(string said) => System.Text.RegularExpressions.Regex.Match(said, "\\(([0-9a-f-]{36})\\)") is { Success: true } m ? Guid.Parse(m.Groups[1].Value) : null;
        var others = await MemoryRows.Scalar(fixture.Source, "SELECT count(*) FROM install_settings WHERE key LIKE 'starter.%' AND split_part(key,'.',2)<>@t", ("t", template));
        var first = await Run();
        var made = Made(first) ?? throw new Xunit.Sdk.XunitException(first);
        Assert.Equal($"Agent Team's {name} (starter version {v}) is a new dashboard, \"Agents · {name}\" ({made:D}). Select Allow edits on it to use its controls.", first);
        var (version, note, html) = await Newest(made);
        Assert.Equal((1, StarterWorkspace.Draft(template).Note, StarterWorkspace.Draft(template).Html), (version, note, html));
        Assert.Equal(Hash(html), await MemoryRows.Scalar(fixture.Source, "SELECT value FROM install_settings WHERE key=@k", ("k", $"starter.{template}.{v}.{made:D}")));
        Assert.Equal($"Agents · {name} ({made:D}) has starter version {v} already.", await Run());
        Assert.Equal(1, (await Newest(made)).Version);
        // As if the one it made were of an earlier version: the next install goes over it, title and id kept.
        await MemoryRows.Run(fixture.Source, "UPDATE install_settings SET key=@old WHERE key=@k", ("old", $"starter.{template}.{v - 1}.{made:D}"), ("k", $"starter.{template}.{v}.{made:D}"));
        await MemoryRows.Run(fixture.Source, "UPDATE dashboard_versions SET title=@t WHERE dashboard_id=@d", ("t", $"DEMO my {template}"), ("d", made));
        await MemoryRows.Run(fixture.Source, "UPDATE install_settings SET value=@v WHERE key=@k", ("k", $"starter.{template}.{v - 1}.{made:D}"),
            ("v", Hash((await Newest(made)).Html)));
        Assert.Equal($"Agent Team's {name} (starter version {v}) is the newest version of its dashboard, \"DEMO my {template}\" ({made:D}). Allow edits stays as it was.", await Run());
        Assert.Equal((2, $"Agent Team: the {name}, one of its views built from one shared core, with a View row to the others (starter version {v})."),
            ((await Newest(made)).Version, (await Newest(made)).Note));
        // A changed one is refused, changing nothing, unless --replace.
        await MemoryRows.Run(fixture.Source, "DELETE FROM install_settings WHERE key=@k", ("k", $"starter.{template}.{v}.{made:D}"));
        var harness = await Scoped.Principal(fixture.Source, "view-editor-" + Guid.NewGuid().ToString("N")[..6], "harness");
        await Save(harness, made, $"DEMO my {template}", "<p>DEMO my own view</p>", "DEMO my own view", template);
        Assert.StartsWith("This dashboard was changed after the starter installed it (its newest version is 3, \"DEMO my own view\")",
            (await Assert.ThrowsAsync<ArgumentException>(() => Run())).Message);
        Assert.Equal(3, (await Newest(made)).Version);
        await Run(replace: true);
        Assert.Equal((4, StarterWorkspace.Draft(template).Html), ((await Newest(made)).Version, (await Newest(made)).Html));
        // Its dashboard deleted: the next run makes a new one.
        await MemoryRows.Run(fixture.Source, "DELETE FROM dashboards WHERE id=@d", ("d", made));
        var again = Made(await Run());
        Assert.NotNull(again);
        Assert.NotEqual(made, again);
        Assert.Equal(1, (await Newest(again!.Value)).Version);
        // None of this wrote a receipt of another template.
        Assert.Equal(others, await MemoryRows.Scalar(fixture.Source, "SELECT count(*) FROM install_settings WHERE key LIKE 'starter.%' AND split_part(key,'.',2)<>@t", ("t", template)));
    }

    [PostgresFact] public async Task StarterAgents_RefusesEditedCopy_UnlessReplace()
    {
        var terminal = await TerminalLogin.For(fixture.Source, Config.FirstPerson, default);
        var harness = await Scoped.Principal(fixture.Source, "starter-editor-" + Guid.NewGuid().ToString("N")[..6], "harness");
        var (board, _) = await Save(terminal, null, "DEMO Agents", "<p>DEMO version 9</p>", "Agent Team: Models (starter version 9).");
        await MemoryRows.Run(fixture.Source, "INSERT INTO install_settings(key,value) VALUES(@k,@v)", ("k", $"starter.agents.9.{board:D}"), ("v", Hash("<p>DEMO version 9</p>")));
        // The owner's own change on top of it.
        await Save(harness, board, "DEMO Agents", "<p>DEMO owner's change</p>", "DEMO my own Needs you");
        var words = "This dashboard was changed after the starter installed it (its newest version is 2, \"DEMO my own Needs you\"): add --replace to install starter version 31 over it (its versions are kept), or port the change by hand";
        Assert.Equal(words, (await Assert.ThrowsAsync<ArgumentException>(() => Install("agents", board))).Message);
        Assert.Equal(2, (await Newest(board)).Version);
        Assert.Null(await MemoryRows.Scalar(fixture.Source, "SELECT value FROM install_settings WHERE key=@k", ("k", $"starter.agents.{StarterWorkspace.AgentsVersion}.{board:D}")));
        // --replace installs it, its versions kept.
        await Install("agents", board, replace: true);
        Assert.Equal((3, StarterWorkspace.Draft("agents").Html), ((await Newest(board)).Version, (await Newest(board)).Html));
        Assert.Equal(3L, await MemoryRows.Scalar(fixture.Source, "SELECT count(*) FROM dashboard_versions WHERE dashboard_id=@d", ("d", board)));

        // A page of its own, never the starter's: changed too.
        var (own, _) = await Save(harness, null, "DEMO my page", "<p>DEMO mine</p>", "DEMO first version");
        Assert.StartsWith("This dashboard was changed after the starter installed it (its newest version is 1, \"DEMO first version\")",
            (await Assert.ThrowsAsync<ArgumentException>(() => Install("agents", own))).Message);
        // A receipt's hash decides when there is one: the same page saved by anyone is unchanged; any other page is not.
        var (hashed, _) = await Save(harness, null, "DEMO hashed", "<p>DEMO as installed</p>", "DEMO saved by a harness");
        await MemoryRows.Run(fixture.Source, "INSERT INTO install_settings(key,value) VALUES(@k,@v)", ("k", $"starter.agents.8.{hashed:D}"), ("v", Hash("<p>DEMO as installed</p>")));
        await Install("agents", hashed);
        Assert.Equal(2, (await Newest(hashed)).Version);
        var (other, _) = await Save(harness, null, "DEMO hashed too", "<p>DEMO changed since</p>", "DEMO saved by a harness");
        await MemoryRows.Run(fixture.Source, "INSERT INTO install_settings(key,value) VALUES(@k,@v)", ("k", $"starter.agents.8.{other:D}"), ("v", Hash("<p>DEMO as installed</p>")));
        await Assert.ThrowsAsync<ArgumentException>(() => Install("agents", other));
    }

    const string ProjectsNote = "Projects: Work shows what waits on you first, as one list on a phone and four columns on a wide page, with filters that combine and are remembered on the device; Grill it is back on the idea cards; a page the phone had to drop comes back at the same view and ticket (starter version 22).";

    [PostgresFact] public async Task StarterProjects_InstallsTheCurrentVersion_Once()
    {
        var terminal = await TerminalLogin.For(fixture.Source, Config.FirstPerson, default);
        // Projects version 1, as alpha.4's workspace starter saved it.
        var (board, _) = await Save(terminal, null, "DEMO Projects", "<p>DEMO projects version 1</p>", "Installed from the Rhythm starter templates, version 1.", "projects");
        await Install("projects", board);
        await Install("projects", board);
        var (version, note, html) = await Newest(board);
        Assert.Equal((2, ProjectsNote), (version, note));
        Assert.Equal(StarterWorkspace.Draft("projects").Html, html);
        var writes = (string)(await MemoryRows.Scalar(fixture.Source, "SELECT writes::text FROM dashboard_versions WHERE dashboard_id=@d AND version=2", ("d", board)))!;
        Assert.Contains("setDispatch", writes);
        Assert.Contains("rules", writes);
        Assert.Contains("\"verb\": \"close\"", writes);
        foreach (var verb in new[] { "status", "note", "grill", "package" }) Assert.Contains($"\"verb\": \"{verb}\"", writes);
        Assert.Equal(Hash(html), await MemoryRows.Scalar(fixture.Source, "SELECT value FROM install_settings WHERE key=@k", ("k", $"starter.projects.{StarterWorkspace.ProjectsVersion}.{board:D}")));

        // Version 4 as the starter installed it, its receipt the page's hash: the current version would go over it, but the
        // install has its one Projects already, so naming this one is refused in words that name both, changing nothing.
        var (two, _) = await Save(terminal, null, "DEMO Projects four", "<p>DEMO projects version 4</p>", "Projects: status menu, notes and Grill it (starter version 4).", "projects");
        await MemoryRows.Run(fixture.Source, "INSERT INTO install_settings(key,value) VALUES(@k,@v)", ("k", $"starter.projects.4.{two:D}"), ("v", Hash("<p>DEMO projects version 4</p>")));
        Assert.StartsWith($"This install's Projects is {board:D}", (await Assert.ThrowsAsync<ArgumentException>(() => Install("projects", two))).Message);
        Assert.Equal(1, (await Newest(two)).Version);
        // Once it is the only one (the first board gone), the current version goes over it once, its versions kept.
        await MemoryRows.Run(fixture.Source, "DELETE FROM dashboards WHERE id=@d", ("d", board));
        await Install("projects", two);
        await Install("projects", two);
        Assert.Equal((2, ProjectsNote), ((await Newest(two)).Version, (await Newest(two)).Note));
    }

    // Each starter page's writes are writes the engine takes: a team or session write names one of its verbs, a log
    // write names its log; the Agent Team page asks for every team verb but Projects' status, note, grill, charter and package (its
    // Needs you sends a charter's taps as answers; close too:
    // Needs you closes a ticket in Review that is yours to close), and the session verbs it draws a control for; and
    // Projects for Good to go, its rules, close, status, note, grill, its charter and Package these.
    [Fact] public void StarterPages_DeclareOnlyWritesThatExist()
    {
        TestSettings.Use();
        foreach (var page in new[] { "agents", "tower", "planets", "projects", "groceries" })
            foreach (var w in StarterWorkspace.Draft(page).Writes ?? [])
                Assert.True(w.Kind switch
                {
                    "team" => AgentTeam.Verbs.Contains(w.Verb),
                    "session" => T3Runtime.Verbs.Contains(w.Verb),
                    "log" => w.Log is { Length: > 0 },
                    _ => false,
                }, $"{page}: {w.Name} ({w.Kind} {w.Verb ?? w.Log})");
        var agents = StarterWorkspace.Draft("agents").Writes!;
        Assert.Equal(["archive", "fresh", "interrupt", "model", "steer"], agents.Where(w => w.Kind == "session").Select(w => w.Verb!).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal([.. AgentTeam.Verbs.Where(v => v is not ("status" or "note" or "grill" or "charter" or "package")).Order(StringComparer.Ordinal)], agents.Where(w => w.Kind == "team").Select(w => w.Verb!).Order(StringComparer.Ordinal).ToArray());
        // Agent Team's views declare the same writes, so one core's actions work on each and each one Allow edits covers.
        foreach (var view in new[] { "tower", "planets" })
            Assert.Equal(agents.Select(w => w.Normalized()).ToArray(), StarterWorkspace.Draft(view).Writes!.Select(w => w.Normalized()).ToArray());
        Assert.Equal(["charter", "close", "grill", "note", "package", "rules", "setDispatch", "status"], StarterWorkspace.Draft("projects").Writes!.Select(w => w.Name).Order(StringComparer.Ordinal).ToArray());
    }
}

// One Projects dashboard (docs/dev/agent-team.md, One Projects dashboard): `starter projects` and `starter workspace` find
// the install's Projects (the board dispatch names, else the newest Projects receipt's dashboard, else the oldest Household
// dashboard titled Projects) and install over it, never making a second; `starter projects <id>` naming another is refused;
// and `starter projects consolidate` brings a second one's references over to Projects, its dry run first, and retires it
// reversibly. Every dashboard, screen and person is made up.
public abstract class StarterProjectsBase(DatabaseFixture fixture)
{
    protected DatabaseFixture Fixture { get; } = fixture;
    protected static RhythmConfig Config => MemoryToolSettings.With("tools: on, work: on, capsules: on");
    protected const string Source = "demo:doc:projects-guide";
    protected static string Hash(string html) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(html)));

    // A Projects board as a person or an earlier starter saved it: the packaged feeds and writes with the given page and note,
    // and with `source` a contents feed of the install's own (demoSource) and its star; `layout` arranges it.
    protected async Task<Guid> Board(Guid principal, string title, string html, string note, bool source = false, object? layout = null)
    {
        var draft = StarterWorkspace.Draft("projects");
        var feeds = draft.Feeds.Select(f => f.Normalized()).ToList();
        if (source) feeds.Add(new DashboardFeed("demoSource", "contents", Source));
        var version = JsonSerializer.SerializeToNode(new { Title = title, draft.Description, Html = html, Note = note, feeds,
            writes = (draft.Writes ?? []).Select(w => w.Normalized()),
            stars = source ? new[] { new DashboardStar(Source, "DEMO projects guide") } : [] }, DashboardDraft.Json)!.AsObject();
        if (layout is not null) version["layout"] = JsonSerializer.SerializeToNode(layout);
        var saved = (string)(await MemoryRows.Scalar(Fixture.Source, "SELECT save_dashboard(@p,NULL,NULL,@v::jsonb,ARRAY[]::text[])::text",
            ("p", principal), ("v", version.ToJsonString())))!;
        return JsonDocument.Parse(saved).RootElement.GetProperty("id").GetGuid();
    }

    protected async Task<string> Install(string template, Guid? board = null, bool replace = false)
    {
        var o = new StringWriter();
        await StarterWorkspace.Install(Fixture.Source, Config, template, board?.ToString("D"), o, default, replace);
        return o.ToString().Trim();
    }

    protected async Task<(int Version, string Note, string Title)> Newest(Guid board)
    {
        var row = (string)(await MemoryRows.Scalar(Fixture.Source,
            "SELECT version||'|'||note||'|'||title FROM dashboard_versions WHERE dashboard_id=@d ORDER BY version DESC LIMIT 1", ("d", board)))!;
        var parts = row.Split('|');
        return (int.Parse(parts[0]), parts[1], parts[2]);
    }

    protected async Task<long> Count(string sql, params (string, object?)[] args) => (long)(await MemoryRows.Scalar(Fixture.Source, sql, args))!;

    // A T3 connection whose dispatch takes Good to go from `board`.
    protected async Task<Guid> Dispatch(Guid board)
    {
        var connection = Guid.NewGuid();
        await MemoryRows.Run(Fixture.Source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,managed_by,mode) VALUES(@c,'t3','runtime','household','DEMO T3','rhythm','operate');
            INSERT INTO dispatch_settings(connection_id,mode,board) VALUES(@c,'off',@b);
            """, ("c", connection), ("b", board));
        return connection;
    }
}

[Collection(SharedStateCollection.Name)]
public class StarterProjectsIdentityTests(DatabaseFixture fixture) : StarterProjectsBase(fixture), IClassFixture<DatabaseFixture>
{
    [PostgresFact] public async Task StarterProjects_IsTheInstallsOneProjects_FoundByDispatchThenReceiptThenTitle()
    {
        var terminal = await TerminalLogin.For(Fixture.Source, Config.FirstPerson, default);
        // No Projects yet: the first install makes it, and the next has it already.
        var made = Assert.Single(await Made());
        Assert.Equal($"Projects (starter version 22) is a new dashboard, \"Projects\" ({made:D}). Select Allow edits on it to use Good to go, Close, the status menu, "
            + $"notes, Grill it, the charter's taps and Package these; dispatch takes it from the board it names (rhythm dispatch configure --board {made:D}).", Said);
        Assert.Equal($"Projects ({made:D}) has starter version 22 already.", await Install("projects"));
        Assert.Single(await Titled());
        await MemoryRows.Run(Fixture.Source, "DELETE FROM dashboards WHERE id=@d", ("d", made));

        // A Projects built by hand is found by its title: the starter goes over it only with --replace, and the workspace leaves
        // it as it is, never making a second.
        var hand = await Board(terminal, "Projects", "<p>DEMO built by hand</p>", "DEMO built by hand");
        Assert.StartsWith("This dashboard was changed after the starter installed it (its newest version is 1, \"DEMO built by hand\")",
            (await Assert.ThrowsAsync<ArgumentException>(() => Install("projects"))).Message);
        var workspace = await Install("workspace");
        Assert.Contains($"Projects ({hand:D}) is left as it is: This dashboard was changed after the starter installed it", workspace);
        Assert.Equal(new[] { hand }, await Titled());
        Assert.StartsWith($"Projects (starter version 22) is the newest version of \"Projects\" ({hand:D}).", await Install("projects", replace: true));
        Assert.Equal($"Projects ({hand:D}) has starter version 22 already.", await Install("projects"));
        Assert.Equal($"Projects ({hand:D}) has starter version 22 already.", await Install("projects", hand));

        // A second board the starter installed is not Projects while this one has the newer receipt: naming it is refused in
        // words that name Projects and the consolidate command, changing nothing.
        var other = await Board(terminal, "DEMO Projects (starter)", "<p>DEMO starter 15</p>", "Projects: DEMO page (starter version 15).");
        await MemoryRows.Run(Fixture.Source, "INSERT INTO install_settings(key,value) VALUES(@k,@v)", ("k", $"starter.projects.15.{other:D}"), ("v", Hash("<p>DEMO starter 15</p>")));
        Assert.Equal($"This install's Projects is {hand:D} (the board dispatch names, else the newest one the starter installed): install over it with "
            + $"starter projects {hand:D}, or bring this one's references over to it and retire it with starter projects consolidate {hand:D} {other:D} --dry-run",
            (await Assert.ThrowsAsync<ArgumentException>(() => Install("projects", other))).Message);
        Assert.Equal(1, (await Newest(other)).Version);

        // The board dispatch names is Projects, whatever the receipts say.
        var connection = await Dispatch(other);
        Assert.StartsWith($"Projects (starter version 22) is the newest version of \"DEMO Projects (starter)\" ({other:D}).", await Install("projects"));
        Assert.StartsWith($"This install's Projects is {other:D}", (await Assert.ThrowsAsync<ArgumentException>(() => Install("projects", hand))).Message);
        // Two boards named by dispatch: which is Projects is the owner's to say.
        await Dispatch(hand);
        Assert.StartsWith("Dispatch names 2 Projects boards (", (await Assert.ThrowsAsync<ArgumentException>(() => Install("projects"))).Message);
        await MemoryRows.Run(Fixture.Source, "DELETE FROM dispatch_settings WHERE connection_id<>@c", ("c", connection));
        Assert.Equal($"Projects ({other:D}) has starter version 22 already.", await Install("projects"));
    }

    string Said = "";
    async Task<Guid[]> Made()
    {
        Said = await Install("projects");
        return await Titled();
    }

    async Task<Guid[]> Titled() => [.. (await MemoryRows.Scalar(Fixture.Source, """
        SELECT coalesce(array_agg(d.id ORDER BY d.created_at),'{}') FROM dashboards d
        JOIN LATERAL (SELECT title FROM dashboard_versions WHERE dashboard_id=d.id ORDER BY version DESC LIMIT 1) v ON true
        WHERE lower(v.title)='projects'
        """) as Guid[])!];
}

[Collection(SharedStateCollection.Name)]
public class StarterProjectsConsolidateTests(DatabaseFixture fixture) : StarterProjectsBase(fixture), IClassFixture<DatabaseFixture>
{
    async Task<string> Consolidate(Guid keep, Guid duplicate, bool dry = false, bool replace = false, bool retire = false)
    {
        var o = new StringWriter();
        await StarterWorkspace.Consolidate(Fixture.Source, Config, keep, duplicate, replace, retire, dry, o, default);
        return o.ToString();
    }

    async Task<string> Unmerge(Guid duplicate, bool dry = false)
    {
        var o = new StringWriter();
        await StarterWorkspace.Unmerge(Fixture.Source, Config, duplicate, dry, o, default);
        return o.ToString();
    }

    // Everything that names the duplicate, as one line: its receipts, corners, screen Homes, Sky pins and other dashboards' cards.
    async Task<string> Naming(Guid board) => (string)(await MemoryRows.Scalar(Fixture.Source, """
        SELECT concat_ws(' ',
          (SELECT string_agg(split_part(key,'.',2)||'.'||split_part(key,'.',3),',' ORDER BY key) FROM install_settings WHERE split_part(key,'.',4)=@ds),
          'corners='||(SELECT count(*) FROM ambient_cards WHERE dashboard_id=@d),
          'homes='||(SELECT count(*) FROM screens WHERE settings->'home'->>'dashboard'=@ds),
          'pins='||(SELECT count(*) FROM sky_pins WHERE graph_id='rhythm:dashboard:'||@ds),
          'cards='||(SELECT count(*) FROM dashboards x JOIN LATERAL (SELECT max(version) v FROM dashboard_versions WHERE dashboard_id=x.id) n ON true
             JOIN LATERAL dashboard_layout(x.id,n.v) a ON true WHERE a.layout->'parts' @> jsonb_build_array(jsonb_build_object('kind','card','dashboard',@ds))))
        """, ("d", board), ("ds", board.ToString("D"))))!;

    [PostgresFact] public async Task Consolidate_MovesWhatNamesTheDuplicate_DryRunFirst_ThenRetiresIt_AndUnmergeUndoesIt()
    {
        var terminal = await TerminalLogin.For(Fixture.Source, Config.FirstPerson, default);
        // The live shape: the board dispatch uses, built by hand with a source feed of its own, and a second one the starter
        // installed (version 15, its receipt the page's hash).
        var keep = await Board(terminal, "Projects", "<p>DEMO built by hand</p>", "DEMO built by hand", source: true);
        var duplicate = await Board(terminal, "Projects (starter)", "<p>DEMO starter 15</p>", "Projects: DEMO page (starter version 15).");
        await MemoryRows.Run(Fixture.Source, "INSERT INTO install_settings(key,value) VALUES(@k,@v)", ("k", $"starter.projects.15.{duplicate:D}"), ("v", Hash("<p>DEMO starter 15</p>")));
        // What names the duplicate: a corner card, a screen's Home, a Sky pin and another dashboard's card.
        await MemoryRows.Run(Fixture.Source, """
            INSERT INTO ambient_cards(subject_id,corner,dashboard_id,set_by) VALUES('household','main',@d,@p);
            INSERT INTO screens(id,name,settings) VALUES('demo-screen-kitchen-01','DEMO kitchen',jsonb_build_object('home',jsonb_build_object('dashboard',@ds)));
            INSERT INTO sky_pins(subject_id,graph_id,pinned_by) VALUES('household','rhythm:dashboard:'||@ds,@p);
            """, ("d", duplicate), ("ds", duplicate.ToString("D")), ("p", terminal));
        var home = await Board(terminal, "DEMO Home board", "<p>DEMO home</p>", "DEMO home board", layout: new { parts = new object[] {
            new { id = "page", kind = "page", x = 0, y = 0, w = 8, h = 12 },
            new { id = "projects", kind = "card", x = 8, y = 0, w = 4, h = 4, dashboard = duplicate.ToString("D") } } });
        var connection = await Dispatch(keep);
        var dashboards = await Count("SELECT count(*) FROM dashboards");
        Assert.Equal("projects.15 corners=1 homes=1 pins=1 cards=1", await Naming(duplicate));

        // Dispatch is named, never changed: on the duplicate, or without the write the template sends, it is refused first.
        await MemoryRows.Run(Fixture.Source, "UPDATE dispatch_settings SET board=@d", ("d", duplicate));
        Assert.Equal($"Dispatch takes Good to go from {duplicate:D}, not {keep:D}: with dispatch off, rhythm dispatch configure --connection {connection:D} "
            + $"--board {keep:D} --writes setDispatch,handoffDispatch; then run this again", (await Assert.ThrowsAsync<ArgumentException>(() => Consolidate(keep, duplicate))).Message);
        await MemoryRows.Run(Fixture.Source, "UPDATE dispatch_settings SET board=@k,grant_writes=ARRAY['handoffDispatch']", ("k", keep));
        Assert.StartsWith("Dispatch takes Good to go from Projects' handoffDispatch write, and starter version 22 sends setDispatch: with dispatch off, "
            + $"rhythm dispatch configure --connection {connection:D} --board {keep:D} --writes setDispatch,handoffDispatch",
            (await Assert.ThrowsAsync<ArgumentException>(() => Consolidate(keep, duplicate))).Message);
        await MemoryRows.Run(Fixture.Source, "UPDATE dispatch_settings SET grant_writes=ARRAY['setDispatch','handoffDispatch']");
        // Over the hand-built page only with --replace.
        Assert.StartsWith("This dashboard was changed after the starter installed it (its newest version is 1, \"DEMO built by hand\")",
            (await Assert.ThrowsAsync<ArgumentException>(() => Consolidate(keep, duplicate))).Message);

        // The dry run says everything it would do, the notice's inert feed included, and changes nothing.
        var dry = await Consolidate(keep, duplicate, dry: true, replace: true, retire: true);
        Assert.StartsWith($"Dry run: nothing is changed. Consolidating \"Projects (starter)\" ({duplicate:D}) into Projects \"Projects\" ({keep:D}) would do this:", dry);
        foreach (var line in new[] {
            $"Installs starter version 22 over \"Projects\" ({keep:D}) as its next version, its earlier versions kept, with its own source feed demoSource. Its declared writes change, so Allow edits on it is off until someone selects it again.",
            $"Renames the duplicate's receipt of starter version 15 to starter.projects-merged.<version>.{duplicate:D}.",
            "Moves 1 corner card to Projects: household main.", "Moves 1 screen Home to Projects: DEMO kitchen.", "Moves 1 Sky pin to Projects.",
            "Moves the card of the duplicate on 1 dashboard to Projects.", "The duplicate has no open share.",
            "one inert feed, \"none\" (memories tagged rhythm-merged-notice, limit 1), which reads nothing and is never shown.",
            $"Undo: rhythm starter projects unmerge {duplicate:D} (restores version 1).",
            $"Read back: Projects is at version 2 (\"{ProjectsNote}\"), receipt of starter version 22 present; 0 corner, Home, pin or receipt still names the duplicate; the duplicate's newest version is 2 (\"Merged into Projects ({keep:D}) by starter projects consolidate --retire.\")." })
            Assert.Contains(line, dry);
        Assert.Equal((1, 1, 1), ((await Newest(keep)).Version, (await Newest(duplicate)).Version, (await Newest(home)).Version));
        Assert.Equal("projects.15 corners=1 homes=1 pins=1 cards=1", await Naming(duplicate));

        // The run does it: Projects at version 18 with its own source feed and star, everything moved, the duplicate a notice.
        var done = await Consolidate(keep, duplicate, replace: true, retire: true);
        Assert.StartsWith($"Consolidated \"Projects (starter)\" ({duplicate:D}) into Projects \"Projects\" ({keep:D}):", done);
        Assert.Equal((2, ProjectsNote, "Projects"), await Newest(keep));
        Assert.Equal(StarterWorkspace.Draft("projects").Html, await MemoryRows.Scalar(Fixture.Source, "SELECT html FROM dashboard_versions WHERE dashboard_id=@d AND version=2", ("d", keep)));
        Assert.Equal(1L, await Count("SELECT count(*) FROM dashboard_versions v,jsonb_array_elements(v.feeds) f WHERE v.dashboard_id=@d AND v.version=2 AND f->>'name'='demoSource' AND f->>'star'=@s", ("d", keep), ("s", Source)));
        Assert.Equal(1L, await Count("SELECT count(*) FROM dashboard_versions v,jsonb_array_elements(v.stars) s WHERE v.dashboard_id=@d AND v.version=2 AND s->>'graphId'=@s", ("d", keep), ("s", Source)));
        Assert.Equal("projects-merged.15 corners=0 homes=0 pins=0 cards=0", await Naming(duplicate));
        Assert.Equal("projects.22 corners=1 homes=1 pins=1 cards=1", await Naming(keep));
        var notice = (string)(await MemoryRows.Scalar(Fixture.Source,
            "SELECT title||'|'||writes::text||'|'||jsonb_array_length(feeds)||'|'||jsonb_array_length(stars)||'|'||html FROM dashboard_versions WHERE dashboard_id=@d AND version=2", ("d", duplicate)))!;
        Assert.StartsWith("Projects (merged)|[]|1|0|", notice);
        Assert.Contains($"window.rhythm.openStar(\"rhythm:dashboard:{keep:D}\")", notice);
        Assert.Equal("household", await MemoryRows.Scalar(Fixture.Source, "SELECT subject_id FROM dashboards WHERE id=@d", ("d", duplicate)));
        Assert.Equal((connection, keep), ((Guid)(await MemoryRows.Scalar(Fixture.Source, "SELECT connection_id FROM dispatch_settings"))!,
            (Guid)(await MemoryRows.Scalar(Fixture.Source, "SELECT board FROM dispatch_settings"))!));
        // The install's one Projects is the one kept; a second run changes nothing it changed before.
        Assert.Equal($"Projects ({keep:D}) has starter version 22 already.", await Install("projects"));
        var again = await Consolidate(keep, duplicate, replace: true, retire: true);
        Assert.Contains($"Projects \"Projects\" ({keep:D}) has starter version 22 already.", again);
        Assert.Contains("The duplicate has no Projects receipt left.", again);
        Assert.Contains("No corner card shows the duplicate.", again);
        Assert.Contains("The duplicate is retired already: its version 2 is the notice.", again);
        Assert.Equal((2, 2, 1), ((await Newest(keep)).Version, (await Newest(duplicate)).Version, (await Newest(home)).Version));

        // Unmerge: its dry run changes nothing; then the version before the notice comes back as the next one, with its
        // receipt, and what moved to Projects stays there. Nothing is ever deleted.
        Assert.Contains("Restores version 1 as its version 3", await Unmerge(duplicate, dry: true));
        Assert.Equal(2, (await Newest(duplicate)).Version);
        var undone = await Unmerge(duplicate);
        Assert.Contains("Renames its receipt of starter version 15 back.", undone);
        Assert.Equal((3, "Projects (starter)"), ((await Newest(duplicate)).Version, (await Newest(duplicate)).Title));
        Assert.Equal("<p>DEMO starter 15</p>", await MemoryRows.Scalar(Fixture.Source, "SELECT html FROM dashboard_versions WHERE dashboard_id=@d AND version=3", ("d", duplicate)));
        Assert.Equal("projects.15 corners=0 homes=0 pins=0 cards=0", await Naming(duplicate));
        var twice = await Unmerge(duplicate);
        Assert.Contains("Its newest version (3) is not the merged notice: no version is restored.", twice);
        Assert.Contains("No merged receipt of it is left to rename.", twice);
        Assert.Equal(dashboards, await Count("SELECT count(*) FROM dashboards"));
        Assert.Equal($"Projects ({keep:D}) has starter version 22 already.", await Install("projects"));
    }

    const string ProjectsNote = "Projects: Work shows what waits on you first, as one list on a phone and four columns on a wide page, with filters that combine and are remembered on the device; Grill it is back on the idea cards; a page the phone had to drop comes back at the same view and ticket (starter version 22).";
}

[Collection(SharedStateCollection.Name)]
public class StarterProjectsScopedTests(DatabaseFixture fixture) : StarterProjectsBase(fixture), IClassFixture<DatabaseFixture>
{
    // With memory scopes on, a source feed whose star the terminal can't read now is refused in its own words, not dropped.
    [PostgresFact] public async Task Over_RefusesToDropASourceFeedItCannotRead()
    {
        var terminal = await TerminalLogin.For(Fixture.Source, Config.FirstPerson, default);
        var board = await Board(terminal, "DEMO scoped Projects", "<p>DEMO scoped</p>", "DEMO scoped board", source: true);
        await Scoped.Mode(Fixture.Source, "on");
        try
        {
            var words = (await Assert.ThrowsAsync<ArgumentException>(() => Install("projects", board, replace: true))).Message;
            Assert.StartsWith("The dashboard's own feed \"demoSource\" reads a star the first person's terminal login can't read now", words);
            Assert.Equal(1, (await Newest(board)).Version);
        }
        finally { await Scoped.Mode(Fixture.Source, "off"); }
    }
}
