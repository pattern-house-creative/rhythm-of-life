using System.Text.Json.Nodes;
using Npgsql;

namespace Knowledge.Connectors;

public sealed partial class Dispatcher
{
    async Task<JsonObject?> LeadSelection(Connection connection, Guid project, JsonObject decision, CancellationToken ct)
    {
        if (!decision.ContainsKey("selection")) return null;
        var choice = decision["selection"] as JsonObject ?? throw new ConnectorRefused("selection is a model choice object.");
        var (pool, offer) = await Models.Pool(runtime, connection, ct, write: false, requested:choice);
        var target = AccountRouting.Choose(pool, offer, project, "lead", null, choice, await Models.Limits(connection.Id, ct), time.GetUtcNow());
        return RecordedChoice(target, (string)choice["reason"]!);
    }

    static JsonObject RecordedChoice(PickedTarget target, string reason) => new()
    {
        ["instance"] = target.Instance, ["model"] = target.Model, ["effort"] = target.Effort, ["reason"] = reason
    };

    static async Task RecordWorkerSelection(NpgsqlConnection db, Guid principal, Guid connection, Guid ticket,
        JsonObject decision, string actor, Guid? binding, JsonObject selection, CancellationToken ct)
    {
        var result = await DispatchStore.Rows(db, """
            SELECT dispatch_worker_selection(@p,@t,@g,@l,@c,@actor,nullif(@b,'')::uuid,@v::jsonb) AS saved
            """,ct,("p",principal),("t",ticket),("g",Id(decision,"grant")),("l",Id(decision,"lead")),("c",connection),
            ("actor",actor),("b",binding?.ToString() ?? ""),("v",selection.ToJsonString()));
        if ((bool?)result[0]?["saved"] != true) throw new ConnectorRefused("The worker assignment or grant changed. Read it again.");
    }

    async Task<JsonObject> SelectWorker(NpgsqlConnection db, Guid principal, Connection connection, Guid project, string actor, JsonObject decision, CancellationToken ct)
    {
        if (Tickets(decision, true) is not [var ticket]) throw new ConnectorRefused("Select a worker model for one ticket.");
        var rows = await DispatchStore.Rows(db, """
            SELECT a.id,m.tags,a.model_choice FROM work_approvals a JOIN dispatch_leads l ON l.id=a.lead JOIN memories m ON m.id=a.ticket
            WHERE a.ticket=@t AND a.withdrawn_at IS NULL AND a.grant_id=@g AND l.connection_id=@c AND a.project_id=@p
              AND l.id=@l AND l.thread=@actor AND l.state='running' AND (memory_work_claim(a.ticket)).claim_id IS NULL
            """,ct,("t",ticket),("g",Id(decision,"grant")),("p",project),("c",connection.Id),("actor",actor),("l",Id(decision,"lead")));
        if (rows.Count != 1) throw new ConnectorRefused("Select for an unclaimed ticket handed to your lead under this grant.");
        var pin = Pin.Of(rows[0]!["tags"]!.AsArray().Select(n => (string)n!));
        var (pool, offer) = await Models.Pool(runtime, connection, ct, write:false, requested:decision["selection"] as JsonObject);
        var limits = await Models.Limits(connection.Id, ct);
        var now = time.GetUtcNow();
        var scoped = AccountRouting.Scope(pool, offer, project, "worker", pin,rows[0]!["model_choice"] as JsonObject);
        var pick = ModelPool.Pick(scoped, offer, limits, "worker", pin, now);
        var selected = pick.Target;
        var reason = pick.Reason;
        if (decision.ContainsKey("selection"))
        {
            var choice = decision["selection"] as JsonObject ?? throw new ConnectorRefused("selection names instance, model, effort and reason.");
            selected = AccountRouting.Choose(pool, offer, project, "worker", pin, choice, limits, now);
            reason = (string)choice["reason"]!;
            await RecordWorkerSelection(db,principal,connection.Id,ticket,decision,actor,null,RecordedChoice(selected,reason),ct);
        }
        return new() { ["tickets"] = new JsonArray(ticket), ["target"] = selected is null ? null : DelegateTarget(selected),
            ["name"] = selected?.Name, ["reason"] = reason };
    }
}
