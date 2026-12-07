using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Knowledge.Connectors;

// Wakes (docs/dev/dispatch.md, Notices and wakes): the notices of a T3 not told yet, one bounded message per thread a
// pass, named by kind, ticket and revision (never a ticket's words: the lead reads the ticket), sent under a request id
// made from the thread and the notices it names, so a lost answer is never sent again on its own. Not while an earlier
// action on the thread is open, its session is gone or the view is stale (the steer's own checks), not while it holds a
// question for the owner or waits on a model, and not within WakeEvery of the last wake unless it names an arrival or a
// stopped worker's move that background tasks hold (told at once).
public sealed partial class Dispatcher
{
    // One line of a wake: its kind, the ticket it names (if any), the revision, and Rhythm's own words for it.
    public sealed record WakeLine(string Kind, Guid? Ticket, int? Revision, string Text);

    internal async Task<int> Wake(Guid principal, Connection connection, List<string> notes, CancellationToken ct, string? onlyThread = null)
    {
        var woken = 0;
        var asking = runtime.Asking();
        var untold = await Current(connection.Id, ct);
        foreach (var group in untold.Where(n => n.Thread is not null).GroupBy(n => n.Thread!))
        {
            if (onlyThread is not null && group.Key != onlyThread) continue;
            // A thread that holds the owner's question: its notices wait until the question is gone.
            if (asking.Contains((connection.Id, group.Key))) continue;
            if (await Models.Waiting(connection.Id, group.Key, ct)) continue;
            await using var held = await store.WakeLock(connection.Id, group.Key, ct);
            if (held is null) continue;
            await store.ExpireWakes(connection.Id, group.Key, principal, 3 * WakeEvery, ct);
            // Read again under the lock: a competing pass may have told them meanwhile.
            var pending = (await Current(connection.Id, ct)).Where(n => n.Thread == group.Key).ToList();
            // An arrival can reach a busy lead. A ticket still blocked names its prerequisites instead of a worker
            // target. Once free, its unblocked notice needs a target just like an ordinary arrival.
            var lines = new Dictionary<long, TicketLine>();
            var (behind, starts) = await Starts(pending, ct);
            var arrivals = pending.Where(n => n.Event == "arrival" && n.Ticket is not null && !behind.ContainsKey(n.Id) || starts.Contains(n.Id)).ToArray();
            if (arrivals.Length > 0)
            {
                var approvals = await store.ApprovalsOf([.. arrivals.Select(n => n.Ticket!.Value)], ct);
                var picked = await Lines(connection, [.. approvals.Values], null, ct);
                foreach (var n in arrivals)
                {
                    // An unblocked notice whose approval is gone is told as before: the withdrawal is told on its own.
                    if (picked.FirstOrDefault(l => l.Ticket == n.Ticket) is not { } line) { if (n.Event == "arrival") pending.RemoveAll(x => x.Id == n.Id); continue; }
                    await store.Wait(principal, line.Ticket, line.Waiting, line.Until, ct);
                    if (line.Target is null) pending.RemoveAll(x => x.Id == n.Id);
                    else lines[n.Id] = line;
                }
            }
            // A full batch of older routine notices must not leave an arrival behind the ten-minute interval.
            // Keep the log order within the message and among notices with the same urgency.
            bool Arrival(DispatchNotice n) => n.Event == "arrival" || starts.Contains(n.Id);
            var named = pending.OrderByDescending(Arrival).Take(WakeMax).OrderBy(n => n.Id).ToArray();
            if (named.Length == 0) continue;
            // A checker's look in starts or holds a goal's work (migration 135): told at once, as an arrival is.
            if (!named.Any(n => Arrival(n) || Blocking(n) || n.Event == "looked") && await store.RecentWake(connection.Id, group.Key, principal, WakeEvery, ct)) continue;
            // Read again just before sending: a pause stops the wake.
            if (await store.Settings(connection.Id, ct) is not { Mode: DispatchSettings.On }) break;
            if (named.Any(n => n.Event is "supervision" or "alignment"))
            {
                try { named = [.. (await SupervisionWakes(connection, group.Key, named.ToList(), ct)).OrderBy(n => n.Id)]; }
                catch (Exception e) when (e is ConnectorRefused or RuntimeCallFailed)
                {
                    named = [.. named.Where(n => n.Event is not ("supervision" or "alignment"))];
                    notes.Add($"supervision waits: {e.Message}");
                }
                if (named.Length == 0) continue;
            }
            var attempts = await store.WakeAttempts(connection.Id, group.Key, principal, ct);
            var request = Guid.ParseExact(Convert.ToHexStringLower(SHA256.HashData(
                Encoding.UTF8.GetBytes($"wake/{connection.Id:D}/{group.Key}/{string.Join(",", named.Select(n => n.Id))}/{attempts}")))[..32], "N");
            try
            {
                var message = await Message(connection, named, lines, ct, behind);
                var supervised = named.Where(n => n.DeliveryAccount is not null).ToArray();
                var action = await runtime.SteerFor(principal, connection, group.Key, message, request, ct,
                    supervised.Length == 0 ? null : () => CheckSupervisedSend(connection, group.Key, supervised, ct));
                // Told only once a message actually went out and was not refused or failed.
                if (action.SentAt is null || action.State is AgentAction.Refused or AgentAction.Failed or AgentAction.Unknown)
                {
                    notes.Add($"wake {group.Key}: {action.Reason ?? action.Code ?? action.State}");
                    continue;
                }
                await store.Told([.. named.Select(n => n.Id)], ct);
                await store.Log(principal, connection.Id, "woken", $"Told {named.Length} notice(s).",
                    new JsonObject { ["thread"] = group.Key, ["notices"] = new JsonArray([.. named.Select(n => (JsonNode)n.Id)]), ["request"] = request.ToString("D") }, ct);
                woken++;
            }
            catch (ConnectorRefused e) { notes.Add($"wake {group.Key}: {e.Message}"); }
        }
        return woken;
    }

