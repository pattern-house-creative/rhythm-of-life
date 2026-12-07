using Npgsql;
using NpgsqlTypes;

namespace Knowledge;

// The dispatch approval in force for one work item, as its reader may verify it (docs/dev/dispatch.md, Verifying a grant;
// migration 102's work_approvals): the grant's id (the Projects Good to go's entry, an auto-approval's own, or the owner's
// hand appointment's), where it came from and when, whether an approval was recorded and withdrawn since with none in
// force now (a standing approval that ended before migration 102 is one: migration 109 keeps it), the thread of the lead
// it was handed to, and where it stands (waiting for a lead, handed, working, in review, done). Only for a work item the caller
// reads, held for review or not; never a claim's id, never a receipt's words. Goal (migration 134): the goal whose Good to
// go the approval came from (source goal). HardRules: while a grant is in force, the Hard rules of its project's charter,
// word for word as the capsule serves it (charter_hard_rules), so a worker reads them from Rhythm and never from a summary.
// StandingRules (migration 145): the standing rules for agents, word for word as the Family core capsule serves them
// (standing_rules), for every work item whatever its project or grant, to a caller that reads Family; null when none.
public sealed record MemoryWorkGrant(Guid Item, string? Project, Guid? Grant, bool InForce, bool Withdrawn, string? Source, DateTimeOffset? At,
    string? Lead, string? Dispatched, Guid? Goal = null, string? HardRules = null, string? StandingRules = null);

public sealed partial class MemoryStore
{
    public async Task<MemoryWorkGrant> WorkGrant(Guid principal, Guid item, CancellationToken ct)
    {
        await using var c = await source.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand($"""
            SELECT m.id,p.slug,g.grant_id,CASE g.source WHEN 'board' THEN 'projects' ELSE g.source END,g.given_at,
              g.id IS NULL AND EXISTS(SELECT 1 FROM work_approvals x WHERE x.ticket=m.id AND x.withdrawn_at IS NOT NULL),
              l.thread,CASE WHEN g.id IS NULL THEN NULL WHEN w.state='done' THEN 'done' WHEN w.state='review' THEN 'review'
                WHEN g.lead IS NULL OR l.state='closed' THEN 'waiting'
                WHEN EXISTS(SELECT 1 FROM memory_work_claims c WHERE c.memory_id=m.id AND c.expires_at>now()) THEN 'working' ELSE 'handed' END,
              m.hold IS NOT NULL,g.goal,CASE WHEN g.id IS NOT NULL AND m.hold IS NULL THEN charter_hard_rules(m.project_id) END,
              CASE WHEN reads_subject(@principal,'household') THEN standing_rules() END
            {From} JOIN memory_work w ON w.memory_id=m.id
            LEFT JOIN work_approvals g ON g.ticket=m.id AND g.withdrawn_at IS NULL AND g.project_id=m.project_id
            LEFT JOIN dispatch_leads l ON l.id=g.lead
            WHERE m.id=@id AND {Database.Visible("r")}
            """, c);
        cmd.Parameters.Add(new("principal", NpgsqlDbType.Uuid) { Value = principal });
        cmd.Parameters.Add(new("id", NpgsqlDbType.Uuid) { Value = item });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) throw new MemoryRefused("unknown", "No work item by that id that you read");
        // A held work item is answered without its project, as every list serves a held memory.
        var held = r.GetBoolean(8);
        string? S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        Guid? grant = r.IsDBNull(2) ? null : r.GetGuid(2);
        return new(r.GetGuid(0), held ? null : S(1), grant, grant is not null, r.GetBoolean(5), S(3),
            r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4), held ? null : S(6), S(7), r.IsDBNull(9) ? null : r.GetGuid(9), S(10), S(11));
    }

    // How the accountable lead may recover the live claim that refused a claim (migration 138's dispatch_claim_recovery: lead,
    // stopped or unseen), for a caller who reads the item and claimed under a dispatch label naming the grant in force; null
    // for any other caller or claim, so the refusal keeps its words. Nothing is granted by it: the recovery itself is checked
    // in T3 as the lead's own call.
    public async Task<string?> ClaimRecovery(Guid principal, Guid item, string? label, CancellationToken ct)
    {
        if (label?.Trim() is not { } named || !named.StartsWith("T3 dispatch/", StringComparison.Ordinal)) return null;
        await using var c = await source.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand($"""
            SELECT x->>'how' FROM (SELECT dispatch_claim_recovery(m.id) AS x,work_current_grant(m.id) AS g {From}
              WHERE m.id=@id AND m.hold IS NULL AND {Database.Visible("r")}) q
            WHERE starts_with(@label,'T3 dispatch/'||q.g::text||'/') AND x->>'how' IN ('lead','stopped','unseen')
            """, c);
        cmd.Parameters.Add(new("principal", NpgsqlDbType.Uuid) { Value = principal });
        cmd.Parameters.Add(new("id", NpgsqlDbType.Uuid) { Value = item });
        cmd.Parameters.Add(new("label", NpgsqlDbType.Text) { Value = named });
        return await cmd.ExecuteScalarAsync(ct) as string;
    }
}
