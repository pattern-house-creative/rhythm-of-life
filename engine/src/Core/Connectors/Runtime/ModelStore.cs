using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace Knowledge.Connectors;

// A change of a followed thread's model, or a stop Rhythm read (migration 105, docs/dev/model-pool.md, Moves).
public sealed record ModelMove(Guid Id, Guid Connection, string Thread, string Role, string Why, string? FromInstance, string? FromModel, string? FromTarget,
    string? ToInstance, string? ToModel, string? ToEffort, string? ToTarget, string? SourceRun, string State, int Attempts, DateTimeOffset NextAt,
    DateTimeOffset? Until, Guid? Request, Guid? Principal, string? Reason, string Key, DateTimeOffset? ReturnedAt, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public const string Waiting = "waiting", Sent = "sent", Done = "done", Superseded = "superseded", GaveUp = "gave_up", Ignored = "ignored";
    public bool Open => State is Waiting or Sent;
    public bool Away => State == Done && ReturnedAt is null && Why is "limit" or "learned" or "launch" or "carried";
    // When this change was made. A move that took a thread away is touched again when the thread returns (returned_at
    // and updated_at are set together), so a returned move counts from when it was made, never from its return.
    public DateTimeOffset SetAt => ReturnedAt is null ? UpdatedAt : CreatedAt;
}

// The model pool's records: the pool of each T3 (dispatch_settings.model_pool), the usage limits of each T3 (model_limits)
// and the moves of followed threads (model_moves). Limits and moves are written only through their database functions
// (105), as the caller: the engine's dispatch login unless another is named (the operator's, or the app's for a person's
// switch).
public sealed partial class ModelStore(NpgsqlDataSource source, Guid? caller = null)
{
    public NpgsqlDataSource Source => source;
    Guid? engine;
    async Task<Guid> Caller(CancellationToken ct) => caller ?? (engine ??= await new Principals(source).System(Dispatcher.PrincipalName, ct));

    // ---- the pool ----

    public async Task<JsonObject?> Column(Guid connection, CancellationToken ct) => (await ReadPool(connection, ct)).Column;