    // The untold notices that still say something true: one reaching nobody (its lead gone or closed) or no longer current
    // (an arrival whose approval moved on, an outcome replaced, a gap filled) is closed.
    async Task<IReadOnlyList<DispatchNotice>> Current(Guid connection, CancellationToken ct)
    {
        var untold = await store.Untold(connection, ct);
        // A notice to a lead that closed reaches nobody (an escalation it held went on first: MoveEscalations, once a pass).
        var stale = new HashSet<long>(untold.Where(n => n.Role == "lead" && (n.Lead is null || n.LeadState == DispatchLead.Closed)
            && !(n.Event == "conflict" || n.Event == "lead_escalation" && n.Detail?["from"] is not null)).Select(n => n.Id));
        await using (var db = await store.Source.OpenConnectionAsync(ct))
            foreach (var row in await DispatchStore.Rows(db, """
                SELECT n.id FROM dispatch_log n WHERE n.kind='notice' AND n.connection_id=@c AND n.told_at IS NULL AND n.closed_at IS NULL AND NOT CASE
                  WHEN n.event='arrival' THEN EXISTS(SELECT 1 FROM work_approvals a WHERE a.ticket=n.ticket AND a.withdrawn_at IS NULL AND a.lead=n.lead)
                  WHEN n.event IN ('team_check','missing_outcome','lead_escalation') THEN EXISTS(SELECT 1 FROM work_current_outcomes o
                    JOIN memory_work w ON w.memory_id=o.item WHERE o.item=n.ticket AND w.state IN ('ready','active','review')
                    AND (o.outcome IS NOT DISTINCT FROM n.outcome OR n.event IN ('team_check','lead_escalation') AND EXISTS(
                      SELECT 1 FROM work_receipts p WHERE p.id=n.outcome AND p.episode=o.episode)))
                  WHEN n.event='missing_lead' THEN EXISTS(SELECT 1 FROM dispatch_owner_gaps g WHERE g.item=n.ticket)
                  -- A release-call follow-up (149) while its ticket still has no call or a pending one.
                  WHEN n.event='followup' AND n.key LIKE 'release-call:%' THEN release_call_open(n.ticket)
                  -- A note (113) is told to the lead that works its ticket now, and to no lead it has left.
                  WHEN n.event='note' THEN n.lead IS NOT DISTINCT FROM work_owner_note_lead(n.ticket)
                  -- 106's rename message is no longer sent: migration 109 ran only once every one that could reach a thread was
                  -- told, so one left is closed.
                  WHEN n.event='upgrade' THEN false
                  ELSE true END
                """, ct, ("c", connection)))
                stale.Add((long)row!["id"]!);
        if (stale.Count > 0) await store.Close(stale, null, ct);
        // A note on a ticket its words left held for review waits, untold, until a person releases it: its lead could not
        // read the ticket (113).
        var held = new HashSet<long>();
        if (untold.Any(n => n.Event == "note" && !stale.Contains(n.Id)))
            await using (var db = await store.Source.OpenConnectionAsync(ct))
                foreach (var row in await DispatchStore.Rows(db, """
                    SELECT n.id FROM dispatch_log n JOIN memories m ON m.id=n.ticket WHERE n.kind='notice' AND n.event='note'
                      AND n.connection_id=@c AND n.told_at IS NULL AND n.closed_at IS NULL AND m.hold IS NOT NULL
                    """, ct, ("c", connection)))
                    held.Add((long)row!["id"]!);
        return [.. untold.Where(n => !stale.Contains(n.Id) && !held.Contains(n.Id) && (n.Role != "lead" || n.LeadState is DispatchLead.Running))];
    }

