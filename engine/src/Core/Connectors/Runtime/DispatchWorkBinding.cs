using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace Knowledge.Connectors;

// Supplied only by the MCP work tools. The outer harness login determines principal on both calls.
public sealed record DispatchWorkClient(Dispatcher Dispatch, string? Proof);

public sealed record WorkConfirmation(bool Ok, string Status, string DispatchProof, string Message, string? Acknowledgement);
internal sealed class AwaitWorkConfirmation(WorkConfirmation reply) : Exception(reply.Message)
{
    internal WorkConfirmation Reply => reply;
}

public sealed partial class Dispatcher
{
    readonly byte[] workProofKey = RandomNumberGenerator.GetBytes(32);

    async Task<JsonObject> AssignWork(NpgsqlConnection db, Guid system, Connection connection, Guid project, string t3Project, string actor,
        Guid id, JsonObject choice, string? orchestrator, CancellationToken ct)
    {
        if (Tickets(choice, true) is not [var ticket]) throw new ConnectorRefused("Assign one ticket and its current grant at a time.");
        var grant = Id(choice, "grant");
        var worker = Field(choice, "thread", 400);
        var target = Field(choice, "target", 40);
        var thread = await runtime.WorkThread(connection, worker, activity: false, ct);
        if (!T3Runtime.InLead(thread, t3Project, actor, worker))
            throw new ConnectorRefused("Assign the accountable lead itself or its direct T3 subagent in this project.");
        // Check the current grant, household scope and outstanding claim first. The surrounding
        // decision transaction also rolls back this binding if any target check below fails.
        var rows = await DispatchStore.Returned(db, """
            SELECT dispatch_assign_work(@system,@id,@project,@c,@lead,@actor,@t,@g,@t3project,@worker,@target)
            """, ct, ("system", system), ("id", id), ("project", project), ("c", connection.Id), ("lead", Id(choice, "lead")),
            ("actor", actor), ("t", ticket), ("g", grant), ("t3project", t3Project), ("worker", worker), ("target", target));
        // A claim no live thread can use (migration 138) is said by name, with the op that ends it.
        if (rows.SingleOrDefault() is null)
            throw new ConnectorRefused("Assign an open, unclaimed Household ticket handed to you under its current grant."
                + ((string?)(await DispatchStore.Rows(db, "SELECT dispatch_claim_recovery(@t)->>'how' AS how", ct, ("t", ticket)))[0]?["how"] is "lead" or "stopped" or "unseen"
                    ? " A claim no live thread can use holds it: end it first with op recover (project, lead, tickets, grant, reason)." : ""));
        JsonObject? resolution = null;
        var (pool, offer) = await Models.Pool(runtime, connection, ct, write:false);
        if (pool.Routing is not null)
        {
            var review = worker == actor && (await DispatchStore.Rows(db,"SELECT state FROM memory_work WHERE memory_id=@t",ct,("t",ticket))).FirstOrDefault()?["state"]?.ToString() == "review";
            var info = await store.Tickets([ticket],ct);
            if (!info.TryGetValue(ticket,out var work)) throw new ConnectorRefused("That ticket is unavailable.");
            var scoped = AccountRouting.Scope(pool,offer,project,review ? "lead" : "worker",review ? null : Pin.Of(work.Tags));
            var actual = thread.GetProperty("thread");
            var account = T3Client.Text(actual,"providerInstanceId");
            var model = T3Client.Text(actual,"model");
            var candidate = scoped.Targets.FirstOrDefault(t => t.Name == target && t.Instance == account && t.Model == model);
            var config = await runtime.ReadModelSelection(connection,worker,ct);
            var (carried, existingRole) = await Models.ForThread(pool,offer,connection.Id,worker,ct,exceptTicket:ticket);
            if (existingRole is not null && !carried.Targets.Any(t => t.Instance == account && t.Model == model
                && (!carried.FixedEffort || AccountRouting.Configured(t,offer,config))))
                throw new ConnectorRefused("The thread's other assigned work requires a different account, model or effort.");
            var approvals = await store.ApprovalsOf([ticket],ct);
            if (!review && approvals.TryGetValue(ticket,out var approved))
            {
                scoped = AccountRouting.Scope(pool, offer, project,"worker",Pin.Of(work.Tags),await Models.Choice(approved.Id,true,ct));
                var expected = ModelPool.Pick(scoped,offer,await Models.Limits(connection.Id,ct),"worker",null,time.GetUtcNow()).Target;
                if (expected?.Name != target) throw new ConnectorRefused(TargetChanged(target, expected?.Name, orchestrator));
                candidate = scoped.Targets.FirstOrDefault(t => t.Name == target && t.Instance == account && t.Model == model);
            }
            if (candidate is null || (candidate.Effort is not null && !AccountRouting.Configured(candidate,offer,config))
                || ModelPool.Pick(scoped with { Targets = [candidate] },offer,await Models.Limits(connection.Id,ct),
                review ? "lead" : "worker",null,time.GetUtcNow()).Target is null)
                throw new ConnectorRefused("The thread's actual account, model and effort must match the assigned target inside its role.");
            resolution = new JsonObject { ["instance"]=account, ["model"]=model, ["effort"]=candidate.Effort,
                ["driver"]=candidate.Driver, ["reason"]=scoped.ChoiceReason ?? "Assigned target confirmed against the role." };
        }
        if (resolution is not null)
            await RecordWorkerSelection(db,system,connection.Id,ticket,choice,actor,id,resolution,ct);
        return new() { ["tickets"] = new JsonArray(ticket), ["worker"] = worker };
    }

