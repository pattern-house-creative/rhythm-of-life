using System.Text;
using System.Text.Json.Nodes;

namespace Knowledge.Connectors;

// Dispatch (docs/dev/dispatch.md): each minute, after the T3 sessions are observed, Rhythm follows the work it handed to
// leads on each T3 and, while dispatch is on there, hands over what was approved since.
//
// Per T3 (one dispatch_settings row each), off: nothing. Otherwise:
// 1. A lead whose launch was sent: running once T3 confirms it, closed (its approvals given back) when T3 refused it, held
//    when the answer was lost (never launched twice).
// 2. dispatch_follow: Review entered, Ready again in its lane with no claim, cancelled, waiting on another ticket and no
//    longer, each told to the lead once; a working ticket's claim renewed while its lane's threads run (one no live thread
//    can use, such as the lead's own from an earlier session, is ended by its lead: DispatchRecovery.cs).
// 3. The thread of each live dispatched claim is read from T3 (DispatcherClaims.cs); the lanes learn their threads (on
//    their branch, or holding a live claim on their tickets); a require pin's backstop ends a claim no thread on its
//    branch may work.
// 4. A lead running in a lower permission mode than asked (changed in T3 after its launch): a notice for a person, once.
// 5. (on) The model pool's moves (ModelMoves.cs).
// 6. Accepted work (098): a lead whose run ended with work still open is nudged, then escalated.
// 7. (on) Wakes: the notices not told yet, one message per thread.
// 8. (on) Auto-approval, admission (each approval handed to its project's lead, or the orchestrator asked) and the
//    launches of the leads the orchestrator appointed.
// 9. The checker's looks (DispatchChecker.cs): each one started is followed; (on) each one a goal's lead asked for starts.
// Paused: steps 1-4, 6 and the following of 9, so nothing launches, wakes or moves (it drains). A lead decides by itself who works a ticket
// (D21): Rhythm checks every claim against the approval and the ticket's pin instead (dispatch_claim_guard).
public sealed partial class Dispatcher(DispatchStore store, T3Runtime runtime, ConnectorStore connectors, Principals principals, TimeProvider? clock = null)
{
    public const string PrincipalName = "dispatch", OperatorName = "dispatch-operator";
    public const int BriefItems = 30;
    static readonly HashSet<string> Running = new(StringComparer.Ordinal) { "preparing", "queued", "starting", "running", "waiting" };
    readonly TimeProvider time = clock ?? TimeProvider.System;
    public DispatchStore Store => store;

    public sealed record Pass(string Outcome, int Launched = 0, int Handed = 0, int Renewed = 0, int Notices = 0, int Issued = 0,
        IReadOnlyList<string>? Notes = null, int Woken = 0, int Waiting = 0, int Resumed = 0, int Breached = 0);

    // The shortest time between two wakes of one thread, and the notices one wake names at most.
    public static readonly TimeSpan WakeEvery = TimeSpan.FromMinutes(10);
    public const int WakeMax = 12;
    // How long a launching lead with no ticket it could start waits before the pass closes it.
    public static readonly TimeSpan LaunchGrace = TimeSpan.FromMinutes(10);

    const string LeadScope = "You own the full approved scope through completion. Continue every eligible ticket you lead. Honor holds, withdrawals and release policy. Read this ticket and the project's adopted delivery policy, including on older tickets without a Completion checks v1 line. Verify each authorized destination this ticket actually requires and record its readback in report_work's verified.checks. Keep unrelated destinations and parent acceptance on their own tickets. Ask the owner only when you genuinely need them: in your own thread with your question tool, then end your turn; the answer comes back into this thread. Never write a question on a ticket. Routine steps need no new approval or Rhythm entry. Status moves by evidence: never set a ticket's state yourself.";

    // What a lead is told of its project's ship rule: whether a verification makes its tickets Done.
    public static string ShipRule(bool ship) => ship
        ? "This project's lead may merge and deploy without asking: your verification (report_work verified) makes a ticket Done, and a merge report (merged) closes its lane."
        : "This project's lead may not merge and deploy without asking: after your verification (report_work verified) the ticket waits in Review with a check under Needs you, and the owner's Mark completed makes it Done. Do not merge or deploy before then.";

    const string ArrivalTiming = "You decide when to start each ticket and how it fits with your current work.";

    public const string LeadInstructions =
        "You lead approved tickets of one Rhythm project to the end. " + ArrivalTiming + " For each ticket you decide who works it: you, in your own checkout, or a worker you start with delegate_task (isolation worktree), one worker for closely related tickets that belong in one branch. " +
        "Rhythm does not approve that choice; it checks every claim. Give a worker the target Rhythm names for its tickets (delegate_task target, exactly as given, and never with an environmentId: " +
        "a worker in a linked environment is out of Rhythm's sight, so its claim is never kept alive), the ticket ids, and this rule: " +
        "claim each ticket with claim_work at the revision read, labelled \"T3 dispatch/<approval>/<a short name for the worker> - <target name>\" (the worker's name at most 28 characters), naming the branch it works on (branch). " +
        "Rhythm refuses a claim whose approval is not in force, whose ticket waits on other work, or whose ticket requires a model the named target does not satisfy. " +
        "For a Household ticket with a person as author, bind the worker after delegation and before implementation: dispatch_handoff op assign, project, lead, tickets [one ticket], grant, thread (your direct child's T3 id, or your own) and target (the pool name). " +
        "The worker repeats claim_work and report_work with the dispatch_proof Rhythm returns, from its own active thread. After closing, assign yourself before verifying a bound ticket. " +
        "A ticket you lead held by a claim no live thread can use (your own thread's from an earlier session, as after a change of provider, or a stopped worker's): end it with dispatch_handoff op recover (project, lead, tickets [one], grant, reason), then claim again; one a live worker holds is never taken over. " +
        "Read each ticket and check verify_grant (or, on Projects through dashboard_data, work.dispatch.grant must match and grantActive be true). " +
        "Before delegating an Auto worker, use dispatch_handoff op select (project, lead, tickets [one], grant) to see the eligible models. " +
        "Supply selection {instance,model,effort,reason} under a fresh decision id to choose for the task; use xhigh when offered unless your reason explains a lower effort. Delegate with the returned target and bind its name. " +
        "If starting later, recheck the ticket, grant and resolved target. " +
        "Each ticket keeps its own approval, claim, evidence and completion; a blocked or withdrawn ticket stops alone. Status moves by evidence: never set a ticket's status yourself. " +
        "Workers report with report_work under their claim: receipts as they go, a check when a person must run something, one closing report when the lane's work is done; a closing report moves its tickets to Review and wakes you. " +
        "To verify, claim the ticket after its closing report with a dispatch label of your own (\"T3 dispatch/<approval>/<your short name> - <a target name Rhythm gave for it>\"), naming the lane's branch, and report_work kind receipt with verified (criterion quoted from the ticket, evidence, checks); Rhythm refuses a claim on a ticket it dispatched under any other label. " +
        "On a ticket with a model-require pin, rework goes to a worker on a target that satisfies the pin and ends in that worker's closing report: you only verify such a ticket, never rework it yourself. " +
        "Report merged {into, commit} once the lane's branch is merged. Only you can stop a worker you delegated (task_cancel). " +
        "Use dispatch_handoff to give tickets back to the orchestrator (op propose, with a reason) and to raise a conflict. " +
        "When you and another lead of this project conflict (the same migration number, the same file, the order of merges), call dispatch_handoff op escalate, about conflict, naming the other lead (other) and your reason; it goes to your project lead. " +
        "A conflict with another project's work goes to the orchestrator the same way. A release step the project's adopted policy reserves for the orchestrator: escalate about release. " +
        "A real problem you hit outside your tickets while working: file it with dispatch_handoff op file (project, lead, work_type, content with its evidence: what happened, where, when), never an idea; when the answer names close open tickets, append your evidence to the same problem or file again with differs saying why yours is different. Tell each worker to bring you such a problem instead of filing it. " +
        "A decision only the owner can make: ask the owner in your own thread with your question tool and end your turn. Only the orchestrator appoints, splits, routes or wakes leads: never send those ops yourself. When a ticket's target changed (assign says so), op select names the current one; for a fresh arrival, message the orchestrator's thread with t3_thread_send. " +
        GoalInstructions;