    // The message for one thread's notices, in Rhythm's own words.
    async Task<string> Message(Connection connection, IReadOnlyList<DispatchNotice> notices, IReadOnlyDictionary<long, TicketLine> picked, CancellationToken ct,
        IReadOnlyDictionary<long, IReadOnlyList<Guid>>? behind = null)
    {
        behind ??= new Dictionary<long, IReadOnlyList<Guid>>();
        var orchestrator = notices[0].Role == "orchestrator";
        var lines = new List<WakeLine>();
        var tickets = await store.Tickets([.. notices.Where(n => n.Ticket is not null).Select(n => n.Ticket!.Value).Distinct()], ct);
        var approvals = await store.ApprovalsOf([.. tickets.Keys], ct);
        // A goal's arrival and the end of its pieces are told in words of their own (migration 134).
        var goals = await store.Goals([.. tickets.Keys], ct);
        // A goal the checker looks at (migration 135) is told to ask for its looks.
        var looked = await store.Checked([.. goals.Keys], ct);
        foreach (var n in notices)
        {
            var t = n.Ticket is { } id ? tickets.GetValueOrDefault(id) : null;
            var grant = n.Ticket is { } g && approvals.TryGetValue(g, out var a) ? a.Grant : (Guid?)null;
            var doneLines = n.Ticket is { } gl && goals.TryGetValue(gl, out var count) ? count : (int?)null;
            var text = n.Event switch
            {
                "arrival" when doneLines is { } dl && picked.TryGetValue(n.Id, out var goalLine) && goalLine.Target is not null => GoalArrival(goalLine.Grant, dl, null, looked.Contains(n.Ticket!.Value)),
                "arrival" when doneLines is { } dl && behind.TryGetValue(n.Id, out var pieces) => GoalArrival(grant, dl, pieces, looked.Contains(n.Ticket!.Value)),
                "unblocked" when doneLines is not null && picked.TryGetValue(n.Id, out var close) && close.Target is { } closer => GoalFinished(close.Grant, closer.Name, looked.Contains(n.Ticket!.Value)),
                "looked" => LookedLine(n.Detail),
                "checker" => CheckerLine(n.Summary),
                "arrival" when picked.TryGetValue(n.Id, out var line) && line.Target is { } target =>
                    $"approved and handed to you (approval {line.Grant:D}). {ArrivalTiming} Its workers run on {target.Name}: target {DelegateTarget(target).ToJsonString()}.",
                "arrival" when behind.TryGetValue(n.Id, out var on) => BehindLine(grant, on),
                "unblocked" when picked.TryGetValue(n.Id, out var start) && start.Target is { } to =>
                    $"what it waited on is finished, so it can start now (approval {start.Grant:D}). {ArrivalTiming} Its workers run on {to.Name}: target {DelegateTarget(to).ToJsonString()}.",
                "supervision" or "alignment" => n.Summary!,
                "request" => await RequestText(connection, n, ct),
                "dependency" => await DependencyText(n, ct),
                "missing_lead" => $"it was started and has no lead now (approval {grant?.ToString("D") ?? "none"}). Route it to a current lead (route) or appoint one.",
                "pinned" => $"a thread on a model its pin {n.Summary} does not allow worked it: its claim ended and it is back in Ready. Give it to a worker on a target that satisfies {n.Summary}.",
                "note" when n.Ticket is { } noted => $"the owner added a note to ticket {noted:D}: read it again with get.",
                "limited" when Blocking(n) => BlockedLine(n.Detail!),
                "followup" when n.Detail?["releaseCall"] is JsonValue called => ReleaseCallLine((string?)called),

                "conflict" or "release" or "lead_unavailable" or "settled" => EscalationLine(n, orchestrator),
                "lead_escalation" when !orchestrator && n.Detail?["from"] is { } stuck =>
                    $"its lead {stuck}, which answers to you, could not resolve the gap or is unavailable. Read work.dispatch on Projects, resolve the blocker with that lead and preserve the existing authorization.",
                var kind => LeadLine(kind),
            };
            lines.Add(new(n.Event, n.Ticket, n.Revision ?? t?.Revision, text));
        }
        var ship = notices.FirstOrDefault(n => n.Ticket is not null)?.Ticket is { } first ? await store.ShipFor(first, ct) : null;
        var lead = notices.FirstOrDefault(n => n.Lead is not null)?.Lead is { } leadId ? await store.Lead(leadId, ct) : null;
        // Every wake to a lead carries its project charter's Hard rules, word for word, right after its first line, and the
        // standing rules for agents right after them (migration 145).
        var standing = !orchestrator && lead is not null ? await store.StandingWords(ct) : null;
        var message = WakeMessage(lines, ship, orchestrator, !orchestrator && lead is not null ? await store.HardRules(lead.ProjectId, ct) : null, standing);
        // An arrival, or the start of a ticket that waited, also carries the lead's other unstarted tickets (those that wait on
        // other work with what they wait on) and its instructions.
        if (!orchestrator && lead is not null && notices.Any(n => n.Event is "arrival" || n.Event == "unblocked" && picked.ContainsKey(n.Id)))
        {
            var approvals2 = await store.Approvals(lead.Id, ct);
            var states = await store.Tickets([.. approvals2.Select(x => x.Ticket)], ct);
            var unstarted = approvals2.Where(x => states.TryGetValue(x.Ticket, out var s) && s.State == "ready" && s.ClaimLabel is null && s.Branch is null).ToArray();
            var waiting = await WaitingOf(unstarted, states, ct);
            var current = await store.ProjectLead(connection.Id, lead.ProjectId, ct) is { State: not DispatchLead.Closed } open ? open.Id : (Guid?)null;
            message += $"\nProject {lead.Project}, lead {lead.Id:D}.\n"
                + TicketLines(await Lines(connection, [.. unstarted.Where(x => waiting.All(w => w.Ticket != x.Ticket))], states, ct), lead.Project, runtime.Zone,
                    time.GetUtcNow())
                + WaitingLines(waiting, lead.Project) + GoalLines(await store.Goals([.. approvals2.Select(x => x.Ticket)], ct)) + LeadInstructions
                + "\n" + ProjectLeadLine(lead, current, read: true);
        }
        if (orchestrator) message += "\n" + OrchestratorInstructions;
        return Capped(message, StandingCap(standing));
    }

