using System.Text.Json.Nodes;

namespace Knowledge;

public sealed partial class MemoryStore
{
    // Recheck the reader on this read, including hold and project visibility.
    // A closed ticket keeps its own attestation, its newest verified receipt, even after its assignment ended.
    public async Task<JsonObject?> WorkAccountability(Guid principal, Guid item, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"""
            SELECT jsonb_build_object('lead',coalesce(o.thread,done.thread),'outcome',coalesce(o.detail,done.detail),
                'outcome_id',coalesce(o.outcome,done.id),'answer',o.answer,'grant',o.grant_id)::text
            {From} JOIN memory_work w ON w.memory_id=m.id
            LEFT JOIN work_current_outcomes o ON o.item=m.id AND w.state NOT IN ('done','cancelled')
            LEFT JOIN LATERAL (
              SELECT x.id,x.lead_thread AS thread,x.detail FROM work_receipts x
              WHERE x.ticket=m.id AND x.outcome_kind='verified' AND w.state='done' ORDER BY x.sequence DESC LIMIT 1
            ) done ON true
            WHERE m.id=@item AND m.hold IS NULL AND memory_work_listed(m.id) AND {Database.Visible("r")}
              AND (o.item IS NOT NULL OR done.id IS NOT NULL)
            """);
        cmd.Parameters.AddWithValue("principal",principal);
        cmd.Parameters.AddWithValue("item",item);
        return await cmd.ExecuteScalarAsync(ct) is string json ? JsonNode.Parse(json)?.AsObject() : null;
    }
}
