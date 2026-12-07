using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Knowledge.Connectors;

// Moves (docs/dev/model-pool.md): a followed thread (a worker of an open lane, a running lead, the orchestrator)
// continues in its own thread, never in a replacement. Only while dispatch is on; each pass:
//
// 1. Stops: the newest run of each followed thread that failed is read once. A usage limit is recorded for the instance and
//    model it ran on (until T3's notice, the thread's snooze, the failure's words, or a guess; a reset already past is
//    usage back), and the thread waits to move.
// 2. Switched by hand outside Rhythm: a thread whose observed model differs from what Rhythm last set is recorded as the
//    owner's choice; it stays until the thread next runs out, unless its project requires a target it is not on (a
//    worker's inherited require pin, a lead's require lead pin): then it is aligned between turns, its move waiting with
//    why while the thread is busy, and its wakes held until it runs there (T3Runtime.CheckWorkerTarget).
// 3. A limit learned on one thread applies to the others: an idle thread on a limited target is moved before its next turn,
//    with no message (not one the owner switched there since the limit was seen).
// 4. The orchestrator is aligned to the pool's orchestrator pin, once per pool save.
// 5. Moving back: an idle thread off its first target moves up as soon as a better target has usage (a thread on the
//    reserve first, at most BackPerPass a pass); never onto a target whose last limit was a guess no run has tested since.
//    Steps 3 to 5 need a saved pool: with the pool built from what T3 lists, only a stopped thread is moved. With account
//    routing saved, steps 2 to 5 also need a role row: a worker none matches (NoRoleRow) is not moved between turns.
// 6. One move per thread is processed: picked from the pool for the thread's role and pin, its model set with
//    t3_thread_configure, and, after a stop, one continuation recorded before it is sent. A stop's pick reads the role's row
//    as saved now, not as the pass read it; setting the model and sending check it again, and a target the row (or a limit)
//    no longer allows then is picked again at the next pass, with no attempt counted. A thread that holds a question for a
//    person is never moved (T3 ends the question when the provider session is released), nor one moving to another
//    instance while it has background tasks: a worker's lead is told at once which tasks hold it, once a move, and Rhythm
//    never stops one itself. A newer run that stopped on a usage limit too keeps the move, which then follows that run.
public sealed partial class Dispatcher
{
    public const int MoveAttempts = 5, BackPerPass = 10;
    public static readonly TimeSpan MoveFirstWait = TimeSpan.FromMinutes(15), MoveLongestWait = TimeSpan.FromHours(4), MoveUnconfirmed = TimeSpan.FromMinutes(30),
        OwnInstanceGrace = TimeSpan.FromMinutes(10), BusyWait = TimeSpan.FromMinutes(5), TaskWait = TimeSpan.FromMinutes(1);

    ModelStore? modelStore;
    public ModelStore Models => modelStore ??= new ModelStore(store.Source);

    static TimeSpan MoveBackoff(int attempts) =>
        TimeSpan.FromTicks(Math.Min(MoveLongestWait.Ticks, MoveFirstWait.Ticks * (1L << Math.Clamp(attempts - 1, 0, 10))));

    sealed record Followed(string Thread, string Role, Guid? Project);

