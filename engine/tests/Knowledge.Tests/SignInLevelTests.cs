using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

// The sign-in's level (docs/dev/agent-sessions.md, The sign-in's level), against a stand-in that refuses as T3 v0.1.13
// does: the token answer's scope follows the level approved and Rhythm reads three levels from it (read only, below Full
// access, Full access); a launch asking for a mode above the level is refused (resolveRuntimeMode), and one naming none runs
// at it; a message, interrupt, model or answer to a session above the level is refused (assertTargetWithinLimits), with
// nothing applied; each refusal in Rhythm's own words naming the level it needs; the options refusal keeps its own.
public sealed class SignInLevelProtocolTests
{
    const string FullSession = "T3 refused it: this session runs at Full access, above Rhythm's T3 sign-in. It needs a Full access sign-in: "
        + "sign in again in Settings → Connections and choose Full access.";

    static async Task<(T3Client Client, T3Session Session)> Open(FakeT3 t3, string level)
    {
        var client = new T3Client(t3.Handler);
        return (client, await client.Open(T3Client.Endpoint(FakeT3.Origin), t3.IssueForTests(level), default));
    }

    [Fact] public async Task The_token_scope_follows_the_level_and_Rhythm_reads_three_levels_from_it()
    {
        // T3 v0.1.13 mcpClientScopes, word for word.
        Assert.Equal("orchestration:read", FakeT3.Scope("read-only"));
        foreach (var middle in new[] { "approval-required", "auto-accept-edits", "auto" })
            Assert.Equal("orchestration:read orchestration:operate", FakeT3.Scope(middle));
        Assert.Equal("orchestration:read orchestration:operate settings:write source-control:write", FakeT3.Scope("full-access"));

        var t3 = new FakeT3();
        var signIn = new T3SignIn(t3.Handler);
        foreach (var (level, read, operate) in new[] { ("read-only", "read-only", false), ("approval-required", "below-full", true),
                     ("auto-accept-edits", "below-full", true), ("auto", "below-full", true), ("full-access", "full", true) })
        {
            var (pending, url) = await signIn.Start(T3Client.Endpoint(FakeT3.Origin), "household", "DEMO T3", null, null, default);
            var (_, grant) = await signIn.Finish(pending.Id, t3.Approve(url, level: level), default);
            Assert.Equal((level, operate, read), (level, grant.Operate, grant.Level));
        }
        // A token answer with no scope is read only, as before.
        Assert.Equal("read-only", T3SignIn.Level([]));
        Assert.Equal("below-full", T3SignIn.Level(["orchestration:read", "orchestration:operate", "settings:write"]));
    }

    [Fact] public async Task A_launch_above_the_level_is_refused_and_one_naming_no_mode_runs_at_the_level()
    {
        var t3 = new FakeT3();
        var (client, supervised) = await Open(t3, "approval-required");
        static JsonObject Launch(string? mode)
        {
            var args = new JsonObject { ["projectId"] = FakeT3.MappedProject, ["title"] = "DEMO launch", ["message"] = "DEMO: begin.",
                ["clientRequestId"] = Guid.NewGuid().ToString("D") };
            if (mode is not null) args["runtimeMode"] = mode;
            return args;
        }
        var refused = await Assert.ThrowsAsync<RuntimeCallFailed>(() => client.Call(supervised, "t3_thread_launch", Launch("full-access"), default));
        Assert.Equal((RuntimeCallFailed.Refused, FakeT3.ModeRefused, "Child runtime mode full-access is broader than parent mode approval-required."),
            (refused.Kind, refused.Code, refused.Said));
        Assert.Equal("T3 refused the launch: it asks for Full access, above Rhythm's T3 sign-in. It needs a Full access sign-in: "
            + "sign in again in Settings → Connections and choose Full access.", refused.Message);
        var auto = await Assert.ThrowsAsync<RuntimeCallFailed>(() => client.Call(supervised, "t3_thread_launch", Launch("auto"), default));
        Assert.StartsWith("T3 refused the launch: it asks for Auto, above Rhythm's T3 sign-in. It needs an Auto sign-in", auto.Message);
        Assert.Empty(t3.Launches);

        // One naming no mode, or inherit, runs at the sign-in's level; one at or below it, at the mode asked.
        var none = await client.Call(supervised, "t3_thread_launch", Launch(null), default);
        Assert.Equal("approval-required", t3.Threads[T3Client.Text(none, "threadId")!].RuntimeMode);
        var (_, autoSignIn) = await Open(t3, "auto");
        var lower = await client.Call(autoSignIn, "t3_thread_launch", Launch("auto-accept-edits"), default);
        Assert.Equal("auto-accept-edits", t3.Threads[T3Client.Text(lower, "threadId")!].RuntimeMode);
        Assert.Equal("auto", t3.Threads[T3Client.Text(await client.Call(autoSignIn, "t3_thread_launch", Launch("inherit"), default), "threadId")!].RuntimeMode);
        // An outside client's capabilities answer its level as its runtimeMode (clientModeCeiling).
        Assert.Equal("auto", T3Client.Text(await client.Call(autoSignIn, "orchestrator_capabilities", [], default), "runtimeMode"));
        Assert.Equal("full-access", T3Client.Text(await client.Call((await Open(t3, "full-access")).Session, "orchestrator_capabilities", [], default), "runtimeMode"));
    }

