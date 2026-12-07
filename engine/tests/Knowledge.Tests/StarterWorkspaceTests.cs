using System.Text.Json.Nodes;
using Knowledge.Adapters;
using Knowledge.Cli;
using Knowledge.Relationships;

namespace Knowledge.Tests;

[Collection(SharedStateCollection.Name)]
public class StarterWorkspaceTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    [PostgresFact]
    public async Task Default_boards_show_claims_and_ideas_only_to_their_readers_and_retries_keep_edits()
    {
        var source = fixture.Source;
        var config = MemoryToolSettings.With("tools: on, work: on, capsules: on");
        var people = await MemoryLogins.Make(source, "starter");
        await Scoped.Mode(source, "on");
        await MemoryLogins.Family(source);
        var memories = new MemoryStore(source);
        var call = MemoryLogins.Mcp;
        var boards = new DashboardStore(source);
        var feeds = new DashboardFeeds(fixture.Db, null!, AdapterRegistry.Empty, config);
        async Task Install(string template) => await StarterWorkspace.Install(source, config, template, null, TextWriter.Null, default);
        async Task<JsonArray> List() => JsonNode.Parse(await boards.List(people.App, default))!.AsArray();
        async Task<Guid> Find(string title) => Guid.Parse((string)(await List()).Single(b => (string?)b!["title"] == title)!["id"]!);
        async Task<JsonArray> Rows(Guid reader, Guid board, string name)
        {
            var definition = await boards.Feeds(reader, board, null, default);
            var data = await feeds.Read(reader, definition!.Value.Feeds, false, default);
            var feed = data["feeds"]![name]!;
            Assert.Equal("ok", (string?)feed["status"]);
            return feed[name == "portfolio" ? "projects" : "memories"]!.AsArray();
        }

        await Task.WhenAll(Install("workspace"), Install("workspace"));
        var projects = await Find("Projects");
        var agents = await Find("Agents · Sky");
        var tower = await Find("Agents · Tower");
        var planets = await Find("Agents · Planets");
        // Agent Team's views, as the team feed gives them for the View row: each the dashboard its receipt names, in order.
        async Task<string[]> Views(IReadOnlySet<string>? readable = null) =>
            [.. (await Knowledge.Connectors.AgentTeam.Views(source, readable, default)).Select(v => $"{v!["view"]} {v["label"]} {v["id"]} {v["graphId"]} {v["title"]}")];
        string View(string view, string label, Guid id, string title) => $"{view} {label} {id:D} rhythm:dashboard:{id:D} {title}";
        string[] three = [View("sky", "Sky", agents, "Agents · Sky"), View("tower", "Tower", tower, "Agents · Tower"), View("planets", "Planets", planets, "Agents · Planets")];
        Assert.Equal(three, await Views());
        Assert.Equal(three, await Views(new HashSet<string> { "household" }));
        Assert.Empty(await Views(new HashSet<string> { "alex" }));
        Assert.DoesNotContain(await List(), b => (string?)b!["title"] == "Groceries");
        Assert.Empty(await Rows(people.Sam, projects, "work"));
        var initial = (await Rows(people.Sam, projects, "portfolio")).Single()!;
        Assert.Equal("first-project", (string?)initial["slug"]);
        var id = initial["id"]!.GetValue<Guid>();
        var editor = await TerminalLogin.For(source, config.FirstPerson, default);
        var hidden = await memories.UpdateProject(editor, id, new(ShowInProjects: false), null, new("cli"), default);
        Assert.False(hidden.Project.ShowInProjects);
        Assert.Empty(await Rows(people.Sam, projects, "portfolio"));
        await memories.UpdateProject(editor, id, new(ShowInProjects: true), hidden.Project.Revision, new("cli"), default);
        var privateProject = await memories.CreateProject(people.Alex, new("Private build", Scope: "private", ShowInProjects: true), call, default);
        Assert.Contains(await Rows(people.Alex, projects, "portfolio"), node => (string?)node!["slug"] == privateProject.Project.Slug);
        Assert.Single(await Rows(people.Sam, projects, "portfolio"));
        var work = (await memories.CreateWork(people.Alex, new("Fix the shed latch", Scope: "shared", Project: "first-project"),
            "task", "ready", null, null, call, default)).Write.Id;
        Assert.Contains(await Rows(people.Sam, agents, "work"), row => (string?)row!["id"] == work.ToString());
        // Agent Team's own feed needs the connector host, which this engine has off: it says so, and the others still read.
        var team = (await feeds.Read(people.Sam, (await boards.Feeds(people.Sam, agents, null, default))!.Value.Feeds, false, default))["feeds"]!["team"]!;
        Assert.Equal(("unavailable", "Agent Team is off in this install (the connector host is off)."), ((string?)team["status"], (string?)team["reason"]));
        var held = await memories.ClaimWork(people.Alex, work, null, "Shed session - agent", null, call, default);
        Assert.Equal("Shed session - agent", (string?)(await Rows(people.Sam, agents, "work")).Single()!["work"]!["claim"]!["label"]);
        await memories.UpdateWork(people.Alex, work, null, "review", null, false, null, null, call, default, claim: held.Claimed!.Id);
        Assert.Equal("review", (string?)(await Rows(people.Sam, agents, "work")).Single()!["work"]!["state"]);
        await memories.UpdateWork(people.Alex, work, null, "done", null, false, "Verified the latch.", null, call, default, claim: held.Claimed.Id);
        Assert.Empty(await Rows(people.Sam, agents, "work"));
        Assert.Equal("done", (string?)(await Rows(people.Sam, projects, "work")).Single()!["work"]!["state"]);

        var idea = await memories.Create(people.Alex, new("Shared idea", ["project-idea"], Scope: "shared", Project: "project-ideas"), call, default);
        await memories.Create(people.Alex, new("Private idea", ["project-idea"], Scope: "private"), call, default);
        Assert.Equal(2, (await Rows(people.Alex, projects, "ideas")).Count);
        Assert.Equal("Shared idea", (string?)(await Rows(people.Sam, projects, "ideas")).Single()!["preview"]);
        var promoted = await memories.CreateProject(people.Alex, new("Plant a tree", Scope: "shared",
            ShowInProjects: true, SourceIdea: idea.Id, ExpectedIdea: idea.Revision), call, default);
        Assert.Contains(await Rows(people.Sam, projects, "portfolio"), node => (string?)node!["slug"] == promoted.Project.Slug);
        Assert.Empty(await Rows(people.Sam, projects, "ideas"));
        var sourceIdea = await memories.Get(people.Sam, idea.Id, default);
        Assert.Equal(promoted.Project.Id, sourceIdea!.Project!.Id);
        Assert.Equal("Shared idea", sourceIdea.Content);
        Assert.Contains("project-overview", sourceIdea.Tags);
        await Assert.ThrowsAsync<MemoryRefused>(() => memories.CreateProject(people.Alex, new("Duplicate tree", Scope: "shared",
            ShowInProjects: true, SourceIdea: idea.Id, ExpectedIdea: idea.Revision), call, default));
        Assert.DoesNotContain(await memories.Projects(people.Alex, new(), default), p => p.Slug == "duplicate-tree");
        // The workspace's Sky carries this version's receipt: installing the same version over it installs nothing.
        var before = (int)(await List()).Single(b => (string?)b!["id"] == agents.ToString())!["version"]!;
        await StarterWorkspace.Install(source, config, "agents", agents.ToString(), TextWriter.Null, default);
        var after = (await List()).Single(b => (string?)b!["id"] == agents.ToString())!;
        Assert.Equal((before, "Agents · Sky"), ((int)after["version"]!, (string?)after["title"]));
        await Assert.ThrowsAsync<ArgumentException>(() => StarterWorkspace.Install(source, config, "agents", Guid.NewGuid().ToString(), TextWriter.Null, default));
        // A view whose dashboard is gone leaves the row; its next install makes it again, and the row has it in its place.
        await MemoryRows.Run(source, "DELETE FROM dashboards WHERE id=@d OR id=@p", ("d", tower), ("p", planets));
        Assert.Equal([View("sky", "Sky", agents, "Agents · Sky")], await Views());
        await StarterWorkspace.Install(source, config, "planets", null, TextWriter.Null, default);
        var again = await Find("Agents · Planets");
        Assert.Equal([View("sky", "Sky", agents, "Agents · Sky"), View("planets", "Planets", again, "Agents · Planets")], await Views());
        await StarterWorkspace.Install(source, config, "tower", null, TextWriter.Null, default);
        var remade = await Find("Agents · Tower");
        Assert.Equal([View("sky", "Sky", agents, "Agents · Sky"), View("tower", "Tower", remade, "Agents · Tower"), View("planets", "Planets", again, "Agents · Planets")], await Views());

        var capsules = new PromptCapsules(source);
        var capsule = await capsules.Build(people.Sam, new("project", "first-project", "shared"), default);
        Assert.Contains("open-questions", capsule.Body);
        var core = await capsules.Build(people.Sam, new("core", Scope: "shared"), default);
        Assert.Contains("principles", core.Body);
        var draft = new DashboardDraft("Renamed by owner", "Owner edit", "<p>Kept</p>", [new("work","memories",null!)], "Rename");
        await boards.Save(editor, projects, null, draft, [], draft.Note, default);
        await Install("workspace");
        Assert.Equal(projects, await Find("Renamed by owner"));
        Assert.DoesNotContain(await List(), b => (string?)b!["title"] == "Projects");
        await Task.WhenAll(Install("groceries"), Install("groceries"));
        Assert.NotEqual(Guid.Empty, await Find("Groceries"));
    }
}

