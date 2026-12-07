using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;

namespace Knowledge.Connectors;

// dispatch_handoff (docs/dev/dispatch.md, The hand-off tool): the orchestrator appoints, splits, routes and wakes leads
// and replaces a project lead; a lead gives tickets back (propose), raises a conflict (escalate) or ends a claim no live
// thread can use (recover, DispatchRecovery.cs), and a project lead settles one (settle). Who works a ticket is the
// lead's own choice, made with T3's delegate_task and never asked of Rhythm (D21). The caller is checked in T3 (its active
// run holds the exact call), the decision is recorded once under its id, and a retry answers what was recorded.
public sealed partial class Dispatcher
{
    public const int MaxChoiceChars = 8000, MaxTickets = 100;
    internal const string AwaitingSource = "Awaiting T3 source confirmation";
    const string NoExecutionOps = "A lead chooses who works a ticket without asking Rhythm since dispatch was rebuilt: delegate with delegate_task and the target your brief names, and the worker claims the ticket";

    static string Field(JsonObject choice, string key, int limit)
    {
        if (choice[key] is not JsonValue value || !value.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text)
            || text.Length > limit || text.Any(char.IsControl)) throw new ConnectorRefused($"Supply a valid {key}.");
        return text.Trim();
    }

    static string Explanation(JsonObject choice, string key) => Field(choice, key, MaxChoiceChars);

    static Guid Id(JsonObject data, string key) => Guid.TryParse(Field(data, key, 300), out var id) && id != Guid.Empty
        ? id : throw new ConnectorRefused($"Supply the {key} UUID from dispatch queue.");

    static Guid[] Tickets(JsonObject choice, bool required)
    {
        if (choice["tickets"] is null) return required ? throw new ConnectorRefused("Name the tickets by their ids (tickets).") : [];
        if (choice["tickets"] is not JsonArray { Count: <= MaxTickets } list) throw new ConnectorRefused($"tickets is an array of at most {MaxTickets} ticket ids.");
        var ids = list.Select(v => Guid.TryParse(v?.ToString(), out var id) && id != Guid.Empty ? id
            : throw new ConnectorRefused("Use the tickets' ids from dispatch queue.")).Distinct().ToArray();
        if (required && ids.Length == 0) throw new ConnectorRefused("Name the tickets by their ids (tickets).");
        return ids;
    }

    // The T3 that dispatches a project, by its slug: the one live connection whose mapping names it and that has settings.
    async Task<(DispatchSettings Settings, Connection Connection, string T3Project)> ProjectT3(string project, CancellationToken ct)
    {
        foreach (var k in await store.AllSettings(ct))
        {
            if (await connectors.Connection(k.Connection, ct) is not { } c || !c.Live) continue;
            var mapped = (c.Settings["projects"] as JsonObject ?? []).Where(x => (string?)x.Value?["collection"] == project).Select(x => x.Key).ToArray();
            if (mapped.Length == 1) return (k, c, mapped[0]);
            if (mapped.Length > 1) throw new ConnectorRefused("The project needs one T3 mapping.");
        }
        throw new ConnectorRefused("No T3 that dispatches maps this project.");
    }

    public async Task<JsonObject> Handoff(Guid caller, Guid decisionId, JsonObject choice, CancellationToken ct, Filer? filer = null)
    {
        var project = Field(choice, "project", 64);
        var op = Field(choice, "op", 20);
        if (op is "self" or "worker" or "attach") throw new ConnectorRefused(NoExecutionOps);
        var tickets = Tickets(choice, op is not ("assessment" or "appoint" or "escalate" or "settle" or "file" or "look" or "check" or "dispute"));
        var (k, connection, _) = await ProjectT3(project, ct);
        if (k.Mode != DispatchSettings.On) throw new ConnectorRefused("Dispatch is not on for this project's T3 now: try again once it is.");
        var readable = await ConnectorStatus.Readable(store.Source, caller, ct);
        if (readable is not null && !readable.Contains(connection.Subject)) throw new ConnectorRefused("This project's dispatch is unavailable.");
        await using var db = await store.Source.OpenConnectionAsync(ct);
        if (tickets.Length > 0)
        {
            var visible = await DispatchStore.Rows(db, """
                SELECT m.id FROM memories m JOIN memory_projects p ON p.id=m.project_id
                WHERE m.id=ANY(@ids) AND p.slug=@p AND (@all OR m.subject_id=ANY(@subjects))
                """, ct, ("ids", tickets), ("p", project), ("all", readable is null), ("subjects", readable?.ToArray() ?? []));
            if (visible.Count != tickets.Length) throw new ConnectorRefused("The selected tickets are unavailable in this project.");
        }
        var coordinator = op is "assessment" or "appoint" or "route" or "split" or "wake";
        string? actor;
        // The orchestrator settles an escalation that came to it without naming a lead of its own, and files with none.
        if (coordinator || op is "settle" or "file" && choice["lead"] is null) actor = k.Orchestrator;
        // The checker's findings come from the thread Rhythm started for the goal's running look (migration 135).
        else if (op == "check") actor = await CheckerThread(connection, choice, ct);
        else
        {
            var lead = await store.Lead(Id(choice, "lead"), ct);
            actor = lead is { State: not DispatchLead.Closed } && lead.Connection == connection.Id && lead.Project == project ? lead.Thread : null;
        }
        // A filing from anyone but the orchestrator or an open lead of the project is no agent's filing (op file).
        // A filing longer than T3's record of the call can hold whole could never be confirmed: refused before it is looked for.
        if (op == "file" && FiledChoiceTooLong(SentLength(choice)) is { } tooLong) throw new ConnectorRefused(tooLong);
        if (actor is null) throw new ConnectorRefused(op == "file" ? NotYoursToFile
            : op == "check" ? "No look of this goal is running on this project's T3 now: nothing was recorded."
            : coordinator || op == "settle" && choice["lead"] is null ? "No orchestrator thread is set for this T3." : "That lead is not an open lead of this project.");
        // The orchestrator's thread is usually idle when a lead acts, and T3 then shows it with no active run to read. For an
        // orchestrator's op that only ends the look at its thread: the lead's threads are still read below.
        bool called, idle = false;
        try { called = await runtime.CalledHandoff(connection, actor, decisionId, choice, ct); }
        catch (ConnectorRefused e) when (coordinator && e.Message == T3Runtime.NoActiveRun) { called = false; idle = true; }
        if (!called)
        {
            // An orchestrator's op that T3 shows in one of the project's lead threads instead: that lead could repeat it forever
            // and never confirm it, so it is refused, naming who sends it and what the lead asks for. Nothing is recorded,
            // and what a lead may do is unchanged.
            if (coordinator && await LeadThatCalled(connection, project, actor, decisionId, choice, ct) is { } sender)
                throw new ConnectorRefused(OrchestratorsOp(op, actor, sender.Id));
            // Shown nowhere, with the orchestrator idle: refused as before, saying who sends it. Nothing is recorded.
            if (idle) throw new ConnectorRefused($"{T3Runtime.NoActiveRun} {OnlyTheOrchestrator(op, actor)}");
            // Some providers publish the tool input only after its response. This read-only acknowledgement can then be
            // observed as a successful local call. Only a subsequent verified call may change anything.
            return new() { ["decisionId"] = decisionId, ["sourceConfirmed"] = false, ["status"] = AwaitingSource,
                ["detail"] = "Repeat the identical call now from the responsible thread in this active run. This response authorizes no work."
                    + (coordinator ? " " + OnlyTheOrchestrator(op, actor) : "")
                    + (op == "file" ? " If you are the orchestrator or this project's lead, repeat the identical call from your own thread; a worker tells its lead instead." : "") };
        }
        // Concurrent callers of one decision receive the same completed attempt; a lost connection releases this lock.
        await using var tx = await db.BeginTransactionAsync(ct);
        await DispatchStore.Write(db, "SELECT pg_advisory_xact_lock(hashtextextended(@key,0))", ct, ("key", $"dispatch-handoff/{decisionId:D}"));
        var decision = await Decide(decisionId, actor, choice, ct, filer);
        var answer = new JsonObject { ["decisionId"] = decisionId, ["sourceConfirmed"] = true };
        var named = decision["tickets"] is JsonArray chosen ? chosen.Select(t => (Guid)t!).ToArray() : tickets;
        if (op == "assessment")
        {
            answer["status"] = "Review recorded.";
            answer["finding"] = decision["finding"]?.DeepClone();
            if (decision["rule"] is { } rule) answer["rule"] = rule.DeepClone();
            await tx.CommitAsync(ct);
            return answer;
        }
        if (!coordinator)
        {
            var (said, detail) = op switch
            {
                "escalate" => Escalated(decision),
                "settle" => ("Settled: each lead named in tell is told.", (string?)null),
                "file" => (FiledWords(decision), null),
                "select" => decision["target"] is null ? ("Worker is waiting for an eligible account and model.", (string?)decision["reason"])
                    : ("Worker target resolved. Use the returned target to delegate this ticket.", null),
                "assign" => ("Worker assigned to this grant. The worker can now claim from its own thread.", null),
                "recover" => (RecoveredWords, null),
                "look" or "check" or "dispute" => (LookWords(op, decision), null),
                _ => ("Tickets given back: the orchestrator is asked to route them.", null),
            };
            answer["status"] = said;
            if (detail is not null) answer["detail"] = detail;
            if (op == "select")
            {
                foreach (var key in new[] { "target", "name", "reason" }) answer[key] = decision[key]?.DeepClone();
                // Keep the confirmed selection in the decision log. The catalog can be larger
                // than one log entry and a replay needs the currently available alternatives.
                var ticket = (await store.Tickets(named, ct)).GetValueOrDefault(named.Single());
                if (ticket?.ProjectId is Guid projectId)
                {
                    var (pool, offer) = await Models.Pool(runtime, connection, ct, write: false, requested: choice["selection"] as JsonObject);
                    var scoped = AccountRouting.Scope(pool, offer, projectId, "worker", Pin.Of(ticket.Tags), choice["selection"] as JsonObject);
                    answer["choices"] = ModelPool.SwitchChoices(scoped, offer, await Models.Limits(connection.Id, ct), time.GetUtcNow());
                }
            }
            if (op == "escalate") answer["recipient"] = decision["recipient"]?.DeepClone();
            // The claim it ended: its label, when it was taken and by which thread, never its id.
            if (op == "recover") answer["ended"] = decision["ended"]?.DeepClone();
            if (op is "look" or "check" or "dispute")
                foreach (var field in new[] { "goal", "look", "number", "state", "unchanged", "outcome", "findings", "lead", "cards", "finding", "card" })
                    if (decision[field] is { } value) answer[field] = value.DeepClone();
            answer["tickets"] = await store.Deliveries(named, ct);
            if (op == "file")
            {
                foreach (var field in new[] { "filed", "type", "state", "approved", "grant", "differs", "goal", "done_line", "source" }) answer[field] = decision[field]?.DeepClone();
                // Its links on save, now that the ticket and its record have committed (MemoryStore.CreateWorkIn draws none).
                if (filer?.Memories.Inference is { } inference && Guid.TryParse(decision["filed"]?.ToString(), out var filedTicket) && (bool?)decision["hold"] != true)
                    try { await inference.Run(filer.Caller, filedTicket, new MemoryCall("mcp", filer.Client), ct); }
                    catch (Exception e) when (e is not OperationCanceledException) { /* Links are a step of their own: the filing stands. */ }
                // A ticket that waits for the owner's Good to go has no approval yet: it is in Backlog, not withdrawn.
                if ((bool?)decision["approved"] != true)
                    foreach (var t in answer["tickets"]!.AsArray().OfType<JsonObject>()) t["delivery"] = "in Backlog, waiting for the owner's Good to go";
            }
            await tx.CommitAsync(ct);
            return answer;
        }
        var leadId = (Guid)decision["lead"]!;
        var row = await store.Lead(leadId, ct) ?? throw new ConnectorRefused("The recorded lead is unavailable.");
        var notes = new List<string>();
        var principal = await principals.System(PrincipalName, ct);
        if (row.State == DispatchLead.Launching && Launchable(connection, out _))
            await LaunchLead(principal, connection, row, notes, ct, retryUnknown: true);
        row = await store.Lead(leadId, ct) ?? row;
        if (row.State == DispatchLead.Running && row.Thread is not null)
        {
            try
            {
                await runtime.ObserveLead(connection, row, ct);
                if (op is "wake" or "route" && await Wake(principal, connection, notes, ct, row.Thread) > 0)
                    await runtime.ObserveLead(connection, row, ct);
            }
            catch (Exception e) when (e is ConnectorRefused or RuntimeCallFailed)
            { notes.Add("T3 read-back is pending. The run status is the last observation."); }
        }
        var status = await store.HandoffStatus(leadId, ct);
        foreach (var field in status) answer[field.Key] = field.Value?.DeepClone();
        if ((string?)status["thread"] is { } acknowledged) answer["link"] = T3Runtime.DeepLink(connection, acknowledged);
        answer["tickets"] = await store.Deliveries(named, ct);
        // The approved tickets handed with the chosen ones because they wait on them (Tickets that wait on others).
        if (decision["waiting"] is JsonArray waiting) answer["waiting"] = waiting.DeepClone();
        if (notes.FirstOrDefault() is { } note) answer["detail"] = note;
        await tx.CommitAsync(ct);
        return answer;
    }

    // How a lead reaches the orchestrator: a message to its thread. Said by the refusals that send a lead there.
    internal static string AskOrchestrator(string? orchestrator) =>
        $"message the orchestrator's thread{(orchestrator is null ? "" : $" ({orchestrator})")} with t3_thread_send, naming the tickets and why";

    // Who sends an orchestrator's op (appoint, split, route, wake, assessment), said wherever the sender is not yet known.
    internal static string OnlyTheOrchestrator(string op, string orchestrator) =>
        $"Only the orchestrator sends op {op}, from its own thread: a lead or worker does not repeat it, and asks the orchestrator instead: {AskOrchestrator(orchestrator)}.";

    // Said to a lead whose thread sent an op only the orchestrator sends (appoint, split, route, wake, assessment).
    internal static string OrchestratorsOp(string op, string orchestrator, Guid lead) =>
        $"Only the orchestrator sends dispatch_handoff op {op}. This call came from lead {lead:D}'s thread, so it can never be confirmed; nothing was recorded. Do not repeat it. "
        + (op is "wake" or "route"
            ? $"For a fresh arrival of your tickets (Rhythm picks their worker target again), ask the orchestrator: {AskOrchestrator(orchestrator)}. To see a ticket's current worker target yourself, use op select."
            : $"Ask the orchestrator for it: {AskOrchestrator(orchestrator)}.");

    // The open lead of this project whose own thread holds this exact call, the lead the choice names first. A thread T3
    // cannot show now (no active run, a failed read) holds no evidence, so it is passed over.
    async Task<DispatchLead?> LeadThatCalled(Connection connection, string project, string orchestrator, Guid decisionId, JsonObject choice, CancellationToken ct)
    {
        var named = choice["lead"] is JsonValue value && Guid.TryParse(value.ToString(), out var id) ? id : Guid.Empty;
        foreach (var lead in (await store.Leads(connection.Id, true, ct))
                     .Where(l => l.Project == project && l.Thread is { } thread && thread != orchestrator).OrderBy(l => l.Id == named ? 0 : 1))
            try { if (await runtime.CalledHandoff(connection, lead.Thread!, decisionId, choice, ct)) return lead; }
            catch (Exception e) when (e is ConnectorRefused or RuntimeCallFailed) { }
        return null;
    }

    // A decision, once under its id: a retry with the same actor and choice answers what was recorded (a refusal too);
    // another choice under the same id is refused. actor is the verified caller's thread (or the trusted operator's).
    public async Task<JsonObject> Decide(Guid id, string actor, JsonObject d, CancellationToken ct, Filer? filer = null)
    {
        var project = Field(d, "project", 64);
        var op = Field(d, "op", 20);
        if (op is "self" or "worker" or "attach") throw new ConnectorRefused(NoExecutionOps);
        if (op is not ("assessment" or "appoint" or "split" or "route" or "wake" or "propose" or "escalate" or "settle" or "file" or "select" or "assign" or "recover" or "look" or "check" or "dispute"))
            throw new ConnectorRefused("op is appoint, split, route, wake, propose, escalate, settle, file, select, assign, recover, look, check, dispute or assessment.");
        if (d.ToJsonString().Length > MaxChoiceChars) throw new ConnectorRefused($"A choice is at most {MaxChoiceChars} characters.");
        var (k, connection, t3Project) = await ProjectT3(project, ct);
        if (k.Mode != DispatchSettings.On) throw new ConnectorRefused("Dispatch is not on for this project's T3 now.");
        if (T3Runtime.Stale(connection, time.GetUtcNow()) || T3Runtime.Capabilities(connection)["launch"]?["supported"]?.GetValue<bool>() != true)
            throw new ConnectorRefused("The project needs one fresh, operating T3 mapping.");
        await using var db = await store.Source.OpenConnectionAsync(ct);
        string refusal;
        string? refusedDetail = null;
        await using (var tx = await db.BeginTransactionAsync(ct))
        {
            await DispatchStore.Write(db, "SELECT pg_advisory_xact_lock(hashtextextended('rhythm-dispatch:'||@c::text,0))", ct, ("c", connection.Id));
            await DispatchStore.Write(db, "SELECT dispatch_fenced(@c,true)", ct, ("c", connection.Id));
            var prior = (await DispatchStore.Rows(db, "SELECT actor,choice,result FROM dispatch_log WHERE kind='decision' AND decision=@id", ct, ("id", id))).FirstOrDefault();
            if (prior is not null)
            {
                if ((string?)prior["actor"] != actor || !JsonNode.DeepEquals(prior["choice"], d)) throw new ConnectorRefused("This decision id already names another choice.");
                var recorded = prior["result"]!.AsObject();
                return recorded["error"] is { } refused ? throw new ConnectorRefused((string)refused!) : recorded;
            }
            try
            {
                var result = await Choose(db, connection, k, t3Project, project, op, actor, id, d, ct, filer);
                // An appointment that replaces a project lead is one replace decision.
                await Record(db, connection.Id, id, op == "appoint" && result["replaced"] is not null ? "replace" : op, actor, d, result, project, ct);
                await tx.CommitAsync(ct);
                return result;
            }
            catch (ConnectorRefused e)
            {
                await tx.RollbackAsync(ct);
                refusal = e.Message;
                // A filing's refusal keeps the tickets it names beside its words (op file).
                refusedDetail = e.Data["detail"] as string;
            }
        }
        // A refused choice is kept, so a retry answers the same.
        await DispatchStore.Write(db, """
            INSERT INTO dispatch_log(kind,event,connection_id,decision,actor,choice,result,detail,mode)
            VALUES('decision','refused',@c,@id,@actor,@d::jsonb,jsonb_build_object('error',@why::text),jsonb_build_object('project',@p::text)||coalesce(@extra::jsonb,'{}'),
              (SELECT mode FROM dispatch_settings WHERE connection_id=@c))
            ON CONFLICT(decision) WHERE kind='decision' DO NOTHING
            """, ct, ("c", connection.Id), ("id", id), ("actor", actor), ("d", d.ToJsonString()), ("why", refusal), ("p", project), ("extra", refusedDetail));
        throw new ConnectorRefused(refusal);
    }

    static async Task Record(NpgsqlConnection db, Guid connection, Guid id, string op, string actor, JsonObject d, JsonObject result, string project, CancellationToken ct) =>
        await DispatchStore.Write(db, """
            INSERT INTO dispatch_log(kind,event,connection_id,decision,actor,choice,result,detail,mode)
            VALUES('decision',@op,@c,@id,@actor,@d::jsonb,@r::jsonb,jsonb_build_object('project',@p::text),(SELECT mode FROM dispatch_settings WHERE connection_id=@c))
            """, ct, ("op", op), ("c", connection), ("id", id), ("actor", actor), ("d", d.ToJsonString()), ("r", result.ToJsonString()), ("p", project));

    async Task<JsonObject> Choose(NpgsqlConnection db, Connection connection, DispatchSettings k, string t3Project, string project, string op, string actor,
        Guid id, JsonObject d, CancellationToken ct, Filer? filer = null)
    {
        var projects = await DispatchStore.Rows(db, "SELECT id FROM memory_projects WHERE slug=@s AND dispatch_connection_of(id)=@c", ct, ("s", project), ("c", connection.Id));
        if (projects.Count != 1) throw new ConnectorRefused(projects.Count == 0 ? "No such project on this T3." : "Two projects share this slug: dispatch can't tell them apart.");
        var projectId = (Guid)projects[0]!["id"]!;
        var principal = await principals.System(PrincipalName, ct);
        var (cap, _) = await store.Mode(projectId, ct);
        var live = (await DispatchStore.Rows(db, """
            SELECT id,thread,scope,state,accepts,coalesce(observed_mode,requested_mode) AS mode FROM dispatch_routable_leads WHERE project_id=@p AND connection_id=@c
            """, ct, ("p", projectId), ("c", connection.Id))).OfType<JsonObject>().ToArray();
        bool WithinCap(JsonObject lead) => !Lower(cap, (string?)lead["mode"] ?? "full-access");
        var orchestrating = op is "appoint" or "split" or "route" or "wake";
        if (orchestrating && k.Orchestrator != actor) throw new ConnectorRefused("Only the configured orchestrator appoints, splits, routes or wakes leads.");
        if (op == "escalate") return await Escalate(db, connection, projectId, project, actor, id, d, ct);
        if (op == "assessment") return await Assessment(db, connection, project, actor, d, ct);
        if (op == "settle") return await Settle(db, connection, k, projectId, project, actor, d, ct);
        if (op == "file") return await File(db, connection, k, projectId, project, actor, id, d, filer, ct);
        if (d.ContainsKey("selection") && op is not ("appoint" or "split" or "select"))
            throw new ConnectorRefused("A model selection belongs to appoint, split or a lead's select decision.");
        if (op == "select") return await SelectWorker(db, principal, connection, projectId, actor, d, ct);
        if (op == "assign") return await AssignWork(db, principal, connection, projectId, t3Project, actor, id, d, k.Orchestrator, ct);
        if (op == "recover") return await RecoverClaim(db, principal, connection, projectId, actor, d, ct);
        if (op == "look") return await Look(db, principal, connection, projectId, actor, d, ct);
        if (op == "check") return await Check(db, principal, projectId, actor, id, d, ct);
        if (op == "dispute") return await Dispute(db, principal, connection, projectId, actor, d, ct);
        var tickets = Tickets(d, op is not "appoint");
        // Replacing the project lead: the project's current project lead (or its newest, closed since), whose tickets the
        // new lead takes.
        DispatchLead? replaced = null;
        var moved = 0;
        var escalations = new List<Guid>();
        if (op == "appoint" && d["replaces"] is not null)
        {
            replaced = await store.ProjectLead(connection.Id, projectId, ct);
            if (replaced is null || replaced.Id != Id(d, "replaces")) throw new ConnectorRefused("Name the project's current project lead (replaces) from dispatch queue.");
            if (tickets.Length > 0) throw new ConnectorRefused("A replacement takes its project lead's tickets: name none (tickets).");
        }
        if (tickets.Length > 0) await DispatchStore.Write(db, "SELECT dispatch_lock_tickets(@t)", ct, ("t", tickets));
        var approvals = await DispatchStore.Rows(db, """
            SELECT a.ticket,a.id,a.lead,a.handed_at,w.state,dispatch_ineligible(a.ticket) AS ineligible,(memory_work_claim(a.ticket)).claim_id IS NOT NULL AS claimed,
              (work_lane_of(a.ticket)).id IS NOT NULL AS laned,l.state AS lead_state
            FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket LEFT JOIN dispatch_leads l ON l.id=a.lead
            WHERE a.ticket=ANY(@t) AND a.withdrawn_at IS NULL AND a.project_id=@p
            """, ct, ("t", tickets), ("p", projectId));
        if (approvals.Count != tickets.Length) throw new ConnectorRefused("A named ticket has no approval in force in this project.");
        bool Unstarted(JsonNode a) => (string?)a["state"] == "ready" && (bool?)a["claimed"] != true && (bool?)a["laned"] != true;

        if (op == "wake")
        {
            var destination = Id(d, "lead");
            if (!live.Any(l => (Guid)l["id"]! == destination && WithinCap(l))) throw new ConnectorRefused("Name the current lead and its approved tickets.");
            if (approvals.Any(a => (Guid?)a!["lead"] != destination)) throw new ConnectorRefused("The named tickets must still be handed to this lead.");
            foreach (var a in approvals)
                await DispatchStore.Notice(db, connection.Id, "arrival", (Guid)a!["ticket"]!, "lead", destination, null, null,
                    $"arrival:{(Guid)a["id"]!:N}:{destination:N}:{id:N}", ct);
            return new() { ["lead"] = destination, ["tickets"] = new JsonArray([.. tickets.Select(t => (JsonNode)t)]) };
        }
        if (op == "propose")
        {
            var reason = Explanation(d, "reason");
            var lead = Id(d, "lead");
            if (!live.Any(l => (Guid)l["id"]! == lead && (string?)l["thread"] == actor)) throw new ConnectorRefused("Only the current responsible lead can give its tickets back.");
            if (approvals.Any(a => (Guid?)a!["lead"] != lead || !Unstarted(a))) throw new ConnectorRefused("Give back only tickets handed to you and not started.");
            // Given back to the orchestrator: admission does not hand them straight back to this lead.
            foreach (var a in approvals) await DispatchStore.Unhand(db, principal, (Guid)a!["ticket"]!, reason, ct, hold: true);
            await DispatchStore.Write(db, """
                UPDATE dispatch_log SET closed_at=now() WHERE kind='notice' AND event='request' AND connection_id=@c AND closed_at IS NULL AND detail->>'project'=@p::text
                """, ct, ("c", connection.Id), ("p", projectId));
            // The reason uncut: dispatch_notice keeps its first 300 characters, never half of one.
            var notice = await DispatchStore.Notice(db, connection.Id, "request", tickets[0], "orchestrator", lead, null, reason,
                $"request:{id:N}", ct);
            if (notice is { } made)
                await DispatchStore.Write(db, "UPDATE dispatch_log SET detail=jsonb_build_object('project',@p::text) WHERE id=@n", ct, ("p", projectId), ("n", made));
            return new() { ["pending"] = "orchestrator", ["lead"] = lead, ["tickets"] = new JsonArray([.. tickets.Select(t => (JsonNode)t)]) };
        }

        Explanation(d, "reason");
        Guid destinationLead;
        if (op == "route")
        {
            destinationLead = Id(d, "lead");
            if (!live.Any(l => (Guid)l["id"]! == destinationLead && WithinCap(l)))
                throw new ConnectorRefused(await NotRoutable(db, connection.Id, projectId, destinationLead, live, cap, ct));
            if (approvals.Any(a => a!["lead"] is not null && (string?)a["lead_state"] != DispatchLead.Closed && !Unstarted(a)))
                throw new ConnectorRefused("A named ticket was started under another lead: only its own lead gives it back.");
        }
        else
        {
            if (op == "appoint" && replaced is null && live.Any(l => (bool?)l["accepts"] == true && WithinCap(l)))
                throw new ConnectorRefused("Route to the existing project lead or explicitly justify a split.");
            var scope = op == "split" ? Field(d, "scope", 64) : "";
            if (op == "split" && (!Regex.IsMatch(scope, "^[a-z0-9][a-z0-9-]{0,62}$") || live.Length == 0 || live.Any(l => (string?)l["scope"] == scope)))
                throw new ConnectorRefused("A split needs an existing lead and a distinct lead-scope tag.");
            if (op == "split")
            {
                Explanation(d, "otherOutcome");
                Explanation(d, "parallelBenefit");
                var candidates = live.Where(l => (bool?)l["accepts"] == true && WithinCap(l)).ToArray();
                var other = d["otherLead"] is null && candidates.Length == 1 ? (Guid)candidates[0]["id"]! : Id(d, "otherLead");
                var original = candidates.SingleOrDefault(l => (Guid)l["id"]! == other) ?? throw new ConnectorRefused("Name the current lead that owns the other workstream.");
                var existing = (string?)original["scope"];
                var otherScope = d["otherScope"] is null ? string.IsNullOrEmpty(existing) ? "primary" : existing : Field(d, "otherScope", 64);
                if (scope == otherScope || !Regex.IsMatch(otherScope, "^[a-z0-9][a-z0-9-]{0,62}$") || !string.IsNullOrEmpty(existing) && existing != otherScope
                    || live.Any(l => (Guid)l["id"]! != other && (string?)l["scope"] == otherScope))
                    throw new ConnectorRefused("Keep the other lead's distinct scope tag.");
                await DispatchStore.Write(db, "UPDATE dispatch_leads SET scope=@s WHERE id=@l", ct, ("s", otherScope), ("l", other));
            }
            if (approvals.Any(a => a!["lead"] is not null && (string?)a["lead_state"] != DispatchLead.Closed))
                throw new ConnectorRefused("A named ticket is handed to a lead already: route it instead.");
            var selection = await LeadSelection(connection, projectId, d, ct);
            var title = Field(d, "title", T3Runtime.MaxTitle);
            string? baseRef = d["baseRef"] is null ? null : Field(d, "baseRef", 180);
            if (baseRef is not null && (!Regex.IsMatch(baseRef, "^[A-Za-z0-9][A-Za-z0-9./_-]*$") || baseRef.Contains(".."))) throw new ConnectorRefused("Use the verified Git base ref.");
            destinationLead = Guid.NewGuid();
            await DispatchStore.Write(db, """
                INSERT INTO dispatch_leads(id,connection_id,project_id,t3_project,request,title,state,source,scope,base_ref,from_origin,requested_mode,model_choice)
                VALUES(@id,@c,@p,@t,gen_random_uuid(),@title,'launching','orchestrator',nullif(@s,''),nullif(@b,''),@origin,@cap,@choice::jsonb)
                """, ct, ("id", destinationLead), ("c", connection.Id), ("p", projectId), ("t", t3Project), ("title", title), ("s", scope), ("b", baseRef ?? ""),
                ("origin", (bool?)d["startFromOrigin"] ?? false), ("cap", cap), ("choice", selection?.ToJsonString()));
            if (replaced is not null)
            {
                // The new project lead takes the old one's open tickets (started ones too: their own lead changed) with every
                // approval waiting for a lead in the project. A lead launches only with a ticket it can start, so at least
                // one must be Ready, unclaimed and waiting on nothing.
                tickets = [.. (await DispatchStore.Rows(db, """
                    SELECT a.ticket FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket
                    WHERE a.lead=@o AND a.withdrawn_at IS NULL AND w.state NOT IN ('done','cancelled')
                    UNION SELECT ticket FROM dispatch_candidates(@c) WHERE project_id=@p
                    """, ct, ("o", replaced.Id), ("c", connection.Id), ("p", projectId))).Select(t => (Guid)t!["ticket"]!).Order()];
                if (tickets.Length > 0) await DispatchStore.Write(db, "SELECT dispatch_lock_tickets(@t)", ct, ("t", tickets));
                if ((await DispatchStore.Rows(db, $"""
                    SELECT 1 FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket
                    WHERE a.ticket=ANY(@t) AND a.withdrawn_at IS NULL AND {DispatchStore.StartableWork}
                    """, ct, ("t", tickets))).Count == 0)
                    throw new ConnectorRefused("The new project lead would have no ticket it can start (each one it would take is started, claimed or waiting on other work). "
                        + "Settle the escalation yourself (settle); if the project lead is gone for good, ask the owner to end it "
                        + $"(rhythm dispatch end {replaced.Id:D} --reason ...), after which its started tickets can be routed to a current lead; "
                        + "a Ready ticket approved in the project lets a replacement launch.");
                // The old project lead ends as dispatch end ends one (one open project lead a project, so it closes first):
                // its open launch settled as released, the escalations it holds sent on to the new project lead, untold.
                (moved, _) = await DispatchStore.Retire(db, principal, replaced.Id, $"replaced by {destinationLead:D}", destinationLead, "Replaced by the orchestrator", ct,
                    escalations: escalations);
                // The escalations that asked the orchestrator to replace it are the new project lead's now.
                var readdressed = await DispatchStore.Returned(db, """
                    UPDATE dispatch_log n SET to_role='lead',event='conflict',lead=@n,told_at=NULL,
                      detail=coalesce(n.detail,'{}'::jsonb)||jsonb_build_object('projectLead',@n::text,'forwardedFrom','orchestrator')
                    WHERE n.kind='notice' AND n.closed_at IS NULL AND n.to_role='orchestrator' AND n.event='lead_unavailable' AND n.connection_id=@c
                      AND n.detail->>'project'=@p::text AND n.key LIKE 'escalation:%'
                    RETURNING substring(n.key from 12)::uuid
                    """, ct, ("n", destinationLead), ("c", connection.Id), ("p", projectId.ToString("D")));
                moved += readdressed.Count;
                escalations.AddRange(readdressed.OfType<Guid>());
            }
            await DispatchStore.Relate(db, destinationLead, ct);
            if (replaced is not null)
                await DispatchStore.Write(db, "UPDATE dispatch_leads SET reports_to=@n WHERE reports_to=@o AND state<>'closed' AND id<>@n", ct,
                    ("o", replaced.Id), ("n", destinationLead));
            // An appointment with no tickets named takes every approval waiting for a lead in the project.
            else if (op == "appoint" && tickets.Length == 0)
            {
                tickets = [.. (await DispatchStore.Rows(db, "SELECT ticket FROM dispatch_candidates(@c) WHERE project_id=@p", ct, ("c", connection.Id), ("p", projectId)))
                    .Select(t => (Guid)t!["ticket"]!)];
                if (tickets.Length == 0) throw new ConnectorRefused("The project has no approved ticket waiting for a lead.");
                await DispatchStore.Write(db, "SELECT dispatch_lock_tickets(@t)", ct, ("t", tickets));
            }
        }
        if (op == "appoint" || op == "route" && live.Any(l => (Guid)l["id"]! == destinationLead && string.IsNullOrEmpty((string?)l["scope"])))
            await DispatchStore.Write(db, """
                UPDATE dispatch_leads SET accepts=(id=@l) WHERE project_id=@p AND connection_id=@c AND coalesce(scope,'')='' AND state<>'closed'
                """, ct, ("l", destinationLead), ("p", projectId), ("c", connection.Id));
        foreach (var ticket in tickets)
            if (!await DispatchStore.Hand(db, principal, ticket, destinationLead, replaced is null ? op : "route", ct))
                throw new ConnectorRefused("A selected ticket changed, was claimed or withdrawn.");
        // The approved tickets that wait only on work this lead holds now go to it with that work (docs/dev/dispatch.md,
        // Tickets that wait on others): named in the answer beside the tickets chosen, and in waiting.
        var behind = await HandWaiting(db, principal, connection.Id, destinationLead, replaced is null ? op : "route", ct);
        tickets = [.. tickets, .. behind];
        // A request answered: the next pass asks again if tickets still wait.
        await DispatchStore.Write(db, """
            UPDATE dispatch_log SET closed_at=now() WHERE kind='notice' AND event IN ('request','missing_lead') AND connection_id=@c AND closed_at IS NULL
              AND (detail->>'project'=@p::text OR ticket=ANY(@t))
            """, ct, ("c", connection.Id), ("p", projectId), ("t", tickets));
        var answer = new JsonObject { ["lead"] = destinationLead, ["count"] = tickets.Length, ["tickets"] = new JsonArray([.. tickets.Select(t => (JsonNode)t)]) };
        if (behind.Count > 0) answer["waiting"] = new JsonArray([.. behind.Select(t => (JsonNode)t)]);
        if (replaced is not null)
        {
            answer["replaced"] = replaced.Id;
            // How many escalations the new project lead now holds from the old one and from the orchestrator, and which
            // (each escalation's decision id; 098's escalations, which have none, are counted only).
            answer["escalationsMoved"] = moved;
            answer["escalations"] = new JsonArray([.. escalations.Distinct().Select(e => (JsonNode)e.ToString("D"))]);
        }
        return answer;
    }

    // ---- conflicts (docs/dev/dispatch.md, The project lead) ----

    // What a lead is told when its escalation is recorded, by where it went.
    static (string Status, string? Detail) Escalated(JsonObject decision) => (string?)decision["recipient"] switch
    {
        "owner" => ("Ask the owner", "Ask the owner in your own thread with your question tool and end your turn; the answer comes back into this thread."),
        "self" => ("You are this project's lead: decide it, and tell the other lead with settle", null),
        "project_lead" => ("Sent to your project lead", $"Lead {(Guid?)decision["projectLead"]:D} decides it and tells each lead concerned with settle; continue the rest of your work."),
        _ => ("Sent to the orchestrator", $"{(string?)decision["why"]}; continue the rest of your work."),
    };

    // A lead raises a conflict, a release step, or a decision for the owner: routed by DispatchRouting.Recipient, one
    // notice for the recipient (none for the owner or the caller itself), keyed by the decision so a retry writes nothing.
    async Task<JsonObject> Escalate(NpgsqlConnection db, Connection connection, Guid projectId, string project, string actor, Guid id, JsonObject d,
        CancellationToken ct)
    {
        var reason = Explanation(d, "reason");
        // The lead's words reach another agent: what is passed on (its first 300 characters) is screened as report lines are.
        try { await DispatchStore.Write(db, "SELECT work_line(to_jsonb(left(@r::text,300)),'reason',300,true)", ct, ("r", reason)); }
        catch (PostgresException e) when (e.SqlState == "22023")
        {
            throw new ConnectorRefused(e.MessageText.Contains("reads like instructions", StringComparison.Ordinal)
                ? "The reason reads like instructions to an AI client: say what conflicts or what step is needed, and why. Nothing was escalated."
                : e.MessageText.Replace("Nothing was reported", "Nothing was escalated"));
        }
        var about = Field(d, "about", 20);
        if (about is not ("conflict" or "release" or "owner")) throw new ConnectorRefused("about is conflict, release or owner.");
        var caller = await store.Lead(Id(d, "lead"), ct);
        if (caller is not { State: DispatchLead.Running } || caller.Connection != connection.Id || caller.ProjectId != projectId || caller.Thread != actor)
            throw new ConnectorRefused("Only an open lead of this project escalates, from its own thread.");
        var tickets = Tickets(d, false);
        if (tickets.Length > 0 && (await DispatchStore.Rows(db, "SELECT 1 FROM memories WHERE id=ANY(@t) AND project_id=@p", ct, ("t", tickets), ("p", projectId))).Count != tickets.Length)
            throw new ConnectorRefused("Name only this project's tickets (tickets).");
        DispatchLead? other = null;
        if (about == "conflict")
            other = d["other"] is JsonValue o && Guid.TryParse(o.ToString(), out var otherId) && otherId != Guid.Empty ? await store.Lead(otherId, ct) : null;
        var projectLead = await store.ProjectLead(connection.Id, projectId, ct);
        var seen = projectLead?.Thread is { } plThread ? await Seen(db, connection.Id, plThread, ct) : null;
        var canStart = projectLead is not { State: DispatchLead.Launching } || await DispatchStore.CanStart(db, projectLead.Id, ct);
        var holds = projectLead is not null && await DispatchStore.Holds(db, projectLead.Id, ct);
        var route = DispatchRouting.Recipient(caller, about, other, projectLead is null ? null : new(projectLead, seen, canStart, holds), time.GetUtcNow());
        if (route.Refusal is { } refused) throw new ConnectorRefused(refused);
        var result = new JsonObject
        {
            ["recipient"] = route.Recipient, ["why"] = route.Why, ["about"] = about, ["lead"] = caller.Id, ["other"] = other?.Id,
            ["projectLead"] = projectLead?.Id, ["tickets"] = new JsonArray([.. tickets.Select(t => (JsonNode)t)]),
        };
        // The project lead's own conflict is noted to itself, told already, so the settle it is told to make finds it.
        var self = route.Recipient == "self";
        if ((self ? "conflict" : route.Event) is { } kind)
        {
            var otherProject = other is null || other.ProjectId == projectId ? null : other.Project;
            var notice = await DispatchStore.Notice(db, connection.Id, kind, null, self ? "lead" : route.Role!, self ? caller.Id : route.To, null, reason,
                $"escalation:{id:D}", ct);
            if (self && notice is { } mine) await DispatchStore.Write(db, "UPDATE dispatch_log SET told_at=now() WHERE id=@n", ct, ("n", mine));
            if (notice is { } made)
            {
                await DispatchStore.Write(db, "UPDATE dispatch_log SET detail=@d::jsonb WHERE id=@n", ct, ("n", made), ("d", new JsonObject
                {
                    ["about"] = about, ["from"] = caller.Id, ["other"] = other?.Id, ["tickets"] = result["tickets"]!.DeepClone(), ["escalation"] = id,
                    ["project"] = projectId.ToString("D"), ["slug"] = project, ["otherSlug"] = otherProject, ["projectLead"] = projectLead?.Id, ["why"] = route.Why,
                }.ToJsonString()));
                result["notice"] = made;
            }
        }
        return result;
    }

    // Why a route to this lead is refused, with what to do (docs/dev/dispatch.md, Leads): a lead of this project's above its
    // permission mode, or one dispatch_routable_leads leaves out, named by its state or its thread's as T3 last showed it,
    // at the database's time (the view's).
    static async Task<string> NotRoutable(NpgsqlConnection db, Guid connection, Guid projectId, Guid lead, JsonObject[] live, string cap, CancellationToken ct)
    {
        if (live.FirstOrDefault(l => (Guid)l["id"]! == lead) is { } above)
            return DispatchRouting.AboveMode((string?)above["mode"] ?? "full-access", cap);
        var row = (await DispatchStore.Rows(db, $"""
            SELECT l.state,l.created_at,t.thread_id IS NULL AS unknown,t.gone_at IS NOT NULL AS gone,coalesce(t.archived,false) AS archived,
              coalesce(t.settled,false) AS settled,t.observed_at,t.status,t.collection IS DISTINCT FROM p.slug AS elsewhere,now() AS at,
              {DispatchStore.HoldsWork("l.id")} AS holds
            FROM dispatch_leads l JOIN memory_projects p ON p.id=l.project_id
            LEFT JOIN agent_threads t ON t.connection_id=l.connection_id AND t.thread_id=l.thread
            WHERE l.id=@l AND l.project_id=@p AND l.connection_id=@c
            """, ct, ("l", lead), ("p", projectId), ("c", connection))).FirstOrDefault();
        if (row is null) return DispatchRouting.NotALead;
        var thread = (bool)row["unknown"]! ? new DispatchRouting.ThreadSeen(true, false, false, false, null)
            : new DispatchRouting.ThreadSeen(false, (bool)row["gone"]!, (bool)row["archived"]!, (bool)row["settled"]!, (DateTimeOffset?)row["observed_at"]);
        return DispatchRouting.Unroutable((string)row["state"]!, (DateTimeOffset)row["created_at"]!, thread, (string?)row["status"], (bool)row["elsewhere"]!,
            (bool)row["holds"]!, (DateTimeOffset)row["at"]!) ?? DispatchRouting.CannotTakeWork + ".";
    }

    // What T3 last showed of a thread, for the routing's availability check.
    static async Task<DispatchRouting.ThreadSeen> Seen(NpgsqlConnection db, Guid connection, string thread, CancellationToken ct)
    {
        var t = (await DispatchStore.Rows(db, "SELECT gone_at IS NOT NULL AS gone,archived,settled,observed_at FROM agent_threads WHERE connection_id=@c AND thread_id=@t",
            ct, ("c", connection), ("t", thread))).FirstOrDefault();
        return t is null ? new(true, false, false, false, null)
            : new(false, (bool?)t["gone"] == true, (bool?)t["archived"] == true, (bool?)t["settled"] == true, (DateTimeOffset?)t["observed_at"]);
    }

    // The lead an escalation was routed to (or the orchestrator, for one routed to it) settles it: one settled notice to each
    // lead it names, the escalation's notice closed. The decision is a line of the project lead's own words, screened as
    // report lines are.
    async Task<JsonObject> Settle(NpgsqlConnection db, Connection connection, DispatchSettings k, Guid projectId, string project, string actor, JsonObject d,
        CancellationToken ct)
    {
        var escalation = Id(d, "escalation");
        var words = Field(d, "decision", 300);
        try { await DispatchStore.Write(db, "SELECT work_line(to_jsonb(@w::text),'decision',300,true)", ct, ("w", words)); }
        catch (PostgresException e) when (e.SqlState == "22023") { throw new ConnectorRefused(e.MessageText.Replace("Nothing was reported", "Nothing was settled")); }
        var notice = (await DispatchStore.Rows(db, """
            SELECT n.id,n.to_role,n.lead,n.closed_at IS NOT NULL AS closed,n.detail FROM dispatch_log n
            JOIN dispatch_log e ON e.kind='decision' AND e.event='escalate' AND e.decision=@e AND e.detail->>'project'=@p
            WHERE n.kind='notice' AND n.key='escalation:'||@e::text AND n.connection_id=@c
            """, ct, ("e", escalation), ("p", project), ("c", connection.Id))).FirstOrDefault()
            ?? throw new ConnectorRefused("Name an escalation of this project routed to you (escalation) from dispatch queue.");
        var routedTo = (string)notice["to_role"]!;
        Guid? by = null;
        if (routedTo == "lead")
        {
            var lead = d["lead"] is null ? Guid.Empty : Id(d, "lead");
            var settler = lead == Guid.Empty ? null : await store.Lead(lead, ct);
            if (settler is not { State: DispatchLead.Running } || settler.Id != (Guid?)notice["lead"] || settler.Thread != actor)
                throw new ConnectorRefused($"Only the lead the escalation is with settles it: lead {(Guid?)notice["lead"]:D} has it now.");
            by = settler.Id;
        }
        else if (d["lead"] is not null || k.Orchestrator != actor) throw new ConnectorRefused("The escalation is with the orchestrator now: only the orchestrator settles it.");
        if ((bool?)notice["closed"] == true) throw new ConnectorRefused("That escalation is settled or closed already.");
        if (d["tell"] is not JsonArray { Count: > 0 and <= MaxTickets } list) throw new ConnectorRefused("Name the leads to tell (tell), by their ids from dispatch queue.");
        var tell = list.Select(v => Guid.TryParse(v?.ToString(), out var x) && x != Guid.Empty ? x : throw new ConnectorRefused("Name the leads to tell (tell), by their ids from dispatch queue."))
            .Distinct().ToArray();
        // The leads of this project, and for a conflict across projects that came to the orchestrator, its other lead.
        var other = routedTo == "orchestrator" && Guid.TryParse((string?)notice["detail"]?["other"], out var o) ? o : Guid.Empty;
        var open = await DispatchStore.Rows(db, """
            SELECT id FROM dispatch_leads WHERE id=ANY(@l) AND state<>'closed' AND connection_id=@c AND (project_id=@p OR id=@o)
            """, ct, ("l", tell), ("c", connection.Id), ("p", projectId), ("o", other));
        if (open.Count != tell.Length) throw new ConnectorRefused("Tell only open leads of this project (tell).");
        foreach (var lead in tell)
        {
            var made = await DispatchStore.Notice(db, connection.Id, "settled", null, "lead", lead, null, words, $"settled:{escalation:D}:{lead:D}", ct);
            if (made is { } n)
                await DispatchStore.Write(db, "UPDATE dispatch_log SET detail=@d::jsonb WHERE id=@n", ct, ("n", n), ("d", new JsonObject
                    { ["escalation"] = escalation, ["by"] = by is null ? "orchestrator" : "project_lead", ["lead"] = by }.ToJsonString()));
        }
        await DispatchStore.Write(db, "UPDATE dispatch_log SET closed_at=now() WHERE id=@n AND closed_at IS NULL", ct, ("n", (long)notice["id"]!));
        var tickets = notice["detail"]?["tickets"] as JsonArray ?? [];
        return new() { ["escalation"] = escalation, ["by"] = by is null ? "orchestrator" : "project_lead", ["tell"] = new JsonArray([.. tell.Select(t => (JsonNode)t)]),
            ["tickets"] = tickets.DeepClone() };
    }
}