    [Fact] public async Task Steering_a_session_above_the_level_is_refused_and_nothing_is_applied()
    {
        var t3 = new FakeT3();
        t3.Threads[FakeT3.TwinB].RuntimeMode = "auto";
        t3.Ask(FakeT3.Manual, "req-demo-level", FakeT3.Item("DEMO which colour?", ("Teal", null, null)));
        var (client, session) = await Open(t3, "auto");
        (string Tool, JsonObject Args)[] Calls(string thread) =>
        [
            ("t3_thread_send", new() { ["threadId"] = thread, ["message"] = "DEMO: hello.", ["mode"] = "auto", ["clientRequestId"] = Guid.NewGuid().ToString("D") }),
            ("t3_thread_interrupt", new() { ["threadId"] = thread, ["reason"] = "DEMO", ["clientRequestId"] = Guid.NewGuid().ToString("D") }),
            ("t3_thread_configure", new() { ["threadId"] = thread, ["modelSelection"] = new JsonObject { ["instanceId"] = "acct-a", ["model"] = "model-one" } }),
            ("t3_pending_request", new() { ["action"] = "respond", ["threadId"] = thread, ["requestId"] = "req-demo-level",
                ["answers"] = new JsonObject { ["DEMO which colour?"] = "Teal" } }),
        ];
        foreach (var (tool, args) in Calls(FakeT3.Manual))
        {
            var e = await Assert.ThrowsAsync<RuntimeCallFailed>(() => client.Call(session, tool, args, default));
            Assert.Equal((tool, RuntimeCallFailed.Refused, FakeT3.ModeRefused), (tool, e.Kind, e.Code));
            Assert.StartsWith($"Thread \"{FakeT3.Manual}\" runs in full-access/default, above this caller's auto/default limit.", e.Said);
            Assert.Equal(FullSession, e.Message);
        }
        Assert.Empty(t3.Applied);
        Assert.Empty(t3.Configured);
        Assert.Equal("pending", t3.Threads[FakeT3.Manual].Questions.Single().Status);
        // Reading it is no write; a session at the sign-in's level is steered.
        Assert.Equal(FakeT3.Manual, T3Client.Text((await client.Call(session, "t3_thread_read", new JsonObject { ["threadId"] = FakeT3.Manual }, default))
            .GetProperty("thread"), "threadId"));
        Assert.Equal("started", T3Client.Text(await client.Call(session, "t3_thread_send", Calls(FakeT3.TwinB)[0].Args, default), "delivery"));

        // A read-only sign-in's writes are T3's own read-only refusal, a model's included.
        var (_, reader) = await Open(t3, "read-only");
        foreach (var (tool, args) in Calls(FakeT3.TwinB))
        {
            var e = await Assert.ThrowsAsync<RuntimeCallFailed>(() => client.Call(reader, tool, args, default));
            Assert.Equal((tool, RuntimeCallFailed.Denied, "capability_denied"), (tool, e.Kind, e.Code));
            Assert.Equal("This tool changes the environment, and this MCP client was approved for read-only access.", e.Said);
            Assert.Equal("T3 says this sign-in may not do that: it is read only. Sign in again and choose Full access.", e.Message);
        }
        // T3's other refusals with that code (a credential that can't control threads) don't say read only, and nor does Rhythm.
        t3.LaunchRefusal = "capability_denied";
        var other = await Assert.ThrowsAsync<RuntimeCallFailed>(() => client.Call(session, "t3_thread_launch", new JsonObject
            { ["projectId"] = FakeT3.MappedProject, ["title"] = "DEMO", ["message"] = "DEMO: begin.", ["clientRequestId"] = Guid.NewGuid().ToString("D") }, default));
        Assert.Equal((RuntimeCallFailed.Denied, "capability_denied"), (other.Kind, other.Code));
        Assert.Equal("T3 says this sign-in may not do that (read only, or a sign-in that can't control sessions).", other.Message);
    }

