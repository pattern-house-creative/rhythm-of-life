using System.Text.Json.Nodes;
using Knowledge.Connectors;
using Npgsql;

namespace Knowledge.Tests;

// Migration 109's page path of dispatch_set_rules and dispatch_page_allowed, branch by branch with memory scopes off
// and on, and the `by` of each rules event; and the rule that a page changes the rules
// only of a project its own T3 dispatches, while the operator's path stays as 106 has it. Every project, T3 and login is
// made up.
public sealed partial class DispatchTests
{
    // dispatch_set_rules as a login calls it: "ok" and the rules event's `by`, or the SQLSTATE and the words.
    async Task<(string State, string Words)> SetRules(Guid principal, Guid connection, Guid project, bool? ship = null, string[]? auto = null, string? lead = null,
        string? mode = null)
    {
        try
        {
            await MemoryRows.Run(fixture.Source, "SELECT dispatch_set_rules(@p,@c,@project,@ship::boolean,@auto::text[],@lead::text,@mode::text)", ("p", principal),
                ("c", connection), ("project", project), ("ship", ship), ("auto", auto), ("lead", lead), ("mode", mode));
            return ("ok", (string)(await MemoryRows.Scalar(fixture.Source, "SELECT detail->>'by' FROM dispatch_log WHERE event='rules' ORDER BY id DESC LIMIT 1"))!);
        }
        catch (PostgresException e) { return (e.SqlState, e.MessageText); }
    }

    async Task<string?> PageAllowed(Guid principal, Guid connection) =>
        (string?)await MemoryRows.Scalar(fixture.Source, "SELECT dispatch_page_allowed(@p,@c)", ("p", principal), ("c", connection));

    async Task<Guid> ProjectId(string slug) =>
        (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT id FROM memory_projects WHERE slug=@s AND subject_id='household'", ("s", slug)))!;

    const string NotAvailable = "Changing dispatch settings is not available to this login";
    const string PageOff = "Changing these from a page is off for this T3. On the engine's host: rhythm dispatch configure --page-settings on";
    const string NotAdmin = "Only a Family admin changes these here (the operator makes one with rhythm family admin <id>)";
    const string OnTheHost = "Auto-approval and the permission mode are set on the engine's host: rhythm dispatch rules <project>";
    const string AnotherT3 = "Another T3 dispatches this project: change its rules from a page on that T3, or on the engine's host with rhythm dispatch rules <project> --connection <id>";
    const string KeptHere = "Another T3 dispatches this project now, but this T3 keeps its rules, which dispatch still applies: change them on the engine's host with rhythm dispatch rules <project> --connection <id>";
    const string NoT3 = "No T3 dispatches this project yet, so a page does not change its rules: map it to a T3 project, or set them on the engine's host with rhythm dispatch rules <project>";

    [PostgresFact] public async Task PagePath_EveryBranch_WithScopesOffAndOn()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Dispatching(s, t3);
        await Work(s, "Rake the leaves.");
        var project = await ProjectId(Demo);
        var system = await Scoped.Principal(fixture.Source, "finish-system-" + Guid.NewGuid().ToString("N")[..6], "system");
        var disabled = await Scoped.Principal(fixture.Source, "finish-off-" + Guid.NewGuid().ToString("N")[..6], "app", "sam");
        await MemoryRows.Run(fixture.Source, "UPDATE principals SET enabled=false WHERE id=@p", ("p", disabled));
        var op = await Operator();

        // A harness, a system login that is not the operator, and a disabled login: not available, from both.
        foreach (var p in new[] { s.House, system, disabled })
        {
            Assert.Equal(NotAvailable, await PageAllowed(p, c.Id));
            Assert.Equal(("42501", NotAvailable), await SetRules(p, c.Id, project, ship: true));
        }
        // A T3 with no dispatch settings.
        Assert.Equal("Dispatch is not configured for this T3: rhythm dispatch configure --connection <id> sets it up", await PageAllowed(s.App, Guid.NewGuid()));
        // Page settings off: the app login gets the off sentence; auto-approval or the permission mode, in any form, the
        // host sentence, before it.
        Assert.Equal(PageOff, await PageAllowed(s.App, c.Id));
        Assert.Equal(("42501", PageOff), await SetRules(s.App, c.Id, project, ship: true));
        foreach (var (auto, mode) in new (string[]?, string?)[] { (["task"], null), ([], null), (null, "auto"), (null, "") })
            Assert.Equal(("42501", OnTheHost), await SetRules(s.App, c.Id, project, auto: auto, mode: mode));
        // On: the app login (scopes off) changes the ship rule and the lead pin, and only those; the event says page.
        await PageSettings(s, c, true);
        Assert.Null(await PageAllowed(s.App, c.Id));
        Assert.Equal(("ok", "page"), await SetRules(s.App, c.Id, project, ship: true));
        Assert.Equal(("ok", "page"), await SetRules(s.App, c.Id, project, lead: "model:alpha"));
        Assert.Equal(("42501", OnTheHost), await SetRules(s.App, c.Id, project, auto: ["bug"]));
        // The operator's path as 106 has it: every rule, the event says operator.
        Assert.Equal(("ok", "operator"), await SetRules(op, c.Id, project, auto: ["task", "bug"], mode: "auto"));
        Assert.Equal(("ok", "operator"), await SetRules(op, c.Id, project, ship: false, lead: ""));
        // Scopes on: a member and the shared app login get the admin sentence; a Family admin may.
        await Scoped.Mode(fixture.Source, "on");
        try
        {
            await Scoped.Members(fixture.Source, "alex", "sam");
            await MemoryRows.Run(fixture.Source, "UPDATE memberships SET role=CASE WHEN person_id='alex' THEN 'admin' ELSE 'member' END WHERE person_id IN ('alex','sam')");
            var sam = await Scoped.Principal(fixture.Source, "finish-sam-" + Guid.NewGuid().ToString("N")[..6], "app", "sam");
            var alex = await Scoped.Principal(fixture.Source, "finish-alex-" + Guid.NewGuid().ToString("N")[..6], "app", "alex");
            foreach (var p in new[] { sam, s.App })
            {
                Assert.Equal(NotAdmin, await PageAllowed(p, c.Id));
                Assert.Equal(("42501", NotAdmin), await SetRules(p, c.Id, project, ship: true));
            }
            Assert.Null(await PageAllowed(alex, c.Id));
            Assert.Equal(("ok", "page"), await SetRules(alex, c.Id, project, ship: true));
            Assert.Equal(("42501", OnTheHost), await SetRules(alex, c.Id, project, mode: "auto"));
            Assert.Equal(("ok", "operator"), await SetRules(op, c.Id, project, ship: false));
        }
        finally { await Scoped.Mode(fixture.Source, "off"); }
    }

