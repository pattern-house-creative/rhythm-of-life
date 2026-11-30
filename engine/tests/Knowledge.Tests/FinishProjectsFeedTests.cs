using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Connectors;
using Knowledge.Relationships;

namespace Knowledge.Tests;

// The projects feed of version 2 (docs/dev/agent-team.md and work-layer.md, Approvals): whether Good to go works on the
// dashboard being read, with each reason word for word, and each project's dispatch rules. Every project and dashboard is
// made up.
public sealed partial class AgentTeamDatabaseTests
{
    // A Projects page: the projects feed, the work feed, and its Good to go log write.
    async Task<Guid> ProjectsPage(Stack s, string write = "setDispatch")
    {
        var draft = new DashboardDraft("Projects", "", "<p>Projects</p>", [new("portfolio", "projects", null!)], "First version.",
            [new(write, "log", Log: "t3-work-dispatch", Subject: "household")]);
        Assert.Null(draft.Problem());
        return (await s.Dashboards.Save(s.House, null, null, draft, [], "First version.", default)).Item1;
    }

    async Task<JsonObject> Portfolio(Stack s, Guid? dashboard) =>
        (await new DashboardFeeds(s.Db, s.Map, s.Registry, MemoryToolSettings.With("tools: on, work: on"))
            .Read(s.App, [new("portfolio", "projects", null!)], false, default, dashboard))["feeds"]!["portfolio"]!.AsObject();