    [Fact] public void The_options_refusal_keeps_its_own_handling_and_an_unnamed_mode_reads_plainly()
    {
        Assert.True(T3Runtime.OptionWords(FakeT3.ModeRefused,
            "Option _t3/session-mode sets the agent's own mode, which T3 cannot hold to auto. Only a full-access caller may set it; leave it out."));
        Assert.False(T3Runtime.OptionWords(FakeT3.ModeRefused, "Child runtime mode full-access is broader than parent mode auto."));
        Assert.Equal("T3 refused it: this session runs in a mode above Rhythm's T3 sign-in. Sign in again in Settings → Connections and choose a higher level.",
            T3Client.ModeWords("t3_thread_send", [], "DEMO words"));
        Assert.StartsWith("T3 refused the launch: it asks for Auto-accept edits, above Rhythm's T3 sign-in. It needs an Auto-accept edits sign-in",
            T3Client.ModeWords("t3_thread_launch", [], "Child runtime mode auto-accept-edits is broader than parent mode approval-required."));
    }
}

// The level through the engine's own paths (sessions, Connections), against the stand-in and a real database.
public sealed partial class AgentSessionDatabaseTests
{
    static async Task<Connection> SignInAgain(Stack s, FakeT3 t3, Connection c, string level)
    {
        var (id, url, _, _) = await s.Runtime.Reauthorize(c.Id, null, default);
        return await s.Runtime.FinishSignIn(id, t3.Approve(url, level: level), s.App, default);
    }

    async Task<JsonNode?> LevelShown(Connection c) =>
        (await ConnectorStatus.Overview(fixture.Source, TestSettings.Use(), null, default))["connections"]!.AsArray()
            .Single(r => (string?)r!["id"] == c.Id.ToString("D"))!["runtime"]!["level"];

