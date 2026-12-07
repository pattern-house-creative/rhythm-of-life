using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge;
using Knowledge.Adapters;
using Knowledge.Connectors;
using Knowledge.Relationships;

namespace Knowledge.Tests;

// The T3 runtime's contract checks, without a database (docs/dev/agent-sessions.md): the environment's address, T3's
// sign-in with PKCE kept on the environment's own host, answers as JSON or events, T3's refusals in Rhythm's words, and
// the dashboard declarations a sessions page makes.
public sealed class AgentSessionProtocolTests
{
    [Fact] public void An_address_is_https_or_this_machine_and_names_the_mcp_endpoint()
    {
        Assert.Equal("https://t3.example.invalid/mcp", T3Client.Endpoint("https://t3.example.invalid").ToString());
        Assert.Equal("https://t3.example.invalid/mcp", T3Client.Endpoint("https://t3.example.invalid/mcp/").ToString());
        Assert.Equal("http://localhost:3773/mcp", T3Client.Endpoint("http://localhost:3773").ToString());
        foreach (var refused in new[] { "http://100.64.0.1:3773", "ftp://t3.example.invalid", "https://user:pw@t3.example.invalid", "not an address" })
            Assert.Equal(RuntimeCallFailed.Transport, Assert.Throws<RuntimeCallFailed>(() => T3Client.Endpoint(refused)).Kind);
    }

    [Fact] public async Task The_sign_in_is_pkce_on_the_environments_own_host_and_its_code_is_checked()
    {
        var t3 = new FakeT3();
        var signIn = new T3SignIn(t3.Handler);
        var (pending, url) = await signIn.Start(T3Client.Endpoint(FakeT3.Origin), "household", "DEMO T3", null, null, default);
        Assert.StartsWith(FakeT3.Origin + "/oauth/mcp/authorize?", url);
        Assert.DoesNotContain(pending.Verifier, url, StringComparison.Ordinal);
        // The page's address back, from another sign-in, is refused and spends nothing.
        var returned = t3.Approve(url);
        Assert.Equal("state_mismatch", (await Assert.ThrowsAsync<RuntimeCallFailed>(() =>
            signIn.Finish(pending.Id, returned.Replace("state=", "state=x"), default))).Code);
        // That attempt ended the sign-in: a sign-in is finished once.
        Assert.Equal("sign_in_ended", (await Assert.ThrowsAsync<RuntimeCallFailed>(() => signIn.Finish(pending.Id, returned, default))).Code);

        (pending, url) = await signIn.Start(T3Client.Endpoint(FakeT3.Origin), "household", "DEMO T3", null, null, default);
        var (_, grant) = await signIn.Finish(pending.Id, t3.Approve(url), default);
        Assert.True(grant.Operate);
        Assert.NotNull(grant.Expires);
        (pending, url) = await signIn.Start(T3Client.Endpoint(FakeT3.Origin), "household", "DEMO T3", null, null, default);
        Assert.False((await signIn.Finish(pending.Id, t3.Approve(url, operate: false), default)).Grant.Operate);
        (pending, _) = await signIn.Start(T3Client.Endpoint(FakeT3.Origin), "household", "DEMO T3", null, null, default);
        Assert.Equal("not_the_redirect", (await Assert.ThrowsAsync<RuntimeCallFailed>(() =>
            signIn.Finish(pending.Id, "https://elsewhere.example.invalid/?code=x", default))).Code);
    }

    [Fact] public async Task A_sign_in_returns_to_the_apps_own_address_naming_itself_and_is_checked_as_the_pasted_one()
    {
        var t3 = new FakeT3();
        var signIn = new T3SignIn(t3.Handler);
        var back = T3SignIn.Back("https://rhythm.example.invalid/");
        var (pending, url) = await signIn.Start(T3Client.Endpoint(FakeT3.Origin), "household", "DEMO T3", null, back, default);
        // The redirect T3 is given (and registered for this sign-in's client) is the app's own address, naming the sign-in.
        Assert.Equal($"https://rhythm.example.invalid/?rhythm-t3-sign-in={pending.Id:D}", pending.Redirect);
        Assert.Contains("redirect_uri=" + Uri.EscapeDataString(pending.Redirect), url, StringComparison.Ordinal);
        // T3 sets its members on that address's own query, so the sign-in it names stays.
        var returned = t3.Approve(url);
        Assert.StartsWith(pending.Redirect + "&code=", returned, StringComparison.Ordinal);
        Assert.Contains("&state=", returned, StringComparison.Ordinal);
        Assert.Contains("&iss=", returned, StringComparison.Ordinal);
        var (finished, grant) = await signIn.Finish(pending.Id, returned, default);
        Assert.Equal(pending.Id, finished.Id);
        Assert.True(grant.Operate);

        // The address of another sign-in of the app is refused, and so is the pasted address's form for this one.
        (pending, url) = await signIn.Start(T3Client.Endpoint(FakeT3.Origin), "household", "DEMO T3", null, back, default);
        var other = t3.Approve(url).Replace(pending.Id.ToString("D"), Guid.NewGuid().ToString("D"));
        Assert.Equal("not_the_redirect", (await Assert.ThrowsAsync<RuntimeCallFailed>(() => signIn.Finish(pending.Id, other, default))).Code);
        (pending, url) = await signIn.Start(T3Client.Endpoint(FakeT3.Origin), "household", "DEMO T3", null, back, default);
        Assert.Equal("not_the_redirect", (await Assert.ThrowsAsync<RuntimeCallFailed>(() =>
            signIn.Finish(pending.Id, T3SignIn.Redirect + "?code=x&state=y", default))).Code);
        // Deny on T3's page comes back the same way and ends the sign-in in Rhythm's words.
        (pending, url) = await signIn.Start(T3Client.Endpoint(FakeT3.Origin), "household", "DEMO T3", null, back, default);
        var declined = await Assert.ThrowsAsync<RuntimeCallFailed>(() => signIn.Finish(pending.Id, t3.Deny(url), default));
        Assert.Equal(("access_denied", "The sign-in was declined in T3."), (declined.Code, declined.Message));
        Assert.Null(signIn.Pending(pending.Id));
        // Without the app's address, T3 is given the loopback address to paste, as before.
        (pending, _) = await signIn.Start(T3Client.Endpoint(FakeT3.Origin), "household", "DEMO T3", null, null, default);
        Assert.Equal(T3SignIn.Redirect, pending.Redirect);
    }