    async Task<int> Moves(Guid principal, Connection connection, List<string> notes, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var (all, offer) = await Models.Pool(runtime, connection, ct);
        var followed = (await Models.Followed(connection.Id, ct)).Select(f => new Followed(f.Thread, f.Role, f.Project)).ToArray();
        var open = (await Models.Moves(connection.Id, true, 500, ct)).Select(m => m.Thread).ToHashSet(StringComparer.Ordinal);

        // A worker followed for the first time off the first target of its order (its pin's: its tickets', else its
        // project's worker pin): recorded as launched there, so it moves back once that target has usage again (Rhythm did
        // not launch it; its lead delegated it).
        var workerRules = new Dictionary<string, ModelStore.WorkerRules>();
        foreach (var f in followed.Where(f => f.Role == "worker" && !open.Contains(f.Thread)))
        {
            var rules = workerRules[f.Thread] = await Models.WorkerPins(connection.Id, f.Thread, ct);
            if (await runtime.Agents.Thread(connection.Id, f.Thread, ct) is not
                { WorkerLaunchChecked: false, GoneAt: null, FirstProvider: { } wi, FirstModel: { } wm, Provider: not null, Model: not null } seen) continue;
            if (seen.Provider == wi && seen.Model == wm && (await Models.Moves(connection.Id, false, 1, ct, f.Thread)).Count == 0)
            {
                try { await LaunchMove(connection, f.Thread, "worker", all.Routing is null ? rules.Effective() : null, wi, wm, null, ct); }
                catch (ConnectorRefused e) { notes.Add($"move {f.Thread}: {e.Message}"); continue; }
            }
            await Models.CheckedLaunch(connection.Id, f.Thread, ct);
        }

        // 1. Stops.
        foreach (var f in followed.Where(f => !open.Contains(f.Thread)))
            try { if (await Stop(principal, connection, all, f, now, notes, ct)) open.Add(f.Thread); }
            catch (ConnectorRefused e) { notes.Add($"move {f.Thread}: {e.Message}"); }

        // 2-5. Threads between turns, with nothing in flight. The idle moves (3 to 5) need a saved pool: one built from what T3
        // lists is nobody's choice, so it moves no thread that did not stop.
        await Models.RecoverLimits(connection.Id, ct);
        var limits = await Models.Limits(connection.Id, ct);
        // A target whose last limit was a guess is not proven to have usage: idle threads are not moved back onto it until a
        // launch or a stopped thread's move has run there since.
        var untested = new List<ModelLimit>();
        if (!all.Auto)
            foreach (var l in (await Models.Limits(connection.Id, ct, all: true)).Where(l => l.UntilFrom == "guess" && l.Until <= now))
                if (!await Models.Proven(connection.Id, l.Instance, l.Model, l.Until, ct)) untested.Add(l with { Until = now.AddYears(1) });
        var idleLimits = untested.Count == 0 ? limits : [.. limits, .. untested];
        var backs = new List<(Followed F, PoolPick Pick, ModelMove Oldest, bool OnReserve)>();
        foreach (var f in followed.Where(f => !open.Contains(f.Thread)))
        {
            var observed = await runtime.Agents.Thread(connection.Id, f.Thread, ct);
            if (observed is null || observed.GoneAt is not null || observed.Archived) continue;
            var (pool, scopedRole) = await Models.ForThread(all, offer, connection.Id, f.Thread, ct);
            if (NoRoleRow(all, scopedRole)) continue;
            var history = await Models.Moves(connection.Id, false, 50, ct, f.Thread);
            // A required target holds for a worker that inherits its project's require pin and for a lead whose project
            // requires its lead target: the owner's newer rule wins over a switch by hand made before or since.
            workerRules.TryGetValue(f.Thread, out var rules);
            Pin? leadPin = null;
            if (f.Role == "lead")
                try { leadPin = await PinOf(pool, connection.Id, f, ct); }
                catch (ConnectorRefused e) { notes.Add($"move {f.Thread}: {e.Message}"); continue; }
            var enforce = pool.Bounded || rules is { InheritsRequire: true } || leadPin is { Require: true };
            var switched = await Outside(connection, f, observed, history, ct);
            if (switched && !enforce) continue;
            if (f.Role == "orchestrator" && all.LegacySettings && all.Orchestrator is null && pool.Targets.Any(t => t.Instance == observed.Provider)) continue;
            if (pool.Auto && (!enforce || pool.Targets.Any(t => t.Instance == observed.Provider)
                && rules is not { InheritsRequire: true } && leadPin is not { Require: true })) continue;
            var busy = await Busy(connection, observed, now, ct);
            if (busy is not null && (!enforce || f.Role == "orchestrator" && all.LegacySettings
                && !pool.FixedEffort && pool.Targets.Any(t => t.Instance == observed.Provider))) continue;
            Pin? pin;
            try { pin = pool.Bounded && rules?.Pins.Count > 1 ? null : f.Role == "lead" ? leadPin : rules is null ? await PinOf(pool, connection.Id, f, ct) : rules.Effective(); }
            catch (ConnectorRefused e) { notes.Add($"move {f.Thread}: {e.Message}"); continue; }
            var role = PickRole(f.Role);
            var (order, _) = ModelPool.Order(pool, pin);
            var rank = ModelPool.Rank(order, observed.Provider, observed.Model);
            if (pool.FixedEffort && rank < order.Count && !AccountRouting.Configured(order[rank],offer,await runtime.ReadModelSelection(connection,f.Thread,ct)))
                rank = order.Count;
            if (enforce && rank == order.Count)
            {
                // A hand switch, a changed rule or a fallback from before the upgrade may leave a worker or a lead outside
                // its required order. Align it between turns; a busy thread's move waits and says why. While its target is
                // unavailable the send path holds its wakes.
                var required = ModelPool.Pick(pool, offer, limits, role, pin, now);
                if (required.Target is null && pool.Bounded && leadPin is not { Require: true } && rules is not { InheritsRequire: true })
                    await Models.AddMove(connection.Id, f.Thread, f.Role, "pin",
                        (observed.Provider, observed.Model, null), (null, null, null, null), null, ModelMove.Waiting,
                        MoveKey("pin", connection.Id, f.Thread, pool.Revision, observed.Provider ?? "", observed.Model ?? ""), ct,
                        reason: required.Reason);
                if (required.Target is { } target && observed.Provider is not null && observed.Model is not null)
                    await Models.AddMove(connection.Id, f.Thread, f.Role, "pin",
                        (observed.Provider, observed.Model, ModelPool.TargetOf(all, observed.Provider, observed.Model)?.Name),
                        (target.Instance, target.Model, target.Effort, target.Name), null, ModelMove.Waiting,
                        MoveKey("pin", connection.Id, f.Thread, target.Name, observed.ObservedAt.UtcTicks.ToString()), ct,
                        reason: busy is null ? null : PendingRequired(target.Name, busy));
                continue;
            }
            if (busy is not null || switched || pool.Auto) continue;
            // A limit learned elsewhere on the target it runs on: moved before its next turn, unless the owner put it there by
            // hand since the limit was seen (it stays until it next runs out).
            if (observed.Provider is { } instance && observed.Model is { } model && ModelPool.LimitOn(limits, instance, model, now) is { } limit)
            {
                var hand = history.Where(m => m.Why is "owner" or "outside" && m.State == ModelMove.Done).MaxBy(m => m.UpdatedAt);
                if (hand is null || hand.UpdatedAt <= limit.ObservedAt)
                {
                    var key = await RetryKey(MoveKey("learned", connection.Id, f.Thread, T3Runtime.Instant(limit.Until)!), ct);
                    if (key is not null && await Models.AddMove(connection.Id, f.Thread, f.Role, "learned", (instance, model, ModelPool.TargetOf(pool, instance, model)?.Name),
                        (null, null, null, null), null, ModelMove.Waiting, key, ct) is not null)
                        open.Add(f.Thread);
                }
                continue;
            }
            var away = history.Where(m => m.Away).ToArray();
            if (rank == 0)
            {
                if (away.Length > 0) await Models.Return(connection.Id, f.Thread, ct);
                continue;
            }
            var pick = ModelPool.Pick(pool, offer, idleLimits, role, pin, now);
            if (away.Length > 0)
            {
                if (pick.Target is not null && pick.Rank < rank)
                    backs.Add((f, pick, away.MinBy(m => m.CreatedAt)!, ModelPool.TargetOf(pool, observed.Provider, observed.Model)?.Reserve == true));
                continue;
            }
            // The orchestrator's pin, when the pool names one: aligned once per pool save, unless the owner chose its model since
            // its last stop.
            if ((f.Role == "orchestrator" && (all.Orchestrator is not null || pool.Bounded) || pool.Bounded
                && (pick.Target?.Instance != observed.Provider || AccountRouting.Row(pool, f.Project, role)["mode"]?.ToString() == "prefer"))
                && pick.Target is not null && pick.Rank < rank && !ChosenByHand(history))
            {
                var key = await RetryKey(MoveKey("pin", connection.Id, f.Thread, pool.Revision), ct);
                if (key is not null && await Models.AddMove(connection.Id, f.Thread, f.Role, "pin",
                    (observed.Provider, observed.Model, ModelPool.TargetOf(pool, observed.Provider, observed.Model)?.Name),
                    (pick.Target.Instance, pick.Target.Model, pick.Target.Effort, pick.Target.Name), null, ModelMove.Waiting, key, ct) is not null)
                    open.Add(f.Thread);
            }
        }
        // Moving back: a thread on the reserve first, then the longest away; a few a pass.
        foreach (var (f, pick, oldest, _) in backs.OrderByDescending(b => b.OnReserve).ThenBy(b => b.Oldest.CreatedAt).Take(BackPerPass))
        {
            var observed = await runtime.Agents.Thread(connection.Id, f.Thread, ct);
            var key = await RetryKey(MoveKey("back", connection.Id, f.Thread, oldest.Id.ToString("N"), pick.Target!.Name), ct);
            if (key is not null && await Models.AddMove(connection.Id, f.Thread, f.Role, "back",
                (observed?.Provider, observed?.Model, ModelPool.TargetOf(all, observed?.Provider, observed?.Model)?.Name),
                (pick.Target.Instance, pick.Target.Model, pick.Target.Effort, pick.Target.Name), null, ModelMove.Waiting, key, ct) is not null)
                open.Add(f.Thread);
        }

        // 6. One move per thread.
        var moved = 0;
        limits = await Models.Limits(connection.Id, ct);
        var due = time.GetUtcNow();
        foreach (var m in (await Models.Moves(connection.Id, true, 500, ct)).Where(m => m.State == ModelMove.Sent || m.NextAt <= due).OrderBy(m => m.CreatedAt))
        {
            await using var held = await store.WakeLock(connection.Id, m.Thread, ct);
            if (held is null) continue;
            try
            {
                var f = followed.FirstOrDefault(x => x.Thread == m.Thread);
                var (pool, scopedRole) = await Models.ForThread(all, offer, connection.Id, m.Thread, ct);
                // A move between turns queued while the thread still had its row is not made from the whole pool.
                if (m.Why is not ("limit" or "owner") && NoRoleRow(all, scopedRole))
                {
                    await Models.MoveTo(m.Id, ModelMove.Superseded, ct, reason: NoRoleRowReason);
                    continue;
                }
                if (await Process(principal, connection, pool, offer, limits, m, f, now, ct, idleLimits)) moved++;
            }
            catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException or FormatException or System.Text.Json.JsonException or ConnectorRefused)
            {
                if (m.Why == "limit") await Models.MoveTo(m.Id, ModelMove.Waiting, ct, nextAt: now + MoveFirstWait, reason: e.Message);
                else await Models.MoveTo(m.Id, ModelMove.Superseded, ct, reason: e.Message);
                notes.Add($"move {m.Thread}: {e.Message}");
            }
        }
        return moved;
    }

    static string PickRole(string role) => role switch { "orchestrator" => "orchestrator", "lead" => "lead", _ => "worker" };

    // A followed thread none of its role's rows match while account routing is saved (ModelStore.ForThread gives it the
    // whole pool and no role). Leads and the orchestrator are followed by the rows that give them their role, so only a
    // worker can be one: followed by its lead's assignment (dispatch_bound_work holds while the lead runs, whatever the
    // ticket's state) or by an open lane, while none of its tickets is in Ready, Active or Review under an open lead (its
    // ticket is Done, say). It has no open work, so it is not moved between turns: its idle moves would pick from every
    // account of the pool, which its project's Workers row rules out. A move between turns already queued for it is
    // superseded. Its stop is read as before, and set aside before any pick once its work is handed over (StaleMove); an
    // owner's own move goes ahead as the owner chose. A new ticket gives it a row again, and its moves follow that row.
    internal const string NoRoleRowReason = "No role row matches it now (none of its tickets is open under an open lead): it is not moved between turns.";

    static bool NoRoleRow(Pool all, string? scopedRole) => all.Routing is not null && scopedRole is null;

    // The pin a followed thread's work carries: the orchestrator's from the pool, a lead's from its project's rule, a
    // worker's from its tickets (each ticket's own pin, else its project's worker pin). A worker started on its pin's
    // first target is never recorded as launched off it, nor moved back from it.
    async Task<Pin?> PinOf(Pool pool, Guid connection, Followed f, CancellationToken ct)
    {
        switch (f.Role)
        {
            case "orchestrator": return Pin.Parse(pool.Orchestrator, bare: true);
            case "lead": return f.Project is { } project ? await Models.LeadPin(project, ct) : null;
            default:
                var worker = await Models.WorkerPins(connection,f.Thread,ct);
                return pool.Bounded && worker.Pins.Count > 1 ? null : worker.Effective();
        }
    }

    // Whether the owner chose this thread's model by hand since it last stopped (an owner's or an outside move newer than its
    // newest stop): the orchestrator's alignment leaves it alone. A record marked ignored was no choice.
    internal static bool ChosenByHand(IReadOnlyList<ModelMove> history)
    {
        var hand = history.Where(m => m.Why is "owner" or "outside" && m.State != ModelMove.Ignored).MaxBy(m => m.CreatedAt);
        var stop = history.Where(m => m.Why == "limit" && m.State != ModelMove.Ignored).MaxBy(m => m.CreatedAt);
        return hand is not null && (stop is null || hand.CreatedAt > stop.CreatedAt);
    }

    // A key that may be tried again: when the move it named was superseded (a run started first), the next try gets a key of
    // its own; when it is in flight or done, null.
    async Task<string?> RetryKey(string key, CancellationToken ct)
    {
        for (var n = 0; n < 20; n++)
        {
            var tried = n == 0 ? key : key.Length <= 190 ? $"{key}:{n}" : Hashed("retry", $"{key}:{n}");
            var state = await Models.StateOf(tried, ct);
            if (state is null) return tried;
            if (state != ModelMove.Superseded) return null;
        }
        return null;
    }

    // Why a thread is not between turns now, or null: its last observation is fresh, it runs nothing, holds no request for a
    // person and no background task, and Rhythm may act on it.
    async Task<string?> Busy(Connection connection, AgentThread observed, DateTimeOffset now, CancellationToken ct)
    {
        if (observed.ObservedAt < now - T3Runtime.StaleAfter) return "Rhythm's view of the thread is out of date.";
        if (Running.Contains(observed.Status) || observed.ActiveRun is not null) return "It runs a turn.";
        if (runtime.Holding(connection.Id, observed.Thread)) return "It holds a question for a person: answer it first.";
        if (runtime.Waiting(connection.Id, observed.Thread) is { } w && (w.Background > 0 || w.Blocked)) return "It waits on background work.";
        return await runtime.SteerBlocked(connection, observed.Thread, ct);
    }

    // The same, read from T3 right before the model is set.
    static string? BusyNow(T3Runtime.ThreadNow now) =>
        now.ActiveRun is not null || now.Status is { } s && Running.Contains(s) ? "It runs a turn."
        : now.Pending > 0 ? "It holds a question for a person: answer it first."
        : now.Background > 0 || now.Blocked ? "It waits on background work." : null;

    // 1. The newest run of a followed thread failed: read once, recorded as a usage limit (and a move that waits) or as no
    // usage limit (ignored). Answers whether a move now waits.
    async Task<bool> Stop(Guid principal, Connection connection, Pool pool, Followed f, DateTimeOffset now, List<string> notes, CancellationToken ct)
    {
        if (await store.Session(connection.Id, f.Thread, ct) is not { Run: { } run, RunStatus: "failed" } session || session.Gone) return false;
        var key = MoveKey("limit", connection.Id, run);
        if (await Models.StopSeen(connection.Id, run, key, ct)) return false;
        var stop = await runtime.RunFailure(connection, f.Thread, run, ct);
        if (stop.Limited is null) return false;
        var instance = session.RunProvider ?? session.Provider;
        var model = session.RunModel ?? session.Model;
        var from = ModelPool.TargetOf(pool, instance, model)?.Name;
        if (stop.Limited == false || instance is null || model is null)
        {
            await Models.AddMove(connection.Id, f.Thread, f.Role, "limit", (instance, model, from), (null, null, null, null), run, ModelMove.Ignored, key, ct,
                reason: stop.Limited == false ? "The failed run's terminal activity reports another error." : "T3 did not say which model the run used.");
            return false;
        }
        var back = await RecordLimit(connection, f.Thread, run, instance, model, stop, now, ct);
        var id = await Models.AddMove(connection.Id, f.Thread, f.Role, "limit", (instance, model, from), (null, null, null, null), run, ModelMove.Waiting, key, ct,
            reason: back ? $"Stopped on a usage limit on {from ?? model} whose reset has passed." : $"Stopped on a usage limit on {from ?? model}.");
        _ = notes;
        // Its lead is told (a lead's own stop is not told to itself): a notice on each approval the worker's lanes carry.
        if (f.Role == "worker")
            foreach (var (ticket, lead, revision) in await store.Carried("worker", f.Thread, connection.Id, ct))
                await store.Notice(connection.Id, "limited", ticket, "lead", lead, revision,
                    $"Its worker stopped on a usage limit on {from ?? model}; Rhythm moves it to another model and continues it in place.",
                    $"limited:{ticket:N}:{Hashed("r", $"{connection.Id:N}:{run}")}", ct);
        return id is not null;
    }

    // A usage limit a run stopped on, recorded for the instance and model it ran on. The reset: T3's notice, else the thread's
    // snooze, else the failure's words, else a guess that doubles each time. Answers true when the reset is already past (the
    // engine was down over it): usage is back, no limit is recorded and the thread is continued where it is.
    async Task<bool> RecordLimit(Connection connection, string thread, string run, string instance, string model, T3Runtime.RunStop stop,
        DateTimeOffset now, CancellationToken ct)
    {
        DateTimeOffset until; string source; var guesses = 0;
        if (stop.NoticeReset is { } notice) (until, source) = (notice, "notice");
        else if (runtime.Snoozed(connection.Id, thread) is { } snoozed && snoozed > now) (until, source) = (snoozed, "snooze");
        else if (stop.WordsReset is { } words) (until, source) = (words, "words");
        else { (until, guesses) = ModelPool.Guess(await Models.LimitOf(connection.Id, instance, model, ct), now); source = "guess"; }
        if (until <= now) return true;
        await Models.Limit(connection.Id, instance, model, stop.Window, until, source, guesses, thread, run, "observed", null, ct);
        return false;
    }

    // 2. A thread whose model was switched in T3 itself since Rhythm last set it: the owner's choice, kept until it next runs
    // out. Compared only with an observation newer than Rhythm's own last change. That change is the move made last
    // (ModelMove.SetAt): a thread's return touches the older moves that took it away, and one of those read as the last
    // change would make Rhythm's own move back look like a switch by hand.
    async Task<bool> Outside(Connection connection, Followed f, AgentThread observed, IReadOnlyList<ModelMove> history, CancellationToken ct)
    {
        if (observed.Provider is null || observed.Model is null) return false;
        var last = history.Where(m => m.State == ModelMove.Done && m.ToInstance is not null).MaxBy(m => m.SetAt);
        (string? Instance, string? Model) set = last is not null ? (last.ToInstance, last.ToModel)
            : f.Role == "worker" ? (observed.FirstProvider, observed.FirstModel) : await Models.Launched(connection.Id, f.Thread, ct);
        if (set.Instance is null || set.Model is null) return false;
        if (last is not null && observed.ObservedAt <= last.SetAt) return false;
        if (set.Instance == observed.Provider && set.Model == observed.Model) return false;
        await Models.AddMove(connection.Id, f.Thread, f.Role, "outside", (set.Instance, set.Model, null), (observed.Provider, observed.Model, null, null), null,
            ModelMove.Done, MoveKey("outside", connection.Id, f.Thread, last?.Id.ToString("N") ?? "first", observed.Provider, observed.Model), ct,
            reason: "Switched by hand in T3.");
        return true;
    }

    // 6. One move in flight, under its thread's lock. Answers whether a stopped thread was continued (a move between turns
    // sends nothing, so it counts none).
    async Task<bool> Process(Guid principal, Connection connection, Pool pool, ModelOffer offer, IReadOnlyList<ModelLimit> limits, ModelMove m, Followed? f,
        DateTimeOffset now, CancellationToken ct, IReadOnlyList<ModelLimit>? idleLimits = null)
    {
        if (f is null || f.Role != m.Role)
        {
            await Models.MoveTo(m.Id, ModelMove.Superseded, ct, reason: "It no longer works for Rhythm in that role.");
            return false;
        }
        var session = await store.Session(connection.Id, m.Thread, ct);
        if (session is null || session.Gone)
        {
            await GiveUpMove(principal, connection, m, f, "T3 no longer lists the thread.", ct);
            return false;
        }
        if (m.Why == "limit") return await ProcessStop(principal, connection, pool, offer, limits, m, f, session, now, ct);
        if (m.Why == "owner") return await ProcessOwner(connection, pool, offer, m, now, ct);

        // A move between turns (learned, back, pin): its model set, no message; never onto an untested guess. A move to a
        // worker's or a lead's required target waits while the thread is busy, saying why, and goes ahead between turns.
        var pin = await PinOf(pool, connection.Id, f, ct);
        var (order, _) = ModelPool.Order(pool, pin);
        var currentRank = ModelPool.Rank(order,session.Provider,session.Model);
        if (pool.FixedEffort && currentRank < order.Count && !AccountRouting.Configured(order[currentRank],offer,await runtime.ReadModelSelection(connection,m.Thread,ct)))
            currentRank = order.Count;
        var required = m.Why == "pin" && (pool.Bounded ? currentRank == order.Count : f.Role is "worker" or "lead");
        if (required && !pool.Bounded && (pin is not { Require: true } || ModelPool.Rank(order, session.Provider, session.Model) < order.Count))
        {
            await Models.MoveTo(m.Id, ModelMove.Superseded, ct, reason: $"The {f.Role} no longer needs alignment to a required target.");
            return false;
        }
        if (m.Why == "back" && !(await Models.Moves(connection.Id, false, 50, ct, m.Thread)).Any(old => old.Away))
        {
            await Models.MoveTo(m.Id, ModelMove.Superseded, ct, reason: "The move that took it away no longer calls for a return.");
            return false;
        }
        var exclude = m.Why == "learned" ? m.FromTarget : null;
        var pick = ModelPool.Pick(pool, offer, required ? limits : idleLimits ?? limits, PickRole(f.Role), pin, now, exclude);
        if (pick.Target is not { } target)
        {
            await Models.MoveTo(m.Id, required && pool.Bounded ? ModelMove.Waiting : ModelMove.Superseded, ct, nextAt: now + TaskWait, reason: $"No eligible target can run it now: {pick.Reason}.");
            return false;
        }
        if (m.Why is "back" or "pin" && pick.Rank >= currentRank)
        {
            await Models.MoveTo(m.Id, ModelMove.Superseded, ct, reason: "It is on the best target it can run on now.");
            return false;
        }
        if (await runtime.ReadNow(connection, m.Thread, ct) is not { } fresh)
        {
            await Models.MoveTo(m.Id, ModelMove.Superseded, ct, reason: "T3 no longer lists the thread.");
            return false;
        }
        if ((BusyNow(fresh) ?? await runtime.SteerBlocked(connection, m.Thread, ct)) is { } busy)
        {
            if (required) await Models.MoveTo(m.Id, ModelMove.Waiting, ct, nextAt: now + TaskWait, reason: PendingRequired(target.Name, busy));
            else await Models.MoveTo(m.Id, ModelMove.Superseded, ct, reason: busy);
            return false;
        }
        if (target.Instance == fresh.Instance && target.Model == fresh.Model && !(pool.FixedEffort && required))
        {
            await Models.MoveTo(m.Id, ModelMove.Done, ct, to: target, reason: "It runs there already.");
            if (pick.Rank == 0) await Models.Return(connection.Id, m.Thread, ct);
            return false;
        }
        if (!await runtime.ConfigureFor(connection, m.Thread, target.Selection(), ct))
        {
            await Models.MoveTo(m.Id, ModelMove.GaveUp, ct, reason: "This T3 server lists no t3_thread_configure, so the thread's model can't be changed from Rhythm.");
            return false;
        }
        await Models.MoveTo(m.Id, ModelMove.Done, ct, to: target, reason: m.Why switch
        {
            "learned" => $"Moved off {m.FromTarget ?? m.FromModel} (out of usage) to {target.Name}.",
            "back" => $"Moved back to {target.Name}.",
            "pin" when required && pool.Bounded && pin is not { Require: true } => $"Outside this role\u0027s accounts or model: moved back to {target.Instance} · {target.Model}.",
            "pin" => f.Role switch
            {
                "worker" => $"Worker set to its required target {target.Name}.",
                "lead" => $"Lead set to its required target {target.Name}.",
                _ => $"Orchestrator set to {target.Name}.",
            },
            _ => $"Moved to {target.Name}.",
        });
        if (pick.Rank == 0) await Models.Return(connection.Id, m.Thread, ct);
        return false;
    }

    // Why a move to a required target still waits: the thread is busy (a turn, a question for a person, background work).
    // Agent Team's timeline and dispatch moves show it as it stands.
    internal static string PendingRequired(string target, string busy) => $"Moves to its required target {target} between turns: {busy}";

    // The owner's move (dispatch move): to the target they named, between turns, after any question the thread holds is answered.
    // It ends every move that took the thread off its first target, and holds until the thread next runs out.
    async Task<bool> ProcessOwner(Connection connection, Pool pool, ModelOffer offer, ModelMove m, DateTimeOffset now, CancellationToken ct)
    {
        if (m.ToInstance is null || m.ToModel is null)
        {
            await Models.MoveTo(m.Id, ModelMove.GaveUp, ct, reason: "The move names no target.");
            return false;
        }
        var named = pool.Targets.FirstOrDefault(t => t.Name == m.ToTarget);
        if (pool.Bounded && (named is null || named.Instance != m.ToInstance || named.Model != m.ToModel
            || pool.FixedEffort && named.Effort != m.ToEffort))
        {
            await Models.MoveTo(m.Id,ModelMove.Superseded,ct,reason:"The requested target is outside the current role.");
            return false;
        }
        var target = new PickedTarget(m.ToTarget ?? m.ToModel, m.ToInstance, named?.Driver, m.ToModel, m.ToEffort,
            named?.Option ?? offer.Instance(m.ToInstance)?.Model(m.ToModel)?.Option);
        if (await runtime.ReadNow(connection, m.Thread, ct) is not { } fresh)
        {
            await Models.MoveTo(m.Id, ModelMove.GaveUp, ct, reason: "T3 no longer lists the thread.");
            return false;
        }
        if ((BusyNow(fresh) ?? await runtime.SteerBlocked(connection, m.Thread, ct)) is { } busy)
        {
            await Models.MoveTo(m.Id, ModelMove.Waiting, ct, nextAt: now + TimeSpan.FromMinutes(1), reason: $"Moves between turns: {busy}");
            return false;
        }
        var same = target.Instance == fresh.Instance && target.Model == fresh.Model
            && (!pool.FixedEffort || AccountRouting.Configured(named!,offer,await runtime.ReadModelSelection(connection,m.Thread,ct)));
        if (same) await runtime.CheckOwnerSelection(connection, m.Thread, target.Selection(), ct);
        else if (!await runtime.ConfigureFor(connection, m.Thread, target.Selection(), ct, null, ownerConfiguration: true))
        {
            await Models.MoveTo(m.Id, ModelMove.GaveUp, ct, reason: "This T3 server lists no t3_thread_configure, so the thread's model can't be changed from Rhythm.");
            return false;
        }
        await Models.MoveTo(m.Id, ModelMove.Done, ct, to: target, reason: $"Switched by hand to {target.Name}.");
        await Models.Return(connection.Id, m.Thread, ct);
        return false;
    }

    // A stopped thread: moved to the first target its role and pin allow that has usage, and continued in place with one
    // message; or it waits, with the time the first allowed target comes back.
    async Task<bool> ProcessStop(Guid principal, Connection connection, Pool pool, ModelOffer offer, IReadOnlyList<ModelLimit> limits, ModelMove m, Followed f,
        DispatchSession session, DateTimeOffset now, CancellationToken ct)
    {
        var source = m.SourceRun is { } s ? await store.RunOf(connection.Id, s, ct) : null;
        var newer = session.Run != m.SourceRun && session.Ordinal is { } latest && (source?.Ordinal is not { } before || latest > before);
        if (m.State == ModelMove.Sent)
        {
            var action = m.Request is { } q ? await runtime.Agents.Action(q, ct) : null;
            if (newer)
            {
                await Models.MoveTo(m.Id, ModelMove.Done, ct, reason: $"Continued on {m.ToTarget ?? m.ToModel}.");
                return false;
            }
            if (action is null || action.State is AgentAction.Refused or AgentAction.Failed)
                return await RetryMove(principal, connection, m, f, action?.Reason ?? "T3 did not take the continuation.", ct);
            // Never sent again on its own: an outcome that stays unknown gives up, visibly.
            if (now - (action.SentAt ?? m.UpdatedAt) > MoveUnconfirmed)
                await GiveUpMove(principal, connection, m, f, "The continuation was never seen in the thread; check it there.", ct);
            return false;
        }

        // Still the one to move: its role holds, and its newest run is still the one that stopped.
        if (await StaleMove(connection.Id, f, ct) is { } stale)
        {
            await Models.MoveTo(m.Id, ModelMove.Superseded, ct, reason: stale);
            return false;
        }
        if (newer && session.Run is { } later)
        {
            if (await Overtaken(connection, pool, m, f, later, (session.RunStatus, session.RunProvider ?? session.Provider, session.RunModel ?? session.Model),
                limits, now, ct)) return false;
            // The newer run stopped on a usage limit too: the move follows it and goes on, on the limits read again.
            m = await Models.Move(m.Id, ct) ?? m;
            source = m.SourceRun is { } s1 ? await store.RunOf(connection.Id, s1, ct) : null;
            limits = await Models.Limits(connection.Id, ct);
        }
        // The role's accounts as saved now, read again right before the pick: a Lead, Workers or orchestrator row saved after
        // this pass read the pool is the one the continuation must satisfy. Setting the model and sending the message each
        // check it once more (T3Runtime.CheckRoleTarget).
        (pool, offer) = await RoleNow(connection, m.Thread, ct);
        // The limit is recorded before the move is made, so the target it stopped on is passed over while it is out; when its
        // usage is back (after a wait, or a reset already past) the thread is continued there.
        var pin = await PinOf(pool, connection.Id, f, ct);
        var pick = ModelPool.PickForWork(pool, offer, limits, PickRole(f.Role), pin, now, out var retryEstimate);
        if (pick.Target is not { } target)
        {
            // Everything it may use is out: it waits, and Agent Team shows until when. T3 itself continues a thread still on
            // the instance whose limit resets: Rhythm then waits a little longer and reads it fresh before it acts.
            var own = pick.Until is { } back && limits.Any(l => l.Until == back && l.Instance == session.Provider);
            var next = pick.Until is { } u ? (own ? u + OwnInstanceGrace : u) : now + MoveFirstWait;
            foreach (var l in limits)
                if (l.RetryAt is { } retryAt && retryAt > now && retryAt < next && retryAt < l.Until
                    && pick.Order.Any(t => t.Instance == l.Instance && (l.Model == t.Model || l.Model == "*")))
                    next = retryAt;
            var reason = pin is { Require: true } ? $"Waits for {pin.Name}" + (pick.Until is { } w ? $" until {ModelPool.Clock(w, runtime.Zone, now)}" : $": {pick.Reason}")
                : pick.Until is { } v ? $"Out of usage on every model it may use · waits until {ModelPool.Clock(v, runtime.Zone, now)}" : $"Waits for a model: {pick.Reason}";
            if (m.Until != pick.Until || m.Reason != reason)
            {
                await Models.MoveTo(m.Id, ModelMove.Waiting, ct, nextAt: next, until: pick.Until, reason: reason, setUntil: true);
                if (m.Until != pick.Until)
                    await store.Log(principal, connection.Id, "waiting", reason, new JsonObject { ["thread"] = m.Thread, ["role"] = m.Role, ["until"] = T3Runtime.Instant(pick.Until) }, ct);
            }
            else await Models.MoveTo(m.Id, ModelMove.Waiting, ct, nextAt: next);
            return false;
        }
        if (await runtime.SteerBlocked(connection, m.Thread, ct) is { } blocked)
        {
            await Models.MoveTo(m.Id, ModelMove.Waiting, ct, nextAt: now + BusyWait, reason: blocked);
            return false;
        }
        // Read fresh right before acting: a run T3 (or a person) started since, or a question it holds, wins.
        if (await runtime.ReadNow(connection, m.Thread, ct) is not { } fresh)
        {
            await GiveUpMove(principal, connection, m, f, "T3 no longer lists the thread.", ct);
            return false;
        }
        if (fresh.LatestRun is { } run && run != m.SourceRun && (fresh.ActiveRun is not null || await store.RunOf(connection.Id, run, ct) is { Ordinal: { } o }
            && (source?.Ordinal is not { } s0 || o > s0)))
        {
            var status = fresh.ActiveRun is not null ? "running" : (await store.RunOf(connection.Id, run, ct))?.Status;
            if (await Overtaken(connection, pool, m, f, run, (status, fresh.Instance, fresh.Model), limits, now, ct)) return false;
            // It stopped on a usage limit too: moved at the next pass, from that run, on the limits read again.
            await Models.MoveTo(m.Id, ModelMove.Waiting, ct, nextAt: now);
            return false;
        }
        if (fresh.Pending > 0)
        {
            await Models.MoveTo(m.Id, ModelMove.Waiting, ct, nextAt: now + BusyWait, reason: "It holds a question for a person: answer it first.");
            return false;
        }
        // Another instance releases the provider session, which would cut its background tasks off: they finish first. A
        // worker's lead is told at once which tasks T3 lists, once a move, so it can stop them; Rhythm never stops one itself.
        if (target.Instance != fresh.Instance && fresh.Background > 0)
        {
            var named = fresh.Tasks.Count == 0 ? "" : ": " + string.Join("; ", fresh.Tasks.Select(t => t.Named));
            await Models.MoveTo(m.Id, ModelMove.Waiting, ct, nextAt: now + TaskWait, reason: $"It waits on background tasks that a move would cut off{named}.");
            if (f.Role == "worker") await TellBlocked(connection, m, fresh, target, ct);
            return false;
        }
        // Acquire only after every ordinary continuation hold was checked. The database claim
        // covers every thread, alias and engine process using this account/model.
        if (retryEstimate && !await Models.TryLimitedTarget(connection.Id, target, ct))
        {
            await Models.MoveTo(m.Id, ModelMove.Waiting, ct, nextAt: now + TaskWait);
            return false;
        }
        var same = target.Instance == fresh.Instance && target.Model == fresh.Model
            && (!pool.FixedEffort || pool.Targets.FirstOrDefault(t => t.Name == target.Name) is { } candidate
                && AccountRouting.Configured(candidate,offer,await runtime.ReadModelSelection(connection,m.Thread,ct)));
        var probe = retryEstimate ? new ModelRetry(target,limits.Where(l => l.RetryAt <= now).ToArray()) : null;
        if (!same)
        {
            bool configured;
            try { configured = await runtime.ConfigureFor(connection, m.Thread, target.Selection(), ct, probe); }
            catch (ConnectorRefused e) { return await DeliveryRefused(principal, connection, m, f, target, probe, $"T3 would not change the thread's model: {e.Message}", now, ct); }
            if (!configured)
            {
                await GiveUpMove(principal, connection, m, f, "This T3 server lists no t3_thread_configure, so the thread's model can't be changed from Rhythm.", ct);
                return false;
            }
        }
        var request = Stable($"move/{m.Id:D}/{m.Attempts}");
        await Models.MoveTo(m.Id, ModelMove.Waiting, ct, request: request, to: target);
        var branch = f.Role == "worker" ? await WorkerBranch(connection.Id, m.Thread, ct) : null;
        // Back where it stopped (configured there again after an earlier pick was set aside): its usage is back.
        var usageBack = same || target.Instance == m.FromInstance && target.Model == m.FromModel;
        try
        {
            var sent = await runtime.SteerFor(principal, connection, m.Thread, Continuation(f.Role, m.FromTarget ?? m.FromModel ?? "its model", target.Name, usageBack, branch, retryEstimate), request, ct, probe);
            if (sent.SentAt is null || sent.State is AgentAction.Refused or AgentAction.Failed)
                return await RetryMove(principal, connection, m, f, sent.Reason ?? sent.Code ?? "T3 did not take the continuation.", ct);
            await Models.MoveTo(m.Id, ModelMove.Sent, ct, attempts: m.Attempts + 1, to: target, reason: retryEstimate
                ? $"Trying {target.Name} after its earlier usage estimate." : usageBack ? $"Usage is back on {target.Name}." : $"Continued on {target.Name}.");
            if (pick.Rank == 0) await Models.Return(connection.Id, m.Thread, ct);
            await store.Log(principal, connection.Id, "resume", $"Continued a {m.Role} in its own thread on {target.Name}.",
                new JsonObject { ["thread"] = m.Thread, ["target"] = target.Name, ["request"] = request.ToString("D") }, ct);
            return true;
        }
        catch (ConnectorRefused e) { return await DeliveryRefused(principal, connection, m, f, target, probe, e.Message, now, ct); }
    }

    // The pool a followed thread's role allows as saved now: the pool and T3's offer read again (the offer from T3Runtime's
    // cache), then narrowed to the thread's role row and its tickets (ModelStore.ForThread).
    async Task<(Pool Pool, ModelOffer Offer)> RoleNow(Connection connection, string thread, CancellationToken ct)
    {
        var (all, offer) = await Models.Pool(runtime, connection, ct, write: false);
        return ((await Models.ForThread(all, offer, connection.Id, thread, ct)).Pool, offer);
    }

    // Setting the model or sending the continuation was refused. When the picked target no longer satisfies the thread's role
    // as saved now (its row was saved, or the target ran out, after the pick), that was no failed delivery: the move waits
    // with no attempt counted and is picked again at the next pass under the current row, which may make it wait for usage
    // on an account the row allows. Any other refusal is a failed attempt, tried again after a backoff.
    async Task<bool> DeliveryRefused(Guid principal, Connection connection, ModelMove m, Followed f, PickedTarget target, ModelRetry? probe, string why,
        DateTimeOffset now, CancellationToken ct)
    {
        if (await AllowedNow(connection, f, target, probe, now, ct)) return await RetryMove(principal, connection, m, f, why, ct);
        await Models.MoveTo(m.Id, ModelMove.Waiting, ct, nextAt: now, until: null, setUntil: true,
            reason: $"{target.Name} is no longer one its role may use now: its accounts or usage changed after the pick, so Rhythm picks again under the current settings.");
        return false;
    }

    // Whether the thread's role, as saved now, would pick this target again: the first target of its pool and pin with usage
    // (a limit the retry probe holds aside excepted) is still the one picked.
    async Task<bool> AllowedNow(Connection connection, Followed f, PickedTarget target, ModelRetry? probe, DateTimeOffset now, CancellationToken ct)
    {
        var (pool, offer) = await RoleNow(connection, f.Thread, ct);
        var pin = await PinOf(pool, connection.Id, f, ct);
        IReadOnlyList<ModelLimit> limits = await Models.Limits(connection.Id, ct);
        if (probe is not null) limits = [.. limits.Where(l => !probe.Admits(l))];
        return ModelPool.Pick(pool, offer, limits, PickRole(f.Role), pin, now).Target is { } again && again.Instance == target.Instance
            && again.Model == target.Model && (!pool.FixedEffort || again.Effort == target.Effort);
    }

    // The words that continue a stopped thread: never a ticket's.
    public static string Continuation(string role, string from, string to, bool same, string? branch, bool retryEstimate = false)
    {
        var first = retryEstimate ? $"Rhythm: retrying {to} for this work after its earlier usage estimate."
            : same ? $"Rhythm: usage is back on {to}." : $"Rhythm: your last turn stopped on a usage limit on {from}. This thread now runs on {to}.";
        return first + " " + role switch
        {
            "worker" => $"Continue the same work in the same lane, {(branch is null ? "in the same checkout" : $"on branch {branch}")}: recheck your ticket, its approval and your claim (claim again if it ended), then carry on from your last checkpoint. Never start a replacement.",
            "lead" => "Continue leading the same tickets; recheck your queue before acting.",
            _ => "Continue where you left off.",
        };
    }

    // The branch a worker's continuation names: its lanes' one branch, when its checkout is on it (or T3 has not said where it
    // is); a worker followed by its claims from another branch, or in lanes of several branches, carries on in its checkout.
    async Task<string?> WorkerBranch(Guid connection, string thread, CancellationToken ct)
    {
        var branches = (await Models.WorkerPins(connection, thread, ct)).Branches;
        var checkout = (await runtime.Agents.Thread(connection, thread, ct))?.Branch;
        return branches.Count == 1 && (checkout is null || checkout == branches[0]) ? branches[0] : null;
    }

    // A newer run followed the one a waiting move stopped on (docs/dev/model-pool.md, Moves). It continued the thread when it
    // ended well or runs on a target with usage: the move ends. It stopped on a usage limit too: that limit is recorded, the
    // move follows that run (model_move_rebase) and the caller goes on with it. It failed for another reason, or was stopped
    // (interrupted or cancelled, as a person stops a run): the move ends, saying which.
    // While it runs on a model that is out of usage, or its failure or its run is not read yet, the move waits a minute.
    // Answers true when the move waits or ended here.
    async Task<bool> Overtaken(Connection connection, Pool pool, ModelMove m, Followed f, string run, (string? Status, string? Instance, string? Model) on,
        IReadOnlyList<ModelLimit> limits, DateTimeOffset now, CancellationToken ct)
    {
        if (on.Status == "failed")
        {
            var stop = await runtime.RunFailure(connection, m.Thread, run, ct);
            if (stop.Limited is null)
            {
                await Models.MoveTo(m.Id, ModelMove.Waiting, ct, nextAt: now + TaskWait, reason: "A newer run failed in the thread: Rhythm reads why at the next pass.");
                return true;
            }
            if (stop.Limited == false)
            {
                await Models.MoveTo(m.Id, ModelMove.Superseded, ct, reason: "A newer run followed in the thread and failed for another reason.");
                return true;
            }
            var instance = on.Instance ?? m.FromInstance;
            var model = on.Model ?? m.FromModel;
            if (instance is not null && model is not null) await RecordLimit(connection, f.Thread, run, instance, model, stop, now, ct);
            var where = ModelPool.TargetOf(pool, instance, model)?.Name ?? model ?? m.FromTarget ?? "its model";
            return !await Models.Rebase(m.Id, run, $"Its newer run stopped on a usage limit on {where} too: it still waits to move.", ct);
        }
        if (on.Status is null || Running.Contains(on.Status) && on.Instance is { } i && on.Model is { } mo && ModelPool.LimitOn(limits, i, mo, now) is not null)
        {
            await Models.MoveTo(m.Id, ModelMove.Waiting, ct, nextAt: now + TaskWait,
                reason: on.Status is null ? "A newer run followed in the thread: Rhythm reads it at the next pass."
                    : "A newer run started on the model that is out of usage: Rhythm waits to see how it ends.");
            return true;
        }
        await Models.MoveTo(m.Id, ModelMove.Superseded, ct, reason: on.Status is "interrupted" or "cancelled"
            ? "A newer run followed in the thread and was stopped before it ended."
            : "A newer run followed in the thread: it was continued already.");
        return true;
    }

    // A stopped worker's move waits only on background tasks: its lead (the lead of each ticket its lanes carry) is told at
    // once, once a move, which tasks T3 lists and that the move goes ahead when they end (Rhythm never stops one itself).
    async Task TellBlocked(Connection connection, ModelMove m, T3Runtime.ThreadNow fresh, PickedTarget target, CancellationToken ct)
    {
        var tasks = new JsonArray([.. fresh.Tasks.Select(t => (JsonNode)new JsonObject
        {
            ["taskId"] = t.TaskId, ["kind"] = t.Kind, ["description"] = t.Description, ["command"] = t.Command,
        })]);
        var detail = new JsonObject { ["blocking"] = tasks, ["count"] = fresh.Background, ["thread"] = m.Thread, ["to"] = target.Name };
        var summary = fresh.Tasks.Count == 0 ? $"Its move to {target.Name} waits on {fresh.Background} background task(s)."
            : $"Its move to {target.Name} waits on background tasks: {string.Join("; ", fresh.Tasks.Select(t => t.Named))}.";
        foreach (var (ticket, lead, revision) in await store.Carried("worker", m.Thread, connection.Id, ct))
            await store.NoticeWith(connection.Id, "limited", ticket, "lead", lead, revision, summary, $"blocked:{m.Id:N}:{ticket:N}", detail, ct);
    }

    // A failed attempt: again after a backoff, under a new request id; the fifth gives up.
    async Task<bool> RetryMove(Guid principal, Connection connection, ModelMove m, Followed f, string why, CancellationToken ct)
    {
        var attempts = m.Attempts + (m.State == ModelMove.Sent ? 0 : 1);
        if (attempts >= MoveAttempts) { await GiveUpMove(principal, connection, m, f, $"Gave up after {attempts} attempts: {why}", ct); return false; }
        await Models.MoveTo(m.Id, ModelMove.Waiting, ct, attempts: attempts, nextAt: time.GetUtcNow() + MoveBackoff(attempts), reason: why);
        return false;
    }

    // Visible: an event, and for work a receipt its lead is woken with and a person sees.
    async Task GiveUpMove(Guid principal, Connection connection, ModelMove m, Followed? f, string why, CancellationToken ct)
    {
        await Models.MoveTo(m.Id, ModelMove.GaveUp, ct, reason: why);
        await store.Log(principal, connection.Id, "resume", $"Gave up continuing a {m.Role} in place: {why}", new JsonObject { ["thread"] = m.Thread, ["move"] = m.Id.ToString("D") }, ct);
        if (m.Role is "worker" or "lead")
            foreach (var (ticket, lead, revision) in await store.Carried(m.Role, m.Thread, connection.Id, ct))
                await store.Notice(connection.Id, "resume", ticket, "lead", lead, revision, why, $"resume:{m.Id:N}:{ticket:N}", ct);
    }

    // Why a stopped thread is no longer the one to move, or null: its lanes carry no approved, unblocked ticket that is
    // Ready or Active, nor one in Review it reworks under its own claim (claimed again after its closing report), any more;
    // its lead closed; or it is no longer the orchestrator.
    async Task<string?> StaleMove(Guid connection, Followed f, CancellationToken ct)
    {
        switch (f.Role)
        {
            case "worker":
                var carried = await store.Carried("worker", f.Thread, connection, ct);
                var tickets = await store.Tickets([.. carried.Select(c => c.Ticket)], ct);
                var open = carried.Select(c => tickets.GetValueOrDefault(c.Ticket)).OfType<DispatchTicket>().Where(t => t.Grant is not null && !t.Blocked).ToArray();
                if (open.Any(t => t.State is "active" or "ready")) return null;
                var review = open.Where(t => t.State == "review").Select(t => t.Item).ToArray();
                return review.Length > 0 && (await store.Reworked(connection, f.Thread, review, ct)).Count > 0
                    ? null : "Its tickets are no longer approved, open and unblocked.";
            case "lead":
                return (await store.Leads(connection, true, ct)).Any(l => l.Thread == f.Thread && l.State == DispatchLead.Running) ? null : "The lead is closed.";
            default:
                return (await store.Settings(connection, ct))?.Orchestrator == f.Thread ? null : "The thread is no longer the orchestrator.";
        }
    }

    // A launch on a target lower in its order than the first (the first was out): recorded, so the thread moves back when
    // the first has usage again.
    internal async Task LaunchMove(Connection connection, string thread, string role, Pin? pin, string? instance, string? model, string? effort, CancellationToken ct)
    {
        if (instance is null || model is null) return;
        var (all, offer) = await Models.Pool(runtime, connection, ct);
        var (pool, _) = await Models.ForThread(all, offer, connection.Id, thread, ct);
        var (order, _) = ModelPool.Order(pool, pin);
        if (order.Count == 0 || ModelPool.Rank(order, instance, model) == 0) return;
        var first = order[0];
        await Models.AddMove(connection.Id, thread, role, "launch", (first.Instance, first.Model, first.Name),
            (instance, model, effort, ModelPool.TargetOf(pool, instance, model)?.Name), null, ModelMove.Done, MoveKey("launch", connection.Id, thread), ct,
            reason: $"Launched off its first target ({first.Name} could not run it then).");
    }

    static string MoveKey(string kind, Guid connection, params string[] parts)
    {
        var key = $"{kind}:{connection:N}:{string.Join(':', parts)}";
        return key.Length <= 200 ? key : Hashed(kind, key);
    }

    static Guid Stable(string text) => new(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16));

    static string Hashed(string kind, string text) => kind + ":" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
