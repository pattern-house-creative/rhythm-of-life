using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Connectors;
using Knowledge.Relationships;

namespace Knowledge.Tests;

// The Releases view's data and its one write (docs/dev/agent-team.md, The Releases view): each project's
// releases in the projects feed, read as the reader reads each memory and never another project's; and Package these, which
// files one release ticket for a target's waiting tickets, linking each, and files nothing while that one is open. Every
// project, ticket, version and commit is made up.
public sealed partial class AgentTeamDatabaseTests
{
    // A Household project of its own, shown on Projects, so no other test's tickets are in it.
    async Task<(Guid Id, string Slug)> ReleaseProject(string name)
    {
        var (id, slug) = (Guid.NewGuid(), $"rel-{name}-{Guid.NewGuid().ToString("N")[..6]}");
        await Scoped.Execute(fixture.Source, "INSERT INTO memory_projects(id,subject_id,slug,name,show_in_projects) VALUES(@i,'household',@s,@n,true)",
            ("i", id), ("s", slug), ("n", "DEMO " + name));
        return (id, slug);
    }

    async Task<Guid> ReleaseTicket(Stack s, string slug, string words, string[] tags, string state = "backlog") =>
        (await new MemoryStore(fixture.Source).CreateWork(s.House, new(words, Tags: tags, Project: slug), "task", state, null, null, MemoryLogins.Mcp, default)).Write.Id;

    async Task Shipped(Stack s, Guid release, string summary, params Guid[] tickets)
    {
        foreach (var t in tickets)
            await Scoped.Execute(fixture.Source, "SELECT link_memories(@p,@r,@t,'drawn_from',NULL,'mcp',NULL,false)", ("p", s.House), ("r", release), ("t", t));
        await new MemoryStore(fixture.Source).UpdateWork(s.House, release, null, "done", null, false, summary,
            Convert.ToInt32(await Scoped.Scalar(fixture.Source, "SELECT revision FROM memories WHERE id=@i", ("i", release))), MemoryLogins.Mcp, default);
    }

    // A lead's verified report of a ticket, with its launcher-apk evidence.
    async Task VerifiedApk(Stack s, Guid ticket, string evidence) => await Scoped.Execute(fixture.Source, """
        INSERT INTO work_receipts(report,ticket,kind,outcome,detail,revision,principal_id,channel,source)
        VALUES(gen_random_uuid(),@t,'receipt','DEMO verified',jsonb_build_object('kind','verified','criterion','DEMO criterion','evidence','DEMO evidence',
          'checks',jsonb_build_object('private-main','DEMO merged','launcher-apk',@e::text)),1,@p,'mcp','agent')
        """, ("t", ticket), ("e", evidence), ("p", s.House));

    static JsonObject? Releases(JsonObject portfolio, Guid project) =>
        portfolio["projects"]!.AsArray().Single(p => p!["id"]!.ToJsonString() == $"\"{project:D}\"")!["releases"]?.AsObject();
    static JsonObject TargetOf(JsonObject releases, string key) => releases["targets"]!.AsArray().Single(t => (string?)t!["key"] == key)!.AsObject();
    static string[] Ids(JsonNode? list) => [.. list!.AsArray().Select(t => (string)t!["id"]!)];