// Where a lead's escalation goes (docs/dev/dispatch.md, The project lead): one pure function of the caller, what it is
// about, the other lead it names, the project's project lead (its open one, else the newest, as T3 last showed its thread)
// and the time.
public static class DispatchRouting
{
    // What T3 last showed of a thread: unknown to Rhythm, gone, archived, settled, and when it was last observed.
    public sealed record ThreadSeen(bool Unknown, bool Gone, bool Archived, bool Settled, DateTimeOffset? ObservedAt);
    // CanStart: for a launching project lead, whether it holds a ticket its launch can start (it launches with none otherwise).
    // Holds: whether it holds an unfinished ticket (DispatchStore.HoldsWork), so a settled thread keeps it from nothing.
    public sealed record ProjectLeadSeen(DispatchLead Lead, ThreadSeen? Thread, bool CanStart = true, bool Holds = false);
    // recipient owner, self, project_lead or orchestrator; the notice's event, role and lead (none for owner and self); why;
    // or the refusal.
    public sealed record Route(string? Recipient, string? Event, string? Role, Guid? To, string? Why, string? Refusal = null);

    public static readonly TimeSpan Observed = TimeSpan.FromMinutes(5);
    public const string NameTheOther = "Name the other open lead (other) from dispatch queue";

    // Why a project lead cannot take a conflict now, or null when it can: closed or held; launching with no ticket it can
    // start (it never launches); its thread gone, archived, or settled while it holds no unfinished ticket (holds: a
    // message still reaches a settled thread); or not observed in the last five minutes. Launching with a ticket to start,
    // waiting for usage or holding a question for the owner is available: its notice waits for it.
    public static string? Unavailable(string state, ThreadSeen? thread, DateTimeOffset now, bool canStart = true, bool holds = false) => state switch
    {
        DispatchLead.Closed => "it is closed",
        DispatchLead.Held => "it is held: its launch outcome is uncertain",
        DispatchLead.Launching => canStart ? null : "it is launching with no ticket it can start",
        _ when thread is null || thread.Unknown => "T3 has not shown its thread",
        _ when thread.Gone => "its thread is gone from T3",
        _ when thread.Archived => "its thread is archived",
        _ when thread.Settled && !holds => "its thread is settled and it holds no unfinished ticket",
        _ when thread.ObservedAt is not { } seen || seen < now - Observed => "its thread was not observed in the last five minutes",
        _ => null,
    };