    // Below Full access: the level is recorded and shown, a session observed at Full access offers no message, interrupt or
    // model with why (and the write is refused, nothing sent), one at the sign-in's level keeps them, and a launch from Agent
    // Team (it names no mode) still goes. A sign-in made before the level was recorded shows it not known and holds nothing:
    // T3's refusal then reads in Rhythm's words. Signed in again at Full access, everything is offered.
    [PostgresFact] public async Task A_sign_in_below_Full_access_is_shown_and_its_Full_access_sessions_controls_are_off()
    {
        await Clean();
        var t3 = new FakeT3 { Level = "auto" };
        t3.Threads[FakeT3.TwinB].RuntimeMode = "auto";
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        Assert.Equal(("below-full", "below-full", "operate"), ((string?)c.Settings["level"], T3Runtime.Level(c), T3Runtime.Access(c)));
        Assert.Equal("below-full", (string?)await LevelShown(c));
        object Steer(string thread) => new { connection = c.Id, thread, message = "DEMO: hello.", request = Guid.NewGuid() };

        var feed = (await Feed(s))["sessions"]!.AsObject();
        var manual = Session(feed, FakeT3.Manual);
        foreach (var verb in new[] { "steer", "interrupt", "model" })
            Assert.Equal((verb, false, T3Runtime.FullAccessSession), (verb, (bool)manual["controls"]![verb]!["ok"]!, (string?)manual["controls"]![verb]!["reason"]));
        Assert.StartsWith(T3Runtime.NeedsFullAccess, T3Runtime.FullAccessSession);
        Assert.True((bool)Session(feed, FakeT3.TwinB)["controls"]!["steer"]!["ok"]!);
        Assert.Equal(T3Runtime.FullAccessSession, await Refused(s, d, "steer", Steer(FakeT3.Manual)));
        Assert.Equal(T3Runtime.FullAccessSession, await Refused(s, d, "interrupt", new { connection = c.Id, thread = FakeT3.Manual, request = Guid.NewGuid() }));
        Assert.Equal(0, t3.Count("t3_thread_send") + t3.Count("t3_thread_interrupt"));
        Assert.Equal(0L, await Count("SELECT count(*) FROM agent_actions"));
        Assert.NotEqual("refused", (string?)(await Act(s, d, "steer", Steer(FakeT3.TwinB)))["state"]);
        Assert.Equal(1, t3.Count("t3_thread_send"));
        // A launch from Agent Team names no mode, so it runs at the sign-in's level and is sent.
        Assert.NotEqual("refused", (string?)(await Act(s, d, "launch", new { connection = c.Id, project = FakeT3.MappedProject, title = "DEMO level launch",
            message = "DEMO: begin.", request = Guid.NewGuid() }))["state"]);
        var launch = Assert.Single(t3.Launches);
        Assert.Null(launch["runtimeMode"]);
        Assert.Equal("auto", t3.Threads.Values.Single(x => x.Title == "DEMO level launch").RuntimeMode);
        // Two more passes: nothing else is sent.
        await s.Runtime.ObserveAll(default);
        await s.Runtime.ObserveAll(default);
        Assert.Equal((1, 1, 2L), (t3.Count("t3_thread_send"), t3.Count("t3_thread_launch"), await Count("SELECT count(*) FROM agent_actions")));

        // A sign-in made before the level was recorded: not known, nothing held; T3 refuses, and the refusal is Rhythm's words.
        await Scoped.Execute(fixture.Source, "UPDATE connector_connections SET settings=settings-'level' WHERE id=@c", ("c", c.Id));
        c = (await s.Host.Store.Connection(c.Id, default))!;
        Assert.Null(T3Runtime.Level(c));
        Assert.Null(await LevelShown(c));
        Assert.True((bool)Session((await Feed(s))["sessions"]!.AsObject(), FakeT3.Manual)["controls"]!["steer"]!["ok"]!);
        var refused = await Act(s, d, "steer", Steer(FakeT3.Manual));
        Assert.Equal(("refused", FakeT3.ModeRefused), ((string?)refused["state"], (string?)refused["code"]));
        Assert.Equal("T3 refused it: this session runs at Full access, above Rhythm's T3 sign-in. It needs a Full access sign-in: "
            + "sign in again in Settings → Connections and choose Full access.", (string?)refused["reason"]);
        Assert.DoesNotContain("T3 refused it (", (string?)refused["reason"]);

        // Signed in again at Full access: shown, and the session's controls are back.
        c = await SignInAgain(s, t3, c, "full-access");
        Assert.Equal(("full", "full"), (T3Runtime.Level(c), (string?)await LevelShown(c)));
        await s.Runtime.ObserveAll(default);
        Assert.True((bool)Session((await Feed(s))["sessions"]!.AsObject(), FakeT3.Manual)["controls"]!["steer"]!["ok"]!);
        // Read only: shown as read only, recorded or not.
        c = await SignInAgain(s, t3, c, "read-only");
        Assert.Equal(("read-only", "read-only"), (T3Runtime.Level(c), (string?)await LevelShown(c)));
        Assert.Equal(T3Runtime.ReadOnlyWords, (string?)T3Runtime.Capabilities(c)["steer"]!["reason"]);
    }
}

