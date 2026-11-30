using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using NpgsqlTypes;

namespace Knowledge.Connectors;

public sealed record ConnectorDefinition(string Id, string Name, string Version, string? PreviousVersion, IReadOnlyList<int> Protocols,
    int Protocol, string Endpoint, ConnectorDescriptor Descriptor, DateTimeOffset InstalledAt, DateTimeOffset? UpgradedAt);

public sealed record Connection(Guid Id, string Connector, string Origin, string Subject, string Label, string? Account,
    string? AccountLabel, string? CredentialRef, string ManagedBy, string Mode, JsonObject Settings, IReadOnlyList<string> Projects,
    string HealthState, string? HealthReason, DateTimeOffset? HealthCheckedAt,
    DateTimeOffset? ListedAt, int? ListedRecords, DateTimeOffset? ListFailedAt, string? ListReason,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? DisconnectedAt)
{
    // runtime: an agent runtime Rhythm reaches directly with its own sign-in (T3 Code; docs/dev/agent-sessions.md).
    public const string Installed = "installed", Adapter = "adapter", Plugin = "plugin", Runtime = "runtime";
    public const string Paused = "paused", Observe = "observe", Operate = "operate";
    public bool Live => DisconnectedAt is null;
    public bool Runs => Live && Mode is Observe or Operate;
    public string Scope => Subject == RhythmConfig.Household ? "shared" : "private";
}

public sealed record ConnectorRequest(Guid Id, Guid Connection, string Action, string Target, JsonObject Input, string? ExpectedRevision,
    Guid? Dashboard, int? DashboardVersion, string? WriteName, Guid? Undoes, Guid Principal, string State, JsonObject? Receipt,
    JsonNode? Before, JsonNode? After, string? Code, string? Reason, Guid? WriteId, int Attempts, DateTimeOffset CreatedAt,
    DateTimeOffset? SentAt, DateTimeOffset? SettledAt, DateTimeOffset? CheckedAt)
{
    public const string Pending = "pending", Applied = "applied", Rejected = "rejected", Unknown = "unknown", NotApplied = "not_applied";
}

// The host's tables (migration 091): plain tables the engine's login writes, read and written only here.
public sealed class ConnectorStore(NpgsqlDataSource source)
{
    public NpgsqlDataSource Source => source;
    public const string ListJob = "connector-list";
    public static string CursorScope(Guid connection) => $"connection-{connection:D}";

    // ---- definitions ----

