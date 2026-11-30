using System.Text.Json.Nodes;
using Knowledge.Connectors;
using Knowledge.Relationships;

namespace Knowledge.Tests;

// A claim of a session in T3 (docs/dev/agent-team.md, A claim of a session in T3): a session in T3 that claims under the
// shared instructions' label "<session title> - <agent>" is that session's, not Outside T3's, when the label's session part
// is the title of exactly one live T3 thread the reader can see and its agent part says no other agent than the thread
// runs. Then the ticket is that session's work in the sessions feed (source claim) and leaves outside and outsideLanes; no
// such thread, two with that title, a thread gone or archived, a work hook's label and a disagreeing agent all stay
// outside. dispatch status counts the same claims, and two more passes after the claims move nothing. Every thread,
// project, driver and label is made up: driver claudeDemo stands for one whose family is claude, codexDemo for codex.
public sealed partial class AgentTeamDatabaseTests
{
    async Task<JsonArray> SessionsFeed(Stack s) =>
        (await new DashboardFeeds(s.Db, s.Map, s.Registry, MemoryToolSettings.With("tools: on, work: on"))
            .Read(s.App, [new("sessions", "sessions", null!)], false, default))["feeds"]!["sessions"]!["sessions"]!.AsArray();

    // The tickets each session lists as its work, by thread, with their source and evidence.
    static Dictionary<string, (string Work, string? Source, string? Evidence)[]> WorkBySession(JsonArray sessions) =>
        sessions.OfType<JsonObject>().ToDictionary(x => (string)x["thread"]!, x => x["work"]!.AsArray().OfType<JsonObject>()
            .Select(w => ((string)w["id"]!, (string?)w["source"], (string?)w["evidence"])).ToArray());

    static bool Outside(JsonObject team, Guid work) => team["outside"]!.AsArray().Any(o => (string?)o!["work"] == work.ToString("D"));

