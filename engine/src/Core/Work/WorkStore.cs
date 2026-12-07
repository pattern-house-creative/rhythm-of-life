using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace Knowledge;

// One ticket a report covers: the claim that holds it, as claim_work gave it, and the revision the caller read.
public sealed record WorkReportItem(Guid Ticket, Guid Claim, int Revision);

// The work layer's reads and writes (docs/dev/work-layer.md, migration 102): report_work's receipts, checks and closing
// reports, the lanes a branch is worked in, and the per-project rules. It needs no T3: an agent outside it reports
// exactly like one inside, by the claim it holds.
public sealed class WorkStore(NpgsqlDataSource source)
{
    public const int MaxTickets = 20, MaxBody = 8000;
    public static readonly IReadOnlyList<string> Kinds = ["receipt", "check", "closing"];
    public static readonly IReadOnlyList<string> Types = ["task", "bug", "feature", "improvement"];

    // report_work: the receipts written and what they moved, in one transaction with the evidence (work_report). Shape
    // is checked here first; the database checks all of it again. supersedes names obsolete checks by their ids: a
    // question is asked in a thread, never retired here (docs/dev/agent-team.md#questions-in-a-thread).
    public async Task<JsonObject> Report(Guid principal, Guid report, IReadOnlyList<WorkReportItem> items, string kind, JsonObject body, string? branch,
        MemoryCall call, CancellationToken ct, Connectors.DispatchWorkClient? delegation = null)
    {
        if (items.Count is < 1 or > MaxTickets) throw new MemoryRefused("invalid", $"A report names 1 to {MaxTickets} tickets of one lane: nothing was reported");
        if (items.Select(i => i.Ticket).Distinct().Count() != items.Count) throw new MemoryRefused("invalid", "A ticket appears twice in this report: nothing was reported");
        if (!Kinds.Contains(kind)) throw new MemoryRefused("invalid", "kind is receipt, check or closing");
        var text = body.ToJsonString();
        if (text.Length > MaxBody) throw new MemoryRefused("too_large", $"A report is at most {MaxBody} characters: nothing was reported");
        if (branch is not null && (branch.Trim().Length is 0 or > 200 || branch.Trim().Any(char.IsWhiteSpace)))
            throw new MemoryRefused("invalid", "A branch is 1 to 200 characters with no spaces: nothing was reported");
        if (body["supersedes"] is JsonArray retiring && retiring.Any(x => x is not JsonValue v || !v.TryGetValue<string>(out var id) || !Guid.TryParseExact(id, "D", out _)))
            throw new MemoryRefused("invalid", "supersedes names the ids of obsolete checks: nothing was reported");
        var list = new JsonArray([.. items.Select(i => (JsonNode)new JsonObject
            { ["ticket"] = i.Ticket.ToString("D"), ["claim"] = i.Claim.ToString("D"), ["revision"] = i.Revision })]);
        var action = new JsonObject { ["op"] = "report_work", ["report"] = report, ["items"] = list, ["kind"] = kind,
            ["body"] = body.DeepClone(), ["branch"] = branch?.Trim() };
        var ticket = items[0].Ticket;
        var proof = delegation is null ? null : await delegation.Dispatch.WorkProof(principal, ticket, action, delegation.Proof, ct);
        await using var c = await source.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        var sql = proof is not null ? "SELECT dispatch_work_execute(@p,@ticket,@action,@proof,@channel,@client)::text"
            : "SELECT work_report(@p,(@action->>'report')::uuid,@action->'items',@action->>'kind',@action->'body',@action->>'branch',@channel,@client)::text";
        await using var cmd = new NpgsqlCommand(sql, c, tx);
        cmd.Parameters.Add(new("p", NpgsqlDbType.Uuid) { Value = principal });
        cmd.Parameters.AddWithValue("ticket", ticket);
        cmd.Parameters.AddWithValue("action", NpgsqlDbType.Jsonb, action.ToJsonString());
        cmd.Parameters.Add(new("proof", NpgsqlDbType.Jsonb) { Value = (object?)proof?.ToJsonString() ?? DBNull.Value });
        cmd.Parameters.Add(new("channel", NpgsqlDbType.Text) { Value = call.Channel });
        cmd.Parameters.Add(new("client", NpgsqlDbType.Text) { Value = (object?)AdminAudit.Client(call.Client) ?? DBNull.Value });
        string json;
        try { json = (string)(await cmd.ExecuteScalarAsync(ct))!; }
        catch (PostgresException e) when (MemoryStore.Refusal(e) is { } refused) { throw refused; }
        var answer = JsonNode.Parse(json)!.AsObject();
        // A closing report under a work hook's label raised the person's check (migration 108, work_outside_closing): no
        // lead verifies it, so the answer says the owner is next and names that check.
        if (kind == "closing" && (string?)answer["waitingFor"] == "lead")
        {
            // Its report id is derived from the closing report's (md5 of 'outside/<report>'), so it is found by the unique key.
            await using var outside = new NpgsqlCommand("SELECT id FROM work_receipts WHERE report=md5('outside/'||@r::text)::uuid AND source='outside'", c, tx);
            outside.Parameters.Add(new("r", NpgsqlDbType.Uuid) { Value = report });
            if (await outside.ExecuteScalarAsync(ct) is Guid check)
            {
                answer["waitingFor"] = "owner";
                var checks = answer["checks"] as JsonArray ?? [];
                if (!checks.Any(x => (string?)x == check.ToString("D"))) checks.Add(check.ToString("D"));
                answer["checks"] = checks.DeepClone();
            }
        }
        await tx.CommitAsync(ct);
        return answer;
    }

