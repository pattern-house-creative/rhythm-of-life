using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge;
using Knowledge.Connectors;
using Knowledge.Relationships;

namespace Knowledge.Tests;

// Agent Team and agents outside T3 (docs/dev/agent-team.md, Outside T3; migration 108): the outside items carry their lane,
// client, whether a work hook labelled them and their receipts; claims that ran out with their ticket Active are listed
// until a new claim; hooked work shows in the timeline as activity beside dispatch's, once; and the person's check under
// Needs you is answered by exactly the write the starter page's Mark completed sends, making the tickets Done. Every name
// is made up.
public sealed partial class AgentTeamDatabaseTests
{
    const string Hooked = "Outside/3f9a12c0 - Claude Code";

    async Task<MemoryWorkWritten> OutsideClaim(Stack s, Guid id, string label = Hooked, string? branch = "feat-x") =>
        await new MemoryStore(fixture.Source).ClaimWork(s.House, id, null, label, await WorkReports.Revision(fixture.Source, id), MemoryLogins.Mcp, default, branch);

    // The Agent Team page as the starter installs it: its manifest's feeds and writes, read from the starter itself.
    async Task<(Guid Id, int Version)> StarterPage(Stack s)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "engine", "src", "Cli", "Starter", "agents.json")));
        DashboardWrite[] writes = [.. manifest.RootElement.GetProperty("writes").EnumerateArray()
            .Select(w => new DashboardWrite(w.GetProperty("name").GetString()!, w.GetProperty("kind").GetString()!, Verb: w.GetProperty("verb").GetString()))];
        Assert.Contains(writes, w => w is { Name: "answer", Kind: "team", Verb: "answer" });
        var draft = new DashboardDraft("Agents", "", "<p>Agents</p>", [new("team", "team", null!), new("sessions", "sessions", null!)], "First version.", writes);
        Assert.Null(draft.Problem());
        var (id, version) = await s.Dashboards.Save(s.House, null, null, draft, [], "First version.", default);
        await s.Dashboards.AllowEdits(s.App, id, version, true, default);
        return (id, version);
    }

    [PostgresFact] public async Task Outside_ItemsCarryLaneClientHookedAndReceipts()
    {
        await Clean();
        var s = await Start(new FakeT3());
        var hooked = await Work(s, "add the export button", "ready");
        var plain = await Work(s, "tidy the footer", "ready");
        var claim = await OutsideClaim(s, hooked.Id);
        await OutsideClaim(s, plain.Id, "DEMO desk - demo-helper", null);
        await WorkReports.Report(fixture.Source, s.House, hooked.Id, claim.Claimed!.Id, await WorkReports.Revision(fixture.Source, hooked.Id), "receipt",
            new JsonObject { ["outcome"] = "DEMO first step." });
        var outside = (await Team(s))["outside"]!.AsArray();
        var a = outside.Single(o => (string?)o!["work"] == hooked.Id.ToString("D"))!;
        Assert.Equal(("feat-x", "Claude Code", true, 1L), ((string?)a["lane"], (string?)a["client"], (bool)a["hooked"]!, (long)a["receipts"]!));
        Assert.Equal(("Outside/3f9a12c0", "Claude Code"), ((string?)a["session"], (string?)a["agent"]));
        Assert.NotNull((string?)a["lastReceiptAt"]);
        var b = outside.Single(o => (string?)o!["work"] == plain.Id.ToString("D"))!;
        Assert.Equal(((string?)null, "demo-helper", false, 0L), ((string?)b["lane"], (string?)b["client"], (bool)b["hooked"]!, (long)b["receipts"]!));
        Assert.Null((string?)b["lastReceiptAt"]);
    }

    [PostgresFact] public async Task OutsideStopped_Listed_ThenGoneOnNewClaim()
    {
        await Clean();
        var s = await Start(new FakeT3());
        var t = await Work(s, "add the export button", "ready");
        await OutsideClaim(s, t.Id);
        await Scoped.Execute(fixture.Source, """
            UPDATE memory_work_claims SET claimed_at=now()-interval '3 hours',renewed_at=now()-interval '3 hours',expires_at=now()-interval '5 minutes' WHERE memory_id=@i;
            UPDATE memory_work_states SET recorded_at=now()-interval '3 hours' WHERE memory_id=@i;
            """, ("i", t.Id));
        var team = await Team(s);
        var stopped = Assert.Single(team["outsideStopped"]!.AsArray())!;
        Assert.Equal((t.Id.ToString("D"), Hooked, "Outside/3f9a12c0", "Claude Code", "feat-x"),
            ((string?)stopped["work"], (string?)stopped["label"], (string?)stopped["session"], (string?)stopped["agent"], (string?)stopped["lane"]));
        Assert.NotNull((string?)stopped["ranOutAt"]);
        Assert.Contains(team["timeline"]!.AsArray(), e => (string?)e!["kind"] == "activity" && (string?)e["tone"] == "stuck"
            && (string?)e["text"] == "Claim ran out with the ticket Active on feat-x · DEMO: add the export button" && (string?)e["work"] == t.Id.ToString("D"));
        Assert.DoesNotContain(team["outside"]!.AsArray(), o => (string?)o!["work"] == t.Id.ToString("D"));
        // A new claim overwrites the row: the entry goes.
        await OutsideClaim(s, t.Id, "Outside/0badcafe - Codex", null);
        team = await Team(s);
        Assert.Empty(team["outsideStopped"]!.AsArray());
        Assert.DoesNotContain(team["timeline"]!.AsArray(), e => ((string?)e!["text"])!.StartsWith("Claim ran out", StringComparison.Ordinal));
    }

    [PostgresFact] public async Task Timeline_OutsideReceiptsAreActivity_BesideDispatch_NoDuplicates()
    {
        await Clean();
        var s = await Start(new FakeT3());
        var hooked = await Work(s, "add the export button", "ready");
        var claim = await OutsideClaim(s, hooked.Id);
        await WorkReports.Report(fixture.Source, s.House, hooked.Id, claim.Claimed!.Id, await WorkReports.Revision(fixture.Source, hooked.Id), "receipt",
            new JsonObject { ["outcome"] = "DEMO-STEP-WORDS" });
        await WorkReports.Report(fixture.Source, s.House, hooked.Id, claim.Claimed.Id, await WorkReports.Revision(fixture.Source, hooked.Id), "check", new JsonObject
        {
            ["outcome"] = "DEMO-CHECK-WORDS",
            ["check"] = new JsonObject { ["owner"] = "household", ["action"] = "Try the button.", ["reason"] = "DEMO.", ["resumes"] = "DEMO." },
        });
        // The session's check is answered before it closes, as a person would.
        var agentCheck = (Guid)(await Scoped.Scalar(fixture.Source, "SELECT id FROM work_receipts WHERE ticket=@i AND kind='check' AND source='agent'", ("i", hooked.Id)))!;
        await Scoped.Execute(fixture.Source, "SELECT work_answer_check(@p,@r,NULL,'A')", ("p", s.App), ("r", agentCheck));
        await WorkReports.Close(fixture.Source, s.House, hooked.Id, "DEMO-CLOSING-WORDS", "feat-x");
        // Beside it, an unhooked session's closing, which stays dispatch's item.
        var plain = await Work(s, "tidy the footer", "ready");
        await OutsideClaim(s, plain.Id, "DEMO desk - demo-helper", "feat-y");
        await WorkReports.Close(fixture.Source, s.House, plain.Id, branch: "feat-y");
        var timeline = (await Team(s))["timeline"]!.AsArray().Select(e => e!.AsObject()).ToArray();
        string[] Texts(Guid work) => [.. timeline.Where(e => (string?)e["work"] == work.ToString("D")).Select(e => $"{e["kind"]}|{e["who"]}|{e["tone"]}|{e["text"]}")];
        const string title = "DEMO: add the export button";
        Assert.Equal(new[]
        {
            $"activity|Rhythm|wait|Waiting for you to check the work on feat-x · {title}",
            $"activity|Claude Code|wait|Closing report on feat-x · waiting for your check · {title}",
            $"activity|Claude Code|wait|A check for a person · {title}",
            $"activity|Claude Code|run|Receipt on feat-x · {title}",
        }.Order(), Texts(hooked.Id).Order());
        Assert.Equal([$"dispatch|Rhythm|wait|Closing report on feat-y · waiting for the lead · DEMO: tidy the footer"], Texts(plain.Id));
        var all = JsonSerializer.Serialize(timeline);
        foreach (var words in new[] { "DEMO-STEP-WORDS", "DEMO-CHECK-WORDS", "DEMO-CLOSING-WORDS" }) Assert.DoesNotContain(words, all);
    }

    // H3: Needs you draws the person's check as an action (Mark completed, Didn't work) that no lead follows; Mark completed
    // on the starter page sends answer {work, decision, choice A, revision} under its declared write "answer"; sent so, the
    // tickets the closing report named are Done, the check leaves Needs you, and the timeline says so.
    [PostgresFact] public async Task Decisions_ListOwnerCheck_WithMarkCompleted()
    {
        await Clean();
        var s = await Start(new FakeT3());
        var page = await StarterPage(s);
        var (a, b) = (await Work(s, "add the export button", "ready"), await Work(s, "add the import button", "ready"));
        await OutsideClaim(s, a.Id);
        await OutsideClaim(s, b.Id);
        var (first, other) = a.Id.CompareTo(b.Id) < 0 ? (a.Id, b.Id) : (b.Id, a.Id);
        await WorkReports.Report(fixture.Source, s.House, first, await WorkReports.LiveClaim(fixture.Source, first), await WorkReports.Revision(fixture.Source, first),
            "closing", new JsonObject { ["outcome"] = "DEMO both buttons." }, "feat-x",
            also: [new(other, await WorkReports.LiveClaim(fixture.Source, other), await WorkReports.Revision(fixture.Source, other))]);
        var card = Assert.Single((await Team(s))["decisions"]!.AsArray(), d => (string?)d!["work"] == first.ToString("D"))!.AsObject();
        Assert.Equal("Check the work on branch feat-x, merge it if that is still to do, then mark this completed.", (string?)card["question"]);
        Assert.Equal($"A session outside T3 ({Hooked}) finished it. Outside work has no lead, so you check it.", (string?)card["reason"]);
        Assert.Equal("The tickets its closing report names become Done.", (string?)card["resumes"]);
        Assert.Equal((true, true, false, "household"), ((bool)card["action"]!, (bool)card["canAnswer"]!, (bool)card["lead"]!, (string?)card["owner"]));
        Assert.Equal(["A Completed", "B Didn't work"], card["options"]!.AsArray().Select(o => $"{o!["letter"]} {o["text"]}").ToArray());
        // agents.html: answer(d, d.options[0]) → write("answer", {work: d.work, decision: d.key, choice: o.letter, revision: d.revision}).
        var change = new JsonObject { ["work"] = card["work"]!.DeepClone(), ["decision"] = card["key"]!.DeepClone(), ["choice"] = card["options"]![0]!["letter"]!.DeepClone(),
            ["revision"] = card["revision"]!.DeepClone() };
        var acted = await Act(s, page, "answer", change);
        Assert.Equal(("confirmed", "Checked: the tickets its closing report names are Done."), ((string?)acted["state"], (string?)acted["summary"]));
        Assert.Equal(("done", "done"), ((await new MemoryStore(fixture.Source).Get(s.House, a.Id, default))!.Work!.State, (await new MemoryStore(fixture.Source).Get(s.House, b.Id, default))!.Work!.State));
        var team = await Team(s);
        Assert.DoesNotContain(team["decisions"]!.AsArray(), d => (string?)d!["work"] == first.ToString("D"));
        Assert.Contains(team["timeline"]!.AsArray(), e => (string?)e!["text"] == $"Checked by you · Done · {(first == a.Id ? "DEMO: add the export button" : "DEMO: add the import button")}");
        // Two passes after the answer move nothing more.
        var before = await Moved(a.Id, b.Id);
        await Passes(s);
        Assert.Equal(before, await Moved(a.Id, b.Id));
        // Didn't work moves nothing, and says so.
        var c = await Work(s, "add the share button", "ready");
        await OutsideClaim(s, c.Id);
        await WorkReports.Close(fixture.Source, s.House, c.Id, branch: "feat-x");
        var again = Assert.Single((await Team(s))["decisions"]!.AsArray(), d => (string?)d!["work"] == c.Id.ToString("D"))!;
        var no = await Act(s, page, "answer", new { work = c.Id, decision = (string)again["key"]!, choice = "B", revision = (int)again["revision"]! });
        Assert.Equal("Answer recorded: the work stays in Review for rework.", (string?)no["summary"]);
        Assert.Equal("review", (await new MemoryStore(fixture.Source).Get(s.House, c.Id, default))!.Work!.State);
        Assert.Contains((await Team(s))["timeline"]!.AsArray(), e => (string?)e!["text"] == "You marked it as not working · DEMO: add the share button" && (string?)e["tone"] == "stuck");
    }

    // E: Mark completed says what really moved. Two tickets closed in one report, one closed again since by another session
    // under a label no hook gave: one of two moves, and the answer and the timeline say so; a check whose only ticket was
    // closed again moves nothing, and they say that. Two passes after move nothing more.
    [PostgresFact] public async Task MarkCompleted_SaysWhatMoved_EverySomeOrNone()
    {
        await Clean();
        var s = await Start(new FakeT3());
        var page = await StarterPage(s);
        var (a, b) = (await Work(s, "add the export button", "ready"), await Work(s, "add the import button", "ready"));
        await OutsideClaim(s, a.Id);
        await OutsideClaim(s, b.Id);
        var (first, other) = a.Id.CompareTo(b.Id) < 0 ? (a.Id, b.Id) : (b.Id, a.Id);
        await WorkReports.Report(fixture.Source, s.House, first, await WorkReports.LiveClaim(fixture.Source, first), await WorkReports.Revision(fixture.Source, first),
            "closing", new JsonObject { ["outcome"] = "DEMO both buttons." }, "feat-x",
            also: [new(other, await WorkReports.LiveClaim(fixture.Source, other), await WorkReports.Revision(fixture.Source, other))]);
        var card = Assert.Single((await Team(s))["decisions"]!.AsArray(), d => (string?)d!["work"] == first.ToString("D"))!;
        // Another session closes the second ticket again under a plain label: no new check, nothing superseded.
        await OutsideClaim(s, other, "DEMO desk - demo-helper", null);
        await WorkReports.Close(fixture.Source, s.House, other, branch: "feat-x");
        var some = await Act(s, page, "answer", new { work = first, decision = (string)card["key"]!, choice = "A", revision = await WorkReports.Revision(fixture.Source, first) });
        Assert.Equal("Checked: 1 of the 2 tickets its closing report names are Done; the others were closed again since or are no longer in Review.", (string?)some["summary"]);
        var store = new MemoryStore(fixture.Source);
        Assert.Equal(("done", "review"), ((await store.Get(s.House, first, default))!.Work!.State, (await store.Get(s.House, other, default))!.Work!.State));
        var firstTitle = first == a.Id ? "DEMO: add the export button" : "DEMO: add the import button";
        Assert.Contains((await Team(s))["timeline"]!.AsArray(), e => (string?)e!["text"] == $"Checked by you · 1 of 2 Done · {firstTitle}" && (string?)e["tone"] == "run");
        // P5: the only ticket closed again since: nothing moves, and the words say so.
        var c = await Work(s, "add the share button", "ready");
        await OutsideClaim(s, c.Id);
        await WorkReports.Close(fixture.Source, s.House, c.Id, branch: "feat-x");
        var only = Assert.Single((await Team(s))["decisions"]!.AsArray(), d => (string?)d!["work"] == c.Id.ToString("D"))!;
        await OutsideClaim(s, c.Id, "DEMO desk - demo-helper", null);
        await WorkReports.Close(fixture.Source, s.House, c.Id, branch: "feat-x");
        var none = await Act(s, page, "answer", new { work = c.Id, decision = (string)only["key"]!, choice = "A", revision = await WorkReports.Revision(fixture.Source, c.Id) });
        Assert.Equal("Answer recorded, and nothing moved: its tickets were closed again since or are no longer in Review.", (string?)none["summary"]);
        Assert.Equal("review", (await store.Get(s.House, c.Id, default))!.Work!.State);
        Assert.Contains((await Team(s))["timeline"]!.AsArray(), e => (string?)e!["text"] == "Checked by you · nothing moved · DEMO: add the share button" && (string?)e["tone"] == "idle");
        var before = await Moved(first, other, c.Id);
        await Passes(s);
        Assert.Equal(before, await Moved(first, other, c.Id));
    }

    // Two passes of the engine: a fresh observation of T3, then dispatch's tick.
    static async Task Passes(Stack s)
    {
        for (var i = 0; i < 2; i++)
        {
            await s.Runtime.ObserveAll(default);
            await s.Host.Dispatch.Tick(default);
        }
    }

    // What a pass could move for these tickets: their states, claims, receipts and their answers, and the dispatch log.
    async Task<string> Moved(params Guid[] tickets) => (string)(await Scoped.Scalar(fixture.Source, """
        SELECT md5(concat_ws('|',
          (SELECT string_agg(w.memory_id||':'||w.state,',' ORDER BY w.memory_id) FROM memory_work w WHERE w.memory_id=ANY(@t)),
          (SELECT string_agg(c.memory_id||':'||c.claim_id||':'||(c.expires_at>now()),',' ORDER BY c.memory_id) FROM memory_work_claims c WHERE c.memory_id=ANY(@t)),
          (SELECT string_agg(r.id||':'||coalesce(r.answer,'-'),',' ORDER BY r.id) FROM work_receipts r WHERE r.ticket=ANY(@t)),
          (SELECT count(*)::text FROM dispatch_log d WHERE d.ticket=ANY(@t))))
        """, ("t", tickets)))!;
}
