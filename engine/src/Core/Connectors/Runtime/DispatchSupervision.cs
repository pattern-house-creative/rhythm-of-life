using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;

namespace Knowledge.Connectors;

public sealed partial class Dispatcher
{
    internal const int ReviewSize = 12;
    const int ContactsPerPass = 4;
    // The most release-call follow-ups a project lead has waiting untold at once (migration 149): a backlog of Done tickets
    // with no public release call reaches it a batch at a time, never as a flood.
    internal const int ReleaseCallBatch = 10;

    // This pass produces ordinary durable notices, never an independent model call. The minute loop
    // can be re-entered by another engine. Hold the dispatch lock from evidence selection to enqueue.
    internal async Task Supervise(Connection connection, CancellationToken ct)
    {
        await ReleaseCalls(connection.Id, ct);
        await using var db = await store.Source.OpenConnectionAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var settings = (await DispatchStore.Rows(db, """
            SELECT review_minutes,review_next,orchestrator FROM dispatch_settings
            WHERE connection_id=@c AND mode='on' AND review_enabled AND orchestrator IS NOT NULL FOR UPDATE
            """, ct, ("c", connection.Id))).FirstOrDefault();
        if (settings is null) return;
        var work = await Work(db, connection.Id, ct);
        if (work.Count == 0) return;
        await RetireMoved(db, connection.Id, settings, work, ct);

        int contacts = 0;
        foreach (var row in work.Where(x => Problem(x) && (bool?)x["handoff"] == false))
        {
            if (await Contact(db, connection.Id, row, null, "health", ct)) contacts++;
            if (contacts >= ContactsPerPass) break;
        }
        foreach (var pair in Pairs(work))
        {
            if (contacts >= ContactsPerPass) break;
            if (await Contact(db, connection.Id, pair.Left, pair.Right, pair.Reason, ct)) contacts++;
            if (contacts < ContactsPerPass && await Contact(db, connection.Id, pair.Right, pair.Left, pair.Reason, ct)) contacts++;
        }

        if (work.All(w => (string?)w["health"] is "capacity" or "human" or "dependency" or "planned"))
        { await tx.CommitAsync(ct); return; }
        var now = time.GetUtcNow();
        var due = (DateTimeOffset?)settings["review_next"] ?? DateTimeOffset.MinValue;
        var alarm = string.Join("/", work.Where(Problem).Select(w => $"{w["grant_id"]}/{w["health"]}/{w["lead_run"]}")
            .Concat(Pairs(work).Select(p => $"{p.Left["grant_id"]}/{p.Right["grant_id"]}/{p.Reason}")));
        var fingerprint = HashReview(alarm);
        var last = (await DispatchStore.Rows(db, """
            SELECT detail,told_at,closed_at FROM dispatch_log WHERE connection_id=@c AND event='supervision' AND kind='notice'
            ORDER BY id DESC LIMIT 1
            """, ct, ("c", connection.Id))).FirstOrDefault();
        // There is at most one outstanding review. A material change can bring one forward. The wake path
        // still enforces its ten-minute cooldown and active turn, human, model and capacity guards.
        if (last is not null && last["closed_at"] is null && last["told_at"] is null) { await tx.CommitAsync(ct); return; }
        if (due > now && (alarm.Length == 0 || (string?)last?["detail"]?["alarm"] == fingerprint))
        { await tx.CommitAsync(ct); return; }

        var offset = ((int?)last?["detail"]?["offset"] + ReviewSize ?? 0) % work.Count;
        var id = await DispatchStore.Notice(db, connection.Id, "supervision", null, "orchestrator", null, null,
            "Review the current approved work.", $"supervision:{connection.Id}:{Guid.NewGuid()}", ct);
        await DispatchStore.Write(db, """
            UPDATE dispatch_log SET detail=jsonb_build_object('offset',@offset,'alarm',@alarm::text,'thread',@t::text) WHERE id=@id
            """, ct, ("offset", offset), ("alarm", fingerprint), ("t", (string)settings["orchestrator"]!), ("id", id));
        await DispatchStore.Write(db, "UPDATE dispatch_settings SET review_next=@next WHERE connection_id=@c", ct,
            ("next", now.AddMinutes((int)settings["review_minutes"]!)), ("c", connection.Id));
        await tx.CommitAsync(ct);
    }