    // With two T3s, a page on one never sets the rules of a project the other dispatches (where page settings may be
    // off), nor of a project no T3 dispatches yet; both feeds say why, so the control is not drawn; the operator's path
    // is unchanged for the same project.
    [PostgresFact] public async Task Rules_APageChangesOnlyTheProjectsItsOwnT3Dispatches()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (x, _) = await Dispatching(s, t3);
        await PageSettings(s, x, true);
        await Work(s, "Rake the leaves.");
        await Work(s, "Prune the roses.", Other);
        var other = await ProjectId(Other);
        // Both on Projects, so the team feed lists them.
        await MemoryRows.Run(fixture.Source, "UPDATE memory_projects SET show_in_projects=true WHERE slug IN (@d,@o)", ("d", Demo), ("o", Other));
        // A second T3 dispatches the other project, page settings off there (as on every T3 until its operator turns them on).
        var y = Guid.NewGuid();
        await MemoryRows.Run(fixture.Source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,account,credential_ref,managed_by,mode,health_state,settings,projects)
              VALUES(@y,'t3','runtime','household','DEMO second T3','env-demo-second','connection:'||@y::text,'rhythm','operate','ok',
                jsonb_build_object('address','https://t3-second.example.invalid/mcp','access','operate','signIn',1,'projects',jsonb_build_object('proj-second',jsonb_build_object('collection',@o::text))),
                ARRAY[@o::text]);
            INSERT INTO dispatch_settings(connection_id,mode) VALUES(@y,'on');
            """, ("y", y), ("o", Other));
        Assert.Equal(y, await MemoryRows.Scalar(fixture.Source, "SELECT dispatch_connection_of(@p)", ("p", other)));
        Assert.Equal(PageOff, await PageAllowed(s.App, y));
        // A page on the first T3, where page settings are on: refused, and nothing is written.
        var rules = await Count("SELECT count(*) FROM dispatch_log WHERE event='rules'");
        Assert.Equal(("42501", AnotherT3), await SetRules(s.App, x.Id, other, ship: true, lead: "model:alpha"));
        Assert.Equal(rules, await Count("SELECT count(*) FROM dispatch_log WHERE event='rules'"));
        Assert.Null(await MemoryRows.Scalar(fixture.Source, "SELECT dispatch_rule(@p,'ship')", ("p", other)));
        // The operator's path for the same project, as 106 has it.
        Assert.Equal(("ok", "operator"), await SetRules(await Operator(), x.Id, other, ship: true));
        // Now the first T3 keeps rules for a project the second dispatches: dispatch applies them from here, and only the
        // operator can change them, which both feeds (team projects[].rules, and the projects feed, which adds them the same
        // way) and the page's write say in those words.
        Assert.Equal("true", (string?)(await MemoryRows.Scalar(fixture.Source, "SELECT dispatch_rule(@p,'ship')::text", ("p", other))));
        var team = (await TeamFeed(s))["projects"]!.AsArray().Single(p => (string?)p!["slug"] == Other)!["rules"]!;
        Assert.Equal((false, KeptHere, true), ((bool)team["editable"]!["ok"]!, (string?)team["editable"]!["reason"], (bool)team["ship"]!));
        var portfolio = new JsonArray(new JsonObject { ["slug"] = Other }, new JsonObject { ["slug"] = Demo });
        await Team(s).AddRules(portfolio, s.App, null, default);
        Assert.Equal((false, KeptHere), ((bool)portfolio[0]!["rules"]!["editable"]!["ok"]!, (string?)portfolio[0]!["rules"]!["editable"]!["reason"]));
        Assert.True((bool)portfolio[1]!["rules"]!["editable"]!["ok"]!);
        // The page's own write, as Agent Team sends it: the same words; and a page on the T3 that dispatches it is refused,
        // as the rules are kept with the first.
        Assert.Equal(KeptHere, await TeamRefused(s, "rules", new { project = Other, ship = false }));
        Assert.Equal(("22023", "This project's rules are kept with another T3: change them there"), await SetRules(await Operator(), y, other, ship: false));
        // Its own project is changed from the page as before.
        Assert.Equal("confirmed", (string?)(await TeamWrite(s, "rules", new { project = Demo, ship = true }))["state"]);

        // A project no T3 dispatches (with one T3 left): its rules are the host's only, and the feeds say so.
        await MemoryRows.Run(fixture.Source, "DELETE FROM dispatch_settings WHERE connection_id=@y; DELETE FROM connector_connections WHERE id=@y", ("y", y));
        await Work(s, "Mend the shed.", "agent-loose");
        var loose = await ProjectId("agent-loose");
        Assert.Null(await MemoryRows.Scalar(fixture.Source, "SELECT dispatch_connection_of(@p)", ("p", loose)));
        Assert.Equal(("42501", NoT3), await SetRules(s.App, x.Id, loose, ship: true));
        var looseRules = new JsonArray(new JsonObject { ["slug"] = "agent-loose" });
        await Team(s).AddRules(looseRules, s.App, null, default);
        Assert.Equal((false, NoT3), ((bool)looseRules[0]!["rules"]!["editable"]!["ok"]!, (string?)looseRules[0]!["rules"]!["editable"]!["reason"]));
        Assert.Equal(("ok", "operator"), await SetRules(await Operator(), x.Id, loose, ship: true));
    }

    // A project dispatch works now that is not shown on Projects is in the team feed's projects too, by its slug, with its
    // rules: so its view on Agent Team draws the ship switch rather than "No rules".
    [PostgresFact] public async Task Rules_AProjectDispatchWorks_NotShownOnProjects_HasItsRulesInTheTeamFeed()
    {
        var (s, _, _, _, _, _) = await ThreeLeads();
        await MemoryRows.Run(fixture.Source, "UPDATE memory_projects SET show_in_projects=false WHERE slug=@d", ("d", Demo));
        var team = await TeamFeed(s);
        Assert.Contains(team["leadership"]!.AsArray(), l => (string?)l!["project"] == Demo);
        var project = team["projects"]!.AsArray().Single(p => (string?)p!["slug"] == Demo)!;
        Assert.Equal(Demo, (string?)project["name"]);
        var rules = project["rules"]!;
        Assert.False((bool)rules["ship"]!);
        Assert.NotNull(rules["editable"]);
    }
}
