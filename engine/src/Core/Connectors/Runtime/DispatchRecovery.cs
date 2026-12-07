using System.Text.Json.Nodes;
using Npgsql;

namespace Knowledge.Connectors;

// Recovering a claim (docs/dev/dispatch.md, Recovering a claim; migration 138). A dispatched claim is renewed while a
// dispatch thread of its lane runs, and the lane holds its lead's own thread: a claim taken by an earlier session of that
// thread (on another provider, through another Rhythm login) that no longer holds the claim's id would never lapse. Its
// accountable lead ends it in its own name with dispatch_handoff op recover, checked in T3 as the caller like every
// hand-off, never by a label: Rhythm ends only a claim under the ticket's grant in force that the lead's own thread took,
// that a thread now stopped took, or whose thread was never found while nothing else of its lane or the lead's workers may
// still be working (dispatch_claim_recovery). A claim another live thread holds is never taken over. The ticket keeps its
// approval, lead, lane and state; the ended worker's name comes off it, and the lead or a worker it binds claims it anew.
public sealed partial class Dispatcher
{
    // What the lead is told once the claim is ended.
    public const string RecoveredWords = "Claim ended in your name: the ticket keeps its approval, its lane and its state. Claim it again under your own dispatch label, naming the lane's branch; for a Household ticket with a person as author, bind the worker first with op assign.";

    async Task<JsonObject> RecoverClaim(NpgsqlConnection db, Guid system, Connection connection, Guid project, string actor, JsonObject choice,
        CancellationToken ct)
    {
        if (Tickets(choice, true) is not [var ticket]) throw new ConnectorRefused("Recover one ticket's claim at a time.");
        var grant = Id(choice, "grant");
        var lead = Id(choice, "lead");
        var reason = Explanation(choice, "reason");
        JsonArray rows;
        // A refusal in the database's own words ends this decision's transaction, which Decide rolls back and records.
        try
        {
            rows = await DispatchStore.Rows(db, "SELECT dispatch_recover_claim(@system,@project,@c,@lead,@actor,@t,@g,@reason) AS r", ct,
                ("system", system), ("project", project), ("c", connection.Id), ("lead", lead), ("actor", actor), ("t", ticket), ("g", grant), ("reason", reason));
        }
        catch (PostgresException e) when (e.SqlState == "22023") { throw new ConnectorRefused(e.MessageText); }
        return rows[0]!["r"]!.AsObject().DeepClone().AsObject();
    }

    // The claimed refusal's words for a caller under the ticket's grant in force, when its accountable lead may end the claim
    // (migration 138's how): how to recover it, addressed to the lead. Null otherwise: the refusal keeps today's words.
    public static string? RecoveryWords(string? how) => how switch
    {
        "lead" => " For this ticket's accountable lead: the lead's own thread took that claim in an earlier session, and no live worker uses it." + RecoverHow,
        "stopped" => " For this ticket's accountable lead: the thread that took that claim has stopped, so no live worker uses it." + RecoverHow,
        "unseen" => " For this ticket's accountable lead: Rhythm found no thread holding that claim, and nothing else of its lane or of the lead's workers runs." + RecoverHow,
        _ => null,
    };

    const string RecoverHow = " The lead may end it in its own name from its own thread with dispatch_handoff op recover (project, lead, tickets: [this ticket], grant, reason), then claim again.";
}