    // A review interrupted by an account move (migration 148). A told review is bound to the account it was
    // prepared for, and Assessment accepts it only from that account. When the orchestrator's thread is observed on another
    // account after the review was told, while the review is still inside its window, the review is closed and the log says
    // why (supervision_retired). An observation from before the delivery never retires one. When its sampled tickets are not
    // all assessed and a review is still due, one fresh review is queued at once with the same rotation; its key names the
    // review it replaces, so it is queued once. The tickets already assessed under the grant they were sampled with stay out
    // of its sample (done, carried along a chain of moves). The wake path prepares it for the account the thread runs on
    // then, with the usual guards: a running turn, the ten-minute wake cooldown, a usage limit.
    static async Task RetireMoved(NpgsqlConnection db, Guid connection, JsonNode settings, List<JsonObject> work, CancellationToken ct)
    {
        var orchestrator = (string)settings["orchestrator"]!;
        var moved = (await DispatchStore.Rows(db, """
            SELECT n.id,n.detail,t.provider AS moved_to FROM dispatch_log n
            JOIN agent_threads t ON t.connection_id=n.connection_id AND t.thread_id=@t
            WHERE n.connection_id=@c AND n.kind='notice' AND n.event='supervision' AND n.closed_at IS NULL
              AND n.told_at>=now()-make_interval(mins=>@minutes) AND n.detail->>'thread'=@t AND n.detail->>'account' IS NOT NULL
              AND t.provider IS NOT NULL AND t.provider<>n.detail->>'account' AND t.observed_at>n.told_at
              AND t.observed_at>=now()-interval '5 minutes' AND t.gone_at IS NULL AND NOT t.archived
            ORDER BY n.id DESC
            """, ct, ("c", connection), ("t", orchestrator), ("minutes", (int)settings["review_minutes"]!))).OfType<JsonObject>().ToList();
        if (moved.Count == 0) return;
        var newest = moved[0];
        var review = (long)newest["id"]!;
        var detail = newest["detail"]!.AsObject();
        var (from, to) = ((string)detail["account"]!, (string)newest["moved_to"]!);
        var sample = detail["sample"] as JsonObject;
        var decided = (await DispatchStore.Rows(db, """
            SELECT d.result->'tickets' AS tickets FROM dispatch_log d
            WHERE d.connection_id=@c AND d.kind='decision' AND d.event='assessment' AND d.result->'review'=to_jsonb(@id::bigint)
            """, ct, ("c", connection), ("id", review))).OfType<JsonObject>().ToList();
        var assessed = decided.SelectMany(d => d["tickets"] as JsonArray ?? []).Select(t => t!.ToString()).ToHashSet(StringComparer.Ordinal);
        var complete = sample is not null && (sample.Count == 0 ? decided.Count > 0 : sample.All(p => assessed.Contains(p.Key)));
        var done = (detail["done"] as JsonObject)?.DeepClone().AsObject() ?? [];
        foreach (var (item, grant) in sample ?? [])
            if (assessed.Contains(item)) done[item] = grant?.DeepClone();
        var waits = work.All(w => (string?)w["health"] is "capacity" or "human" or "dependency" or "planned");
        long? fresh = null;
        if (!complete && !waits)
        {
            fresh = await DispatchStore.Notice(db, connection, "supervision", null, "orchestrator", null, null,
                "Review the current approved work.", $"supervision:{connection}:retired:{review}", ct);
            if (fresh is { } id)
                await DispatchStore.Write(db, """
                    UPDATE dispatch_log SET detail=jsonb_build_object('offset',@offset,'alarm',@alarm::text,'thread',@t::text,'replaces',@review,'done',@done::jsonb)
                    WHERE id=@id
                    """, ct, ("offset", (int?)detail["offset"] ?? 0), ("alarm", (string?)detail["alarm"]), ("t", orchestrator), ("review", review),
                    ("done", done.ToJsonString()), ("id", id));
        }
        var why = DispatchStore.Cut($"Review {review} retired: the orchestrator's thread moved from {from} to {to} "
            + (complete ? "after its assessments were all in, so no fresh review is needed."
                : waits ? "before its assessments were all in. Every ticket waits now, so no fresh review is due."
                : $"before its assessments were all in. A fresh review goes to {to}; the {assessed.Count} ticket(s) already assessed stand."));
        var ids = moved.Select(m => (long)m["id"]!).ToArray();
        await DispatchStore.Write(db, """
            UPDATE dispatch_log SET closed_at=now(),reason=@why,detail=detail||jsonb_build_object('retired',jsonb_build_object('to',@to::text,'fresh',@fresh::bigint))
            WHERE id=ANY(@ids) AND kind='notice' AND closed_at IS NULL
            """, ct, ("why", why), ("to", to), ("fresh", fresh), ("ids", ids));
        await DispatchStore.Write(db, """
            INSERT INTO dispatch_log(event,mode,reason,detail,connection_id)
            VALUES('supervision_retired',(SELECT mode FROM dispatch_settings WHERE connection_id=@c),@why,
              jsonb_build_object('thread',@t::text,'reviews',@ids,'from',@from::text,'to',@to::text,'fresh',@fresh::bigint),@c)
            """, ct, ("c", connection), ("why", why), ("t", orchestrator), ("ids", ids), ("from", from), ("to", to), ("fresh", fresh));
    }