    // An arrival's line for a ticket that waits on other work: what it waits on, and that Rhythm tells the lead when it can start.
    internal static string BehindLine(Guid? grant, IReadOnlyList<Guid> waitsOn) =>
        $"approved and handed to you (approval {grant?.ToString("D") ?? "none"}); it waits on {Joined(waitsOn)}. Rhythm tells you when it can start, with the target its workers run on; a claim on it before then is refused. {ArrivalTiming}";

    // Of a thread's notices: the arrivals whose ticket waits on other work, each with what it waits on (behind), and the
    // unblocked notices on a ticket its lead has not started (Ready, unclaimed, unassigned, in no lane, waiting on nothing
    // now), which start it (starts).
    async Task<(Dictionary<long, IReadOnlyList<Guid>> Behind, HashSet<long> Starts)> Starts(IReadOnlyList<DispatchNotice> pending, CancellationToken ct)
    {
        var behind = new Dictionary<long, IReadOnlyList<Guid>>();
        var starts = new HashSet<long>();
        var named = pending.Where(n => n.Ticket is not null && n.Event is "arrival" or "unblocked").ToArray();
        if (named.Length == 0) return (behind, starts);
        var states = await store.Tickets([.. named.Select(n => n.Ticket!.Value).Distinct()], ct);
        bool Free(Guid t, out DispatchTicket s) => states.TryGetValue(t, out s!) && s.State == "ready" && s.ClaimLabel is null && s.Branch is null;
        var on = await store.WaitsOn([.. named.Where(n => n.Event == "arrival" && Free(n.Ticket!.Value, out var s) && s.Blocked).Select(n => n.Ticket!.Value).Distinct()], ct);
        foreach (var n in named)
            if (n.Event == "arrival" && on.TryGetValue(n.Ticket!.Value, out var waits)) behind[n.Id] = waits;
            else if (n.Event == "unblocked" && Free(n.Ticket!.Value, out var s) && !s.Blocked && s.Assignee is null) starts.Add(n.Id);
        return (behind, starts);
    }

