using System.Text.Json.Nodes;
using Knowledge.Cli;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// Agent Team's supervision switches (docs/dev/agent-team.md, The orchestrator's view): the team feed always carries the
// orchestrator's reviews and automatic archive where dispatch is set up, both off included, with whether this reader may
// change them; the page's dispatch write changes them, told apart from a pause by its change, and `rhythm dispatch
// supervision` reads back exactly what it wrote (and the page what the command wrote), under the command's rules: the
// ranges, at least a day of grace for all sessions, untold review requests closed when reviews go off. An agent's login
// is refused, and so is a page where page settings are off; the timeline's entry names the person. Every T3, thread and
// login is made up.
public sealed partial class DispatchTests
{
    // What `rhythm dispatch supervision` reads now, as it prints it.
    async Task<JsonObject> SupervisionCommand(params string[] args)
    {
        var (code, text) = await Command("", ["supervision", .. args]);
        Assert.Equal(0, code);
        return JsonNode.Parse(text)!.AsObject();
    }

    static (bool Review, int Minutes, bool Archive, int Grace) Read(JsonNode s) =>
        ((bool)s["enabled"]!, (int)s["minutes"]!, (bool)s["archive"]!, (int)s["grace"]!);

    async Task<JsonObject> Switch(Stack s, object change, Guid? principal = null) => await TeamWrite(s, "dispatch", change, principal);

    [PostgresFact] public async Task SupervisionSwitches_ThePageAndTheCommandReadAndWriteTheSameSettings()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Dispatching(s, t3);
        var connection = c.Id.ToString("D");

        // Both off, as a new dispatch has them: the row is there with its switches' values, and page settings off say why.
        var row = (await TeamFeed(s))["dispatch"]!["supervision"]!;
        Assert.Equal((false, 30, false, 10080), Read(row));
        Assert.Equal((false, false), ((bool)row["archiveOne"]!, (bool)row["editable"]!["ok"]!));
        Assert.Equal(PageOff, (string?)row["editable"]!["reason"]);
        Assert.Equal(PageOff, await TeamRefused(s, "dispatch", new { connection, review = true }));
        Assert.Equal((false, 30, false, 10080), Read(await SupervisionCommand()));

        await PageSettings(s, c, true);
        Assert.True((bool)(await TeamFeed(s))["dispatch"]!["supervision"]!["editable"]!["ok"]!);
        // Reviews on from the page: the command reads enabled true.
        var on = await Switch(s, new { connection, review = true });
        Assert.Equal(("confirmed", "Reviews on, every 30 minutes."), ((string?)on["state"], (string?)on["summary"]));
        Assert.Equal((true, 30, false, 10080), Read(await SupervisionCommand()));
        Assert.Equal((true, 30, false, 10080), Read(on["supervision"]!));
        // The same value again changes nothing and logs nothing.
        var events = await Count("SELECT count(*) FROM dispatch_log WHERE event='supervision_settings'");
        Assert.Equal("unchanged", (string?)(await Switch(s, new { connection, review = true }))["state"]);
        Assert.Equal(events, await Count("SELECT count(*) FROM dispatch_log WHERE event='supervision_settings'"));
        // The interval, then archive on for all sessions and its grace.
        Assert.Equal("Reviews every 1 hour.", (string?)(await Switch(s, new { connection, minutes = 60 }))["summary"]);
        Assert.Equal((true, 60, false, 10080), Read(await SupervisionCommand()));
        Assert.Equal("Automatic archive on for finished managed sessions, after 7 days.", (string?)(await Switch(s, new { connection, archive = true }))["summary"]);
        var command = await SupervisionCommand();
        Assert.Equal((true, 60, true, 10080), Read(command));
        Assert.Null(command["archiveOnly"]);
        Assert.Equal("Automatic archive waits 1 day.", (string?)(await Switch(s, new { connection, graceMinutes = 1440 }))["summary"]);
        Assert.Equal((true, 60, true, 1440), Read(await SupervisionCommand()));

        // The command's rules hold for the page: a grace under a day for all sessions, and the ranges, are refused in plain
        // words, and nothing changes.
        Assert.Contains("at least one day of grace", await TeamRefused(s, "dispatch", new { connection, graceMinutes = 720 }));
        Assert.Equal("Reviews run every 10 minutes to 7 days: minutes is a whole number from 10 to 10080.", await TeamRefused(s, "dispatch", new { connection, minutes = 5 }));
        Assert.Equal("Reviews run every 10 minutes to 7 days: minutes is a whole number from 10 to 10080.", await TeamRefused(s, "dispatch", new { connection, minutes = 10081 }));
        Assert.Equal("review is true or false.", await TeamRefused(s, "dispatch", new { connection, review = "on" }));
        Assert.Equal("This write takes connection, review, minutes, archive, graceMinutes; not mode.",
            await TeamRefused(s, "dispatch", new { connection, mode = "paused", review = false }));
        Assert.Equal((true, 60, true, 1440), Read(await SupervisionCommand()));

