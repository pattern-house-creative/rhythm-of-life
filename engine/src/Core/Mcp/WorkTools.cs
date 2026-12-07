using System.ComponentModel;
using System.Text;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Knowledge.Mcp;

// The work layer's tool (docs/dev/work-layer.md, migration 102): report_work. An agent reports what it did and found on
// the tickets it holds by claim, and the tickets move by that evidence: a closing report hands them to the lead for
// review, a verification under a later claim makes them done where the project may ship, a merge closes the lane. The
// live claim is the proof, so an agent outside T3 reports exactly like one inside.
public sealed partial class MemoryTools
{
    const string ProofHelp = "When Rhythm asks for dispatch_proof, repeat the same operation with its confirmation from your assigned T3 thread.";

    static Connectors.DispatchWorkClient? WorkClient(IServiceProvider services, string? proof)
    {
        var host = services.GetService<Adapters.AdapterRegistry>()?.Enabled.OfType<Connectors.ConnectorHost>().SingleOrDefault();
        if (host is not null) return new(host.Dispatch, proof);
        if (proof is not null) throw new MemoryRefused("forbidden", "The T3 connector must be available to confirm delegated work.");
        return null;
    }

    [McpServerTool(Name = ReportWorkTool, ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    public Task<CallToolResult> ReportWork(IServiceProvider services,
        [Description("A new UUID you make for this report; repeat it unchanged on a retry, and the same report answers again without moving anything.")] Guid report_id,
        [Description("The work item reported on.")] Guid ticket,
        [Description("The claim_id claim_work gave you for it: only the live claim holder reports.")] Guid claim_id,
        [Description("The revision of the ticket you read.")] int expected_revision,
        [Description("receipt (a step done or found), check (something a person must run; give check), or closing (the lane's work is done: hands it over for review).")] string kind,
        [Description("What was done or found, one line, at most 600 characters.")] string outcome,
        [Description("More tickets of the same lane, at most 19, each {ticket, claim_id, expected_revision}, for a lane-wide receipt or closing.")] JsonArray? also = null,
        [Description("The branch the work is on, at most 200 characters with no spaces: a ticket with no lane joins or opens that branch's lane; one in a lane must name its branch.")] string? branch = null,
        [Description("At most 10 of {kind: commit, pull_request or url, ref}.")] JsonArray? links = null,
        [Description("At most 10 decisions made, one line each, at most 300 characters.")] string[]? decisions = null,
        [Description("At most 10 approaches ruled out, one line each, at most 300 characters.")] string[]? ruled_out = null,
        [Description("What is left, one line, at most 600 characters.")] string? remaining = null,
        [Description("kind receipt only, the lead's verification: {criterion (quoted from the ticket), evidence, checks}. checks is one flat object of each required Completion check's name to one line of its destination evidence, such as checks: {\"private-main\": \"merged as 1a2b3c4\"} (at most 20 names of 1 to 160 characters, each value one line of at most 800). Made under a claim taken after the ticket entered Review.")] JsonObject? verified = null,
        [Description("kind receipt only: a named team action with a timed re-check, {owner, action, trigger, check_at (a future ISO time with its offset)}.")] JsonObject? next = null,
        [Description("kind check only, required there: something a person must run, {owner (a person's id or household), action, reason, resumes}. A question is not a check: ask it in your own thread.")] JsonObject? check = null,
        [Description("kind receipt only: the lane's branch was merged, {into (the branch merged into), commit (its id in hex)}. May go with verified.")] JsonObject? merged = null,
        [Description("At most 10 ids of obsolete checks this report retires; with verified, next or check.")] string[]? supersedes = null,
        CancellationToken cancellationToken = default, [Description(ProofHelp)] string? dispatch_proof = null) =>
        Run(services, ReportWorkTool, async (principal, store) =>
        {
            if (!WorkOn(services)) throw new MemoryRefused("off", "Work items are off in this install (memory.work)");
            var items = new List<WorkReportItem> { new(ticket, claim_id, expected_revision) };
            if (also is not null)
            {
                if (also.Count > WorkStore.MaxTickets - 1) throw new MemoryRefused("invalid", $"also names at most {WorkStore.MaxTickets - 1} more tickets of the same lane");
                foreach (var more in also)
                    items.Add(more is JsonObject o && Guid.TryParse((string?)o["ticket"], out var t) && Guid.TryParse((string?)o["claim_id"], out var c)
                        && o["expected_revision"] is JsonValue v && v.TryGetValue<int>(out var rev)
                        ? new(t, c, rev) : throw new MemoryRefused("invalid", "Each of also is {ticket, claim_id, expected_revision}"));
            }
            var body = new JsonObject { ["outcome"] = outcome };
            if (links is not null) body["links"] = links.DeepClone();
            if (decisions is not null) body["decisions"] = new JsonArray([.. decisions.Select(d => (JsonNode?)d)]);
            if (ruled_out is not null) body["ruled_out"] = new JsonArray([.. ruled_out.Select(d => (JsonNode?)d)]);
            if (remaining is not null) body["remaining"] = remaining;
            // verified.checks in the one shape work_report takes, refused here in words that name it before the database is asked.
            if (verified?["checks"] is { } checks && !ChecksShape(checks)) throw new MemoryRefused("invalid", ChecksWords);
            if (verified is not null) body["verified"] = verified.DeepClone();
            if (next is not null) body["next"] = next.DeepClone();
            if (check is not null) body["check"] = check.DeepClone();
            if (merged is not null) body["merged"] = merged.DeepClone();
            if (supersedes is not null) body["supersedes"] = new JsonArray([.. supersedes.Select(d => (JsonNode?)d)]);
            var answer = await new WorkStore(store.Source).Report(principal, report_id, items, (kind ?? "").Trim().ToLowerInvariant(), body, branch,
                Call(services), cancellationToken, WorkClient(services, dispatch_proof));
            return Reported(answer);
        });

    public const string ChecksWords = "verified.checks is one flat object of each Completion check's name to one line of its destination evidence, "
        + "such as checks: {\"private-main\": \"merged as 1a2b3c4\"}: at most 20 names of 1 to 160 characters, each value one line of at most 800 characters. "
        + "Not a text line, not a list and not nested objects. Nothing was reported.";

    // The shape work_report's verified branch takes for checks (106_slim_dispatch.sql): an object of at most 20 names, each
    // 1 to 160 characters with no control character, to a string of one line, at most 800 characters.
    static bool ChecksShape(JsonNode checks) => checks is JsonObject o && o.Count <= 20 && o.All(e =>
        e.Key.Trim().Length is >= 1 and <= 160 && !e.Key.Any(char.IsControl)
        && e.Value is JsonValue v && v.TryGetValue<string>(out var line) && line.Trim().Length is >= 1 and <= 800 && !line.Any(char.IsControl));

    static MemoryToolWorkReport Reported(JsonObject a)
    {
        var tickets = (a["tickets"] as JsonArray ?? []).OfType<JsonObject>().Select(t => new MemoryToolReportTicket(
            Guid.Parse((string)t["id"]!), (int)t["revision"]!, (string)t["state"]!,
            t["moved"] is JsonObject m ? new MemoryToolReportMove((string)m["from"]!, (string)m["to"]!) : null, (bool?)t["claimEnded"] == true)).ToArray();
        var lane = a["lane"] is JsonObject l ? new MemoryToolReportLane(Guid.Parse((string)l["id"]!), (string)l["branch"]!, (string)l["state"]!) : null;
        var checks = (a["checks"] as JsonArray ?? []).Select(c => Guid.Parse((string)c!)).ToArray();
        var waiting = (string?)a["waitingFor"];
        var replayed = (bool?)a["replayed"] == true;
        var said = new StringBuilder(replayed ? "This report was recorded already: nothing moved again. " : $"Reported on {tickets.Length} ticket(s). ");
        foreach (var t in tickets.Where(t => t.Moved is not null)) said.Append($"{t.Id:D} moved from {t.Moved!.From} to {t.Moved.To}. ");
        if (tickets.Any(t => t.ClaimEnded)) said.Append("The claim on each ticket it moved to Review or Done, or verified, has ended. ");
        said.Append(waiting switch
        {
            "lead" => "It waits for the lead: the lead verifies it under a claim taken from now on.",
            "owner" => "It waits for the owner: this project's lead may not merge and deploy without asking, so a check is under Needs you.",
            _ => "",
        });
        return new(true, Guid.Parse((string)a["reportId"]!), lane, tickets, waiting, checks, replayed, said.ToString().Trim());
    }
}

public sealed record MemoryToolWorkReport(bool Ok, Guid ReportId, MemoryToolReportLane? Lane, IReadOnlyList<MemoryToolReportTicket> Tickets, string? WaitingFor,
    IReadOnlyList<Guid> Checks, bool Replayed, string Message);
public sealed record MemoryToolReportLane(Guid Id, string Branch, string State);
public sealed record MemoryToolReportTicket(Guid Id, int Revision, string State, MemoryToolReportMove? Moved, bool ClaimEnded);
public sealed record MemoryToolReportMove(string From, string To);

// dispatch_handoff (docs/dev/dispatch.md, The hand-off tool): the orchestrator's choices of leads and a lead's propose,
// gated with the work tools and the connectors. A lead chooses its workers without it.
public sealed partial class HarnessTools
{
    static bool DispatchToolOn(RhythmConfig config) => MemorySettings.WorkOn(config) && config.Adapter("connectors").Bool("enabled", true);

    [ModelContextProtocol.Server.McpServerTool(Name = "dispatch_handoff", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true)]
    public async Task<string> DispatchHandoff(IServiceProvider services, Guid decisionId, System.Text.Json.JsonElement choice, CancellationToken cancellationToken = default)
    {
        if (decisionId == Guid.Empty || choice.ValueKind != System.Text.Json.JsonValueKind.Object || choice.GetRawText().Length > Connectors.Dispatcher.MaxChoiceChars)
            throw new ModelContextProtocol.McpException($"Supply a decision UUID and a choice object of at most {Connectors.Dispatcher.MaxChoiceChars} characters.");
        var host = services.GetRequiredService<Adapters.AdapterRegistry>().Enabled.OfType<Connectors.ConnectorHost>().SingleOrDefault()
            ?? throw new ModelContextProtocol.McpException("The T3 connector is off.");
        try
        {
            // op file saves a ticket through the memory tools' own store (its check for copies included), as the caller; a
            // filing longer as sent than T3's record of the call can hold whole is refused here, by what the client sent.
            if (choice.TryGetProperty("op", out var op) && op.ValueKind == System.Text.Json.JsonValueKind.String && op.GetString()?.Trim() == "file"
                && Connectors.Dispatcher.FiledChoiceTooLong(choice.GetRawText().Length) is { } tooLong)
                throw new ModelContextProtocol.McpException(tooLong);
            var caller = Principal();
            var filer = new Connectors.Filer(MemoryTools.Store(services), caller, MemoryTools.ClientName(services));
            return (await host.Dispatch.Handoff(caller, decisionId, JsonNode.Parse(choice.GetRawText())!.AsObject(), cancellationToken, filer)).ToJsonString();
        }
        catch (Exception e) when (e is Connectors.ConnectorRefused or Connectors.RuntimeCallFailed or FormatException or System.Text.Json.JsonException)
        { throw new ModelContextProtocol.McpException(e.Message); }
    }
}