    // A route refused (docs/dev/dispatch.md, Leads): which state keeps the lead from new work, and what to do about it.
    public const string CannotTakeWork = "That lead cannot take work in this project";
    public const string NotALead = CannotTakeWork + ": it is not a lead of this project on this T3. Name one from dispatch queue.";
    static string Refused(string why, string todo) => $"{CannotTakeWork}: {why}. {todo}";
    const string AgainOrAppoint = "and route again, or appoint a new lead.";

    // A lead of the project running in a mode above the project's (T3's names for both).
    public static string AboveMode(string mode, string cap) =>
        Refused($"it runs in {T3Runtime.ModeLabel(mode) ?? mode}, above this project's {T3Runtime.ModeLabel(cap) ?? cap}", "Route to a lead within it, or appoint one.");

    // Why a lead of the project takes no new work, with what to do, or null when it does: the lead and its thread as
    // dispatch_routable_leads reads them (migration 123), the first that applies in this order. created: when the lead was
    // made (a running lead T3 has not shown yet takes work for five minutes); status: its thread's in T3; elsewhere: its
    // thread is in another T3 project; holds: an approval in force handed to it names a ticket not Done or Cancelled, so a
    // settled thread keeps it from nothing.
    public static string? Unroutable(string state, DateTimeOffset created, ThreadSeen? thread, string? status, bool elsewhere, bool holds, DateTimeOffset now)
    {
        if (state == DispatchLead.Launching) return null;
        if (state == DispatchLead.Closed) return Refused("it is closed", "Route to an open lead of this project, or appoint one.");
        if (state == DispatchLead.Held)
            return Refused("it is held: T3's answer to its launch was lost, and only the owner binds or ends it (rhythm dispatch bind or end)",
                "Route to another lead meanwhile, or appoint one.");
        if (state != DispatchLead.Running) return CannotTakeWork + ".";
        if (thread is null || thread.Unknown)
            return created > now - Observed ? null : Refused("T3 has not shown its thread in the five minutes since it launched",
                "Wait until dispatch queue shows it routable " + AgainOrAppoint);
        if (thread.Gone) return Refused("its T3 thread is gone from T3", "Route to another open lead, or appoint a new lead.");
        if (thread.Archived) return Refused("its T3 thread is archived", "Unarchive it in T3 (t3_thread_organize unarchive) " + AgainOrAppoint);
        if (elsewhere) return Refused("its T3 thread is in another T3 project", "Route to a lead of this project, or appoint one.");
        if (thread.ObservedAt is not { } seen || seen < now - Observed)
            return Refused("Rhythm has not seen its T3 thread in the last five minutes",
                "Check that T3 is reachable, wait until dispatch queue shows the lead routable " + AgainOrAppoint);
        if (status is "cancelled" or "rolled_back")
            return Refused($"its T3 thread is {(status == "cancelled" ? "cancelled" : "rolled back")}",
                "Send it a message in T3 to start a new turn " + AgainOrAppoint);
        if (thread.Settled && !holds)
            return Refused("its T3 thread is settled and it holds no unfinished ticket",
                "Unsettle its thread in T3 (t3_thread_organize unsettle) " + AgainOrAppoint);
        return null;
    }

