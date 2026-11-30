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
        var agents = await Find("Agents");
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
        // The packaged Agent Team over an existing Agents dashboard: a new version with the same id and title, once.
        var before = (int)(await List()).Single(b => (string?)b!["id"] == agents.ToString())!["version"]!;
        await StarterWorkspace.Install(source, config, "agents", agents.ToString(), TextWriter.Null, default);
        await StarterWorkspace.Install(source, config, "agents", agents.ToString(), TextWriter.Null, default);
        var after = (await List()).Single(b => (string?)b!["id"] == agents.ToString())!;
        Assert.Equal((before + 1, "Agents"), ((int)after["version"]!, (string?)after["title"]));
        await Assert.ThrowsAsync<ArgumentException>(() => StarterWorkspace.Install(source, config, "agents", Guid.NewGuid().ToString(), TextWriter.Null, default));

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

// The packaged starter pages as the starter saves them: Agents opts into its own launcher preview, whose marker the
// launcher reads only at the very start of the page, so it leads, before the shared style; no other page carries it.
[Collection(SharedStateCollection.Name)]
public class StarterPageTests
{
    const string Marker = "<meta name=\"rhythm-launcher-preview\" content=\"1\">";

    [Fact] public void Groceries_names_the_edit_controls_and_no_starter_points_below_the_dashboard()
    {
        TestSettings.Use();
        Assert.Contains("open Dashboard settings and turn on Allow edits", StarterWorkspace.Draft("groceries").Html);
        foreach (var page in new[] { "agents", "projects", "groceries" })
            Assert.DoesNotContain("Allow edits below the dashboard", StarterWorkspace.Draft(page).Html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] public void Agents_leads_with_its_launcher_preview_marker_and_the_others_have_none()
    {
        TestSettings.Use();
        var agents = StarterWorkspace.Draft("agents").Html;
        Assert.StartsWith(Marker, agents);
        Assert.Equal(1, agents.Split(Marker).Length - 1);
        Assert.Contains("<style>", agents[Marker.Length..][..200]);
        foreach (var other in new[] { "projects", "groceries" })
            Assert.DoesNotContain("rhythm-launcher-preview", StarterWorkspace.Draft(other).Html);
        Assert.Equal((16, 5), (StarterWorkspace.AgentsVersion, StarterWorkspace.ProjectsVersion));
    }

    // The saved page has room to spare under the engine's bound on a page (Dashboards.MaxHtml): Agent Team with its Tower tab
    // stays at or under 280,000 characters, the marker and the shared style included.
    [Fact] public void Agents_as_saved_stays_well_under_the_page_bound()
    {
        TestSettings.Use();
        var saved = StarterWorkspace.Draft("agents").Html.Length;
        Assert.True(saved <= 280_000, $"Agent Team as saved is {saved:N0} characters; keep it at or under 280,000 (the bound is {DashboardDraft.MaxHtml:N0}).");
    }
}