// A question in a session above the sign-in's level is not answerable from Agent Team, with why.
public sealed partial class QuestionTests
{
    [PostgresFact] public async Task A_question_in_a_Full_access_session_needs_a_Full_access_sign_in()
    {
        await Clean();
        var t3 = new FakeT3 { Level = "approval-required" };
        t3.Threads[FakeT3.TwinB].RuntimeMode = "approval-required";
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        t3.Ask(FakeT3.Lead, "req-level-lead", Two("DEMO which path?"));
        t3.Ask(FakeT3.TwinB, "req-level-low", Two("DEMO which bench?"));
        await s.Runtime.ObserveAll(default);
        var high = await Asked(s, FakeT3.Lead);
        Assert.Equal((false, T3Runtime.FullAccessSession), ((bool)high["answerable"]!, (string?)high["reason"]));
        Assert.Equal(T3Runtime.FullAccessSession, await Refused(s, d, Answer(c, FakeT3.Lead, "req-level-lead", 0)));
        Assert.Equal(0, Responds(t3, FakeT3.Lead));
        Assert.True((bool)(await Asked(s, FakeT3.TwinB))["answerable"]!);
        Assert.Equal("confirmed", (string?)(await Act(s, d, Answer(c, FakeT3.TwinB, "req-level-low", 0)))["state"]);

        // Not known (signed in before the level was recorded): nothing held, and T3's refusal is Rhythm's words, on the page
        // and in the record; the question still waits.
        await Scoped.Execute(fixture.Source, "UPDATE connector_connections SET settings=settings-'level' WHERE id=@c", ("c", c.Id));
        Assert.True((bool)(await Asked(s, FakeT3.Lead))["answerable"]!);
        var refused = await Act(s, d, Answer(c, FakeT3.Lead, "req-level-lead", 0));
        const string Words = "Not answered: T3 refused it: this session runs at Full access, above Rhythm's T3 sign-in. It needs a Full access sign-in: "
            + "sign in again in Settings → Connections and choose Full access.";
        Assert.Equal(("refused", FakeT3.ModeRefused, Words), ((string?)refused["state"], (string?)refused["code"], (string?)refused["reason"]));
        Assert.Equal(Words, await Scoped.Scalar(fixture.Source, "SELECT reason FROM agent_actions WHERE question='req-level-lead'"));
        Assert.Equal("pending", t3.Threads[FakeT3.Lead].Questions.Single().Status);
        await s.Runtime.ObserveAll(default);
        await s.Runtime.ObserveAll(default);
        Assert.Equal(1, Responds(t3, FakeT3.Lead));
        Assert.Equal("req-level-lead", (string?)(await Asked(s, FakeT3.Lead))["request"]);
    }
}

// A hand-off session runs at Full access: below it, Continue in T3 is not offered, with why, and nothing starts.
public sealed partial class AgentTeamDatabaseTests
{
    [PostgresFact] public async Task Continue_in_T3_needs_a_Full_access_sign_in()
    {
        await Clean();
        var t3 = new FakeT3 { Level = "auto-accept-edits" };
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        var note = await Note(s, "OPEN hand-off from DEMO desk - demo-agent: DEMO plan the shelves", "handoff");
        var personal = (await Team(s))["personal"]!;
        Assert.Equal((false, "not_ready", T3Runtime.FullAccessLaunch), ((bool)personal["ok"]!, (string?)personal["state"], (string?)personal["reason"]));
        Assert.Equal(T3Runtime.FullAccessLaunch, await Refused(s, d, "handoff", new { note = note.Id, revision = note.Revision, how = "t3", request = Guid.NewGuid() }));
        Assert.Empty(t3.Launches);
        Assert.Equal(0L, await Count("SELECT count(*) FROM handoff_pickups"));
        Assert.Equal(0L, await Count("SELECT count(*) FROM agent_actions"));
        // Copy for another app needs no T3 session.
        Assert.Equal("confirmed", (string?)(await Act(s, d, "handoff", new { note = note.Id, revision = note.Revision, how = "copy" }))["state"]);

        // Signed in again at Full access: offered, and continued once.
        var (id, url, _, _) = await s.Runtime.Reauthorize(c.Id, null, default);
        await s.Runtime.FinishSignIn(id, t3.Approve(url, level: "full-access"), s.App, default);
        var other = await Note(s, "OPEN hand-off from DEMO desk - demo-agent: DEMO plan the hooks", "handoff");
        Assert.True((bool)(await Team(s))["personal"]!["ok"]!);
        Assert.NotNull((string?)(await Act(s, d, "handoff", new { note = other.Id, revision = other.Revision, how = "t3", request = Guid.NewGuid() }))["thread"]);
        Assert.Equal("full-access", (string?)Assert.Single(t3.Launches)["runtimeMode"]);
    }
}