    // A lead's place in its project (D43): that it is the project lead, or the project lead it answers to. current: the
    // project's open project lead, when the caller read it (a wake): a lead of before 107 is told it too, and one whose
    // project lead closed is told there is none now. Without it (a launch brief), the lead's own relationship.
    public static string ProjectLeadLine(DispatchLead lead, Guid? current = null, bool read = false) =>
        lead.ProjectLead ? $"Project lead: {lead.Id:D} (you). You are this project's lead: the project's other leads answer to you, their conflicts come to you, and you settle each with dispatch_handoff op settle (escalation, decision, tell)."
        : (read ? current : lead.ReportsTo) is { } pl && pl != lead.Id ? $"Project lead: {pl:D}. Your project lead is lead {pl:D}; you answer to it."
        : read ? "This project has no open project lead now: a conflict you raise goes to the orchestrator."
        : "";

    public const string OrchestratorInstructions =
        "Rhythm hands each approved ticket to its project's lead. Tickets no lead can take wait for you. " +
        "Read the project's waiting tickets (Projects through dashboard_data: work.dispatch.state waiting; the operator can run rhythm dispatch queue <project>), its current leads and its capsule. " +
        "Call dispatch_handoff with a fresh decisionId and a choice naming project, op, tickets and reason. appoint makes the first lead: include title, and for code its verified baseRef and startFromOrigin. " +
        "route hands tickets to an existing lead. split adds a lead: the appointment fields, a distinct scope slug, otherOutcome and parallelBenefit; name otherLead when several leads are active, and otherScope for the original stream (primary by default). " +
        "wake re-sends a lead's tickets, their worker target picked again; a lead asks you for one by message, since only you send it. Retry an interrupted call with the same decisionId and choice. " +
        "A second lead needs an independently deliverable workstream, distinct coordination needs and a material benefit from parallel delivery; volume, a busy lead or one specialist is not enough. " +
        "Future scoped work carries lead-scope:<slug>. For an Auto lead, appoint or split can include selection {instance,model,effort,reason}. Use the project's eligible accounts, xhigh when offered, and record why a lower effort fits the work. Omit selection to use the account order. " +
        "Each project has one project lead, the first one appointed; its other leads answer to it, and conflicts inside the project go to it. " +
        "You receive conflicts across projects, release steps a policy reserves for you, and a project lead that is unavailable: replace it with appoint and replaces <lead id>. " +
        "Settle an escalation that came to you with dispatch_handoff op settle (escalation, decision, tell), naming no lead of your own. " +
        "A real problem you hit yourself: dispatch_handoff op file naming no lead; at a project's limit the refusal keeps your finding in dispatch's log. " +
        "When ownership is ambiguous and only the owner can settle it, ask the owner in your own thread with your question tool and end your turn.";