// The packaged starter pages as the starter saves them: Agent Team's views (Sky, Tower, Planets) and Projects (its card,
// version 20) opt into their own launcher preview, whose marker the launcher reads only at the very start of the page, so
// it leads, before the shared style; Groceries doesn't. Each view is the shared core with the view's three parts in its
// slots, the core in every view once and the same.
[Collection(SharedStateCollection.Name)]
public class StarterPageTests
{
    const string Marker = "<meta name=\"rhythm-launcher-preview\" content=\"1\">";

    [Fact] public void Groceries_names_the_edit_controls_and_no_starter_points_below_the_dashboard()
    {
        TestSettings.Use();
        Assert.Contains("open Dashboard settings and turn on Allow edits", StarterWorkspace.Draft("groceries").Html);
        foreach (var page in new[] { "agents", "tower", "planets", "projects", "groceries" })
            Assert.DoesNotContain("Allow edits below the dashboard", StarterWorkspace.Draft(page).Html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] public void Agents_and_Projects_lead_with_their_launcher_preview_marker_and_Groceries_has_none()
    {
        TestSettings.Use();
        foreach (var view in StarterWorkspace.TeamViews.Append("projects"))
        {
            var html = StarterWorkspace.Draft(view).Html;
            Assert.StartsWith(Marker, html);
            Assert.Equal(1, html.Split(Marker).Length - 1);
            Assert.Contains("<style>", html[Marker.Length..][..200]);
        }
        Assert.DoesNotContain("rhythm-launcher-preview", StarterWorkspace.Draft("groceries").Html);
        Assert.Equal((31, 22), (StarterWorkspace.AgentsVersion, StarterWorkspace.ProjectsVersion));
    }

    static string Starter(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Cli", "Starter", name));

    // The assembler: every slot of the core holds its view's part, the core's own text is in each view's page once, in
    // order and the same, and nothing of one view is in another's page.
    [Fact] public void Each_view_is_the_one_shared_core_with_its_own_parts()
    {
        TestSettings.Use();
        var core = StarterWorkspace.PackCore(Starter("team-core.html")).Replace("/* account role controls */",Starter("account-roles.js"));
        var pieces = core.Split('\n').Aggregate(new List<string> { "" }, (acc, line) =>
        {
            if (StarterWorkspace.Slots.Any(x => line.Trim() == x.Slot)) acc.Add(""); else acc[^1] += line + "\n";
            return acc;
        });
        Assert.Equal(4, pieces.Count);
        // The marker leads the saved page before the shared style; the rest of the core's first part follows it.
        pieces[0] = pieces[0].Replace(Marker + "\n", "");
        var own = new Dictionary<string, string>();
        foreach (var view in StarterWorkspace.TeamViews)
        {
            var html = StarterWorkspace.Draft(view).Html;
            var at = 0;
            foreach (var piece in pieces.Select(p => p.TrimEnd('\n')).Where(p => p.Length > 0))
            {
                Assert.Equal(1, html.Split(piece).Length - 1);
                var found = html.IndexOf(piece, StringComparison.Ordinal);
                Assert.True(found >= at, $"{view}: the core's parts in order");
                at = found + piece.Length;
            }
            foreach (var (_, slot) in StarterWorkspace.Slots) Assert.DoesNotContain(slot, html);
            own[view] = Starter(view + ".html");
        }
        // Each view's picture is on its own page only.
        var pictures = new Dictionary<string, string> { ["agents"] = "id=\"map\"", ["tower"] = "id=\"twRoot\"", ["planets"] = "id=\"plRoot\"" };
        foreach (var view in StarterWorkspace.TeamViews)
            foreach (var (of, picture) in pictures)
                Assert.Equal(of == view, StarterWorkspace.Draft(view).Html.Contains(picture));
        // A view is one style, its picture and one script, and nothing else; the core holds each slot once.
        Assert.Throws<ConfigException>(() => StarterWorkspace.Compose(core, "<style></style><style></style><p>x</p><script></script>"));
        Assert.Throws<ConfigException>(() => StarterWorkspace.Compose(core, "<p>before</p><style></style><script></script>"));
        Assert.Throws<ConfigException>(() => StarterWorkspace.Compose(core + "\n/* view script */\n", own["tower"]));
        Assert.Equal("a\nS\nb\nP\nc\nJ", StarterWorkspace.Compose("a\n  /* view style */\nb\n<!-- view picture -->\nc\n    /* view script */", "<style>\nS\n</style>\nP\n<script>\nJ\n</script>\n"));
    }

    // Include the marker and shared styles in each saved page's size. The mobile budgets for Sky,
    // Tower and Planets cover their complete installed pages.
    [Fact] public void Each_view_as_saved_stays_well_under_the_page_bound()
    {
        TestSettings.Use();
        foreach (var view in StarterWorkspace.TeamViews)
        {
            var saved = StarterWorkspace.Draft(view).Html.Length;
            var bound = view == "planets" ? 400_000 : 280_000;
            Assert.True(saved <= bound, $"Agent Team's {view} as saved is {saved:N0} characters; keep it at or under {bound:N0} (the bound is {DashboardDraft.MaxHtml:N0}).");
            if (view == "agents")
                Assert.True(saved < 254_872, $"Agent Team's Sky as saved is {saved:N0} characters, not smaller than version 16's one page (254,872).");
        }
    }
}