    [Fact] public void The_apps_own_address_is_https_or_this_computer_and_its_root_alone()
    {
        Assert.Equal("https://rhythm.example.invalid/", T3SignIn.Back("https://rhythm.example.invalid/")!.AbsoluteUri);
        Assert.Equal("http://127.0.0.1:5173/", T3SignIn.Back("http://127.0.0.1:5173/")!.AbsoluteUri);
        Assert.NotNull(T3SignIn.Back("http://localhost/"));
        Assert.Null(T3SignIn.Back(null));
        // T3 registers no plain http address of another machine (parseRedirect), and Rhythm's address carries nothing else.
        foreach (var refused in new[] { "http://rhythm.example.invalid/", "http://192.0.2.10:8080/", "https://rhythm.example.invalid/app",
                     "https://alex:pw@rhythm.example.invalid/", "https://rhythm.example.invalid/?next=1", "https://rhythm.example.invalid/#x",
                     "ftp://rhythm.example.invalid/", "not an address" })
            Assert.Equal("bad_return", Assert.Throws<RuntimeCallFailed>(() => T3SignIn.Back(refused)).Code);
        // The tool takes back on signin and reauth only, as text.
        Assert.True(AppConnectors.Allowed(JsonSerializer.SerializeToElement(new
            { op = "signin", connector = "t3", label = "T3", subject = "household", address = FakeT3.Origin, back = "https://rhythm.example.invalid/" })));
        Assert.True(AppConnectors.Allowed(JsonSerializer.SerializeToElement(new
            { op = "signin", connector = "t3", label = "T3", subject = "household", address = FakeT3.Origin })));
        Assert.True(AppConnectors.Allowed(JsonSerializer.SerializeToElement(new
            { op = "reauth", connection = Guid.NewGuid().ToString("D"), back = "https://rhythm.example.invalid/" })));
        Assert.False(AppConnectors.Allowed(JsonSerializer.SerializeToElement(new
            { op = "finish", signIn = Guid.NewGuid().ToString("D"), returned = "https://rhythm.example.invalid/", back = "https://rhythm.example.invalid/" })));
        Assert.False(AppConnectors.Allowed(JsonSerializer.SerializeToElement(new
            { op = "reauth", connection = Guid.NewGuid().ToString("D"), back = 1 })));
        Assert.False(AppConnectors.Allowed(JsonSerializer.SerializeToElement(new
            { op = "reauth", connection = Guid.NewGuid().ToString("D"), back = new string('a', 301) })));
    }

    [Fact] public async Task Answers_as_json_or_events_and_refusals_read_in_rhythms_own_words()
    {
        var t3 = new FakeT3();
        var signIn = new T3SignIn(t3.Handler);
        var (pending, url) = await signIn.Start(T3Client.Endpoint(FakeT3.Origin), "household", "DEMO T3", null, null, default);
        var token = (await signIn.Finish(pending.Id, t3.Approve(url, operate: false), default)).Grant.Token;
        var client = new T3Client(t3.Handler);
        var session = await client.Open(T3Client.Endpoint(FakeT3.Origin), token, default);
        Assert.Equal(("t3-code", "0.1.11", "mcp-session-demo"), (session.ServerName, session.ServerVersion, session.SessionId));
        Assert.Contains("t3_thread_interrupt", await client.Tools(session, default));
        t3.Events = true;
        Assert.Equal("env-demo-0001", T3Client.Text(await client.Call(session, "t3_environment_read", [], default), "environmentId"));
        t3.Events = false;
        var denied = await Assert.ThrowsAsync<RuntimeCallFailed>(() => client.Call(session, "t3_thread_send",
            new JsonObject { ["threadId"] = FakeT3.Manual, ["message"] = "DEMO" }, default));
        Assert.Equal((RuntimeCallFailed.Denied, "capability_denied"), (denied.Kind, denied.Code));
        Assert.DoesNotContain("DEMO refusal", denied.Message, StringComparison.Ordinal);
        Assert.Equal("thread_not_found", (await Assert.ThrowsAsync<RuntimeCallFailed>(() =>
            client.Call(session, "t3_thread_read", new JsonObject { ["threadId"] = "thread-demo-none" }, default))).Code);
        t3.Revoke();
        Assert.Equal(RuntimeCallFailed.Unauthorized, (await Assert.ThrowsAsync<RuntimeCallFailed>(() => client.Open(T3Client.Endpoint(FakeT3.Origin), token, default))).Kind);
        t3.Down = true;
        Assert.Equal(RuntimeCallFailed.Unreachable, (await Assert.ThrowsAsync<RuntimeCallFailed>(() => client.Open(T3Client.Endpoint(FakeT3.Origin), token, default))).Kind);
    }