    [PostgresFact] public async Task Releases_EachProjectsOwn_VersionsQueuesAndLauncherBuilds_AsTheReaderReads()
    {
        await Clean();
        var s = await Start(new FakeT3());
        var (garden, gardenSlug) = await ReleaseProject("garden");
        var (shed, shedSlug) = await ReleaseProject("shed");
        var (pond, _) = await ReleaseProject("pond");

        // The garden: a version that went out with its record and two tickets, an older one with only its Done summary, one
        // release being packaged, a ticket waiting and a cancelled one that no longer waits.
        var weed = await ReleaseTicket(s, gardenSlug, "DEMO Weed the beds", ["public-release-shipped"], "review");
        var water = await ReleaseTicket(s, gardenSlug, "DEMO Water the beds", ["public-release-shipped"], "review");
        var older = await ReleaseTicket(s, gardenSlug, "DEMO garden release v0.2.0", ["release", "public-release"]);
        await Shipped(s, older, "Shipped the first DEMO garden alpha.");
        var alpha = await ReleaseTicket(s, gardenSlug, """
            DEMO garden release
            Version: v0.3.0-alpha.2
            Released: 2026-11-30
            Commit: 1a2b3c4d
            Tag: v0.3.0-alpha.2
            CI run: https://example.invalid/demo/runs/42
            Notes: The beds are weeded in order.
            Verification: the DEMO release workflow passed on the tag
            """, ["release", "public-release"]);
        await Shipped(s, alpha, "Shipped the DEMO garden alpha.", weed, water);
        var packaging = await ReleaseTicket(s, gardenSlug, "DEMO garden release being packaged", ["release", "public-release"]);
        var prune = await ReleaseTicket(s, gardenSlug, "DEMO Prune the roses", ["public-release-ready"], "ready");
        var dropped = await ReleaseTicket(s, gardenSlug, "DEMO Paint the gnome", ["public-release-ready"], "ready");
        await new MemoryStore(fixture.Source).UpdateWork(s.House, dropped, null, "cancelled", null, false, "Dropped from the DEMO release.",
            Convert.ToInt32(await Scoped.Scalar(fixture.Source, "SELECT revision FROM memories WHERE id=@i", ("i", dropped))), MemoryLogins.Mcp, default);
        // Its launcher: a ticket naming launcher-apk among its completion checks, two verified builds of one version and one
        // of the next, and evidence that starts with no version (an older report), which names none.
        var swipe = await ReleaseTicket(s, gardenSlug, "DEMO Launcher swipe\nCompletion checks v1: private-main, launcher-apk", [], "review");
        var tap = await ReleaseTicket(s, gardenSlug, "DEMO Launcher tap", [], "review");
        await VerifiedApk(s, swipe, "0.1.27 (code 28) built and installed on the DEMO phone");
        await VerifiedApk(s, tap, "0.1.27 (code 28) installed again on the DEMO phone");
        await VerifiedApk(s, tap, "0.1.28/code 29, signed and installed");
        await VerifiedApk(s, tap, "built and installed on the DEMO phone");
        // A Play build of the garden, recorded in its summary only.
        var play = await ReleaseTicket(s, gardenSlug, "DEMO garden Play build", ["release", "google-play"]);
        await Shipped(s, play, "Uploaded 0.22.1/code35 to internal testing.");
        // The shed's own, never in the garden's.
        var paint = await ReleaseTicket(s, shedSlug, "DEMO Paint the shed", ["public-release-ready"], "ready");
        var shedRelease = await ReleaseTicket(s, shedSlug, "DEMO shed release\nVersion: 9.9.9", ["release", "public-release"]);
        await Shipped(s, shedRelease, "Shipped the DEMO shed.", paint);

        var portfolio = await Portfolio(s, null);
        var mine = Releases(portfolio, garden)!;
        Assert.Equal(["public-github", "launcher-apk", "play-store"], mine["targets"]!.AsArray().Select(t => (string)t!["key"]!));
        var github = TargetOf(mine, "public-github");
        Assert.Equal(("Public GitHub", "public-release-ready", "public-release-shipped"), ((string?)github["name"], (string?)github["queue"], (string?)github["shipped"]));
        Assert.Equal([prune.ToString("D")], Ids(github["waiting"]));
        Assert.Equal([packaging.ToString("D")], Ids(github["packaging"]));
        Assert.False((bool)github["packaging"]![0]!["approved"]!);
        var versions = github["versions"]!.AsArray();
        Assert.Equal([alpha.ToString("D"), older.ToString("D")], Ids(versions));
        var v = versions[0]!;
        Assert.Equal(("0.3.0-alpha.2", "2026-11-30", "1a2b3c4d", "v0.3.0-alpha.2", "https://example.invalid/demo/runs/42"),
            ((string?)v["version"], (string?)v["released"], (string?)v["commit"], (string?)v["tag"], (string?)v["ci"]));
        Assert.Equal(["The beds are weeded in order."], v["notes"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(("the DEMO release workflow passed on the tag", "Shipped the DEMO garden alpha.", "DEMO garden release"),
            ((string?)v["verification"], (string?)v["summary"], (string?)v["title"]));
        Assert.Equal([weed.ToString("D"), water.ToString("D")], Ids(v["tickets"]));
        // The older one: its version from its title, no record, and its tickets not recorded (null).
        Assert.Equal(("0.2.0", (string?)null, "Shipped the first DEMO garden alpha."), ((string?)versions[1]!["version"], (string?)versions[1]!["commit"], (string?)versions[1]!["summary"]));
        Assert.Null(versions[1]!["tickets"]);
        Assert.Empty(versions[1]!["notes"]!.AsArray());

        // The launcher's builds: one version per number, the newest first, with every ticket that shipped in it.
        var apk = TargetOf(mine, "launcher-apk");
        Assert.Null(apk["waiting"]);
        Assert.Empty(apk["packaging"]!.AsArray());
        var builds = apk["versions"]!.AsArray();
        Assert.Equal(["0.1.28", "0.1.27"], builds.Select(b => (string)b!["version"]!));
        Assert.Equal((29, 28), ((int)builds[0]!["code"]!, (int)builds[1]!["code"]!));
        Assert.Equal([swipe.ToString("D"), tap.ToString("D")], Ids(builds[1]!["tickets"]));
        Assert.Equal([tap.ToString("D")], Ids(builds[0]!["tickets"]));
        Assert.StartsWith("0.1.28/code 29", (string?)builds[0]!["verification"]);
        Assert.Null(builds[0]!["id"]);
        // The Play Store: no queue, its build from its summary.
        var store = TargetOf(mine, "play-store");
        Assert.Null(store["waiting"]);
        Assert.Equal(("0.22.1", 35), ((string?)store["versions"]![0]!["version"], (int)store["versions"]![0]!["code"]!));

        // The shed's are its own; the pond has none.
        var theirs = Releases(portfolio, shed)!;
        Assert.Equal(["public-github"], theirs["targets"]!.AsArray().Select(t => (string)t!["key"]!));
        Assert.Equal([paint.ToString("D")], Ids(TargetOf(theirs, "public-github")["waiting"]));
        Assert.Equal([shedRelease.ToString("D")], Ids(TargetOf(theirs, "public-github")["versions"]));
        Assert.Empty(Releases(portfolio, pond)!["targets"]!.AsArray());
        Assert.DoesNotContain(paint.ToString("D"), mine.ToJsonString());
        Assert.DoesNotContain(shedRelease.ToString("D"), mine.ToJsonString());

        // Nothing the reader may not read: a login that reads none of the household's memories (a legacy login with no grant)
        // gets no target of the garden's, even asked for it by id, and the feed lists none of its projects. A Private memory
        // never sits in a Household project and never links to one (a link joins two memories of one scope), so the
        // household's releases can hold only what the read predicate decides.
        var stranger = await Scoped.Principal(fixture.Source, $"rel-legacy-{Guid.NewGuid().ToString("N")[..6]}", "legacy");
        var asked = await new MemoryStore(fixture.Source).Releases(stranger, [garden, shed], default);
        Assert.All(asked.Values, r => Assert.Empty(r["targets"]!.AsArray()));
        var theirsRead = (await new DashboardFeeds(s.Db, s.Map, s.Registry, MemoryToolSettings.With("tools: on, work: on"))
            .Read(stranger, [new("portfolio", "projects", null!)], false, default))["feeds"]!["portfolio"]!.ToJsonString();
        Assert.DoesNotContain(garden.ToString("D"), theirsRead);
        Assert.DoesNotContain(alpha.ToString("D"), theirsRead);

        // A fault reading releases leaves them out of every project; the projects are still listed.
        DashboardFeeds.StandInFault.Value = "releases";
        try
        {
            var faulted = await Portfolio(s, null);
            Assert.Equal("ok", (string?)faulted["status"]);
            Assert.Contains(faulted["projects"]!.AsArray(), p => p!["id"]!.ToJsonString() == $"\"{garden:D}\"");
            Assert.All(faulted["projects"]!.AsArray(), p => Assert.False(p!.AsObject().ContainsKey("releases")));
        }
        finally { DashboardFeeds.StandInFault.Value = null; }
    }

    [PostgresFact] public async Task Releases_PackageThese_FilesOneReleaseTicket_LinkingWhatWaits_AndASecondPressFilesNothing()
    {
        await Clean();
        var s = await Start(new FakeT3());
        var (garden, gardenSlug) = await ReleaseProject("orchard");
        var (pond, _) = await ReleaseProject("well");
        var pick = await ReleaseTicket(s, gardenSlug, "DEMO Pick the apples", ["public-release-ready"], "ready");
        var press = await ReleaseTicket(s, gardenSlug, "DEMO Press the cider", ["public-release-ready"], "review");
        var draft = new DashboardDraft("Projects", "", "<p>Projects</p>", [new("portfolio", "projects", null!)], "First version.",
            [new("setDispatch", "log", Log: "t3-work-dispatch", Subject: "household"), new("package", "team", Verb: "package")]);
        Assert.Null(draft.Problem());
        var (id, version) = await s.Dashboards.Save(s.House, null, null, draft, [], "First version.", default);
        await s.Dashboards.AllowEdits(s.App, id, version, true, default);
        var page = (id, version);
        object Change(Guid project, string target, params Guid[] tickets) =>
            new { project = project.ToString("D"), target, tickets = tickets.Select(t => t.ToString("D")).ToArray(), request = Guid.NewGuid().ToString("D") };
        var memories = new MemoryStore(fixture.Source);
        async Task<long> Filed() => await Count("SELECT count(*) FROM memories WHERE project_id=@p AND tags @> ARRAY['release','public-release']", ("p", garden));

        // Only a person on the app presses it; only for a target with a queue, a project where something waits, and the
        // tickets the page showed.
        Assert.Equal("A person presses Package these, on Projects in the app.",
            (await Assert.ThrowsAsync<MemoryRefused>(() => memories.Package(s.House, garden, "public-github", [pick, press], Guid.NewGuid(), default))).Message);
        Assert.Contains("target is public-github", await Refused(s, page, "package", Change(garden, "launcher-apk", pick)));
        Assert.Equal("Nothing waits to go out to Public GitHub in this project, so nothing was filed.", await Refused(s, page, "package", Change(pond, "public-github", pick)));
        Assert.StartsWith("The tickets waiting for Public GitHub changed since this page read them", await Refused(s, page, "package", Change(garden, "public-github", pick)));
        Assert.Contains("tickets is the list", await Refused(s, page, "package", Change(garden, "public-github")));
        Assert.Equal(0L, await Filed());

        var filed = await Act(s, page, "package", Change(garden, "public-github", pick, press));
        Assert.Equal(("confirmed", "Filed Release: Public GitHub, 2 tickets waiting to go out."), ((string?)filed["state"], (string?)filed["summary"]));
        Assert.Equal((true, false, 2, gardenSlug), ((bool)filed["filed"]!, (bool)filed["approved"]!, (int)filed["tickets"]!, (string?)filed["project"]));
        var release = Guid.Parse((string)filed["work"]!);
        var got = (await memories.Get(s.App, release, default))!;
        Assert.Equal(("backlog", "shared"), (got.Work!.State, got.Scope));
        Assert.Equal(["public-release", "release"], got.Tags.Order(StringComparer.Ordinal));
        Assert.Contains("Publishing waits for the owner's explicit approval, asked under Needs you", got.Content);
        Assert.Equal(2L, await Count("SELECT count(*) FROM made_links WHERE source_id=@r AND target_id=ANY(@t) AND type='drawn_from' AND lifecycle='active'",
            ("r", release), ("t", new[] { pick, press })));
        Assert.Equal(1L, await Filed());

        // A second press, while it is open, files nothing and names it.
        var again = await Act(s, page, "package", Change(garden, "public-github", pick, press));
        Assert.Equal(("unchanged", "Nothing new was filed: Release: Public GitHub, 2 tickets waiting to go out is still open."),
            ((string?)again["state"], (string?)again["summary"]));
        Assert.Equal(((string?)release.ToString("D"), false), ((string?)again["work"], (bool)again["filed"]!));
        Assert.Equal(1L, await Filed());

        // The feed shows it being packaged, not approved yet: the page's Good to go is what approves it.
        var github = TargetOf(Releases(await Portfolio(s, page.id), garden)!, "public-github");
        Assert.Equal([release.ToString("D")], Ids(github["packaging"]));
        Assert.False((bool)github["packaging"]![0]!["approved"]!);
        Assert.Equal([pick.ToString("D"), press.ToString("D")], Ids(github["waiting"]));
    }
}