    [PostgresFact] public async Task ClaimInT3_NamingOneLiveThread_IsThatSessionsWork_NotOutside()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Connect(s, t3);
        var controls = (await SessionsFeed(s)).Single(x => (string?)x!["thread"] == FakeT3.Manual)!["controls"]!.ToJsonString();
        // The session claims two tickets under its own title and agent, one of them on a branch of its own.
        const string label = "DEMO manual session - claude-code";
        var desk = await Work(s, "tidy the desk", "ready");
        var shelf = await Work(s, "dust the shelf", "ready");
        await OutsideClaim(s, desk.Id, label, null);
        await OutsideClaim(s, shelf.Id, label, "demo/shelf");
        var team = await Team(s);
        Assert.False(Outside(team, desk.Id));
        Assert.False(Outside(team, shelf.Id));
        // Its branch holds only that session's claim: it is not listed under Outside T3 either.
        Assert.DoesNotContain(team["outsideLanes"]!.AsArray(), l => (string?)l!["branch"] == "demo/shelf");
        // The tickets are that session's work, in the order claimed, with the claim as their evidence; no other session's.
        var sessions = await SessionsFeed(s);
        var work = WorkBySession(sessions);
        Assert.Equal([(desk.Id.ToString("D"), "claim", $"Claimed as {label}"), (shelf.Id.ToString("D"), "claim", $"Claimed as {label}")], work[FakeT3.Manual]);
        Assert.All(work.Where(w => w.Key != FakeT3.Manual), w => Assert.Empty(w.Value));
        var manual = sessions.Single(x => (string?)x!["thread"] == FakeT3.Manual)!;
        Assert.False((bool)manual["unlinked"]!);
        Assert.Equal(label, (string?)manual["work"]![0]!["claim"]!["label"]);
        // Its own claims stop none of its controls; Archive now says it ends them too (ArchiveTests.cs).
        static string WithoutArchive(JsonNode c) { var o = c.DeepClone().AsObject(); o.Remove("archive"); return o.ToJsonString(); }
        Assert.Equal(WithoutArchive(JsonNode.Parse(controls)!), WithoutArchive(manual["controls"]!));
        Assert.True((bool)manual["controls"]!["archive"]!["ok"]!);
        Assert.Equal(["turn", "claim"], manual["controls"]!["archive"]!["ends"]!.AsArray().Select(e => (string)e!).ToArray());
        Assert.Contains(label, (string?)manual["controls"]!["archive"]!["warning"]);
    }

    [PostgresFact] public async Task ClaimInT3_NoThread_TwoWithItsTitle_GoneOrArchived_StayOutside()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var nobody = await Work(s, "sweep the porch", "ready");
        var twins = await Work(s, "rake the leaves", "ready");
        var archived = await Work(s, "wash the window", "ready");
        var gone = await Work(s, "fix the latch", "ready");
        await OutsideClaim(s, nobody.Id, "DEMO nobody here - claude-code", null);
        // Two live sessions have this title: neither can be told to hold it.
        await OutsideClaim(s, twins.Id, "DEMO same title - claude-code", null);
        await OutsideClaim(s, archived.Id, "DEMO manual session - claude-code", null);
        await OutsideClaim(s, gone.Id, "DEMO project lead - codex", null);
        await Scoped.Execute(fixture.Source, """
            UPDATE agent_threads SET archived=true WHERE connection_id=@c AND thread_id=@m;
            UPDATE agent_threads SET gone_at=now() WHERE connection_id=@c AND thread_id=@l
            """, ("c", c.Id), ("m", FakeT3.Manual), ("l", FakeT3.Lead));
        var team = await Team(s);
        foreach (var t in new[] { nobody, twins, archived, gone }) Assert.True(Outside(team, t.Id), t.Id.ToString());
        Assert.All(WorkBySession(await SessionsFeed(s)), w => Assert.Empty(w.Value));
        // T3 no longer lists one of the two: the claim names one live thread now, and is that session's.
        await Scoped.Execute(fixture.Source, "UPDATE agent_threads SET gone_at=now() WHERE connection_id=@c AND thread_id=@t", ("c", c.Id), ("t", FakeT3.TwinB));
        team = await Team(s);
        Assert.False(Outside(team, twins.Id));
        var work = WorkBySession(await SessionsFeed(s));
        Assert.Equal([(twins.Id.ToString("D"), "claim", "Claimed as DEMO same title - claude-code")], work[FakeT3.TwinA]);
        Assert.Empty(work[FakeT3.TwinB]);
        Assert.True(Outside(team, archived.Id));
        Assert.True(Outside(team, gone.Id));
    }

    // The shared instructions take "|" and ":" out of a title for the label: compared without them and with each run of
    // spaces one, the claim is that thread's; a second thread whose title differs only by those characters has the same
    // title, so the claim names two and stays outside.
    [PostgresFact] public async Task ClaimInT3_ATitleWithBarsAndColons_Ties_TwoThatDifferOnlyByThem_StayOutside()
    {
        await Clean();
        var t3 = new FakeT3();
        const string built = "thread-demo-build", again = "thread-demo-build-again";
        t3.Threads[built] = new() { Id = built, Project = FakeT3.MappedProject, Title = "DEMO Build | Rhythm: tower", Status = "running",
            Runs = [("run-demo-build-1", "running", null)] };
        var s = await Start(t3);
        await Connect(s, t3);
        var t = await Work(s, "build the tower", "ready");
        const string label = "DEMO Build Rhythm tower - claude-code";
        await OutsideClaim(s, t.Id, label, null);
        Assert.False(Outside(await Team(s), t.Id));
        Assert.Equal([(t.Id.ToString("D"), "claim", $"Claimed as {label}")], WorkBySession(await SessionsFeed(s))[built]);
        t3.Threads[again] = new() { Id = again, Project = FakeT3.MappedProject, Title = "DEMO Build:  Rhythm | tower", Status = "running",
            Runs = [("run-demo-build-again-1", "running", null)] };
        await s.Runtime.ObserveAll(default);
        Assert.True(Outside(await Team(s), t.Id));
        var work = WorkBySession(await SessionsFeed(s));
        Assert.Empty(work[built]);
        Assert.Empty(work[again]);
    }

    [PostgresFact] public async Task ClaimInT3_AWorkHooksLabel_StaysOutside_EvenWhenAThreadHasItsName()
    {
        await Clean();
        var t3 = new FakeT3();
        const string named = "thread-demo-hook-name";
        t3.Threads[named] = new() { Id = named, Project = FakeT3.MappedProject, Title = "Outside/3f9a12c0", Status = "running",
            Runs = [("run-demo-hook-name-1", "running", null)] };
        var s = await Start(t3);
        await Connect(s, t3);
        var t = await Work(s, "add the export button", "ready");
        await OutsideClaim(s, t.Id, Hooked, "feat-x");
        var team = await Team(s);
        var item = team["outside"]!.AsArray().Single(o => (string?)o!["work"] == t.Id.ToString("D"))!;
        Assert.True((bool)item["hooked"]!);
        Assert.Contains(team["outsideLanes"]!.AsArray(), l => (string?)l!["branch"] == "feat-x");
        Assert.Empty(WorkBySession(await SessionsFeed(s))[named]);
    }

    [PostgresFact] public async Task ClaimInT3_AnAgentPartTheThreadsDriverDisagreesWith_StaysOutside_OnceTheDriverIsKnown()
    {
        await Clean();
        var t3 = new FakeT3();
        t3.Instances[0] = t3.Instances[0] with { Driver = "claudeDemo" };
        t3.Instances[1] = t3.Instances[1] with { Driver = "codexDemo" };
        t3.Threads[FakeT3.Lead].Provider = "acct-b";
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var notes = await Work(s, "write the notes", "ready");
        await OutsideClaim(s, notes.Id, "DEMO manual session - codex", null);
        // No T3 dispatches yet, so Rhythm keeps no offer and knows no thread's driver: the agent can't be told, and the
        // claim is the session's.
        Assert.False(Outside(await Team(s), notes.Id));
        Assert.Equal(notes.Id.ToString("D"), WorkBySession(await SessionsFeed(s))[FakeT3.Manual].Single().Work);
        // Dispatch's settings keep what T3 offers: the manual session runs a claude driver, the lead's session a codex one.
        await Dispatching(c);
        await s.Runtime.ObserveAll(default);
        var paint = await Work(s, "paint the notes board", "ready");
        var file = await Work(s, "file the notes", "ready");
        await OutsideClaim(s, paint.Id, "DEMO manual session - claude-code", null);
        await OutsideClaim(s, file.Id, "DEMO project lead - codex", null);
        var team = await Team(s);
        Assert.True(Outside(team, notes.Id));
        Assert.False(Outside(team, paint.Id));
        Assert.False(Outside(team, file.Id));
        var work = WorkBySession(await SessionsFeed(s));
        Assert.Equal([paint.Id.ToString("D")], work[FakeT3.Manual].Select(w => w.Work).ToArray());
        Assert.Equal([file.Id.ToString("D")], work[FakeT3.Lead].Select(w => w.Work).ToArray());
    }
}