    public async Task<Pass> Tick(CancellationToken ct)
    {
        var all = await store.AllSettings(ct);
        if (all.All(k => k.Mode == DispatchSettings.Off)) return new("off");
        var principal = await principals.System(PrincipalName, ct);
        var passes = new List<Pass>();
        foreach (var k in all.Where(k => k.Mode != DispatchSettings.Off))
            try { passes.Add(await TickOne(principal, k, ct)); }
            catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException or ConnectorRefused)
            { passes.Add(new("failed", Notes: [$"T3 {k.Connection:D}: {e.Message}"])); }
        if (passes.Count == 1) return passes[0];
        return new(string.Join(",", passes.Select(p => p.Outcome).Distinct()), passes.Sum(p => p.Launched), passes.Sum(p => p.Handed), passes.Sum(p => p.Renewed),
            passes.Sum(p => p.Notices), passes.Sum(p => p.Issued), [.. passes.SelectMany(p => p.Notes ?? [])], passes.Sum(p => p.Woken), passes.Sum(p => p.Waiting),
            passes.Sum(p => p.Resumed), passes.Sum(p => p.Breached));
    }

    async Task<Pass> TickOne(Guid principal, DispatchSettings k, CancellationToken ct)
    {
        var notes = new List<string>();
        var connection = await connectors.Connection(k.Connection, ct);
        if (connection is null || !T3Runtime.Is(connection) || !connection.Live) return new("no connection", Notes: ["the T3 connection is not live"]);
        var on = k.Mode == DispatchSettings.On;

        // 1. Leads whose launch was sent.
        foreach (var lead in (await store.Leads(connection.Id, true, ct)).Where(l => l.State == DispatchLead.Launching && l.Request is not null))
            try { await FollowLead(principal, connection, lead, ct); }
            catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException) { notes.Add($"lead {lead.Id:D}: {e.Message}"); }
        // A running unscoped lead none of whose approvals is open any more is closed, unless an agent-filed bug of its project
        // waits for a lead, or an approved ticket follows it (Tickets that wait on others).
        await CloseFinished(connection.Id, ct);
        // 2. The follow-up of handed tickets: first each handed ticket not started that waits on other work is marked (migration
        // 121), so dispatch_follow tells its lead when it can start.
        await store.MarkWaiting(principal, connection.Id, ct);
        var followed = await store.Follow(principal, connection.Id, ct);
        var notices = (int?)followed["review"] + (int?)followed["interrupted"] + (int?)followed["blocked"] + (int?)followed["unblocked"] ?? 0;
        // 3. The threads that hold the live dispatched claims (DispatcherClaims), then lanes and the pin backstop.
        try { await ClaimThreads(connection, notes, ct); }
        catch (Exception e) when (e is ConnectorRefused or RuntimeCallFailed) { notes.Add($"claim threads: {e.Message}"); }
        await store.ObserveLanes(connection.Id, ct);
        var breached = await store.PinBreach(principal, connection.Id, ct);
        // 4. Modes.
        await Modes(connection, ct);
        // 5. Moves.
        var resumed = on ? await Moves(principal, connection, notes, ct) : 0;
        // 6. Accepted work.
        await store.CheckAcceptedWork(connection.Id, ct, runtime.Asking(), time.GetUtcNow());
        if (!on)
        {
            await Looks(principal, connection, false, notes, ct);
            return new(k.Mode, Renewed: (int?)followed["renewed"] ?? 0, Notices: notices, Notes: notes, Breached: breached);
        }
        // 7. A launching lead that could never start is closed; escalations a lead can no longer take go on, and those with
        // nobody left to settle them close. Then wakes.
        foreach (var lead in await store.Unstartable(connection.Id, LaunchGrace, ct))
        {
            await store.EndLead(principal, lead, "Its launch could not start: none of its tickets is Ready and unclaimed.", ct, by: "Its launch could not start");
            notes.Add($"lead {lead:D}: its launch could not start; closed");
        }
        await store.MoveEscalations(connection.Id, ct);
        await Supervise(connection, ct);
        try { await runtime.ArchiveSettled(principal, connection, ct); }
        catch (Exception e) when (e is ConnectorRefused or RuntimeCallFailed) { notes.Add($"session hygiene: {e.Message}"); }
        var woken = await Wake(principal, connection, notes, ct);
        // 8. Auto-approval, admission and launches.
        var issued = await store.AutoApprove(connection.Id, ct);
        var (handed, waiting) = await Dispatch(principal, k, connection, notes, ct);
        var launched = 0;
        if (await CanLaunch(connection, notes))
            foreach (var lead in (await store.Leads(connection.Id, true, ct)).Where(l => l.State == DispatchLead.Launching && l.Request is not null))
                if (await LaunchLead(principal, connection, lead, notes, ct)) launched++;
        // 9. The checker's looks.
        launched += await Looks(principal, connection, true, notes, ct);
        return new(k.Mode, launched, handed, (int?)followed["renewed"] ?? 0, notices, issued, notes, woken, waiting, resumed, breached);
    }

    // Whether this T3 can launch a lead now: a fresh observation, a healthy connection, a sign-in that may launch.
    bool Launchable(Connection connection, out string? why)
    {
        why = null;
        if (T3Runtime.Capabilities(connection)["launch"] is { } launch && launch["supported"]?.GetValue<bool>() != true)
            why = launch["reason"]?.GetValue<string>() ?? "this connection cannot launch sessions";
        else if (connection.HealthState is not ("ok" or "unchecked")) why = $"T3 can't be used now ({connection.HealthState})";
        else if (T3Runtime.Stale(connection, time.GetUtcNow())) why = "Rhythm's view of T3 is out of date; launches wait for a fresh observation";
        return why is null;
    }

    Task<bool> CanLaunch(Connection connection, List<string> notes)
    {
        if (Launchable(connection, out var why)) return Task.FromResult(true);
        notes.Add(why!);
        return Task.FromResult(false);
    }

    async Task CloseFinished(Guid connection, CancellationToken ct)
    {
        await using var db = await store.Source.OpenConnectionAsync(ct);
        // The leads approved tickets with no lead follow now (Tickets that wait on others): one approved while it waited on this
        // lead's work, finished since, goes to it later in this pass, so it is not closed for having nothing left. A lead
        // that holds the open work a ticket waits on keeps that work, so the rule below keeps it open anyway.
        var follow = (await Following(db, connection, ct)).Select(f => f.Lead).Distinct().ToArray();
        await DispatchStore.Write(db, """
            UPDATE dispatch_leads l SET state='closed',closed_at=now(),reason='Every ticket it led is finished or withdrawn.'
            WHERE l.connection_id=@c AND l.state='running' AND l.scope IS NULL AND l.created_at<now()-interval '2 minutes'
              AND NOT EXISTS(SELECT 1 FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket
                WHERE a.lead=l.id AND a.withdrawn_at IS NULL AND w.state NOT IN ('done','cancelled'))
              -- A project lead stays open while another open lead reports to it.
              AND NOT EXISTS(SELECT 1 FROM dispatch_leads r WHERE r.reports_to=l.id AND r.state<>'closed')
              -- And while a notice to it waits to be told (a withdrawal it must hear of, from dispatch end, Undo or a person's
              -- change on Projects): it is woken and told first, then closed by a later pass. Not for ever: a notice older
              -- than half an hour (dispatch paused or off that long) no longer keeps it open.
              AND NOT EXISTS(SELECT 1 FROM dispatch_log n WHERE n.kind='notice' AND n.lead=l.id AND n.told_at IS NULL AND n.closed_at IS NULL
                AND n.at>now()-interval '30 minutes')
              -- And while an agent-filed bug approved on its own and eligible waits in its project (migration 119), when
              -- admission can hand it this lead later in this pass (it is routable and accepts tickets), with every other one
              -- waiting. A lead that could not take it (its thread settled, say) closes as before, and the bug waits for the
              -- next lead. One its lead gave back is the orchestrator's, and keeps no lead open.
              AND NOT EXISTS(SELECT 1 FROM dispatch_candidates(@c) x JOIN work_approvals a ON a.id=x.approval
                WHERE x.project_id=l.project_id AND a.source='filed' AND NOT x.given_back
                  AND EXISTS(SELECT 1 FROM dispatch_routable_leads r WHERE r.id=l.id AND r.accepts))
              AND NOT l.id=ANY(@follow)
            """, ct, ("c", connection), ("follow", follow));
    }

    // ---- leads ----

    // A lead whose launch was sent: started (running), refused (closed, its approvals given back) or, when its outcome is
    // unknown or it failed after it was sent, held with its approvals, never launched twice.
    async Task FollowLead(Guid principal, Connection connection, DispatchLead lead, CancellationToken ct)
    {
        var action = await runtime.Agents.Action(lead.Request!.Value, ct);
        if (action is null) return;
        var thread = action.Receipt?["threadId"]?.GetValue<string>();
        if (thread is not null && action.State is AgentAction.Confirmed or AgentAction.Requested or AgentAction.Queued)
        {
            await Started(connection, lead, thread, ct);
            return;
        }
        if (action.State is AgentAction.Refused || action.State == AgentAction.Failed && action.SentAt is null)
        {
            await Refused(principal, lead, action, ct);
            return;
        }
        var why = action.State switch
        {
            AgentAction.Failed => $"The lead's launch failed after it was sent ({action.Code}): settle it (dispatch bind or dispatch end) before its tickets go elsewhere.",
            AgentAction.Unknown => "T3's answer to the lead's launch was lost: its tickets stay with it, never launched twice, until its session is found or a person ends it.",
            _ => null,
        };
        if (why is not null) await store.Hold(lead.Id, why, ct);
    }

    // A lead T3 started: running, and when it was launched off the first target of its order, a move that brings it back.
    async Task Started(Connection connection, DispatchLead lead, string thread, CancellationToken ct)
    {
        await store.LeadStarted(lead.Id, thread, ct);
        await LaunchMove(connection, thread, "lead", await Models.LeadPin(lead.ProjectId, ct), lead.Provider, lead.Model, lead.Effort, ct);
    }

    // T3 refused a lead's launch: nothing started. A refusal in usage-limit words limits that model (until a guessed reset),
    // so the next pick passes over it; one for the model options it sent passes its target over until the pool is saved
    // again, and tells the operator once (docs/dev/model-pool.md, A refused launch). Either way the lead is closed and its
    // approvals are given back. The lead records the pick before the launch so recovery marks the same target.
    async Task Refused(Guid principal, DispatchLead lead, AgentAction action, CancellationToken ct)
    {
        var why = action.Reason ?? action.Code;
        if (lead.Provider is { } provider && lead.Model is { } model && (T3Runtime.UsageWords(action.Reason) || T3Runtime.UsageWords(action.Code)))
        {
            var (until, guesses) = ModelPool.Guess(await Models.LimitOf(lead.Connection, provider, model, ct), time.GetUtcNow());
            await Models.Limit(lead.Connection, provider, model, null, until, "guess", guesses, null, null, "refused", null, ct);
            runtime.ForgetOffer(lead.Connection);
            why = $"T3 refused the lead's launch on {model}, out of usage ({why}); the next pick passes over it.";
        }
        else if (action.Code == T3Runtime.OptionsRefused && lead.PickedTarget is { } name && lead.Provider is { } on && lead.Model is { } onModel)
        {
            await Models.PassOver(lead.Connection, new(name, on, null, onModel, lead.Effort, lead.PickedOption, lead.PoolRevision), ct);
            why = $"T3 refused the model options sent by the lead's launch on {name}. Check its option and effort, then save the pool.";
        }
        // A mode above the sign-in's level (a project rule's lower mode, sent since Rhythm can't know whether the sign-in
        // covers it): already in Rhythm's words, naming the level it needs.
        else if (action.Code == T3Client.ModeRefused && action.Reason is { } words) why = words;
        else why = $"T3 refused the lead's launch: {why}";
        await GiveBack(principal, lead, why, ct);
    }

    // A lead that will not run: closed, and its approvals given back for the next pass.
    async Task GiveBack(Guid principal, DispatchLead lead, string why, CancellationToken ct)
    {
        await store.CloseLead(lead.Id, why, ct);
        foreach (var a in await store.Approvals(lead.Id, ct)) await store.Unhand(principal, a.Ticket, why, ct);
        await store.Log(principal, lead.Connection, "released", why, new JsonObject { ["lead"] = lead.Id.ToString("D") }, ct, lead: lead.Id);
    }

    // A lead is launched on the first target of the pool its project's lead pin allows that has usage now; none, and it
    // waits (still launching) with why and until when. retryUnknown: a launch whose answer was lost, sent again exactly
    // as it was (T3 dedupes it by its request id).
    internal async Task<bool> LaunchLead(Guid principal, Connection connection, DispatchLead lead, List<string> notes, CancellationToken ct,
        bool retryUnknown = false)
    {
        await using var hold = await store.WakeLock(connection.Id, lead.Id.ToString("D"), ct);
        if (hold is null) return false;
        var recorded = await runtime.Agents.Action(lead.Request!.Value, ct);
        if (recorded?.Receipt?["threadId"]?.GetValue<string>() is { } existingThread &&
            recorded.State is AgentAction.Confirmed or AgentAction.Requested or AgentAction.Queued)
        {
            await Started(connection, lead, existingThread, ct);
            return true;
        }
        // The send marker commits before the network call. A process killed there cannot mark the result unknown. Holding
        // this lead's launch lock proves that the original sender has left.
        if (retryUnknown && recorded is { State: AgentAction.Requested, SentAt: not null, Receipt: null })
        {
            await runtime.Agents.Settle(recorded.Id, AgentAction.Unknown, null, "interrupted", "The original launch has no recorded answer.", ct);
            recorded = await runtime.Agents.Action(recorded.Id, ct);
        }
        var reconcile = retryUnknown && recorded?.State == AgentAction.Unknown;
        if (!reconcile && recorded is not null && (recorded.SentAt is not null || !recorded.Open)) return false;
        // A launch asking for Full access under a sign-in below it is not sent (T3 would refuse it): the lead waits, its
        // tickets with it, with why, said once; a sign-in again at Full access launches it on the next pass.
        if (T3Runtime.HeldLaunch(connection, (await store.Mode(lead.ProjectId, ct)).Mode) is { } held)
        {
            if (await store.LeadHeldForSignIn(lead.Id, held, ct)) notes.Add($"lead {lead.Id:D}: {held}");
            return false;
        }
        try
        {
            PickedTarget target;
            var retryEstimate = false;
            var pin = await Models.LeadPin(lead.ProjectId, ct);
            if (reconcile && lead.Provider is not null && lead.Model is not null)
                target = new(lead.PickedTarget ?? "recorded", lead.Provider, null, lead.Model, lead.Effort,
                    lead.PickedTarget is null ? (await runtime.Offer(connection, [], ct)).Instance(lead.Provider)?.Model(lead.Model)?.Option : lead.PickedOption,
                    lead.PoolRevision);
            else
            {
                var (pool, offer) = await Models.Pool(runtime, connection, ct);
                pool = AccountRouting.Scope(pool, offer, lead.ProjectId, "lead", choice: await Models.Choice(lead.Id, false, ct));
                var at = time.GetUtcNow();
                var pick = ModelPool.PickForWork(pool, offer, await Models.Limits(connection.Id, ct), "lead", pin, at, out retryEstimate);
                if (pick.Target is null)
                {
                    var reason = pick.Until is { } until
                        ? $"Waits for a model until {ModelPool.Clock(until, runtime.Zone, at)}: {(pin is { Require: true } ? $"it requires {pin.Name}, out of usage" : "every target it may use is out of usage")}"
                        : $"Waits for a model: {pick.Reason}";
                    await store.LeadWaiting(lead.Id, reason, pick.Until, ct);
                    notes.Add($"lead {lead.Id:D}: {reason}");
                    return false;
                }
                target = pick.Target;
                await Models.Picked(lead.Id, target, ct, pick.Reason);
                lead = lead with { Provider = target.Instance, Model = target.Model, Effort = target.Effort, PickedTarget = target.Name,
                    PickedOption = target.Option, PoolRevision = target.PoolRevision };
                await store.LeadWaiting(lead.Id, null, null, ct);
            }
            var (mode, _) = await store.Mode(lead.ProjectId, ct);
            if (await store.Settings(connection.Id, ct) is not { Mode: DispatchSettings.On } k) return false;
            var approvals = await store.Approvals(lead.Id, ct);
            var tickets = await store.Tickets([.. approvals.Select(a => a.Ticket)], ct);
            var goals = await store.Goals([.. approvals.Select(a => a.Ticket)], ct);
            var ready = approvals.Where(a => tickets.TryGetValue(a.Ticket, out var t) && t.Grant == a.Grant && !t.Blocked && t.State == "ready"
                && t.Assignee is null && t.ClaimLabel is null).ToArray();
            if (ready.Length == 0)
            {
                if (approvals.Count == 0 && !reconcile) await store.CloseLead(lead.Id, "It was handed no ticket before its launch.", ct);
                return false;
            }
            var workspace = lead.BaseRef is null ? null : new JsonObject { ["type"] = "worktree", ["baseRef"] = lead.BaseRef, ["startFromOrigin"] = lead.FromOrigin };
            // It also learns of the tickets handed to it that wait on other work, each with what it waits on.
            var behind = await WaitingOf(approvals, tickets, ct);
            var brief = Brief(k, lead, await Lines(connection, ready, tickets, ct), mode, await store.Ship(lead.ProjectId, ct), runtime.Zone, time.GetUtcNow(), behind,
                await store.HardRules(lead.ProjectId, ct), goals, await store.StandingWords(ct));
            {
                var (current, catalog) = await Models.Pool(runtime, connection, ct);
                var allowed = AccountRouting.Scope(current,catalog,lead.ProjectId,"lead",choice:await Models.Choice(lead.Id,false,ct));
                var confirmed = ModelPool.PickForWork(allowed,catalog,await Models.Limits(connection.Id,ct),"lead",pin,time.GetUtcNow(),out _);
                if (allowed.Bounded && (confirmed.Target?.Instance != target.Instance || confirmed.Target.Model != target.Model || confirmed.Target.Effort != target.Effort))
                {
                    await store.LeadWaiting(lead.Id, "The recorded launch target is unavailable under the current Lead row. " + confirmed.Reason, null, ct);
                    return false;
                }
            }
            if (retryEstimate && !await Models.TryLimitedTarget(connection.Id, target, ct)) return false;
            var action = await runtime.LaunchFor(principal, connection, lead.T3Project!, lead.Title, brief, lead.Request.Value, ct, target.Selection(), mode, workspace, reconcile,
                maxMessage: T3Runtime.MaxBrief + T3Runtime.MaxStanding);
            // The brief names these tickets: their arrivals are told.
            await using (var db = await store.Source.OpenConnectionAsync(ct))
                await DispatchStore.Write(db, """
                    UPDATE dispatch_log SET told_at=now() WHERE kind='notice' AND event='arrival' AND lead=@l AND ticket=ANY(@t) AND told_at IS NULL AND closed_at IS NULL
                    """, ct, ("l", lead.Id), ("t", ready.Select(a => a.Ticket).Concat(behind.Select(w => w.Ticket)).ToArray()));
            if (action.State == AgentAction.Refused)
                await Refused(principal, lead, action, ct);
            else if (action.State is AgentAction.Confirmed or AgentAction.Requested or AgentAction.Queued && action.Receipt?["threadId"]?.GetValue<string>() is { } thread)
            {
                await Started(connection, lead with { Provider = target.Instance, Model = target.Model, Effort = target.Effort }, thread, ct);
                return true;
            }
            else if (action.State is AgentAction.Unknown or AgentAction.Failed)
                await store.Hold(lead.Id, "The lead's launch was not confirmed: its tickets stay with it until its session is found (dispatch bind) or it is ended.", ct);
        }
        catch (ConnectorRefused e)
        {
            if (!reconcile) await GiveBack(principal, lead, e.Message, ct);
            notes.Add(e.Message);
        }
        return false;
    }

    // ---- admission ----

    async Task<(int Handed, int Waiting)> Dispatch(Guid principal, DispatchSettings k, Connection connection, List<string> notes, CancellationToken ct)
    {
        var handed = 0;
        await using var db = await store.Source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await DispatchStore.Write(db, "SELECT pg_advisory_xact_lock(hashtextextended('rhythm-dispatch:'||@c::text,0))", ct, ("c", connection.Id));
        try { await DispatchStore.Write(db, "SELECT dispatch_fenced(@c,true)", ct, ("c", connection.Id)); }
        catch (Npgsql.PostgresException e) when (e.SqlState == "22023") { return (0, 0); }
        var candidates = await DispatchStore.Rows(db, """
            SELECT c.ticket,c.approval,c.project_id,c.project,c.grant_id,c.revision,
              ARRAY(SELECT substr(t,12) FROM memories m,unnest(m.tags) t WHERE m.id=c.ticket AND t LIKE 'lead-scope:%') AS scopes,
              (SELECT a.source='filed' FROM work_approvals a WHERE a.id=c.approval) AS filed,
              (SELECT a.goal FROM work_approvals a WHERE a.id=c.approval) AS goal
            FROM dispatch_candidates(@c) c WHERE NOT c.given_back
            """, ct, ("c", connection.Id));
        if (candidates.Count > 0)
            await DispatchStore.Write(db, "SELECT dispatch_lock_tickets(@t)", ct, ("t", candidates.Select(c => (Guid)c!["ticket"]!).ToArray()));
        var leads = await DispatchStore.Rows(db, """
            SELECT l.id,l.project_id,l.scope,l.state,coalesce(l.observed_mode,l.requested_mode) AS mode,
              (SELECT x.project_lead FROM dispatch_leads x WHERE x.id=l.id) AS project_lead FROM dispatch_routable_leads l
            WHERE l.connection_id=@c AND l.accepts
            """, ct, ("c", connection.Id));
        var waitingProjects = new HashSet<Guid>();
        // A ticket approved while it waited on one lead's work, finished since, goes to that lead (Tickets that wait on others).
        var follows = (await Following(db, connection.Id, ct)).Where(f => !f.Item.Waits).ToDictionary(f => f.Item.Ticket, f => f.Lead);
        foreach (var c in candidates.OfType<JsonObject>())
        {
            var ticket = (Guid)c["ticket"]!;
            var project = (Guid)c["project_id"]!;
            // Read again under the ticket's lock: still a candidate.
            if ((await DispatchStore.Rows(db, "SELECT 1 FROM dispatch_candidates(@c) WHERE ticket=@t AND NOT given_back", ct, ("c", connection.Id), ("t", ticket))).Count == 0) continue;
            var (ceiling, _) = await store.Mode(project, ct);
            var fits = leads.OfType<JsonObject>().Where(l => (Guid)l["project_id"]! == project
                && !Lower(ceiling, (string?)l["mode"] ?? "full-access")).ToArray();
            var scopes = c["scopes"]!.AsArray().Select(s => (string)s!).ToArray();
            Guid? lead = scopes.Length switch
            {
                1 => fits.Where(l => (string?)l["scope"] == scopes[0]).ToArray() is [var one] ? (Guid)one["id"]! : null,
                0 => fits is [var only] && string.IsNullOrEmpty((string?)only["scope"]) ? (Guid)only["id"]! : null,
                _ => null,
            };
            if (follows.TryGetValue(ticket, out var followed)) lead = followed;
            // An agent-filed bug approved on its own (migration 117) goes to a lead the project has: the one that fits, else
            // its project lead, together with every other one waiting (migration 119: no cap, no queue). With none it waits
            // approved, and no lead is launched or asked of the orchestrator for it. One its lead gave back is the
            // orchestrator's like any other (the request below stays open for it).
            var filed = (bool?)c["filed"] == true;
            if (filed && lead is null && fits.FirstOrDefault(l => (bool?)l["project_lead"] == true) is { } projectLead) lead = (Guid)projectLead["id"]!;
            // A goal's piece (migration 134) goes to the lead its goal is handed to, read now (the goal may have been handed
            // earlier in this pass), while that lead fits; until then it waits approved, and its goal's own request to the
            // orchestrator stands for it.
            var piece = c["goal"] is JsonValue ? (Guid?)(Guid)c["goal"]! : null;
            if (piece is { } goal)
                lead = await DispatchStore.GoalLead(db, goal, ct) is { } goalLead && fits.Any(l => (Guid)l["id"]! == goalLead) ? goalLead : null;
            if (lead is { } chosen && await DispatchStore.Hand(db, principal, ticket, chosen, "admit", ct)) handed++;
            else if (!filed && piece is null) waitingProjects.Add(project);
        }
        handed += (await HandWaiting(db, principal, connection.Id, null, "admit", ct)).Count;
        // One open request to the orchestrator per project whose approvals wait for a lead, closed once none waits.
        var unhanded = await DispatchStore.Rows(db, """
            SELECT project_id,(array_agg(approval ORDER BY handed_at NULLS FIRST))[1] AS oldest,(array_agg(ticket ORDER BY handed_at NULLS FIRST))[1] AS ticket
            FROM dispatch_candidates(@c) x WHERE x.given_back OR NOT EXISTS(SELECT 1 FROM work_approvals a WHERE a.id=x.approval AND a.source IN ('filed','goal')) GROUP BY project_id
            """, ct, ("c", connection.Id));
        var waiting = 0;
        foreach (var u in unhanded.OfType<JsonObject>())
        {
            var project = (Guid)u["project_id"]!;
            waiting++;
            if ((await DispatchStore.Rows(db, """
                SELECT 1 FROM dispatch_log WHERE kind='notice' AND event='request' AND connection_id=@c AND closed_at IS NULL AND detail->>'project'=@p::text
                """, ct, ("c", connection.Id), ("p", project))).Count > 0) continue;
            var n = Convert.ToInt64((await DispatchStore.Rows(db, """
                SELECT count(*) AS n FROM dispatch_log WHERE kind='notice' AND event='request' AND connection_id=@c AND detail->>'project'=@p::text
                """, ct, ("c", connection.Id), ("p", project)))[0]!["n"]!.GetValue<long>());
            var id = await DispatchStore.Notice(db, connection.Id, "request", (Guid)u["ticket"]!, "orchestrator", null, null, null,
                $"request:{connection.Id:N}:{project:N}:{(Guid)u["oldest"]!:N}:{n}", ct);
            if (id is { } made) await DispatchStore.Write(db, "UPDATE dispatch_log SET detail=jsonb_build_object('project',@p::text) WHERE id=@id", ct, ("p", project), ("id", made));
        }
        await DispatchStore.Write(db, """
            UPDATE dispatch_log n SET closed_at=now() WHERE n.kind='notice' AND n.event='request' AND n.connection_id=@c AND n.closed_at IS NULL
              AND NOT EXISTS(SELECT 1 FROM dispatch_candidates(@c) x WHERE x.project_id::text=n.detail->>'project'
                AND (x.given_back OR NOT EXISTS(SELECT 1 FROM work_approvals a WHERE a.id=x.approval AND a.source IN ('filed','goal'))))
            """, ct, ("c", connection.Id));
        // One open notice per project while its approved work waits on another project's ticket.
        var dependent = await DispatchStore.Rows(db, $"SELECT DISTINCT project_id FROM ({DispatchStore.Dependencies}) d WHERE dispatch_connection_of(d.project_id)=@c",
            ct, ("c", connection.Id));
        foreach (var d in dependent.OfType<JsonObject>())
        {
            var project = (Guid)d["project_id"]!;
            if ((await DispatchStore.Rows(db, """
                SELECT 1 FROM dispatch_log WHERE kind='notice' AND event='dependency' AND connection_id=@c AND closed_at IS NULL AND detail->>'project'=@p::text
                """, ct, ("c", connection.Id), ("p", project))).Count > 0) continue;
            var n = (await DispatchStore.Rows(db, """
                SELECT count(*) AS n FROM dispatch_log WHERE kind='notice' AND event='dependency' AND connection_id=@c AND detail->>'project'=@p::text
                """, ct, ("c", connection.Id), ("p", project)))[0]!["n"]!.GetValue<long>();
            var id = await DispatchStore.Notice(db, connection.Id, "dependency", null, "orchestrator", null, null, null, $"dependency:{connection.Id:N}:{project:N}:{n}", ct);
            if (id is { } made) await DispatchStore.Write(db, "UPDATE dispatch_log SET detail=jsonb_build_object('project',@p::text) WHERE id=@id", ct, ("p", project), ("id", made));
        }
        await DispatchStore.Write(db, $"""
            UPDATE dispatch_log n SET closed_at=now() WHERE n.kind='notice' AND n.event='dependency' AND n.connection_id=@c AND n.closed_at IS NULL
              AND NOT EXISTS(SELECT 1 FROM ({DispatchStore.Dependencies}) d WHERE d.project_id::text=n.detail->>'project')
            """, ct, ("c", connection.Id));
        // Started work that lost its lead: the orchestrator routes it.
        await DispatchStore.Write(db, """
            SELECT dispatch_notice(g.connection_id,'missing_lead',g.item,'orchestrator',NULL,m.revision,NULL,
              'missing_lead:'||g.approval||':'||coalesce(g.lead::text,'none'),NULL,NULL,NULL)
            FROM dispatch_owner_gaps g JOIN memories m ON m.id=g.item WHERE g.connection_id=@c AND g.orchestrator IS NOT NULL
            """, ct, ("c", connection.Id));
        await tx.CommitAsync(ct);
        if (waiting > 0 && k.Orchestrator is null) notes.Add("Approved tickets wait for a lead and no orchestrator is set (rhythm dispatch orchestrator <thread>).");
        return (handed, waiting);
    }

    public static bool Lower(string? observed, string requested) =>
        observed is not null && Array.IndexOf(T3Runtime.RuntimeModes, observed) is var o && o >= 0 && o < Array.IndexOf(T3Runtime.RuntimeModes, requested);

    // Why a lead runs lower than it asked: T3 runs a launch at the mode it names or refuses it (T3 v0.1.13 resolveRuntimeMode),
    // so only a change in T3 after the launch lowers it.
    public const string LowerWords = "lower than requested: its mode was changed in T3 after Rhythm launched it";

    // The mode each running lead asked for beside the one observation saw: a lower one is a notice for a person, once per lead.
    async Task Modes(Connection connection, CancellationToken ct)
    {
        foreach (var (lead, _, requested, observed) in await store.LeadModes(connection.Id, ct))
        {
            if (observed is not null) await store.LeadMode(lead, requested, observed, ct);
            if (Lower(observed, requested))
                await store.Notice(connection.Id, "mode_capped", null, "person", lead, null,
                    $"The lead runs in {observed}, lower than the {requested} asked for: its mode was changed in T3 after Rhythm launched it.",
                    $"mode:{lead:N}", ct);
        }
    }

    // ---- what a lead is told ----

    // The worker target for each ticket, grouped: tickets with the same pick share one line; those no target may run now
    // wait (each approval records why and until when). A ticket's pin is its own, else its project's worker pin.
    public sealed record TicketLine(Guid Ticket, Guid Grant, PickedTarget? Target, string? Waiting, DateTimeOffset? Until);

    internal async Task<IReadOnlyList<TicketLine>> Lines(Connection connection, IReadOnlyList<DispatchApproval> approvals,
        IReadOnlyDictionary<Guid, DispatchTicket>? tickets, CancellationToken ct)
    {
        if (approvals.Count == 0) return [];
        tickets ??= await store.Tickets([.. approvals.Select(a => a.Ticket)], ct);
        var (pool, offer) = await Models.Pool(runtime, connection, ct, write: false);
        var limits = await Models.Limits(connection.Id, ct);
        var workers = await Models.ProjectWorkerPins(approvals.Select(a => a.ProjectId), ct);
        var now = time.GetUtcNow();
        var lines = new List<TicketLine>();
        foreach (var a in approvals)
        {
            var pin = Pin.ForWorker(tickets.TryGetValue(a.Ticket, out var t) ? t.Tags : [], workers.GetValueOrDefault(a.ProjectId));
            var scoped = AccountRouting.Scope(pool, offer, a.ProjectId, "worker", pin, await Models.Choice(a.Id, true, ct));
            var pick = ModelPool.Pick(scoped, offer, limits, "worker", pin, now);
            lines.Add(pick.Target is { } target ? new(a.Ticket, a.Grant, target, null, null)
                : new(a.Ticket, a.Grant, null, pick.Until is { } until ? $"Waits for a model until {ModelPool.Clock(until, runtime.Zone, now)}: {pick.Reason}" : $"Waits for a model: {pick.Reason}",
                    pick.Until));
        }
        return lines;
    }

    // The exact delegate_task target T3 takes ({providerInstanceId, model, options}).
    public static JsonObject DelegateTarget(PickedTarget target) => new()
    {
        ["providerInstanceId"] = target.Instance, ["model"] = target.Model,
        ["options"] = target.Effort is { } e && target.Option is { } o ? new JsonArray(new JsonObject { ["id"] = o, ["value"] = e }) : new JsonArray(),
    };

    // The ticket lines of a brief or a wake: grouped by their worker target, then those waiting for a model.
    public static string TicketLines(IReadOnlyList<TicketLine> lines, string project, TimeZoneInfo zone, DateTimeOffset now)
    {
        var b = new StringBuilder();
        var shown = 0;
        foreach (var group in lines.Where(l => l.Target is not null).GroupBy(l => DelegateTarget(l.Target!).ToJsonString()))
        {
            b.AppendLine($"Workers for these tickets run on {group.First().Target!.Name}: target {group.Key}.");
            foreach (var l in group)
            {
                if (shown++ >= BriefItems) continue;
                b.AppendLine($"- Ticket {l.Ticket:D}, approval {l.Grant:D}.");
            }
        }
        if (shown > BriefItems) b.AppendLine($"Read the rest in dispatch queue {project}.");
        var waiting = lines.Where(l => l.Target is null).ToArray();
        if (waiting.Length > 0)
        {
            var until = waiting.Select(w => w.Until).Where(u => u is not null).Max();
            b.AppendLine($"Tickets waiting for a model: {string.Join(", ", waiting.Select(w => w.Ticket.ToString("D")))}"
                + (until is { } u ? $" until {ModelPool.Clock(u, zone, now)}." : "."));
        }
        return b.ToString();
    }

    // Start fresh from Agent Team (docs/dev/agent-team.md, The agent's controls): the brief dispatch gives this thread, sent
    // as a fresh-context message, so it reloads its state from Rhythm. The orchestrator: its instructions, as every wake to it
    // carries them. A lead: its launch brief, for the unfinished tickets it leads now. Null for any other thread.
    public const string FreshLine = "Rhythm dispatch: a person started your session fresh from Agent Team, so your earlier context is cleared. Read your state again from Rhythm before you act.";

    public async Task<string?> FreshBrief(Connection connection, string thread, CancellationToken ct)
    {
        if (await store.Settings(connection.Id, ct) is not { } k) return null;
        if (k.Orchestrator == thread)
            return Capped($"{FreshLine}\nYou are this T3's orchestrator: read the waiting tickets, the current leads and the open escalations again (Projects through dashboard_data, rhythm dispatch queue <project>).\n{OrchestratorInstructions}");
        var lead = (await store.Leads(connection.Id, true, ct)).Where(l => l.Thread == thread).OrderBy(l => l.CreatedAt).FirstOrDefault();
        if (lead is null) return null;
        var approvals = await store.Approvals(lead.Id, ct);
        var tickets = await store.Tickets([.. approvals.Select(a => a.Ticket)], ct);
        var open = approvals.Where(a => tickets.TryGetValue(a.Ticket, out var t) && t.State is not ("done" or "cancelled")).ToArray();
        var behind = await WaitingOf(open, tickets, ct);
        var (mode, _) = await store.Mode(lead.ProjectId, ct);
        var standing = await store.StandingWords(ct);
        var brief = Brief(k, lead, await Lines(connection, [.. open.Where(a => behind.All(w => w.Ticket != a.Ticket))], tickets, ct), mode,
            await store.Ship(lead.ProjectId, ct), runtime.Zone, time.GetUtcNow(), behind, await store.HardRules(lead.ProjectId, ct),
            await store.Goals([.. open.Select(a => a.Ticket)], ct), standing);
        return Capped($"{FreshLine}\nRead each ticket you lead again with get, and its receipts, then carry on from where they say its work stands.\n\n{brief}",
            StandingCap(standing));
    }

    static string Capped(string text, int cap = T3Runtime.MaxBrief) => text.Length <= cap ? text : text[..cap];

    // The lead's brief: what it leads, its tickets with the target their workers run on, the rules every worker keeps and the
    // operator's brief. No ticket's words: the lead reads each ticket itself. rules: its project charter's Hard rules, word for
    // word, carried first so no cut at MaxBrief reaches them; goals: the goals it leads, with their numbers of done-lines;
    // standing: the standing rules for agents (migration 145), word for word right after the Hard rules, on top of MaxBrief.
    public static string Brief(DispatchSettings k, DispatchLead lead, IReadOnlyList<TicketLine> lines, string? runtimeMode, bool ship, TimeZoneInfo zone,
        DateTimeOffset now, IReadOnlyList<WaitingLine>? waiting = null, string? rules = null, IReadOnlyDictionary<Guid, int>? goals = null,
        string? standing = null)
    {
        var b = new StringBuilder();
        b.Append($"Rhythm dispatch: you lead approved work for the Rhythm project {lead.Project} (lead {lead.Id:D}).\n\n");
        b.Append(RulesBlock(rules));
        b.Append(StandingBlock(standing));
        b.AppendLine(LeadInstructions);
        if (ProjectLeadLine(lead) is { Length: > 0 } place) b.AppendLine(place);
        if (runtimeMode is not null) b.AppendLine($"Your runtimeMode is {runtimeMode}.");
        b.Append(TicketLines(lines, lead.Project, zone, now));
        b.Append(WaitingLines(waiting ?? [], lead.Project));
        b.Append(GoalLines(goals));
        b.Append("Rhythm chooses each thread's model from the owner's pool and pins. A session stopped on a usage limit is moved to another model and continued in place by Rhythm; never start a replacement. ");
        b.Append(LeadScope).Append(' ');
        b.Append(ShipRule(ship)).Append(' ');
        b.Append("Merge, deploy and publish only as the project's adopted rules allow. ");
        // One way to ask (docs/dev/agent-team.md#questions-in-a-thread).
        b.Append("Use report_work kind check only for something a person must run or try. A question is asked in a thread, never on a ticket or in a report: ");
        b.Append("whoever needs an answer asks one question at a time with their question tool (two to four short options, the recommended one first with \"(Recommended)\" after its label) and ends the turn; with no question tool, end the turn with the question as the last line, and it is answered in T3. ");
        b.Append("A worker's question ends your wait on it: answer it in the worker's thread (t3_pending_request) when it is yours to settle, and ask the owner in your own thread when it is not. The owner sees every question under Agent Team's Needs you, and the answer comes back into the thread that asked.");
        if (!string.IsNullOrWhiteSpace(k.Brief)) b.Append("\n\n").Append(k.Brief.Trim());
        return Capped(b.ToString(), StandingCap(standing));
    }
}
