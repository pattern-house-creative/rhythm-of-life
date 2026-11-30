using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Relationships;
using Npgsql;
using NpgsqlTypes;

namespace Knowledge.Connectors;

// Archive and Start fresh on Agent Team (docs/dev/agent-team.md, The agent's controls; docs/dev/agent-sessions.md,
// Controls). T3 keeps every thread: t3_thread_organize archives one and unarchives it, and t3_thread_send with
// freshContext starts a new provider session without the thread's earlier context (like /clear). Only the app's login (a
// person at the page) may use them; an AI client's login is refused, and the feed draws them without their button and
// with that reason.
//
// - Archive: a session that holds nothing is archived at once, and its Undo unarchives it. One that holds work (a running
//   turn, background tasks, a lead's tickets, a claim) is archived only when the page sends what it asked the person
//   about (ends), which must be what archiving ends now. The running turn is interrupted first; then the archive's record
//   and the end of its work are one transaction (agent_archive_end, migration 117: a lead's approvals withdrawn as the
//   status menu withdraws one, its tickets back in Ready, the lead closed; the session's own claims ended, their Active
//   tickets back in Ready), so dispatch never relaunches a lead or hands a ticket on because a thread went away. Then it
//   is sent once. T3 takes no request id for it: a lost answer is read back, never sent again.
// - Archive all finished: every finished session the page lists (idle, holding nothing), at most MaxArchiveAll a press,
//   each its own action under an id made from the press's request id and its thread, so a retry archives none twice.
// - Start fresh: the orchestrator or a lead, between turns only: its own brief, the one dispatch gives it (the
//   orchestrator's instructions, a lead's launch brief for the tickets it leads now), as a fresh-context message. They
//   then reload their state from Rhythm. Sent once under its request id, as a message is; a lost answer is read back.
public sealed partial class T3Runtime
{
    const string OrganizeTool = "t3_thread_organize";
    public const string ArchiveAppOnly = "A person archives a session from the app.";
    public const string FreshAppOnly = "A person starts a session fresh from the app.";
    public const int MaxArchiveAll = 50;
    // The words dispatch's log, a withdrawn approval and a closed lead keep for why.
    public const string ArchiveReason = "Its session was archived on Agent Team.";
    // The kinds of work an archive ends, in the order the page asks about them.
    static readonly string[] EndKinds = ["turn", "background", "lead", "claim"];

    // What archiving one session ends besides itself: an open lead of its thread (how many unfinished tickets it leads, how
    // many open leads answer to it, how many checks under Needs you wait on its tickets in Ready, Active or Review, and the
    // status menu's refusal of the first unfinished one this reader may not change), and the live claims it holds on tickets
    // (each with the claim's label, which the end matches again).
    public sealed record ArchiveHold(Guid? Lead, int Leads, int Reporters, int Checks, IReadOnlyList<(Guid Ticket, string Label)> Claims, string? Refusal = null);