    // An assignment whose target is no longer the one Rhythm picks for the ticket: what changed, how the lead gets the
    // current target itself, and whom it asks for a fresh arrival. Only the orchestrator sends op wake.
    internal static string TargetChanged(string target, string? expected, string? orchestrator) =>
        "Recheck the worker choice before assignment. Its target or available capacity changed: Rhythm's worker target for this ticket is now "
        + (expected is null ? "none (no eligible target has usage now)" : expected) + $", not {target}. "
        + "Get the current target with dispatch_handoff op select (project, lead, tickets [one], grant), delegate the worker on it, then assign that target. "
        + $"If no target fits or you want a fresh arrival, ask the orchestrator for one: {Dispatcher.AskOrchestrator(orchestrator)}. "
        + "Only the orchestrator sends op wake: do not send it yourself.";

    // No thread identity is present on the shared MCP credential. Rhythm issues a short-lived, operation-specific
    // challenge. The retry must match it and T3 must independently show Rhythm's acknowledgement of the
    // assigned thread's confirmation in this run. The nonce can commit only once.
    internal async Task<JsonObject?> WorkProof(Guid principal, Guid ticket, JsonObject action, string? proof, CancellationToken ct)
    {
        JsonObject? binding;
        await using (var db = await store.Source.OpenConnectionAsync(ct))
        {
            var bindings = await DispatchStore.Rows(db, $"""
                SELECT v.* FROM dispatch_bound_work v JOIN resources r ON r.id=v.ticket
                JOIN connector_connections c ON c.id=v.connection_id
                WHERE v.ticket=@t AND r.provider='memory' AND r.subject_id='household' AND r.scope='shared'
                  AND r.relationship_snapshot IS NULL AND {Database.Visible("r")} AND reads_subject(@principal,c.subject_id)
                  AND NOT EXISTS(SELECT 1 FROM memory_trash WHERE memory_id=v.ticket)
                """, ct, ("t", ticket), ("principal", principal));
            binding = bindings.FirstOrDefault() as JsonObject;
        }
        if (binding is null)
        {
            if (proof is not null) throw new MemoryRefused("forbidden", "No current worker assignment for this call.");
            return null;
        }
        var bindingId = (Guid)binding["id"]!;
        if (action["items"] is JsonArray { Count: not 1 }) throw new MemoryRefused("forbidden", "Report on each delegated ticket separately.");
        var now = time.GetUtcNow().ToUnixTimeSeconds();
        string Mac(string prefix) => Convert.ToHexString(HMACSHA256.HashData(workProofKey, Encoding.UTF8.GetBytes(
            $"{prefix}/{principal:D}/{ticket:D}/{bindingId:D}/{action.ToJsonString()}")));
        if (proof is null)
        {
            var prefix = $"{now.ToString(CultureInfo.InvariantCulture)}.{Guid.NewGuid():N}";
            throw new AwaitWorkConfirmation(new(true, "confirm_work", prefix + "." + Mac(prefix),
                "Repeat this same work call with dispatch_proof from your assigned T3 thread. The ticket is unchanged.", null));
        }
        if (proof.Length > 128) throw new MemoryRefused("invalid", "Invalid dispatch_proof.");
        var parts = proof.Split('.');
        if (parts is not [var stamp, var random, var mac]
            || !long.TryParse(stamp, CultureInfo.InvariantCulture, out var issued) || issued < now - 300 || issued > now
            || !Guid.TryParseExact(random, "N", out var nonce) || !HexDigest(mac)
            || !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(mac), Convert.FromHexString(Mac($"{stamp}.{random}"))))
            throw new MemoryRefused("forbidden", "This confirmation expired or the work call changed. Start again without dispatch_proof.");
        var worker = (string)binding["worker"]!;
        var connection = await connectors.Connection((Guid)binding["connection_id"]!, ct);
        if (connection is not { Live: true, Mode: Connection.Operate }) throw new MemoryRefused("forbidden", "The assigned T3 connection is unavailable.");
        JsonElement read;
        try { read = await runtime.WorkThread(connection, worker, activity: true, ct); }
        catch (Exception e) when (e is ConnectorRefused or RuntimeCallFailed)
        {
            throw new MemoryRefused("unavailable", "T3 could not confirm your active thread. Ask the lead to check its assignment and connection before implementation.");
        }
        var acknowledgement = Mac("ack/" + proof);
        if (!T3Runtime.InLead(read, (string?)binding["t3_project"], (string)binding["lead"]!, worker)
            || T3Runtime.WorkConfirmation(read, worker, (string)action["op"]!, proof, acknowledgement) is not { } observed)
            throw new AwaitWorkConfirmation(new(true, "awaiting_source", proof,
                "Repeat this identical call from the assigned thread. If it still awaits confirmation, have the lead check your assignment before starting work.",
                acknowledgement));
        var attestation = new JsonObject
        {
            ["binding"] = bindingId,
            ["nonce"] = nonce,
            ["run"] = observed.Run,
            ["provider"] = observed.Provider,
            ["model"] = observed.Model
        };
        var (pool, offer) = await Models.Pool(runtime, connection, ct, write:false);
        if (pool.Routing is not null)
        {
            var project = (Guid)binding["project_id"]!;
            var tickets = await store.Tickets([ticket],ct);
            if (!tickets.TryGetValue(ticket,out var work)) throw new MemoryRefused("forbidden","The assigned ticket is unavailable.");
            var review = worker == (string?)binding["lead"] && work.State == "review";
            var chosen = review ? null : await Models.Choice((Guid)binding["approval"]!,true,ct);
            var scoped = AccountRouting.Scope(pool,offer,project,review ? "lead" : "worker",review ? null : Pin.Of(work.Tags),chosen);
            var target = scoped.Targets.FirstOrDefault(t => t.Instance == observed.Provider && t.Model == observed.Model);
            var assigned = (string?)binding["target"];
            if (target is not null && target.Name != assigned)
            {
                await using var db = await store.Source.OpenConnectionAsync(ct);
                var currentClaim = (string?)action["claim"]?.ToString() ?? action["items"]?[0]?["claim"]?.ToString();
                var rows = await DispatchStore.Rows(db, """
                    SELECT dispatch_claim_target(b,nullif(@claim,'')::uuid,@provider,@model) AS target FROM dispatch_bound_work b WHERE id=@id
                    """,ct,("claim",currentClaim ?? ""),("provider",observed.Provider),("model",observed.Model),("id",bindingId));
                assigned = rows.FirstOrDefault()?["target"]?.ToString();
            }
            var (carried, otherRole) = await Models.ForThread(pool,offer,connection.Id,worker,ct,exceptTicket:ticket);
            if (otherRole is not null && !carried.Targets.Any(t => t.Instance == observed.Provider && t.Model == observed.Model))
                throw new MemoryRefused("pinned","Another assignment on this thread requires a different account or model.");
            var firstClaim = (string?)action["op"] == "claim_work" && action["claim"] is null;
            var checkEffort = scoped.FixedEffort || firstClaim && chosen?["effort"] is not null;
            if (target is null || target.Name != assigned || checkEffort && !AccountRouting.Configured(target,offer,await runtime.ReadModelSelection(connection,worker,ct)))
                throw new MemoryRefused("pinned","The observed account, model or effort is outside the assigned target or role.");
            attestation["routedTarget"] = target.Name;
            attestation["roleRules"] = pool.ProjectRules?[project.ToString("D")]?.DeepClone() ?? new JsonObject();
            attestation["routing"] = pool.Routing.DeepClone();
            attestation["poolRevision"] = pool.Revision;
            attestation["ticketPins"] = new JsonArray([.. Pin.Tags(work.Tags).Select(x => (JsonNode)x)]);
        }
        return attestation;
    }

    static bool HexDigest(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);
}

