using System.Collections.Concurrent;

namespace Knowledge.Connectors;

// Which thread holds each live dispatched claim (docs/dev/dispatch.md, The claim guard; migration 116), so a worker is
// followed by its claim whatever branch its checkout is on (work_lane_observe puts it in the claimed ticket's lane). Each
// pass, before the lanes learn their threads, for the live dispatched claims of this T3 whose thread is not known yet and
// is due to be looked for: the dispatch threads of the ticket's project (its open leads and the subagents they started)
// that T3 shows updated since the claim are asked for their recent tool activity (T3Runtime.ClaimProofs), each thread once
// a pass for every claim it may hold, at most ClaimCandidates threads a pass: those not read for claims yet first (the
// approval's own lead and its workers first among them), then the one read longest ago, so a longer list is read in turns.
// The thread whose own call proves a claim is kept for it, and only its id. A claim not found is looked for again after 1,
// 2, 4 and 8 minutes, then every 15 while it lives (tries counts the looks). A look covers a claim when every thread that may
// hold it was read back to the claim: then the next look reads only activity since this one (tried_at). A look that did not
// (more threads than the cap, the read budget spent, a thread's scan stopped short or a read refused) leaves tried_at, so
// the next one reads back to the claim again. A row whose claim ended a week ago goes.
public sealed partial class Dispatcher
{
    public const int ClaimReadsPerPass = 30, ClaimsPerPass = 20, ClaimCandidates = 8;
    public static readonly TimeSpan ClaimLongestRetry = TimeSpan.FromMinutes(15), ClaimSkew = TimeSpan.FromMinutes(2);

    // When this engine last read each thread for claims, so the threads past the cap get their turn. Kept in memory: after a
    // restart the turns start over, and a day without a read forgets a thread.
    readonly ConcurrentDictionary<(Guid Connection, string Thread), DateTimeOffset> claimReads = new();

    static TimeSpan ClaimRetry(int tries) => TimeSpan.FromMinutes(Math.Min(ClaimLongestRetry.TotalMinutes, 1 << Math.Clamp(tries - 1, 0, 4)));

    sealed record OpenClaim(Guid Claim, Guid Ticket, string Project, string Lead, DateTimeOffset Since, int Tries);

