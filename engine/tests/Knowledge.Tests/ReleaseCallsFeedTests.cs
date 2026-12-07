using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// Public release calls in the Releases view (docs/dev/work-layer.md, Public release calls; migration 149):
// in a project that makes the calls, a ticket called ready waits in the Public GitHub queue once; one called private or
// pending never does, nor goes into Package these; and the release coordinator's own step (the release ticket's drawn_from
// links, then ready to shipped on each Done ticket) works as before, never stopped by the calls' gates. Every project,
// ticket and version is made up.
public sealed partial class AgentTeamDatabaseTests
{
    [PostgresFact] public async Task Releases_AReadyCallWaitsOnce_PrivateAndPendingNever_AndTheCoordinatorsShippedStepStillWorks()
    {
        await Clean();
        var s = await Start(new FakeT3());
        var (garden, slug) = await ReleaseProject("calls");
        var store = new MemoryStore(fixture.Source);
        var note = await store.Create(s.House, new("DEMO decisions of the garden.\nPublic release calls v1: on", Project: slug), MemoryLogins.Mcp, default);
        await Scoped.Execute(fixture.Source, "UPDATE memories SET status='canonical',capsule='project',capsule_slot='decisions' WHERE id=@i", ("i", note.Id));
        Assert.True((bool)(await Scoped.Scalar(fixture.Source, "SELECT release_calls_on(@p)", ("p", garden)))!);
        const string Code = "\nCompletion checks v1: private-main";
        async Task<int> Rev(Guid id) => Convert.ToInt32(await Scoped.Scalar(fixture.Source, "SELECT revision FROM memories WHERE id=@i", ("i", id)));
        async Task Done(Guid id, string summary) =>
            await store.UpdateWork(s.House, id, null, "done", null, false, summary, await Rev(id), MemoryLogins.Mcp, default);
        async Task Tag(Guid id, params string[] tags) => await store.Update(s.House, id, new MemoryChange(Tags: tags), await Rev(id), MemoryLogins.Mcp, default);
        async Task<string> State(Guid id) => (string)(await Scoped.Scalar(fixture.Source, "SELECT state FROM memory_work WHERE memory_id=@i", ("i", id)))!;

        var prune = await ReleaseTicket(s, slug, "DEMO Prune the roses" + Code, ["public-release-ready"], "active");
        var hose = await ReleaseTicket(s, slug, "DEMO Mend the hose" + Code, ["public-release-private"], "active");
        var shed = await ReleaseTicket(s, slug, "DEMO Paint the shed" + Code, ["public-release-pending"], "active");
        var path = await ReleaseTicket(s, slug, "DEMO Sweep the path" + Code, ["public-release-ready", "public-release-pending"], "review");
        var hedge = await ReleaseTicket(s, slug, "DEMO Trim the hedge" + Code, ["public-release-ready", "public-release-shipped"], "review");
        await Done(prune, "DEMO pruned.");
        await Done(hose, "private: DEMO names the neighbour's address.");
        await Done(shed, "pending: DEMO is the colour public?; the project lead; check at the next batch");
        // Called ready again (a second verification): it still waits once.
        await Tag(prune, "public-release-ready", "demo");
        var github = TargetOf(Releases(await Portfolio(s, null), garden)!, "public-github");
        Assert.Equal([prune.ToString("D")], Ids(github["waiting"]));

        // Package these files what waits: the ready one, never the pending one.
        var draft = new DashboardDraft("Projects", "", "<p>Projects</p>", [new("portfolio", "projects", null!)], "First version.",
            [new("setDispatch", "log", Log: "t3-work-dispatch", Subject: "household"), new("package", "team", Verb: "package")]);
        Assert.Null(draft.Problem());
        var (id, version) = await s.Dashboards.Save(s.House, null, null, draft, [], "First version.", default);
        await s.Dashboards.AllowEdits(s.App, id, version, true, default);
        object Change(params Guid[] tickets) => new { project = garden.ToString("D"), target = "public-github",
            tickets = tickets.Select(t => t.ToString("D")).ToArray(), request = Guid.NewGuid().ToString("D") };
        Assert.StartsWith("The tickets waiting for Public GitHub changed since this page read them",
            await Refused(s, (id, version), "package", Change(prune, shed)));
        var filed = await Act(s, (id, version), "package", Change(prune));
        Assert.Equal((true, 1), ((bool)filed["filed"]!, (int)filed["tickets"]!));
        var release = Guid.Parse((string)filed["work"]!);
        Assert.Equal([prune], await Linked(release));

        // The coordinator ships it: ready to shipped on the Done ticket (no gate stops it), then the release Done.
        await Tag(prune, "public-release-shipped", "demo");
        Assert.Equal("done", await State(prune));
        await Done(release, "Shipped the DEMO calls alpha.");
        github = TargetOf(Releases(await Portfolio(s, null), garden)!, "public-github");
        Assert.Empty(Ids(github["waiting"]));
        var shipped = Assert.Single(github["versions"]!.AsArray())!;
        Assert.Equal((release.ToString("D"), "Shipped the DEMO calls alpha."), ((string?)shipped["id"], (string?)shipped["summary"]));
        Assert.Equal([prune.ToString("D")], Ids(shipped["tickets"]));
        Assert.DoesNotContain(hose.ToString("D"), github.ToJsonString());
        Assert.DoesNotContain(shed.ToString("D"), github.ToJsonString());
        Assert.DoesNotContain(path.ToString("D"), github.ToJsonString());
        Assert.DoesNotContain(hedge.ToString("D"), github.ToJsonString());
    }

    async Task<Guid[]> Linked(Guid release) =>
        [.. (await Scoped.Scalar(fixture.Source, "SELECT array_agg(target_id ORDER BY target_id) FROM made_links WHERE source_id=@r AND type='drawn_from' AND lifecycle='active'",
            ("r", release)) as Guid[])!];
}