// A database test that also runs a starter page's code in Node.
public sealed class PostgresNodeFactAttribute : FactAttribute
{
    public PostgresNodeFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RHYTHM_TEST_DB")))
            Skip = "NOT RUN: needs a disposable Postgres with pgvector; run sh engine/test-db.sh (or set RHYTHM_TEST_DB, see DatabaseTests.cs).";
        else if (SessionHookTests.Node is null)
            Skip = "NOT RUN: needs node on the PATH; the starter page's code runs in Node.";
    }
}

// Dispatch and Grill it below Full access: a launch that asks for Full access is held with why, said once, and sent once a
// sign-in again at Full access allows it; a project rule's lower mode is sent, and T3's refusal of it reads in Rhythm's words.
public sealed partial class DispatchTests
{
    static async Task SignInAgain(Stack s, FakeT3 t3, Connection c, string level)
    {
        var (id, url, _, _) = await s.Runtime.Reauthorize(c.Id, null, default);
        await s.Runtime.FinishSignIn(id, t3.Approve(url, level: level), s.App, default);
    }

    async Task<Guid> HeldLead(Stack s, Guid board, string words)
    {
        var item = await Work(s, words);
        await Receipt(s, board, $"dispatch/1 {Demo} +{item}");
        await Appoint(s, Demo);
        await s.Dispatch.Tick(default);
        return item;
    }

    async Task<string> LeadLine() => (string)(await MemoryRows.Scalar(fixture.Source,
        "SELECT state||'|'||coalesce(waiting,'-')||'|'||(waiting_until IS NULL)::text FROM dispatch_leads WHERE state<>'closed'"))!;