    [PostgresFact] public async Task Projects_GoodToGo_ReasonsWordForWord()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var page = await ProjectsPage(s);
        string? Reason(JsonObject feed) => (string?)feed["goodToGo"]!["reason"];
        Assert.Equal("Dispatch isn't set up on this install, so Good to go isn't offered. Cards show where each ticket stands.", Reason(await Portfolio(s, page)));
        var c = await Connect(s, t3);
        await Dispatching(c);
        Assert.Equal($"Good to go works on the Projects board dispatch uses, and this page is not it. On the engine's host: rhythm dispatch configure --board {page:D}",
            Reason(await Portfolio(s, page)));
        await Scoped.Execute(fixture.Source, "UPDATE dispatch_settings SET board=@b,grant_writes=ARRAY['handoffDispatch']", ("b", page));
        Assert.Equal("This page's Good to go write is not one dispatch takes: rhythm dispatch configure --writes setDispatch", Reason(await Portfolio(s, page)));
        Assert.Equal("A preview: Good to go works on the saved page.", Reason(await Portfolio(s, null)));
        // A page with no Good to go write at all names none.
        var bare = (await s.Dashboards.Save(s.House, null, null, new DashboardDraft("Projects", "", "<p>Projects</p>", [new("portfolio", "projects", null!)], "First version."),
            [], "First version.", default)).Item1;
        await Scoped.Execute(fixture.Source, "UPDATE dispatch_settings SET board=@b", ("b", bare));
        Assert.Equal("This page's Good to go write is not one dispatch takes: rhythm dispatch configure --writes <its name>", Reason(await Portfolio(s, bare)));
    }

    [PostgresFact] public async Task Projects_GoodToGo_OkOnlyOnTheBoardWithItsWrite()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        await Dispatching(c);
        var (board, other) = (await ProjectsPage(s), await ProjectsPage(s));
        await Scoped.Execute(fixture.Source, "UPDATE dispatch_settings SET board=@b", ("b", board));
        var ok = (await Portfolio(s, board))["goodToGo"]!;
        Assert.Equal((true, (string?)null, "setDispatch"), ((bool)ok["ok"]!, (string?)ok["reason"], (string?)ok["write"]));
        Assert.Equal(await Scoped.Scalar(fixture.Source, "SELECT install_today()::text"), (string?)ok["today"]);
        Assert.False((bool)(await Portfolio(s, other))["goodToGo"]!["ok"]!);
    }

    [PostgresFact] public async Task Projects_Rules_InTheFeed()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        await Work(s, "a ticket of the demo project", "ready");
        await Dispatching(c);
        await Scoped.Execute(fixture.Source, """
            UPDATE memory_projects SET show_in_projects=true WHERE slug='agent-demo';
            UPDATE dispatch_settings SET project_rules=(SELECT jsonb_build_object(p.id::text,'{"ship":true,"autoApprove":["bug"],"lead":"model:acct-a","mode":"auto"}'::jsonb)
              FROM memory_projects p WHERE p.slug='agent-demo' AND p.subject_id='household')
            """);
        // The pool the engine keeps for this T3 (built from what it lists), whose targets a lead pin may name.
        await new ModelStore(fixture.Source).Pool(s.Runtime, c, default);
        var project = (await Portfolio(s, null))["projects"]!.AsArray().Single(p => (string?)p!["slug"] == "agent-demo")!;
        var rules = project["rules"]!;
        Assert.Equal((true, "model:acct-a", "auto"), ((bool)rules["ship"]!, (string?)rules["lead"], (string?)rules["mode"]));
        Assert.Equal(["bug"], rules["autoApprove"]!.AsArray().Select(t => (string)t!).ToArray());
        Assert.Equal((false, "Changing these from a page is off for this T3. On the engine's host: rhythm dispatch configure --page-settings on"),
            ((bool)rules["editable"]!["ok"]!, (string?)rules["editable"]!["reason"]));
        Assert.NotEmpty(rules["targets"]!.AsArray());
    }

    // A fault in the projects' rules, or in whether Good to go works here, leaves that member out: the projects are still
    // listed, and the page's work feed still lists its tickets.
    [PostgresFact] public async Task Projects_AFaultInRulesOrGoodToGo_LeavesTheProjectsAndTicketsListed()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        await Work(s, "a ticket of the demo project", "ready");
        await Dispatching(c);
        await Scoped.Execute(fixture.Source, "UPDATE memory_projects SET show_in_projects=true WHERE slug='agent-demo'");
        var page = await ProjectsPage(s);
        DashboardFeed[] feeds = [new("portfolio", "projects", null!),
            new("work", "memories", null!, Limit: 200, Where: JsonSerializer.Deserialize<MemoryWhere>("""{"work":true,"state":["ready","active","review"]}""", DashboardDraft.Json))];
        async Task<(JsonObject Portfolio, JsonObject Work)> Read(string? fault)
        {
            DashboardFeeds.StandInFault.Value = fault;
            try
            {
                var read = (await new DashboardFeeds(s.Db, s.Map, s.Registry, MemoryToolSettings.With("tools: on, work: on")).Read(s.App, feeds, false, default, page))["feeds"]!;
                return (read["portfolio"]!.AsObject(), read["work"]!.AsObject());
            }
            finally { DashboardFeeds.StandInFault.Value = null; }
        }
        void Listed(JsonObject portfolio, JsonObject work)
        {
            Assert.Equal("ok", (string?)portfolio["status"]);
            Assert.Contains(portfolio["projects"]!.AsArray(), p => (string?)p!["slug"] == "agent-demo");
            Assert.Equal("ok", (string?)work["status"]);
            Assert.NotEmpty(work["memories"]!.AsArray());
        }
        JsonNode Demo(JsonObject portfolio) => portfolio["projects"]!.AsArray().Single(p => (string?)p!["slug"] == "agent-demo")!;

        var (whole, tickets) = await Read(null);
        Listed(whole, tickets);
        Assert.NotNull(Demo(whole)["rules"]);
        Assert.NotNull(whole["goodToGo"]);

        var (noRules, ticketsWithoutRules) = await Read("rules");
        Listed(noRules, ticketsWithoutRules);
        Assert.All(noRules["projects"]!.AsArray(), p => Assert.Null(p!["rules"]));
        Assert.NotNull(noRules["goodToGo"]);

        var (noGo, ticketsWithoutGo) = await Read("goodToGo");
        Listed(noGo, ticketsWithoutGo);
        Assert.NotNull(Demo(noGo)["rules"]);
        Assert.False(noGo.ContainsKey("goodToGo"));
    }
}
