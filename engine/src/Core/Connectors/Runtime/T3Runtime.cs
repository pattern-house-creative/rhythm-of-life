using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Knowledge.Relationships;

namespace Knowledge.Connectors;

// T3 Code as an agent runtime (docs/dev/agent-sessions.md): the connections people make to T3 environments, what Rhythm
// observes there, the Agent Team sessions feed, and the actions a person may ask of a session. Rhythm talks to each
// environment directly, over T3's own MCP server and sign-in, through no provider or proxy of its own.
//
// - Connect: a person starts sign-in in Connections and approves it in T3. The app receives the return or accepts
//   a pasted loopback address. The connection is bound to the environment the token opens (t3_environment_read) and starts paused. A sign-in
//   again for the same environment replaces the token and moves the sign-in serial on; another environment is refused.
// - Map: only threads of a T3 project mapped to a Rhythm collection are listed, kept, shown or controlled; mappings are
//   applied before anything is stored and again at every action.
// - Observe: each minute, each connection that is on lists its environment's threads (scoped cursor polling, at most
//   500), keeps the mapped ones' execution metadata, and reads again a bounded number of threads (those that changed,
//   run or hold requests, then each recent one once per engine process) for their runs and held-request counts. While
//   someone watches Agent Team (Watching), a quick pass every 15 seconds between those lists them again and reads only
//   the threads whose listing moved, that hold requests or that stopped lately.
// - Questions (T3Questions.cs): each pass also asks the threads T3 lists with a pending request which questions they hold,
//   kept in memory only as a snapshot for Agent Team's Needs you, never as a record.
// - Act: steer (a message to the session, delivered as T3 decides: started, steered or queued), interrupt (a top-level
//   session's running turn), launch (a new session in a mapped project, optionally for a work item), release (a launch
//   whose outcome stays unknown), model (the session's model for its next turn, in the same thread), answer (a person's
//   choice for a question T3 holds, from Agent Team), archive (the session archived in T3, what it holds ended in the same
//   step, its Undo unarchiving it) and fresh (the orchestrator's or a lead's own brief as a fresh-context message, between
//   turns): T3Archive.cs. Each action is recorded before it is sent under a request id T3
//   receives as its clientRequestId, then confirmed by observation or, for a model or an answer, by T3's own answer; an
//   answer, which T3 matches by no request id, is never sent again. A session's ticket is its lane's, else the one the
//   launch that started it was for (docs/dev/agent-sessions.md); no person links one by hand.
public sealed partial class T3Runtime(ConnectorStore store, AgentStore agents, ConnectorCredentials credentials, T3Client? client = null,
    T3SignIn? signIn = null, TimeProvider? clock = null)
{
    public const string Connector = "t3", Name = "T3 Code", DefaultApp = "https://app.t3.codes";
    // MaxBrief: a dispatched lead's instructions (T3 takes far more; a person's message stays within MaxMessage).
    public const int MaxThreads = 500, PageSize = 50, MaxDetailReads = 25, MaxMessage = 4000, MaxBrief = 12000, MaxTitle = 120, FeedThreads = 300;
    // The most a launch may carry when its caller asks for more than MaxBrief (T3 takes 120,000 characters), and the
    // largest result schema it sends (T3 takes 32,000).
    public const int MaxLaunchMessage = 60000, MaxOutputSchema = 8000;
    // The room a dispatch message (a lead's brief or wake) has on top of MaxBrief for the standing rules for agents
    // (migration 145, Dispatcher.StandingBlock), so carrying them never cuts what the message held before.
    public const int MaxStanding = 6600;
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(5), OpenAfter = TimeSpan.FromMinutes(2);
    public static readonly string[] Verbs = ["steer", "interrupt", "launch", "resume", "release", "model", "archive", "fresh"];
    // The tools each operation needs on the environment's MCP server.
    static readonly string[] ObserveTools = ["t3_environment_read", "t3_thread_list", "t3_thread_read"];
    static readonly Dictionary<string, string> ControlTools = new(StringComparer.Ordinal)
        { ["steer"] = "t3_thread_send", ["interrupt"] = "t3_thread_interrupt", ["launch"] = "t3_thread_launch" };
    // orchestrator_capabilities: the providers and models T3 offers now, which dispatch picks models from.
    // t3_thread_configure: a session's model, which dispatch sets before it continues a session on another model.
    // t3_pending_request: the questions a session holds for a person, read for Needs you and answered from Agent Team.
    // t3_thread_organize: a session archived from Agent Team, and unarchived by its Undo (T3 deletes no thread).
    static readonly string[] KnownTools = [.. ObserveTools, "t3_project_list", "orchestrator_capabilities", "t3_thread_configure", "t3_pending_request",
        OrganizeTool, .. ControlTools.Values];
    // T3's permission modes, lowest first.
    public static readonly string[] RuntimeModes = ["approval-required", "auto-accept-edits", "auto", "full-access"];
    static readonly HashSet<string> Running = new(StringComparer.Ordinal) { "preparing", "queued", "starting", "running", "waiting" };
    static readonly HashSet<string> Ended = new(StringComparer.Ordinal) { "completed", "interrupted", "failed", "cancelled", "rolled_back" };

    readonly T3Client t3 = client ?? new T3Client();
    // What each listed session waits on: the requests T3 holds for a person (questions and approvals), from the newest read
    // of the thread itself (T3's listing does not carry the count; null until this engine has read the thread), and its
    // background tasks and whether it waits on a thread of its own, from the last listing. Kept in memory only
    // (docs/dev/agent-team.md).
    readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid Connection, string Thread), (int? Pending, int Background, bool Blocked)> waits = new();
    // The threads this engine has read once since it started: an unchanged thread is read once anyway, so a question asked
    // before a start shows. ReadOnceWithin: a stopped thread last updated longer ago than this is not read for it.
    readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid Connection, string Thread), byte> detailed = new();
    // When T3 snoozed each listed thread until, from the last listing or read (null: not snoozed). Kept in memory only.
    readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid Connection, string Thread), DateTimeOffset?> snoozes = new();
    // What orchestrator_capabilities answered, read at most every OfferFor per connection, with the models searched for.
    readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, (DateTimeOffset At, ModelOffer Offer, IReadOnlySet<string> Searched)> offers = new();
    public static readonly TimeSpan OfferFor = TimeSpan.FromMinutes(2);
    // The install's time zone, for the times Agent Team and texts to a person show (command output and JSON keep UTC).
    public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Utc;
    public static readonly TimeSpan ReadOnceWithin = TimeSpan.FromDays(3);
    // A thread updated this recently is read again every pass: a question that arrives as its turn ends (Codex's async
    // form) need not move its update time once more.
    public static readonly TimeSpan ReadAgainWithin = TimeSpan.FromMinutes(10);
    // An interrupt's run is read again this often, this many times, right after it is sent, so it confirms within seconds.
    public static readonly TimeSpan InterruptCheckEvery = TimeSpan.FromSeconds(1);
    public const int InterruptChecks = 6;
    readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, IReadOnlyDictionary<string, string?>> launchReasons = new();
    readonly SemaphoreSlim replacingSignIn = new(1);
    const string MissingDefault = "Set a default model for this project in T3 before launching a session with the project default.";
    const string UnknownDefault = "Rhythm could not verify the project's default model in T3.";
    const string MissingProject = "T3 no longer lists this project. Check its mapping in Connections.";
    internal const string RevocationWarning = "T3 has not confirmed that a previous Rhythm sign-in ended. Check the sessions in T3 and revoke the old Rhythm session.";
    readonly T3SignIn signIns = signIn ?? new T3SignIn();
    readonly TimeProvider time = clock ?? TimeProvider.System;
    public AgentStore Agents => agents;
    // Whether someone is watching Agent Team now: set by the team and sessions feeds, read by the connector loop.
    public Watching Watching { get; } = new(clock);
    DateTimeOffset Now => time.GetUtcNow();

    public static bool Is(Connection c) => c.Origin == Connection.Runtime && c.Connector == Connector;

    // ---- connecting ----

    // back: the app's own address for T3 to send the browser back to once approved (T3SignIn.Back), or null for the
    // loopback address the person pastes; the answer names the redirect T3 was given.
    public async Task<(Guid SignIn, string Url, DateTimeOffset Expires, string Redirect)> StartSignIn(string address, string subject, string label,
        Guid? connection, string? back, CancellationToken ct)
    {
        if (!ConnectorProtocol.Words(label, 60)) throw new ConnectorRefused("A name is 1-60 characters on one line.");
        var endpoint = Guard(() => T3Client.Endpoint(address));
        var returns = Guard(() => T3SignIn.Back(back));
        var (pending, url) = await Guarded(() => signIns.Start(endpoint, subject, label.Trim(), connection, returns, ct));
        return (pending.Id, url, pending.Expires, pending.Redirect);
    }

    // Starts a sign-in again for an existing connection: its own address, name and subject.
    public async Task<(Guid SignIn, string Url, DateTimeOffset Expires, string Redirect)> Reauthorize(Guid id, string? back, CancellationToken ct)
    {
        var connection = await Managed(id, ct);
        return await StartSignIn(Address(connection) ?? throw new ConnectorRefused("This connection has no T3 address."), connection.Subject,
            connection.Label, connection.Id, back, ct);
    }

    public T3PendingSignIn? Pending(Guid id) => signIns.Pending(id);

    // Exchanges the code, reads which environment the token opens and binds it: a new connection (paused), the
    // disconnected one that environment had, or, for a sign-in again, the same connection with its serial moved on.
    public async Task<Connection> FinishSignIn(Guid id, string returned, Guid? principal, CancellationToken ct)
    {
        var (pending, grant) = await Guarded(() => signIns.Finish(id, returned, ct));
        T3Session session;
        JsonElement environment;
        IReadOnlySet<string> tools;
        try
        {
            session = await t3.Open(pending.Endpoint, grant.Token, ct);
            environment = await t3.Call(session, "t3_environment_read", [], ct);
            tools = await t3.Tools(session, ct);
        }
        catch (RuntimeCallFailed e) { throw new ConnectorRefused(e.Message); }
        var account = T3Client.Text(environment, "environmentId") is { } env && Safe().IsMatch(env) ? env
            : throw new ConnectorRefused("T3 did not say which environment this sign-in opens.");
        var accountLabel = T3Client.Bounded(T3Client.Text(environment, "label"), 200);
        var settings = new JsonObject
        {
            ["address"] = pending.Endpoint.ToString(), ["app"] = DefaultApp,
            ["server"] = new JsonObject { ["name"] = session.ServerName, ["version"] = T3Client.Bounded(T3Client.Text(environment, "serverVersion"), 40) ?? session.ServerVersion },
            ["mcp"] = session.ProtocolVersion,
            ["tools"] = new JsonArray([.. KnownTools.Where(tools.Contains).Select(t => (JsonNode)t)]),
            ["access"] = grant.Operate ? "operate" : "read-only",
            // The sign-in's level, from the token answer's scope (Level).
            ["level"] = grant.Level,
            ["expiresAt"] = Instant(grant.Expires), ["signedInAt"] = Instant(Now),
            ["revoke"] = grant.RevocationEndpoint, ["issuer"] = pending.Issuer,
            ["projects"] = new JsonObject(),
        };
        Connection bound;
        if (pending.Connection is { } existing)
        {
            await replacingSignIn.WaitAsync(ct);
            try
            {
                var connection = await Managed(existing, ct);
                if (connection.Account != account)
                    throw new ConnectorRefused("That sign-in opens a different T3 environment. Connect it as a connection of its own; this one keeps its sign-in.");
                var previous = credentials.Read(existing);
                var replaced = previous != grant.Token;
                // A T3 upgrade may start advertising revocation. Re-discover it only for the original issuer.
                // Legacy T3 connections predate the stored issuer and used the environment origin as issuer.
                var issuer = connection.Settings["issuer"]?.GetValue<string>()
                    ?? (Address(connection) is { } address ? new Uri(address).GetLeftPart(UriPartial.Authority) : null);
                var revoke = connection.Settings["revoke"]?.GetValue<string>()
                    ?? (issuer == pending.Issuer ? grant.RevocationEndpoint : null);
                var previousWarning = connection.Settings["revocationWarning"]?.GetValue<bool>() == true;
                settings["app"] = connection.Settings["app"]?.DeepClone() ?? DefaultApp;
                settings["projects"] = connection.Settings["projects"]?.DeepClone() ?? new JsonObject();
                settings["signIn"] = SignIn(connection) + 1;
                // Leave a visible warning until T3 confirms. A lost response or engine restart must not look like success.
                settings["revocationWarning"] = replaced || previousWarning;
                credentials.Save(existing, grant.Token);
                try { await store.Settings(existing, settings, Collections(settings), "signed-in", principal, CancellationToken.None); }
                catch
                {
                    if (previous is not null) credentials.Save(existing, previous);
                    else credentials.Delete(existing);
                    if (replaced) await signIns.Revoke(grant.RevocationEndpoint, grant.Token, CancellationToken.None);
                    throw;
                }
                if (replaced && previous is not null &&
                    await signIns.Revoke(revoke, previous, CancellationToken.None) && !previousWarning)
                    await store.PatchRuntimeSettings(existing, new JsonObject { ["revocationWarning"] = false }, CancellationToken.None);
                await store.Health(existing, "ok", null, CancellationToken.None, accountLabel);
                bound = (await store.Connection(existing, CancellationToken.None))!;
            }
            finally { replacingSignIn.Release(); }
        }
        else
        {
            var (connection, revived) = await store.ConnectRuntime(Connector, pending.Subject, pending.Label, account, accountLabel, principal, ct);
            if (revived)
            {
                settings["app"] = connection.Settings["app"]?.DeepClone() ?? DefaultApp;
                settings["projects"] = connection.Settings["projects"]?.DeepClone() ?? new JsonObject();
            }
            settings["signIn"] = SignIn(connection) + (revived ? 1 : 0);
            credentials.Save(connection.Id, grant.Token);
            await store.Settings(connection.Id, settings, Collections(settings), null, principal, ct);
            bound = (await store.Connection(connection.Id, ct))!;
        }
        return bound;
    }

    // Health now: the token still opens the bound environment, and the capability matrix as the server lists it.
    public async Task<(string State, string? Reason, string? AccountLabel)> Probe(Connection connection, CancellationToken ct)
    {
        if (credentials.Read(connection.Id) is not { } token) return ("unauthorized", "Its sign-in is missing: sign in to T3 again.", null);
        if (Address(connection) is not { } address) return ("error", "This connection has no T3 address.", null);
        try
        {
            var session = await t3.Open(T3Client.Endpoint(address), token, ct);
            var environment = await t3.Call(session, "t3_environment_read", [], ct);
            if (T3Client.Text(environment, "environmentId") != connection.Account)
                return ("error", "The sign-in now opens a different T3 environment. Connect that one as a connection of its own.", null);
            var tools = await t3.Tools(session, ct);
            var settings = new JsonObject();
            settings["tools"] = new JsonArray([.. KnownTools.Where(tools.Contains).Select(t => (JsonNode)t)]);
            settings["server"] = new JsonObject { ["name"] = session.ServerName, ["version"] = T3Client.Bounded(T3Client.Text(environment, "serverVersion"), 40) ?? session.ServerVersion };
            await store.PatchRuntimeSettings(connection.Id, settings, ct);
            return ("ok", null, T3Client.Bounded(T3Client.Text(environment, "label"), 200));
        }
        catch (RuntimeCallFailed e) { return (Health(e), e.Message, null); }
    }

    static string Health(RuntimeCallFailed e) => e.Kind switch
    {
        RuntimeCallFailed.Unauthorized => "unauthorized",
        RuntimeCallFailed.Unreachable or RuntimeCallFailed.Transport => "unreachable",
        _ => "error",
    };

    // The environment's projects, live, with the collection each is mapped to.
    public async Task<JsonArray> Projects(Guid id, CancellationToken ct)
    {
        var connection = await Managed(id, ct);
        var session = await Session(connection, ct);
        return await ProjectList(connection, session, ct);
    }

    async Task<JsonArray> ProjectList(Connection connection, T3Session session, CancellationToken ct)
    {
        var found = new JsonArray();
        var mapped = connection.Settings["projects"] as JsonObject ?? [];
        int? cursor = null;
        try
        {
            for (var page = 0; page < 10; page++)
            {
                var args = new JsonObject { ["limit"] = PageSize };
                if (cursor is { } c) args["cursor"] = c;
                var answer = await t3.Call(session, "t3_project_list", args, ct);
                if (!answer.TryGetProperty("projects", out var projects) || projects.ValueKind != JsonValueKind.Array) throw T3Client.Invalid("t3_project_list lists projects");
                foreach (var p in projects.EnumerateArray())
                    if ((T3Client.Text(p, "projectId") ?? T3Client.Text(p, "id")) is { } pid && Safe().IsMatch(pid))
                    {
                        string? reason = !p.TryGetProperty("defaultModelSelection", out var selection) ? UnknownDefault
                            : string.IsNullOrWhiteSpace(T3Client.Text(selection, "model")) ? MissingDefault : null;
                        found.Add(new JsonObject
                        {
                            ["id"] = pid, ["title"] = T3Client.Bounded(T3Client.Text(p, "title") ?? T3Client.Text(p, "name"), 120) ?? pid,
                            ["collection"] = mapped[pid]?["collection"]?.GetValue<string>(), ["launchReason"] = reason,
                        });
                    }
                cursor = answer.TryGetProperty("nextCursor", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : null;
                if (cursor is null) break;
            }
        }
        catch (RuntimeCallFailed e) { throw new ConnectorRefused(e.Message); }
        // Pages may shift while T3 lists them.
        var reasons = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var p in found) reasons[(string)p!["id"]!] = (string?)p["launchReason"];
        launchReasons[connection.Id] = mapped.ToDictionary(p => p.Key,
            p => reasons.TryGetValue(p.Key, out var reason) ? reason : cursor is null ? MissingProject : UnknownDefault, StringComparer.Ordinal);
        return found;
    }

    // Maps a T3 project to a Rhythm collection, or removes its mapping (collection null). Threads of an unmapped project
    // leave at once, with their runs.
    public async Task<Connection> Map(Guid id, string project, string? collection, IReadOnlySet<string> collections, Guid? principal,
        CancellationToken ct)
    {
        var connection = await Managed(id, ct);
        if (!Safe().IsMatch(project) || project.Length > 200) throw new ConnectorRefused("A T3 project is named by its id.");
        if (collection is not null && !collections.Contains(collection)) throw new ConnectorRefused("Map it to a collection this login reads.");
        var settings = (JsonObject)connection.Settings.DeepClone();
        var projects = settings["projects"] as JsonObject ?? [];
        settings["projects"] = projects;
        if (collection is null) projects.Remove(project);
        else
        {
            if (projects.Count >= 20 && !projects.ContainsKey(project)) throw new ConnectorRefused("A connection maps at most 20 T3 projects.");
            projects[project] = new JsonObject { ["collection"] = collection };
        }
        await store.Settings(id, settings, Collections(settings), "mapped", principal, ct);
        await agents.Listed(id, [], [.. projects.Select(p => p.Key)], false, ct);
        return (await store.Connection(id, ct))!;
    }

    public async Task Disconnect(Connection connection, CancellationToken ct)
    {
        if (credentials.Read(connection.Id) is { } token)
            await signIns.Revoke(connection.Settings["revoke"]?.GetValue<string>(), token, ct);
        await agents.Forget(connection.Id, ct);
        Forget(connection.Id);
        ForgetCards(connection.Id);
        foreach (var key in detailed.Keys.Where(k => k.Connection == connection.Id).ToArray()) detailed.TryRemove(key, out _);
    }

    async Task<Connection> Managed(Guid id, CancellationToken ct)
    {
        var connection = await store.Connection(id, ct) ?? throw new ConnectorRefused("No such connection.");
        if (!Is(connection)) throw new ConnectorRefused("That is not a T3 connection.");
        if (!connection.Live) throw new ConnectorRefused("That connection is disconnected. Sign in to its environment again to bring it back.");
        return connection;
    }

    async Task<T3Session> Session(Connection connection, CancellationToken ct)
    {
        var token = credentials.Read(connection.Id) ?? throw new ConnectorRefused("Its sign-in is missing: sign in to T3 again.");
        try { return await t3.Open(T3Client.Endpoint(Address(connection) ?? throw new ConnectorRefused("This connection has no T3 address.")), token, ct); }
        catch (RuntimeCallFailed e)
        {
            if (e.Kind == RuntimeCallFailed.Unauthorized) await store.Health(connection.Id, "unauthorized", e.Message, ct);
            throw new ConnectorRefused(e.Message);
        }
    }

    // ---- observing ----

    // quick: a pass between the minute's passes while someone watches Agent Team (ConnectorJobs): the listing, the reads of
    // what moved and the questions, without the project list or the model pool, which the minute's pass keeps.
    public async Task<int> ObserveAll(CancellationToken ct, bool quick = false)
    {
        var observed = 0;
        foreach (var connection in (await store.Connections(ct)).Where(c => Is(c) && c.Runs))
        {
            try { await Observe(connection, ct, quick); observed++; }
            catch (ConnectorRefused) { }
        }
        return observed;
    }

    public async Task Observe(Connection connection, CancellationToken ct, bool quick = false)
    {
        var mapped = (connection.Settings["projects"] as JsonObject ?? []).Where(p => p.Value?["collection"] is JsonValue)
            .ToDictionary(p => p.Key, p => p.Value!["collection"]!.GetValue<string>(), StringComparer.Ordinal);
        if (mapped.Count == 0)
        {
            await agents.Listed(connection.Id, [], [], true, ct);
            await store.Listed(connection.Id, 0, null, ct);
            Forget(connection.Id);
            ForgetCards(connection.Id);
            return;
        }
        T3Session session;
        try { session = await Session(connection, ct); }
        catch (ConnectorRefused e) { await store.Listed(connection.Id, null, e.Message, ct); throw; }
        if (!quick)
            try { await ProjectList(connection, session, ct); }
            catch (ConnectorRefused) { launchReasons.TryRemove(connection.Id, out _); }
        var threads = new List<AgentThread>();
        var whole = false;
        try
        {
            int? cursor = null;
            for (var page = 0; page < MaxThreads / PageSize; page++)
            {
                var args = new JsonObject { ["allProjects"] = true, ["includeSubagents"] = true, ["limit"] = PageSize };
                if (cursor is { } c) args["cursor"] = c;
                var answer = await t3.Call(session, "t3_thread_list", args, ct);
                if (!answer.TryGetProperty("threads", out var list) || list.ValueKind != JsonValueKind.Array) throw T3Client.Invalid("t3_thread_list lists threads");
                foreach (var item in list.EnumerateArray())
                    // The mapping first: a thread of a project that is not mapped is never kept.
                    if (ThreadOf(connection.Id, item, mapped) is { } thread && threads.All(t => t.Thread != thread.Thread))
                    {
                        threads.Add(thread);
                        // T3 snoozes a thread stopped on a usage limit until its reset (snoozedUntil, null unless snoozed):
                        // kept in memory for the model pool, which reads it when T3's notice names no reset.
                        snoozes[(connection.Id, thread.Thread)] = thread.SnoozedUntil;
                        // The listing gives background work and a thread wait; a held-request count only if T3 lists one,
                        // else the count the newest read of the thread gave is kept.
                        var (pending, background, blocked) = Waits(item);
                        var key = (connection.Id, thread.Thread);
                        waits[key] = (pending ?? (waits.TryGetValue(key, out var was) ? was.Pending : null), background, blocked);
                        // Its item count, which tells a quick pass when a running thread went quiet (T3KeyCards.cs).
                        Listed(connection.Id, thread.Thread, item);
                    }
                cursor = answer.TryGetProperty("nextCursor", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : null;
                if (cursor is null) { whole = true; break; }
            }
            // Each thread read again, a bounded number a pass: first those whose listing moved since the last pass (new, or
            // its update time or state changed), so one that just started or stopped is read on the next pass however many
            // others wait; then those that hold requests for a person, run, or were updated within ReadAgainWithin (each
            // group newest first, as T3 lists them); then, newest first, those this engine has not read since it started,
            // unless archived, or stopped and last updated more than ReadOnceWithin ago. A quick pass reads the moved ones,
            // those holding requests and those stopped within ReadAgainWithin only: a running thread whose listing did not
            // move, and one not read since the start, wait for the minute's pass. The read gives the runs and the count of
            // requests T3 holds for a person, which the listing does not carry. A thread holding a key card is read again
            // every pass, and a quick pass also reads a running thread that went quiet with something new since its last
            // read (T3KeyCards.cs).
            PruneCards(connection.Id, threads, whole);
            var known = await agents.Known(connection.Id, ct);
            var now = Now;
            bool Moved(AgentThread t) => !(known.TryGetValue(t.Thread, out var before) && before.Updated == t.UpdatedAt && before.Status == t.Status);
            bool Lately(AgentThread t) => t.UpdatedAt is { } recent && now - recent <= ReadAgainWithin;
            bool Again(AgentThread t) => PendingOf(connection.Id, t.Thread) > 0 || HoldsCard(connection.Id, t.Thread)
                || (quick ? Lately(t) && !Running.Contains(t.Status) || Quiet(connection.Id, t) : Running.Contains(t.Status) || Lately(t));
            bool Unread(AgentThread t) => !detailed.ContainsKey((connection.Id, t.Thread)) && !(known.TryGetValue(t.Thread, out var before) && before.Archived)
                && (Running.Contains(t.Status) || t.UpdatedAt is not { } updated || now - updated <= ReadOnceWithin);
            var all = Enumerable.Range(0, threads.Count).ToList();
            var moved = all.Where(i => Moved(threads[i])).ToList();
            var again = all.Except(moved).Where(i => Again(threads[i])).ToList();
            var unread = quick ? [] : all.Except(moved).Except(again).Where(i => Unread(threads[i]))
                .OrderByDescending(i => threads[i].UpdatedAt ?? DateTimeOffset.MinValue).ToList();
            var runs = new List<AgentRun>();
            // The failed runs read for why they stopped (T3Stops.cs, the minute's pass only) take their reads from the same limit,
            // out of what the threads whose listing moved leave of it.
            var spare = Math.Max(0, MaxDetailReads - moved.Count);
            IReadOnlyList<AgentThread> planned = quick || spare == 0 ? [] : [.. (await PlanStops(connection.Id, threads, ct)).Take(spare)];
            foreach (var i in moved.Concat(again).Concat(unread).Take(MaxDetailReads - planned.Count).ToArray())
            {
                var t = threads[i];
                var read = await t3.Call(session, "t3_thread_read", DetailRead(t), ct);
                ReadCards(connection.Id, t, read);
                if (read.TryGetProperty("thread", out var detail) && detail.ValueKind == JsonValueKind.Object)
                {
                    threads[i] = t with
                    {
                        Branch = Branch(T3Client.Text(detail, "branch")), ActiveRun = Id(T3Client.Text(detail, "activeRunId")),
                        Archived = detail.TryGetProperty("archived", out var a) && a.ValueKind == JsonValueKind.True,
                        CheckoutKey = Checkout(detail) ?? t.CheckoutKey, Read = true,
                        Settled = t.Settled || detail.TryGetProperty("settled",out var settled) && settled.ValueKind==JsonValueKind.True,
                    };
                    var key = (connection.Id, t.Thread);
                    detailed[key] = 0;
                    snoozes[key] = At(T3Client.Text(detail, "snoozedUntil"));
                    if (Waits(detail).Pending is { } held && waits.TryGetValue(key, out var w)) waits[key] = (held, w.Background, w.Blocked);
                }
                if (read.TryGetProperty("recentRuns", out var recent) && recent.ValueKind == JsonValueKind.Array)
                    foreach (var r in recent.EnumerateArray()) if (RunOf(connection.Id, t.Thread, r) is { } run) runs.Add(run);
            }
            await agents.Observed(connection.Id, threads, ct);
            await agents.Runs(connection.Id, runs, ct);
            await agents.Listed(connection.Id, [.. threads.Select(t => t.Thread)], [.. mapped.Keys], whole, ct);
            // Why each session's last run failed, read once a run for the sessions dispatch does not classify (T3Stops.cs): a
            // usage limit is drawn as one, any other failure as stuck. The minute's pass only.
            if (planned.Count > 0) await ReadStops(connection, session, planned, ct);
            // A listing past 500 sessions keeps the newest and marks nothing gone: still a fresh observation.
            await store.Listed(connection.Id, threads.Count, null, ct);
            if (connection.HealthState != "ok") await store.Health(connection.Id, "ok", null, ct);
            // Questions, once the listing is recorded: only the threads with a pending request are asked, and a T3 that
            // stops answering ends the pass for this connection without making the observation stale.
            await ReadQuestions(connection, session, threads, whole, ct);
            // Which threads ask the owner now, kept for the operator's commands (docs/dev/dispatch.md, Work behind a question).
            await agents.Asking(connection.Id, [.. Asking().Where(a => a.Connection == connection.Id).Select(a => a.Thread)], ct);
            // The model pool of the T3 dispatch runs on: what it offers, kept for the operator's commands, at most every
            // OfferFor (docs/dev/model-pool.md); dispatch reads it once a minute, so a quick pass leaves it.
            if (!quick && await new DispatchStore(agents.Source).Settings(connection.Id, ct) is not null)
                await new ModelStore(agents.Source).Pool(this, connection, ct);
        }
        catch (RuntimeCallFailed e)
        {
            await store.Listed(connection.Id, null, e.Message, ct);
            if (e.Kind is RuntimeCallFailed.Unauthorized or RuntimeCallFailed.Unreachable) await store.Health(connection.Id, Health(e), e.Message, ct);
        }
    }

    static AgentThread? ThreadOf(Guid connection, JsonElement t, IReadOnlyDictionary<string, string> mapped)
    {
        if (Id(T3Client.Text(t, "threadId")) is not { } thread || T3Client.Text(t, "projectId") is not { } project
            || !mapped.TryGetValue(project, out var collection)) return null;
        return new(connection, thread, project, collection, T3Client.Bounded(T3Client.Text(t, "title"), MaxTitle), Id(T3Client.Text(t, "parentThreadId")),
            Word(T3Client.Text(t, "relationshipToParent")), Word(T3Client.Text(t, "createdBy")), Word(T3Client.Text(t, "creationSource")),
            Word(T3Client.Text(t, "status")) ?? "unknown", Provider(T3Client.Text(t, "providerInstanceId")), Model(T3Client.Text(t, "model")),
            Word(T3Client.Text(t, "runtimeMode")), Branch(T3Client.Text(t, "branch")), Id(T3Client.Text(t, "latestRunId")),
            Id(T3Client.Text(t, "activeRunId")), t.TryGetProperty("archived", out var a) && a.ValueKind == JsonValueKind.True,
            At(T3Client.Text(t, "createdAt")), At(T3Client.Text(t, "updatedAt")), Settled:t.TryGetProperty("settled",out var settled) && settled.ValueKind==JsonValueKind.True, CheckoutKey: Checkout(t),
            SnoozedUntil: At(T3Client.Text(t, "snoozedUntil")));
    }

    // Missing from list responses, explicit null in a detailed read for a shared checkout.
    // Retain only a fingerprint of the path so an attachment can verify the original checkout.
    static string? Checkout(JsonElement thread) => thread.TryGetProperty("worktreePath", out var path)
        ? path.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(path.GetString()) ? Hash(path.GetString()!) : ""
        : null;

    // T3's pendingRequestCount (null when the answer has none: T3 v0.1.11 gives it on a thread's read, not its list item),
    // pendingBackgroundTasks (a list, or a count) and blockedOnThreadWait for one thread.
    static (int? Pending, int Background, bool Blocked) Waits(JsonElement t)
    {
        static int? Count(JsonElement t, string name) => !t.TryGetProperty(name, out var v) ? null
            : v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? Math.Clamp(n, 0, 1000)
            : v.ValueKind == JsonValueKind.Array ? Math.Min(v.GetArrayLength(), 1000) : null;
        return (Count(t, "pendingRequestCount"), Count(t, "pendingBackgroundTasks") ?? 0,
            t.TryGetProperty("blockedOnThreadWait", out var b) && b.ValueKind == JsonValueKind.True);
    }

    // The run of a session that is executing now, as Rhythm holds it: its latest run when that one runs and is not queued,
    // else the active run T3 gave on the thread's own read (a follow-up queued behind a turn is the latest run, never the
    // active one); null when Rhythm knows neither.
    static string? Executing(AgentThread t, AgentRun? latest) =>
        latest is { Status: not "queued" } run && Running.Contains(run.Status) ? run.Run
        : t.ActiveRun is { } active && active != latest?.Run ? active : null;

    static AgentRun? RunOf(Guid connection, string thread, JsonElement r) =>
        Id(T3Client.Text(r, "runId")) is { } run
            ? new(connection, run, thread, r.TryGetProperty("ordinal", out var o) && o.ValueKind == JsonValueKind.Number && o.TryGetInt32(out var n) && n >= 0 ? n : null,
                Word(T3Client.Text(r, "status")) ?? "unknown", Provider(T3Client.Text(r, "providerInstanceId")), Model(T3Client.Text(r, "model")),
                Model(T3Client.Text(r, "executedModel")), At(T3Client.Text(r, "requestedAt")), At(T3Client.Text(r, "startedAt")), At(T3Client.Text(r, "completedAt")))
            : null;

    // ---- the sessions feed ----

    // What a dashboard's sessions feed holds now for a reader: the connections it reads, each observed session in a mapped
    // project with its runs, the work it works on (its lanes' tickets, the launch that started it, and the claims whose
    // label names it) and their claims,
    // the controls a person may use on it now (with the reason when not), and the recent actions with their outcomes.
    // Never a prompt, message or transcript.
    // reader: the login reading it, when known; a login that is not the app's (an AI client's, through dashboard_data) gets
    // Archive and Start fresh refused in the words their writes refuse it with, as the grill's feed members do.
    public async Task<JsonObject> Feed(IReadOnlySet<string>? readable, CancellationToken ct, Guid? reader = null)
    {
        var now = Now;
        var payload = new JsonObject { ["kind"] = "sessions", ["asOf"] = Instant(now) };
        var connections = (await store.Connections(ct)).Where(c => Is(c) && c.Live && (readable is null || readable.Contains(c.Subject))).ToArray();
        if (connections.Length == 0)
        {
            payload["status"] = "unavailable";
            payload["reason"] = "No T3 environment is connected. Connect one in Settings → Connections.";
            payload["connections"] = new JsonArray(); payload["sessions"] = new JsonArray(); payload["launches"] = new JsonArray();
            return payload;
        }
        var ids = connections.Select(c => c.Id).ToArray();
        var threads = await agents.Threads(ids, FeedThreads, ct);
        var actions = await agents.Recent(ids, 300, ct);
        var runs = new Dictionary<(Guid, string), List<AgentRun>>();
        foreach (var c in connections)
            foreach (var r in await agents.RunsOf(c.Id, [.. threads.Where(t => t.Connection == c.Id).Select(t => t.Thread)], 5, ct))
                (runs.TryGetValue((c.Id, r.Thread), out var list) ? list : runs[(c.Id, r.Thread)] = []).Add(r);

        // Dispatch (docs/dev/dispatch.md): the summary of its T3, and for each session that is its T3's orchestrator, a lead
        // or works in a lane of dispatched tickets, its role and, for a worker, its ticket's dispatch; only work items this
        // reader reads. The orchestrator is the thread its T3's dispatch settings name (rhythm dispatch orchestrator).
        var dispatch = new DispatchStore(agents.Source);
        var settings = await dispatch.AllSettings(ct);
        var orchestrators = settings.Where(k => k.Orchestrator is not null).ToDictionary(k => k.Connection, k => k.Orchestrator!);
        var lanes = await LaneWork(ids, null, ct);
        var launched = await agents.Launched(ids, ct);
        var claimed = await agents.Claimed(ids, readable, ct);
        var works = (await agents.Work([.. lanes.Select(l => l.Ticket).Concat(launched.Select(l => l.Work)).Concat(claimed.Select(l => l.Work)).Distinct()], ct))
            .Where(w => readable is null || readable.Contains(w.Value.Subject)).ToDictionary(w => w.Key, w => w.Value);
        var ledger = await dispatch.Views([.. works.Keys], ct, Asking());
        var leadOf = (await dispatch.Leads(null, true, ct)).Where(l => l.Thread is not null).GroupBy(l => (l.Connection, l.Thread!)).ToDictionary(g => g.Key, g => g.First());
        // The thread of each project lead an open lead reports to.
        var projectLeads = await dispatch.LeadThreads([.. leadOf.Values.Where(l => l.ReportsTo is not null).Select(l => l.ReportsTo!.Value).Distinct()], ct);
        payload["dispatch"] = await dispatch.Summary(ct);
        payload["status"] = "ok";
        payload["connections"] = new JsonArray([.. connections.Select(c => (JsonNode)ConnectionJson(c, now))]);
        // What an archive of each session would end, and why a session's last run stopped (a usage limit, or not), read once
        // for every session here (T3Archive.cs).
        var holdings = await Holdings(ids, claimed, ct, reader);
        var stops = await LimitStops(ids, [.. runs.Values.SelectMany(r => r)], ct);
        var limits = new Dictionary<Guid, IReadOnlyList<ModelLimit>>();
        foreach (var c in connections) limits[c.Id] = await new ModelStore(agents.Source).Limits(c.Id, ct);
        var roleModels = new ModelStore(agents.Source);
        var catalogs = new Dictionary<Guid,(Pool Pool,ModelOffer Offer,DateTimeOffset? At)>();
        var ancillary = new Dictionary<Guid,HashSet<string>>();
        foreach (var s in settings.Where(s => s.ModelPool?["routing"] is not null && connections.Any(c => c.Id == s.Connection)))
        {
            catalogs[s.Connection] = await roleModels.KeptPool(s.Connection,ct);
            ancillary[s.Connection] = await roleModels.AncillaryAndAssigned(s.Connection,ct);
        }
        // Each routed session's role, models and newest move, read once for a T3's sessions (ModelStore.ForThreads,
        // LatestMoves), not once a session: with a few hundred sessions those reads were the largest part of this
        // feed's time in the database.
        var routes = new Dictionary<(Guid Connection, string Thread), (Pool Policy, string? Role)>();
        var moved = new Dictionary<(Guid Connection, string Thread), ModelMove>();
        foreach (var (connection, kept) in catalogs)
        {
            var asked = threads.Where(t => t.Connection == connection && (orchestrators.TryGetValue(connection, out var leading) && leading == t.Thread
                || leadOf.ContainsKey((connection, t.Thread)) || ancillary[connection].Contains(t.Thread)
                || lanes.Any(l => l.Connection == connection && l.Thread == t.Thread && l.Dispatched))).Select(t => t.Thread).ToArray();
            var found = await roleModels.ForThreads(kept.Pool, kept.Offer, connection, asked, ct);
            foreach (var (thread, route) in found) routes[(connection, thread)] = route;
            foreach (var (thread, move) in await roleModels.LatestMoves(connection, [.. found.Where(f => f.Value.Role is not null).Select(f => f.Key)], ct))
                moved[(connection, thread)] = move;
        }
        var person = reader is not { } who || await AppLogin(who, ct);
        var sessions = new JsonArray();
        foreach (var t in threads)
        {
            var c = connections.First(x => x.Id == t.Connection);
            var mine = runs.GetValueOrDefault((t.Connection, t.Thread)) ?? [];
            var latest = mine.FirstOrDefault(r => r.Run == t.LatestRun) ?? mine.FirstOrDefault();
            var worked = Worked(t.Connection, t.Thread, lanes, launched, claimed).Where(w => works.ContainsKey(w.Work)).ToArray();
            var open = actions.Where(a => a.Connection == t.Connection && a.Target == t.Thread && a.Open).ToArray();
            // A dispatched worker's own claim makes no other owner of it: a person may still message it, interrupt it or
            // switch its model; another session's claim on work dispatch or a launch gave it keeps its controls with that
            // holder (Guarded).
            var guarded = Guarded(t.Connection, t.Thread, lanes, launched);
            var controls = Controls(c, t, latest, worked.Where(w => guarded.Contains(w.Work)).Select(w => works[w.Work]).ToArray(), open, now);
            var isOrchestrator = orchestrators.TryGetValue(t.Connection, out var named) && named == t.Thread;
            var children = threads.Where(x => x.Connection == t.Connection && x.Parent == t.Thread).ToArray();
            controls["archive"] = ArchiveControl(c, t, latest, holdings.GetValueOrDefault((t.Connection, t.Thread)), isOrchestrator, children, open, person, now);
            controls["fresh"] = FreshControl(c, t, latest, isOrchestrator || leadOf.ContainsKey((t.Connection, t.Thread)), open, person, now);
            var executing = Running.Contains(latest?.Status ?? t.Status) || Running.Contains(t.Status) ? Executing(t, latest) : null;
            var turn = executing is null ? null : mine.FirstOrDefault(r => r.Run == executing);
            JsonObject? routeView = null;
            if (catalogs.TryGetValue(t.Connection,out var catalog) && routes.TryGetValue((t.Connection,t.Thread), out var routed))
            {
                var (policy,role) = routed;
                if (role is not null)
                {
                    var capacity = limits.GetValueOrDefault(t.Connection) ?? [];
                    var pick = ModelPool.Pick(policy,catalog.Offer,capacity,role,null,now);
                    var current = policy.Targets.FirstOrDefault(n => n.Instance == t.Provider && n.Model == t.Model);
                    var record = policy.LastSelection;
                    var move = moved.GetValueOrDefault((t.Connection,t.Thread));
                    if (move is { State: ModelMove.Done or ModelMove.Sent } && move.ToInstance == t.Provider && move.ToModel == t.Model)
                        record = new JsonObject { ["instance"]=move.ToInstance, ["model"]=move.ToModel, ["effort"]=move.ToEffort, ["reason"]=move.Reason };
                    var matches = record is not null && (string?)record["instance"] == t.Provider && (string?)record["model"] == t.Model;
                    routeView = new JsonObject { ["account"]=catalog.Offer.Instance(t.Provider ?? "")?.Label ?? t.Provider,
                        ["effort"]=matches ? record!["effort"]?.DeepClone() : null,
                        ["reason"]=matches ? record!["reason"]?.DeepClone() ?? policy.ChoiceReason : current is null ? null : "Observed in the allowed accounts.",
                        ["wait"]=move is { State:ModelMove.Waiting } ? move.Reason : pick.Target is null ? pick.Reason : current is null ? "Outside the role accounts or model. Alignment waits for a safe moment." : null,
                        ["models"]=ModelPool.SwitchChoices(policy,catalog.Offer,capacity,now) };
                }
            }
            sessions.Add(new JsonObject
            {
                ["connection"] = t.Connection.ToString("D"), ["thread"] = t.Thread, ["title"] = t.Title,
                ["project"] = new JsonObject { ["id"] = t.Project, ["collection"] = t.Collection },
                ["status"] = t.Archived ? "archived" : t.Status, ["provider"] = t.Provider,
                // The model the session asked for, and the one T3 says ran its latest run; effort T3 does not report here.
                ["model"] = t.Model ?? latest?.Model, ["observedModel"] = latest?.ExecutedModel, ["effort"] = null, ["routing"] = routeView,
                ["runtimeMode"] = t.RuntimeMode, ["branch"] = t.Branch,
                ["createdAt"] = Instant(t.CreatedAt), ["updatedAt"] = Instant(t.UpdatedAt),
                // When the turn running now started (T3's run: started, else asked for), null between turns: how long it has
                // worked is this turn's time, never the thread's age (createdAt).
                ["runStartedAt"] = Instant(turn?.StartedAt ?? turn?.RequestedAt),
                ["endedAt"] = latest is { } l && Ended.Contains(l.Status) ? Instant(l.CompletedAt) : null,
                // Its last run failed because its account or model is out of usage, with when usage is back where Rhythm
                // knows it; null for any other failure, and while it runs.
                ["limit"] = LimitOf(c, t, latest, stops, limits.GetValueOrDefault(c.Id) ?? [], now),
                ["firstSeenAt"] = Instant(t.FirstSeenAt), ["observedAt"] = Instant(t.ObservedAt), ["goneAt"] = Instant(t.GoneAt),
                ["parent"] = t.Parent, ["relationship"] = t.Relationship,
                ["children"] = new JsonArray([.. threads.Where(x => x.Connection == t.Connection && x.Parent == t.Thread).Select(x => (JsonNode)x.Thread)]),
                ["createdBy"] = t.CreatedBy, ["creationSource"] = t.CreationSource,
                ["latestRun"] = t.LatestRun, ["activeRun"] = t.ActiveRun,
                // What it waits on: held requests from the newest read of the thread, the rest from T3's last listing (unknown,
                // null, until the engine has read or listed it since it started).
                ["pendingRequests"] = waits.TryGetValue((t.Connection, t.Thread), out var w) ? w.Pending : null,
                ["backgroundTasks"] = waits.TryGetValue((t.Connection, t.Thread), out var wb) ? wb.Background : null,
                ["blockedOnThreadWait"] = waits.TryGetValue((t.Connection, t.Thread), out var wt) ? wt.Blocked : null,
                ["runs"] = new JsonArray([.. mine.Select(r => (JsonNode)new JsonObject
                {
                    ["run"] = r.Run, ["ordinal"] = r.Ordinal, ["status"] = r.Status, ["model"] = r.Model, ["executedModel"] = r.ExecutedModel,
                    ["requestedAt"] = Instant(r.RequestedAt), ["startedAt"] = Instant(r.StartedAt), ["completedAt"] = Instant(r.CompletedAt),
                    ["observedAt"] = Instant(r.ObservedAt),
                })]),
                ["link"] = DeepLink(c, t.Thread),
                ["work"] = new JsonArray([.. worked.Select(w => (JsonNode)WorkJson(w, works[w.Work], now))]),
                ["unlinked"] = worked.Length == 0,
                // The orchestrator in Rhythm's own words only, as a lead: its role, nothing T3 says.
                ["dispatch"] = orchestrators.TryGetValue(t.Connection, out var orchestrator) && orchestrator == t.Thread
                    ? new JsonObject { ["role"] = "orchestrator" }
                    : leadOf.TryGetValue((t.Connection, t.Thread), out var lead)
                    ? new JsonObject
                    {
                        ["role"] = "lead", ["project"] = lead.Project, ["state"] = lead.State,
                        // Whether it is its project's lead, and the thread of the project lead it answers to (D43).
                        ["projectLead"] = lead.ProjectLead,
                        ["reportsTo"] = lead.ReportsTo is { } pl ? projectLeads.GetValueOrDefault(pl) : null,
                        // The permission mode it was asked to run in and the one it runs in now; lower is shown with why. T3 runs
                        // a launch at the mode it names or refuses it, so a lower one was changed in T3 after the launch.
                        ["requestedMode"] = lead.RequestedMode, ["runtimeMode"] = t.RuntimeMode ?? lead.RuntimeMode,
                        ["capped"] = lead.RequestedMode is { } asked && Dispatcher.Lower(t.RuntimeMode ?? lead.RuntimeMode, asked)
                            ? Dispatcher.LowerWords : null,
                    }
                    : lanes.Where(l => l.Connection == t.Connection && l.Thread == t.Thread && l.Dispatched && works.ContainsKey(l.Ticket))
                        .Select(l => new JsonObject { ["role"] = "worker", ["work"] = l.Ticket.ToString("D"), ["lane"] = l.Branch,
                            ["ticket"] = ledger.GetValueOrDefault(l.Ticket)?.DeepClone() }).FirstOrDefault(),
                ["controls"] = controls,
                ["actions"] = new JsonArray([.. actions.Where(a => a.Connection == t.Connection && a.Target == t.Thread).Take(5).Select(a => (JsonNode)ActionJson(a))]),
            });
        }
        payload["sessions"] = sessions;
        // Launches not yet seen as a session: the reservation a launch holds while its outcome is open.
        payload["launches"] = new JsonArray([.. actions.Where(a => a.Verb == "launch" && (a.Open || Receipt(a, "threadId") is not { } th
            || threads.All(t => t.Thread != th))).Take(20).Select(a => (JsonNode)ActionJson(a))]);
        payload["truncated"] = threads.Count >= FeedThreads;
        // Switch model's choices: the model pool of the T3 dispatch runs on (else of the first connection here).
        var dispatching = settings.Select(k => k.Connection).ToHashSet();
        var poolOn = connections.FirstOrDefault(c => dispatching.Contains(c.Id)) ?? connections[0];
        payload["models"] = await Models(poolOn, now, ct);
        return payload;
    }

    JsonObject ConnectionJson(Connection c, DateTimeOffset now)
    {
        var stale = Stale(c, now);
        return new JsonObject
        {
            ["id"] = c.Id.ToString("D"), ["label"] = c.Label, ["subject"] = c.Subject,
            ["environment"] = new JsonObject { ["id"] = c.Account, ["label"] = c.AccountLabel,
                ["version"] = c.Settings["server"]?["version"]?.GetValue<string>() },
            ["mode"] = c.Mode, ["access"] = Access(c),
            ["health"] = new JsonObject { ["state"] = c.HealthState, ["reason"] = c.HealthReason, ["checkedAt"] = Instant(c.HealthCheckedAt) },
            ["observedAt"] = Instant(c.ListedAt), ["failedAt"] = Instant(c.ListFailedAt), ["failure"] = c.ListReason, ["stale"] = stale,
            ["capabilities"] = Capabilities(c),
            ["projects"] = new JsonArray([.. (c.Settings["projects"] as JsonObject ?? []).Select(p => (JsonNode)new JsonObject
                { ["id"] = p.Key, ["collection"] = p.Value?["collection"]?.DeepClone(),
                  ["launchReason"] = DefaultLaunchReason(c.Id, p.Key) })]),
        };
    }

    string? DefaultLaunchReason(Guid id, string project) =>
        launchReasons.TryGetValue(id, out var mapped) && mapped.TryGetValue(project, out var reason) ? reason : UnknownDefault;

    async Task<string?> CheckDefaultLaunch(Connection c, string project, CancellationToken ct)
    {
        try { await ProjectList(c, await Session(c, ct), ct); }
        catch (ConnectorRefused e) { return e.Message; }
        return DefaultLaunchReason(c.Id, project);
    }

    // One work item a session works on and why Rhythm says so: lane (its branch's open lane holds it), launch (Agent Team
    // launched the session for it) or claim (a live claim whose label names this one live thread).
    public sealed record SessionWork(Guid Work, string Source, string Evidence, DateTimeOffset At);

    // The work a session works on (docs/dev/agent-sessions.md, The sessions feed): the tickets of the open lanes whose
    // threads hold it, then the work item of the confirmed launch that started it, then the tickets of the live claims
    // whose label names it (AgentStore.Claimed), each once, in that order. A claim gives a session no other session's
    // controls: it is the session's own (Guarded leaves it out).
    static IEnumerable<SessionWork> Worked(Guid connection, string thread, IEnumerable<LaneTicket> lanes, IEnumerable<LaunchedWork> launched,
        IEnumerable<ClaimedWork>? claimed = null)
    {
        var seen = new HashSet<Guid>();
        foreach (var l in lanes.Where(l => l.Connection == connection && l.Thread == thread))
            if (seen.Add(l.Ticket)) yield return new(l.Ticket, "lane", $"Works on branch {l.Branch}", l.Opened);
        foreach (var l in launched.Where(l => l.Connection == connection && l.Thread == thread))
            if (seen.Add(l.Work)) yield return new(l.Work, "launch", $"Launched from Agent Team, request {l.Action:D}", l.At);
        foreach (var c in (claimed ?? []).Where(c => c.Connection == connection && c.Thread == thread))
            if (seen.Add(c.Work)) yield return new(c.Work, "claim", $"Claimed as {c.Label}", c.At);
    }

    // The work of a session whose live holder keeps its controls: the tickets of lanes dispatch works on its thread that
    // are not its own dispatched claim, and the work its confirmed launch started. A lane no dispatch works (a session a
    // person started, claiming its own ticket on a branch) shows in work[] and stops nothing.
    static HashSet<Guid> Guarded(Guid connection, string thread, IEnumerable<LaneTicket> lanes, IEnumerable<LaunchedWork> launched)
    {
        var mine = lanes.Where(l => l.Connection == connection && l.Thread == thread).ToArray();
        var own = mine.Where(l => l.Claimed).Select(l => l.Ticket).ToHashSet();
        var guarded = mine.Where(l => l.LaneDispatched && !own.Contains(l.Ticket)).Select(l => l.Ticket).ToHashSet();
        foreach (var l in launched.Where(l => l.Connection == connection && l.Thread == thread))
            if (!own.Contains(l.Work)) guarded.Add(l.Work);
        return guarded;
    }

    static JsonObject WorkJson(SessionWork s, AgentWork w, DateTimeOffset now) => new()
    {
        ["id"] = s.Work.ToString("D"), ["graphId"] = MemoryStars.Key(w.Subject, s.Work).GraphId, ["state"] = w.State,
        ["claim"] = w.ClaimLabel is { } label && w.ClaimExpires > now ? new JsonObject { ["label"] = label, ["expiresAt"] = Instant(w.ClaimExpires) } : null,
        ["source"] = s.Source, ["evidence"] = s.Evidence, ["at"] = Instant(s.At),
    };

    static JsonObject ActionJson(AgentAction a) => new()
    {
        ["request"] = a.Id.ToString("D"), ["connection"] = a.Connection.ToString("D"), ["verb"] = a.Verb, ["target"] = a.Target,
        ["run"] = a.Run ?? Receipt(a, "runId"),
        ["work"] = a.Work?.ToString("D"), ["state"] = a.State, ["code"] = a.Code, ["reason"] = a.Reason,
        ["delivery"] = Receipt(a, "delivery"), ["thread"] = Receipt(a, "threadId"),
        ["at"] = Instant(a.CreatedAt), ["sentAt"] = Instant(a.SentAt), ["answeredAt"] = Instant(a.AnsweredAt),
        ["confirmedAt"] = Instant(a.ConfirmedAt), ["checkedAt"] = Instant(a.CheckedAt), ["attempts"] = a.Attempts,
    };

    // The installed capability matrix: what this environment's server lists, what the sign-in allows and what the
    // connection's mode allows, each with the reason when it is not available.
    public static JsonObject Capabilities(Connection c)
    {
        var tools = (c.Settings["tools"] as JsonArray ?? []).Select(t => t?.GetValue<string>()).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var version = c.Settings["server"]?["version"]?.GetValue<string>() ?? "unknown";
        JsonObject One(bool ok, string? reason) => new() { ["supported"] = ok, ["reason"] = ok ? null : reason };
        var matrix = new JsonObject
        {
            ["observe"] = ObserveTools.All(tools.Contains) ? One(true, null)
                : One(false, $"This T3 server (version {version}) does not list {string.Join(", ", ObserveTools.Where(t => !tools.Contains(t)))}."),
        };
        foreach (var (verb, tool) in ControlTools)
            matrix[verb] = !tools.Contains(tool) ? One(false, $"This T3 server (version {version}) has no {tool}; a T3 Code release that lists it is needed.")
                : Access(c) != "operate" ? One(false, ReadOnlyWords)
                : c.Mode != Connection.Operate ? One(false, "Actions are off for this connection. Allow them in Settings → Connections.")
                : One(true, null);
        matrix["resume"] = One(false, $"T3 (version {version}) has no resume operation for a stopped run; send a message to start a new turn instead.");
        // A session's model for its next turn, in the same thread (t3_thread_configure).
        matrix["model"] = !tools.Contains("t3_thread_configure") ? One(false, $"This T3 server (version {version}) has no t3_thread_configure; a T3 Code release that lists it is needed.")
            : matrix["steer"]!["supported"]!.GetValue<bool>() ? One(true, null) : One(false, matrix["steer"]!["reason"]!.GetValue<string>());
        // An answer to a question a session holds (t3_pending_request respond): the sign-in and the connection allow actions.
        matrix["answer"] = !tools.Contains("t3_pending_request") ? One(false, $"This T3 server (version {version}) has no t3_pending_request; a T3 Code release that lists it is needed.")
            : Access(c) != "operate" ? One(false, ReadOnlyWords)
            : c.Mode != Connection.Operate ? One(false, "Actions are off for this connection. Allow them in Settings → Connections.")
            : One(true, null);
        // Archive and its Undo (t3_thread_organize archive and unarchive: T3 deletes no thread), and Start fresh (t3_thread_send
        // with freshContext, which T3 0.1.11 and 0.1.13 both take): the sign-in and the connection allow actions.
        matrix["archive"] = !tools.Contains(OrganizeTool) ? One(false, $"This T3 server (version {version}) has no {OrganizeTool}; a T3 Code release that lists it is needed.")
            : Access(c) != "operate" ? One(false, ReadOnlyWords)
            : c.Mode != Connection.Operate ? One(false, "Actions are off for this connection. Allow them in Settings → Connections.")
            : One(true, null);
        matrix["fresh"] = matrix["steer"]!.DeepClone();
        return matrix;
    }

    // The controls a person may use on one session now, each with the reason when not: the connection, the sign-in and
    // the server allow it, the observation is fresh, the session is still listed, one action owner (no other claim on work
    // it works on, no earlier action still open on it), and the run's own state (a stopped run offers only what can follow).
    JsonObject Controls(Connection c, AgentThread t, AgentRun? latest, IReadOnlyList<AgentWork> work, IReadOnlyList<AgentAction> open, DateTimeOffset now)
    {
        var matrix = Capabilities(c);
        string? Common(string verb)
        {
            if (matrix[verb]?["supported"]?.GetValue<bool>() != true) return matrix[verb]?["reason"]?.GetValue<string>();
            if (c.HealthState is not ("ok" or "unchecked")) return $"T3 can't be used now ({c.HealthState}). {c.HealthReason}".Trim();
            if (Stale(c, now)) return "Rhythm's view of T3 is out of date; controls wait for a fresh observation.";
            if (t.GoneAt is not null) return "T3 no longer lists this session.";
            if (t.Archived) return "This session is archived in T3.";
            // T3 refuses to message, stop or reconfigure a session above the sign-in's level.
            if (AboveSignIn(c, t.RuntimeMode)) return FullAccessSession;
            if (work.FirstOrDefault(w => w.ClaimLabel is not null && w.ClaimExpires > now) is { } held)
                return $"{held.ClaimLabel} holds the work this session works on, so its controls stay with that owner.";
            if (open.FirstOrDefault() is { } earlier) return $"An earlier {earlier.Verb} on this session is still {earlier.State}.";
            return null;
        }
        var status = latest?.Status ?? t.Status;
        var running = Running.Contains(status) || Running.Contains(t.Status);
        var steer = Common("steer");
        var interrupt = Common("interrupt")
            ?? (t.Parent is not null ? "T3 stops a delegated session through the session that started it." : null)
            ?? (!running ? "Nothing is running in this session." : null);
        JsonObject One(string? reason, JsonObject? extra = null)
        {
            var o = new JsonObject { ["ok"] = reason is null, ["reason"] = reason };
            foreach (var (k, v) in extra ?? []) o[k] = v?.DeepClone();
            return o;
        }
        return new JsonObject
        {
            // A message to a running turn steers it; to a stopped session it starts a new turn (T3's auto delivery).
            ["steer"] = One(steer, new JsonObject { ["delivery"] = running ? "steer" : "new turn" }),
            // The run Interrupt names is the one executing, never a follow-up queued behind it: T3 lists a queued run as the
            // latest, and from 0.1.13 a named queued run is cancelled while the turn in progress goes on. With none known no
            // run is named, and T3 interrupts the turn in progress.
            ["interrupt"] = One(interrupt, new JsonObject { ["run"] = running ? Executing(t, latest) : null }),
            ["resume"] = One(matrix["resume"]!["reason"]!.GetValue<string>()),
            // Switch model: the steer's own checks, on a server that lists t3_thread_configure; the choices are Models().
            ["model"] = One(Common("model"), new JsonObject { ["current"] = latest?.ExecutedModel ?? t.Model }),
        };
    }

    public static bool Stale(Connection c, DateTimeOffset now) =>
        c.ListedAt is not { } listed || now - listed > StaleAfter || c.ListFailedAt is { } failed && failed > listed;

    // ---- acting ----

    // One action a dashboard declared ({kind: "session", verb}), asked by a person: checked against the connection, the
    // mapping, the session and its owner, recorded before it is sent, and answered with its outcome as far as it is known.
    public async Task<JsonObject> Act(Guid principal, Guid dashboard, int version, string name, string verb, JsonElement change,
        IReadOnlySet<string>? readable, CancellationToken ct)
    {
        if (!Verbs.Contains(verb)) throw new DashboardWriteRefused($"A session write's verb is {string.Join(", ", Verbs)}.");
        var members = verb switch
        {
            "steer" => new[] { "connection", "thread", "message", "request", "retry" },
            "interrupt" => ["connection", "thread", "run", "request", "retry"],
            "launch" => ["connection", "project", "title", "message", "work", "request", "retry"],
            "resume" => ["connection", "thread", "request"],
            "release" => ["connection", "request"],
            "archive" => ["connection", "thread", "threads", "request", "ends", "undo", "retry"],
            "fresh" => ["connection", "thread", "request", "retry"],
            _ => ["connection", "thread", "target", "request", "retry"],
        };
        DashboardWriter.Only(change, members);
        var connection = Guid.TryParse(DashboardWriter.Text(change, "connection", 36), out var cid) ? await store.Connection(cid, ct) : null;
        if (connection is null || !Is(connection) || !connection.Live || readable is not null && !readable.Contains(connection.Subject))
            throw new DashboardWriteRefused("That T3 connection isn't here.");
        if (verb == "resume") throw new DashboardWriteRefused(Capabilities(connection)["resume"]!["reason"]!.GetValue<string>());
        if (verb == "release") return await Release(principal, connection, Request(change), ct);
        // Archive (one session, its Undo, or every finished one) and Start fresh: T3Archive.cs.
        if (verb == "archive") return await Archive(principal, dashboard, version, name, connection, change, readable, ct);
        if (verb == "fresh") return await Fresh(principal, dashboard, version, name, connection, change, readable, ct);

        var now = Now;
        AgentThread? thread = null;
        if (verb != "launch")
        {
            var id = DashboardWriter.Text(change, "thread", 400) ?? throw new DashboardWriteRefused("thread names the session.");
            thread = await agents.Thread(connection.Id, id, ct);
            // The mapping again: a thread Rhythm does not hold is one in no mapped project (or none at all).
            if (thread is null || !(connection.Settings["projects"]?[thread.Project]?["collection"] is JsonValue))
                throw new DashboardWriteRefused("That session isn't one Rhythm observes in a mapped T3 project.");
        }
        var request = Request(change);
        var retry = change.TryGetProperty("retry", out var r) && r.ValueKind == JsonValueKind.True;
        var existing = await agents.Action(request, ct);
        string? message = null, title = null, project = null, run = null;
        Guid? work = null;
        JsonObject? selection = null;
        switch (verb)
        {
            case "model":
            {
                // One of the choices the feed offers (Models): a target of the model pool, by name, at its own effort. The name
                // stands in the action's fingerprint (as its title), so one request id can't name another model.
                title = DashboardWriter.Text(change, "target", 40) ?? throw new DashboardWriteRefused("target names a target of the model pool to switch to.");
                var (pool, picked) = await Target(connection, thread!.Thread, title, ct);
                selection = picked is null ? throw new DashboardWriteRefused($"target is one of {string.Join(", ", pool.Targets.Select(t => t.Name))}.")
                    : new PickedTarget(picked.Name, picked.Instance, picked.Driver, picked.Model, picked.Effort,
                        picked.Option ?? (await Offer(connection, [picked], ct)).Instance(picked.Instance)?.Model(picked.Model)?.Option).Selection();
                // T3 ends a pending question when its session's provider is released: a question asked is answered first.
                if (existing is null && Holding(connection.Id, thread!.Thread)) throw new DashboardWriteRefused("Answer its question first.");
                break;
            }
            case "steer":
                message = Message(change);
                break;
            case "interrupt":
                run = DashboardWriter.Text(change, "run", 400) is { } given ? Id(given) ?? throw new DashboardWriteRefused("run names a run of this session.") : null;
                // A queued run is a follow-up waiting behind the turn in progress: T3 (from 0.1.13) would cancel it and leave the
                // turn running, which is not what Interrupt says it does.
                if (existing is null && run is not null && await new DispatchStore(agents.Source).RunOf(connection.Id, run, ct) is { Status: "queued" })
                    throw new DashboardWriteRefused("That run is a follow-up queued behind the turn in progress. Interrupt stops the turn in progress: refresh, then interrupt again.");
                break;
            case "launch":
                message = Message(change);
                title = DashboardWriter.Text(change, "title", MaxTitle) is { } t && t.Trim().Length > 0 && !t.Contains('\n') ? t.Trim()
                    : throw new DashboardWriteRefused($"title is the new session's name, 1-{MaxTitle} characters on one line.");
                project = DashboardWriter.Text(change, "project", 200) ?? throw new DashboardWriteRefused("project names a mapped T3 project.");
                if (!(connection.Settings["projects"]?[project]?["collection"] is JsonValue))
                    throw new DashboardWriteRefused("That T3 project isn't mapped to a collection here.");
                if (DashboardWriter.Text(change, "work", 36) is { } w)
                    work = Guid.TryParse(w, out var wid) ? wid : throw new DashboardWriteRefused("work is a work item's id.");
                break;
        }
        var target = thread?.Thread ?? project!;
        var fingerprint = Hash(JsonSerializer.Serialize(new { verb, target, run, message, title, work }));
        if (existing is not null)
        {
            if (existing.Connection != connection.Id || existing.Verb != verb || existing.Target != target || existing.Fingerprint != fingerprint
                || existing.Principal != principal)
                throw new DashboardWriteRefused("That request id belongs to another action.");
            // The same action again (a second click, or the page after a restart): one logical action, never sent twice
            // unless the person asks to retry one whose outcome is unknown, under the sign-in it was sent with.
            if (!(retry && existing.State == AgentAction.Unknown)) return Answer(existing, Label(verb, thread, title));
            if (existing.SignIn != SignIn(connection))
                throw new DashboardWriteRefused("Rhythm signed in to T3 again since this was sent, and T3 matches a retried request only within the sign-in "
                    + "it was sent under, so a retry could do it twice. It stays unknown until the session shows it, or you release it.");
        }
        else
        {
            var reason = await Eligible(connection, verb, thread, work, readable, now, ct);
            if (reason is not null) throw new DashboardWriteRefused(reason);
            if (verb == "launch" && await CheckDefaultLaunch(connection, project!, ct) is { } launchReason)
                throw new DashboardWriteRefused(launchReason);
            var action = new AgentAction(request, connection.Id, verb, target, run, work, fingerprint, message is null ? null : Hash(message.Trim()),
                SignIn(connection), dashboard, version, name, principal, AgentAction.Requested, null, null, null, 0, now, null, null, null, null);
            if (!await agents.Begin(action, ct)) return Answer((await agents.Action(request, ct))!, Label(verb, thread, title));
        }
        var settled = await Send(connection, (await agents.Action(request, ct))!, message, title, ct, selection);
        // A model switched by hand stays until the thread next runs out: recorded as the owner's move once T3 took it, which
        // ends every move that took it off its first target (docs/dev/model-pool.md, Switched by hand).
        if (verb == "model" && settled.State == AgentAction.Confirmed && selection is not null
            && await new ModelStore(agents.Source).RoleOf(connection.Id, thread!.Thread, ct) is { } role)
            await new ModelStore(agents.Source, principal).AddMove(connection.Id, thread.Thread, role, "owner", (thread.Provider, thread.Model, null),
                ((string?)selection["instanceId"], (string?)selection["model"], PickedTarget.EffortOf(selection), title), null, ModelMove.Done,
                $"owner:{request:D}", ct, principal: principal, reason: "Switched by hand from Agent Team.");
        return Answer(settled, Label(verb, thread, title));
    }

    // The models Switch model offers: every target of the T3's model pool it lists now, in the pool's order
    // (docs/dev/model-pool.md, Switch model).
    async Task<JsonArray> Models(Connection connection, DateTimeOffset now, CancellationToken ct)
    {
        var models = new ModelStore(agents.Source);
        var (pool, offer) = await models.Pool(this, connection, ct);
        return ModelPool.SwitchChoices(pool, offer, await models.Limits(connection.Id, ct), now);
    }

    // A target Switch model names: one of the pool's, by name, with its own effort.
    async Task<(Pool Pool, PoolTarget? Target)> Target(Connection connection, string thread, string named, CancellationToken ct)
    {
        var models = new ModelStore(agents.Source);
        var (pool, offer) = await models.Pool(this, connection, ct);
        (pool, _) = await models.ForThread(pool, offer, connection.Id, thread, ct);
        return (pool, pool.Targets.FirstOrDefault(t => t.Name == named));
    }

    // One ticket of an open lane a thread works in: the lane's branch and when it opened, whether the ticket was handed to
    // a lead (dispatched) and whether a dispatched claim holds it now, both for a thread dispatch runs, and whether
    // dispatch works the lane (work_lane_dispatched: it holds a ticket handed to a lead of its T3).
    public sealed record LaneTicket(Guid Connection, string Thread, Guid Ticket, string Branch, bool Dispatched, bool Claimed, DateTimeOffset Opened, bool LaneDispatched);

    // The tickets of the open lanes each thread works in on these T3s (one thread, or all).
    async Task<IReadOnlyList<LaneTicket>> LaneWork(Guid[] connections, string? thread, CancellationToken ct)
    {
        await using var cmd = agents.Source.CreateCommand("""
            SELECT x.connection_id,th,tk,x.branch,
              dispatch_thread(x.connection_id,th) AND EXISTS(SELECT 1 FROM work_approvals a WHERE a.ticket=tk AND a.withdrawn_at IS NULL AND a.lead IS NOT NULL),
              dispatch_thread(x.connection_id,th) AND EXISTS(SELECT 1 FROM memory_work_claims c WHERE c.memory_id=tk AND c.expires_at>now() AND c.label LIKE 'T3 dispatch/%'),
              x.opened_at,work_lane_dispatched(x.id)
            FROM work_lanes x CROSS JOIN unnest(x.threads) th CROSS JOIN unnest(x.tickets) tk
            WHERE x.state='open' AND x.connection_id=ANY(@c) AND (@t::text IS NULL OR th=@t) ORDER BY x.opened_at,tk
            """);
        cmd.Parameters.AddWithValue("c", connections);
        cmd.Parameters.Add(new("t", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)thread ?? DBNull.Value });
        var found = new List<LaneTicket>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            found.Add(new(r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetString(3), r.GetBoolean(4), r.GetBoolean(5), r.GetFieldValue<DateTimeOffset>(6), r.GetBoolean(7)));
        return found;
    }

    // Why an action may not be asked now, or null. The same checks the feed shows as each control's reason, made again
    // at the moment of asking, plus a launch's own: its work item is readable, unclaimed, and has no launch still open.
    async Task<string?> Eligible(Connection c, string verb, AgentThread? thread, Guid? work, IReadOnlySet<string>? readable, DateTimeOffset now,
        CancellationToken ct, Guid? retrying = null)
    {
        if (thread is not null)
        {
            // The session may continue all of its own claims (a dispatched claim in its lanes). Any other live holder of work
            // dispatch or a launch gave it still prevents control (Guarded).
            var lanes = await LaneWork([c.Id], thread.Thread, ct);
            var launched = await agents.Launched([c.Id], ct);
            var guarded = Guarded(c.Id, thread.Thread, lanes, launched);
            var worked = Worked(c.Id, thread.Thread, lanes, launched).Where(w => guarded.Contains(w.Work)).ToArray();
            var works = await agents.Work([.. worked.Select(w => w.Work)], ct);
            var runs = await agents.RunsOf(c.Id, [thread.Thread], 1, ct);
            var latest = runs.FirstOrDefault(r => r.Run == thread.LatestRun) ?? runs.FirstOrDefault();
            var open = await agents.OpenOn(c.Id, thread.Thread, null, ct);
            var controls = Controls(c, thread, latest, [.. works.Values], [.. open.Where(a=>a.Id!=retrying)], now);
            return controls[verb]?["ok"]?.GetValue<bool>() == true ? null : controls[verb]?["reason"]?.GetValue<string>() ?? "That can't be done now.";
        }
        var matrix = Capabilities(c);
        if (matrix["launch"]?["supported"]?.GetValue<bool>() != true) return matrix["launch"]?["reason"]?.GetValue<string>();
        if (c.HealthState is not ("ok" or "unchecked")) return $"T3 can't be used now ({c.HealthState}).";
        if (work is { } id)
        {
            var found = (await agents.Work([id], ct)).GetValueOrDefault(id);
            if (found is null || readable is not null && !readable.Contains(found.Subject)) return "That work item isn't here.";
            if (found.State is "done" or "cancelled") return "That work item is finished.";
            if (found.ClaimLabel is not null && found.ClaimExpires > now) return $"{found.ClaimLabel} holds that work item, so it isn't launched again.";
            if ((await agents.OpenOn(c.Id, null, id, ct)).FirstOrDefault() is { } open)
                return $"A launch for that work item is still {open.State}; it is never started twice. Retry it under the same sign-in, or release it.";
        }
        return null;
    }

    // Sends one recorded action once, under its request id, and settles what the answer says. A lost answer leaves it
    // unknown: observation settles it, or a person retries it under the same sign-in (never an answer to a question).
    // answers: an answer's {question id: choice}, sent and never kept.
    // said: where an answer's refusal in T3's own words is handed back for the page alone (the record keeps T3's code).
    async Task<AgentAction> Send(Connection connection, AgentAction action, string? message, string? title, CancellationToken ct, JsonObject? model = null,
        string? runtimeMode = null, JsonObject? workspace = null, JsonObject? answers = null, System.Runtime.CompilerServices.StrongBox<string?>? said = null,
        JsonObject? outputSchema = null, ModelRetry? probe = null, Func<Task>? confirmSend = null)
    {
        // Leave an internal wake unsent and retryable when the policy changed after it was queued.
        if (action.Verb == "steer" && action.WriteName is null) await CheckRoleTarget(connection,action.Target,ct,null,probe);
        T3Session session;
        try
        {
            session = await Session(connection, ct);
            if (action.Verb is "steer" or "fresh" && action.WriteName is not null)
                await CheckRoleTarget(connection, action.Target, ct);
            if (action.Verb == "model" && model is not null)
                await CheckOwnerSelection(connection, action.Target, model, ct);
            if (confirmSend is not null) await confirmSend();
        }
        catch (ConnectorRefused e)
        {
            await agents.Settle(action.Id, action.State == AgentAction.Unknown ? AgentAction.Unknown : AgentAction.Refused, null,
                action.State == AgentAction.Unknown ? null : "unavailable", action.Verb == "answer" ? Unreachable : e.Message, ct);
            return (await agents.Action(action.Id, ct))!;
        }
        if (!await agents.Sending(action.Id, ct)) return (await agents.Action(action.Id, ct))!;
        JsonElement answer;
        try
        {
            answer = action.Verb switch
            {
                "steer" => await t3.Call(session, "t3_thread_send", new JsonObject
                    { ["threadId"] = action.Target, ["message"] = message, ["mode"] = "auto", ["clientRequestId"] = action.Id.ToString("D") }, ct),
                // Start fresh: a new provider session without the thread's earlier context, like /clear. T3 never steers a
                // fresh-context message (it would queue behind a turn, which Fresh refuses before sending).
                "fresh" => await t3.Call(session, "t3_thread_send", new JsonObject
                {
                    ["threadId"] = action.Target, ["message"] = message, ["mode"] = "auto", ["freshContext"] = true,
                    ["clientRequestId"] = action.Id.ToString("D"),
                }, ct),
                // T3 takes no request id here and its arguments are strict: the thread and the action only.
                "archive" or "unarchive" => await t3.Call(session, OrganizeTool, new JsonObject { ["threadId"] = action.Target, ["action"] = action.Verb }, ct),
                "interrupt" => await t3.Call(session, "t3_thread_interrupt", Without(new JsonObject
                {
                    ["threadId"] = action.Target, ["runId"] = action.Run, ["reason"] = "Interrupted from Rhythm's Agent Team.",
                    ["clientRequestId"] = action.Id.ToString("D"),
                }), ct),
                "model" => await t3.Call(session, "t3_thread_configure", new JsonObject
                    { ["threadId"] = action.Target, ["modelSelection"] = model?.DeepClone() }, ct),
                "answer" => await t3.Call(session, QuestionTool, new JsonObject
                    { ["action"] = "respond", ["threadId"] = action.Target, ["requestId"] = action.Question, ["answers"] = answers?.DeepClone() }, ct),
                _ => await t3.Call(session, "t3_thread_launch", Without(new JsonObject
                {
                    ["projectId"] = action.Target, ["title"] = title, ["message"] = message, ["clientRequestId"] = action.Id.ToString("D"),
                    ["modelSelection"] = model?.DeepClone(), ["runtimeMode"] = runtimeMode, ["workspaceStrategy"] = workspace?.DeepClone(),
                    ["outputSchema"] = outputSchema?.DeepClone(),
                }), ct),
            };
        }
        catch (RuntimeCallFailed e) when (e.Kind is RuntimeCallFailed.Unreachable or RuntimeCallFailed.Invalid)
        {
            await agents.Settle(action.Id, AgentAction.Unknown, null, "no_answer", action.Verb == "answer" ? LostAnswer
                : "Rhythm didn't hear back from T3, so it doesn't know yet whether this happened. It checks the session and never sends it again on its own.", ct);
            return (await agents.Action(action.Id, ct))!;
        }
        catch (RuntimeCallFailed e) when (action.Verb is "archive" or "unarchive" && Organized(action.Verb, e) is { } outcome)
        {
            // T3 answers in its own words (read here, never kept): the thread is archived already, or is not archived, so the
            // state asked for holds; or it refuses an archive while delegated tasks run.
            if (outcome) await Archived(connection.Id, action.Target, action.Verb == "archive", ct);
            if (outcome && action.WriteName == ManagedArchive)
            {
                await agents.Settle(action.Id, AgentAction.Refused, null, "already_archived",
                    "Another action had already archived this session.", ct, answered: true);
                return (await agents.Action(action.Id, ct))!;
            }
            await agents.Settle(action.Id, outcome ? AgentAction.Confirmed : AgentAction.Refused, outcome ? new JsonObject { ["observed"] = action.Verb + "d already" } : null,
                outcome ? null : "workers_running", outcome ? null : "T3 refused it: its workers are still running. Archive them, or stop them, first.", ct, answered: true);
            return (await agents.Action(action.Id, ct))!;
        }
        catch (RuntimeCallFailed e) when (action.Verb == "answer" && Settled(e) is { } gone)
        {
            // T3 no longer waits on the question (answered in T3, the turn ended, the session gone): this answer did not land.
            if (gone == "thread_gone") held.TryRemove((connection.Id, action.Target), out _);
            else Forget(connection.Id, action.Target, action.Question!);
            await agents.Settle(action.Id, AgentAction.Refused, null, gone, SettledWords(gone), ct, answered: true);
            return (await agents.Action(action.Id, ct))!;
        }
        catch (RuntimeCallFailed e)
        {
            if (e.Kind == RuntimeCallFailed.Unauthorized) await store.Health(connection.Id, "unauthorized", e.Message, ct);
            // T3's own refusals: nothing happened. An orchestration error is T3 failing what it accepted. A launch recorded
            // with no write name (LaunchFor's: dispatch's, and a hand-off's Continue in T3) stays unknown; one a page or
            // Memories asked for names its write (AgentTeam.MemoriesWrite) and settles.
            var state = action.State == AgentAction.Unknown && action.Verb == "launch" && action.WriteName is null ? AgentAction.Unknown
                : e.Code == "orchestration_error" ? AgentAction.Failed : AgentAction.Refused;
            // A session above the sign-in's level: Rhythm's own words naming the level it needs, on the page and in the record.
            var above = e.Code == T3Client.ModeRefused && !OptionWords(e.Code, e.Said);
            if (action.Verb == "answer" && said is not null) said.Value = above ? e.Message : e.Said;
            // A launch T3 refused because its model is out of usage: said by its code (usage_limit), so the model pool passes
            // over that model next; one refused for the model options it sent: said by its code (options_refused), so the
            // pool passes over that target until it is saved again (docs/dev/model-pool.md, A refused launch). T3's own words
            // are read here and never kept.
            var options = action.Verb == "launch" && OptionWords(e.Code, e.Said);
            var limited = action.Verb == "launch" && !options && UsageWords(e.Said);
            await agents.Settle(action.Id, state, null, limited ? "usage_limit" : options ? OptionsRefused : e.Code ?? e.Kind,
                action.Verb == "answer" ? above ? $"Not answered: {e.Message}" : $"Not answered: T3 refused it ({e.Code ?? e.Kind})."
                : limited ? $"T3 refused it: its model is out of usage ({e.Code ?? e.Kind})."
                : options ? $"T3 refused the model options this launch sent ({e.Code})." : e.Message, ct, answered: true);
            return (await agents.Action(action.Id, ct))!;
        }
        catch (OperationCanceledException)
        {
            await agents.Settle(action.Id, AgentAction.Unknown, null, "no_answer", "The request was cut off before T3 answered.", CancellationToken.None);
            throw;
        }
        var receipt = ReceiptOf(answer);
        string next = AgentAction.Requested;
        string? code = null, reason = null;
        if (action.Verb is "steer" or "fresh" && T3Client.Text(answer, "delivery") == "queued") next = AgentAction.Queued;
        // T3 changes a session's model as it answers: its answer is the receipt, and the next turn runs on that model.
        if (action.Verb == "model")
        {
            next = AgentAction.Confirmed;
            receipt["model"] = model?["model"]?.DeepClone();
            receipt["effort"] = PickedTarget.EffortOf(model);
        }
        // T3 archives or unarchives a thread as it answers (its command's sequence): the session leaves the page, or comes back,
        // at once; the next listing confirms it (T3 lists no archived thread, so it is then gone, until it is unarchived).
        if (action.Verb is "archive" or "unarchive")
        {
            next = AgentAction.Confirmed;
            if (answer.TryGetProperty("sequence", out var organized) && organized.ValueKind == JsonValueKind.Number && organized.TryGetInt64(out var applied))
                receipt["sequence"] = applied;
            if (action.WriteName == ManagedArchive) next = AgentAction.Queued; // Confirm the exact thread by reading it back below.
            else await Archived(connection.Id, action.Target, action.Verb == "archive", ct);
        }
        // T3 applies an answer as it answers: its sequence is the receipt, and the question leaves Needs you at once.
        if (action.Verb == "answer")
        {
            next = AgentAction.Confirmed;
            receipt["question"] = action.Question;
            if (answer.TryGetProperty("sequence", out var sequence) && sequence.ValueKind == JsonValueKind.Number && sequence.TryGetInt64(out var applied))
                receipt["sequence"] = applied;
            Forget(connection.Id, action.Target, action.Question!);
            // T3 holds one request fewer now: the session's count says so until the next listing confirms it.
            if (waits.TryGetValue((connection.Id, action.Target), out var w) && w.Pending is { } pending)
                waits[(connection.Id, action.Target)] = (Math.Max(0, pending - 1), w.Background, w.Blocked);
        }
        if (action.Verb == "interrupt")
        {
            var status = T3Client.Text(answer, "status");
            if (status == "no_active_run") (next, code, reason) = (AgentAction.Refused, "no_active_run", "Nothing was running, so nothing was interrupted.");
            else if (status == "interrupted") next = AgentAction.Confirmed;
            else if (status is not null && Ended.Contains(status)) (next, code, reason) = (AgentAction.Refused, "run_ended", $"The run had already ended ({status}).");
        }
        await agents.Settle(action.Id, next, receipt, code, reason, ct, answered: true);
        var settled = (await agents.Action(action.Id, ct))!;
        // The readback: confirmed only when the session shows it. T3 stops a run a moment after it answers an interrupt, so
        // its run is read again a few times right away rather than waiting for the minute's reconcile.
        if (settled.Open) settled = await Confirm(connection, session, settled, ct);
        for (var i = 0; settled.Open && settled.Verb == "interrupt" && i < InterruptChecks; i++)
        {
            await Task.Delay(InterruptCheckEvery, time, ct);
            settled = await Confirm(connection, session, settled, ct);
        }
        return settled;
    }

    // Reads the session back for one open action and settles it when observation shows the outcome.
    async Task<AgentAction> Confirm(Connection connection, T3Session session, AgentAction action, CancellationToken ct)
    {
        try
        {
            switch (action.Verb)
            {
                case "archive" or "unarchive":
                {
                    // A lost answer is settled by reading, never by sending again: T3 takes no request id for it.
                    JsonElement read;
                    try { read = await t3.Call(session, "t3_thread_read", new JsonObject { ["threadId"] = action.Target, ["limit"] = 1, ["maxCharsPerItem"] = 1, ["runLimit"] = 1 }, ct); }
                    catch (RuntimeCallFailed e) when (e.Code == "thread_not_found")
                    {
                        await agents.Settle(action.Id, AgentAction.Failed, null, "thread_gone", "T3 no longer has this session.", ct);
                        break;
                    }
                    if (!read.TryGetProperty("thread", out var shown) || T3Client.Text(shown, "threadId") != action.Target
                        || !shown.TryGetProperty("archived", out var a) || a.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) break;
                    var archived = a.ValueKind == JsonValueKind.True;
                    if (archived == (action.Verb == "archive"))
                    {
                        await Archived(connection.Id, action.Target, archived, ct);
                        await agents.Settle(action.Id, AgentAction.Confirmed, Merge(action.Receipt, new JsonObject { ["observed"] = archived ? "archived" : "not archived" }), null, null, ct);
                    }
                    else
                        await agents.Settle(action.Id, AgentAction.Refused, null, "not_delivered", action.Verb == "archive"
                            ? "The archive did not reach T3: the session is still there. Archive it again."
                            : "The Undo did not reach T3: the session is still archived. Unarchive it in T3.", ct);
                    break;
                }
                case "steer" or "fresh":
                {
                    var read = await t3.Call(session, "t3_thread_read", new JsonObject
                        { ["threadId"] = action.Target, ["beforePosition"] = int.MaxValue, ["limit"] = 30, ["maxCharsPerItem"] = MaxBrief + 100, ["runLimit"] = 5 }, ct);
                    // The run a message started or steered is kept as the read shows it, so Interrupt can reach it at once.
                    await Seen(connection, action.Target, read, ct);
                    var messageId = Receipt(action, "messageId");
                    JsonElement? item = null;
                    if (read.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                        foreach (var i in items.EnumerateArray())
                            // Our message, found by the id T3 answered or, after a lost answer, by its fingerprint; its
                            // words are hashed and dropped, never kept.
                            if (messageId is not null && T3Client.Text(i, "messageId") == messageId
                                || messageId is null && action.MessageFingerprint is { } f && T3Client.Text(i, "text") is { } text && Hash(text.Trim()) == f
                                   && (At(T3Client.Text(i, "createdAt")) is not { } at || at >= action.CreatedAt.AddMinutes(-1)))
                            { item = i; break; }
                    if (item is not { } found) break;
                    var runId = Id(T3Client.Text(found, "runId")) ?? Receipt(action, "runId");
                    var runStatus = runId is null ? null : RunStatus(read, runId);
                    // A queued message is delivered once its turn starts.
                    if (action.State == AgentAction.Queued && runStatus is "queued" or "preparing") break;
                    await agents.Settle(action.Id, AgentAction.Confirmed, Merge(action.Receipt, new JsonObject
                        { ["messageId"] = T3Client.Text(found, "messageId"), ["runId"] = runId, ["observedRunStatus"] = runStatus }), null, null, ct);
                    break;
                }
                case "interrupt":
                {
                    var runId = Receipt(action, "runId") ?? action.Run;
                    if (runId is null)
                    {
                        // No run was named and T3's answer, which names the run it interrupted, was lost: there is no run to
                        // read back, so it ends as failed (never sent again on its own) and frees the session's controls.
                        if (action.State == AgentAction.Unknown)
                            await agents.Settle(action.Id, AgentAction.Failed, null, "no_answer",
                                "T3's answer to the interrupt was lost. The session shows in T3 whether it stopped; interrupt again if it did not.", ct);
                        break;
                    }
                    var read = await t3.Call(session, "t3_thread_read", new JsonObject
                        { ["threadId"] = action.Target, ["limit"] = 1, ["maxCharsPerItem"] = 1, ["runLimit"] = 10 }, ct);
                    var status = RunStatus(read, runId);
                    // The thread is observed again as it reads now, so the page shows the stopped run at once.
                    await Seen(connection, action.Target, read, ct);
                    if (status is "interrupted" or "cancelled")
                        await agents.Settle(action.Id, AgentAction.Confirmed, Merge(action.Receipt, new JsonObject { ["runId"] = runId, ["observedRunStatus"] = status }), null, null, ct);
                    else if (status is not null && Ended.Contains(status))
                        await agents.Settle(action.Id, AgentAction.Refused, null, "run_ended", $"The run ended ({status}) before the interrupt reached it.", ct);
                    break;
                }
                case "launch":
                {
                    if (Receipt(action, "threadId") is not { } threadId) break;
                    var read = await t3.Call(session, "t3_thread_read", new JsonObject
                        { ["threadId"] = threadId, ["limit"] = 1, ["maxCharsPerItem"] = 1, ["runLimit"] = 1 }, ct);
                    if (!read.TryGetProperty("thread", out var t) || T3Client.Text(t, "threadId") != threadId) break;
                    if (T3Client.Text(t, "projectId") != action.Target)
                    {
                        await agents.Settle(action.Id, AgentAction.Failed, null, "wrong_project", "T3 started the session in another project.", ct);
                        break;
                    }
                    await agents.Settle(action.Id, AgentAction.Confirmed, null, null, null, ct);
                    break;
                }
                case "model":
                {
                    // A lost answer to a model switch: T3 shows no record of the request to settle it by, so it ends as
                    // failed (never sent again on its own) and the session's own model in T3 says whether it changed.
                    await agents.Settle(action.Id, AgentAction.Failed, null, "no_answer",
                        "T3's answer to the model switch was lost. The session shows its model in T3; switch again if it did not change.", ct);
                    break;
                }
                case "answer":
                {
                    // A lost answer is settled by reading, never by sending: T3 still lists the question (the answer did
                    // not land, so answering again is free), or it no longer does (it landed, or someone answered it in T3).
                    JsonElement list;
                    try { list = await t3.Call(session, QuestionTool, new JsonObject { ["action"] = "list", ["threadId"] = action.Target }, ct); }
                    catch (RuntimeCallFailed e) when (e.Code == "thread_not_found")
                    {
                        held.TryRemove((connection.Id, action.Target), out _);
                        await agents.Settle(action.Id, AgentAction.Failed, null, "thread_gone", "T3 no longer has this session.", ct);
                        break;
                    }
                    if (!list.TryGetProperty("requestIds", out var ids) || ids.ValueKind != JsonValueKind.Array) break;
                    if (ids.EnumerateArray().Any(i => i.ValueKind == JsonValueKind.String && i.GetString() == action.Question))
                        await agents.Settle(action.Id, AgentAction.Refused, null, "not_delivered", "The answer did not reach T3; the question still waits. Answer it again.", ct);
                    else
                    {
                        Forget(connection.Id, action.Target, action.Question!);
                        await agents.Settle(action.Id, AgentAction.Confirmed, Merge(action.Receipt, new JsonObject
                            { ["question"] = action.Question, ["observed"] = "no longer pending" }), null, "T3 no longer holds the question.", ct);
                    }
                    break;
                }
            }
        }
        catch (RuntimeCallFailed) { await agents.Checked(action.Id, ct); }
        return (await agents.Action(action.Id, ct))!;
    }

    // One thread as a read of it shows now, between the minute's listings (an action's readback): its recent runs, and its
    // status, active run and latest run (T3's, else its newest run by ordinal).
    async Task Seen(Connection connection, string thread, JsonElement read, CancellationToken ct)
    {
        var runs = read.TryGetProperty("recentRuns", out var recent) && recent.ValueKind == JsonValueKind.Array
            ? recent.EnumerateArray().Select(r => RunOf(connection.Id, thread, r)).OfType<AgentRun>().ToArray() : [];
        if (runs.Length > 0) await agents.Runs(connection.Id, runs, ct);
        if (read.TryGetProperty("thread", out var seen) && seen.ValueKind == JsonValueKind.Object && Word(T3Client.Text(seen, "status")) is { } now)
            await agents.Status(connection.Id, thread, now, Id(T3Client.Text(seen, "activeRunId")),
                Id(T3Client.Text(seen, "latestRunId")) ?? runs.Where(r => r.Ordinal is not null).MaxBy(r => r.Ordinal)?.Run, ct);
    }

    // Each minute: every open action is read back once, and settled when the session shows its outcome. Nothing is sent
    // again. One that cannot be read now stays as it is.
    public async Task<int> Reconcile(CancellationToken ct)
    {
        var settled = 0;
        foreach (var group in (await agents.Open(OpenAfter, 50, ct)).GroupBy(a => a.Connection))
        {
            var connection = await store.Connection(group.Key, ct);
            if (connection is null || !connection.Live || !Is(connection)) { foreach (var a in group) await agents.Checked(a.Id, ct); continue; }
            T3Session session;
            try { session = await Session(connection, ct); }
            catch (ConnectorRefused) { foreach (var a in group) await agents.Checked(a.Id, ct); continue; }
            foreach (var action in group)
            {
                // An engine that stopped mid-call left it requested: its outcome is unknown until observation settles it.
                if (action.State == AgentAction.Requested && action.AnsweredAt is null)
                    await agents.Settle(action.Id, AgentAction.Unknown, null, "no_answer",
                        "Rhythm stopped before T3 answered, so it doesn't know yet whether this happened. It checks the session and never sends it again on its own.", ct);
                var current = (await agents.Action(action.Id, ct))!;
                var after = await Confirm(connection, session, current, ct);
                if (!after.Open) settled++;
                else if (after.Verb == "launch" && Receipt(after, "threadId") is null && after.State == AgentAction.Unknown)
                    await agents.Settle(after.Id, AgentAction.Unknown, null, "no_answer", after.SignIn == SignIn(connection)
                        ? "T3's answer was lost. Retry it from the page under the same sign-in (T3 then answers the session it started), or release it."
                        : "T3's answer was lost and Rhythm has signed in again since, so T3 can't match a retry to it. Release it, then start it again.", ct);
            }
        }
        return settled;
    }

    // A person ends the reservation of a launch whose outcome stays unknown: recorded as failed, by them.
    async Task<JsonObject> Release(Guid principal, Connection connection, Guid request, CancellationToken ct)
    {
        var action = await agents.Action(request, ct);
        if (action is null || action.Connection != connection.Id || action.Verb != "launch") throw new DashboardWriteRefused("No such launch.");
        if (action.State != AgentAction.Unknown) throw new DashboardWriteRefused($"That launch is {action.State}; only an unknown one is released.");
        await agents.Settle(action.Id, AgentAction.Failed, Merge(action.Receipt, new JsonObject { ["releasedBy"] = principal.ToString("D") }),
            "released", "Released by a person; a session T3 did start still shows when Rhythm next lists it.", ct);
        return Answer((await agents.Action(request, ct))!, "Release a launch");
    }

    // A launch Rhythm sends on its own behalf (dispatch, docs/dev/dispatch.md): recorded under the engine's dispatch
    // principal before it is sent, never sent twice for one request id (a request id already recorded is answered from the
    // record), checked like a person's launch, and settled by Send and Reconcile the same way. The work items it is for are
    // dispatch's records, not the action's, so the action names none.
    // model: the model selection T3 launches it on ({instanceId, model, options}), or none for the project's default.
    // runtimeMode: the permission mode asked for (T3 refuses one above the sign-in's level, and a Full access one under a
    // sign-in below Full access is not sent: HeldLaunch); none for the sign-in's own level.
    // outputSchema: the JSON Schema of a result the session's first turn returns as data (T3's outputSchema: the session
    // hands it back with T3's own t3_submit_output, and Result reads it); none for a session that only works and talks.
    // maxMessage: the longest instructions this launch may carry (MaxBrief unless the caller says, never over what T3 takes).
    public async Task<AgentAction> LaunchFor(Guid principal, Connection connection, string project, string title, string message, Guid request,
        CancellationToken ct, JsonObject? model = null, string? runtimeMode = null, JsonObject? workspace = null, bool retryUnknown = false,
        JsonObject? outputSchema = null, int maxMessage = MaxBrief)
    {
        if (runtimeMode is not null && !RuntimeModes.Contains(runtimeMode)) throw new ConnectorRefused("Unknown runtime mode.");
        var recorded=await agents.Action(request,ct);
        if (recorded is not null)
        {
            if (recorded.Connection!=connection.Id || recorded.Verb!="launch" || recorded.Target!=project || recorded.Principal!=principal)
                throw new ConnectorRefused("That request id belongs to another action.");
            if (!(retryUnknown && recorded.State == AgentAction.Unknown) && (recorded.SentAt is not null || !recorded.Open)) return recorded;
        }
        if (!Is(connection) || !connection.Live) throw new ConnectorRefused("That is not a live T3 connection.");
        if (!(connection.Settings["projects"]?[project]?["collection"] is JsonValue)) throw new ConnectorRefused("That T3 project isn't mapped to a collection here.");
        if (title.Length is 0 or > MaxTitle || title.Contains('\n')) throw new ConnectorRefused($"A session's name is 1-{MaxTitle} characters on one line.");
        var most = Math.Clamp(maxMessage, 1, MaxLaunchMessage);
        if (message.Trim().Length is var length && (length == 0 || length > most)) throw new ConnectorRefused($"A launch's instructions are 1-{most} characters.");
        if (outputSchema is not null && outputSchema.ToJsonString().Length > MaxOutputSchema) throw new ConnectorRefused($"A launch's result schema is at most {MaxOutputSchema} characters.");
        if (await Eligible(connection, "launch", null, null, null, Now, ct) is { } reason) throw new ConnectorRefused(reason);
        if (HeldLaunch(connection, runtimeMode) is { } held) throw new ConnectorRefused(held);
        if (model is null && recorded?.SentAt is null && await CheckDefaultLaunch(connection, project, ct) is { } unavailable)
            throw new ConnectorRefused(unavailable);
        // A launch that asks for a result carries its schema in its fingerprint; one that does not keeps the fingerprint it had.
        var fingerprint = outputSchema is null
            ? Hash(JsonSerializer.Serialize(new { verb = "launch", target = project, run = (string?)null, message, title, work = (Guid?)null,
                model = model?.ToJsonString(), runtimeMode, workspace }))
            : Hash(JsonSerializer.Serialize(new { verb = "launch", target = project, run = (string?)null, message, title, work = (Guid?)null,
                model = model?.ToJsonString(), runtimeMode, workspace, outputSchema = outputSchema.ToJsonString() }));
        var action = new AgentAction(request, connection.Id, "launch", project, null, null, fingerprint, Hash(message.Trim()), SignIn(connection),
            null, null, null, principal, AgentAction.Requested, null, null, null, 0, Now, null, null, null, null);
        if (retryUnknown && recorded?.State == AgentAction.Unknown)
        {
            if (recorded.SignIn != action.SignIn || recorded.Fingerprint != fingerprint)
                throw new ConnectorRefused("The T3 sign-in or launch payload changed. Reconcile the original launch before retrying.");
            return await Send(connection, recorded, message, title, ct, model, runtimeMode, workspace, outputSchema: outputSchema);
        }
        if (recorded is null ? !await agents.Begin(action, ct) : !await agents.RefreshUnsent(action, ct)) return (await agents.Action(request, ct))!;
        return await Send(connection, (await agents.Action(request, ct))!, message, title, ct, model, runtimeMode, workspace, outputSchema: outputSchema);
    }

    // What a run Rhythm launched with an outputSchema handed back (T3's t3_thread_wait, which a reading sign-in may call):
    // the thread and run T3 answered for, the run's status, whether it is still going (T3's wait timed out at once), and
    // the result T3 checked against the schema, or none yet. Gone: T3 no longer has the session. A refusal throws.
    public sealed record RunResult(string? Thread, string? Run, string? Status, bool Going, JsonNode? Output, bool Gone = false)
    {
        public bool Finished => !Gone && !Going && (Status is null or "idle" || Ended.Contains(Status));
    }

    public async Task<RunResult> Result(Connection connection, string thread, string? run, CancellationToken ct)
    {
        JsonElement read;
        try
        {
            // Asked to wait at most a millisecond: T3 answers at once for a run that ended, else says it timed out.
            read = await t3.Call(await Session(connection, ct), "t3_thread_wait", Without(new JsonObject
                { ["threadId"] = thread, ["runId"] = run, ["timeoutMs"] = 1 }), ct);
        }
        catch (RuntimeCallFailed e) when (e.Code is "thread_not_found") { return new(thread, run, null, false, null, Gone: true); }
        catch (RuntimeCallFailed e) { throw new ConnectorRefused(e.Message); }
        var output = read.TryGetProperty("output", out var o) && o.ValueKind != JsonValueKind.Undefined ? JsonNode.Parse(o.GetRawText()) : null;
        return new(T3Client.Text(read, "threadId"), T3Client.Text(read, "runId"), Word(T3Client.Text(read, "status")),
            read.TryGetProperty("timedOut", out var waited) && waited.ValueKind == JsonValueKind.True, output);
    }

    // A message Rhythm sends a session on its own behalf (dispatch's bounded wake of a lead): recorded under the
    // engine's dispatch principal before it is sent, never sent twice for one request id, refused while the session's
    // controls say no (an earlier action on it still open, the session gone or archived, the view stale), and settled by
    // observation like a person's message.
    // One recorded but never sent (the engine stopped before sending it) is sent now: the caller holds the lead's wake
    // lock, so no other pass is sending it.
    public Task<AgentAction> SteerFor(Guid principal, Connection connection, string thread, string message, Guid request, CancellationToken ct, Func<Task>? confirmSend = null) =>
        SteerFor(principal,connection,thread,message,request, ct, null, confirmSend);

    internal async Task<AgentAction> SteerFor(Guid principal, Connection connection, string thread, string message, Guid request, CancellationToken ct, ModelRetry? probe, Func<Task>? confirmSend = null)
    {
        var recorded=await agents.Action(request,ct);
        if (recorded is not null)
        {
            if (recorded.Connection!=connection.Id || recorded.Verb!="steer" || recorded.Target!=thread || recorded.Principal!=principal)
                throw new ConnectorRefused("That request id belongs to another action.");
            if (recorded.SentAt is not null || !recorded.Open) return recorded;
        }
        if (!Is(connection) || !connection.Live) throw new ConnectorRefused("That is not a live T3 connection.");
        if (message.Trim().Length is 0) throw new ConnectorRefused("A message has words.");
        var session = await agents.Thread(connection.Id, thread, ct);
        if (session is null || !(connection.Settings["projects"]?[session.Project]?["collection"] is JsonValue))
            throw new ConnectorRefused("That session isn't one Rhythm observes in a mapped T3 project.");
        if (await Eligible(connection, "steer", session, null, null, Now, ct, retrying: recorded?.Id) is { } reason) throw new ConnectorRefused(reason);
        // A dispatch wake deferred by a required pin must be able to retry under the same request id.
        await CheckRoleTarget(connection, thread, ct, null, probe);
        if (message.Length > MaxBrief + MaxStanding) throw new ConnectorRefused($"A message is at most {MaxBrief + MaxStanding} characters.");
        var fingerprint = Hash(JsonSerializer.Serialize(new { verb = "steer", target = thread, run = (string?)null, message, title = (string?)null, work = (Guid?)null }));
        var action = new AgentAction(request, connection.Id, "steer", thread, null, null, fingerprint, Hash(message.Trim()), SignIn(connection),
            null, null, null, principal, AgentAction.Requested, null, null, null, 0, Now, null, null, null, null);
        if (recorded is null ? !await agents.Begin(action, ct) : !await agents.RefreshUnsent(action, ct)) return (await agents.Action(request, ct))!;
        return await Send(connection, (await agents.Action(request, ct))!, message, null, ct, probe: probe, confirmSend: confirmSend);
    }

    // Both a dispatch message (a continuation, a lead's wake) and a person's message can start a turn. With a required
    // target (a worker's inherited project pin, or a running lead's project lead pin), read T3 immediately before sending:
    // a hand switch since the last dispatch pass, or a model chosen before the owner set the requirement, must not start
    // work there. The dispatch pass moves the thread between turns, and the wake goes out once it runs there.
    public Task CheckRoleTarget(Connection connection, string thread, CancellationToken ct) =>
        CheckRoleTarget(connection, thread, ct, null);

    // An explicit configuration takes effect between turns. Capacity is checked again before sending work.
    internal Task CheckOwnerSelection(Connection connection, string thread, JsonObject selection, CancellationToken ct) =>
        CheckRoleTarget(connection, thread, ct, selection, ownerConfiguration: true);

    async Task CheckRoleTarget(Connection connection, string thread, CancellationToken ct, JsonObject? selection, ModelRetry? probe = null, bool ownerConfiguration = false)
    {
        var models = new ModelStore(agents.Source);
        var (pool, offer) = await models.Pool(this, connection, ct, write: false);
        if (pool.Routing is not null)
        {
            var (scoped, followedRole) = await models.ForThread(pool, offer, connection.Id, thread, ct);
            if (followedRole is null) return;
            var observed = selection is null ? await ReadNow(connection, thread, ct) : null;
            var account = (string?)selection?["instanceId"] ?? observed?.Instance;
            var model = (string?)selection?["model"] ?? observed?.Model;
            var configured = selection ?? (scoped.FixedEffort ? await ReadModelSelection(connection,thread,ct) : null);
            var valid = scoped.Targets.Where(t => t.Instance == account && t.Model == model
                && (!scoped.FixedEffort || AccountRouting.Configured(t,offer,configured))).ToArray();
            IReadOnlyList<ModelLimit> limits = ownerConfiguration && selection is not null ? [] : await models.Limits(connection.Id,ct);
            if (probe is not null && account == probe.Target.Instance && model == probe.Target.Model)
                limits = limits.Where(l => !probe.Admits(l)).ToArray();
            var check = ModelPool.Pick(scoped with { Targets = valid, AutomaticTargets = null }, offer, limits, followedRole, null, Now);
            if (selection is null && !scoped.Auto && check.Target is not null && probe is null)
            {
                var first = ModelPool.Pick(scoped,offer,limits,followedRole,null,Now).Target;
                if (first is not null && (first.Instance != account || first.Model == scoped.PreferredModel && first.Model != model))
                {
                    var history = await models.Moves(connection.Id,false,50,ct,thread);
                    var last = history.Where(m => m.State == ModelMove.Done).MaxBy(m => m.SetAt);
                    if (!(last?.Why is "owner" or "outside" && last.ToInstance == account && last.ToModel == model && Dispatcher.ChosenByHand(history)))
                        throw new ConnectorRefused($"The {followedRole} waits for its ordered target {first.Name} before its next turn.");
                }
            }
            if (check.Target is null)
            {
                if (await models.Required(connection.Id,thread,ct) is ({ Require: true } required,_))
                    throw new ConnectorRefused($"This {followedRole} waits for its required target {required.Name} before its next turn.");
                throw new ConnectorRefused($"The {followedRole} waits for an eligible account and model. {check.Reason}");
            }
            return;
        }
        if (selection is not null || await models.Required(connection.Id, thread, ct) is not ({ } pin, { } role)) return;
        var (order, _) = ModelPool.Order(pool, pin);
        var fresh = await ReadNow(connection, thread, ct);
        if (fresh is not null && order.FirstOrDefault(t => t.Instance == fresh.Instance && t.Model == fresh.Model) is { } on)
        {
            // For a family require pin, another usable member of the family is also a valid place to continue.
            var candidate = pool with { Targets = [on] };
            if (ModelPool.Pick(candidate, offer, await models.Limits(connection.Id, ct), role, new Pin(on.Name, on.Effort, true), Now).Target is not null)
                return;
        }
        throw new ConnectorRefused($"This {role} waits for its required target {pin.Name} before its next turn.");
    }

    // Why Rhythm may not message this session now (the controls' reason: actions off, read-only sign-in, stale view, gone,
    // archived, an earlier action open, another's claim), or null. Checked before its model is changed too.
    public async Task<string?> SteerBlocked(Connection connection, string thread, CancellationToken ct)
    {
        var session = await agents.Thread(connection.Id, thread, ct);
        if (session is null || !(connection.Settings["projects"]?[session.Project]?["collection"] is JsonValue))
            return "That session isn't one Rhythm observes in a mapped T3 project.";
        return await Eligible(connection, "steer", session, null, null, Now, ct);
    }

    // One model searched for by name in what T3 offers (its short list may leave it out).
    public async Task<ModelOffer> Search(Connection connection, string model, CancellationToken ct)
    {
        if (!(connection.Settings["tools"] as JsonArray ?? []).Any(t => t?.GetValue<string>() == "orchestrator_capabilities")) return ModelOffer.Unknown;
        try { return ModelOffer.From(await t3.Call(await Session(connection, ct), "orchestrator_capabilities", new JsonObject { ["search"] = model }, ct)); }
        catch (Exception e) when (e is RuntimeCallFailed or ConnectorRefused) { return ModelOffer.Unknown; }
    }

    internal async Task DiscoverModels(Connection connection, string query, CancellationToken ct)
    {
        var current = await Offer(connection, [], ct);
        var extra = await Search(connection,query,ct);
        if (!current.Known || !extra.Known) throw new ConnectorRefused("The connected account catalog is unavailable.");
        var merged = current.With(extra);
        offers.AddOrUpdate(connection.Id, _ => (Now,merged,new HashSet<string> {query}), (_,old) =>
            (Now,old.Offer.Known ? old.Offer.With(merged) : merged,old.Searched.Append(query).ToHashSet()));
        await new ModelStore(agents.Source).KeepOffer(connection.Id, offers[connection.Id].Offer,
            extra.Instances!.SelectMany(a => a.Models.Select(m => new PoolTarget("",a.Id,a.Driver,m.Id))).ToArray(),ct);
    }

    // A session as T3 shows it now (t3_thread_read, its newest run): read right before Rhythm changes its model, so a run
    // that started, or a question it asked, since the minute's listing is seen. The read is kept as observation.
    public sealed record ThreadNow(string? Status, string? ActiveRun, string? LatestRun, int Pending, string? Instance, string? Model, DateTimeOffset? SnoozedUntil,
        int Background, bool Blocked)
    {
        // The background tasks T3 lists on the thread now (pendingBackgroundTasks), at most BackgroundNamed of them.
        public string? Effort { get; init; }
        public string? Project { get; init; }
        public bool Unarchived { get; init; }
        public bool AvailableForSupervision { get; init; }
        public IReadOnlyList<BackgroundTask> Tasks { get; init; } = [];
    }

    public async Task<ThreadNow?> ReadNow(Connection connection, string thread, CancellationToken ct)
    {
        JsonElement read;
        try
        {
            read = await t3.Call(await Session(connection, ct), "t3_thread_read", new JsonObject
                { ["threadId"] = thread, ["limit"] = 1, ["maxCharsPerItem"] = 1, ["runLimit"] = 1 }, ct);
        }
        catch (RuntimeCallFailed e) when (e.Code == "thread_not_found") { return null; }
        catch (RuntimeCallFailed e) { throw new ConnectorRefused(e.Message); }
        if (!read.TryGetProperty("thread", out var t) || t.ValueKind != JsonValueKind.Object || T3Client.Text(t, "threadId") != thread) return null;
        await Seen(connection, thread, read, ct);
        var (pending, background, blocked) = Waits(t);
        var key = (connection.Id, thread);
        waits[key] = (pending, background, blocked);
        snoozes[key] = At(T3Client.Text(t, "snoozedUntil"));
        bool unarchived = t.TryGetProperty("archived", out var arch) && arch.ValueKind == JsonValueKind.False;
        return new(Word(T3Client.Text(t, "status")), Id(T3Client.Text(t, "activeRunId")), Id(T3Client.Text(t, "latestRunId")), pending ?? 0,
            Provider(T3Client.Text(t, "providerInstanceId")), Model(T3Client.Text(t, "model")), snoozes[key], background, blocked)
            { Tasks = BackgroundTasks(t), Project = T3Client.Text(t, "projectId"),
              Unarchived = unarchived, AvailableForSupervision = unarchived
                && t.TryGetProperty("snoozed", out var snoozed) && snoozed.ValueKind == JsonValueKind.False && pending == 0
                && t.TryGetProperty("pendingBackgroundTasks", out var tasks) && tasks.ValueKind == JsonValueKind.Array && tasks.GetArrayLength() == 0
                && t.TryGetProperty("blockedOnThreadWait", out var held) && held.ValueKind == JsonValueKind.False,
              Effort = t.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array
                ? options.EnumerateArray().Where(o => T3Client.Text(o,"id")?.EndsWith("effort",StringComparison.OrdinalIgnoreCase) == true)
                    .Select(o => T3Client.Text(o,"value")).FirstOrDefault() : null };
    }

    // With no modelSelection this T3 tool is read-only. thread_read omits model options.
    internal async Task<JsonObject?> ReadModelSelection(Connection connection, string thread, CancellationToken ct)
    {
        if (!(connection.Settings["tools"] as JsonArray ?? []).Any(t => t?.GetValue<string>() == "t3_thread_configure")) return null;
        try
        {
            var reply = await t3.Call(await Session(connection, ct),"t3_thread_configure",new JsonObject { ["threadId"] = thread },ct);
            return T3Client.Text(reply,"threadId") == thread && reply.TryGetProperty("modelSelection",out var selected)
                && selected.ValueKind == JsonValueKind.Object ? JsonNode.Parse(selected.GetRawText())?.AsObject() : null;
        }
        catch (RuntimeCallFailed) { return null; }
    }

    // Whether a session holds a request for a person now (a question, an approval), as its newest read or Needs you says:
    // T3 ends a pending question when the session's provider is released, so its model is never changed meanwhile.
    public bool Holding(Guid connection, string thread) => PendingOf(connection, thread) > 0 || held.TryGetValue((connection, thread), out var q) && q.Count > 0;

    // What a session waits on, from its newest read and T3's last listing: held requests (null until read), background
    // tasks, and whether it waits on another thread.
    public (int? Pending, int Background, bool Blocked)? Waiting(Guid connection, string thread) =>
        waits.TryGetValue((connection, thread), out var w) ? w : null;

    // Until when T3 snoozed a session stopped on a usage limit, from the last listing or read.
    public DateTimeOffset? Snoozed(Guid connection, string thread) => snoozes.TryGetValue((connection, thread), out var until) ? until : null;

    // Sets a session's model for its next turn (t3_thread_configure). False when T3's server does not list the tool; its
    // refusal reads as it is. Permission modes stay as they are.
    public Task<bool> ConfigureFor(Connection connection, string thread, JsonObject selection, CancellationToken ct) =>
        ConfigureFor(connection,thread,selection,ct,null);

    internal async Task<bool> ConfigureFor(Connection connection, string thread, JsonObject selection, CancellationToken ct, ModelRetry? probe, bool ownerConfiguration = false)
    {
        if (!(connection.Settings["tools"] as JsonArray ?? []).Any(t => t?.GetValue<string>() == "t3_thread_configure")) return false;
        await CheckRoleTarget(connection, thread, ct, selection, probe, ownerConfiguration);
        try
        {
            await t3.Call(await Session(connection, ct), "t3_thread_configure", new JsonObject { ["threadId"] = thread, ["modelSelection"] = selection.DeepClone() }, ct);
            return true;
        }
        catch (RuntimeCallFailed e) { throw new ConnectorRefused(e.Message); }
    }

    // Why a run stopped, as far as T3 says over MCP (docs/dev/model-pool.md, Limits): its terminal items read once and
    // dropped (never kept), first match wins. 1. T3's own usage-limit notices (a system_notice whose itemId, made from the
    // provider's native item id "usage-limit:<turn>:<window>:<reset epoch seconds>" with each part URI-encoded, names the
    // window and the reset; one per window rejected, and the latest reset is the run's, as T3's own resume takes it). 2. T3's
    // error mark: an error item titled "Usage limit reached" is a limit, one titled "Provider error" is not (whatever words a
    // notice of the run has: a tool server's, or a quoted message). 3. With neither, usage words in an error or notice, with
    // a reset time when they name one. 4. Any other error: not a usage limit. No terminal item for the run: inconclusive
    // (null), read again next pass.
    public sealed record RunStop(bool? Limited, string? Window = null, DateTimeOffset? NoticeReset = null, DateTimeOffset? WordsReset = null);

    public async Task<RunStop> RunFailure(Connection connection, string thread, string run, CancellationToken ct) =>
        await RunFailure(await Session(connection, ct), thread, run, ct);

    async Task<RunStop> RunFailure(T3Session session, string thread, string run, CancellationToken ct)
    {
        JsonElement read;
        try
        {
            read = await t3.Call(session, "t3_thread_read", new JsonObject
                { ["threadId"] = thread, ["view"] = "activity", ["beforePosition"] = int.MaxValue, ["limit"] = 24, ["maxCharsPerItem"] = 600, ["runLimit"] = 1 }, ct);
        }
        catch (RuntimeCallFailed e) { throw new ConnectorRefused(e.Message); }
        // Some T3 versions start an unpositioned read at the beginning of the thread. Only classify a stop from
        // its own terminal evidence. A missing error on a partial or not-yet-settled page is inconclusive.
        if (!read.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return new(null);
        var mine = items.EnumerateArray().Where(i => T3Client.Text(i, "type") is "error" or "system_notice" && T3Client.Text(i, "runId") == run
            && !(T3Client.Text(i, "sourceThreadId") is { } origin && origin != thread)).ToArray();
        (string Window, DateTimeOffset Reset)? latest = null;
        foreach (var i in mine)
            if (T3Client.Text(i, "type") == "system_notice" && T3Client.Text(i, "itemId") is { } item && NoticeId().Match(item) is { Success: true } notice
                && long.TryParse(notice.Groups["reset"].Value, out var epoch) && DateTimeOffset.FromUnixTimeSeconds(epoch) is var at
                && (latest is null || at > latest.Value.Reset))
                latest = (notice.Groups["window"].Value, at);
        if (latest is { } last) return new(true, last.Window, last.Reset);
        var titles = mine.Where(i => T3Client.Text(i, "type") == "error").Select(i => T3Client.Text(i, "title")).ToArray();
        var limited = titles.Contains("Usage limit reached");
        if (!limited && titles.Contains("Provider error")) return new(false);
        DateTimeOffset? words = null;
        foreach (var i in mine)
        {
            var text = $"{T3Client.Text(i, "title")} {T3Client.Text(i, "text")}";
            if (!UsageWords(text)) continue;
            limited = true;
            if (words is null && ResetTime().Match(text) is { Success: true } m && At(m.Value) is { } at) words = at;
            // T3 puts the countdown on its system notice and a generic error at the very end: the countdown is anchored to
            // the notice, even when it is read hours later.
            if (words is null && T3Client.Text(i, "type") == "system_notice" && At(T3Client.Text(i, "updatedAt")) is { } reported
                && ResetIn().Match(text) is { Success: true } duration)
            {
                var hours = int.TryParse(duration.Groups["hours"].Value, out var h) ? h : 0;
                var minutes = int.TryParse(duration.Groups["minutes"].Value, out var n) ? n : 0;
                if (hours + minutes > 0) words = reported.AddHours(hours).AddMinutes(minutes);
            }
        }
        if (limited) return new(true, null, null, words);
        return new(mine.Any(i => T3Client.Text(i, "type") == "error") ? false : null);
    }

    // Words that say a usage limit (a refused launch is read by them too).
    public static bool UsageWords(string? text) => text is not null && UsageLimit().IsMatch(text) && !NotUsage().IsMatch(text);

    // A launch T3 refused for the options of its model selection (T3 v0.1.13): validateModelOptions' invalid_request
    // ("Model <m> on provider <p> rejected options: ...": an unknown option id, a value outside its choices, a word for a
    // true-or-false option, an id given twice), or refuseAgentModePick's runtime_mode_escalation_denied (an option that sets
    // the agent's own mode, from a caller below full access). Read from T3's words, never kept.
    public const string OptionsRefused = "options_refused";
    public static bool OptionWords(string? code, string? said) =>
        said is not null && (code == "runtime_mode_escalation_denied" && said.StartsWith("Option ", StringComparison.Ordinal)
            && said.Contains("sets the agent's own mode", StringComparison.Ordinal)
            || code == "invalid_request" && said.StartsWith("Model ", StringComparison.Ordinal) && said.Contains(" rejected options: ", StringComparison.Ordinal));

    [GeneratedRegex(@"usage-limit(?::|%3A).*(?::|%3A)(?<window>[a-z][a-z0-9_]{0,39})(?::|%3A)(?<reset>\d{9,11})$", RegexOptions.IgnoreCase)]
    private static partial Regex NoticeId();

    [GeneratedRegex(@"usage[ _-]?limit|rate[ _-]?limit(?:_error| exceeded| reached)|429 too many requests|too many requests|out of (?:credits|usage)|hit your (?:usage |weekly |daily )?limit|usage quota", RegexOptions.IgnoreCase)]
    private static partial Regex UsageLimit();
    [GeneratedRegex(@"context (?:window|length|limit)|token limit|max(?:imum)? turns|turn limit|disk quota", RegexOptions.IgnoreCase)]
    private static partial Regex NotUsage();
    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?(?:Z|[+-]\d{2}:?\d{2})")] private static partial Regex ResetTime();
    [GeneratedRegex(@"\bresets? in\s+(?:(?<hours>\d{1,3})h\b\s*)?(?:(?<minutes>\d{1,3})m\b)?", RegexOptions.IgnoreCase)]
    private static partial Regex ResetIn();

    // What T3 offers now (orchestrator_capabilities), read at most every OfferFor per connection: Unknown (everything counts
    // as offered) only when its server does not list the tool; an answer that fails or can't be read offers nothing. T3
    // lists a short list of models first, so a pool target whose model is missing from its instance is searched for by name.
    public async Task<ModelOffer> Offer(Connection connection, IEnumerable<PoolTarget> targets, CancellationToken ct)
    {
        if (!(connection.Settings["tools"] as JsonArray ?? []).Any(t => t?.GetValue<string>() == "orchestrator_capabilities")) return ModelOffer.Unknown;
        var wanted = targets.Select(t => (t.Instance, t.Model)).Distinct().ToArray();
        if (offers.TryGetValue(connection.Id, out var known) && Now - known.At < OfferFor && known.Offer.Known
            && wanted.All(w => known.Searched.Contains(w.Model) || known.Offer.Instance(w.Instance) is not { } i || i.Model(w.Model) is not null))
            return known.Offer;
        try
        {
            var session = await Session(connection, ct);
            var offer = ModelOffer.From(await t3.Call(session, "orchestrator_capabilities", [], ct));
            var searched = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (instance, model) in wanted)
                if (offer.Known && offer.Instance(instance) is { } i && i.Model(model) is null && searched.Add(model))
                    offer = offer.With(ModelOffer.From(await t3.Call(session, "orchestrator_capabilities", new JsonObject { ["search"] = model }, ct)));
            offers[connection.Id] = (Now, offer, searched);
            return offer;
        }
        catch (Exception e) when (e is RuntimeCallFailed or ConnectorRefused) { return new(null, "T3 did not say which models it can run now"); }
    }

    // What T3 offers is read again on the next ask (a launch T3 refused for its model, say).
    public void ForgetOffer(Guid connection) => offers.TryRemove(connection, out _);

    static JsonObject Answer(AgentAction a, string summary) => new()
    {
        ["id"] = a.Id.ToString("D"), ["verb"] = a.Verb, ["state"] = a.State, ["code"] = a.Code, ["reason"] = a.Reason,
        ["delivery"] = Receipt(a, "delivery"), ["run"] = a.Run ?? Receipt(a, "runId"), ["thread"] = Receipt(a, "threadId"),
        ["summary"] = summary.Length > 300 ? summary[..299] + "…" : summary, ["at"] = Instant(a.CreatedAt),
    };

    static string Label(string verb, AgentThread? thread, string? title) => verb switch
    {
        "steer" => $"Message: {thread?.Title ?? "a session"}",
        "interrupt" => $"Interrupt: {thread?.Title ?? "a session"}",
        "model" => $"Switch model to {title}: {thread?.Title ?? "a session"}",
        "launch" => $"Launch: {title}",
        "answer" => $"Answer: {thread?.Title ?? "a session"}",
        "archive" => $"Archive: {thread?.Title ?? "a session"}",
        "unarchive" => $"Undo archive: {thread?.Title ?? "a session"}",
        "fresh" => $"Start fresh: {thread?.Title ?? "a session"}",
        _ => verb,
    };

    static Guid Request(JsonElement change) =>
        Guid.TryParse(DashboardWriter.Text(change, "request", 36), out var id) && id != Guid.Empty ? id
            : throw new DashboardWriteRefused("request is this action's own id (a UUID the page makes once per action), so a second click is the same action.");

    static string Message(JsonElement change) =>
        DashboardWriter.Text(change, "message", MaxMessage) is { } m && m.Trim().Length > 0 ? m
            : throw new DashboardWriteRefused($"message is the text to send, 1-{MaxMessage} characters.");

    // ---- small helpers ----

    public static string? Address(Connection c) => c.Settings["address"]?.GetValue<string>();
    public static string Access(Connection c) => c.Settings["access"]?.GetValue<string>() == "operate" ? "operate" : "read-only";

    // ---- the sign-in's level (docs/dev/agent-sessions.md, The sign-in's level) ----

    // read-only, below-full (Supervised, Auto-accept edits or Auto: T3's token answer names the same scope for all three)
    // or full, as recorded when it signed in (T3SignIn.Level); null for a sign-in that may act and was made before Rhythm
    // recorded it, which holds nothing until it signs in again. A read-only sign-in is read only, recorded or not.
    public static string? Level(Connection c) =>
        Access(c) != "operate" ? "read-only"
        : (c.Settings["level"] is JsonValue v && v.TryGetValue<string>(out var level) ? level : null) switch { "below-full" => "below-full", "full" => "full", _ => null };

    // T3 refuses a launch that asks for a mode above the sign-in's level, and a message, an interrupt, a model or an answer
    // to a session that runs above it (T3 v0.1.13: resolveRuntimeMode, assertTargetWithinLimits). Every launch Rhythm makes
    // on its own asks for Full access unless a project rule says less, and its sessions run there, so a sign-in below Full
    // access holds those launches and those sessions' controls, in these words.
    public const string NeedsFullAccess = "Needs a Full access sign-in";
    // A read-only sign-in's refusal: Read only watches, and everything Rhythm does needs Full access.
    public const string ReadOnlyWords = "Rhythm's T3 sign-in is read only. Sign in again and choose Full access to allow it.";
    public const string FullAccessLaunch = NeedsFullAccess
        + ": this launch asks for Full access, and Rhythm's T3 sign-in is below it. Sign in again in Settings → Connections and choose Full access.";
    public const string FullAccessSession = NeedsFullAccess
        + ": this session runs at Full access, above Rhythm's T3 sign-in. Sign in again in Settings → Connections and choose Full access.";
    public static bool BelowFull(Connection c) => Level(c) == "below-full";
    // Why a launch asking for this mode is not sent, or null. A lower mode a project rule sets is sent: Rhythm cannot know
    // whether a sign-in below Full access covers it, and T3 says so if it does not.
    public static string? HeldLaunch(Connection c, string? runtimeMode) => runtimeMode == "full-access" && BelowFull(c) ? FullAccessLaunch : null;
    // Whether a session's mode is known to be above the sign-in: one running at Full access, under a sign-in below it.
    public static bool AboveSignIn(Connection c, string? sessionMode) => sessionMode == "full-access" && BelowFull(c);
    // T3's names for its levels (RUNTIME_MODE_LABELS), or null for a mode it does not name.
    public static string? ModeLabel(string? mode) => mode switch
    {
        "approval-required" => "Supervised", "auto-accept-edits" => "Auto-accept edits", "auto" => "Auto", "full-access" => "Full access", _ => null,
    };

    public static int SignIn(Connection c) => c.Settings["signIn"] is JsonValue v && v.TryGetValue<int>(out var n) && n >= 1 ? n : 1;
    static string[] Collections(JsonObject settings) =>
        [.. (settings["projects"] as JsonObject ?? []).Select(p => p.Value?["collection"]?.GetValue<string>()).OfType<string>().Distinct().Take(20)];

    // Where every link to one of this environment's sessions starts: T3's web app address, /threads/, the environment and
    // a slash; null without an environment or an https app address. Connections lists it (runtime.linkPrefix), and the
    // Android launcher opens outside itself only a link that is this and one thread after it.
    public static string? LinkPrefix(Connection c) =>
        c.Account is { } env && (c.Settings["app"]?.GetValue<string>() ?? DefaultApp) is { } app
            && Uri.TryCreate(app, UriKind.Absolute, out var a) && a.Scheme == Uri.UriSchemeHttps
            ? $"{app.TrimEnd('/')}/threads/{Uri.EscapeDataString(env)}/" : null;

    // A link that opens the session in T3's web app: its address, the environment and the thread.
    public static string? DeepLink(Connection c, string thread) =>
        LinkPrefix(c) is { } prefix ? prefix + Uri.EscapeDataString(thread) : null;

    static string? Receipt(AgentAction a, string name) => a.Receipt?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    static JsonObject ReceiptOf(JsonElement answer)
    {
        var receipt = new JsonObject();
        foreach (var name in new[] { "threadId", "runId", "messageId", "status", "delivery", "taskId" })
            if (T3Client.Text(answer, name) is { } value && value.Length <= 400 && !value.Any(char.IsControl)) receipt[name] = value;
        return receipt;
    }

    static JsonObject Merge(JsonObject? before, JsonObject more)
    {
        var merged = (JsonObject?)before?.DeepClone() ?? [];
        foreach (var (k, v) in more) if (v is not null) merged[k] = v.DeepClone();
        return merged;
    }

    static JsonObject Without(JsonObject o)
    {
        foreach (var key in o.Where(p => p.Value is null).Select(p => p.Key).ToArray()) o.Remove(key);
        return o;
    }

    static string? RunStatus(JsonElement read, string run) =>
        read.TryGetProperty("recentRuns", out var runs) && runs.ValueKind == JsonValueKind.Array
            ? runs.EnumerateArray().Where(r => T3Client.Text(r, "runId") == run).Select(r => Word(T3Client.Text(r, "status"))).FirstOrDefault()
            : null;

    static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    static T Guard<T>(Func<T> work) { try { return work(); } catch (RuntimeCallFailed e) { throw new ConnectorRefused(e.Message); } }
    static async Task<T> Guarded<T>(Func<Task<T>> work) { try { return await work(); } catch (RuntimeCallFailed e) { throw new ConnectorRefused(e.Message); } }

    static string? Id(string? text) => text is { Length: > 0 and <= 400 } && !text.Any(char.IsControl) ? text : null;
    static string? Word(string? text) => text is not null && WordPattern().IsMatch(text) ? text : null;
    static string? Provider(string? text) => text is not null && ProviderPattern().IsMatch(text) ? text : null;
    static string? Model(string? text) => text is not null && ModelPattern().IsMatch(text) ? text : null;
    static string? Branch(string? text) => text is { Length: > 0 and <= 200 } && !text.Any(char.IsControl) ? text : null;
    static DateTimeOffset? At(string? text) =>
        text is not null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at : null;
    public static string? Instant(DateTimeOffset? at) => at?.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._:%-]{0,199}$")] private static partial Regex Safe();
    [GeneratedRegex("^[a-z][a-z0-9_-]{0,39}$")] private static partial Regex WordPattern();
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$")] private static partial Regex ProviderPattern();
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._:/-]{0,119}$")] private static partial Regex ModelPattern();

    // ---- the hand-off tool's caller (docs/dev/dispatch.md, The hand-off tool) ----

    internal async Task ObserveLead(Connection connection, DispatchLead lead, CancellationToken ct)
    {
        if (lead.Thread is not { } thread || lead.T3Project is not { } project ||
            (string?)connection.Settings["projects"]?[project]?["collection"] != lead.Project) return;
        var read = await t3.Call(await Session(connection, ct), "t3_thread_read", new JsonObject
        {
            ["threadId"] = thread, ["limit"] = 1, ["maxCharsPerItem"] = 1, ["runLimit"] = 2
        }, ct);
        if (!read.TryGetProperty("thread", out var detail) || ThreadOf(connection.Id, detail,
            new Dictionary<string,string> { [project] = lead.Project }) is not { } observed || observed.Thread != thread)
            throw new ConnectorRefused("T3 has not confirmed the assigned thread in its mapped project.");
        if (await agents.Thread(connection.Id, thread, ct) is null) await agents.Observed(connection.Id, [observed with { Read = true }], ct);
        await Seen(connection, thread, read, ct);
    }

    // An outside MCP connection does not identify its caller's T3 thread. Ask T3 itself for the
    // authorized thread's most recent tool inputs. A completed event must also carry the tool's successful
    // response. Only the input supplies the choice.
    internal async Task<bool> CalledHandoff(Connection connection, string thread, Guid decisionId, JsonObject choice, CancellationToken ct)
    {
        var session = await Session(connection, ct);
        return await CalledHandoff((arguments, token) => t3.Call(session, "t3_thread_read", arguments, token), thread, decisionId, choice, ct);
    }

    // What the check says when T3 shows the responsible thread with no active run to read (an idle orchestrator, often).
    internal const string NoActiveRun = "T3 could not verify an active run for the responsible thread.";

    // The check itself, over any reader of t3_thread_read's answer (the engine's T3 session, or the test stand-in's).
    internal static async Task<bool> CalledHandoff(Func<JsonObject, CancellationToken, Task<JsonElement>> reader, string thread, Guid decisionId,
        JsonObject choice, CancellationToken ct)
    {
        var read = await reader(new JsonObject
        {
            // External OAuth starts at the oldest event without a cursor. Request the tail explicitly using
            // T3's largest safe integer position, including on a long-lived orchestrator thread.
            ["threadId"] = thread, ["view"] = "activity", ["beforePosition"] = 9_007_199_254_740_991L,
            ["limit"] = 12, ["maxCharsPerItem"] = 16000, ["runLimit"] = 1
        }, ct);
        if (!read.TryGetProperty("thread", out var source) || T3Client.Text(source, "threadId") != thread ||
            T3Client.Text(source, "activeRunId") is not { Length: > 0 } run ||
            !read.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            throw new ConnectorRefused(NoActiveRun);
        foreach (var item in items.EnumerateArray())
        {
            if (T3Client.Text(item, "type") != "dynamic_tool" || T3Client.Text(item, "visibility") != "local" ||
                T3Client.Text(item, "sourceThreadId") != thread || T3Client.Text(item, "runId") != run ||
                T3Client.Text(item, "senderThreadId") is not null || T3Client.Text(item, "subagentId") is not null ||
                T3Client.Text(item, "status") is not ("running" or "completed") ||
                item.TryGetProperty("textTruncated", out var truncated) && truncated.ValueKind == JsonValueKind.True ||
                T3Client.Text(item, "text") is not { } text) continue;
            try
            {
                if (JsonNode.Parse(text) is JsonObject call && call["toolName"] is JsonValue tool && tool.TryGetValue<string>(out var name) &&
                    IsHandoffTool(name) &&
                    call["input"] is JsonObject input && Guid.TryParse(input["decisionId"]?.ToString(), out var id) &&
                    id == decisionId && SameChoice(input["choice"], choice) &&
                    (T3Client.Text(item, "status") == "running" ? call["output"] is null : HandoffAnswered(call["output"], id))) return true;
            }
            catch (JsonException) { /* A truncated or unrelated activity item supplies no evidence. */ }
        }
        return false;
    }

    // Whether the choice T3 recorded for a call is the choice submitted. T3 records the input as the client sent it, and
    // a client given no type for the argument sends the object as its JSON text (Claude Code does): that text is the object.
    internal static bool SameChoice(JsonNode? recorded, JsonObject choice)
    {
        if (recorded is JsonValue text && text.TryGetValue<string>(out var json)
            && Mcp.ToolArguments.ObjectText(JsonSerializer.SerializeToElement(json)) is { } read)
            recorded = JsonNode.Parse(read.GetRawText());
        return JsonNode.DeepEquals(recorded, choice);
    }

    // The hand-off tool, by its own name: T3 reports an MCP tool's name as "<prefix><server><separator><tool>"
    // ("mcp__<server>__<tool>" or "<app>.<server>.<tool>"), and the server's name is whatever the agent's client calls its
    // Rhythm connector, so only the tool's own name counts. The answer check (HandoffAnswered) is what proves the call
    // reached Rhythm; the name never did.
    public const string HandoffTool = "dispatch_handoff";
    internal static bool IsHandoffTool(string name) =>
        name == HandoffTool || name.EndsWith("__" + HandoffTool, StringComparison.Ordinal) || name.EndsWith("." + HandoffTool, StringComparison.Ordinal);

    // Rhythm's answer to a finished call, read from T3's record in whichever shape the agent's adapter keeps (Answer, in
    // T3ClaimCalls.cs): Claude's keeps this tool's answer as {content: [its text block], _meta} (the tool returns no
    // structured content; a tool that does is kept as {content: "<text>", _meta, structuredContent}); Codex's keeps the
    // content blocks, or the structured answer itself, and {error} or {error_code} when the call failed. A provider can
    // finish a tool transport with an application error: only Rhythm's positive protocol answer counts.
    static bool HandoffAnswered(JsonNode? output, Guid decisionId) =>
        Answer(output) is { } answer && answer["success"]?.GetValueKind() != JsonValueKind.False &&
        answer["sourceConfirmed"] is JsonValue flag && flag.TryGetValue<bool>(out var confirmed) &&
        Guid.TryParse(answer["decisionId"]?.ToString(), out var returned) && returned == decisionId &&
        answer["status"] is JsonValue status && status.TryGetValue<string>(out var state) &&
        (confirmed ? answer["tickets"] is JsonArray : state == Dispatcher.AwaitingSource);
}
