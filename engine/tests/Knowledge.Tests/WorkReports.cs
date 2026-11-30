using System.Text.Json.Nodes;
using Knowledge;
using Npgsql;

namespace Knowledge.Tests;

// The work layer's reports as the tests make them (WorkStore.Report, migration 102), and the steps a lead takes to finish
// approved work: a closing report, a claim taken after it, and the verification.
internal static class WorkReports
{
    public static Task<JsonObject> Report(NpgsqlDataSource source, Guid principal, Guid ticket, Guid claim, int revision, string kind, JsonObject body,
        string? branch = null, Guid? report = null, IReadOnlyList<WorkReportItem>? also = null, MemoryCall? call = null) =>
        new WorkStore(source).Report(principal, report ?? Guid.NewGuid(), [new(ticket, claim, revision), .. also ?? []], kind, body, branch, call ?? MemoryLogins.Mcp, default);

    public static async Task<int> Revision(NpgsqlDataSource source, Guid ticket) =>
        Convert.ToInt32(await MemoryRows.Scalar(source, "SELECT revision FROM memories WHERE id=@i", ("i", ticket)));

    public static async Task<Guid> LiveClaim(NpgsqlDataSource source, Guid ticket) =>
        (Guid)(await MemoryRows.Scalar(source, "SELECT claim_id FROM memory_work_claims WHERE memory_id=@i AND expires_at>now()", ("i", ticket)))!;

    // A project's rules, set as the operator sets them.
    // The project is made when it does not exist yet, and its rules are kept with every T3 that has dispatch settings.
    public static Task Rules(NpgsqlDataSource source, string project, bool ship, params string[] autoApprove) =>
        MemoryRows.Run(source, """
            INSERT INTO memory_projects(id,subject_id,slug,name) SELECT gen_random_uuid(),'household',@p,@p WHERE NOT EXISTS(SELECT 1 FROM memory_projects WHERE slug=@p);
            UPDATE dispatch_settings SET project_rules=project_rules||(SELECT jsonb_object_agg(p.id::text,jsonb_build_object('ship',@s,'autoApprove',to_jsonb(@a::text[])))
              FROM memory_projects p WHERE p.slug=@p)
            """, ("p", project), ("s", ship), ("a", autoApprove));

    // The holder of the live claim hands the ticket over: a closing report, which moves it to Review and ends the claim.
    public static async Task<JsonObject> Close(NpgsqlDataSource source, Guid principal, Guid ticket, string outcome = "DEMO work done and checked.", string? branch = null) =>
        await Report(source, principal, ticket, await LiveClaim(source, ticket), await Revision(source, ticket), "closing", new JsonObject { ["outcome"] = outcome }, branch);

    // The lead verifies under the claim it took after the closing report.
    public static async Task<JsonObject> Verify(NpgsqlDataSource source, Guid principal, Guid ticket, string criterion, string evidence, JsonObject? checks = null) =>
        await Report(source, principal, ticket, await LiveClaim(source, ticket), await Revision(source, ticket), "receipt", new JsonObject
        {
            ["outcome"] = evidence,
            ["verified"] = checks is null ? new JsonObject { ["criterion"] = criterion, ["evidence"] = evidence }
                : new JsonObject { ["criterion"] = criterion, ["evidence"] = evidence, ["checks"] = checks.DeepClone() },
        });
}