    // Each session's hold, on these T3s: its open lead, and its claims: a dispatched claim Rhythm found it made
    // (dispatch_claim_threads), one not found yet on a lane whose only thread that is no lead is this one, and a claim whose
    // label names it (claimed: AgentStore.Claimed). reader: whose refusal (work_owner_state_refusal) the lead's tickets
    // give, when known; db: the connection to read on (an archive's own transaction, under its lock).
    async Task<IReadOnlyDictionary<(Guid, string), ArchiveHold>> Holdings(Guid[] connections, IReadOnlyList<ClaimedWork> claimed, CancellationToken ct,
        Guid? reader = null, NpgsqlConnection? db = null)
    {
        NpgsqlCommand Command(string sql) => db is null ? agents.Source.CreateCommand(sql) : new NpgsqlCommand(sql, db);
        var leads = new Dictionary<(Guid, string), (Guid Id, int Leads, int Reporters, int Checks, string? Refusal)>();
        var claims = new Dictionary<(Guid, string), List<(Guid, string)>>();
        await using (var cmd = Command("""
            SELECT l.connection_id,l.thread,l.id,
              (SELECT count(*) FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket
                WHERE a.lead=l.id AND a.withdrawn_at IS NULL AND w.state NOT IN ('done','cancelled'))::int,
              (SELECT count(*) FROM dispatch_leads r WHERE r.reports_to=l.id AND r.state<>'closed' AND r.id<>l.id)::int,
              (SELECT count(*) FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket CROSS JOIN LATERAL work_owner_state_checks(a.ticket) q
                WHERE a.lead=l.id AND a.withdrawn_at IS NULL AND w.state IN ('ready','active','review'))::int,
              (SELECT work_owner_state_refusal(@p,a.ticket) FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket
                WHERE @p::uuid IS NOT NULL AND a.lead=l.id AND a.withdrawn_at IS NULL AND w.state NOT IN ('done','cancelled')
                  AND work_owner_state_refusal(@p,a.ticket) IS NOT NULL ORDER BY a.ticket LIMIT 1)
            FROM dispatch_leads l WHERE l.connection_id=ANY(@c) AND l.thread IS NOT NULL AND l.state<>'closed' ORDER BY l.created_at
            """))
        {
            cmd.Parameters.AddWithValue("c", connections);
            cmd.Parameters.Add(new NpgsqlParameter("p", NpgsqlDbType.Uuid) { Value = (object?)reader ?? DBNull.Value });
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                leads.TryAdd((r.GetGuid(0), r.GetString(1)), (r.GetGuid(2), r.GetInt32(3), r.GetInt32(4), r.GetInt32(5), r.IsDBNull(6) ? null : r.GetString(6)));
        }
        void Claim(Guid connection, string thread, Guid ticket, string label)
        {
            var list = claims.TryGetValue((connection, thread), out var l) ? l : claims[(connection, thread)] = [];
            if (list.All(x => x.Item1 != ticket)) list.Add((ticket, label));
        }
        await using (var cmd = Command("""
            SELECT d.connection_id,d.thread,c.memory_id,c.label FROM memory_work_claims c JOIN dispatch_claim_threads d ON d.claim_id=c.claim_id
            WHERE c.expires_at>now() AND d.thread IS NOT NULL AND d.connection_id=ANY(@c)
            UNION
            SELECT x.connection_id,o.thread,c.memory_id,c.label FROM memory_work_claims c JOIN work_lanes x ON x.state='open' AND c.memory_id=ANY(x.tickets)
              CROSS JOIN LATERAL (SELECT min(th) AS thread,count(*) AS n FROM unnest(x.threads) th WHERE NOT EXISTS(SELECT 1 FROM dispatch_leads ld
                WHERE ld.connection_id=x.connection_id AND ld.thread=th AND ld.state<>'closed')) o
            WHERE c.expires_at>now() AND c.label LIKE 'T3 dispatch/%' AND x.connection_id=ANY(@c) AND o.n=1
              AND NOT EXISTS(SELECT 1 FROM dispatch_claim_threads d WHERE d.claim_id=c.claim_id AND d.thread IS NOT NULL)
            """))
        {
            cmd.Parameters.AddWithValue("c", connections);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) Claim(r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetString(3));
        }
        foreach (var c in claimed) Claim(c.Connection, c.Thread, c.Work, c.Label);
        var found = new Dictionary<(Guid, string), ArchiveHold>();
        foreach (var key in leads.Keys.Union(claims.Keys))
        {
            var l = leads.TryGetValue(key, out var lead) ? lead : default;
            found[key] = new(leads.ContainsKey(key) ? l.Id : null, l.Leads, l.Reporters, l.Checks,
                claims.TryGetValue(key, out var list) ? list : [], l.Refusal);
        }
        return found;
    }

    // Why this session may not be archived from the page now, or null: the reader, the connection, its view, the session,
    // an earlier action on it, its role and what it holds that a person must settle first.
    string? ArchiveRefusal(Connection c, AgentThread t, AgentRun? latest, ArchiveHold? h, bool orchestrator, IReadOnlyList<AgentThread> children,
        IReadOnlyList<AgentAction> open, bool person, DateTimeOffset now)
    {
        if (!person) return ArchiveAppOnly;
        var matrix = Capabilities(c);
        if (matrix["archive"]?["supported"]?.GetValue<bool>() != true) return matrix["archive"]?["reason"]?.GetValue<string>();
        if (c.HealthState is not ("ok" or "unchecked")) return $"T3 can't be used now ({c.HealthState}). {c.HealthReason}".Trim();
        if (Stale(c, now)) return "Rhythm's view of T3 is out of date; controls wait for a fresh observation.";
        if (t.Archived) return "This session is archived in T3.";
        if (t.GoneAt is not null) return "T3 no longer lists this session.";
        // T3 refuses to organize or message a session above the sign-in's level, as it refuses every other control there.
        if (AboveSignIn(c, t.RuntimeMode)) return FullAccessSession;
        if (open.FirstOrDefault() is { } earlier) return $"An earlier {earlier.Verb} on this session is still {earlier.State}.";
        if (orchestrator) return "This is dispatch's orchestrator: set another on the engine's host first (rhythm dispatch orchestrator <thread>), then archive it.";
        if (h is { Reporters: > 0 } r)
            return r.Reporters == 1 ? "Another lead answers to this project lead: archive it first." : $"{r.Reporters} leads answer to this project lead: archive them first.";
        if (h is { Checks: > 0 }) return "A ticket it leads waits for your check under Needs you: answer it there, then archive it.";
        // A ticket it leads that this login may not change ends nothing: the status menu's own words for why.
        if (h?.Refusal is { } why) return $"It leads a ticket that can't be changed from the app: {why.TrimEnd('.')}.";
        if (Holding(c.Id, t.Thread)) return "It holds a question for you: answer it first (archiving would close it in T3).";
        if (children.Any(x => x.GoneAt is null && !x.Archived && Running.Contains(x.Status)))
            return "Its workers are still running: archive them, or stop them, first.";
        var running = Running.Contains(latest?.Status ?? t.Status) || Running.Contains(t.Status);
        if (running && t.Parent is not null) return "It is running, and T3 stops a delegated session only through the session that started it: archive it once it stops.";
        if (running && matrix["interrupt"]?["supported"]?.GetValue<bool>() != true)
            return $"It is running, and its turn can't be stopped from here: {matrix["interrupt"]?["reason"]?.GetValue<string>()}";
        return null;
    }

    // What archiving this session ends now, as kinds (turn, background, lead, claim) and in Rhythm's words for the page's ask;
    // none for a finished or idle session that holds nothing.
    (string[] Ends, string? Warning) ArchiveEnds(AgentThread t, AgentRun? latest, ArchiveHold? h)
    {
        var ends = new List<string>();
        var words = new List<string>();
        if (Running.Contains(latest?.Status ?? t.Status) || Running.Contains(t.Status))
        {
            ends.Add("turn");
            words.Add("It is in the middle of a turn: archiving stops it first.");
        }
        if (Waiting(t.Connection, t.Thread) is { Background: > 0 and var background })
        {
            ends.Add("background");
            words.Add(background == 1 ? "Its background task stops." : $"Its {background} background tasks stop.");
        }
        if (h is { Leads: > 0 } l)
        {
            ends.Add("lead");
            words.Add(l.Leads == 1
                ? "It leads a ticket: archiving withdraws its Good to go and ends its work (a worker's claim on it too), and it goes back to Ready. Dispatch starts no lead in its place: give it Good to go again to restart the work."
                : $"It leads {l.Leads} tickets: archiving withdraws their Good to go and ends their work (a worker's claim on them too), and they go back to Ready. Dispatch starts no lead in their place: give them Good to go again to restart the work.");
        }
        if (h is { Claims.Count: > 0 } held)
        {
            ends.Add("claim");
            words.Add(held.Claims.Count == 1
                ? $"It holds the claim on a ticket ({held.Claims[0].Label}): archiving ends it, and the ticket goes back to Ready."
                : $"It holds the claims on {held.Claims.Count} tickets ({string.Join(", ", held.Claims.Select(x => x.Label).Distinct())}): archiving ends them, and the tickets go back to Ready.");
        }
        return ([.. EndKinds.Where(ends.Contains)], words.Count == 0 ? null : string.Join(" ", words));
    }

    JsonObject ArchiveControl(Connection c, AgentThread t, AgentRun? latest, ArchiveHold? h, bool orchestrator, IReadOnlyList<AgentThread> children,
        IReadOnlyList<AgentAction> open, bool person, DateTimeOffset now)
    {
        var reason = ArchiveRefusal(c, t, latest, h, orchestrator, children, open, person, now);
        var (ends, warning) = ArchiveEnds(t, latest, h);
        return new JsonObject
        {
            ["ok"] = reason is null, ["reason"] = reason,
            ["ends"] = new JsonArray([.. ends.Select(e => (JsonNode)e)]), ["warning"] = warning,
        };
    }

    // Why Start fresh may not be used on this session now, or null: only the orchestrator and a lead (their brief is what it
    // sends), only between turns, and the steer's own checks.
    string? FreshRefusal(Connection c, AgentThread t, AgentRun? latest, bool dispatched, IReadOnlyList<AgentAction> open, bool person, DateTimeOffset now)
    {
        if (!person) return FreshAppOnly;
        if (!dispatched) return "Start fresh is for the orchestrator and a lead: it sends the brief dispatch gives them.";
        var matrix = Capabilities(c);
        if (matrix["fresh"]?["supported"]?.GetValue<bool>() != true) return matrix["fresh"]?["reason"]?.GetValue<string>();
        if (c.HealthState is not ("ok" or "unchecked")) return $"T3 can't be used now ({c.HealthState}). {c.HealthReason}".Trim();
        if (Stale(c, now)) return "Rhythm's view of T3 is out of date; controls wait for a fresh observation.";
        if (t.Archived) return "This session is archived in T3.";
        if (t.GoneAt is not null) return "T3 no longer lists this session.";
        // T3 refuses to organize or message a session above the sign-in's level, as it refuses every other control there.
        if (AboveSignIn(c, t.RuntimeMode)) return FullAccessSession;
        if (open.FirstOrDefault() is { } earlier) return $"An earlier {earlier.Verb} on this session is still {earlier.State}.";
        if (Holding(c.Id, t.Thread)) return "It holds a question for you: answer it first.";
        if (Running.Contains(latest?.Status ?? t.Status) || Running.Contains(t.Status) || t.ActiveRun is not null && latest?.Status is null)
            return "It is in the middle of a turn: Start fresh waits until the turn ends, never mid-turn. Interrupt it first if it must stop now.";
        if (Waiting(c.Id, t.Thread) is { Background: > 0 }) return "Its background tasks still run: Start fresh waits until they end.";
        return null;
    }

    JsonObject FreshControl(Connection c, AgentThread t, AgentRun? latest, bool dispatched, IReadOnlyList<AgentAction> open, bool person, DateTimeOffset now)
    {
        var reason = FreshRefusal(c, t, latest, dispatched, open, person, now);
        return new JsonObject { ["ok"] = reason is null, ["reason"] = reason };
    }

    async Task<bool> AppLogin(Guid principal, CancellationToken ct)
    {
        await using var who = agents.Source.CreateCommand("SELECT principal_has_role(@p,ARRAY['app'])");
        who.Parameters.AddWithValue("p", principal);
        return await who.ExecuteScalarAsync(ct) is true;
    }

    // A session as the write sees it now: its newest run, the actions open on it, its children and its hold.
    async Task<(AgentRun? Latest, IReadOnlyList<AgentAction> Open, IReadOnlyList<AgentThread> Children, ArchiveHold? Hold, bool Orchestrator, bool Lead)> Standing(
        Connection c, AgentThread t, IReadOnlySet<string>? readable, Guid principal, CancellationToken ct, Guid? except = null)
    {
        var runs = await agents.RunsOf(c.Id, [t.Thread], 1, ct);
        var latest = runs.FirstOrDefault(r => r.Run == t.LatestRun) ?? runs.FirstOrDefault();
        var open = (await agents.OpenOn(c.Id, t.Thread, null, ct)).Where(a => a.Id != except).ToArray();
        var children = (await agents.Threads([c.Id], FeedThreads, ct)).Where(x => x.Parent == t.Thread).ToArray();
        var hold = (await Holdings([c.Id], await agents.Claimed([c.Id], readable, ct), ct, principal)).GetValueOrDefault((c.Id, t.Thread));
        var settings = await new DispatchStore(agents.Source).Settings(c.Id, ct);
        return (latest, open, children, hold, settings?.Orchestrator == t.Thread, hold?.Lead is not null);
    }

    // An action's id made from a press's own request id and what it names, so a retry of the press makes the same ids.
    static Guid Derived(Guid request, string what) =>
        Guid.ParseExact(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{request:D}/{what}")))[..32], "N");

    async Task<AgentThread> SessionOf(Connection connection, string id, CancellationToken ct)
    {
        var thread = await agents.Thread(connection.Id, id, ct);
        if (thread is null || !(connection.Settings["projects"]?[thread.Project]?["collection"] is JsonValue))
            throw new DashboardWriteRefused("That session isn't one Rhythm observes in a mapped T3 project.");
        return thread;
    }

    AgentAction Recorded(Guid id, Connection connection, string verb, string target, string? run, string fingerprint, string? message, Guid principal,
        Guid dashboard, int version, string name) =>
        new(id, connection.Id, verb, target, run, null, fingerprint, message is null ? null : Hash(message.Trim()), SignIn(connection), dashboard, version, name,
            principal, AgentAction.Requested, null, null, null, 0, Now, null, null, null, null);

    static string Fingerprint(string verb, string target) =>
        Hash(JsonSerializer.Serialize(new { verb, target, run = (string?)null, message = (string?)null, title = (string?)null, work = (Guid?)null }));

    // ---- Archive ----

    async Task<JsonObject> Archive(Guid principal, Guid dashboard, int version, string name, Connection connection, JsonElement change,
        IReadOnlySet<string>? readable, CancellationToken ct)
    {
        if (!await AppLogin(principal, ct)) throw new DashboardWriteRefused(ArchiveAppOnly);
        var undo = change.TryGetProperty("undo", out var u) && (u.ValueKind == JsonValueKind.True ? true
            : throw new DashboardWriteRefused("undo is true, to bring back a session archived from here."));
        if (change.TryGetProperty("threads", out var many))
        {
            if (undo || change.TryGetProperty("thread", out _) || change.TryGetProperty("ends", out _))
                throw new DashboardWriteRefused("Archive all finished takes the sessions (threads) and a request id only.");
            return await ArchiveAll(principal, dashboard, version, name, connection, many, Request(change), readable, ct);
        }
        var thread = await SessionOf(connection, DashboardWriter.Text(change, "thread", 400) ?? throw new DashboardWriteRefused("thread names the session."), ct);
        var request = Request(change);
        var retry = change.TryGetProperty("retry", out var r) && r.ValueKind == JsonValueKind.True;
        var verb = undo ? "unarchive" : "archive";
        var fingerprint = Fingerprint(verb, thread.Thread);
        if (await agents.Action(request, ct) is { } existing)
        {
            if (existing.Connection != connection.Id || existing.Verb != verb || existing.Target != thread.Thread || existing.Fingerprint != fingerprint
                || existing.Principal != principal)
                throw new DashboardWriteRefused("That request id belongs to another action.");
            // The same action again: answered from its record. A retry of one whose answer was lost reads it back and never
            // sends it again (T3 takes no request id for it).
            if (!(retry && existing.State == AgentAction.Unknown)) return Answer(existing, Label(verb, thread, null));
            T3Session session;
            try { session = await Session(connection, ct); }
            catch (ConnectorRefused refused) { throw new DashboardWriteRefused(refused.Message); }
            return Answer(await Confirm(connection, session, existing, ct), Label(verb, thread, null));
        }
        var now = Now;
        var (latest, open, children, hold, orchestrator, _) = await Standing(connection, thread, readable, principal, ct);
        if (undo)
        {
            // Undo: only a session archived (T3 then lists it no more, so Rhythm has it gone) and nothing open on it.
            var matrix = Capabilities(connection);
            if (matrix["archive"]?["supported"]?.GetValue<bool>() != true) throw new DashboardWriteRefused(matrix["archive"]!["reason"]!.GetValue<string>());
            if (!thread.Archived && thread.GoneAt is null) throw new DashboardWriteRefused("This session isn't archived: there is nothing to undo.");
            if (open.FirstOrDefault() is { } earlier) throw new DashboardWriteRefused($"An earlier {earlier.Verb} on this session is still {earlier.State}.");
            var back = Recorded(request, connection, verb, thread.Thread, null, fingerprint, null, principal, dashboard, version, name);
            if (!await agents.Begin(back, ct)) return Answer((await agents.Action(request, ct))!, Label(verb, thread, null));
            return Answer(await Send(connection, (await agents.Action(request, ct))!, null, null, ct), Label(verb, thread, null));
        }
        if (ArchiveRefusal(connection, thread, latest, hold, orchestrator, children, open, true, now) is { } reason) throw new DashboardWriteRefused(reason);
        var (ends, warning) = ArchiveEnds(thread, latest, hold);
        // The page asks before it archives a session that holds work, and sends what it asked about: the same kinds as now.
        var asked = change.TryGetProperty("ends", out var e) ? e.ValueKind == JsonValueKind.Array && e.EnumerateArray().All(x => x.ValueKind == JsonValueKind.String)
            ? e.EnumerateArray().Select(x => x.GetString()!).Distinct().Order(StringComparer.Ordinal).ToArray()
            : throw new DashboardWriteRefused($"ends lists what archiving ends, as the page asked: {string.Join(", ", EndKinds)}.") : [];
        if (!asked.SequenceEqual(ends.Order(StringComparer.Ordinal)))
            throw new DashboardWriteRefused(ends.Length == 0
                ? "What archiving ends changed since this page read it: it holds nothing now. Reload, then archive it."
                : $"Archiving it ends work this page has not asked you about: {warning} Reload, then archive it.");
        // The running turn is stopped first, as Interrupt stops one, under an id of its own made from this request's.
        if (ends.Contains("turn") && !await StopFirst(principal, dashboard, version, name, connection, thread, latest, request, ct))
            throw new DashboardWriteRefused("Its turn did not stop, so nothing was archived and its work goes on. Try again in a moment, or interrupt it first.");
        // T3 as it is now, just before anything ends (as the model pool reads a thread before it moves one): a session busy in
        // a way T3 refuses an archive for is refused here, and nothing ends.
        if (await BusyForArchive(connection, thread.Thread, ct) is { } busy) throw new DashboardWriteRefused(busy);
        // The record and the end of its work, in one step.
        var action = Recorded(request, connection, verb, thread.Thread, null, fingerprint, null, principal, dashboard, version, name);
        JsonObject? ended;
        await using (var db = await agents.Source.OpenConnectionAsync(ct))
        await using (var tx = await db.BeginTransactionAsync(ct))
        {
            // What the session holds is read again under the T3's dispatch lock, after the interrupt: a claim taken meanwhile is
            // one more to end, and work the page did not ask about refuses the archive (its turn, stopped, stays stopped).
            await using (var lockIt = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended('rhythm-dispatch:'||@c::text,0))", db, tx))
            {
                lockIt.Parameters.AddWithValue("c", connection.Id);
                await lockIt.ExecuteNonQueryAsync(ct);
            }
            var held = (await Holdings([connection.Id], await agents.Claimed([connection.Id], readable, ct), ct, principal, db)).GetValueOrDefault((connection.Id, thread.Thread));
            var (still, words) = ArchiveEnds(await agents.Thread(connection.Id, thread.Thread, ct) ?? thread, null, held);
            if (!still.Where(k => k != "turn").Order(StringComparer.Ordinal).SequenceEqual(asked.Where(k => k != "turn")))
                throw new DashboardWriteRefused($"What archiving ends changed while it was being archived: {words ?? "it holds nothing now."} Nothing was archived. Reload, then archive it.");
            if (!await AgentStore.Begin(action, db, tx, ct)) return Answer((await agents.Action(request, ct))!, Label(verb, thread, null));
            ended = await EndWork(db, principal, connection, thread.Thread, held, ct);
            await tx.CommitAsync(ct);
        }
        var settled = await Send(connection, (await agents.Action(request, ct))!, null, null, ct);
        var answer = Answer(settled, Label(verb, thread, null));
        answer["ended"] = ended?.DeepClone();
        if (settled.State is AgentAction.Refused or AgentAction.Failed && Something(ended))
        {
            // Its work ended in the same step the archive was recorded, and T3 kept the session after all: said plainly.
            answer["summary"] = $"Its work was ended, and T3 kept the session: {(settled.Reason ?? settled.Code ?? "T3 refused it").TrimEnd('.')}.";
            answer["reason"] = null;
        }
        else if (EndedWords(ended) is { } said) answer["summary"] = $"{answer["summary"]} · {said}";
        return answer;
    }

    // Why T3 would refuse to archive the session now, read from T3 itself, or null: still running a turn, holding a question
    // for a person, or running delegated work (T3 refuses an archive while delegated tasks run).
    async Task<string?> BusyForArchive(Connection connection, string thread, CancellationToken ct)
    {
        ThreadNow? now;
        try { now = await ReadNow(connection, thread, ct); }
        catch (ConnectorRefused e) { return $"T3 can't be read now, so nothing was archived: {e.Message.TrimEnd('.')}."; }
        if (now is null) return "T3 no longer has this session, so nothing was archived.";
        if (now.ActiveRun is not null || now.Status is { } s && Running.Contains(s))
            return "T3 says it is still running a turn, so nothing was archived. Try again in a moment.";
        if (now.Pending > 0) return "T3 says it holds a question for a person: answer it first. Nothing was archived.";
        if (now.Tasks.Any(x => x.Kind == "subagent") || now.Blocked)
            return "T3 says its workers are still running: archive them, or stop them, first. Nothing was archived.";
        return null;
    }

    // Ends what a session holds, in the caller's transaction (agent_archive_end, migration 118), for every archive: a lead's
    // tickets and the lead, its claims, its usage-limit move. A refusal there is the person's, in its own words.
    static async Task<JsonObject?> EndWork(NpgsqlConnection db, Guid principal, Connection connection, string thread, ArchiveHold? held, CancellationToken ct)
    {
        var claims = held?.Claims ?? [];
        await using var end = new NpgsqlCommand("SELECT agent_archive_end(@p,@c,@t,@tickets,@labels,@why)::text", db);
        end.Parameters.AddWithValue("p", principal); end.Parameters.AddWithValue("c", connection.Id); end.Parameters.AddWithValue("t", thread);
        end.Parameters.Add(new("tickets", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = claims.Select(x => x.Ticket).ToArray() });
        end.Parameters.Add(new("labels", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = claims.Select(x => x.Label).ToArray() });
        end.Parameters.AddWithValue("why", ArchiveReason);
        try { return JsonNode.Parse((string)(await end.ExecuteScalarAsync(ct))!)?.AsObject(); }
        catch (PostgresException p) when (p.SqlState is "22023" or "42501") { throw new DashboardWriteRefused(p.MessageText.TrimEnd('.') + "."); }
    }

    // Whether an archive's end changed anything but the session.
    static bool Something(JsonObject? ended) =>
        ended is not null && new[] { "leads", "withdrawn", "claims", "ready", "moves" }.Any(k => (int?)ended[k] > 0);

    // What the archive ended, in Rhythm's words, or null when it ended nothing but the session.
    static string? EndedWords(JsonObject? ended)
    {
        if (ended is null) return null;
        var said = new List<string>();
        if ((int?)ended["withdrawn"] is int w and > 0) said.Add(w == 1 ? "its ticket's Good to go withdrawn" : $"{w} tickets' Good to go withdrawn");
        if ((int?)ended["claims"] is int c and > 0) said.Add(c == 1 ? "a claim ended" : $"{c} claims ended");
        if ((int?)ended["ready"] is int n and > 0) said.Add(n == 1 ? "a ticket back in Ready" : $"{n} tickets back in Ready");
        if ((int?)ended["leads"] is int l and > 0) said.Add("it leads nothing now");
        return said.Count == 0 ? null : string.Join(", ", said);
    }

    // Interrupts the turn a session runs before it is archived, as a person's Interrupt does: recorded, sent once, read back
    // within seconds. True once nothing runs (interrupted, or it had ended).
    async Task<bool> StopFirst(Guid principal, Guid dashboard, int version, string name, Connection connection, AgentThread thread, AgentRun? latest,
        Guid request, CancellationToken ct)
    {
        var id = Derived(request, "interrupt");
        var run = Executing(thread, latest);
        var action = await agents.Action(id, ct);
        if (action is null)
        {
            var stop = Recorded(id, connection, "interrupt", thread.Thread, run,
                Hash(JsonSerializer.Serialize(new { verb = "interrupt", target = thread.Thread, run, message = (string?)null, title = (string?)null, work = (Guid?)null })),
                null, principal, dashboard, version, name);
            if (await agents.Begin(stop, ct)) action = await Send(connection, (await agents.Action(id, ct))!, null, null, ct);
            else action = await agents.Action(id, ct);
        }
        return action is { State: AgentAction.Confirmed } || action is { State: AgentAction.Refused, Code: "run_ended" or "no_active_run" };
    }

    // Every finished session the page lists, at most MaxArchiveAll: each one that is still finished and holds nothing is
    // archived under its own id; the others are left, and counted.
    async Task<JsonObject> ArchiveAll(Guid principal, Guid dashboard, int version, string name, Connection connection, JsonElement many, Guid request,
        IReadOnlySet<string>? readable, CancellationToken ct)
    {
        if (many.ValueKind != JsonValueKind.Array || many.GetArrayLength() is 0 || many.GetArrayLength() > MaxArchiveAll
            || many.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String || x.GetString() is not { Length: > 0 and <= 400 }))
            throw new DashboardWriteRefused($"threads names the finished sessions to archive, 1 to {MaxArchiveAll} of them.");
        var named = many.EnumerateArray().Select(x => x.GetString()!).Distinct(StringComparer.Ordinal).ToArray();
        var archived = 0;
        var left = new List<string>();
        foreach (var id in named)
        {
            var thread = await agents.Thread(connection.Id, id, ct);
            if (thread is null || !(connection.Settings["projects"]?[thread.Project]?["collection"] is JsonValue)) { left.Add(id); continue; }
            var each = Derived(request, thread.Thread);
            var fingerprint = Fingerprint("archive", thread.Thread);
            if (await agents.Action(each, ct) is { } done)
            {
                if (done.State == AgentAction.Confirmed) archived++; else left.Add(id);
                continue;
            }
            var (latest, open, children, hold, orchestrator, _) = await Standing(connection, thread, readable, principal, ct);
            var (ends, _) = ArchiveEnds(thread, latest, hold);
            // Finished: stopped (not failed: that is stuck, for a person to look at), holding nothing an archive would end.
            if (ends.Length > 0 || thread.Status == "failed" || ArchiveRefusal(connection, thread, latest, hold, orchestrator, children, open, true, Now) is not null)
            { left.Add(id); continue; }
            var action = Recorded(each, connection, "archive", thread.Thread, null, fingerprint, null, principal, dashboard, version, name);
            await using (var db = await agents.Source.OpenConnectionAsync(ct))
            await using (var tx = await db.BeginTransactionAsync(ct))
            {
                if (!await AgentStore.Begin(action, db, tx, ct)) { left.Add(id); continue; }
                // As for one archive: an open lead with nothing open left is closed with it, so dispatch hands it nothing
                // more, and a usage-limit move of it ends.
                try { await EndWork(db, principal, connection, thread.Thread, null, ct); }
                catch (DashboardWriteRefused) { left.Add(id); continue; }
                await tx.CommitAsync(ct);
            }
            if ((await Send(connection, (await agents.Action(each, ct))!, null, null, ct)).State == AgentAction.Confirmed) archived++;
            else left.Add(id);
        }
        var summary = archived == 0 ? "No session was archived: none of them is finished now." : archived == 1 ? "Archived 1 finished session." : $"Archived {archived} finished sessions.";
        if (archived > 0 && left.Count > 0) summary += $" {left.Count} {(left.Count == 1 ? "was" : "were")} left: not finished now, or T3 did not archive {(left.Count == 1 ? "it" : "them")}.";
        return new JsonObject
        {
            ["id"] = request.ToString("D"), ["verb"] = "archive", ["state"] = archived > 0 ? AgentAction.Confirmed : AgentAction.Refused,
            ["code"] = archived > 0 ? null : "none_finished", ["reason"] = archived > 0 ? null : summary, ["archived"] = archived,
            ["left"] = new JsonArray([.. left.Select(x => (JsonNode)x)]), ["summary"] = summary, ["at"] = Instant(Now),
        };
    }

    // T3's own refusal of an organize call, in its words (read here, never kept): true when the state asked for holds (the
    // thread is archived already, or is not archived), false when it refuses an archive while delegated tasks run, else null.
    static bool? Organized(string verb, RuntimeCallFailed e) =>
        e.Said is not { } said ? null
        : verb == "archive" && said.Contains("is already archived", StringComparison.Ordinal) ? true
        : verb == "unarchive" && said.Contains("is not archived", StringComparison.Ordinal) ? true
        : verb == "archive" && said.Contains("running delegated tasks", StringComparison.Ordinal) ? false
        : null;

    Task Archived(Guid connection, string thread, bool archived, CancellationToken ct) => agents.Archived(connection, thread, archived, ct);

    // ---- Start fresh ----

    async Task<JsonObject> Fresh(Guid principal, Guid dashboard, int version, string name, Connection connection, JsonElement change,
        IReadOnlySet<string>? readable, CancellationToken ct)
    {
        if (!await AppLogin(principal, ct)) throw new DashboardWriteRefused(FreshAppOnly);
        var thread = await SessionOf(connection, DashboardWriter.Text(change, "thread", 400) ?? throw new DashboardWriteRefused("thread names the session."), ct);
        var request = Request(change);
        var retry = change.TryGetProperty("retry", out var r) && r.ValueKind == JsonValueKind.True;
        // The brief is the engine's, made when it is sent: the action's fingerprint names the thread alone, and its message's
        // fingerprint is what a lost answer is read back by.
        var fingerprint = Fingerprint("fresh", thread.Thread);
        var existing = await agents.Action(request, ct);
        if (existing is not null)
        {
            if (existing.Connection != connection.Id || existing.Verb != "fresh" || existing.Target != thread.Thread || existing.Fingerprint != fingerprint
                || existing.Principal != principal)
                throw new DashboardWriteRefused("That request id belongs to another action.");
            if (!(retry && existing.State == AgentAction.Unknown)) return Answer(existing, Label("fresh", thread, null));
            // A retry under the sign-in it was sent with: T3 answers the first outcome and applies nothing twice.
            if (existing.SignIn != SignIn(connection))
                throw new DashboardWriteRefused("Rhythm signed in to T3 again since this was sent, and T3 matches a retried request only within the sign-in "
                    + "it was sent under, so a retry could do it twice. It stays unknown until the session shows it.");
        }
        var now = Now;
        var (latest, open, _, _, orchestrator, lead) = await Standing(connection, thread, readable, principal, ct, except: existing?.Id);
        if (existing is null && FreshRefusal(connection, thread, latest, orchestrator || lead, open, true, now) is { } reason) throw new DashboardWriteRefused(reason);
        var brief = await new Dispatcher(new DispatchStore(agents.Source), this, store, new Principals(agents.Source), time).FreshBrief(connection, thread.Thread, ct)
            ?? throw new DashboardWriteRefused("Start fresh is for the orchestrator and a lead: it sends the brief dispatch gives them.");
        // A retry sends the message recorded with the first attempt, never another: the brief made now must be that one (its
        // fingerprint), or the retry is refused and the first stays unknown until the session shows it.
        if (existing is not null && existing.MessageFingerprint != Hash(brief.Trim()))
            throw new DashboardWriteRefused("Its brief has changed since this was sent, so a retry could send another one. It stays unknown until the session "
                + "shows it; once it does, Start fresh again.");
        if (existing is null)
        {
            var action = Recorded(request, connection, "fresh", thread.Thread, null, fingerprint, brief, principal, dashboard, version, name);
            if (!await agents.Begin(action, ct)) return Answer((await agents.Action(request, ct))!, Label("fresh", thread, null));
        }
        return Answer(await Send(connection, (await agents.Action(request, ct))!, brief, null, ct), Label("fresh", thread, null));
    }
}