    // The public release calls backstop (migration 149; docs/dev/dispatch.md, Release calls backstop), each pass while dispatch
    // is on, whether or not reviews are: a Done code ticket of a project that makes the calls, with no call or a pending one,
    // gets one follow-up (a followup notice) to its project lead, once a ticket and at most ReleaseCallBatch untold at a time;
    // a follow-up whose ticket's call is settled since is closed. A fault here is logged and leaves the rest of the pass alone.
    async Task ReleaseCalls(Guid connection, CancellationToken ct)
    {
        try
        {
            await using var db = await store.Source.OpenConnectionAsync(ct);
            await DispatchStore.Rows(db, "SELECT dispatch_release_calls(@c,@n) AS calls", ct, ("c", connection), ("n", ReleaseCallBatch));
        }
        catch (PostgresException e) { Console.Error.WriteLine($"The release-call backstop waits: {e.MessageText}"); }
    }

    // What a project lead is told of a release-call follow-up: its ticket is Done with no call, or with a pending one.
    internal static string ReleaseCallLine(string? called) =>
        (called == "pending" ? "its public release call is pending: settle it at your next batch (scrub and privacy check). "
            : "it is Done with no public release call: make one. ")
        + "Tag it public-release-ready (public-safe), public-release-private (it stays private) or public-release-pending (unclear), "
        + "and append one line to the ticket: \"Release call v1: <ready|private|pending>: <reason or evidence>\"; a pending one names "
        + "the open question, who settles it and the next step. A choice only the owner can make (whether it should be public at all) goes to "
        + "the owner as a decision under Needs you. Rhythm retires this follow-up once the call is ready or private.";

    // Said to an orchestrator that names a review retired by an account move (RetireMoved).
    internal static string RetiredWords(long review, long? fresh) =>
        $"Review {review} was retired when this thread moved to another account, so an assessment on it is not recorded. "
        + (fresh is { } next ? $"A fresh review, {next}, comes to this thread on its current account: record your assessments under it once it arrives."
            : "No fresh review follows: its tickets were all assessed, or every ticket waits now.");