    // What a starter page's card draws for a ticket's work.dispatch: style.html's own dispatchLine, run in Node on the
    // view's fields as the feed gives them. (The card draws it in the warning style when next is person.)
    static string CardLine(JsonObject view)
    {
        var style = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "engine", "src", "Cli", "Starter", "style.html"));
        const string Script = """
            const src = require("fs").readFileSync(process.argv[1], "utf8");
            const found = src.match(/  function dispatchLine\(w\) \{[\s\S]*?\n  \}/);
            if (!found) throw new Error("no dispatchLine in style.html");
            const dispatchLine = new Function(found[0] + "; return dispatchLine;")();
            let input = "";
            process.stdin.on("data", (d) => (input += d)).on("end", () => process.stdout.write(dispatchLine({ dispatch: JSON.parse(input) })));
            """;
        var start = new ProcessStartInfo(SessionHookTests.Node!) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-e");
        start.ArgumentList.Add(Script);
        start.ArgumentList.Add(style);
        using var node = Process.Start(start)!;
        node.StandardInput.Write(view.ToJsonString());
        node.StandardInput.Close();
        var line = node.StandardOutput.ReadToEnd();
        var error = node.StandardError.ReadToEnd();
        node.WaitForExit();
        Assert.True(node.ExitCode == 0, error);
        return line;
    }

    [PostgresNodeFact] public async Task A_leads_Full_access_launch_waits_for_a_Full_access_sign_in_and_says_why_once()
    {
        await Clean();
        var t3 = new FakeT3 { Level = "auto" };
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        Assert.Equal("below-full", T3Runtime.Level(c));
        var item = await HeldLead(s, board, "Mend the trellis.");
        // Not sent: the lead waits, launching, with why; its ticket shows who acts next and why; one log line says it.
        Assert.Empty(t3.Launches);
        Assert.Equal($"launching|{T3Runtime.FullAccessLaunch}|true", await LeadLine());
        var view = (await s.Store.Views([item], default))[item];
        Assert.Equal(("launching", "lead", T3Runtime.FullAccessLaunch), ((string?)view["state"], (string?)view["next"], (string?)view["reason"]));
        // Its Projects card draws it as any ticket whose lead has not started, in the plain style: no lead session exists,
        // so nothing waits behind a question to the person.
        Assert.Equal("Handed to its lead", CardLine(view));
        Assert.NotEqual("person", (string?)view["next"]);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE event='waiting' AND reason=@r", ("r", T3Runtime.FullAccessLaunch)));
        // Agent Team's timeline shows that line as the person's to act on, not as a usage limit.
        Assert.Equal(("wait", T3Runtime.FullAccessLaunch), AgentTeam.EventWords("waiting", "on", T3Runtime.FullAccessLaunch));
        Assert.Equal("limit", AgentTeam.EventWords("waiting", "on", "Waits for a model until 18:00").Tone);
        // Two more passes: no launch, no second line, the lead and its ticket as they were.
        await Pass(s);
        await Pass(s);
        Assert.Empty(t3.Launches);
        Assert.Equal($"launching|{T3Runtime.FullAccessLaunch}|true", await LeadLine());
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE event='waiting' AND reason=@r", ("r", T3Runtime.FullAccessLaunch)));
        Assert.NotNull(await LeadOf(item));

        // Signed in again at Full access: the next pass launches it at Full access, once.
        await SignInAgain(s, t3, c, "full-access");
        await Pass(s);
        var launch = Assert.Single(t3.Launches);
        Assert.Equal("full-access", (string?)launch["runtimeMode"]);
        Assert.StartsWith("running|-|", await LeadLine());
        Assert.NotNull(await LeadThread(item));
        await Pass(s);
        await Pass(s);
        Assert.Single(t3.Launches);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE event='waiting'"));
    }

    // An install upgraded from before the level was recorded: its sign-in was made earlier, so it has none.
    // Nothing is held: HeldLaunch is null, Grill it and Continue in T3 are offered, and a lead's Full access launch goes out
    // (no waiting line, the lead running), once.
    [PostgresFact] public async Task A_sign_in_with_no_recorded_level_holds_nothing()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        await s.Runtime.Map(c.Id, FakeT3.OtherProject, AgentTeam.Handoffs, new HashSet<string> { Demo, AgentTeam.Handoffs }, s.App, default);
        await MemoryRows.Run(fixture.Source, "UPDATE connector_connections SET settings=settings-'level' WHERE id=@c", ("c", c.Id));
        c = (await s.Host.Store.Connection(c.Id, default))!;
        Assert.Equal(("operate", (string?)null, (string?)null), (T3Runtime.Access(c), T3Runtime.Level(c), (string?)c.Settings["level"]));
        Assert.Null(T3Runtime.HeldLaunch(c, "full-access"));
        Assert.False(T3Runtime.AboveSignIn(c, "full-access"));

        await SetGrill(GrillWords);
        var ticket = await Work(s, "Plan the pond.");
        var (feeds, _) = await Pages(s);
        var page = await Starter(s, "projects");
        var grill = GrillOf(await Card(feeds, s, page, ticket))!;
        Assert.Equal((true, (string?)null), ((bool)grill["ok"]!, (string?)grill["reason"]));
        var personal = (await feeds.Read(s.App, [new DashboardFeed("team", "team", null!)], false, default))["feeds"]!["team"]!["personal"]!;
        Assert.Equal((true, "ready", (string?)null), ((bool)personal["ok"]!, (string?)personal["state"], (string?)personal["reason"]));

        var item = await HeldLead(s, board, "Edge the pond.");
        Assert.Equal("full-access", (string?)Assert.Single(t3.Launches)["runtimeMode"]);
        Assert.StartsWith("running|-|", await LeadLine());
        Assert.NotNull(await LeadThread(item));
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE event='waiting'"));
        await Pass(s);
        await Pass(s);
        Assert.Single(t3.Launches);
        Assert.StartsWith("running|-|", await LeadLine());
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE event='waiting'"));
    }

    [PostgresFact] public async Task A_project_rules_lower_mode_is_sent_below_Full_access_and_T3s_refusal_reads_in_Rhythms_words()
    {
        await Clean();
        var t3 = new FakeT3 { Level = "auto" };
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        // The project exists once a ticket is filed in it; its rule asks its leads for less than Full access.
        await Work(s, "Name the garden.", state: "backlog");
        var project = (await s.Store.ProjectsNamed(Demo, default)).Single();
        await new WorkStore(fixture.Source).SetRules(await Operator(), c.Id, project, null, null, null, "auto-accept-edits", default);
        var item = await HeldLead(s, board, "Prune the hedge.");
        Assert.Equal("auto-accept-edits", (string?)Assert.Single(t3.Launches)["runtimeMode"]);
        Assert.StartsWith("running|-|", await LeadLine());
        await Pass(s);
        await Pass(s);
        Assert.Single(t3.Launches);
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE event='waiting'"));

        // A rule above the sign-in (Auto under Supervised) is sent too: T3 refuses it, and the lead closes with Rhythm's words.
        await Clean();
        t3 = new FakeT3 { Level = "approval-required" };
        s = await Start(t3);
        (c, board) = await Pooled(s, t3);
        await Work(s, "Name the yard.", state: "backlog");
        project = (await s.Store.ProjectsNamed(Demo, default)).Single();
        await new WorkStore(fixture.Source).SetRules(await Operator(), c.Id, project, null, null, null, "auto", default);
        item = await HeldLead(s, board, "Rake the leaves.");
        // Sent once, refused by T3 before it started anything.
        Assert.Empty(t3.Launches);
        Assert.Single(t3.Calls, x => x == "t3_thread_launch");
        Assert.Equal("T3 refused the launch: it asks for Auto, above Rhythm's T3 sign-in. It needs an Auto sign-in: sign in again in Settings → Connections and choose Auto.",
            (string?)await MemoryRows.Scalar(fixture.Source, "SELECT reason FROM dispatch_leads WHERE state='closed' ORDER BY created_at DESC LIMIT 1"));
        Assert.Null(await LeadOf(item));
    }

    [PostgresFact] public async Task Grill_at_its_leads_Full_access_needs_a_Full_access_sign_in()
    {
        await Clean();
        var t3 = new FakeT3 { Level = "auto" };
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        await SetGrill(GrillWords);
        var ticket = await Work(s, "Plan the herb bed.");
        var (feeds, writer) = await Pages(s);
        var page = await Starter(s, "projects");
        var grill = GrillOf(await Card(feeds, s, page, ticket))!;
        Assert.Equal((false, T3Runtime.FullAccessLaunch), ((bool)grill["ok"]!, (string?)grill["reason"]));
        var before = await Untouched(ticket);
        Assert.Equal(T3Runtime.FullAccessLaunch, await GrillRefused(writer, s, page, new { work = ticket, request = Guid.NewGuid() }));
        Assert.Empty(t3.Launches);
        Assert.Equal(0L, await Count("SELECT count(*) FROM work_grills"));
        Assert.Equal(0L, await Count("SELECT count(*) FROM agent_actions WHERE verb='launch'"));
        Assert.Equal(before, await Untouched(ticket));

        // At a lower mode the project's rules set, it is sent at that mode.
        var project = (await s.Store.ProjectsNamed(Demo, default)).Single();
        await new WorkStore(fixture.Source).SetRules(await Operator(), c.Id, project, null, null, null, "auto", default);
        Assert.True((bool)GrillOf(await Card(feeds, s, page, ticket))!["ok"]!);
        await Send(writer, s, page, "grill", new { work = ticket, request = Guid.NewGuid() });
        Assert.Equal("auto", (string?)Assert.Single(t3.Launches)["runtimeMode"]);
    }
}
