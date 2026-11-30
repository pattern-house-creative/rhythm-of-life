using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge;
using Knowledge.Adapters;
using Knowledge.Connectors;
using Knowledge.Relationships;
using Npgsql;

namespace Knowledge.Tests;

// Questions under Needs you (docs/dev/agent-team.md#questions-in-a-thread), through the engine's own paths on a real
// database and the fake T3: an agent asks in its own thread and T3 holds the question; the minute pass reads it from T3
// into a snapshot kept in memory only; Agent Team's team feed shows it first under Needs you, with who asks and Open in
// T3; an answer from the page is checked against T3 again, recorded as an action with T3's request id, sent once and
// never sent again; and nothing of a question or its answer is kept. Every thread, question and option is fictional.
[Collection(SharedStateCollection.Name)]
public sealed partial class QuestionTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>, IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "rhythm-questions-" + Guid.NewGuid().ToString("N")[..8]);
    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    sealed record Stack(ConnectorHost Host, AdapterRegistry Registry, Database Db, RelationshipHost Map, DashboardStore Dashboards, Guid App, Guid House)
    {
        public T3Runtime Runtime => Host.Runtime;
        public DashboardWriter Writer => new(Map, Dashboards, Registry);
    }

    async Task<Stack> Start(FakeT3 t3)
    {
        var config = TestSettings.Use();
        var host = new ConnectorHost(new ConnectorClient(), Path.Combine(root, "data"), new T3Client(t3.Handler), new T3SignIn(t3.Handler));
        host.Configure(new(new("connectors", new Dictionary<string, object?>()), config, fixture.Db, new Archive(Path.Combine(root, "archive"))));
        var registry = new AdapterRegistry([host]);
        host.Registry = registry;
        var db = new Database(fixture.Source, registry.Policies(config));
        var principals = new Principals(fixture.Source);
        var graph = await principals.System(Principals.GraphName, default);
        var map = new RelationshipHost(db, () => RelationshipHostConfiguration.From(config, graph, Path.Combine(root, "state")),
            c => new CatalogRelationshipSource(c, registry, (wanted, ct) => CatalogReader.Inventory(db, c.Principal, wanted, ct)), registry);
        return new(host, registry, db, map, new DashboardStore(fixture.Source), (await principals.SyncApp(Principals.NewToken(), default))!.Value,
            await Scoped.Principal(fixture.Source, "questions-house-" + Guid.NewGuid().ToString("N")[..6], "harness"));
    }

    async Task Clean() => await Scoped.Execute(fixture.Source, """
        DELETE FROM handoff_pickups; DELETE FROM dispatch_log; DELETE FROM memory_work_claims;
        DELETE FROM work_receipts; DELETE FROM work_lanes; DELETE FROM work_approvals; DELETE FROM dispatch_leads; DELETE FROM dispatch_settings;
        DELETE FROM agent_actions; DELETE FROM agent_turns; DELETE FROM agent_threads;
        DELETE FROM connector_requests; DELETE FROM connector_events; DELETE FROM connector_connections;
        """);

    // A connection to the fake environment: its project A mapped to agent-demo, its project B to agent-handoffs (the
    // personal project), actions on, observed once.
    static async Task<Connection> Connect(Stack s, FakeT3 t3)
    {
        var (id, url, _, _) = await s.Runtime.StartSignIn(FakeT3.Origin, RhythmConfig.Household, "DEMO T3", null, null, default);
        var c = await s.Runtime.FinishSignIn(id, t3.Approve(url), s.App, default);
        await s.Runtime.Map(c.Id, FakeT3.MappedProject, "agent-demo", new HashSet<string> { "agent-demo", AgentTeam.Handoffs }, s.App, default);
        await s.Runtime.Map(c.Id, FakeT3.OtherProject, AgentTeam.Handoffs, new HashSet<string> { "agent-demo", AgentTeam.Handoffs }, s.App, default);
        await s.Host.SetMode(c.Id, Connection.Operate, s.App, default);
        await s.Runtime.ObserveAll(default);
        return (await s.Host.Store.Connection(c.Id, default))!;
    }

    async Task<(Guid Id, int Version)> Dashboard(Stack s)
    {
        var draft = new DashboardDraft("Agents", "", "<p>Agents</p>", [new("team", "team", null!), new("sessions", "sessions", null!)], "First version.",
            [.. AgentTeam.Verbs.Select(v => new DashboardWrite(v, "team", Verb: v))]);
        Assert.Null(draft.Problem());
        var (id, version) = await s.Dashboards.Save(s.House, null, null, draft, [], "First version.", default);
        await s.Dashboards.AllowEdits(s.App, id, version, true, default);
        return (id, version);
    }

    static async Task<JsonObject> Act(Stack s, (Guid Id, int Version) d, object change) =>
        JsonNode.Parse(await s.Writer.Write(s.App, d.Id, d.Version, "answer", JsonSerializer.SerializeToElement(change), default))!["action"]!.AsObject();

    static async Task<string> Refused(Stack s, (Guid Id, int Version) d, object change)
    {
        var e = await Record.ExceptionAsync(() => s.Writer.Write(s.App, d.Id, d.Version, "answer", JsonSerializer.SerializeToElement(change), default));
        return Assert.IsType<DashboardWriteRefused>(e).Message;
    }

    // The page's question write: the connection, the thread, T3's request id, the chosen option's place and its own id.
    static object Answer(Connection c, string thread, string question, int choice, Guid? request = null) =>
        new { connection = c.Id, thread, question, choice, request = request ?? Guid.NewGuid() };

    async Task<JsonObject> Team(Stack s, Guid? reader = null) =>
        (await new DashboardFeeds(s.Db, s.Map, s.Registry, MemoryToolSettings.With("tools: on, work: on")).Read(reader ?? s.App, [new("team", "team", null!)], false, default))
            ["feeds"]!["team"]!.AsObject();

    async Task<JsonArray> Questions(Stack s, Guid? reader = null) => (await Team(s, reader))["questions"]!.AsArray();

    async Task<JsonObject> Asked(Stack s, string thread) => Assert.Single(await Questions(s), q => (string?)q!["thread"] == thread)!.AsObject();

    async Task<(Guid Id, int Revision)> Work(Stack s, string words, string state = "active")
    {
        var w = (await new MemoryStore(fixture.Source).CreateWork(s.House, new("DEMO: " + words, Project: "agent-demo"), "task", state, null, null,
            MemoryLogins.Mcp, default)).Write;
        return (w.Id, w.Revision);
    }

    // This T3 dispatches (its orchestrator the fake's manual thread); a lead of agent-demo in the fake's lead thread holds
    // the work item's approval, and its worker, in the fake's child thread, works it in a lane under a live claim.
    // The worker claims it under its dispatch label, as a dispatched worker does (dispatch's claim check takes it).
    async Task Dispatched(Connection c, Guid work) => await Scoped.Execute(fixture.Source, """
        INSERT INTO dispatch_settings(connection_id,mode,orchestrator) VALUES(@c,'paused',@orch) ON CONFLICT(connection_id) DO NOTHING;
        INSERT INTO dispatch_leads(id,connection_id,project_id,title,thread,state,source)
          SELECT @l,@c,m.project_id,'DEMO lead',@lead,'running','orchestrator' FROM memories m WHERE m.id=@i;
        INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,lead,handed_at)
          SELECT m.id,m.project_id,@g,'owner',m.revision,@l,now() FROM memories m WHERE m.id=@i;
        INSERT INTO work_lanes(project_id,branch,tickets,threads,connection_id) SELECT m.project_id,'t3/demo-question',ARRAY[m.id],ARRAY[@worker],@c FROM memories m WHERE m.id=@i;
        INSERT INTO memory_work_claims(memory_id,claim_id,label,claimed_by,channel,claimed_at,expires_at)
          SELECT @i,gen_random_uuid(),'T3 dispatch/'||@g::text||'/demo-worker - alpha',e.principal_id,'mcp',now(),now()+interval '1 hour'
          FROM memory_events e WHERE e.memory_id=@i AND e.event='created' LIMIT 1;
        """, ("l", Guid.NewGuid()), ("g", Guid.NewGuid()), ("c", c.Id), ("lead", FakeT3.Lead), ("worker", FakeT3.Child), ("i", work), ("orch", FakeT3.Manual));

    static JsonObject Two(string words) => FakeT3.Item(words, ("Teal (Recommended)", "A cool colour", null), ("Amber", null, null));

    async Task<long> Count(string sql, params (string, object?)[] args) => Convert.ToInt64(await Scoped.Scalar(fixture.Source, sql, args));
    static int Responds(FakeT3 t3, string thread) => t3.Pending.Count(p => p.Action == "respond" && p.Thread == thread);

    // The requests T3 holds of a session, as the sessions feed counts them.
    static async Task<int> PendingOn(Stack s, string thread) =>
        (int)(await s.Runtime.Feed(null, default))["sessions"]!.AsArray().Single(x => (string?)x!["thread"] == thread)!["pendingRequests"]!;

    // An answer whose outcome is unknown is read back two minutes after it was sent: this one was sent that long ago.
    async Task SentLongAgo(string question) => await Scoped.Execute(fixture.Source,
        "UPDATE agent_actions SET created_at=created_at-interval '3 minutes',sent_at=sent_at-interval '3 minutes' WHERE question=@q", ("q", question));

    [PostgresFact] public async Task A_question_T3_holds_shows_under_needs_you_with_its_role_ticket_project_and_link()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        await new MemoryStore(fixture.Source).Create(s.House, new("DEMO hand-off note", Tags: ["handoff"], Project: AgentTeam.Handoffs), MemoryLogins.Mcp, default);
        var work = await Work(s, "fit the shed door");
        await Dispatched(c, work.Id);
        // Five threads ask: a worker, its lead, a personal session, the orchestrator and a session started by hand.
        foreach (var (thread, minutes) in new[] { (FakeT3.Child, 50), (FakeT3.Lead, 40), (FakeT3.Unmapped, 30), (FakeT3.Manual, 20), (FakeT3.TwinA, 10) })
        {
            t3.Ask(thread, "req-" + thread, Two($"DEMO question of {thread}?"));
            t3.Threads[thread].Updated = DateTimeOffset.UtcNow.AddMinutes(-minutes);
        }
        await s.Runtime.ObserveAll(default);
        var questions = await Questions(s);
        // Longest waiting first.
        Assert.Equal([FakeT3.Child, FakeT3.Lead, FakeT3.Unmapped, FakeT3.Manual, FakeT3.TwinA], questions.Select(q => (string)q!["thread"]!));
        Assert.Equal(["worker", "lead", "personal", "orchestrator", "session"], questions.Select(q => (string)q!["role"]!));
        var worker = questions[0]!;
        Assert.Equal((work.Id.ToString("D"), "DEMO: fit the shed door", "agent-demo"), ((string?)worker["work"], (string?)worker["title"], (string?)worker["project"]));
        Assert.StartsWith("memory:", (string?)worker["graphId"]);
        var lead = questions[1]!;
        Assert.Equal(((string?)null, "DEMO project lead", "agent-demo"), ((string?)lead["work"], (string?)lead["title"], (string?)lead["project"]));
        Assert.Equal((c.Id.ToString("D"), "req-" + FakeT3.Lead), ((string?)lead["connection"], (string?)lead["request"]));
        Assert.Equal(T3Runtime.Instant(t3.Threads[FakeT3.Lead].Updated), (string?)lead["since"]);
        Assert.Equal($"{T3Runtime.DefaultApp}/threads/{t3.Environment}/{FakeT3.Lead}", (string?)lead["link"]);
        var item = lead["items"]!.AsArray().Single()!;
        Assert.Equal(($"DEMO question of {FakeT3.Lead}?", "DEMO", false, true),
            ((string?)item["question"], (string?)item["header"], (bool)item["multiSelect"]!, (bool)item["allowsText"]!));
        // T3's description under its label; none where it only repeats the label.
        Assert.Equal(new (string, string?)[] { ("Teal (Recommended)", "A cool colour"), ("Amber", null) },
            item["options"]!.AsArray().Select(o => ((string)o!["label"]!, (string?)o["description"])));
        Assert.Equal((true, (string?)null), ((bool)lead["answerable"]!, (string?)lead["reason"]));
        Assert.Equal((AgentTeam.Handoffs, "DEMO elsewhere"), ((string?)questions[2]!["project"], (string?)questions[2]!["title"]));
        Assert.All(questions, q => Assert.True((bool)q!["answerable"]!));
    }

    [PostgresFact] public async Task Only_threads_with_a_pending_request_are_asked_and_each_question_is_read_once_while_it_waits()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Connect(s, t3);
        // Nothing waits: the pass asks nothing.
        Assert.Empty(t3.Pending);
        t3.Ask(FakeT3.Lead, "req-a", Two("DEMO first?"));
        t3.Ask(FakeT3.Child, "req-b", Two("DEMO second?"));
        await s.Runtime.ObserveAll(default);
        await s.Runtime.ObserveAll(default);
        Assert.Equal(4, t3.Pending.Count(p => p.Action == "list"));
        Assert.Equal(2, t3.Pending.Count(p => p.Action == "read"));
        Assert.All(t3.Pending, p => Assert.Contains(p.Thread, new[] { FakeT3.Lead, FakeT3.Child }));
        Assert.Equal(2, (await Questions(s)).Count);
    }

    [PostgresFact] public async Task A_question_answered_withdrawn_or_gone_in_T3_leaves_needs_you_at_the_next_pass()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Connect(s, t3);
        var answered = t3.Ask(FakeT3.Lead, "req-answered", Two("DEMO answered in T3?"));
        var interrupted = t3.Ask(FakeT3.Child, "req-interrupted", Two("DEMO interrupted?"));
        t3.Ask(FakeT3.TwinA, "req-gone", Two("DEMO thread archived away?"));
        await s.Runtime.ObserveAll(default);
        Assert.Equal(3, (await Questions(s)).Count);
        // Answered in T3, its turn interrupted, its thread no longer listed: gone at the next pass, without a call.
        answered.Status = "resolved";
        interrupted.Status = "cancelled";
        t3.Threads.Remove(FakeT3.TwinA);
        var calls = t3.Pending.Count;
        await s.Runtime.ObserveAll(default);
        Assert.Empty(await Questions(s));
        Assert.Equal(calls, t3.Pending.Count);
        Assert.Empty(s.Runtime.Asking());
        // A failed list keeps what the thread had; T3 no longer having the thread drops it.
        t3.Ask(FakeT3.Manual, "req-kept", Two("DEMO kept?"));
        await s.Runtime.ObserveAll(default);
        Assert.Single(await Questions(s));
        t3.PendingFailure = "unavailable";
        await s.Runtime.ObserveAll(default);
        Assert.Equal("req-kept", (string?)(await Asked(s, FakeT3.Manual))["request"]);
        t3.PendingFailure = "thread_not_found";
        await s.Runtime.ObserveAll(default);
        Assert.Empty(await Questions(s));
    }

    [PostgresFact] public async Task An_answer_reaches_the_thread_once_with_the_options_value_or_label_and_the_thread_carries_on()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        var colour = t3.Ask(FakeT3.Lead, "req-colour", FakeT3.Item("DEMO which colour?", ("Teal", "A cool colour", "teal"), ("Amber", null, null)));
        await s.Runtime.ObserveAll(default);
        Assert.Single(await Questions(s));
        var answer = await Act(s, d, Answer(c, FakeT3.Lead, "req-colour", 0));
        Assert.Equal(("answer", "confirmed", "Answer sent · DEMO project lead carries on"), ((string?)answer["verb"], (string?)answer["state"], (string?)answer["summary"]));
        // T3 got the option's value, under the question's id; the question leaves Needs you at once and the run goes on.
        Assert.Equal("""{"DEMO which colour?":"teal"}""", colour.Answers!.ToJsonString());
        Assert.Equal(1, Responds(t3, FakeT3.Lead));
        Assert.Empty(await Questions(s));
        Assert.Equal(("running", "running"), (t3.Threads[FakeT3.Lead].Status, t3.Threads[FakeT3.Lead].Runs[^1].Status));
        // The session's held-request count goes down with it, before the next listing: no row for a request T3 holds.
        Assert.Equal(0, await PendingOn(s, FakeT3.Lead));
        // Recorded with T3's request id and its sequence, by the person, from the page's version.
        Assert.Equal("answer|confirmed|req-colour|req-colour|101|" + d.Id.ToString("D") + "|" + d.Version, await Scoped.Scalar(fixture.Source, """
            SELECT concat_ws('|',verb,state,question,receipt->>'question',receipt->>'sequence',dashboard_id,dashboard_version) FROM agent_actions WHERE verb='answer'
            """));
        // An option with no value is answered with its label.
        var size = t3.Ask(FakeT3.Child, "req-size", FakeT3.Item("DEMO which size?", ("Small", null, null), ("Large", null, null)));
        await s.Runtime.ObserveAll(default);
        Assert.Equal("confirmed", (string?)(await Act(s, d, Answer(c, FakeT3.Child, "req-size", 1)))["state"]);
        Assert.Equal("""{"DEMO which size?":"Large"}""", size.Answers!.ToJsonString());
    }

    [PostgresFact] public async Task No_answer_is_sent_twice()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        t3.Ask(FakeT3.Lead, "req-once", Two("DEMO once?"));
        await s.Runtime.ObserveAll(default);
        var first = Guid.NewGuid();
        Assert.Equal("confirmed", (string?)(await Act(s, d, Answer(c, FakeT3.Lead, "req-once", 0, first)))["state"]);
        // The same request id again (a second click): answered from its record, nothing sent.
        Assert.Equal("confirmed", (string?)(await Act(s, d, Answer(c, FakeT3.Lead, "req-once", 0, first)))["state"]);
        Assert.Equal("That request id belongs to another action.", await Refused(s, d, Answer(c, FakeT3.Lead, "req-once", 1, first)));
        // Another request id after it: T3 no longer waits.
        Assert.Equal(T3Runtime.AnsweredElsewhere, await Refused(s, d, Answer(c, FakeT3.Lead, "req-once", 1)));
        Assert.Equal(1, Responds(t3, FakeT3.Lead));

        // Two pages at once: one answer is recorded and sent, the other is refused.
        t3.Ask(FakeT3.Child, "req-race", Two("DEMO two pages?"));
        await s.Runtime.ObserveAll(default);
        async Task<string?> Try(object change)
        {
            try { await s.Writer.Write(s.App, d.Id, d.Version, "answer", JsonSerializer.SerializeToElement(change), default); return null; }
            catch (DashboardWriteRefused e) { return e.Message; }
        }
        var both = await Task.WhenAll(Try(Answer(c, FakeT3.Child, "req-race", 0)), Try(Answer(c, FakeT3.Child, "req-race", 1)));
        Assert.Single(both, r => r is null);
        Assert.Contains(both.Single(r => r is not null), new[] { T3Runtime.OnItsWay, T3Runtime.AnsweredElsewhere });
        Assert.Equal(1, Responds(t3, FakeT3.Child));
        Assert.Equal(1L, await Count("SELECT count(*) FROM agent_actions WHERE question='req-race'"));

        // Answered in T3 first, then from the page: refused, nothing recorded or sent.
        var inT3 = t3.Ask(FakeT3.TwinA, "req-in-t3", Two("DEMO answered in T3 first?"));
        await s.Runtime.ObserveAll(default);
        inT3.Status = "resolved";
        Assert.Equal(T3Runtime.AnsweredElsewhere, await Refused(s, d, Answer(c, FakeT3.TwinA, "req-in-t3", 0)));
        Assert.Equal(0, Responds(t3, FakeT3.TwinA));
        Assert.Equal(0L, await Count("SELECT count(*) FROM agent_actions WHERE question='req-in-t3'"));
    }

    [PostgresFact] public async Task An_answer_to_a_question_answered_elsewhere_withdrawn_or_in_a_gone_thread_is_refused_and_records_nothing()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        var answered = t3.Ask(FakeT3.Lead, "req-answered", Two("DEMO answered?"));
        var cancelled = t3.Ask(FakeT3.Child, "req-cancelled", Two("DEMO cancelled?"));
        t3.Ask(FakeT3.TwinA, "req-gone", Two("DEMO gone?"));
        await s.Runtime.ObserveAll(default);
        answered.Status = "resolved";
        cancelled.Status = "cancelled";
        t3.Threads.Remove(FakeT3.TwinA);
        Assert.Equal(T3Runtime.AnsweredElsewhere, await Refused(s, d, Answer(c, FakeT3.Lead, "req-answered", 0)));
        Assert.Equal(T3Runtime.Withdrawn, await Refused(s, d, Answer(c, FakeT3.Child, "req-cancelled", 0)));
        Assert.Equal(T3Runtime.ThreadGone, await Refused(s, d, Answer(c, FakeT3.TwinA, "req-gone", 0)));
        // Not found on a thread that exists: no longer waited on either.
        Assert.Equal(T3Runtime.Withdrawn, await Refused(s, d, Answer(c, FakeT3.Manual, "req-never-asked", 0)));
        Assert.Equal(0L, await Count("SELECT count(*) FROM agent_actions WHERE verb='answer'"));
        Assert.DoesNotContain(t3.Pending, p => p.Action == "respond");
        Assert.Empty(await Questions(s));

        // T3 refuses it as it answers: recorded with T3's code and words, and the question can be answered again.
        t3.Ask(FakeT3.TwinB, "req-refused", Two("DEMO refused?"));
        await s.Runtime.ObserveAll(default);
        t3.RespondRefusal = "The provider for this project is disabled.";
        var failed = await Act(s, d, Answer(c, FakeT3.TwinB, "req-refused", 0));
        // The page hears T3's words; the record keeps Rhythm's own and T3's code.
        Assert.Equal(("failed", "orchestration_error", "Not answered: The provider for this project is disabled."),
            ((string?)failed["state"], (string?)failed["code"], (string?)failed["reason"]));
        Assert.Equal("Not answered: T3 refused it (orchestration_error).", await Scoped.Scalar(fixture.Source,
            "SELECT reason FROM agent_actions WHERE question='req-refused'"));
        // A provider session T3 can't find leaves the request pending: refused, never taken as withdrawn, and still shown.
        t3.RespondRefusal = "Provider session demo-provider-session was not found.";
        var lost = await Act(s, d, Answer(c, FakeT3.TwinB, "req-refused", 0));
        Assert.Equal(("failed", "orchestration_error"), ((string?)lost["state"], (string?)lost["code"]));
        Assert.Equal("req-refused", (string?)(await Asked(s, FakeT3.TwinB))["request"]);
        t3.RespondRefusal = "Runtime request req-refused is resolved.";
        var late = await Act(s, d, Answer(c, FakeT3.TwinB, "req-refused", 1));
        Assert.Equal(("refused", "answered", T3Runtime.AnsweredElsewhere), ((string?)late["state"], (string?)late["code"], (string?)late["reason"]));
        t3.RespondRefusal = null;
        Assert.Equal("confirmed", (string?)(await Act(s, d, Answer(c, FakeT3.TwinB, "req-refused", 0)))["state"]);
    }

    [PostgresFact] public async Task T3_unreachable_before_sending_refuses_and_a_lost_answer_is_settled_by_reading_never_by_sending()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        var lost = t3.Ask(FakeT3.Lead, "req-lost", Two("DEMO lost after T3 applied it?"));
        await s.Runtime.ObserveAll(default);
        t3.Down = true;
        Assert.Equal(T3Runtime.Unreachable, await Refused(s, d, Answer(c, FakeT3.Lead, "req-lost", 0)));
        t3.Down = false;
        Assert.Equal(0L, await Count("SELECT count(*) FROM agent_actions WHERE verb='answer'"));

        // Lost after T3 applied it: unknown, then the read-back finds T3 no longer waits.
        t3.DropNextAnswer = true;
        var unknown = await Act(s, d, Answer(c, FakeT3.Lead, "req-lost", 0));
        Assert.Equal(("unknown", T3Runtime.LostAnswer), ((string?)unknown["state"], (string?)unknown["reason"]));
        Assert.Equal("resolved", lost.Status);
        // Not read back at once (T3 may still be applying it): only two minutes after it was sent.
        await s.Runtime.Reconcile(default);
        Assert.Equal("unknown", await Scoped.Scalar(fixture.Source, "SELECT state FROM agent_actions WHERE question='req-lost'"));
        await SentLongAgo("req-lost");
        await s.Runtime.Reconcile(default);
        Assert.Equal("confirmed|no longer pending|T3 no longer holds the question.", await Scoped.Scalar(fixture.Source,
            "SELECT concat_ws('|',state,receipt->>'observed',reason) FROM agent_actions WHERE question='req-lost'"));

        // Lost before T3 applied it: unknown, a second answer meanwhile is refused, the read-back finds the question still
        // waiting, and a new answer is then accepted.
        var dropped = t3.Ask(FakeT3.Child, "req-dropped", Two("DEMO lost on its way?"));
        await s.Runtime.ObserveAll(default);
        t3.DropNextRequest = true;
        Assert.Equal("unknown", (string?)(await Act(s, d, Answer(c, FakeT3.Child, "req-dropped", 1)))["state"]);
        Assert.Equal("pending", dropped.Status);
        Assert.Equal(T3Runtime.OnItsWay, await Refused(s, d, Answer(c, FakeT3.Child, "req-dropped", 0)));
        await SentLongAgo("req-dropped");
        await s.Runtime.Reconcile(default);
        Assert.Equal("refused|not_delivered", await Scoped.Scalar(fixture.Source, "SELECT concat_ws('|',state,code) FROM agent_actions WHERE question='req-dropped'"));
        Assert.Equal("confirmed", (string?)(await Act(s, d, Answer(c, FakeT3.Child, "req-dropped", 0)))["state"]);
        await s.Runtime.Reconcile(default);
        // Never sent again: one respond for each answer T3 received.
        Assert.Equal((1, 1), (Responds(t3, FakeT3.Lead), Responds(t3, FakeT3.Child)));
    }

    [PostgresFact] public async Task A_request_Rhythm_cannot_answer_shows_with_open_in_T3_and_its_reason()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        var closed = FakeT3.Item("DEMO closed?");
        closed["allowCustomAnswer"] = false;
        t3.Ask(FakeT3.Lead, "req-five", [.. Enumerable.Range(1, 5).Select(i => Two($"DEMO part {i}?"))]);
        t3.Ask(FakeT3.Child, "req-nine", FakeT3.Item("DEMO nine?", [.. Enumerable.Range(1, 9).Select(i => ($"Option {i}", (string?)null, (string?)null))]));
        t3.Ask(FakeT3.TwinA, "req-closed", closed);
        t3.Ask(FakeT3.Manual, "req-fine", Two("DEMO fine?"));
        await s.Runtime.ObserveAll(default);
        foreach (var (thread, request, reason) in new[]
        {
            (FakeT3.Lead, "req-five", "It asks 5 questions at once: answer them in T3."),
            (FakeT3.Child, "req-nine", "It offers more choices than this page shows: answer it in T3."),
            (FakeT3.TwinA, "req-closed", "Answer it in T3."),
        })
        {
            var q = await Asked(s, thread);
            Assert.Equal((false, reason), ((bool)q["answerable"]!, (string?)q["reason"]));
            Assert.NotNull((string?)q["link"]);
            Assert.NotEmpty(q["items"]!.AsArray());
            Assert.Equal(reason, await Refused(s, d, Answer(c, thread, request, 0)));
        }
        Assert.Equal(8, (await Asked(s, FakeT3.Child))["items"]![0]!["options"]!.AsArray().Count);
        Assert.True((bool)(await Asked(s, FakeT3.Manual))["answerable"]!);

        async Task Says(string reason)
        {
            var q = await Asked(s, FakeT3.Manual);
            Assert.Equal((false, reason), ((bool)q["answerable"]!, (string?)q["reason"]));
            Assert.Equal(reason, await Refused(s, d, Answer(c, FakeT3.Manual, "req-fine", 0)));
        }
        // A read-only sign-in, actions off, a view out of date, an archived session.
        await s.Host.Store.PatchRuntimeSettings(c.Id, new JsonObject { ["access"] = "read-only" }, default);
        await Says(T3Runtime.ReadOnlyWords);
        await s.Host.Store.PatchRuntimeSettings(c.Id, new JsonObject { ["access"] = "operate" }, default);
        await s.Host.SetMode(c.Id, Connection.Observe, s.App, default);
        await Says("Actions are off for this connection. Allow them in Settings → Connections.");
        await s.Host.SetMode(c.Id, Connection.Operate, s.App, default);
        await Scoped.Execute(fixture.Source, "UPDATE connector_connections SET listed_at=now()-interval '10 minutes' WHERE id=@c", ("c", c.Id));
        await Says("Rhythm's view of T3 is out of date; answers wait for a fresh observation.");
        await s.Runtime.ObserveAll(default);
        await Scoped.Execute(fixture.Source, "UPDATE agent_threads SET archived=true WHERE connection_id=@c AND thread_id=@t", ("c", c.Id), ("t", FakeT3.Manual));
        await Says("This session is archived in T3.");
        await Scoped.Execute(fixture.Source, "UPDATE agent_threads SET archived=false WHERE connection_id=@c AND thread_id=@t", ("c", c.Id), ("t", FakeT3.Manual));
        Assert.True((bool)(await Asked(s, FakeT3.Manual))["answerable"]!);
        Assert.Equal(0L, await Count("SELECT count(*) FROM agent_actions WHERE verb='answer'"));

        // A T3 server without t3_pending_request: no call at all, and each request shows as one T3 holds.
        t3.MissingTools.Add("t3_pending_request");
        await s.Runtime.Probe((await s.Host.Store.Connection(c.Id, default))!, default);
        t3.Pending.Clear();
        await s.Runtime.ObserveAll(default);
        Assert.Empty(t3.Pending);
        Assert.Empty(await Questions(s));
        var sessions = await s.Runtime.Feed(null, default);
        Assert.Equal("This T3 server (version 0.1.11) has no t3_pending_request; a T3 Code release that lists it is needed.",
            (string?)sessions["connections"]![0]!["capabilities"]!["answer"]!["reason"]);
        Assert.Equal(1, (int)sessions["sessions"]!.AsArray().Single(x => (string?)x!["thread"] == FakeT3.Manual)!["pendingRequests"]!);
    }

    [PostgresFact] public async Task A_permission_approval_is_not_listed_and_keeps_its_held_request_row()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Connect(s, t3);
        // An approval only: T3 lists no question for it, and the session's count says one request is held.
        t3.Threads[FakeT3.Manual].PendingRequests = 1;
        await s.Runtime.ObserveAll(default);
        Assert.Empty(await Questions(s));
        Assert.Equal(1, await PendingOn(s, FakeT3.Manual));
        Assert.Equal(new[] { ("list", FakeT3.Manual) }, t3.Pending);
        // An approval and a question: one entry, two requests held.
        t3.Ask(FakeT3.Manual, "req-and-approval", Two("DEMO beside an approval?"));
        await s.Runtime.ObserveAll(default);
        Assert.Single(await Questions(s));
        Assert.Equal(2, await PendingOn(s, FakeT3.Manual));
    }

    [PostgresFact] public async Task The_feed_shows_a_question_only_to_a_reader_of_its_connection_and_a_ticket_only_to_its_reader()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var work = await Work(s, "hang the gate");
        await Dispatched(c, work.Id);
        t3.Ask(FakeT3.Child, "req-scoped", Two("DEMO scoped?"));
        await s.Runtime.ObserveAll(default);
        var team = new AgentTeam(fixture.Source, s.Runtime);
        Assert.Equal(work.Id.ToString("D"), (string?)Assert.Single((await team.Feed(s.App, null, default))["questions"]!.AsArray())!["work"]);
        // The connection is a person's: a reader of the household alone sees no question of it.
        await Scoped.Execute(fixture.Source, """
            INSERT INTO subjects VALUES('alex','person') ON CONFLICT(id) DO NOTHING;
            UPDATE connector_connections SET subject_id='alex' WHERE id=@c
            """, ("c", c.Id));
        Assert.Empty((await team.Feed(s.App, new HashSet<string> { RhythmConfig.Household }, default))["questions"]!.AsArray());
        // Its reader sees the question, but not the household's ticket: T3's title for the thread instead.
        var shown = Assert.Single((await team.Feed(s.App, new HashSet<string> { "alex" }, default))["questions"]!.AsArray())!;
        Assert.Equal(("worker", (string?)null, (string?)null, "DEMO worker"),
            ((string?)shown["role"], (string?)shown["work"], (string?)shown["graphId"], (string?)shown["title"]));
        await Scoped.Execute(fixture.Source, "UPDATE connector_connections SET subject_id='household' WHERE id=@c", ("c", c.Id));

        // A question's words go to a person only: an AI client reading the feed through Rhythm's tools gets the entry
        // without them, answered by a person.
        var forClient = Assert.Single(await Questions(s, s.House))!;
        Assert.Equal((0, false, "A person answers it on Agent Team or in T3."),
            (forClient["items"]!.AsArray().Count, (bool)forClient["answerable"]!, (string?)forClient["reason"]));
        Assert.DoesNotContain("DEMO scoped?", (await Team(s, s.House)).ToJsonString());
        Assert.Contains("DEMO scoped?", (await Team(s)).ToJsonString());
    }

    [PostgresFact] public async Task Nothing_of_a_question_or_its_answer_is_kept()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        var words = string.Concat("DEMO question words ", "never-kept-", "q41a");
        var label = string.Concat("DEMO option words ", "never-kept-", "o41a");
        t3.Ask(FakeT3.Lead, "req-private", FakeT3.Item(words, (label, label + " described", null), ("Other", null, null)));
        await s.Runtime.ObserveAll(default);
        Assert.Contains(words, (await Team(s)).ToJsonString());
        Assert.Equal("confirmed", (string?)(await Act(s, d, Answer(c, FakeT3.Lead, "req-private", 0)))["state"]);
        await s.Runtime.ObserveAll(default);
        await s.Runtime.Reconcile(default);
        foreach (var table in new[] { "agent_actions", "agent_threads", "dispatch_log", "memories", "memory_events", "dashboard_writes", "connector_events" })
            foreach (var marker in new[] { "never-kept-q41a", "never-kept-o41a" })
                Assert.Equal(0L, await Count($"SELECT count(*) FROM {table} x WHERE x::text LIKE '%'||@m||'%'", ("m", marker)));
        Assert.DoesNotContain("never-kept-", (await Team(s)).ToJsonString());
        Assert.DoesNotContain("never-kept-", (await s.Runtime.Feed(null, default)).ToJsonString());
    }

    [PostgresFact] public async Task Projects_says_a_person_owns_the_next_action_while_the_lead_or_worker_waits_on_a_question()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var work = await Work(s, "paint the shed");
        await Dispatched(c, work.Id);
        var dispatch = new DispatchStore(fixture.Source);
        Assert.Equal("worker", (string?)(await dispatch.Views([work.Id], default, s.Runtime.Asking()))[work.Id]["next"]);
        async Task<string?> Projects()
        {
            var feed = new DashboardFeed("work", "memories", null!, Limit: 50,
                Where: JsonSerializer.Deserialize<MemoryWhere>("""{"work":true,"state":["ready","active","review"]}""", DashboardDraft.Json));
            var memories = (await new DashboardFeeds(s.Db, s.Map, s.Registry, MemoryToolSettings.With("tools: on, work: on")).Read(s.App, [feed], false, default))
                ["feeds"]!["work"]!["memories"]!.AsArray();
            return (string?)memories.Single(m => (string?)m!["id"] == work.Id.ToString())!["work"]!["dispatch"]!["next"];
        }
        // The worker asks, then its lead: a person owns the next action while either waits.
        var asked = t3.Ask(FakeT3.Child, "req-worker", Two("DEMO worker asks?"));
        await s.Runtime.ObserveAll(default);
        Assert.Equal("person", await Projects());
        asked.Status = "resolved";
        t3.Ask(FakeT3.Lead, "req-lead", Two("DEMO lead asks?"));
        await s.Runtime.ObserveAll(default);
        Assert.Equal("person", (string?)(await dispatch.Views([work.Id], default, s.Runtime.Asking()))[work.Id]["next"]);
        Assert.Equal("worker", (string?)(await dispatch.Views([work.Id], default))[work.Id]["next"]);
    }

    // T3's refusal in its own words may repeat what was asked (a Codex question's id is not its words): it reaches the page
    // that asked, in the write's answer, and is never stored.
    [PostgresFact] public async Task T3s_words_on_a_refused_answer_reach_the_page_and_are_never_stored()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        var item = FakeT3.Item(string.Concat("DEMO question words ", "never-kept-", "w52b?"), ("Teal", "A colour never-kept-w52b", null), ("Amber", null, null));
        item["id"] = "q-1";
        t3.Ask(FakeT3.Lead, "req-words", item);
        await s.Runtime.ObserveAll(default);
        t3.RespondRefusal = string.Concat("Could not deliver DEMO question words ", "never-kept-", "w52b? to the provider.");
        var refused = await Act(s, d, Answer(c, FakeT3.Lead, "req-words", 1));
        Assert.Equal(("failed", "Not answered: " + t3.RespondRefusal), ((string?)refused["state"], (string?)refused["reason"]));
        foreach (var table in new[] { "agent_actions", "agent_threads", "dispatch_log", "memories", "memory_events", "dashboard_writes", "connector_events" })
            Assert.Equal(0L, await Count($"SELECT count(*) FROM {table} x WHERE x::text LIKE '%never-kept-w52b%'"));
        Assert.DoesNotContain("never-kept-w52b", (await s.Runtime.Feed(null, default)).ToJsonString());
        Assert.DoesNotContain("never-kept-w52b", (await Team(s)).ToJsonString().Replace(item["question"]!.GetValue<string>(), "").Replace("A colour never-kept-w52b", ""));
    }

    // A T3 that lists its threads but stops answering t3_pending_request: the listing is recorded first, so the view stays
    // fresh and the controls usable; the pass stops at the first call that gets no answer, and every question stays.
    [PostgresFact] public async Task A_T3_that_stops_answering_about_questions_ends_the_pass_and_leaves_the_view_fresh()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Connect(s, t3);
        t3.Ask(FakeT3.Lead, "req-kept-a", Two("DEMO first kept?"));
        t3.Ask(FakeT3.Child, "req-kept-b", Two("DEMO second kept?"));
        await s.Runtime.ObserveAll(default);
        Assert.Equal(2, (await Questions(s)).Count);
        t3.PendingDown = true;
        await s.Runtime.ObserveAll(default);
        Assert.Single(t3.Pending, p => p.Action == "down");
        Assert.Equal(2, (await Questions(s)).Count);
        var sessions = await s.Runtime.Feed(null, default);
        Assert.False((bool)sessions["connections"]![0]!["stale"]!);
        Assert.Null((string?)sessions["connections"]![0]!["failure"]);
        Assert.True((bool)sessions["sessions"]!.AsArray().Single(x => (string?)x!["thread"] == FakeT3.Manual)!["controls"]!["steer"]!["ok"]!);
    }

    // A lead whose thread waits on the owner's question (a turn that ended on it, as Codex's async form does) is neither
    // nudged nor escalated for a missing outcome; once the question is gone, the nudge comes back.
    [PostgresFact] public async Task A_lead_waiting_on_the_owners_question_is_not_nudged_for_a_missing_outcome()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        await Scoped.Execute(fixture.Source, "INSERT INTO dispatch_settings(connection_id,mode,orchestrator) VALUES(@c,'on',@t)", ("c", c.Id), ("t", FakeT3.Manual));
        var work = await Work(s, "Verify the demo report at the requested destination.", "ready");
        var memories = new MemoryStore(fixture.Source);
        var claim = await memories.ClaimWork(s.House, work.Id, null, "DEMO appointed lead", work.Revision, MemoryLogins.Mcp, default);
        var actor = await new Principals(fixture.Source).System(Dispatcher.OperatorName, default);
        var store = new DispatchStore(fixture.Source);
        await store.AppointOwner(actor, c.Id, work.Id, claim.Write.Revision, FakeT3.Lead, "DEMO appointment in original chat", default);
        // The lead asked the owner and its turn ended on the question.
        var asked = t3.Ask(FakeT3.Lead, "req-lead-asks", Two("DEMO which destination?"));
        var lead = t3.Threads[FakeT3.Lead];
        lead.Runs[^1] = (lead.Runs[^1].Id, "completed", lead.Runs[^1].Executed);
        lead.Status = "completed";
        lead.Updated = DateTimeOffset.UtcNow.AddMinutes(-5);
        await s.Runtime.ObserveAll(default);
        Assert.Contains((c.Id, FakeT3.Lead), s.Runtime.Asking());
        await Task.WhenAll(store.CheckAcceptedWork(c.Id, default, s.Runtime.Asking()), store.CheckAcceptedWork(c.Id, default, s.Runtime.Asking()));
        Assert.Equal(0L, await Count("SELECT count(*) FROM dispatch_log WHERE ticket=@i AND event IN ('missing_outcome','lead_escalation')", ("i", work.Id)));
        // Answered (here in T3): the question is gone at the next pass, and the lead is nudged as before.
        asked.Status = "resolved";
        await s.Runtime.ObserveAll(default);
        Assert.Empty(s.Runtime.Asking());
        await store.CheckAcceptedWork(c.Id, default, s.Runtime.Asking());
        var wake = Assert.Single(await store.Untold(c.Id, default), r => r.Ticket == work.Id && r.Event != "arrival");
        Assert.Equal(("missing_outcome", FakeT3.Lead), (wake.Event, wake.Thread));
    }

    [PostgresFact] public async Task The_answer_write_is_refused_with_edits_off_and_from_an_older_page_version()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        t3.Ask(FakeT3.Lead, "req-page", Two("DEMO from which page?"));
        await s.Runtime.ObserveAll(default);
        // Edits off: the page's controls are shown but not used.
        var draft = new DashboardDraft("Agents", "", "<p>Agents</p>", [new("team", "team", null!)], "First version.",
            [.. AgentTeam.Verbs.Select(v => new DashboardWrite(v, "team", Verb: v))]);
        var off = await s.Dashboards.Save(s.House, null, null, draft, [], "First version.", default);
        var refused = await Record.ExceptionAsync(() => s.Writer.Write(s.App, off.Id, off.Version, "answer",
            JsonSerializer.SerializeToElement(Answer(c, FakeT3.Lead, "req-page", 0)), default));
        Assert.Contains("edits", Assert.IsAssignableFrom<Exception>(refused).Message.ToLowerInvariant());
        // A page of an older version than the newest asks nothing.
        var d = await Dashboard(s);
        await s.Dashboards.Save(s.House, d.Id, null, draft with { Note = "Second version." }, [], "Second version.", default);
        Assert.Contains("version 2 is the newest", await Refused(s, d, Answer(c, FakeT3.Lead, "req-page", 0)));
        Assert.Equal(0L, await Count("SELECT count(*) FROM agent_actions WHERE verb='answer'"));
        Assert.Equal(0, Responds(t3, FakeT3.Lead));
    }

    // An engine that stopped between recording an answer and sending it left it requested: the read-back settles it, by
    // reading only (still listed: refused, and the question can be answered again; gone: confirmed), and never sends it.
    [PostgresFact] public async Task An_answer_left_requested_by_a_restart_is_settled_by_reading_and_never_sent()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        t3.Ask(FakeT3.Lead, "req-restart-waits", Two("DEMO still waiting?"));
        var answered = t3.Ask(FakeT3.Child, "req-restart-answered", Two("DEMO answered meanwhile?"));
        await s.Runtime.ObserveAll(default);
        foreach (var (thread, question) in new[] { (FakeT3.Lead, "req-restart-waits"), (FakeT3.Child, "req-restart-answered") })
            await Scoped.Execute(fixture.Source, """
                INSERT INTO agent_actions(id,connection_id,verb,target,fingerprint,sign_in,dashboard_id,dashboard_version,write_name,principal_id,state,question,created_at)
                VALUES(gen_random_uuid(),@c,'answer',@t,repeat('a',64),1,@d,@v,'answer',@p,'requested',@q,now()-interval '3 minutes')
                """, ("c", c.Id), ("t", thread), ("d", d.Id), ("v", d.Version), ("p", s.App), ("q", question));
        answered.Status = "resolved";
        await s.Runtime.Reconcile(default);
        Assert.Equal("refused|not_delivered", await Scoped.Scalar(fixture.Source,
            "SELECT concat_ws('|',state,code) FROM agent_actions WHERE question='req-restart-waits'"));
        Assert.Equal("confirmed|no longer pending", await Scoped.Scalar(fixture.Source,
            "SELECT concat_ws('|',state,receipt->>'observed') FROM agent_actions WHERE question='req-restart-answered'"));
        await s.Runtime.Reconcile(default);
        Assert.DoesNotContain(t3.Pending, p => p.Action == "respond");
        // The one still waiting is answered again from the page.
        Assert.Equal("confirmed", (string?)(await Act(s, d, Answer(c, FakeT3.Lead, "req-restart-waits", 0)))["state"]);
        Assert.Equal(1, Responds(t3, FakeT3.Lead));
    }

    // T3's listing carries no count of the requests a thread holds; its read of the thread does. A question shows after the
    // pass whose read first reports it, whatever the listing says, and leaves when a read says the count is 0 again.
    [PostgresFact] public async Task A_question_shows_after_the_pass_in_which_T3s_read_of_its_thread_first_reports_it()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Connect(s, t3);
        // Nothing waits: passes read threads, and ask nothing about questions.
        await s.Runtime.ObserveAll(default);
        Assert.NotEmpty(t3.Reads);
        Assert.Empty(t3.Pending);
        // A running session asks mid-run: its update time and state stay as they were.
        var midRun = new FakeT3.Question { Id = "req-mid-run", Items = new JsonArray(Two("DEMO asked mid-run?")) };
        t3.Threads[FakeT3.Manual].Questions.Add(midRun);
        Assert.Empty(await Questions(s));
        await s.Runtime.ObserveAll(default);
        Assert.Equal("req-mid-run", (string?)(await Asked(s, FakeT3.Manual))["request"]);
        Assert.Equal(1, await PendingOn(s, FakeT3.Manual));
        // A turn that ended a moment ago, read once already, then holds a question without moving its update time (as
        // Codex's async form may): a recently updated thread is read every pass.
        var ended = t3.Threads[FakeT3.TwinA];
        ended.Status = "completed";
        ended.Updated = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AddMinutes(-2);
        await s.Runtime.ObserveAll(default);
        Assert.Equal(0, await PendingOn(s, FakeT3.TwinA));
        var turnEnded = new FakeT3.Question { Id = "req-turn-ended", Items = new JsonArray(Two("DEMO asked as the turn ended?")) };
        ended.Questions.Add(turnEnded);
        await s.Runtime.ObserveAll(default);
        Assert.Equal("req-turn-ended", (string?)(await Asked(s, FakeT3.TwinA))["request"]);
        // Answered in T3 with nothing else moving (the session runs on; the stopped one is no longer recent): a session
        // that held a request is read again, and its count goes back to 0.
        midRun.Status = "resolved";
        turnEnded.Status = "resolved";
        await Scoped.Execute(fixture.Source, "UPDATE agent_threads SET updated_at=updated_at-interval '1 hour' WHERE thread_id=@t", ("t", FakeT3.TwinA));
        ended.Updated = ended.Updated.AddHours(-1);
        t3.Reads.Clear();
        await s.Runtime.ObserveAll(default);
        Assert.Contains(FakeT3.TwinA, t3.Reads);
        Assert.Equal((0, 0), (await PendingOn(s, FakeT3.Manual), await PendingOn(s, FakeT3.TwinA)));
        Assert.Empty(await Questions(s));
    }

    // After an engine start nothing is in memory, and a thread unchanged since is not "moved": each recent thread is read
    // once, within the per-pass bound (the moved ones first, then the rest newest first), so a question asked before the
    // start shows within a few passes. A stopped thread last updated more than three days ago is not read for it.
    [PostgresFact] public async Task A_question_asked_before_the_engine_started_shows_within_the_bounded_passes_after_it()
    {
        await Clean();
        var t3 = new FakeT3();
        // Whole seconds, as T3's times are kept exactly (a time more precise than the database's would read as moved).
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        t3.Threads[FakeT3.TwinB].Updated = now.AddDays(-5);
        // More recent threads than one pass reads, all newer than the one that asks.
        for (var i = 0; i < T3Runtime.MaxDetailReads + 5; i++)
        {
            var id = $"thread-demo-many-{i:D2}";
            t3.Threads[id] = new() { Id = id, Project = FakeT3.MappedProject, Title = $"DEMO many {i}", Status = "completed", Updated = now.AddMinutes(-30).AddSeconds(-i),
                Runs = [($"run-{id}-1", "completed", "model-demo")] };
        }
        var asks = t3.Threads[FakeT3.TwinA];
        asks.Status = "completed";
        asks.Updated = now.AddHours(-1);
        asks.Questions.Add(new FakeT3.Question { Id = "req-before-start", Items = new JsonArray(Two("DEMO asked before the start?")) });
        // The first engine, on a new connection: the asking thread is not among the newest a pass reads; it is in the next.
        var s = await Start(t3);
        await Connect(s, t3);
        Assert.Empty(await Questions(s));
        await s.Runtime.ObserveAll(default);
        Assert.Single(await Questions(s));

        // A new engine process, on the same database and T3.
        var next = await Start(t3);
        Assert.Empty(await Questions(next));
        t3.Reads.Clear();
        await next.Runtime.ObserveAll(default);
        Assert.Equal(T3Runtime.MaxDetailReads, t3.Reads.Count);
        Assert.Empty(await Questions(next));
        await next.Runtime.ObserveAll(default);
        Assert.Equal("req-before-start", (string?)(await Asked(next, FakeT3.TwinA))["request"]);
        Assert.Equal(1, await PendingOn(next, FakeT3.TwinA));
        // Every recent thread was read once; the stopped one from five days ago was not.
        Assert.All(t3.Threads.Keys.Where(k => k.StartsWith("thread-demo-many-", StringComparison.Ordinal)), k => Assert.Contains(k, t3.Reads));
        Assert.DoesNotContain(FakeT3.TwinB, t3.Reads);
        t3.Reads.Clear();
        await next.Runtime.ObserveAll(default);
        Assert.DoesNotContain(t3.Reads, r => r.StartsWith("thread-demo-many-", StringComparison.Ordinal) || r == FakeT3.TwinB);
    }

    [PostgresFact] public async Task The_timeline_says_a_question_was_answered_in_Rhythms_own_words()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        t3.Ask(FakeT3.Lead, "req-timeline", Two("DEMO for the timeline?"));
        await s.Runtime.ObserveAll(default);
        await Act(s, d, Answer(c, FakeT3.Lead, "req-timeline", 1));
        var entry = Assert.Single((await Team(s))["timeline"]!.AsArray(), x => ((string?)x!["text"])!.StartsWith("Answered a question", StringComparison.Ordinal))!;
        Assert.Equal(("Answered a question in DEMO project lead · confirmed", "A person", FakeT3.Lead, "run"),
            ((string?)entry["text"], (string?)entry["who"], (string?)entry["thread"], (string?)entry["tone"]));
        Assert.DoesNotContain("Amber", (string?)entry["text"]);
    }

    // ---- migration 103 on an install with live data ----

    static async Task Apply(NpgsqlDataSource source, IEnumerable<(string Version, string Sql)> migrations)
    {
        await using var c = await source.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync();
        await Database.Execute(c, tx, "CREATE TABLE IF NOT EXISTS schema_versions(version text PRIMARY KEY, checksum text NOT NULL, applied_at timestamptz NOT NULL DEFAULT now())", default);
        foreach (var (name, sql) in migrations)
        {
            await Database.Execute(c, tx, sql, default);
            await using var insert = Database.Command(c, tx, "INSERT INTO schema_versions VALUES (@v,@h,now())", ("v", name), ("h", Hashing.Hash(sql)));
            await insert.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
    }

    // T3's id of a pending request names its thread and run, escaped again at each level: a delegated session's question
    // has an id of about 500 characters. It is listed and answered like any other; one past the limit is not listed.
    [PostgresFact] public async Task A_delegated_sessions_long_request_id_is_listed_and_answered()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        var longId = "runtime-request:provider:demo:" + new string('a', 460);
        Assert.InRange(longId.Length, 401, T3Runtime.MaxRequestId);
        var asked = t3.Ask(FakeT3.Child, longId, FakeT3.Item("DEMO which colour?", ("Teal", null, null), ("Amber", null, null)));
        t3.Ask(FakeT3.Lead, new string('b', T3Runtime.MaxRequestId + 1), FakeT3.Item("DEMO which size?", ("Small", null, null), ("Large", null, null)));
        await s.Runtime.ObserveAll(default);
        var listed = await Questions(s);
        Assert.Equal(longId, (string?)Assert.Single(listed)!["request"]);
        Assert.True((bool)listed[0]!["answerable"]!);
        Assert.Equal("confirmed", (string?)(await Act(s, d, Answer(c, FakeT3.Child, longId, 0)))["state"]);
        Assert.Equal("""{"DEMO which colour?":"Teal"}""", asked.Answers!.ToJsonString());
        Assert.Equal(longId, await Scoped.Scalar(fixture.Source, "SELECT question FROM agent_actions WHERE verb='answer'"));
    }

    [PostgresFact] public async Task Migration_104_lets_an_answer_name_a_long_request_id()
    {
        var name = "rhythm_test_" + Guid.NewGuid().ToString("N")[..12];
        var source = await MemoryRows.NewDatabase(name);
        try
        {
            await Apply(source, Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations.104") < 0));
            var config = TestSettings.Use();
            await new Principals(source).Install(config, default);
            var app = (await new Principals(source).SyncApp(Principals.NewToken(), default))!.Value;
            var connection = Guid.NewGuid();
            await MemoryRows.Run(source, "INSERT INTO connector_connections(id,connector,origin,subject_id,label,managed_by,mode) VALUES(@c,'t3','installed','household','DEMO T3','rhythm','operate')", ("c", connection));
            Task Insert(string question) => MemoryRows.Run(source, """
                INSERT INTO agent_actions(id,connection_id,verb,target,fingerprint,sign_in,principal_id,state,question)
                VALUES(gen_random_uuid(),@c,'answer','thread-demo',repeat('b',64),1,@p,'confirmed',@q)
                """, ("c", connection), ("p", app), ("q", question));
            await Insert("req-short");
            // Under 103 an id past 400 characters is refused; 104 takes it, up to 1,000, and keeps the rows it found.
            Assert.Equal("23514", Assert.IsType<PostgresException>(await Record.ExceptionAsync(() => Insert(new string('a', 490)))).SqlState);
            await Apply(source, [Database.Migrations().Single(m => m.Version.EndsWith("104_question_ids.sql", StringComparison.Ordinal))]);
            Assert.Equal(1L, Convert.ToInt64(await MemoryRows.Scalar(source, "SELECT count(*) FROM schema_versions WHERE version LIKE '%.104_question_ids.sql'")));
            await Insert(new string('a', 490));
            await Insert(new string('c', 1000));
            Assert.Equal("23514", Assert.IsType<PostgresException>(await Record.ExceptionAsync(() => Insert(new string('d', 1001)))).SqlState);
            Assert.Equal(3L, Convert.ToInt64(await MemoryRows.Scalar(source, "SELECT count(*) FROM agent_actions WHERE verb='answer'")));
        }
        finally { await MemoryRows.DropDatabase(source, name); }
    }

    [PostgresFact] public async Task Migration_103_applies_on_an_install_with_live_actions_and_allows_one_live_answer_per_question()
    {
        var name = "rhythm_test_" + Guid.NewGuid().ToString("N")[..12];
        var source = await MemoryRows.NewDatabase(name);
        try
        {
            await Apply(source, Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations.103") < 0));
            var config = TestSettings.Use();
            await new Principals(source).Install(config, default);
            var app = (await new Principals(source).SyncApp(Principals.NewToken(), default))!.Value;
            var connection = Guid.NewGuid();
            await MemoryRows.Run(source, """
                INSERT INTO connector_connections(id,connector,origin,subject_id,label,managed_by,mode) VALUES(@c,'t3','installed','household','DEMO T3','rhythm','operate');
                INSERT INTO agent_actions(id,connection_id,verb,target,fingerprint,sign_in,principal_id,state)
                  SELECT gen_random_uuid(),@c,v,'thread-demo',repeat('a',64),1,@p,s
                  FROM unnest(ARRAY['steer','interrupt','launch','model']) v, unnest(ARRAY['requested','queued','confirmed','refused','failed','unknown']) s
                """, ("c", connection), ("p", app));
            var (version, sql) = Database.Migrations().Single(m => m.Version.EndsWith("103_questions.sql", StringComparison.Ordinal));
            await Apply(source, [(version, sql)]);
            Assert.Equal(1L, Convert.ToInt64(await MemoryRows.Scalar(source, "SELECT count(*) FROM schema_versions WHERE version LIKE '%.103_questions.sql'")));
            Assert.Equal("24|0", await MemoryRows.Scalar(source, "SELECT concat_ws('|',count(*),count(question)) FROM agent_actions"));

            Task Insert(string question, string state, string verb = "answer") => MemoryRows.Run(source, """
                INSERT INTO agent_actions(id,connection_id,verb,target,fingerprint,sign_in,principal_id,state,question)
                VALUES(gen_random_uuid(),@c,@v,'thread-demo',repeat('b',64),1,@p,@s,nullif(@q,''))
                """, ("c", connection), ("v", verb), ("p", app), ("s", state), ("q", question));
            // An answer names the question it answers; no other action names one.
            Assert.Equal("23514", Assert.IsType<PostgresException>(await Record.ExceptionAsync(() => Insert("", "requested"))).SqlState);
            Assert.Equal("23514", Assert.IsType<PostgresException>(await Record.ExceptionAsync(() => Insert("req-demo", "requested", "steer"))).SqlState);
            // One live answer per question: a second is refused while the first is requested, queued, unknown or confirmed.
            await Insert("req-demo", "confirmed");
            var twice = Assert.IsType<PostgresException>(await Record.ExceptionAsync(() => Insert("req-demo", "requested")));
            Assert.Equal(("23505", "agent_actions_answer_once"), (twice.SqlState, twice.ConstraintName));
            // A refused or failed answer does not hold the place.
            await Insert("req-other", "refused");
            await Insert("req-other", "failed");
            await Insert("req-other", "unknown");
            Assert.Equal(4L, Convert.ToInt64(await MemoryRows.Scalar(source, "SELECT count(*) FROM agent_actions WHERE verb='answer'")));
        }
        finally { await MemoryRows.DropDatabase(source, name); }
    }
}