    // A ticket joins the open lane on its project's branch, or opens it (work_lane_join).
    public async Task<Guid> JoinLane(Guid principal, Guid ticket, string branch, Guid? connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT work_lane_join(@p,@t,@b,@c)");
        cmd.Parameters.AddWithValue("p", principal);
        cmd.Parameters.AddWithValue("t", ticket);
        cmd.Parameters.AddWithValue("b", branch);
        cmd.Parameters.Add(new("c", NpgsqlDbType.Uuid) { Value = (object?)connection ?? DBNull.Value });
        try { return (Guid)(await cmd.ExecuteScalarAsync(ct))!; }
        catch (PostgresException e) when (MemoryStore.Refusal(e) is { } refused) { throw refused; }
    }

    // The per-project rules one T3 keeps (every T3's with none named): {"<project id>": {"ship": bool, "autoApprove": [types],
    // "lead": pin, "worker": pin, "mode": runtime mode}}.
    public async Task<JsonObject> Rules(Guid? connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT coalesce(jsonb_object_agg(r.key,r.value),'{}')::text FROM dispatch_settings s CROSS JOIN LATERAL jsonb_each(s.project_rules) r
            WHERE @c::uuid IS NULL OR s.connection_id=@c
            """);
        cmd.Parameters.Add(new("c", NpgsqlDbType.Uuid) { Value = (object?)connection ?? DBNull.Value });
        return JsonNode.Parse((string)(await cmd.ExecuteScalarAsync(ct))!)!.AsObject();
    }

    // The operator sets one project's rules on the T3 that keeps them (dispatch_set_rules): ship on or off, the types it
    // approves in advance (empty: none), its lead's pin, its workers' pin and its permission mode (empty text clears each;
    // null keeps each). A type taken off withdraws its standing approvals never handed to a lead and holding no claim.
    public async Task<JsonObject> SetRules(Guid principal, Guid connection, Guid project, bool? ship, IReadOnlyList<string>? autoApprove, string? lead, string? mode,
        CancellationToken ct, string? worker = null)
    {
        if (autoApprove?.FirstOrDefault(t => !Types.Contains(t)) is { } wrong)
            throw new MemoryRefused("invalid", $"{wrong} is no work type: auto-approval lists task, bug, feature or improvement, or none");
        await using var cmd = source.CreateCommand("SELECT dispatch_set_rules(@p,@c,@project,@ship,@auto,@lead,@mode,@worker)::text");
        cmd.Parameters.Add(new("worker", NpgsqlDbType.Text) { Value = (object?)worker ?? DBNull.Value });
        cmd.Parameters.AddWithValue("p", principal);
        cmd.Parameters.AddWithValue("c", connection);
        cmd.Parameters.AddWithValue("project", project);
        cmd.Parameters.Add(new("ship", NpgsqlDbType.Boolean) { Value = (object?)ship ?? DBNull.Value });
        cmd.Parameters.Add(new("auto", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = (object?)autoApprove?.ToArray() ?? DBNull.Value });
        cmd.Parameters.Add(new("lead", NpgsqlDbType.Text) { Value = (object?)lead ?? DBNull.Value });
        cmd.Parameters.Add(new("mode", NpgsqlDbType.Text) { Value = (object?)mode ?? DBNull.Value });
        try { return JsonNode.Parse((string)(await cmd.ExecuteScalarAsync(ct))!)!.AsObject(); }
        catch (PostgresException e) when (MemoryStore.Refusal(e) is { } refused) { throw refused; }
    }

    // What the operator's status prints: approvals in force by source, and the open lanes.
    public async Task<(IReadOnlyDictionary<string, long> Approvals, IReadOnlyList<(string Project, string Branch, int Tickets, DateTimeOffset Opened)> Lanes)> Summary(CancellationToken ct)
    {
        var approvals = new Dictionary<string, long>(StringComparer.Ordinal) { ["board"] = 0, ["standing"] = 0, ["owner"] = 0, ["filed"] = 0 };
        await using (var cmd = source.CreateCommand("SELECT source,count(*) FROM work_approvals WHERE withdrawn_at IS NULL GROUP BY 1"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) approvals[r.GetString(0)] = r.GetInt64(1);
        var lanes = new List<(string, string, int, DateTimeOffset)>();
        await using (var cmd = source.CreateCommand("""
            SELECT p.slug,l.branch,cardinality(l.tickets),l.opened_at FROM work_lanes l JOIN memory_projects p ON p.id=l.project_id
            WHERE l.state='open' ORDER BY l.opened_at LIMIT 100
            """))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) lanes.Add((r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetFieldValue<DateTimeOffset>(3)));
        return (approvals, lanes);
    }
}