    async Task<string> RequestText(Connection connection, DispatchNotice n, CancellationToken ct)
    {
        await using var db = await store.Source.OpenConnectionAsync(ct);
        var project = (string?)n.Detail?["project"] is { } p && Guid.TryParse(p, out var id) ? id
            : n.Ticket is { } t ? (await store.Tickets([t], ct)).GetValueOrDefault(t)?.ProjectId : null;
        if (project is null) return "approved tickets wait for a lead.";
        var slug = (string?)(await DispatchStore.Rows(db, "SELECT slug FROM memory_projects WHERE id=@p", ct, ("p", project.Value))).FirstOrDefault()?["slug"] ?? "?";
        var waiting = await DispatchStore.Rows(db, "SELECT ticket,grant_id FROM dispatch_candidates(@c) WHERE project_id=@p LIMIT 30", ct, ("c", connection.Id), ("p", project.Value));
        var leads = await DispatchStore.Rows(db, "SELECT id,scope,state FROM dispatch_leads WHERE project_id=@p AND connection_id=@c AND state<>'closed' ORDER BY created_at",
            ct, ("p", project.Value), ("c", connection.Id));
        var text = $"project {slug}: approved tickets wait for a lead: "
            + (waiting.Count == 0 ? "none now" : string.Join(", ", waiting.Select(w => $"{(Guid)w!["ticket"]!:D} (approval {(Guid)w["grant_id"]!:D})")))
            + ". Current leads: " + (leads.Count == 0 ? "none" : string.Join(", ", leads.Select(l => $"{(Guid)l!["id"]!:D} ({(string?)l["scope"] ?? "unscoped"}, {(string)l["state"]!})"))) + ".";
        text += await BehindText(db, connection.Id, project.Value, ct);
        if (n.Summary is { } reason && n.Lead is { } from) text += $" {from:D} gave them back: {reason}";
        return text;
    }

    async Task<string> DependencyText(DispatchNotice n, CancellationToken ct)
    {
        await using var db = await store.Source.OpenConnectionAsync(ct);
        var project = (string?)n.Detail?["project"];
        var rows = await DispatchStore.Rows(db, $"SELECT * FROM ({DispatchStore.Dependencies}) d WHERE d.project_id::text=@p LIMIT 10", ct, ("p", project ?? ""));
        var slug = (string?)rows.FirstOrDefault()?["project"] ?? "?";
        return $"project {slug}: approved work waits on another project's ticket: "
            + string.Join("; ", rows.Select(r => $"{(Guid)r!["item"]!:D} waits on {(Guid)r["dependency"]!:D} ({(string)r["other_project"]!})"))
            + ". Coordinate it; the ticket stays blocked until its prerequisite is finished.";
    }

