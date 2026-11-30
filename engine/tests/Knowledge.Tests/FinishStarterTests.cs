using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Knowledge.Cli;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// The starter commands of version 16 and 5 (harness/starter-workspace.md): `starter agents <id>` installs Agent Team
// version 16 over a page the starter put there and nobody changed since (its receipt's page hash, or, for a receipt from
// before hashes, the starter's own note saved by the terminal login), and `starter projects <id>` Projects version 5;
// each once per dashboard and version, its earlier versions kept. Over a changed page they refuse in their own words,
// changing nothing, unless --replace. And each starter manifest declares only writes the engine takes. Every dashboard
// and person is made up.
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
        Assert.Equal((2, "Agent Team: Needs you lists each ticket in Review that is yours to close, milestones included, with Close and its one line (starter version 16)."), (version, note));
        Assert.Equal(StarterWorkspace.Draft("agents").Html, html);
        // Its receipt keeps the hash of the page it saved; a second run installs nothing.
        Assert.Equal(Hash(html), await MemoryRows.Scalar(fixture.Source, "SELECT value FROM install_settings WHERE key=@k", ("k", $"starter.agents.{StarterWorkspace.AgentsVersion}.{board:D}")));
        await Install("agents", board);
        Assert.Equal(2, (await Newest(board)).Version);
        // The title stays the dashboard's own.
        Assert.Equal("DEMO Agents", await MemoryRows.Scalar(fixture.Source, "SELECT title FROM dashboard_versions WHERE dashboard_id=@d AND version=2", ("d", board)));
    }

    [PostgresFact] public async Task StarterAgents_RefusesEditedCopy_UnlessReplace()
    {
        var terminal = await TerminalLogin.For(fixture.Source, Config.FirstPerson, default);
        var harness = await Scoped.Principal(fixture.Source, "starter-editor-" + Guid.NewGuid().ToString("N")[..6], "harness");
        var (board, _) = await Save(terminal, null, "DEMO Agents", "<p>DEMO version 9</p>", "Agent Team: Models (starter version 9).");
        await MemoryRows.Run(fixture.Source, "INSERT INTO install_settings(key,value) VALUES(@k,@v)", ("k", $"starter.agents.9.{board:D}"), ("v", Hash("<p>DEMO version 9</p>")));
        // The owner's own change on top of it.
        await Save(harness, board, "DEMO Agents", "<p>DEMO owner's change</p>", "DEMO my own Needs you");
        var words = "This dashboard was changed after the starter installed it (its newest version is 2, \"DEMO my own Needs you\"): add --replace to install starter version 16 over it (its versions are kept), or port the change by hand";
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

    [PostgresFact] public async Task StarterProjects_InstallsVersion5_Once()
    {
        var terminal = await TerminalLogin.For(fixture.Source, Config.FirstPerson, default);
        // Projects version 1, as alpha.4's workspace starter saved it.
        var (board, _) = await Save(terminal, null, "DEMO Projects", "<p>DEMO projects version 1</p>", "Installed from the Rhythm starter templates, version 1.", "projects");
        await Install("projects", board);
        await Install("projects", board);
        var (version, note, html) = await Newest(board);
        Assert.Equal((2, "Projects: the tickets agents filed, listed on their own with Good to go and Drop (starter version 5)."), (version, note));
        Assert.Equal(StarterWorkspace.Draft("projects").Html, html);
        var writes = (string)(await MemoryRows.Scalar(fixture.Source, "SELECT writes::text FROM dashboard_versions WHERE dashboard_id=@d AND version=2", ("d", board)))!;
        Assert.Contains("setDispatch", writes);
        Assert.Contains("rules", writes);
        Assert.Contains("\"verb\": \"close\"", writes);
        foreach (var verb in new[] { "status", "note", "grill" }) Assert.Contains($"\"verb\": \"{verb}\"", writes);
        Assert.Equal(Hash(html), await MemoryRows.Scalar(fixture.Source, "SELECT value FROM install_settings WHERE key=@k", ("k", $"starter.projects.5.{board:D}")));

        // Version 4 as the starter installed it, its receipt the page's hash: version 5 goes over it once, its versions kept.
        var (two, _) = await Save(terminal, null, "DEMO Projects four", "<p>DEMO projects version 4</p>", "Projects: status menu, notes and Grill it (starter version 4).", "projects");
        await MemoryRows.Run(fixture.Source, "INSERT INTO install_settings(key,value) VALUES(@k,@v)", ("k", $"starter.projects.4.{two:D}"), ("v", Hash("<p>DEMO projects version 4</p>")));
        await Install("projects", two);
        await Install("projects", two);
        Assert.Equal((2, "Projects: the tickets agents filed, listed on their own with Good to go and Drop (starter version 5)."), ((await Newest(two)).Version, (await Newest(two)).Note));
    }

    // Each starter page's writes are writes the engine takes: a team or session write names one of its verbs, a log
    // write names its log; the Agent Team page asks for every team verb but Projects' status, note and grill (close too:
    // Needs you closes a ticket in Review that is yours to close), and the session verbs it draws a control for; and
    // Projects for Good to go, its rules, close, status, note and grill.
    [Fact] public void StarterPages_DeclareOnlyWritesThatExist()
    {
        TestSettings.Use();
        foreach (var page in new[] { "agents", "projects", "groceries" })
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
        Assert.Equal([.. AgentTeam.Verbs.Where(v => v is not ("status" or "note" or "grill")).Order(StringComparer.Ordinal)], agents.Where(w => w.Kind == "team").Select(w => w.Verb!).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["close", "grill", "note", "rules", "setDispatch", "status"], StarterWorkspace.Draft("projects").Writes!.Select(w => w.Name).Order(StringComparer.Ordinal).ToArray());
    }
}