    public async Task<IReadOnlyList<ConnectorDefinition>> Definitions(CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT id,name,version,previous_version,protocols,protocol,endpoint,descriptor::text,installed_at,upgraded_at
            FROM connector_definitions ORDER BY id
            """);
        var found = new List<ConnectorDefinition>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            ConnectorDescriptor descriptor;
            // A stored descriptor was checked when it was installed; one this version can no longer read is left out
            // (its connections then answer as incompatible) rather than stopping every other connector.
            try { descriptor = ConnectorProtocol.Parse(JsonDocument.Parse(reader.GetString(7)).RootElement); }
            catch (ConnectorRefused) { continue; }
            found.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetFieldValue<int[]>(4), reader.GetInt32(5), reader.GetString(6), descriptor, reader.GetFieldValue<DateTimeOffset>(8),
                reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9)));
        }
        return found;
    }

    public async Task<ConnectorDefinition?> Definition(string id, CancellationToken ct) =>
        (await Definitions(ct)).FirstOrDefault(d => d.Id == id);

    // Installs or upgrades a definition in one transaction with its event: installed (new), upgraded (another version) or
    // reinstalled (the same version again, the endpoint perhaps moved).
    public async Task<string> SaveDefinition(ConnectorDescriptor descriptor, int protocol, string endpoint, CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        string? before = null;
        await using (var read = new NpgsqlCommand("SELECT version FROM connector_definitions WHERE id=@id FOR UPDATE", connection, tx))
        {
            read.Parameters.AddWithValue("id", descriptor.Id);
            before = await read.ExecuteScalarAsync(ct) as string;
        }
        var @event = before is null ? "installed" : before == descriptor.Version ? "reinstalled" : "upgraded";
        await using (var write = new NpgsqlCommand("""
            INSERT INTO connector_definitions(id,name,version,protocols,protocol,endpoint,descriptor)
            VALUES(@id,@name,@version,@protocols,@protocol,@endpoint,@descriptor::jsonb)
            ON CONFLICT(id) DO UPDATE SET name=excluded.name,
              previous_version=CASE WHEN connector_definitions.version<>excluded.version THEN connector_definitions.version ELSE connector_definitions.previous_version END,
              upgraded_at=CASE WHEN connector_definitions.version<>excluded.version THEN now() ELSE connector_definitions.upgraded_at END,
              version=excluded.version,protocols=excluded.protocols,protocol=excluded.protocol,endpoint=excluded.endpoint,descriptor=excluded.descriptor
            """, connection, tx))
        {
            write.Parameters.AddWithValue("id", descriptor.Id);
            write.Parameters.AddWithValue("name", descriptor.Name);
            write.Parameters.AddWithValue("version", descriptor.Version);
            write.Parameters.AddWithValue("protocols", descriptor.Protocol.ToArray());
            write.Parameters.AddWithValue("protocol", protocol);
            write.Parameters.AddWithValue("endpoint", endpoint);
            write.Parameters.AddWithValue("descriptor", ConnectorProtocol.Json(descriptor).ToJsonString());
            await write.ExecuteNonQueryAsync(ct);
        }
        await Event(connection, tx, descriptor.Id, null, @event, descriptor.Version, before is null || before == descriptor.Version ? null : $"from {before}", null, ct);
        await tx.CommitAsync(ct);
        return @event;
    }

    // ---- connections ----

    const string ConnectionColumns = """
        id,connector,origin,subject_id,label,account,account_label,credential_ref,managed_by,mode,settings::text,projects,health_state,
        health_reason,health_checked_at,listed_at,listed_records,list_failed_at,list_reason,created_at,updated_at,disconnected_at
        """;

    static Connection ReadConnection(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5),
        r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7), r.GetString(8), r.GetString(9),
        JsonNode.Parse(r.GetString(10)) as JsonObject ?? [], r.GetFieldValue<string[]>(11), r.GetString(12), r.IsDBNull(13) ? null : r.GetString(13),
        r.IsDBNull(14) ? null : r.GetFieldValue<DateTimeOffset>(14), r.IsDBNull(15) ? null : r.GetFieldValue<DateTimeOffset>(15),
        r.IsDBNull(16) ? null : r.GetInt32(16), r.IsDBNull(17) ? null : r.GetFieldValue<DateTimeOffset>(17), r.IsDBNull(18) ? null : r.GetString(18),
        r.GetFieldValue<DateTimeOffset>(19), r.GetFieldValue<DateTimeOffset>(20), r.IsDBNull(21) ? null : r.GetFieldValue<DateTimeOffset>(21));

    public async Task<IReadOnlyList<Connection>> Connections(CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"SELECT {ConnectionColumns} FROM connector_connections ORDER BY created_at,id");
        var found = new List<Connection>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) found.Add(ReadConnection(reader));
        return found;
    }

    public async Task<Connection?> Connection(Guid id, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"SELECT {ConnectionColumns} FROM connector_connections WHERE id=@id");
        cmd.Parameters.AddWithValue("id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadConnection(reader) : null;
    }

    // A new connection of an installed provider, bound to the account its first check named, or the disconnected one
    // that account had before (the same id, so the same records and history). Refused while a live connection of this
    // connector holds the account: one binding per account.
    public async Task<(Connection Connection, bool Revived)> Connect(string connector, string subject, string label, string account,
        string? accountLabel, Guid? principal, Func<Guid, string> credentialRef, CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await using (var lockRows = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtext('connector-connect:'||@c))", connection, tx))
        { lockRows.Parameters.AddWithValue("c", connector); await lockRows.ExecuteNonQueryAsync(ct); }
        Guid? earlier = null; bool live = false;
        await using (var find = new NpgsqlCommand("""
            SELECT id,disconnected_at IS NULL FROM connector_connections WHERE connector=@c AND account=@a AND origin='installed'
            ORDER BY disconnected_at IS NULL DESC,updated_at DESC LIMIT 1
            """, connection, tx))
        {
            find.Parameters.AddWithValue("c", connector); find.Parameters.AddWithValue("a", account);
            await using var reader = await find.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct)) { earlier = reader.GetGuid(0); live = reader.GetBoolean(1); }
        }
        if (live) throw new ConnectorRefused("That account is already connected here. Check or rotate the existing connection instead.");
        var id = earlier ?? Guid.NewGuid();
        await using (var write = new NpgsqlCommand(earlier is null ? """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,account,account_label,credential_ref,managed_by,mode,
              health_state,health_checked_at)
            VALUES(@id,@c,'installed',@s,@l,@a,@al,@cr,'rhythm','paused','ok',now())
            """ : """
            UPDATE connector_connections SET subject_id=@s,label=@l,account_label=@al,credential_ref=@cr,mode='paused',health_state='ok',
              health_reason=NULL,health_checked_at=now(),disconnected_at=NULL,updated_at=now() WHERE id=@id
            """, connection, tx))
        {
            write.Parameters.AddWithValue("id", id); write.Parameters.AddWithValue("c", connector); write.Parameters.AddWithValue("s", subject);
            write.Parameters.AddWithValue("l", label); write.Parameters.AddWithValue("a", account);
            write.Parameters.AddWithValue("al", (object?)accountLabel ?? DBNull.Value); write.Parameters.AddWithValue("cr", credentialRef(id));
            await write.ExecuteNonQueryAsync(ct);
        }
        await Event(connection, tx, connector, id, earlier is null ? "connected" : "reconnected", null, null, principal, ct);
        await tx.CommitAsync(ct);
        return ((await Connection(id, ct))!, earlier is not null);
    }

    // A connection of an agent runtime (origin runtime), bound to the environment its first sign-in opened, or the
    // disconnected one that environment had (the same id). Refused while a live connection holds the environment.
    public async Task<(Connection Connection, bool Revived)> ConnectRuntime(string connector, string subject, string label, string account,
        string? accountLabel, Guid? principal, CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await using (var lockRows = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtext('connector-connect:'||@c))", connection, tx))
        { lockRows.Parameters.AddWithValue("c", connector); await lockRows.ExecuteNonQueryAsync(ct); }
        Guid? earlier = null; bool live = false;
        await using (var find = new NpgsqlCommand("""
            SELECT id,disconnected_at IS NULL FROM connector_connections WHERE connector=@c AND account=@a AND origin='runtime'
            ORDER BY disconnected_at IS NULL DESC,updated_at DESC LIMIT 1
            """, connection, tx))
        {
            find.Parameters.AddWithValue("c", connector); find.Parameters.AddWithValue("a", account);
            await using var reader = await find.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct)) { earlier = reader.GetGuid(0); live = reader.GetBoolean(1); }
        }
        if (live) throw new ConnectorRefused("That T3 environment is already connected here. Sign in again on the existing connection instead.");
        var id = earlier ?? Guid.NewGuid();
        await using (var write = new NpgsqlCommand(earlier is null ? """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,account,account_label,credential_ref,managed_by,mode,
              health_state,health_checked_at)
            VALUES(@id,@c,'runtime',@s,@l,@a,@al,@cr,'rhythm','paused','ok',now())
            """ : """
            UPDATE connector_connections SET subject_id=@s,label=@l,account_label=@al,credential_ref=@cr,mode='paused',health_state='ok',
              health_reason=NULL,health_checked_at=now(),disconnected_at=NULL,updated_at=now() WHERE id=@id
            """, connection, tx))
        {
            write.Parameters.AddWithValue("id", id); write.Parameters.AddWithValue("c", connector); write.Parameters.AddWithValue("s", subject);
            write.Parameters.AddWithValue("l", label); write.Parameters.AddWithValue("a", account);
            write.Parameters.AddWithValue("al", (object?)accountLabel ?? DBNull.Value); write.Parameters.AddWithValue("cr", ConnectorCredentials.Reference(id));
            await write.ExecuteNonQueryAsync(ct);
        }
        await Event(connection, tx, connector, id, earlier is null ? "connected" : "reconnected", null, null, principal, ct);
        await tx.CommitAsync(ct);
        return ((await Connection(id, ct))!, earlier is not null);
    }

    // A Rhythm-managed connection's own settings and the collections they map to, with an event when one is named.
    public async Task Settings(Guid id, JsonObject settings, IReadOnlyList<string> projects, string? @event, Guid? principal, CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        string? connector;
        await using (var write = new NpgsqlCommand("""
            UPDATE connector_connections SET settings=CASE WHEN @mapped THEN settings || jsonb_build_object('projects',@s::jsonb->'projects')
              WHEN @reauth THEN @s::jsonb || jsonb_build_object('projects',coalesce(settings->'projects','{}'::jsonb)) ELSE @s::jsonb END,
              projects=CASE WHEN @reauth THEN projects ELSE @p END,updated_at=now()
            WHERE id=@id AND managed_by='rhythm' AND disconnected_at IS NULL RETURNING connector
            """, connection, tx))
        {
            write.Parameters.AddWithValue("mapped", @event == "mapped"); write.Parameters.AddWithValue("reauth", @event == "signed-in");
            write.Parameters.AddWithValue("id", id); write.Parameters.AddWithValue("s", settings.ToJsonString());
            write.Parameters.AddWithValue("p", projects.ToArray());
            connector = await write.ExecuteScalarAsync(ct) as string;
        }
        if (connector is null) throw new ConnectorRefused("No such connection.");
        if (@event is not null) await Event(connection, tx, connector, id, @event, null, null, principal, ct);
        await tx.CommitAsync(ct);
    }

    // An observation or revocation receipt updates only the fields it owns, even during another sign-in.
    public async Task PatchRuntimeSettings(Guid id, JsonObject patch, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            UPDATE connector_connections SET settings=settings || @patch::jsonb,updated_at=now()
            WHERE id=@id AND origin='runtime' AND disconnected_at IS NULL
            """);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("patch", patch.ToJsonString());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // Imports a built-in adapter or a plugin as a connection, once: rhythm.yaml stays its one writer (managed_by
    // settings), so later starts only bring its mode in line with the settings file. True when it was imported now.
    public async Task<bool> Import(string connector, string origin, string subject, string label, string? account, string mode, CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        bool imported;
        await using (var write = new NpgsqlCommand("""
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,account,credential_ref,managed_by,mode,health_state)
            VALUES(gen_random_uuid(),@c,@o,@s,@l,@a,'settings','settings',@m,@h)
            ON CONFLICT(connector) WHERE origin IN ('adapter','plugin') DO NOTHING
            """, connection, tx))
        {
            write.Parameters.AddWithValue("c", connector); write.Parameters.AddWithValue("o", origin); write.Parameters.AddWithValue("s", subject);
            write.Parameters.AddWithValue("l", label); write.Parameters.AddWithValue("a", (object?)account ?? DBNull.Value);
            write.Parameters.AddWithValue("m", mode); write.Parameters.AddWithValue("h", origin == Connectors.Connection.Plugin ? "ingest-only" : "unchecked");
            imported = await write.ExecuteNonQueryAsync(ct) == 1;
        }
        if (imported) await Event(connection, tx, connector, null, "imported", null, "from rhythm.yaml", null, ct);
        // The settings file is the writer: its mode now, whatever the row said.
        await using (var sync = new NpgsqlCommand("""
            UPDATE connector_connections SET mode=@m,updated_at=now() WHERE connector=@c AND origin IN ('adapter','plugin') AND mode<>@m
            """, connection, tx))
        { sync.Parameters.AddWithValue("c", connector); sync.Parameters.AddWithValue("m", mode); await sync.ExecuteNonQueryAsync(ct); }
        await tx.CommitAsync(ct);
        return imported;
    }

    // A change a person made: label, mode, credential (rotate), disconnect. Only a connection Rhythm manages.
    public async Task<bool> Change(Guid id, string @event, Guid? principal, CancellationToken ct, string? label = null, string? mode = null,
        bool disconnect = false, string? accountLabel = null)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        string? connector;
        await using (var write = new NpgsqlCommand("""
            UPDATE connector_connections SET label=coalesce(@l,label),mode=coalesce(@m,mode),account_label=coalesce(@al,account_label),
              disconnected_at=CASE WHEN @d THEN now() ELSE disconnected_at END,
              credential_ref=CASE WHEN @d THEN NULL ELSE credential_ref END,
              updated_at=now()
            WHERE id=@id AND managed_by='rhythm' AND disconnected_at IS NULL RETURNING connector
            """, connection, tx))
        {
            write.Parameters.AddWithValue("id", id);
            write.Parameters.Add(new NpgsqlParameter("l", NpgsqlDbType.Text) { Value = (object?)label ?? DBNull.Value });
            write.Parameters.Add(new NpgsqlParameter("m", NpgsqlDbType.Text) { Value = (object?)(disconnect ? Connectors.Connection.Paused : mode) ?? DBNull.Value });
            write.Parameters.Add(new NpgsqlParameter("al", NpgsqlDbType.Text) { Value = (object?)accountLabel ?? DBNull.Value });
            write.Parameters.AddWithValue("d", disconnect);
            connector = await write.ExecuteScalarAsync(ct) as string;
        }
        if (connector is null) return false;
        await Event(connection, tx, connector, id, @event, null, null, principal, ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task Health(Guid id, string state, string? reason, CancellationToken ct, string? accountLabel = null)
    {
        await using var cmd = source.CreateCommand("""
            UPDATE connector_connections SET health_state=@s,health_reason=@r,health_checked_at=now(),
              account_label=coalesce(@al,account_label),updated_at=now() WHERE id=@id
            """);
        cmd.Parameters.AddWithValue("id", id); cmd.Parameters.AddWithValue("s", state);
        cmd.Parameters.Add(new NpgsqlParameter("r", NpgsqlDbType.Text) { Value = (object?)Shortened(reason) ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("al", NpgsqlDbType.Text) { Value = (object?)accountLabel ?? DBNull.Value });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // A listing's outcome for one connection: a complete one sets when and how many; a failed one when and why, keeping the
    // last complete one's time and count, so the data's age stays what it was.
    public async Task Listed(Guid id, int? records, string? failure, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand(failure is null
            ? "UPDATE connector_connections SET listed_at=now(),listed_records=@n,list_failed_at=NULL,list_reason=NULL WHERE id=@id"
            : "UPDATE connector_connections SET list_failed_at=now(),list_reason=@r WHERE id=@id");
        cmd.Parameters.AddWithValue("id", id);
        if (failure is null) cmd.Parameters.AddWithValue("n", records ?? 0);
        else cmd.Parameters.AddWithValue("r", Shortened(failure)!);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task Event(string connector, Guid? connection, string @event, string? version, string? detail, Guid? principal, CancellationToken ct)
    {
        await using var c = await source.OpenConnectionAsync(ct);
        await Event(c, null, connector, connection, @event, version, detail, principal, ct);
    }

    static async Task Event(NpgsqlConnection connection, NpgsqlTransaction? tx, string connector, Guid? connectionId, string @event,
        string? version, string? detail, Guid? principal, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO connector_events(connector,connection_id,event,version,detail,principal_id) VALUES(@c,@cid,@e,@v,@d,@p)
            """, connection, tx);
        cmd.Parameters.AddWithValue("c", connector);
        cmd.Parameters.Add(new NpgsqlParameter("cid", NpgsqlDbType.Uuid) { Value = (object?)connectionId ?? DBNull.Value });
        cmd.Parameters.AddWithValue("e", @event);
        cmd.Parameters.Add(new NpgsqlParameter("v", NpgsqlDbType.Text) { Value = (object?)version ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("d", NpgsqlDbType.Text) { Value = (object?)Shortened(detail) ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("p", NpgsqlDbType.Uuid) { Value = (object?)principal ?? DBNull.Value });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---- cursors ----

    public async Task<string?> Checkpoint(Guid connection, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT cursor->>'checkpoint' FROM job_cursors WHERE job=@j AND scope=@s");
        cmd.Parameters.AddWithValue("j", ListJob); cmd.Parameters.AddWithValue("s", CursorScope(connection));
        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    public async Task SaveCheckpoint(Guid connection, string? checkpoint, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            INSERT INTO job_cursors(job,scope,cursor,updated_at) VALUES(@j,@s,@c::jsonb,now())
            ON CONFLICT(job,scope) DO UPDATE SET cursor=excluded.cursor,updated_at=now()
            """);
        cmd.Parameters.AddWithValue("j", ListJob); cmd.Parameters.AddWithValue("s", CursorScope(connection));
        cmd.Parameters.AddWithValue("c", new JsonObject { ["checkpoint"] = checkpoint }.ToJsonString());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---- requests ----

    const string RequestColumns = """
        id,connection_id,action,target,input::text,expected_revision,dashboard_id,dashboard_version,write_name,undoes,principal_id,state,
        receipt::text,before::text,after::text,code,reason,write_id,attempts,created_at,sent_at,settled_at,checked_at
        """;

    static ConnectorRequest ReadRequest(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), JsonNode.Parse(r.GetString(4))!.AsObject(), r.IsDBNull(5) ? null : r.GetString(5),
        r.IsDBNull(6) ? null : r.GetGuid(6), r.IsDBNull(7) ? null : r.GetInt32(7), r.IsDBNull(8) ? null : r.GetString(8),
        r.IsDBNull(9) ? null : r.GetGuid(9), r.GetGuid(10), r.GetString(11),
        r.IsDBNull(12) ? null : JsonNode.Parse(r.GetString(12)) as JsonObject, r.IsDBNull(13) ? null : JsonNode.Parse(r.GetString(13)),
        r.IsDBNull(14) ? null : JsonNode.Parse(r.GetString(14)), r.IsDBNull(15) ? null : r.GetString(15), r.IsDBNull(16) ? null : r.GetString(16),
        r.IsDBNull(17) ? null : r.GetGuid(17), r.GetInt32(18), r.GetFieldValue<DateTimeOffset>(19),
        r.IsDBNull(20) ? null : r.GetFieldValue<DateTimeOffset>(20), r.IsDBNull(21) ? null : r.GetFieldValue<DateTimeOffset>(21),
        r.IsDBNull(22) ? null : r.GetFieldValue<DateTimeOffset>(22));

    // Recorded before anything is sent: from here the request id is the provider's key for this action.
    public async Task Begin(ConnectorRequest request, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            INSERT INTO connector_requests(id,connection_id,action,target,input,expected_revision,dashboard_id,dashboard_version,write_name,undoes,
              principal_id,state)
            VALUES(@id,@c,@a,@t,@i::jsonb,@r,@d,@dv,@w,@u,@p,'pending')
            """);
        cmd.Parameters.AddWithValue("id", request.Id); cmd.Parameters.AddWithValue("c", request.Connection);
        cmd.Parameters.AddWithValue("a", request.Action); cmd.Parameters.AddWithValue("t", request.Target);
        cmd.Parameters.AddWithValue("i", request.Input.ToJsonString());
        cmd.Parameters.Add(new NpgsqlParameter("r", NpgsqlDbType.Text) { Value = (object?)request.ExpectedRevision ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("d", NpgsqlDbType.Uuid) { Value = (object?)request.Dashboard ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("dv", NpgsqlDbType.Integer) { Value = (object?)request.DashboardVersion ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("w", NpgsqlDbType.Text) { Value = (object?)request.WriteName ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("u", NpgsqlDbType.Uuid) { Value = (object?)request.Undoes ?? DBNull.Value });
        cmd.Parameters.AddWithValue("p", request.Principal);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task Sent(Guid id, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("UPDATE connector_requests SET sent_at=coalesce(sent_at,now()),attempts=attempts+1 WHERE id=@id");
        cmd.Parameters.AddWithValue("id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // Settles a request from an outcome (an answer or a read-back), or marks it unknown or never received. A settled
    // request is never changed again: a second settle answers false.
    public async Task<bool> Settle(Guid id, string state, ActionOutcome? outcome, CancellationToken ct, bool checkedNow = false)
    {
        await using var cmd = source.CreateCommand("""
            UPDATE connector_requests SET state=@s,receipt=@rc::jsonb,before=@b::jsonb,after=@a::jsonb,code=@code,reason=@reason,
              settled_at=CASE WHEN @s IN ('applied','rejected','not_applied') THEN now() END,
              checked_at=CASE WHEN @checked THEN now() ELSE checked_at END
            WHERE id=@id AND state IN ('pending','unknown')
            """);
        cmd.Parameters.AddWithValue("id", id); cmd.Parameters.AddWithValue("s", state); cmd.Parameters.AddWithValue("checked", checkedNow);
        cmd.Parameters.Add(new NpgsqlParameter("rc", NpgsqlDbType.Text) { Value = (object?)outcome?.Receipt?.ToJsonString() ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("b", NpgsqlDbType.Text) { Value = (object?)outcome?.Before?.ToJsonString() ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("a", NpgsqlDbType.Text) { Value = (object?)outcome?.After?.ToJsonString() ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("code", NpgsqlDbType.Text) { Value = (object?)outcome?.Code ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("reason", NpgsqlDbType.Text) { Value = (object?)Shortened(outcome?.Reason) ?? DBNull.Value });
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task Checked(Guid id, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("UPDATE connector_requests SET checked_at=now() WHERE id=@id");
        cmd.Parameters.AddWithValue("id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task Written(Guid id, Guid write, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("UPDATE connector_requests SET write_id=@w WHERE id=@id AND write_id IS NULL");
        cmd.Parameters.AddWithValue("id", id); cmd.Parameters.AddWithValue("w", write);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<ConnectorRequest?> Request(Guid id, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"SELECT {RequestColumns} FROM connector_requests WHERE id=@id");
        cmd.Parameters.AddWithValue("id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadRequest(reader) : null;
    }

    // Requests whose outcome is still open (pending past `olderThan`, or unknown), oldest first.
    public async Task<IReadOnlyList<ConnectorRequest>> Open(TimeSpan olderThan, int limit, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"""
            SELECT {RequestColumns} FROM connector_requests
            WHERE state='unknown' OR state='pending' AND created_at<now()-@age ORDER BY created_at LIMIT @n
            """);
        cmd.Parameters.AddWithValue("age", olderThan); cmd.Parameters.AddWithValue("n", limit);
        var found = new List<ConnectorRequest>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) found.Add(ReadRequest(reader));
        return found;
    }

    // The newest requests of one connection, or of every connection, newest first.
    public async Task<IReadOnlyList<ConnectorRequest>> Recent(Guid? connection, int limit, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"""
            SELECT {RequestColumns} FROM connector_requests WHERE @c::uuid IS NULL OR connection_id=@c ORDER BY created_at DESC LIMIT @n
            """);
        cmd.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Uuid) { Value = (object?)connection ?? DBNull.Value });
        cmd.Parameters.AddWithValue("n", limit);
        var found = new List<ConnectorRequest>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) found.Add(ReadRequest(reader));
        return found;
    }

    static string? Shortened(string? text) => text is null ? null
        : new string([.. text.Take(300).Select(c => char.IsControl(c) ? ' ' : c)]);
}