    // An escalation's line (docs/dev/dispatch.md, The project lead), from what its notice recorded: never more of the
    // lead's words than the notice's summary.
    internal static string EscalationLine(DispatchNotice n, bool orchestrator)
    {
        var d = n.Detail ?? [];
        var summary = (n.Summary ?? "no reason given").TrimEnd().TrimEnd('.');
        string Of(string key) => d[key]?.ToString() ?? "unknown";
        var escalation = d["escalation"] is { } e ? $" (escalation {e})" : "";
        // Why the project lead is unavailable, without the routing's own preamble.
        var why = Of("why") is var w && w.IndexOf(": ", StringComparison.Ordinal) is var cut and >= 0 ? w[(cut + 2)..] : Of("why");
        return n.Event switch
        {
            "settled" when (string?)d["by"] == "orchestrator" => $"the orchestrator settled a conflict: {summary}. Follow it.",
            "settled" => $"your project lead settled a conflict: {summary}. Follow it.",
            "conflict" when !orchestrator =>
                $"lead {Of("from")} raised a conflict with lead {Of("other")} in this project{escalation}: {summary}. Decide it and tell them with settle (escalation, decision, tell).",
            "conflict" => $"lead {Of("from")} ({Of("slug")}) raised a conflict with lead {Of("other")} ({d["otherSlug"]?.ToString() ?? Of("slug")}){escalation}: {summary}. Settle it (settle), or tell each lead in its thread.",
            "release" => $"lead {Of("from")} ({Of("slug")}) asks you to carry out a release step its project's policy reserves for you{escalation}: {summary}.",
            "lead_unavailable" when d["projectLead"] is { } pl =>
                $"project {Of("slug")}'s project lead {pl} is unavailable ({why}) and lead {Of("from")} raised a conflict with lead {Of("other")}{escalation}: {summary}. Replace the project lead (appoint with replaces {pl}) or settle it.",
            "lead_unavailable" =>
                $"project {Of("slug")} has no project lead yet and lead {Of("from")} raised a conflict with lead {Of("other")}{escalation}: {summary}. Settle it; the next lead appointed in the project becomes its project lead.",
            _ => "read the ticket.",
        };
    }

    // A lead taking back the ticket of a worker that stopped: while the worker's claim is live nobody else may claim or
    // report it (claim_work refuses), so a take-over waits for that claim to end; then its dispatch label is refused while
    // the ticket still names that worker, and a plain label is refused on handed work (migration 108).
    internal const string Recover = "While its worker's claim is live only that worker can report it: ask it in its thread (Rhythm moves and continues a worker stopped on a usage limit itself). Once that claim has ended, if your claim on it is refused as another worker's, clear its assignee with update_work (clear [\"assignee\"], at the revision you read), then claim it under your dispatch label.";

    // A limited notice that names the background tasks a stopped worker's move waits on (ModelMoves, TellBlocked).
    static bool Blocking(DispatchNotice n) => n.Event == "limited" && n.Detail?["blocking"] is JsonArray;

    // Its line: each task as T3 names it (its description, else its command; its kind and id), that the move goes ahead once
    // they end, and that Rhythm never stops one itself. Never a ticket's words.
    internal static string BlockedLine(JsonObject detail)
    {
        static string? Part(JsonNode? task, string name) => task?[name] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
        var tasks = (detail["blocking"] as JsonArray ?? []).Select(t => $"\"{Part(t, "description") ?? Part(t, "command") ?? "a task"}\" ({Part(t, "kind") ?? "task"} {Part(t, "taskId") ?? "?"})")
            .ToArray();
        var to = Part(detail, "to") is { } target ? $" to {target}" : "";
        var thread = Part(detail, "thread") is { } t ? $" (thread {t})" : "";
        var which = tasks.Length == 0 ? "background tasks T3 lists in its thread" : string.Join("; ", tasks);
        return $"its worker{thread} stopped on a usage limit, and its move{to} waits on {which}. A move to another account would cut them off, and Rhythm never stops one itself: stop them if the work can do without them (a long-running task such as an emulator never ends on its own), and the move goes ahead within a minute. Never start a replacement.";
    }