        // Reviews off closes the review requests not told yet, as the command's off does.
        var waiting = (await s.Store.NoticeWith(c.Id, "supervision", null, "orchestrator", null, null, "Review.", $"fixture:{Guid.NewGuid()}",
            new JsonObject { ["thread"] = FakeT3.Manual, ["offset"] = 0 }, default))!.Value;
        Assert.Equal("Reviews off. Review requests not yet sent were closed.", (string?)(await Switch(s, new { connection, review = false }))["summary"]);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE id=@id AND closed_at IS NOT NULL AND told_at IS NULL", ("id", waiting)));
        Assert.Equal("Automatic archive off.", (string?)(await Switch(s, new { connection, archive = false }))["summary"]);
        Assert.Equal((false, 60, false, 1440), Read(await SupervisionCommand()));

        // The command's change, read by the page.
        await SupervisionCommand("--review", "on", "--minutes", "30", "--archive", "all", "--grace-minutes", "1440");
        Assert.Equal((true, 30, true, 1440), Read((await TeamFeed(s))["dispatch"]!["supervision"]!));

        // One exact session's archive is the host's: the page says it is on for one session (never its thread), may turn it
        // off, and a page login can't set one, nor turn all sessions on with a grace under a day.
        await SupervisionCommand("--archive", "thread-demo-fixture", "--grace-minutes", "30");
        row = (await TeamFeed(s))["dispatch"]!["supervision"]!;
        Assert.Equal((true, true, 30), ((bool)row["archive"]!, (bool)row["archiveOne"]!, (int)row["grace"]!));
        Assert.DoesNotContain("thread-demo-fixture", row.ToJsonString());
        Assert.Contains("at least one day of grace", await TeamRefused(s, "dispatch", new { connection, archive = true }));
        Assert.Contains("set on the engine's host", await Refused(() => s.Store.SetSupervision(s.App, c.Id, null, null, "thread-demo-fixture", null, default)));
        Assert.Equal("Automatic archive off.", (string?)(await Switch(s, new { connection, archive = false }))["summary"]);
        command = await SupervisionCommand();
        Assert.False((bool)command["archive"]!);
        Assert.Null(command["archiveOnly"]);
    }

    [PostgresFact] public async Task SupervisionSwitches_AnAgentLoginIsRefused_AndTheTimelineNamesThePerson()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Dispatching(s, t3);
        await PageSettings(s, c, true);
        var connection = c.Id.ToString("D");

        // An agent's login (a harness): refused by the write and by the settings themselves; nothing is written. The feed it
        // reads says why, so the page draws no switch for it.
        Assert.Equal(NotAvailable, await TeamRefused(s, "dispatch", new { connection, review = true }, s.House));
        Assert.Contains("host operator", await Refused(() => s.Store.SetSupervision(s.House, c.Id, true, null, null, null, default)));
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE event='supervision_settings'"));
        Assert.Equal(NotAvailable, (string?)(await TeamFeed(s, s.House))["dispatch"]!["supervision"]!["editable"]!["reason"]);

        // Through the page's own declared write, Allow edits on: the dispatch write it already declares (12, all a page may).
        var (_, writer) = await Pages(s);
        var page = await Starter(s, "agents");
        Assert.Equal(12, StarterWorkspace.Draft("agents").Writes!.Count);
        var sent = await Send(writer, s, page, "dispatch", new { connection, review = true, minutes = 120 });
        Assert.Equal(("confirmed", "Reviews on, every 2 hours."), ((string?)sent["action"]!["state"], (string?)sent["action"]!["summary"]));

        // The timeline's entry names the person who changed them on the page; the command's says the engine's host.
        var alex = await Scoped.Principal(fixture.Source, "switches-alex-" + Guid.NewGuid().ToString("N")[..6], "app", "alex");
        await Switch(s, new { connection, archive = true }, alex);
        await SupervisionCommand("--review", "off");
        var timeline = (await TeamFeed(s))["timeline"]!.AsArray().Where(e => ((string?)e!["text"])!.StartsWith("Supervision settings changed")).ToArray();
        Assert.Equal([
                ("Rhythm", "Supervision settings changed on the engine's host · reviews off · automatic archive on, after 7 days"),
                (RhythmConfig.Current.DisplayName("alex"), "Supervision settings changed · reviews on, every 2 hours · automatic archive on, after 7 days"),
            ],
            timeline.Take(2).Select(e => ((string)e!["who"]!, (string)e["text"]!)).ToArray());
        Assert.NotEqual("Rhythm", (string?)timeline[2]!["who"]);
    }
}