    internal async Task<int> ClaimThreads(Connection connection, List<string> notes, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        foreach (var old in claimReads.Where(r => r.Value < now.AddDays(-1)).Select(r => r.Key).ToArray()) claimReads.TryRemove(old, out _);
        await using var db = await store.Source.OpenConnectionAsync(ct);
        await DispatchStore.Write(db, """
            DELETE FROM dispatch_claim_threads h WHERE h.connection_id=@c AND h.created_at<now()-interval '7 days'
              AND NOT EXISTS(SELECT 1 FROM memory_work_claims c WHERE c.claim_id=h.claim_id AND c.expires_at>now()-interval '7 days')
            """, ct, ("c", connection.Id));
        var open = (await DispatchStore.Rows(db, """
            SELECT c.claim_id,c.memory_id,p.slug,l.thread,greatest(c.claimed_at,coalesce(h.tried_at,c.claimed_at)) AS since,coalesce(h.tries,0) AS tries
            FROM memory_work_claims c JOIN work_approvals a ON a.ticket=c.memory_id AND a.withdrawn_at IS NULL
            JOIN dispatch_leads l ON l.id=a.lead AND l.connection_id=@c AND l.state<>'closed' AND l.thread IS NOT NULL
            JOIN memory_projects p ON p.id=a.project_id
            LEFT JOIN dispatch_claim_threads h ON h.claim_id=c.claim_id
            WHERE c.expires_at>now() AND c.label LIKE 'T3 dispatch/%' AND (h.claim_id IS NULL OR h.thread IS NULL AND h.next_at<=now())
            ORDER BY c.claimed_at,c.memory_id LIMIT @n
            """, ct, ("c", connection.Id), ("n", ClaimsPerPass)))
            .Select(r => new OpenClaim((Guid)r!["claim_id"]!, (Guid)r["memory_id"]!, (string)r["slug"]!, (string)r["thread"]!,
                (DateTimeOffset)r["since"]! - ClaimSkew, (int)r["tries"]!)).ToArray();
        if (open.Length == 0) return 0;
        // Who could have made them: the dispatch threads of their projects updated since the earliest of them. Those not read
        // for claims yet come first (the approvals' own leads and their subagents first, then those not yet known to hold a
        // live claim, newest first), then those read longest ago. One more than the cap is asked for, to know whether any
        // was left out.
        var read = claimReads.Where(r => r.Key.Connection == connection.Id).OrderBy(r => r.Value).Select(r => r.Key.Thread).ToArray();
        var candidates = (await DispatchStore.Rows(db, """
            SELECT t.thread_id,t.collection,t.updated_at
            FROM agent_threads t
            WHERE t.connection_id=@c AND t.collection=ANY(@slugs) AND t.gone_at IS NULL AND NOT t.archived AND dispatch_thread(@c,t.thread_id)
              AND (t.updated_at IS NULL OR t.updated_at>=@since)
            ORDER BY array_position(@read,t.thread_id) NULLS FIRST,
              (t.thread_id=ANY(@leads) OR t.parent_thread_id=ANY(@leads)) DESC,
              EXISTS(SELECT 1 FROM dispatch_claim_threads h JOIN memory_work_claims c ON c.claim_id=h.claim_id AND c.expires_at>now()
                WHERE h.connection_id=@c AND h.thread=t.thread_id),
              t.updated_at DESC NULLS LAST
            LIMIT @n
            """, ct, ("c", connection.Id), ("leads", open.Select(o => o.Lead).Distinct().ToArray()), ("slugs", open.Select(o => o.Project).Distinct().ToArray()),
            ("since", open.Min(o => o.Since)), ("read", read), ("n", ClaimCandidates + 1))).OfType<System.Text.Json.Nodes.JsonObject>().ToList();
        var found = new Dictionary<Guid, (string Thread, string How)>();
        // The claims this look did not cover. With more threads than the cap, a claim's thread may be one not read.
        var missed = new HashSet<Guid>(candidates.Count > ClaimCandidates ? open.Select(o => o.Claim) : []);
        var reads = 0;
        foreach (var row in candidates.Take(ClaimCandidates))
        {
            var thread = (string)row["thread_id"]!;
            var updated = row["updated_at"] is null ? (DateTimeOffset?)null : (DateTimeOffset)row["updated_at"]!;
            var wanted = open.Where(o => !found.ContainsKey(o.Claim) && o.Project == (string)row["collection"]! && (updated is null || updated >= o.Since)).ToArray();
            if (wanted.Length == 0) continue;
            if (reads >= ClaimReadsPerPass) { missed.UnionWith(wanted.Select(w => w.Claim)); continue; }
            try
            {
                var search = await runtime.ClaimProofs(connection, thread, [.. wanted.Select(w => new T3Runtime.WantedClaim(w.Claim, w.Ticket))],
                    wanted.Min(w => w.Since), ClaimReadsPerPass - reads, ct);
                reads += search.Reads;
                if (search.Reads > 0) claimReads[(connection.Id, thread)] = now;
                foreach (var (claim, how) in search.Held) found.TryAdd(claim, (thread, how));
                if (!search.Covered) missed.UnionWith(wanted.Where(w => !found.ContainsKey(w.Claim)).Select(w => w.Claim));
            }
            catch (Exception e) when (e is ConnectorRefused or RuntimeCallFailed)
            {
                notes.Add($"claim threads {thread}: {e.Message}");
                claimReads[(connection.Id, thread)] = now;
                missed.UnionWith(wanted.Select(w => w.Claim));
            }
        }
        foreach (var o in open)
        {
            if (found.TryGetValue(o.Claim, out var f))
                await DispatchStore.Write(db, """
                    INSERT INTO dispatch_claim_threads(claim_id,memory_id,connection_id,thread,how,tries,tried_at,next_at,found_at)
                    VALUES(@claim,@m,@c,@t,@how,@tries,now(),now(),now())
                    ON CONFLICT(claim_id) DO UPDATE SET thread=excluded.thread,how=excluded.how,tries=excluded.tries,tried_at=now(),found_at=now()
                    WHERE dispatch_claim_threads.thread IS NULL
                    """, ct, ("claim", o.Claim), ("m", o.Ticket), ("c", connection.Id), ("t", f.Thread), ("how", f.How), ("tries", o.Tries + 1));
            else
                // Not found: looked for again after the wait. Only a look that covered it moves where the next one reads from.
                await DispatchStore.Write(db, """
                    INSERT INTO dispatch_claim_threads(claim_id,memory_id,connection_id,tries,tried_at,next_at)
                    VALUES(@claim,@m,@c,@tries,CASE WHEN @covered THEN now() END,now()+@wait)
                    ON CONFLICT(claim_id) DO UPDATE SET tries=excluded.tries,next_at=excluded.next_at,
                      tried_at=CASE WHEN @covered THEN now() ELSE dispatch_claim_threads.tried_at END
                    WHERE dispatch_claim_threads.thread IS NULL
                    """, ct, ("claim", o.Claim), ("m", o.Ticket), ("c", connection.Id), ("tries", o.Tries + 1), ("wait", ClaimRetry(o.Tries + 1)),
                    ("covered", !missed.Contains(o.Claim)));
        }
        return found.Count;
    }
}