    async Task<(bool Configured, JsonObject? Column, JsonObject? Refused, JsonObject? Rules, JsonObject? Foreign)> ReadPool(Guid connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT model_pool::text,refused_options::text,project_rules::text,(
              SELECT jsonb_object_agg(r.key,jsonb_build_object('lead',r.value ?| ARRAY['leadRoute','lead'],
                'worker',r.value ?| ARRAY['workerRoute','worker']))::text
              FROM dispatch_settings other CROSS JOIN LATERAL jsonb_each(other.project_rules) r
              WHERE other.connection_id<>@c AND r.value ?| ARRAY['leadRoute','workerRoute','lead','worker'])
            FROM dispatch_settings WHERE connection_id=@c
            """);
        cmd.Parameters.AddWithValue("c", connection);
        await using var row = await cmd.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return (false, null, null, null, null);
        return (true, row.IsDBNull(0) ? null : JsonNode.Parse(row.GetString(0))?.AsObject(), JsonNode.Parse(row.GetString(1))?.AsObject(), JsonNode.Parse(row.GetString(2))?.AsObject(),
            row.IsDBNull(3) ? null : JsonNode.Parse(row.GetString(3))?.AsObject());
    }

    // The pool in force for a T3 and what it offers now: the saved one, else the one built from T3's listing. Each T3 with
    // dispatch settings keeps its own pool; another T3 has the one built from its own listing. An auto pool that changed is
    // written back, so the claim check (dispatch_claim_guard, work_lane_admits) reads its targets and their families.
    // write false: nothing is written back (a caller inside a transaction that holds the settings row).
    public async Task<(Pool Pool, ModelOffer Offer)> Pool(T3Runtime runtime, Connection connection, CancellationToken ct, bool write = true, JsonObject? requested = null)
    {
        var (mine, column, refused, rules, foreign) = await ReadPool(connection.Id, ct);
        var writes = mine && write;
        IReadOnlyList<PoolTarget>? saved = null;
        try { var (targets, auto, _, _, _) = ModelPool.Stored(column); saved = auto ? null : targets; }
        catch (FormatException) { }
        var wanted = (saved ?? []).ToList();
        if (column?["routing"] is JsonObject routing)
        {
            if (requested?["instance"] is JsonValue account && account.TryGetValue<string>(out var instance)
                && ModelPool.InstancePattern().IsMatch(instance) && requested["model"] is JsonValue name
                && name.TryGetValue<string>(out var modelId) && ModelPool.ModelPattern().IsMatch(modelId))
                wanted.Add(new("",instance,null,modelId));
            var accounts = (routing["pools"] as JsonObject ?? []).SelectMany(p => (p.Value as JsonArray ?? []).OfType<JsonObject>()).ToArray();
            foreach (var member in accounts)
                if ((string?)member["instance"] is { } i && (string?)member["model"] is { } m) wanted.Add(new("",i,null,m));
            await using (var chosen = source.CreateCommand("""
                SELECT model_choice->>'instance',model_choice->>'model' FROM dispatch_leads WHERE connection_id=@c AND state<>'closed' AND model_choice IS NOT NULL
                UNION SELECT a.model_choice->>'instance',a.model_choice->>'model' FROM work_approvals a JOIN dispatch_leads d ON d.id=a.lead
                  WHERE d.connection_id=@c AND d.state<>'closed' AND a.withdrawn_at IS NULL AND a.model_choice IS NOT NULL
                UNION SELECT DISTINCT t.provider,t.model FROM agent_threads t WHERE t.connection_id=@c AND t.gone_at IS NULL AND NOT t.archived
                  AND t.provider IS NOT NULL AND t.model IS NOT NULL AND (dispatch_thread(@c,t.thread_id)
                    OR EXISTS(SELECT FROM dispatch_settings s WHERE s.connection_id=@c AND s.orchestrator=t.thread_id))
                """))
            {
                chosen.Parameters.AddWithValue("c",connection.Id);
                await using var records = await chosen.ExecuteReaderAsync(ct);
                while (await records.ReadAsync(ct)) wanted.Add(new("",records.GetString(0),null,records.GetString(1)));
            }
            foreach (var row in (rules ?? []).SelectMany(p => new[] { p.Value?["leadRoute"],p.Value?["workerRoute"] }).Append(routing["orchestrator"]).OfType<JsonObject>())
            {
                if ((string?)row["model"] is not { } model) continue;
                var src = (string?)row["source"] ?? "";
                var instances = src.StartsWith("account:",StringComparison.Ordinal) ? new[] { src[8..] } : accounts.Select(m => (string)m["instance"]!);
                foreach (var i in instances) wanted.Add(new("",i,null,model));
            }
        }
        var offer = await runtime.Offer(connection, wanted, ct);
        if (offer.Known && writes) await KeepOffer(connection.Id, offer, wanted, ct);
        Pool pool;
        try { pool = ModelPool.Resolve(column, offer, refused) with { ProjectRules = rules, ForeignRules=foreign }; }
        catch (FormatException) { return (ModelPool.Empty, offer); }
        // A target saved while T3 did not list its instance gets its driver (so its family) once T3 lists it.
        if (writes && !pool.Auto && offer.Known && column is not null && pool.Targets.Any(t => t.Driver is null && offer.Instance(t.Instance) is not null))
        {
            pool = pool with { Targets = [.. pool.Targets.Select(t => t.Driver is null && offer.Instance(t.Instance) is { } i ? t with { Driver = i.Driver } : t)] };
            var updated = (JsonObject)column.DeepClone();
            updated["targets"] = new JsonArray([.. pool.Targets.Select(t => (JsonNode)t.Json())]);
            await using var cmd = source.CreateCommand("UPDATE dispatch_settings SET model_pool=@p::jsonb WHERE model_pool=@was::jsonb AND connection_id=@c");
            cmd.Parameters.AddWithValue("p", updated.ToJsonString()); cmd.Parameters.AddWithValue("was", column.ToJsonString());
            cmd.Parameters.AddWithValue("c", connection.Id);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        if (pool.Auto && pool.Routing is null && pool.Targets.Count > 0 && writes)
        {
            var written = column?["targets"] is JsonArray old ? old.ToJsonString() : null;
            var now = new JsonArray([.. pool.Targets.Select(t => (JsonNode)t.Json(auto: true))]);
            if (written != now.ToJsonString())
            {
                var updated = (JsonObject?)column?.DeepClone() ?? [];
                updated["targets"] = now;
                await using var cmd = source.CreateCommand("UPDATE dispatch_settings SET model_pool=@p::jsonb WHERE model_pool IS NOT DISTINCT FROM @was::jsonb AND connection_id=@c");
                cmd.Parameters.AddWithValue("p", updated.ToJsonString()); cmd.Parameters.AddWithValue("c", connection.Id);
                cmd.Parameters.Add(new("was", NpgsqlDbType.Text) { Value = (object?)column?.ToJsonString() ?? DBNull.Value });
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }
        return (pool, offer);
    }

    // What a T3 that dispatches last said it can run, kept for the operator's commands (they do not reach T3): written
    // when it changed or is older than T3Runtime.OfferFor. An answer too long for the column keeps only the pool's models
    // (and each instance's first), and one still too long is not kept: the move pass and decisions never fail on it.
    public const int MaxOffer = 60000;
    internal async Task KeepOffer(Guid connection, ModelOffer offer, IReadOnlyList<PoolTarget>? saved, CancellationToken ct)
    {
        JsonObject Kept(JsonObject json) => new() { ["connection"] = connection.ToString("D"), ["at"] = T3Runtime.Instant(DateTimeOffset.UtcNow), ["offer"] = json };
        // The column's check counts jsonb's own text, which spaces each separator: counted here the same way.
        static bool Fits(JsonObject json) => json.ToJsonString() is var text && text.Length + text.Count(c => c is ',' or ':') <= MaxOffer;
        var kept = Kept(offer.Json());
        if (!Fits(kept)) kept = Kept(offer.Json(new HashSet<(string, string)>((saved ?? []).Select(t => (t.Instance, t.Model)))));
        if (!Fits(kept)) return;
        await using var cmd = source.CreateCommand("""
            UPDATE dispatch_settings SET model_offer=@o::jsonb WHERE connection_id=@c AND (model_offer IS NULL OR model_offer->'offer'<>(@o::jsonb)->'offer'
              OR model_offer->>'connection'<>@c::text OR (model_offer->>'at')::timestamptz<now()-@every::interval)
            """);
        cmd.Parameters.AddWithValue("o", kept.ToJsonString()); cmd.Parameters.AddWithValue("c", connection);
        cmd.Parameters.AddWithValue("every", T3Runtime.OfferFor);
        try { await cmd.ExecuteNonQueryAsync(ct); }
        catch (PostgresException e) when (e.SqlState is "23514" or "54000") { }
    }

    // What a T3 last said it can run, as the engine read it, and when; Unknown when the engine has not read it.
    public async Task<(ModelOffer Offer, DateTimeOffset? At)> KeptOffer(Guid connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT model_offer::text FROM dispatch_settings WHERE connection_id=@c AND model_offer->>'connection'=connection_id::text");
        cmd.Parameters.AddWithValue("c", connection);
        if (await cmd.ExecuteScalarAsync(ct) is not string json || JsonNode.Parse(json) is not JsonObject kept || kept["offer"] is not JsonObject offer)
            return (ModelOffer.Unknown, null);
        using var doc = System.Text.Json.JsonDocument.Parse(offer.ToJsonString());
        return (ModelOffer.From(doc.RootElement), DateTimeOffset.TryParse((string?)kept["at"], System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : null);
    }

    // The pool in force as the operator's commands see it: the saved one, else the one built from the kept offer.
    public async Task<(Pool Pool, ModelOffer Offer, DateTimeOffset? At)> KeptPool(Guid connection, CancellationToken ct)
    {
        var (offer, at) = await KeptOffer(connection, ct);
        var (_, column, refused, rules, foreign) = await ReadPool(connection, ct);
        return (ModelPool.Resolve(column, offer, refused) with { ProjectRules = rules, ForeignRules=foreign }, offer, at);
    }

    // The operator (or a page where page settings let it: by "page") saves a T3's pool: targets (null keeps the auto pool),
    // reserve instances and the orchestrator's pin. A configured event records it, and who. expected: when Check, the save
    // goes only while the saved pool's revision (its savedAt, to the millisecond; null when none was saved) is that one.
    public async Task SavePool(Guid principal, Guid connection, IReadOnlyList<PoolTarget>? targets, IReadOnlyList<string> reserve, string? orchestrator,
        CancellationToken ct, string by = "operator", (bool Check, string? Revision) expected = default)
    {
        var existing = await Column(connection,ct);
        var importing = existing?["routing"] is not null;
        if (importing && targets is null)
        {
            var (offer,_) = await KeptOffer(connection,ct);
            targets = ModelPool.Auto(offer,reserve);
            if (targets.Count == 0) throw new ConnectorRefused("Read the connected account catalog before importing a legacy auto pool.");
        }
        var pool = new JsonObject();
        if (targets is not null) pool["targets"] = new JsonArray([.. targets.Select(t => (JsonNode)t.Json())]);
        if (reserve.Count > 0) pool["reserveInstances"] = new JsonArray([.. reserve.Select(r => (JsonNode)r)]);
        if (orchestrator is not null) pool["orchestrator"] = orchestrator;
        await using var cmd = source.CreateCommand("""
            WITH k AS (UPDATE dispatch_settings SET model_pool=@pool::jsonb||
                CASE WHEN @import THEN jsonb_build_object('routing',dispatch_migrate_pools(@pool::jsonb),'legacyImport',true) ELSE '{}'::jsonb END||
                jsonb_build_object('savedAt',to_char(
                greatest(clock_timestamp(),(model_pool->>'savedAt')::timestamptz+interval '1 millisecond') AT TIME ZONE 'UTC',
                'YYYY-MM-DD"T"HH24:MI:SS.MS"Z"')),refused_options='{}',changed_by=@p,changed_at=now() WHERE connection_id=@c
                AND (NOT coalesce(model_pool ? 'routing',false) OR model_pool->>'legacyImport'='true'
                  OR model_pool-'legacyAuto'=jsonb_build_object('routing',dispatch_migrate_pools(NULL))
                    AND NOT EXISTS(SELECT FROM jsonb_each(project_rules) r WHERE r.value ?| ARRAY['leadRoute','workerRoute']))
                AND model_pool IS NOT DISTINCT FROM @prior::jsonb
                AND (NOT @check OR model_pool->>'savedAt' IS NOT DISTINCT FROM @rev::text) RETURNING mode,model_pool)
            INSERT INTO dispatch_log(principal_id,event,mode,connection_id,detail) SELECT @p,'configured',mode,@c,jsonb_build_object('modelPool',model_pool-'routing'-'legacyImport','by',@by::text) FROM k
            """);
        cmd.Parameters.AddWithValue("pool", pool.ToJsonString()); cmd.Parameters.AddWithValue("p", principal); cmd.Parameters.AddWithValue("c", connection);
        cmd.Parameters.AddWithValue("by", by); cmd.Parameters.AddWithValue("check", expected.Check);
        cmd.Parameters.AddWithValue("import",importing);
        Text(cmd,"prior",existing?.ToJsonString());
        cmd.Parameters.Add(new("rev", NpgsqlDbType.Text) { Value = (object?)expected.Revision ?? DBNull.Value });
        if (await cmd.ExecuteNonQueryAsync(ct) == 0)
        {
            if (!await Configured(connection,ct)) throw new ConnectorRefused("Dispatch is not configured for that T3 (rhythm dispatch configure --connection <id>).");
            if (!JsonNode.DeepEquals(existing,await Column(connection,ct)) || expected.Check && expected.Revision != (string?)existing?["savedAt"])
                throw new ConnectorRefused(AgentTeam.StalePool);
            throw new ConnectorRefused("This T3 has saved role account policies. Use dispatch routing to edit them.");
        }
    }

    // T3 refused a launch on a target for the model options it sent (T3Runtime.OptionsRefused): the target is passed over by
    // every pick until the pool is saved again (refused_options is cleared by a save), and the operator is told
    // once, a notice for a person (dispatch inbox, and Agent Team's Models tab shows the target). Marked only on the pool the
    // launch was picked from. The marker and its operator notice commit together.
    public async Task PassOver(Guid connection, PickedTarget target, CancellationToken ct)
    {
        var sent = target.Effort is { } e && target.Option is { } o ? $" ({o} {e})" : "";
        var why = $"T3 refused the model options a launch on {target.Name} sent{sent}";
        await using var cmd = source.CreateCommand("""
            WITH marked AS (
            UPDATE dispatch_settings SET refused_options=refused_options||
                jsonb_build_object(@t::text,jsonb_build_object('at',to_char(now() AT TIME ZONE 'UTC','YYYY-MM-DD"T"HH24:MI:SS"Z"'),'why',@w::text))
            WHERE connection_id=@c AND NOT (refused_options ? @t)
              AND coalesce(model_pool->>'savedAt','none')=@rev
            RETURNING connection_id)
            SELECT dispatch_notice(connection_id,'refused',NULL,'person',NULL,NULL,@notice,@key,NULL,NULL,NULL) FROM marked
            """);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", target.Name); cmd.Parameters.AddWithValue("w", why);
        Text(cmd, "rev", target.PoolRevision);
        cmd.Parameters.AddWithValue("notice", $"{why}. Check its option and effort, then save the pool to try it again.");
        cmd.Parameters.AddWithValue("key", $"options:{connection:N}:{target.Name}:{target.PoolRevision}");
        await cmd.ExecuteNonQueryAsync(ct);
    }

    async Task<bool> Configured(Guid connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT EXISTS(SELECT 1 FROM dispatch_settings WHERE connection_id=@c)");
        cmd.Parameters.AddWithValue("c", connection);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    // A project's lead pin (its dispatch rule lead), or none.
    public async Task<Pin?> LeadPin(Guid project, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT dispatch_rule(@p,'lead')#>>'{}'");
        cmd.Parameters.AddWithValue("p", project);
        return Pin.Parse(await cmd.ExecuteScalarAsync(ct) as string);
    }

    // The lead pin of the project a running lead of this T3 leads from this thread, or none (no running lead there).
    public async Task<Pin?> RunningLeadPin(Guid connection, string thread, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT dispatch_rule(project_id,'lead')#>>'{}' FROM dispatch_leads
            WHERE connection_id=@c AND thread=@t AND state='running' ORDER BY created_at LIMIT 1
            """);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", thread);
        return Pin.Parse(await cmd.ExecuteScalarAsync(ct) as string);
    }

    // The requirement a followed thread runs under before Rhythm starts its next turn (docs/dev/model-pool.md, Moves): a
    // worker's require pin inherited from its project, or a running lead's project lead pin when that requires. Else none.
    public async Task<(Pin Pin, string Role)?> Required(Guid connection, string thread, CancellationToken ct)
    {
        var rules = await WorkerPins(connection, thread, ct);
        if (rules.InheritsRequire) return (rules.Effective()!, "worker");
        return await RunningLeadPin(connection, thread, ct) is { Require: true } lead ? (lead, "lead") : null;
    }

    // A project's worker pin (its dispatch rule worker), or none: the pin of its tickets that carry none of their own.
    public async Task<Pin?> WorkerPin(Guid project, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT dispatch_rule(@p,'worker')#>>'{}'");
        cmd.Parameters.AddWithValue("p", project);
        return Pin.Parse(await cmd.ExecuteScalarAsync(ct) as string);
    }

    // The worker pins of these projects (each with one), read once for a brief or an arrival's tickets.
    public async Task<IReadOnlyDictionary<Guid, Pin>> ProjectWorkerPins(IEnumerable<Guid> projects, CancellationToken ct)
    {
        var found = new Dictionary<Guid, Pin>();
        var ids = projects.Distinct().ToArray();
        if (ids.Length == 0) return found;
        await using var cmd = source.CreateCommand("SELECT p,dispatch_rule(p,'worker')#>>'{}' FROM unnest(@ids) p");
        cmd.Parameters.AddWithValue("ids", ids);
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct))
            if (Pin.Parse(S(rows, 1)) is { } pin) found.Add(rows.GetGuid(0), pin);
        return found;
    }

    // A project's lead pin, set (or cleared) through its rules on the T3 that keeps them.
    public async Task SetLeadPin(Guid principal, Guid connection, Guid project, Pin? pin, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT dispatch_set_rules(@by,@c,@p,NULL,NULL,@pin,NULL)");
        cmd.Parameters.AddWithValue("by", principal); cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("p", project);
        cmd.Parameters.AddWithValue("pin", pin?.Text ?? "");
        try { await cmd.ExecuteScalarAsync(ct); }
        catch (PostgresException e) when (e.SqlState is "22023" or "42501") { throw new ConnectorRefused(e.MessageText); }
    }

    // The target a lead's launch was picked on, recorded on its row before it is sent.
    public async Task Picked(Guid lead, PickedTarget target, CancellationToken ct, string? reason = null)
    {
        await using var cmd = source.CreateCommand("""
            UPDATE dispatch_leads SET provider=@p,model=@m,effort=@e,picked_target=@t,picked_option=@o,pool_revision=@r,
                model_resolution=jsonb_build_object('instance',@p::text,'model',@m::text,'effort',@e::text,'reason',@why::text)
            WHERE id=@l AND state='launching'
            """);
        cmd.Parameters.AddWithValue("l", lead); cmd.Parameters.AddWithValue("p", target.Instance); cmd.Parameters.AddWithValue("m", target.Model);
        Text(cmd, "e", target.Effort); Text(cmd, "t", target.Name); Text(cmd, "o", target.Option); Text(cmd, "r", target.PoolRevision); Text(cmd,"why",reason);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---- limits ----

    const string LimitColumns = "instance,model,usage_window,until,until_from,guesses,set_by,thread,run,observed_at,last_tried_at";

    static ModelLimit ReadLimit(NpgsqlDataReader r) => new(r.GetString(0), r.GetString(1), S(r, 2), r.GetFieldValue<DateTimeOffset>(3), r.GetString(4),
        r.GetInt32(5), r.GetString(6), S(r, 7), S(r, 8), r.GetFieldValue<DateTimeOffset>(9), T(r, 10));

    // A T3's limits: the live ones, or (all) every key it has had.
    public async Task<IReadOnlyList<ModelLimit>> Limits(Guid connection, CancellationToken ct, bool all = false)
    {
        await using var cmd = source.CreateCommand($"SELECT {LimitColumns} FROM model_limits WHERE connection_id=@c AND (@all OR until>now()) ORDER BY until DESC");
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("all", all);
        var found = new List<ModelLimit>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) found.Add(ReadLimit(r));
        return found;
    }

    // One key's limit, live or not (a guess doubles the one before it).
    public async Task<ModelLimit?> LimitOf(Guid connection, string instance, string model, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"SELECT {LimitColumns} FROM model_limits WHERE connection_id=@c AND instance=@i AND model=@m");
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("i", instance); cmd.Parameters.AddWithValue("m", model);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadLimit(r) : null;
    }

    // A limit on (instance, model) of a T3 (model_limit_set): answers the until in force on the key.
    public async Task<DateTimeOffset> Limit(Guid connection, string instance, string model, string? window, DateTimeOffset until, string from, int guesses,
        string? thread, string? run, string setBy, Guid? principal, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT model_limit_set(@caller,@c,@i,@m,@w,@u,@f,@g,@t,@r,@by)");
        cmd.Parameters.AddWithValue("caller", principal ?? await Caller(ct));
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("i", instance); cmd.Parameters.AddWithValue("m", model);
        cmd.Parameters.Add(new("w", NpgsqlDbType.Text) { Value = (object?)window ?? DBNull.Value });
        cmd.Parameters.AddWithValue("u", until); cmd.Parameters.AddWithValue("f", from); cmd.Parameters.AddWithValue("g", guesses);
        cmd.Parameters.Add(new("t", NpgsqlDbType.Text) { Value = (object?)thread ?? DBNull.Value });
        cmd.Parameters.Add(new("r", NpgsqlDbType.Text) { Value = (object?)run ?? DBNull.Value });
        cmd.Parameters.AddWithValue("by", setBy);
        return new DateTimeOffset(DateTime.SpecifyKind((DateTime)(await cmd.ExecuteScalarAsync(ct))!, DateTimeKind.Utc));
    }

    public async Task<int> ClearLimit(Guid connection, string instance, IReadOnlyList<string> models, Guid principal, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT model_limit_clear(@p,@c,@i,@m)");
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("i", instance); cmd.Parameters.AddWithValue("m", models.ToArray());
        cmd.Parameters.AddWithValue("p", principal);
        return (int)(await cmd.ExecuteScalarAsync(ct))!;
    }

    public async Task RecoverLimits(Guid connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT model_limits_recover(@p,@c)");
        cmd.Parameters.AddWithValue("p", await Caller(ct));
        cmd.Parameters.AddWithValue("c", connection);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<bool> TryLimitedTarget(Guid connection, PickedTarget target, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT model_limit_try(@p,@c,@i,@m,@interval)");
        cmd.Parameters.AddWithValue("p", await Caller(ct));
        cmd.Parameters.AddWithValue("c", connection);
        cmd.Parameters.AddWithValue("i", target.Instance);
        cmd.Parameters.AddWithValue("m", target.Model);
        cmd.Parameters.AddWithValue("interval", ModelLimit.RetryInterval);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    // Whether a run on this T3's (instance, model) (any model of the instance for '*') was asked for after a time and did not
    // fail: a target whose guessed limit has run out is proven to have usage again.
    public async Task<bool> Proven(Guid connection, string instance, string model, DateTimeOffset since, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT EXISTS(SELECT 1 FROM agent_turns WHERE connection_id=@c AND provider=@i AND (@m='*' OR model=@m) AND requested_at>@since AND status<>'failed')
            """);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("i", instance); cmd.Parameters.AddWithValue("m", model);
        cmd.Parameters.AddWithValue("since", since);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    // ---- moves ----

    const string MoveColumns = """
        id,connection_id,thread,role,why,from_instance,from_model,from_target,to_instance,to_model,to_effort,to_target,source_run,state,attempts,next_at,
        until,request,principal_id,reason,key,returned_at,created_at,updated_at
        """;

    static ModelMove ReadMove(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), S(r, 5), S(r, 6), S(r, 7),
        S(r, 8), S(r, 9), S(r, 10), S(r, 11), S(r, 12), r.GetString(13), r.GetInt32(14), r.GetFieldValue<DateTimeOffset>(15), T(r, 16), G(r, 17), G(r, 18),
        S(r, 19), r.GetString(20), T(r, 21), r.GetFieldValue<DateTimeOffset>(22), r.GetFieldValue<DateTimeOffset>(23));

    // A T3's moves (every T3's with no connection), newest first: those in flight, or (all) the last ones.
    public async Task<IReadOnlyList<ModelMove>> Moves(Guid? connection, bool openOnly, int limit, CancellationToken ct, string? thread = null)
    {
        await using var cmd = source.CreateCommand($"""
            SELECT {MoveColumns} FROM model_moves WHERE (@c::uuid IS NULL OR connection_id=@c) AND (@t::text IS NULL OR thread=@t)
              AND (NOT @open OR state IN ('waiting','sent')) ORDER BY created_at DESC,id LIMIT @n
            """);
        cmd.Parameters.Add(new("c", NpgsqlDbType.Uuid) { Value = (object?)connection ?? DBNull.Value });
        cmd.Parameters.Add(new("t", NpgsqlDbType.Text) { Value = (object?)thread ?? DBNull.Value });
        cmd.Parameters.AddWithValue("open", openOnly); cmd.Parameters.AddWithValue("n", limit);
        var found = new List<ModelMove>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) found.Add(ReadMove(r));
        return found;
    }

    // Each of these threads' newest move (Moves with a thread and a limit of one), for a T3's sessions in one read.
    public async Task<Dictionary<string, ModelMove>> LatestMoves(Guid connection, IReadOnlyCollection<string> threads, CancellationToken ct)
    {
        var found = new Dictionary<string, ModelMove>(StringComparer.Ordinal);
        if (threads.Count == 0) return found;
        await using var cmd = source.CreateCommand($"""
            SELECT DISTINCT ON (thread) {MoveColumns} FROM model_moves WHERE connection_id=@c AND thread=ANY(@t)
            ORDER BY thread,created_at DESC,id
            """);
        cmd.Parameters.AddWithValue("c", connection);
        cmd.Parameters.Add(new("t", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = threads.ToArray() });
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) { var move = ReadMove(r); found[move.Thread] = move; }
        return found;
    }

    public async Task<ModelMove?> Move(Guid id, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"SELECT {MoveColumns} FROM model_moves WHERE id=@id");
        cmd.Parameters.AddWithValue("id", id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? ReadMove(r) : null;
    }

    public async Task<bool> Known(string key, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT EXISTS(SELECT 1 FROM model_moves WHERE key=@k)");
        cmd.Parameters.AddWithValue("k", key);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    // The state of the move a key names, or null when none does.
    public async Task<string?> StateOf(string key, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT state FROM model_moves WHERE key=@k");
        cmd.Parameters.AddWithValue("k", key);
        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    // One move, once per key, never beside another in flight on its thread (model_move_add): its id, or null.
    public async Task<Guid?> AddMove(Guid connection, string thread, string role, string why, (string? Instance, string? Model, string? Target) from,
        (string? Instance, string? Model, string? Effort, string? Target) to, string? sourceRun, string state, string key, CancellationToken ct,
        DateTimeOffset? nextAt = null, DateTimeOffset? until = null, string? reason = null, Guid? principal = null)
    {
        await using var cmd = source.CreateCommand("SELECT model_move_add(@caller,@c,@t,@role,@why,@fi,@fm,@ft,@ti,@tm,@te,@tt,@run,@s,@next,@until,@reason,@key,@p)");
        cmd.Parameters.AddWithValue("caller", await Caller(ct));
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", thread); cmd.Parameters.AddWithValue("role", role);
        cmd.Parameters.AddWithValue("why", why);
        Text(cmd, "fi", from.Instance); Text(cmd, "fm", from.Model); Text(cmd, "ft", from.Target);
        Text(cmd, "ti", to.Instance); Text(cmd, "tm", to.Model); Text(cmd, "te", to.Effort); Text(cmd, "tt", to.Target);
        Text(cmd, "run", sourceRun); cmd.Parameters.AddWithValue("s", state);
        // Due now by the engine's clock, which decides what is due (the database's may differ a little).
        cmd.Parameters.AddWithValue("next", nextAt ?? DateTimeOffset.UtcNow);
        cmd.Parameters.Add(new("until", NpgsqlDbType.TimestampTz) { Value = (object?)until ?? DBNull.Value });
        Text(cmd, "reason", Cut(reason)); cmd.Parameters.AddWithValue("key", key);
        cmd.Parameters.Add(new("p", NpgsqlDbType.Uuid) { Value = (object?)principal ?? DBNull.Value });
        return await cmd.ExecuteScalarAsync(ct) is Guid id ? id : null;
    }

    // A move goes on (model_move_set): only one in flight changes; null keeps a field, but a wait's until is replaced or
    // cleared when setUntil.
    public async Task<bool> MoveTo(Guid id, string state, CancellationToken ct, int? attempts = null, DateTimeOffset? nextAt = null, DateTimeOffset? until = null,
        Guid? request = null, PickedTarget? to = null, string? reason = null, bool setUntil = false)
    {
        await using var cmd = source.CreateCommand("SELECT model_move_set(@caller,@id,@s,@a,@next,@until,@rq,@ti,@tm,@te,@tt,@reason,@setuntil)");
        cmd.Parameters.AddWithValue("setuntil", setUntil);
        cmd.Parameters.AddWithValue("caller", await Caller(ct));
        cmd.Parameters.AddWithValue("id", id); cmd.Parameters.AddWithValue("s", state);
        cmd.Parameters.Add(new("a", NpgsqlDbType.Integer) { Value = (object?)attempts ?? DBNull.Value });
        cmd.Parameters.Add(new("next", NpgsqlDbType.TimestampTz) { Value = (object?)nextAt ?? DBNull.Value });
        cmd.Parameters.Add(new("until", NpgsqlDbType.TimestampTz) { Value = (object?)until ?? DBNull.Value });
        cmd.Parameters.Add(new("rq", NpgsqlDbType.Uuid) { Value = (object?)request ?? DBNull.Value });
        Text(cmd, "ti", to?.Instance); Text(cmd, "tm", to?.Model); Text(cmd, "te", to?.Effort); Text(cmd, "tt", to?.Name);
        Text(cmd, "reason", Cut(reason));
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    // A thread is back on the first target of its order: its away moves end.
    public async Task<int> Return(Guid connection, string thread, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT model_moves_return(@caller,@c,@t)");
        cmd.Parameters.AddWithValue("caller", await Caller(ct));
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", thread);
        return (int)(await cmd.ExecuteScalarAsync(ct))!;
    }

    // Whether a thread waits on a usage-limit move: a lead in it is not woken, and a supervisor in it is sent no request,
    // until it runs again.
    public async Task<bool> Waiting(Guid connection, string thread, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT EXISTS(SELECT 1 FROM model_moves WHERE connection_id=@c AND thread=@t AND why='limit' AND state IN ('waiting','sent'))
            """);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", thread);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    // The threads whose model Rhythm follows on a T3: each running lead, the orchestrator, and each thread of an open lane
    // that works a ticket handed to a lead and that a lead started (a worker; dispatch_thread), with its project. A lane's
    // threads are those on its branch and, since migration 116, those found holding a live dispatched claim on its tickets
    // whatever branch their checkout is on (work_lane_observe), so one worker may be followed for several lanes. Another
    // session on the same branch is not followed, and neither is an open lead's own thread as a worker (a lead held or
    // launching is no worker, whatever lane its claim puts it in). A thread listed twice keeps its first role.
    public async Task<IReadOnlyList<(string Thread, string Role, Guid? Project)>> Followed(Guid connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT thread,'lead',project_id FROM dispatch_leads WHERE connection_id=@c AND state='running' AND thread IS NOT NULL
            UNION ALL SELECT orchestrator,'orchestrator',NULL FROM dispatch_settings WHERE connection_id=@c AND orchestrator IS NOT NULL
            UNION ALL SELECT DISTINCT b.worker,'worker',b.project_id FROM dispatch_bound_work b
              WHERE b.connection_id=@c AND b.worker<>b.lead AND dispatch_thread(@c,b.worker)
            UNION ALL SELECT DISTINCT ON (t) t,'worker',l.project_id FROM work_lanes l CROSS JOIN unnest(l.threads) t
              WHERE l.state='open' AND l.connection_id=@c AND dispatch_thread(@c,t)
                AND NOT EXISTS(SELECT 1 FROM dispatch_leads d WHERE d.connection_id=@c AND d.thread=t AND d.state<>'closed')
                AND EXISTS(SELECT 1 FROM work_approvals a WHERE a.ticket=ANY(l.tickets) AND a.withdrawn_at IS NULL AND a.lead IS NOT NULL)
            """);
        cmd.Parameters.AddWithValue("c", connection);
        var found = new List<(string, string, Guid?)>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            if (found.All(f => f.Item1 != r.GetString(0))) found.Add((r.GetString(0), r.GetString(1), G(r, 2)));
        return found;
    }

    // The role a thread has among the followed ones of a T3, or null.
    public async Task<string?> RoleOf(Guid connection, string thread, CancellationToken ct) =>
        (await Followed(connection, ct)).Where(f => f.Thread == thread).Select(f => f.Role).FirstOrDefault();

    // The pins of the tickets of the open lanes a worker thread works in, in ticket order (each ticket's own, else its
    // project's worker pin), and those lanes' branches.
    public sealed record WorkerRules(IReadOnlyList<Pin?> Pins, IReadOnlyList<string> Branches, bool InheritsRequire)
    {
        public Pin? Effective()
        {
            try { return ModelPool.Bundle(Pins); }
            catch (ConnectorRefused) when (!InheritsRequire) { return Pins.FirstOrDefault(p => p is { Require: true }); }
        }
    }

    public async Task<WorkerRules> WorkerPins(Guid connection, string thread, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT m.tags,l.branch,dispatch_rule(m.project_id,'worker')#>>'{}' FROM work_lanes l CROSS JOIN unnest(l.tickets) t JOIN memories m ON m.id=t
            WHERE l.state='open' AND l.connection_id=@c AND @t=ANY(l.threads) AND dispatch_thread(@c,@t)
              AND NOT EXISTS(SELECT 1 FROM dispatch_leads d WHERE d.connection_id=@c AND d.thread=@t AND d.state<>'closed')
              AND NOT EXISTS(SELECT 1 FROM dispatch_settings s WHERE s.connection_id=@c AND s.orchestrator=@t)
              AND EXISTS(SELECT 1 FROM work_approvals a WHERE a.ticket=t AND a.withdrawn_at IS NULL AND a.lead IS NOT NULL)
            ORDER BY l.opened_at,t
            """);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", thread);
        var pins = new List<Pin?>();
        var branches = new List<string>();
        var inheritsRequire = false;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var own = Pin.Of(r.GetFieldValue<string[]>(0));
            var project = Pin.Parse(S(r, 2));
            pins.Add(own ?? project);
            inheritsRequire |= own is null && project is { Require: true };
            if (S(r, 1) is { } branch && !branches.Contains(branch)) branches.Add(branch);
        }
        return new(pins, branches, inheritsRequire);
    }

    public async Task CheckedLaunch(Guid connection, string thread, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("UPDATE agent_threads SET worker_launch_checked=true WHERE connection_id=@c AND thread_id=@t AND NOT worker_launch_checked");
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", thread);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // Whether a stop of this run was read already: its own key, or a waiting move that follows it (model_move_rebase).
    public async Task<bool> StopSeen(Guid connection, string run, string key, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT EXISTS(SELECT 1 FROM model_moves WHERE key=@k OR connection_id=@c AND why='limit' AND source_run=@r)
            """);
        cmd.Parameters.AddWithValue("k", key); cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("r", run);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    // A stopped thread's newer run stopped on a usage limit too: its waiting move follows that run (model_move_rebase, 116).
    public async Task<bool> Rebase(Guid id, string run, string reason, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT model_move_rebase(@caller,@id,@r,@reason)");
        cmd.Parameters.AddWithValue("caller", await Caller(ct));
        cmd.Parameters.AddWithValue("id", id); cmd.Parameters.AddWithValue("r", run); Text(cmd, "reason", Cut(reason));
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    // The model a lead was launched on, as Rhythm recorded it (for a thread Rhythm never moved); a worker has none (its
    // lead delegated it).
    public async Task<(string? Instance, string? Model)> Launched(Guid connection, string thread, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT provider,model FROM dispatch_leads WHERE connection_id=@c AND thread=@t AND provider IS NOT NULL ORDER BY created_at DESC LIMIT 1
            """);
        cmd.Parameters.AddWithValue("c", connection); cmd.Parameters.AddWithValue("t", thread);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? (S(r, 0), S(r, 1)) : (null, null);
    }

    static void Text(NpgsqlCommand cmd, string name, string? value) => cmd.Parameters.Add(new(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value });
    static string? Cut(string? text) => DispatchStore.Cut(text);
    static string? S(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    static Guid? G(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetGuid(i);
    static DateTimeOffset? T(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateTimeOffset>(i);
}
