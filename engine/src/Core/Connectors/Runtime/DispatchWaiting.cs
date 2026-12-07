using System.Text;
using System.Text.Json.Nodes;
using Npgsql;

namespace Knowledge.Connectors;

// Approved tickets that wait on other tickets (docs/dev/dispatch.md, Tickets that wait on others). dispatch_candidates
// lists only what can start now, so an approved ticket that waits on an open work item is no candidate. One whose open
// prerequisites all go to one lead goes to that lead with them: handed (dispatch_hand, as every hand), named in the lead's
// brief and arrival with what it waits on, and woken with its worker target once the last of them is finished (migration
// 121 marks it, and dispatch_follow's unblocked notice tells it). One that waits on a ticket nobody approved, of another
// project or of another lead waits as before, and becomes an ordinary candidate once its prerequisites are finished.
public sealed partial class DispatchStore
{
    // An approval in force with no lead that admission does not hand by itself: its ticket waits on open work (Waits, the
    // prerequisites in Open), or its prerequisites were finished since it was approved (Since: it waited on them when it
    // was approved). Its project and its lead-scope tags.
    internal sealed record Unhanded(Guid Ticket, Guid ProjectId, bool Waits, IReadOnlyList<string> Scopes, IReadOnlyList<Guid> Open,
        IReadOnlyList<Guid> Since);

    // Each such approval of the projects this T3 dispatches (one project, when given), oldest first: not given back (that is
    // the orchestrator's), not a milestone, eligible now or waiting only on other work (dispatch_ineligible's 'blocked'), and
    // never started (handed and given back before its work began, like a candidate).
    internal static async Task<IReadOnlyList<Unhanded>> UnhandedApprovals(NpgsqlConnection db, Guid connection, Guid? project, CancellationToken ct)
    {
        var found = new List<Unhanded>();
        foreach (var row in (await Rows(db, """
            SELECT a.ticket,a.project_id,dispatch_ineligible(a.ticket) AS why,
              ARRAY(SELECT substr(t,12) FROM unnest(m.tags) t WHERE t LIKE 'lead-scope:%') AS scopes,
              ARRAY(SELECT d.id FROM memory_work_waiting(a.ticket) d ORDER BY d.created_at,d.id) AS open,
              ARRAY(SELECT d.id FROM memory_work_depends(a.ticket) d WHERE d.state='done'
                AND (SELECT max(s.recorded_at) FROM memory_work_states s WHERE s.memory_id=d.id AND s.state='done')>a.given_at ORDER BY d.id) AS since
            FROM work_approvals a JOIN memories m ON m.id=a.ticket AND m.project_id=a.project_id JOIN memory_work w ON w.memory_id=a.ticket
            WHERE a.withdrawn_at IS NULL AND a.lead IS NULL AND a.given_back_at IS NULL AND dispatch_connection_of(a.project_id)=@c
              AND (@p::uuid IS NULL OR a.project_id=@p::uuid) AND w.state='ready' AND NOT work_milestone(w.work_type,m.tags,m.content)
              AND (a.handed_at IS NULL OR (work_lane_of(a.ticket)).id IS NULL)
            ORDER BY a.given_at,m.created_at,m.id
            """, ct, ("c", connection), ("p", (object?)project ?? DBNull.Value))).OfType<JsonObject>())
        {
            var why = (string?)row["why"];
            var open = Ids(row["open"]);
            var since = Ids(row["since"]);
            if (why is not (null or "blocked") || why is null && since.Length == 0) continue;
            found.Add(new((Guid)row["ticket"]!, (Guid)row["project_id"]!, why == "blocked", [.. row["scopes"]!.AsArray().Select(s => (string)s!)], open, since));
        }
        return found;
    }

    static Guid[] Ids(JsonNode? array) => [.. (array as JsonArray ?? []).Select(x => (Guid)x!)];

    // The open lead each ticket named is handed to now (its approval in force, in its own project), by ticket.
    internal static async Task<Dictionary<Guid, Guid>> LeadsOf(NpgsqlConnection db, IReadOnlyCollection<Guid> tickets, CancellationToken ct)
    {
        var found = new Dictionary<Guid, Guid>();
        if (tickets.Count == 0) return found;
        foreach (var row in await Rows(db, """
            SELECT a.ticket,a.lead FROM work_approvals a JOIN memories m ON m.id=a.ticket AND m.project_id=a.project_id
            JOIN dispatch_leads l ON l.id=a.lead AND l.state<>'closed' WHERE a.ticket=ANY(@t) AND a.withdrawn_at IS NULL
            """, ct, ("t", tickets.ToArray())))
            found[(Guid)row!["ticket"]!] = (Guid)row["lead"]!;
        return found;
    }