    internal static string LeadLine(string kind) => kind switch
    {
        "review" => "its closing report handed it to you for review. Read its receipts, then claim it with a dispatch label of your own (\"T3 dispatch/<approval>/<your short name> - <target name>\", naming the lane's branch) and verify it with report_work (kind receipt, verified), or send it back for rework in the same lane. Continue authorized QA, fixes and delivery under project policy; on a ticket with a model-require pin, rework goes to a worker on a target that satisfies the pin and ends in that worker's closing report, and you only verify it. Escalate only an outstanding decision that requires the owner.",
        "interrupted" => "work on it stopped before a closing report: a claim on it was released in its lane (a worker's, or one from before it was handed to you), or it was cancelled. Continue it, give it to another worker, or record why not. " + Recover,
        "withdrawn" => "its approval was withdrawn: stop work on it (cancel its worker's task if it has one: only you can) and continue the rest.",
        "moved" => "the orchestrator handed it to another lead: do not start it, and stop a worker you gave it to (only you can cancel its task).",
        "blocked" => "it now waits on other work: pause it and continue the rest.",
        "unblocked" => "it no longer waits on other work: check its approval and resume it.",
        "arrival" => "approved and handed to you: read the ticket and choose who works it.",
        "followup" => "a release follow-up is due: carry out the project's adopted release steps for it, or record why they wait.",
        "resume" => "Rhythm gave up continuing its session in place (dispatch moves says why): continue it in its own thread or record why not.",
        "limited" => "its worker stopped on a usage limit: Rhythm moves it to another model and continues it in place. Never start a replacement.",
        "owner_answer" => "the authenticated owner answered the check on Agent Team (Completed or Didn't work; get shows it in work.accountability). Resume the remaining authorized work in this lead thread.",
        "team_check" => "the team's scheduled check is due. Read the owner, trigger and next action in work.dispatch.outcome on Projects. Verify progress and continue: report_work with next and a new check_at, or verified.",
        "missing_outcome" => "the ticket is still open after the run. Check its criteria and applicable delivery, recover the work and report it with report_work: verified completion, next for a named team action and trigger, or a check for what a person must run. " + Recover,
        "lead_escalation" => "the accountable lead could not resolve the gap or is unavailable. Read work.dispatch on Projects, resolve the blocker with the original lead and preserve the existing authorization.",
        "note" => "the owner added a note to it: read it again with get.",
        _ => "read the ticket.",
    };

    public static string WakeMessage(IReadOnlyList<WakeLine> lines, bool? ship = null, bool orchestrator = false, string? rules = null, string? standing = null)
    {
        var b = new StringBuilder(orchestrator ? "Rhythm dispatch: new notices for you as the orchestrator.\n"
            : "Rhythm dispatch: new notices for work you lead. Read each ticket before acting.\n");
        if (!orchestrator) b.Append(RulesBlock(rules)).Append(StandingBlock(standing));
        if (lines.Any(r => r.Kind is "owner_answer" or "missing_outcome" or "team_check" or "review" or "followup" or "lead_escalation")) b.AppendLine(LeadScope);
        // Every wake that asks the lead to verify names its project's ship rule.
        if (ship is { } rule && lines.Any(r => r.Kind is "review" or "missing_outcome" or "team_check" or "owner_answer" or "lead_escalation")) b.AppendLine(ShipRule(rule));
        // A closing report and the minute pass both note a ticket in Review: the lead is told of it once. A line naming no
        // ticket (an escalation, a settle) is its own.
        foreach (var line in lines.Select((r, i) => (r, i)).GroupBy(x => x.r.Ticket is { } t ? $"{x.r.Kind}/{t:D}" : $"#{x.i}").Select(g => g.Last().r))
        {

            b.Append(line.Ticket is { } t ? $"- {line.Kind} on ticket {t:D}{(line.Revision is { } r ? $" at revision {r}" : "")}: " : $"- {line.Kind}: ").Append(line.Text).Append('\n');
        }
        return Capped(b.ToString(), StandingCap(orchestrator ? null : standing));
    }
}