public sealed partial class T3Runtime
{
    internal async Task<JsonElement> WorkThread(Connection connection, string worker, bool activity, CancellationToken ct) =>
        await t3.Call(await Session(connection, ct), "t3_thread_read", new JsonObject
        {
            ["threadId"] = worker,
            ["view"] = activity ? "activity" : "messages",
            ["beforePosition"] = 9_007_199_254_740_991L,
            ["limit"] = activity ? 12 : 1,
            ["maxCharsPerItem"] = activity ? ClaimItemChars : 1,
            ["runLimit"] = 1,
        }, ct);

    internal static bool InLead(JsonElement read, string? project, string lead, string worker) =>
        project is not null && read.TryGetProperty("thread", out var t) && T3Client.Text(t, "threadId") == worker
        && T3Client.Text(t, "projectId") == project && t.TryGetProperty("archived", out var archived) && archived.ValueKind == JsonValueKind.False
        && (worker == lead || T3Client.Text(t, "parentThreadId") == lead && T3Client.Text(t, "relationshipToParent") == "subagent");

    internal sealed record WorkRun(string Run, string Provider, string Model);

    internal static WorkRun? WorkConfirmation(JsonElement read, string worker, string tool, string proof, string acknowledgement)
    {
        if (!read.TryGetProperty("thread", out var t) || T3Client.Text(t, "activeRunId") is not { Length: > 0 } run
            || !read.TryGetProperty("recentRuns", out var runs) || runs.ValueKind != JsonValueKind.Array
            || !read.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return null;
        var current = runs.EnumerateArray().FirstOrDefault(r => T3Client.Text(r, "runId") == run);
        var model = T3Client.Text(current, "executedModel") ?? T3Client.Text(current, "model");
        if (T3Client.Text(current, "providerInstanceId") is not { Length: > 0 } provider || string.IsNullOrWhiteSpace(model)) return null;
        foreach (var item in items.EnumerateArray())
        {
            if (!OwnCall(item, worker) || T3Client.Text(item, "runId") != run || T3Client.Text(item, "text") is not { } text
                || item.TryGetProperty("textTruncated", out var cut) && cut.ValueKind == JsonValueKind.True) continue;
            if (Parsed(text) is not { } call || ClaimTool(call["toolName"]?.ToString()) != tool) continue;
            var input = call["input"] is JsonValue raw && raw.TryGetValue<string>(out var json) ? Parsed(json) : call["input"] as JsonObject;
            // The original challenge is visible in T3. Only the worker's own explicit confirmation counts.
            // Rhythm returns the acknowledgement only after checking the exact payload and authenticated login.
            if (input?["dispatch_proof"]?.ToString() == proof && Answer(call["output"]) is { } reply
                && (string?)reply["status"] == "awaiting_source" && (string?)reply["dispatch_proof"] == proof
                && (string?)reply["acknowledgement"] == acknowledgement)
                return new(run, provider, model);
        }
        return null;
    }
}