    // The lead each ticket follows, in the order to hand them (a prerequisite before what waits on it): every open
    // prerequisite goes to that one lead (handed to it, or following it here), and so does each finished since its
    // approval that still has an open lead; at least one of them does; and the lead fits it (fits: routable, taking
    // tickets, within its project's mode, and its lead-scope tag, if any, the lead's scope). A ticket whose prerequisites
    // go to two leads, or wait for no lead, follows none. led: the open lead of each prerequisite handed now.
    internal static IReadOnlyList<(Unhanded Item, Guid Lead)> Follow(IReadOnlyList<Unhanded> items, IReadOnlyDictionary<Guid, Guid> led,
        Func<Unhanded, Guid, bool> fits)
    {
        var leadOf = new Dictionary<Guid, Guid>(led);
        var left = items.ToList();
        var result = new List<(Unhanded, Guid)>();
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var item in left.ToArray())
            {
                if (!item.Open.All(leadOf.ContainsKey)) continue;
                var leads = item.Open.Concat(item.Since.Where(leadOf.ContainsKey)).Select(p => leadOf[p]).Distinct().ToArray();
                if (leads is not [var lead] || !fits(item, lead)) continue;
                leadOf[item.Ticket] = lead;
                result.Add((item, lead));
                left.Remove(item);
                changed = true;
            }
        }
        return result;
    }

    // What each ticket waits on now (its open prerequisites), by ticket.
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> WaitsOn(IReadOnlyCollection<Guid> tickets, CancellationToken ct)
    {
        var found = new Dictionary<Guid, IReadOnlyList<Guid>>();
        if (tickets.Count == 0) return found;
        await using var db = await source.OpenConnectionAsync(ct);
        foreach (var row in await Rows(db, """
            SELECT t AS ticket,ARRAY(SELECT d.id FROM memory_work_waiting(t) d ORDER BY d.created_at,d.id) AS open FROM unnest(@t::uuid[]) t
            """, ct, ("t", tickets.ToArray())))
            if (Ids(row!["open"]) is { Length: > 0 } open) found[(Guid)row["ticket"]!] = open;
        return found;
    }

    // migration 121: a handed ticket not started that waits gets its blocked_at, so dispatch_follow tells its lead when it
    // can start.
    internal static async Task<int> MarkWaiting(NpgsqlConnection db, Guid principal, Guid connection, CancellationToken ct)
    {
        await using var cmd = Sql(db, "SELECT dispatch_mark_waiting(@p,@c)", ("p", principal), ("c", connection));
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    public async Task<int> MarkWaiting(Guid principal, Guid connection, CancellationToken ct)
    {
        await using var db = await source.OpenConnectionAsync(ct);
        return await MarkWaiting(db, principal, connection, ct);
    }
}

public sealed partial class Dispatcher
{
    // The lead each approval with no lead follows on this T3 now (DispatchStore.Follow), over the leads admission may hand
    // to: routable, taking tickets, of the ticket's project, within its mode. only: those that follow that one lead.
    internal async Task<IReadOnlyList<(DispatchStore.Unhanded Item, Guid Lead)>> Following(NpgsqlConnection db, Guid connection, CancellationToken ct,
        Guid? only = null)
    {
        var items = await DispatchStore.UnhandedApprovals(db, connection, null, ct);
        if (items.Count == 0) return [];
        var led = await DispatchStore.LeadsOf(db, [.. items.SelectMany(i => i.Open.Concat(i.Since)).Distinct()], ct);
        var leads = (await DispatchStore.Rows(db, """
            SELECT id,project_id,scope,coalesce(observed_mode,requested_mode) AS mode FROM dispatch_routable_leads WHERE connection_id=@c AND accepts
            """, ct, ("c", connection))).OfType<JsonObject>().ToDictionary(l => (Guid)l["id"]!);
        var ceilings = new Dictionary<Guid, string>();
        foreach (var project in items.Select(i => i.ProjectId).Distinct()) ceilings[project] = (await store.Mode(project, ct)).Mode;
        bool Fits(DispatchStore.Unhanded item, Guid lead) =>
            leads.TryGetValue(lead, out var l) && (Guid)l["project_id"]! == item.ProjectId && !Lower(ceilings[item.ProjectId], (string?)l["mode"] ?? "full-access")
            && (item.Scopes.Count == 0 || item.Scopes is [var scope] && scope == (string?)l["scope"]);
        var all = DispatchStore.Follow(items, led, Fits);
        return only is { } one ? [.. all.Where(f => f.Lead == one)] : all;
    }