public sealed partial class DispatchTests
{
    // dispatch status's Outside T3 line counts the claims Agent Team lists there, and two more passes after a session in T3
    // claims under its own label move nothing: the claim, its ticket, the lanes and the log are as they were, and it stays
    // that session's work.
    [PostgresFact] public async Task ClaimInT3_DispatchStatusCountsAsTheFeed_TwoMorePassesMoveNothing()
    {
        await Clean();
        var t3 = new FakeT3();
        t3.Instances[0] = t3.Instances[0] with { Driver = "claudeDemo" };
        var s = await Start(t3);
        await Pooled(s, t3);
        var (mine, desk, gate) = (await Work(s, "Tidy the desk."), await Work(s, "Paint the fence."), await Work(s, "Oil the gate."));
        var store = new MemoryStore(fixture.Source);
        await store.ClaimWork(s.House, mine, null, "DEMO manual session - claude-code", await Rev(mine), MemoryLogins.Mcp, default);
        await store.ClaimWork(s.House, desk, null, "DEMO desk - claude-code", await Rev(desk), MemoryLogins.Mcp, default);
        await store.ClaimWork(s.House, gate, null, "Outside/3f9a12c0 - Claude Code", await Rev(gate), MemoryLogins.Mcp, default, "feat-gate");
        await Pass(s);
        string[] Listed(JsonObject feed) => [.. feed["outside"]!.AsArray().Select(o => (string)o!["work"]!).Order(StringComparer.Ordinal)];
        string Line(string status) => status.Split('\n').Single(l => l.StartsWith("Outside T3:", StringComparison.Ordinal)).TrimEnd('\r');
        string[] Claimed(JsonObject sessions) => [.. sessions["sessions"]!.AsArray().Where(x => (string?)x!["thread"] == FakeT3.Manual)
            .SelectMany(x => x!["work"]!.AsArray()).Where(w => (string?)w!["source"] == "claim").Select(w => (string)w!["id"]!)];
        var listed = Listed(await TeamFeed(s));
        Assert.Equal(new[] { desk, gate }.Select(t => t.ToString("D")).Order(StringComparer.Ordinal).ToArray(), listed);
        var line = Line((await Command("", "status")).Text);
        Assert.Equal($"Outside T3: 1 open lanes outside dispatch ({Demo}:feat-gate); {listed.Length} live claims outside T3 (1 labelled Outside/); "
            + "0 checks of outside work wait for you under Needs you", line);
        Assert.Equal([mine.ToString("D")], Claimed(await s.Runtime.Feed(null, default)));
        var before = await Moved(mine, desk, gate);
        await Pass(s);
        await Pass(s);
        Assert.Equal(before, await Moved(mine, desk, gate));
        Assert.Equal(listed, Listed(await TeamFeed(s)));
        Assert.Equal(line, Line((await Command("", "status")).Text));
        Assert.Equal([mine.ToString("D")], Claimed(await s.Runtime.Feed(null, default)));
    }
}