    [Fact] public void Session_writes_and_the_sessions_feed_are_declared_like_any_other()
    {
        DashboardDraft Draft(DashboardFeed[] feeds, DashboardWrite[] writes) => new("Agents", "", "<p>Agents</p>", feeds, "First version.", writes);
        var sessions = new DashboardFeed("sessions", "sessions", null!);
        Assert.Null(Draft([sessions], [new("steer", "session", Verb: "steer"), new("stop", "session", Verb: "interrupt")]).Problem());
        Assert.Null(DashboardDraft.Unanchored([sessions], []));
        Assert.Contains("verb is one of", Draft([sessions], [new("x", "session")]).Problem());
        Assert.Contains("verb is one of", Draft([sessions], [new("x", "session", Verb: "delete")]).Problem());
        Assert.Contains("verb is for session and team writes", Draft([sessions], [new("x", "log", Log: "a-log", Verb: "steer")]).Problem());
        Assert.Contains("takes only verb", Draft([sessions], [new("x", "session", Star: "s", Verb: "steer")]).Problem());
        Assert.Contains("takes only name and kind", Draft([sessions with { Limit = 3 }], []).Problem());
    }
}

// The T3 runtime through the engine's own paths, against the in-process fake environment and a real database: a sign-in
// bound to its environment, mappings applied before anything is kept, sessions observed with their runs and links and
// none of their words, steer and interrupt confirmed by observation and binding nothing, a lost answer settled once across
// a restart, a retry refused across a new sign-in, a launch that never starts twice, and each refusal in its own words.
[Collection(SharedStateCollection.Name)]
public sealed partial class AgentSessionDatabaseTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>, IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "rhythm-sessions-" + Guid.NewGuid().ToString("N")[..8]);
    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    sealed record Stack(ConnectorHost Host, AdapterRegistry Registry, Database Db, RelationshipHost Map, DashboardStore Dashboards, Guid App, Guid House)
    {
        public T3Runtime Runtime => Host.Runtime;
        public DashboardWriter Writer => new(Map, Dashboards, Registry);
    }

    // One engine's worth of objects: a new Stack over the same database and folders is the engine after a restart.
    async Task<Stack> Start(FakeT3 t3, Guid? app = null, Guid? house = null)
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
        return new(host, registry, db, map, new DashboardStore(fixture.Source),
            app ?? (await principals.SyncApp(Principals.NewToken(), default))!.Value,
            house ?? await Scoped.Principal(fixture.Source, "sessions-house-" + Guid.NewGuid().ToString("N")[..6], "harness"));
    }

    async Task Clean()
    {
        await using var cmd = fixture.Source.CreateCommand("""
            DELETE FROM agent_actions; DELETE FROM agent_turns; DELETE FROM agent_threads;
            DELETE FROM connector_requests; DELETE FROM connector_events; DELETE FROM connector_connections;
            """);
        await cmd.ExecuteNonQueryAsync();
    }

    // Sign in as a person would: start, approve in T3, paste back; map one project; turn it on and observe once.
    static async Task<Connection> Connect(Stack s, FakeT3 t3, bool operate = true, string mode = Connection.Operate)
    {
        var (id, url, _, _) = await s.Runtime.StartSignIn(FakeT3.Origin, RhythmConfig.Household, "DEMO T3", null, null, default);
        var c = await s.Runtime.FinishSignIn(id, t3.Approve(url, operate), s.App, default);
        Assert.Equal((t3.Environment, Connection.Paused, "runtime"), (c.Account, c.Mode, c.Origin));
        await s.Runtime.Map(c.Id, FakeT3.MappedProject, "agent-demo", new HashSet<string> { "agent-demo" }, s.App, default);
        await s.Host.SetMode(c.Id, operate ? mode : Connection.Observe, s.App, default);
        await s.Runtime.ObserveAll(default);
        return (await s.Host.Store.Connection(c.Id, default))!;
    }

    async Task<(Guid Id, int Version)> Dashboard(Stack s, string title = "Agents")
    {
        var draft = new DashboardDraft(title, "", "<p>Agents</p>", [new("sessions", "sessions", null!)], "First version.",
            [.. T3Runtime.Verbs.Select(v => new DashboardWrite(v, "session", Verb: v))]);
        Assert.Null(draft.Problem());
        var (id, version) = await s.Dashboards.Save(s.House, null, null, draft, [], "First version.", default);
        await s.Dashboards.AllowEdits(s.App, id, version, true, default);
        return (id, version);
    }

    static async Task<JsonObject> Act(Stack s, (Guid Id, int Version) d, string verb, object change) =>
        JsonNode.Parse(await s.Writer.Write(s.App, d.Id, d.Version, verb, JsonSerializer.SerializeToElement(change), default))!["action"]!.AsObject();

    static async Task<string> Refused(Stack s, (Guid Id, int Version) d, string verb, object change) =>
        (await Assert.ThrowsAsync<DashboardWriteRefused>(() => s.Writer.Write(s.App, d.Id, d.Version, verb, JsonSerializer.SerializeToElement(change), default))).Message;

    async Task<JsonObject> Feed(Stack s, params DashboardFeed[] more)
    {
        var feeds = new DashboardFeeds(s.Db, s.Map, s.Registry, MemoryToolSettings.With("tools: on, work: on"));
        return (await feeds.Read(s.App, [new("sessions", "sessions", null!), .. more], false, default))["feeds"]!.AsObject();
    }

    static JsonObject Session(JsonObject feed, string thread) =>
        feed["sessions"]!.AsArray().Select(x => x!.AsObject()).Single(x => (string?)x["thread"] == thread);

    async Task<long> Count(string sql, params (string, object)[] args)
    {
        await using var cmd = fixture.Source.CreateCommand(sql);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    async Task<Guid> Work(Stack s, string words) =>
        (await new MemoryStore(fixture.Source).CreateWork(s.House, new("DEMO: " + words, Project: "agent-demo"), "task", "ready", null, null,
            MemoryLogins.Mcp, default)).Write.Id;

    [PostgresFact] public async Task Mapped_sessions_are_visible_with_their_links_and_nothing_of_their_words_is_kept()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        await Work(s, "a collection for the sessions");
        var c = await Connect(s, t3);
        var feed = (await Feed(s))["sessions"]!.AsObject();
        Assert.Equal("ok", (string?)feed["status"]);
        var threads = feed["sessions"]!.AsArray().Select(x => (string)x!["thread"]!).ToHashSet();
        Assert.Equal(new HashSet<string> { FakeT3.Manual, FakeT3.Lead, FakeT3.Child, FakeT3.TwinA, FakeT3.TwinB }, threads);
        // The unmapped project's session is never listed, kept or controlled.
        Assert.Equal(0L, await Count("SELECT count(*) FROM agent_threads WHERE thread_id=@t", ("t", FakeT3.Unmapped)));

        var manual = Session(feed, FakeT3.Manual);
        Assert.True((bool)manual["unlinked"]!);
        Assert.Equal(("user", "app", "running"), ((string?)manual["createdBy"], (string?)manual["creationSource"], (string?)manual["status"]));
        Assert.Equal($"https://app.t3.codes/threads/{t3.Environment}/{FakeT3.Manual}", (string?)manual["link"]);
        // Connections lists where every one of its links starts, the launcher's whole rule for opening one outside itself.
        var overview = await ConnectorStatus.Overview(fixture.Source, TestSettings.Use(), null, default);
        var row = overview["connections"]!.AsArray().Single(r => (string?)r!["id"] == c.Id.ToString("D"));
        Assert.Equal($"https://app.t3.codes/threads/{t3.Environment}/", (string?)row!["runtime"]!["linkPrefix"]);
        Assert.StartsWith((string)row["runtime"]!["linkPrefix"]!, (string)manual["link"]!);
        Assert.Equal(("model-demo", "t3/demo-branch"), ((string?)manual["model"], (string?)manual["branch"]));
        Assert.Null(manual["effort"]);
        // The lead and its worker: T3's own parent link, both ways.
        var child = Session(feed, FakeT3.Child);
        Assert.Equal((FakeT3.Lead, "subagent"), ((string?)child["parent"], (string?)child["relationship"]));
        Assert.Contains(FakeT3.Child, Session(feed, FakeT3.Lead)["children"]!.AsArray().Select(x => (string)x!));
        Assert.Contains("delegated", (string?)child["controls"]!["interrupt"]!["reason"]);
        // Two sessions with one title stay two; one session's three runs are one session with three runs.
        Assert.Equal(3, Session(feed, FakeT3.TwinA)["runs"]!.AsArray().Count);
        Assert.Equal(1L, await Count("SELECT count(*) FROM agent_threads WHERE thread_id=@t", ("t", FakeT3.TwinA)));
        Assert.True((bool)Session(feed, FakeT3.TwinB)["unlinked"]!);

        // The capability matrix: resume visibly unavailable, the controls allowed in operate mode.
        var matrix = feed["connections"]![0]!["capabilities"]!;
        Assert.False((bool)matrix["resume"]!["supported"]!);
        Assert.Contains("no resume operation", (string?)matrix["resume"]!["reason"]);
        Assert.True((bool)matrix["steer"]!["supported"]!);
        Assert.Equal("0.1.11", (string?)feed["connections"]![0]!["environment"]!["version"]);

        // No prompt, message or token anywhere Rhythm keeps or answers anything.
        var token = new ConnectorCredentials(Path.Combine(root, "data")).Read(c.Id)!;
        foreach (var words in new[] { FakeT3.Secretish, token })
        {
            Assert.Equal(0L, await Count("""
                SELECT (SELECT count(*) FROM agent_threads t WHERE t::text LIKE @k)+(SELECT count(*) FROM agent_turns r WHERE r::text LIKE @k)
                  +(SELECT count(*) FROM agent_actions a WHERE a::text LIKE @k)+(SELECT count(*) FROM connector_connections c WHERE c::text LIKE @k)
                  +(SELECT count(*) FROM connector_events e WHERE e::text LIKE @k)
                """, ("k", "%" + words + "%")));
            Assert.DoesNotContain(words, (await Feed(s)).ToJsonString(), StringComparison.Ordinal);
            Assert.DoesNotContain(words, (await AppConnectors.Call(s.Host, s.App, JsonSerializer.SerializeToElement(new { }), default)).ToJsonString(), StringComparison.Ordinal);
        }

        // Unmapping a project removes its sessions at once; disconnecting ends the sign-in at T3 and forgets them.
        await s.Runtime.Map(c.Id, FakeT3.MappedProject, null, new HashSet<string>(), s.App, default);
        Assert.Equal(0L, await Count("SELECT count(*) FROM agent_threads"));
        await s.Runtime.Map(c.Id, FakeT3.MappedProject, "agent-demo", new HashSet<string> { "agent-demo" }, s.App, default);
        await s.Runtime.ObserveAll(default);
        Assert.Equal(5L, await Count("SELECT count(*) FROM agent_threads"));
        await s.Host.Disconnect(c.Id, s.App, default);
        Assert.Equal(0L, await Count("SELECT count(*) FROM agent_threads"));
        Assert.Equal(RuntimeCallFailed.Unauthorized, (await Assert.ThrowsAsync<RuntimeCallFailed>(() =>
            new T3Client(t3.Handler).Open(T3Client.Endpoint(FakeT3.Origin), token, default))).Kind);
    }

    [PostgresFact] public async Task Steer_and_interrupt_on_an_unlinked_session_are_confirmed_by_observation_and_bind_nothing()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        var claims = await Count("SELECT count(*) FROM memory_work_claims");
        var states = await Count("SELECT count(*) FROM memory_work_states");

        var steer = Guid.NewGuid();
        var sent = await Act(s, d, "steer", new { connection = c.Id, thread = FakeT3.Manual, message = "DEMO: please also run the tests.", request = steer });
        Assert.Equal(("confirmed", "steered"), ((string?)sent["state"], (string?)sent["delivery"]));
        // A second click is the same action: nothing is sent again.
        Assert.Equal("confirmed", (string?)(await Act(s, d, "steer", new { connection = c.Id, thread = FakeT3.Manual, message = "DEMO: please also run the tests.", request = steer }))["state"]);
        Assert.Equal(1, t3.Count("t3_thread_send"));
        Assert.Contains("belongs to another action", await Refused(s, d, "steer", new { connection = c.Id, thread = FakeT3.Manual, message = "DEMO: something else", request = steer }));

        var stop = await Act(s, d, "interrupt", new { connection = c.Id, thread = FakeT3.Manual, run = "run-manual-2", request = Guid.NewGuid() });
        Assert.Equal(("confirmed", "run-manual-2"), ((string?)stop["state"], (string?)stop["run"]));
        Assert.Equal("interrupted", t3.Threads[FakeT3.Manual].Runs[^1].Status);

        // Neither gave the session work, a grant or a claim.
        Assert.True((bool)Session((await Feed(s))["sessions"]!.AsObject(), FakeT3.Manual)["unlinked"]!);
        Assert.Equal(claims, await Count("SELECT count(*) FROM memory_work_claims"));
        Assert.Equal(states, await Count("SELECT count(*) FROM memory_work_states"));

        // A stopped run offers only what can follow it: a message for a new turn, no interrupt, no resume.
        await s.Runtime.ObserveAll(default);
        var manual = Session((await Feed(s))["sessions"]!.AsObject(), FakeT3.Manual);
        Assert.Equal(("interrupted", false, true, false), ((string?)manual["status"], (bool)manual["controls"]!["interrupt"]!["ok"]!,
            (bool)manual["controls"]!["steer"]!["ok"]!, (bool)manual["controls"]!["resume"]!["ok"]!));
        Assert.Equal("new turn", (string?)manual["controls"]!["steer"]!["delivery"]);
        Assert.Equal(["confirmed", "confirmed"], manual["actions"]!.AsArray().Select(a => (string)a!["state"]!));
        Assert.Contains("Nothing is running", await Refused(s, d, "interrupt", new { connection = c.Id, thread = FakeT3.Manual, request = Guid.NewGuid() }));
        Assert.Contains("no resume operation", await Refused(s, d, "resume", new { connection = c.Id, thread = FakeT3.Manual, request = Guid.NewGuid() }));
    }

    [PostgresFact] public async Task A_lost_answer_stays_unknown_and_settles_once_by_observation_across_a_restart()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        var request = Guid.NewGuid();
        t3.DropNextAnswer = true;
        var lost = await Act(s, d, "steer", new { connection = c.Id, thread = FakeT3.TwinB, message = "DEMO: start on the docs.", request });
        Assert.Equal(("unknown", "no_answer"), ((string?)lost["state"], (string?)lost["code"]));
        Assert.Equal(1, t3.Count("t3_thread_send"));
        // A second click while it is unknown sends nothing.
        Assert.Equal("unknown", (string?)(await Act(s, d, "steer", new { connection = c.Id, thread = FakeT3.TwinB, message = "DEMO: start on the docs.", request }))["state"]);
        Assert.Equal(1, t3.Count("t3_thread_send"));

        // After a restart, the read-back finds the message in the session by its fingerprint: one logical action.
        var after = await Start(t3, s.App, s.House);
        await using (var age = fixture.Source.CreateCommand("UPDATE agent_actions SET created_at=created_at-interval '3 minutes'")) await age.ExecuteNonQueryAsync();
        Assert.Equal(1, await after.Runtime.Reconcile(default));
        var settled = (await after.Runtime.Agents.Action(request, default))!;
        Assert.Equal(AgentAction.Confirmed, settled.State);
        Assert.Equal(1, t3.Count("t3_thread_send"));
        Assert.Equal(1, t3.Threads[FakeT3.TwinB].Items.Count(m => m.Text == "DEMO: start on the docs."));

        // A queued message stays queued until observation shows its turn started.
        t3.QueueSends = true;
        var queued = await Act(after, d, "steer", new { connection = c.Id, thread = FakeT3.Child, message = "DEMO: after this turn, write it up.", request = Guid.NewGuid() });
        Assert.Equal(("queued", "queued"), ((string?)queued["state"], (string?)queued["delivery"]));
    }

    [PostgresFact] public async Task A_retry_across_a_new_sign_in_is_refused_and_a_lost_launch_never_starts_twice()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        var work = await Work(s, "write the release notes");

        // Under the same sign-in, a retry of a lost launch is matched by T3 and answers the session it started.
        var same = Guid.NewGuid();
        t3.DropNextAnswer = true;
        object Launch(Guid request, Guid? item = null, bool retry = false) => item is { } w
            ? new { connection = c.Id, project = FakeT3.MappedProject, title = "DEMO launched", message = "DEMO: begin.", work = w.ToString(), request, retry }
            : new { connection = c.Id, project = FakeT3.MappedProject, title = "DEMO launched", message = "DEMO: begin.", request, retry };
        Assert.Equal("unknown", (string?)(await Act(s, d, "launch", Launch(same)))["state"]);
        var retried = await Act(s, d, "launch", Launch(same, retry: true));
        Assert.Equal("confirmed", (string?)retried["state"]);
        Assert.Equal(1, t3.Count("t3_thread_launch"));

        // A launch for a work item whose answer is lost, then a new sign-in: its retry is refused, its reservation holds.
        var first = Guid.NewGuid();
        t3.DropNextAnswer = true;
        Assert.Equal("unknown", (string?)(await Act(s, d, "launch", Launch(first, work)))["state"]);
        Assert.Equal(2, t3.Count("t3_thread_launch"));
        var (again, url, _, _) = await s.Runtime.Reauthorize(c.Id, null, default);
        c = await s.Runtime.FinishSignIn(again, t3.Approve(url), s.App, default);
        Assert.Equal(2, T3Runtime.SignIn(c));
        Assert.Contains("signed in to T3 again", await Refused(s, d, "launch", Launch(first, work, retry: true)));
        Assert.Contains("never started twice", await Refused(s, d, "launch", Launch(Guid.NewGuid(), work)));
        await using (var age = fixture.Source.CreateCommand("UPDATE agent_actions SET created_at=created_at-interval '3 minutes'")) await age.ExecuteNonQueryAsync();
        await s.Runtime.Reconcile(default);
        var held = (await s.Runtime.Agents.Action(first, default))!;
        Assert.Equal(AgentAction.Unknown, held.State);
        Assert.Contains("signed in again", held.Reason);
        Assert.Equal(2, t3.Count("t3_thread_launch"));

        // No person links the session it started (that went with the links): the person releases the lost launch, and the
        // session T3 started shows no work. Its reason says what to do.
        await s.Runtime.ObserveAll(default);
        var launched = t3.Threads.Keys.Where(k => k.StartsWith("thread-demo-launched-", StringComparison.Ordinal)).Order().Last();
        Assert.DoesNotContain("link", held.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("T3's answer was lost and Rhythm has signed in again since, so T3 can't match a retry to it. Release it, then start it again.", held.Reason);
        // A page saved before this release that still declares Link is refused when it uses it, in the existing words.
        await using (var old = fixture.Source.CreateCommand("""
            UPDATE dashboard_versions SET writes=writes||'[{"name":"link","kind":"session","verb":"link"}]'::jsonb WHERE dashboard_id=@d AND version=@v
            """))
        {
            old.Parameters.AddWithValue("d", d.Id); old.Parameters.AddWithValue("v", d.Version);
            Assert.Equal(1, await old.ExecuteNonQueryAsync());
        }
        await s.Dashboards.AllowEdits(s.App, d.Id, d.Version, true, default);
        Assert.Equal("A session write's verb is steer, interrupt, launch, resume, release, model, archive, fresh.",
            await Refused(s, d, "link", new { connection = c.Id, thread = launched, work = work.ToString() }));
        Assert.Equal("failed", (string?)(await Act(s, d, "release", new { connection = c.Id, request = first }))["state"]);
        Assert.True((bool)Session((await Feed(s))["sessions"]!.AsObject(), launched)["unlinked"]!);
        // Launched again for the work item, under the sign-in now in force: its confirmed launch gives the session its work.
        var again2 = Guid.NewGuid();
        Assert.Equal("confirmed", (string?)(await Act(s, d, "launch", Launch(again2, work)))["state"]);
        await s.Runtime.ObserveAll(default);
        var started = (string)(await s.Runtime.Agents.Action(again2, default))!.Receipt!["threadId"]!;
        var row = Session((await Feed(s))["sessions"]!.AsObject(), started);
        Assert.Equal(("launch", $"Launched from Agent Team, request {again2:D}", false),
            ((string?)row["work"]![0]!["source"], (string?)row["work"]![0]!["evidence"], (bool)row["unlinked"]!));
        Assert.Equal(3, t3.Count("t3_thread_launch"));
        Assert.Equal(0L, await Count("SELECT count(*) FROM memory_work_claims WHERE memory_id=@w", ("w", work)));
    }

    [PostgresFact] public async Task Default_launch_checks_the_project_and_translates_T3_refusals()
    {
        await Clean();
        var t3 = new FakeT3 { DefaultModel = false };
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        object Launch() => new { connection = c.Id, project = FakeT3.MappedProject, title = "DEMO launch", message = "DEMO: begin.", request = Guid.NewGuid() };
        var projects = await s.Runtime.Projects(c.Id, default);
        var mapped = projects.Single(p => (string?)p!["id"] == FakeT3.MappedProject);
        Assert.Contains("Set a default model", (string?)mapped!["launchReason"]);
        Assert.Contains("Set a default model", await Refused(s, d, "launch", Launch()));
        Assert.Equal(0, t3.Count("t3_thread_launch"));
        t3.DefaultModel = true;
        foreach (var (code, expected) in new[] { ("invalid_request", "default model"), ("project_not_found", "could not find this project"), ("capability_denied", "this sign-in may not") })
        {
            t3.LaunchRefusal = code;
            var answer = await Act(s, d, "launch", Launch());
            Assert.Equal(code, (string?)answer["code"]);
            Assert.Contains(expected, (string?)answer["reason"]);
            Assert.DoesNotContain("DEMO refusal", (string?)answer["reason"]);
        }
    }

    [PostgresFact] public async Task Signing_in_again_revokes_the_replaced_grant_and_reports_an_unconfirmed_revocation()
    {
        await Clean();
        var t3 = new FakeT3 { AdvertiseRevoke = false };
        var s = await Start(t3);
        var c = await Connect(s, t3);
        // The existing install predates both the saved issuer and a T3 revocation endpoint.
        await using (var legacySettings = fixture.Source.CreateCommand("UPDATE connector_connections SET settings=settings-'issuer' WHERE id=@id"))
        {
            legacySettings.Parameters.AddWithValue("id", c.Id);
            await legacySettings.ExecuteNonQueryAsync();
        }
        var before = await ConnectorStatus.Overview(fixture.Source, TestSettings.Use(), null, default);
        var legacy = before["connections"]!.AsArray().Single(r => (string?)r!["id"] == c.Id.ToString("D"));
        Assert.Contains("did not advertise token revocation", (string?)legacy!["runtime"]!["revocationWarning"]);
        // The same issuer gains revocation support after a server upgrade.
        t3.AdvertiseRevoke = true;
        async Task<Connection> Again()
        {
            var (id, url, _, _) = await s.Runtime.Reauthorize(c.Id, null, default);
            return await s.Runtime.FinishSignIn(id, t3.Approve(url), s.App, default);
        }
        var success = await Again();
        Assert.Equal(1, t3.ActiveSignIns);
        Assert.False((bool)success.Settings["revocationWarning"]!);
        t3.RefuseRevoke = true;
        var failed = await Again();
        Assert.Equal(2, t3.ActiveSignIns);
        Assert.True((bool)failed.Settings["revocationWarning"]!);
        Assert.Equal("ok", (await s.Runtime.Probe(failed, default)).State);
        var overview = await ConnectorStatus.Overview(fixture.Source, TestSettings.Use(), null, default);
        var row = overview["connections"]!.AsArray().Single(r => (string?)r!["id"] == c.Id.ToString("D"));
        Assert.Contains("revoke the old Rhythm session", (string?)row!["runtime"]!["revocationWarning"]);
    }

    [PostgresFact] public async Task Each_refusal_says_its_own_reason()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        var d = await Dashboard(s);
        object Steer(string thread, Guid? connection = null) => new { connection = connection ?? c.Id, thread, message = "DEMO: hello.", request = Guid.NewGuid() };

        // A wrong target: an unmapped project's session, or a connection that isn't here.
        Assert.Contains("isn't one Rhythm observes", await Refused(s, d, "steer", Steer(FakeT3.Unmapped)));
        Assert.Contains("isn't here", await Refused(s, d, "steer", Steer(FakeT3.Manual, Guid.NewGuid())));
        // A stale dashboard version: a page of an older version than the newest asks nothing.
        var draft = new DashboardDraft("Agents", "", "<p>Agents</p>", [new("sessions", "sessions", null!)], "Second version.", [new("steer", "session", Verb: "steer")]);
        await s.Dashboards.Save(s.House, d.Id, null, draft, [], "Second version.", default);
        Assert.Contains("version 2 is the newest", await Refused(s, d, "steer", Steer(FakeT3.Manual)));
        d = await Dashboard(s, "Agents again");

        // Work a launch from Agent Team started, held by another's claim: the claim's holder owns the session's controls.
        var held = await Work(s, "a task a worker holds");
        var launch = Guid.NewGuid();
        Assert.Equal("confirmed", (string?)(await Act(s, d, "launch", new { connection = c.Id, project = FakeT3.MappedProject, title = "DEMO held session",
            message = "DEMO: begin.", work = held.ToString(), request = launch }))["state"]);
        await s.Runtime.ObserveAll(default);
        var started = (string)(await s.Runtime.Agents.Action(launch, default))!.Receipt!["threadId"]!;
        await new MemoryStore(fixture.Source).ClaimWork(s.House, held, null, "DEMO worker - demo-helper", null, MemoryLogins.Mcp, default);
        Assert.Contains("DEMO worker - demo-helper holds the work this session works on", await Refused(s, d, "steer", Steer(started)));

        // Signed out at T3 (revoked, or past its 30 days): refused as such, and the connection says so.
        t3.Revoke();
        var refused = await Act(s, d, "steer", Steer(FakeT3.TwinB));
        Assert.Equal(("refused", "unavailable"), ((string?)refused["state"], (string?)refused["code"]));
        Assert.Contains("expired or was revoked", (string?)refused["reason"]);
        Assert.Equal("unauthorized", (await s.Host.Store.Connection(c.Id, default))!.HealthState);
        Assert.Contains("unauthorized", await Refused(s, d, "steer", Steer(FakeT3.Manual)));
    }

    [PostgresFact] public async Task A_read_only_sign_in_observes_and_offers_no_controls()
    {
        await Clean();
        var t3 = new FakeT3 { Environment = "env-demo-readonly" };
        var s = await Start(t3);
        var c = await Connect(s, t3, operate: false);
        Assert.Equal("read-only", T3Runtime.Access(c));
        Assert.Contains("read only", (await Assert.ThrowsAsync<ConnectorRefused>(() => s.Host.SetMode(c.Id, Connection.Operate, s.App, default))).Message);
        var feed = (await Feed(s))["sessions"]!.AsObject();
        var manual = Session(feed, FakeT3.Manual);
        Assert.False((bool)manual["controls"]!["steer"]!["ok"]!);
        Assert.Contains("read only", (string?)manual["controls"]!["steer"]!["reason"]);
        // An older server without a tool keeps that control visibly unavailable.
        t3.MissingTools.Add("t3_thread_launch");
        await s.Host.Check(c.Id, null, default);
        var matrix = T3Runtime.Capabilities((await s.Host.Store.Connection(c.Id, default))!);
        Assert.Contains("has no t3_thread_launch", (string?)matrix["launch"]!["reason"]);
    }

    [PostgresFact] public async Task A_stale_T3_feed_leaves_the_other_feeds_usable()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var c = await Connect(s, t3);
        t3.Down = true;
        await s.Runtime.ObserveAll(default);
        var feeds = await Feed(s, new DashboardFeed("weights", "log", null!, Log: "demo-weights", Subject: "household"));
        Assert.Equal("ok", (string?)feeds["weights"]!["status"]);
        var sessions = feeds["sessions"]!.AsObject();
        Assert.Equal("ok", (string?)sessions["status"]);
        Assert.True((bool)sessions["connections"]![0]!["stale"]!);
        Assert.Contains("did not answer", (string?)sessions["connections"]![0]!["failure"]);
        Assert.Contains("out of date", (string?)Session(sessions, FakeT3.Manual)["controls"]!["steer"]!["reason"]);
        // With no environment connected the feed is unavailable, and the page reads every other feed as before.
        t3.Down = false;
        await s.Host.Disconnect(c.Id, s.App, default);
        feeds = await Feed(s, new DashboardFeed("weights", "log", null!, Log: "demo-weights", Subject: "household"));
        Assert.Equal(("unavailable", "ok"), ((string?)feeds["sessions"]!["status"], (string?)feeds["weights"]!["status"]));
    }
}