    // The approved tickets that wait only on one lead's work, handed to it (each after what it waits on, read again under
    // their locks), then every handed ticket not started that waits marked (migration 121): the tickets it handed. only:
    // those that follow that one lead (a decision's).
    internal async Task<IReadOnlyList<Guid>> HandWaiting(NpgsqlConnection db, Guid principal, Guid connection, Guid? only, string how, CancellationToken ct)
    {
        var handed = new List<Guid>();
        var first = (await Following(db, connection, ct, only)).Where(f => f.Item.Waits).ToArray();
        if (first.Length > 0)
        {
            await DispatchStore.Write(db, "SELECT dispatch_lock_tickets(@t)", ct, ("t", first.Select(f => f.Item.Ticket).ToArray()));
            foreach (var (item, lead) in (await Following(db, connection, ct, only)).Where(f => f.Item.Waits))
                if (await DispatchStore.Hand(db, principal, item.Ticket, lead, how, ct)) handed.Add(item.Ticket);
        }
        await DispatchStore.MarkWaiting(db, principal, connection, ct);
        return handed;
    }

    // The tickets a lead was handed that wait on other work, each with what it waits on: its brief and wakes name them, so
    // it knows of them before it can start them.
    public sealed record WaitingLine(Guid Ticket, Guid Grant, IReadOnlyList<Guid> WaitsOn);

    public const string WaitingIntro = "These tickets are handed to you too and wait on other tickets: Rhythm tells you when each can start, with the target its workers run on; a claim on one before then is refused.";

    public static string WaitingLines(IReadOnlyList<WaitingLine> lines, string project)
    {
        if (lines.Count == 0) return "";
        var b = new StringBuilder();
        b.AppendLine(WaitingIntro);
        foreach (var l in lines.Take(BriefItems)) b.AppendLine($"- Ticket {l.Ticket:D}, approval {l.Grant:D}: waits on {Joined(l.WaitsOn)}.");
        if (lines.Count > BriefItems) b.AppendLine($"Read the rest in dispatch queue {project}.");
        return b.ToString();
    }

    static string Joined(IReadOnlyList<Guid> tickets) => string.Join(", ", tickets.Select(t => t.ToString("D")));

    // Of the approvals given, those a lead has not started (Ready, unclaimed, in no lane) that wait on other work, each with
    // what it waits on.
    async Task<IReadOnlyList<WaitingLine>> WaitingOf(IEnumerable<DispatchApproval> approvals, IReadOnlyDictionary<Guid, DispatchTicket> tickets,
        CancellationToken ct)
    {
        var blocked = approvals.Where(a => tickets.TryGetValue(a.Ticket, out var t) && t.Blocked && t.State == "ready" && t.ClaimLabel is null && t.Branch is null)
            .ToArray();
        var on = await store.WaitsOn([.. blocked.Select(a => a.Ticket)], ct);
        return [.. blocked.Where(a => on.ContainsKey(a.Ticket)).Select(a => new WaitingLine(a.Ticket, a.Grant, on[a.Ticket]))];
    }

    // The request's line for the approved tickets that wait on the ones waiting for a lead, and go with them to the lead
    // they go to: each with what it waits on.
    async Task<string> BehindText(NpgsqlConnection db, Guid connection, Guid project, CancellationToken ct)
    {
        var items = await DispatchStore.UnhandedApprovals(db, connection, project, ct);
        if (!items.Any(i => i.Waits)) return "";
        // The tickets waiting for a lead go to the lead the orchestrator chooses: Guid.Empty stands for it.
        var seeds = (await DispatchStore.Rows(db, "SELECT ticket FROM dispatch_candidates(@c) WHERE project_id=@p", ct,
            ("c", connection), ("p", project))).Select(r => (Guid)r!["ticket"]!).ToDictionary(t => t, _ => Guid.Empty);
        var behind = DispatchStore.Follow(items, seeds, (_, lead) => lead == Guid.Empty).Where(f => f.Item.Waits).Take(BriefItems).ToArray();
        return behind.Length == 0 ? ""
            : " Approved with them and waiting on them, so they go to the same lead and start once what they wait on is finished: "
              + string.Join(", ", behind.Select(f => $"{f.Item.Ticket:D} (waits on {Joined(f.Item.Open)})")) + ".";
    }
}