    public static Route Recipient(DispatchLead caller, string about, DispatchLead? other, ProjectLeadSeen? projectLead, DateTimeOffset now)
    {
        if (about == "owner") return new("owner", null, null, null, "only the owner can decide it");
        if (about == "release") return new("orchestrator", "release", "orchestrator", caller.Id, "a release step the project's policy reserves for the orchestrator");
        if (about != "conflict") return new(null, null, null, null, null, "about is conflict, release or owner.");
        if (other is null || other.State == DispatchLead.Closed || other.Id == caller.Id) return new(null, null, null, null, null, NameTheOther);
        if (other.Connection != caller.Connection) return new("orchestrator", "conflict", "orchestrator", caller.Id, "the other lead runs on another T3");
        if (other.ProjectId != caller.ProjectId) return new("orchestrator", "conflict", "orchestrator", caller.Id, "the other lead leads another project");
        var pl = projectLead?.Lead;
        if (pl is { State: not DispatchLead.Closed } && pl.Id == caller.Id) return new("self", null, null, null, "you are this project's lead");
        if (pl is null) return new("orchestrator", "lead_unavailable", "orchestrator", caller.Id, "this project has no project lead yet");
        if (Unavailable(pl.State, projectLead!.Thread, now, projectLead.CanStart, projectLead.Holds) is { } why)
            return new("orchestrator", "lead_unavailable", "orchestrator", caller.Id, $"its project lead {pl.Id:D} is unavailable: {why}");
        return new("project_lead", "conflict", "lead", pl.Id, $"its project lead {pl.Id:D} decides it");
    }
}