    static string HashReview(string input) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)))[..32];
    static bool Problem(JsonObject row) => (string?)row["health"] is "stopped" or "stopped worker" or "idle without a next step";

    static async Task<List<JsonObject>> Work(NpgsqlConnection db, Guid connection, CancellationToken ct) =>
        (await DispatchStore.Rows(db, """
            SELECT w.*,ARRAY(SELECT d.id FROM memory_work_depends(w.item) d JOIN dispatch_supervision_work other
              ON other.item=d.id AND other.connection_id=w.connection_id) AS prerequisites
            FROM dispatch_supervision_work w WHERE w.connection_id=@c ORDER BY w.item
            """, ct, ("c", connection))).OfType<JsonObject>().ToList();

    static IEnumerable<(JsonObject Left, JsonObject Right, string Reason)> Pairs(List<JsonObject> work)
    {
        for (int i = 0; i < work.Count; i++)
            for (int j = i + 1; j < work.Count; j++)
                if (Relation(work[i], work[j]) is { } reason)
                    yield return (work[i], work[j], reason);
    }

    internal static string? Relation(JsonObject a, JsonObject b)
    {
        if (a["account"] is null || b["account"] is null || (Guid?)a["lead"] == (Guid?)b["lead"]) return null;
        static string[] Values(JsonObject item, string key) => (item[key] as JsonArray ?? []).Select(x => x!.ToString()).ToArray();
        var needs = Values(a, "prerequisites");
        var other = Values(b, "prerequisites");
        if (needs.Contains(b["item"]!.ToString()) || other.Contains(a["item"]!.ToString()) || needs.Intersect(other).Any()) return "ordering";
        if (a["branch"] is not null && (string?)a["project"] == (string?)b["project"] && (string?)a["branch"] == (string?)b["branch"]) return "checkout";
        if (Values(a, "artifacts").Intersect(Values(b, "artifacts")).Any()) return "overlap";
        return Values(a, "tags").Intersect(Values(b, "tags")).Any(v => v.StartsWith("component:", StringComparison.Ordinal)
            || v.StartsWith("migration:", StringComparison.Ordinal) || v.StartsWith("path:", StringComparison.Ordinal)
            || v.StartsWith("research:", StringComparison.Ordinal)) ? "overlap" : null;
    }

    // A rule finding (migration 145) is one contact per ticket, grant, lead and rule: the same rule found again tells its lead
    // nothing new, and the rule's heading and words, as the review judged them, are kept with the notice.
    static async Task<bool> Contact(NpgsqlConnection db, Guid connection, JsonObject row, JsonObject? peer, string finding, CancellationToken ct, bool assessed = false,
        StandingRules.Rule? rule = null)
    {
        var key = HashReview($"{row["grant_id"]}/{row["lead"]}/{finding}/{peer?["grant_id"]}/{peer?["lead"]}/{(finding == "health" ? row["progress"] : null)}"
            + (rule is null ? "" : $"/{rule.Heading.ToLowerInvariant()}"));
        var id = await DispatchStore.Notice(db, connection, "alignment", (Guid)row["item"]!, "lead", (Guid)row["lead"]!, (int)row["revision"]!,
            Finding(finding), $"alignment:{connection}:{key}", ct);
        if (id is null) return false;
        var detail = new JsonObject { ["finding"] = finding, ["assessed"] = assessed, ["grant"] = row["grant_id"]!.DeepClone(), ["peer"] = peer?["item"]?.DeepClone(),
            ["peerGrant"] = peer?["grant_id"]?.DeepClone(), ["peerLead"] = peer?["lead"]?.DeepClone() };
        if (rule is not null) { detail["rule"] = rule.Heading; detail["ruleWords"] = rule.Words; }
        await DispatchStore.Write(db, "UPDATE dispatch_log SET detail=@detail::jsonb WHERE id=@id", ct, ("detail", detail.ToJsonString()), ("id", id));
        return true;
    }

    static string Finding(string finding) => finding switch
    {
        "health" => "Check the stopped or idle session and the ticket's outstanding handoff.",
        "ordering" => "Compare prerequisite and release ordering.",
        "checkout" => "Two leads appear to be using the same project branch.",
        "overlap" => "Check overlapping components, files, migrations or research.",
        "plan" => "Reconcile the current plan with the ticket and its completion evidence.",
        "rule" => "Work on this ticket breaks one of the owner's standing rules for agents.",
        _ => "Reviewed; no lead contact needed.",
    };

    // What a lead is told of a rule finding (migration 145): the rule by its heading and its words, as the review judged them.
    internal static string RuleFinding(string heading, string words) =>
        $"A supervision review found that work on this ticket breaks the owner's standing rule \"{heading}\". Its words, as Rhythm holds them:\n"
        + $"--- Standing rule ---\n{words.TrimEnd()}\n--- end of Standing rule ---\n"
        + "Stop the step that breaks it, bring the work and any brief you gave its worker back within the rule, and record what changed on the ticket.";

    // A ticket can be sampled when its lead is observed (the view's account is set), whichever provider account
    // that lead runs on. A lead unobserved for five minutes, or one its live read did not confirm, is only counted.
    static JsonObject[] Observed(List<JsonObject> work) => [.. work.Where(w => w["account"] is not null)];

    static JsonObject[] ReviewSample(JsonObject[] observed, int offset) =>
        [.. Enumerable.Range(0, Math.Min(observed.Length, ReviewSize)).Select(i => observed[(i + offset) % observed.Length])];

    // standing: the standing rules for agents (migration 145), whose headings the review may name in a rule finding.
    internal static string ReviewMessage(List<JsonObject> work, int offset, long review, JsonObject[]? verified = null, string? standing = null)
    {
        var observed = Observed(work);
        var other = work.Count - observed.Length;
        var sample = verified ?? ReviewSample(observed, offset);
        var lines = sample.Select(w => $"{w["project"]} {w["item"]} r{w["revision"]}: {w["health"]}, "
            + $"{((bool)w["claimed"]! ? "claimed" : "unclaimed")}, progress {w["progress"]}, outcome {(string?)w["outcome"] ?? "none"}, "
            + $"{((bool)w["handoff"]! ? "pending handoff" : "no pending handoff")}.");
        return $"Review {review}: {observed.Length} authorized tickets with observed leads on any account, {other} counted only because their leads are unobserved or unconfirmed. "
            + "Check stalls, handoffs, settings, release evidence, rule breaches (work that breaks one of the owner's standing rules for agents, whatever a brief asked) and useful connections even between healthy leads. "
            + "Read only sampled tickets after verifying their grants. "
            + "Keep busy work and legitimate waits quiet. For a sampled ticket report dispatch_handoff op assessment with review (number), project (the ticket's), tickets [one], "
            + "finding healthy, plan, rule, overlap or ordering; rule also takes rule (the heading of the standing rule broken, word for word), and Rhythm sends its lead that rule's words; "
            + "overlap/ordering also take peer (another sampled ticket UUID, its lead on any account). Leads record any agreed sequencing in their own receipts. "
            + (StandingRules.Sections(standing).Count > 0 ? $"The standing rules by heading: {StandingRules.Headings(standing)}. "
                : "No standing rules for agents are set now, so no rule finding can be recorded. ")
            + "No scope or release changes.\n" + string.Join("\n", lines);
    }

    // Reconcile the recipient's account, the grants, assignments and counterparts just before making a message.
    // A newer observation never licenses forwarding an old snapshot.
    async Task<List<DispatchNotice>> SupervisionWakes(Connection connection, string thread, List<DispatchNotice> pending, CancellationToken ct)
    {
        var named = pending.Where(n => n.Event is "supervision" or "alignment").ToArray();
        if (named.Length == 0) return pending;
        pending.RemoveAll(n => n.Event is "supervision" or "alignment");
        var now = time.GetUtcNow();
        var seen = await runtime.Agents.Thread(connection.Id, thread, ct);
        if (seen?.Provider is null || seen.Model is null || seen.GoneAt is not null || seen.Archived || seen.ObservedAt < now.AddMinutes(-5)) return pending;
        if (ModelPool.LimitOn(await Models.Limits(connection.Id, ct), seen.Provider, seen.Model, now) is not null) return pending;
        var fresh = await runtime.ReadNow(connection, thread, ct);
        if (fresh?.Instance is null || fresh.Model is null || !fresh.AvailableForSupervision || fresh.Project != seen.Project || fresh.SnoozedUntil > now
            || ModelPool.LimitOn(await Models.Limits(connection.Id, ct), fresh.Instance, fresh.Model, now) is not null
            || runtime.Holding(connection.Id, thread)) return pending;
        await runtime.CheckRoleTarget(connection, thread, ct);
        await using var db = await store.Source.OpenConnectionAsync(ct);
        var work = await Work(db, connection.Id, ct);
        foreach (var n in named)
        {
            if (n.Event == "supervision")
            {
                if (work.All(w => (string?)w["health"] is "human" or "capacity" or "dependency" or "planned") || n.Detail?["thread"]?.ToString() != thread || (await store.Settings(connection.Id, ct))?.Orchestrator != thread)
                { await store.Close([n.Id], null, ct); continue; }
                if (fresh.ActiveRun is not null || Running.Contains(fresh.Status ?? "")) continue;
                var offset = (int?)n.Detail?["offset"] ?? 0;
                var sample = ReviewSample(Observed(work), offset);
                await ConfirmLeads(connection, work, sample, ct);
                // A fresh review after an account move (RetireMoved) leaves out what its retired review had assessed under the same grant.
                var done = n.Detail?["done"] as JsonObject;
                sample = [.. sample.Where(w => w["account"] is not null && (Guid?)done?[w["item"]!.ToString()] != (Guid)w["grant_id"]!)];
                var evidence = new JsonObject(sample.Select(w => KeyValuePair.Create(w["item"]!.ToString(), (JsonNode?)w["grant_id"]!.DeepClone())));
                await DispatchStore.Write(db, """
                    UPDATE dispatch_log SET detail=detail||jsonb_build_object('sample',@sample::jsonb,'account',@account::text)
                    WHERE id=@id AND told_at IS NULL
                    """, ct, ("sample", evidence.ToJsonString()), ("account", fresh.Instance), ("id", n.Id));
                var message = ReviewMessage(work, offset, n.Id, sample, await store.StandingWords(ct));
                if (n.Detail?["replaces"] is JsonValue replaced)
                    message += $" This review replaces review {replaced}, retired when this thread moved to another account: assessments recorded on it stand, and the tickets it had assessed are not listed again.";
                if (sample.Length == 0) message += $" Record this aggregate-only review with project {seen.Collection}, tickets [], finding healthy.";
                pending.Add(n with { Summary = message, DeliveryAccount = fresh.Instance,
                    NamedRelatedTickets = sample.Select(w => (Guid)w["item"]!).ToArray() });
                continue;
            }
            var row = work.Find(w => (Guid)w["item"]! == n.Ticket && (Guid)w["lead"]! == n.Lead && (Guid?)n.Detail?["grant"] == (Guid)w["grant_id"]!);
            var finding = (string)n.Detail!["finding"]!;
            var peer = work.Find(w => (Guid?)n.Detail["peer"] == (Guid)w["item"]! && (Guid?)n.Detail["peerGrant"] == (Guid)w["grant_id"]!
                && (Guid?)n.Detail["peerLead"] == (Guid)w["lead"]!);
            if (row is null || row["thread"]!.ToString() != thread || finding == "health" && !Problem(row)
                || n.Detail["peer"] is not null && (peer is null || (bool?)n.Detail["assessed"] != true && Relation(row, peer) != finding))
            { await store.Close([n.Id], null, ct); continue; }
            if ((string?)row["account"] != fresh.Instance || (string?)row["health"] is "human" or "capacity" or "unobserved") continue;
            if (finding == "health" && (fresh.ActiveRun is not null || Running.Contains(fresh.Status ?? ""))) continue;
            // The related ticket is named whatever account its lead runs on, once a live read confirms that lead.
            if (peer is not null) await ConfirmLeads(connection, work, [peer], ct);
            Guid? namedPeer = peer?["account"] is not null ? (Guid)peer["item"]! : null;
            var related = peer is null ? "" : namedPeer is not null ? $" Related approved ticket {namedPeer}."
                : " The related ticket's lead could not be confirmed just now, so it is not named here.";
            var found = finding == "rule" && n.Detail["rule"] is JsonValue heading && n.Detail["ruleWords"] is JsonValue words
                ? RuleFinding((string)heading!, (string)words!) : Finding(finding);
            pending.Add(n with { DeliveryAccount = fresh.Instance, NamedRelatedTickets = namedPeer is Guid item ? [item] : [],
                Summary = found + related + $" Current status: {row["health"]}. Check the live grant and evidence, coordinate through the responsible leads, and record any agreed next step on your original ticket." });
        }
        return pending;
    }

    // The final send binds the recipient to the prepared delivery account, and every named ticket to its current
    // grant and a confirmed lead on any account. A non-followed thread can pass the general role check, and a role
    // can permit several accounts.
    internal async Task CheckSupervisedSend(Connection connection, string thread, DispatchNotice[] notices, CancellationToken ct)
    {
        var account = notices[0].DeliveryAccount ?? throw new ConnectorRefused("The supervision account is unavailable.");
        var named = notices.SelectMany(n => n.NamedRelatedTickets).Distinct().ToArray();
        await using var db = await store.Source.OpenConnectionAsync(ct);
        if (named.Length > 0)
        {
            var related = (await DispatchStore.Rows(db, """
                SELECT item,thread,t3_project,account,model FROM dispatch_supervision_work
                WHERE connection_id=@c AND item=ANY(@items)
                """, ct, ("c", connection.Id), ("items", named))).OfType<JsonObject>().ToList();
            await ConfirmLeads(connection, related, related, ct);
            if (related.Count != named.Length || related.Any(w => w["account"] is null))
                throw new ConnectorRefused("The lead of a ticket named in this supervision message changed.");
        }
        var live = await runtime.ReadNow(connection, thread, ct);
        if (live is not { AvailableForSupervision: true } || live.Instance != account || runtime.Holding(connection.Id, thread)
            || notices.Any(n => n.Event == "supervision") && (live.ActiveRun is not null || Running.Contains(live.Status ?? "")))
            throw new ConnectorRefused("Supervision waits for the prepared account and an available recipient.");
        var current = await DispatchStore.Rows(db, """
            SELECT n.id FROM dispatch_log n JOIN dispatch_settings s ON s.connection_id=n.connection_id
            WHERE s.connection_id=@c AND s.mode='on' AND s.review_enabled AND n.id=ANY(@ids)
              AND n.closed_at IS NULL AND n.told_at IS NULL AND CASE n.event
              WHEN 'alignment' THEN EXISTS(SELECT FROM dispatch_supervision_work w WHERE w.connection_id=@c
                AND w.item=n.ticket AND w.grant_id::text=n.detail->>'grant' AND w.lead=n.lead AND w.thread=@t
                AND w.account=@account AND w.t3_project=@project AND w.health NOT IN ('capacity','human','unobserved'))
                AND (n.detail->>'peer' IS NULL OR EXISTS(SELECT FROM dispatch_supervision_work p WHERE p.connection_id=@c
                  AND p.item::text=n.detail->>'peer' AND p.grant_id::text=n.detail->>'peerGrant' AND p.lead::text=n.detail->>'peerLead'
                  AND (p.item<>ALL(@named) OR p.account IS NOT NULL)))
              WHEN 'supervision' THEN s.orchestrator=@t AND n.detail->>'thread'=@t AND n.detail->>'account'=@account
                AND EXISTS(SELECT FROM dispatch_supervision_work w WHERE w.connection_id=@c)
                AND NOT EXISTS(SELECT FROM jsonb_each_text(n.detail->'sample') sample WHERE NOT EXISTS(
                  SELECT FROM dispatch_supervision_work w WHERE w.connection_id=@c AND w.account IS NOT NULL
                    AND w.item::text=sample.key AND w.grant_id::text=sample.value))
              ELSE false END
            """, ct, ("c", connection.Id), ("t", thread), ("ids", notices.Select(n => n.Id).ToArray()),
            ("account", account), ("project", live.Project), ("named", named));
        if (current.Count != notices.Length) throw new ConnectorRefused("The supervision recipient or approved work changed.");
    }

    // Immediately before naming a sampled ticket, reread its lead: still an unarchived session of the same
    // T3 project, on a known account and model. Which account does not matter: every shared Household ticket
    // in this view is already readable through Rhythm's tools from each connected agent login. A lead the read
    // does not confirm leaves its tickets counted only. Only the bounded sample is read.
    async Task ConfirmLeads(Connection connection, List<JsonObject> work, IEnumerable<JsonObject> sample, CancellationToken ct)
    {
        var leads = sample.Where(w => w["account"] is not null).DistinctBy(w => w["thread"]!.ToString()).ToArray();
        foreach (var lead in leads)
        {
            var thread = lead["thread"]!.ToString();
            var live = await runtime.ReadNow(connection, thread, ct);
            if (live is { Unarchived: true, Instance: not null, Model: not null } && live.Project == (string?)lead["t3_project"]) continue;
            foreach (var w in work.Where(w => w["thread"]!.ToString() == thread)) w["account"] = null;
        }
    }

    async Task<JsonObject> Assessment(NpgsqlConnection db, Connection current, string project, string actor, JsonObject d, CancellationToken ct)
    {
        var tickets = Tickets(d, false);
        if (d.Any(f => f.Key is not ("op" or "project" or "tickets" or "review" or "finding" or "peer" or "rule"))
            || d["review"] is not JsonValue v || !v.TryGetValue<long>(out var review) || tickets.Length > 1)
            throw new ConnectorRefused("An assessment names one sampled ticket, review number, finding, an optional peer, and for a rule finding the rule.");
        var finding = Field(d, "finding", 20);
        if (finding is not ("healthy" or "plan" or "rule" or "overlap" or "ordering") || (finding is "overlap" or "ordering") != (d["peer"] is not null))
            throw new ConnectorRefused("Use healthy, plan or rule, or overlap or ordering with a sampled peer.");
        // A rule finding (migration 145) names one of the owner's standing rules for agents by its heading, as Rhythm holds them now.
        if ((finding == "rule") != (d["rule"] is not null))
            throw new ConnectorRefused(finding == "rule" ? "A rule finding names the standing rule the work breaks: rule, its heading word for word."
                : "Only a rule finding names a rule.");
        StandingRules.Rule? broken = null;
        if (finding == "rule")
        {
            var heading = Field(d, "rule", StandingRules.MaxHeading);
            var standing = await store.StandingWords(ct) is { } words && StandingRules.Sections(words).Count > 0 ? words
                : throw new ConnectorRefused("No standing rules for agents are set, so no rule finding can be recorded: record what you found as plan instead.");
            broken = StandingRules.Find(standing, heading)
                ?? throw new ConnectorRefused($"No standing rule has that heading. Name one of these, word for word: {StandingRules.Headings(standing)}.");
        }
        var connection = current.Id;
        await runtime.CheckRoleTarget(current, actor, ct);
        var source = await runtime.ReadNow(current, actor, ct);
        var prior = (await DispatchStore.Rows(db, """
            SELECT n.detail||jsonb_build_object('home',t.collection) AS detail FROM dispatch_settings s JOIN dispatch_log n ON n.connection_id=s.connection_id
            JOIN agent_threads t ON t.connection_id=s.connection_id AND t.thread_id=s.orchestrator
            WHERE s.connection_id=@c AND s.mode='on' AND s.review_enabled AND s.orchestrator=@actor AND n.id=@id
              AND n.event='supervision' AND n.detail->>'thread'=@actor AND n.detail->>'account'=@account AND t.project_id=@project
              AND n.closed_at IS NULL AND n.told_at>=now()-make_interval(mins=>s.review_minutes)
            """, ct, ("c", connection), ("actor", actor), ("id", review), ("account", source?.Instance ?? ""), ("project", source?.Project ?? ""))).FirstOrDefault()?["detail"];
        // A review an account move retired (RetireMoved) stays refused on every account, saying what follows it.
        if (prior is null && (await DispatchStore.Rows(db, """
            SELECT detail->'retired' AS retired FROM dispatch_log WHERE id=@id AND connection_id=@c AND kind='notice' AND event='supervision'
              AND detail->>'thread'=@actor AND detail->'retired' IS NOT NULL
            """, ct, ("c", connection), ("actor", actor), ("id", review))).FirstOrDefault()?["retired"] is JsonObject retired)
            throw new ConnectorRefused(RetiredWords(review, (long?)retired["fresh"]));
        var work = await Work(db, connection, ct);
        var peerId = d["peer"] is null ? (Guid?)null : Id(d, "peer");
        // The ticket and its peer were sampled for this review under the same grants, and their leads, on any account,
        // are still observed. A contact this makes rereads each lead again before it is sent.
        JsonObject? Sample(Guid id) => work.Find(w => (Guid)w["item"]! == id && w["account"] is not null
            && (Guid?)prior?["sample"]?[id.ToString()] == (Guid)w["grant_id"]!);
        if (tickets.Length == 0 && finding == "healthy" && prior?["sample"] is JsonObject { Count: 0 } && (string?)prior["home"] == project)
            return new() { ["review"] = review, ["finding"] = finding, ["tickets"] = new JsonArray() };
        if (tickets is not [var item] || Sample(item) is not { } row || (string?)row["project"] != project)
            throw new ConnectorRefused("The review, its lead or the sampled grant is no longer current.");
        var peer = peerId is { } other ? Sample(other) : null;
        if (d["peer"] is not null && (peer is null || (Guid)peer["lead"]! == (Guid)row["lead"]!))
            throw new ConnectorRefused("The peer requires a current sampled grant and a different lead.");
        if (finding != "healthy") await Contact(db, connection, row, peer, finding, ct, assessed: true, rule: broken);
        if (peer is not null) await Contact(db, connection, peer, row, finding, ct, assessed: true);
        var assessed = new JsonObject { ["review"] = review, ["finding"] = finding, ["tickets"] = new JsonArray(JsonValue.Create(item)) };
        if (broken is not null) assessed["rule"] = broken.Heading;
        return assessed;
    }
}

