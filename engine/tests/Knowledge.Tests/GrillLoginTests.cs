using Knowledge.Adapters;
using Knowledge.Adapters.Demo;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// Projects' three ticket controls (Grill it, the status menu, a note: docs/dev/agent-team.md, Projects) under the engine's
// own database login (docs/dev/engine.md, Database login), as an install with a login of its own runs them: the connector
// host with its T3 runtime and Agent Team, the feeds and the page's writes, all on a login migrate's grant made, which reads
// the memory tables and changes them only through their checked functions. Before migration 115, Grill it took its
// ticket's lock straight from the engine, and that login was refused it ("permission denied for table memories") while
// every test run as the table owner passed. Every project, ticket and model is made up.
public sealed partial class DispatchTests
{
    [PostgresFact] public async Task Grill_StatusAndNote_WorkUnderTheEnginesOwnLogin()
    {
        await Clean();
        await using var login = await TestLogin.Make(fixture.Source, fixture.Name);
        var config = TestSettings.Use();
        var t3 = new FakeT3();
        var s = await Start(t3, database: new Database(login.Source, new AdapterRegistry([new DemoAdapter()]).Policies(config)));
        s = s with { Dashboards = new DashboardStore(login.Source) };
        // Agent Team is the engine's own, on the login's data source.
        Assert.Equal(login.Name, await MemoryRows.Scalar(s.Host.Store.Source, "SELECT current_user::text"));
        await Pooled(s, t3);
        await SetGrill(GrillWords);
        var (feeds, writer) = await Pages(s, login.Source);
        var page = await Starter(s, "projects");

        // Grill it: offered, then started end to end: recorded with its launch, and the launch sent to T3.
        var ticket = await Work(s, "Plan the garden path.");
        Assert.True((bool)GrillOf(await Card(feeds, s, page, ticket))!["ok"]!);
        var request = Guid.NewGuid();
        var answer = await Send(writer, s, page, "grill", new { work = ticket, request });
        Assert.Equal(("grill", "confirmed"), ((string?)answer["action"]!["verb"], (string?)answer["action"]!["state"]));
        var launched = Assert.Single(t3.Launches);
        Assert.Equal((Prompted(ticket), request.ToString("D")), ((string)launched["message"]!, (string)launched["clientRequestId"]!));
        Assert.Equal($"launch|{ticket:D}|confirmed", await MemoryRows.Scalar(fixture.Source,
            "SELECT verb||'|'||work_id||'|'||state FROM agent_actions WHERE id=@r", ("r", request)));
        Assert.Equal(ticket, await MemoryRows.Scalar(fixture.Source, "SELECT ticket FROM work_grills WHERE request=@r", ("r", request)));
        await s.Runtime.ObserveAll(default);
        Assert.Equal("running", (string?)GrillOf(await Card(feeds, s, page, ticket))!["session"]!["state"]);

        // The status menu: one change, then Delete, each confirmed and done.
        var item = await Work(s, "Sweep the path.");
        var status = StatusOf(await Card(feeds, s, page, item));
        Assert.True((bool)status["ok"]!);
        await Confirmed(writer, s, page, "status", new { work = item, revision = (int)status["revision"]!, state = "backlog" });
        Assert.Equal("backlog", await State(item));
        Assert.Equal("app|Projects status|", await History(item, "work_changed", "summary"));
        var deleted = await Send(writer, s, page, "status", new { work = item, revision = await Rev(item), delete = true });
        Assert.True((bool)deleted["action"]!["trashed"]!);
        Assert.Equal("forget|app", await MemoryRows.Scalar(fixture.Source, "SELECT reason||'|'||channel FROM memory_trash WHERE memory_id=@i", ("i", item)));

        // A note: a dated update on the ticket.
        var noted = await Work(s, "Oil the gate.");
        var note = NoteOf(await Card(feeds, s, page, noted))!;
        Assert.True((bool)note["ok"]!);
        await Confirmed(writer, s, page, "note", new { work = noted, revision = (int)note["revision"]!, text = "DEMO the hinge squeaks." });
        Assert.EndsWith($"[Update {await Today()}]: DEMO the hinge squeaks.", await Content(noted));
        Assert.Equal("app|Projects note", await MemoryRows.Scalar(fixture.Source,
            "SELECT channel||'|'||client FROM memory_events WHERE memory_id=@m AND event='appended' ORDER BY id DESC LIMIT 1", ("m", noted)));
    }
}
