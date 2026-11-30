using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Adapters;
using Knowledge.Relationships;

namespace Knowledge.Connectors;

// The connector host (docs/dev/connectors.md): Rhythm's side of every provider installed apart from the engine
// (contracts/connectors/README.md). It is one adapter, on unless `adapters.connectors.enabled: false`, that speaks for
// every installed definition's providers, which it reads from the database rather than from code, so installing or
// upgrading a provider needs no new engine build and no restart:
//
// - the map: each connection that is on lists its account's resources; a record's key is (connection's subject,
//   the type's provider, the connection's account, the provider's id), so two accounts' records never meet, and a
//   listing's completeness is that connection's alone (SourceListing.CompleteFor);
// - reading: a star opened or a dashboard's contents feed is read from its own connection's account, with that
//   connection's credential only;
// - actions: a dashboard's declared `action` write is recorded (connector_requests) before it is sent under a request
//   id the provider applies at most once, and settled from the answer or, when the answer is lost, by a read-back of that
//   id (Recover); nothing is sent twice to find out;
// - health and data age, kept apart, per connection.
public sealed class ConnectorHost(ConnectorClient? client = null, string? dataDirectory = null, T3Client? t3 = null, T3SignIn? t3SignIn = null)
    : IMemorySource, IDocumentSource, IDashboardWriter
{
    public const string AdapterName = "connectors";
    public const string ActionKind = "action";
    // A dashboard's declared action on an agent session (docs/dev/agent-sessions.md), made by the T3 runtime, not a star's.
    public const string SessionKind = "session";
    // Agent Team's own writes (docs/dev/agent-team.md): a decision's answer, dispatch's pause and resume, a hand-off.
    public const string TeamKind = "team";
    // A connection lists at most this many records a pass, in at most this many pages.
    public const int MaxRecords = 4000, MaxPages = 50;

    public string Name => AdapterName;
    public bool OnByDefault => true;
    public IReadOnlyDictionary<string, ProviderPolicy> Providers => providers;
    public IReadOnlyList<string> WriteKinds => [ActionKind, SessionKind, TeamKind];
    // The registry this host was configured in: the built-in adapters and plugins whose connections it reports.
    public AdapterRegistry? Registry { get; set; }

    readonly ConnectorClient client = client ?? new ConnectorClient();
    volatile IReadOnlyDictionary<string, ProviderPolicy> providers = new Dictionary<string, ProviderPolicy>(StringComparer.Ordinal);
    volatile IReadOnlyList<ConnectorDefinition> definitions = [];
    RhythmConfig? config;
    ConnectorStore? store;
    ConnectorCredentials? credentials;
    T3Runtime? runtime;
    Dispatcher? dispatch;

    public ConnectorStore Store => store ?? throw new InvalidOperationException("The connector host is not configured");
    public ConnectorCredentials Credentials => credentials ?? throw new InvalidOperationException("The connector host is not configured");
    public RhythmConfig Config => config ?? throw new InvalidOperationException("The connector host is not configured");
    // T3 Code environments as agent runtimes: their connections, observed sessions and session actions.
    public T3Runtime Runtime => runtime ?? throw new InvalidOperationException("The connector host is not configured");
    // Dispatch of approved work through the T3 runtime (docs/dev/dispatch.md).
    public Dispatcher Dispatch => dispatch ?? throw new InvalidOperationException("The connector host is not configured");
    // Settings → Connections: the host's own app tool, listed only while the host is on.
    public IEnumerable<AppTool> AppTools() => [AppConnectors.Tool(this)];
    public IReadOnlyList<ConnectorDefinition> Definitions => definitions;

    public void Configure(AdapterContext context)
    {
        config = context.Config;
        store = new ConnectorStore(context.Db.Source);
        credentials = new ConnectorCredentials(dataDirectory ?? Environment.GetEnvironmentVariable("RHYTHM_DATA") ?? "/var/lib/rhythm");
        runtime = new T3Runtime(store, new AgentStore(context.Db.Source), credentials, t3, t3SignIn) { Zone = Zone(config) };
        dispatch = new Dispatcher(new DispatchStore(context.Db.Source), runtime, store, new Principals(context.Db.Source));
    }
    // For tests and the cli: a host on a store and a folder of its own.
    public ConnectorHost Configure(RhythmConfig settings, ConnectorStore connectorStore, ConnectorCredentials connectorCredentials)
    {
        (config, store, credentials) = (settings, connectorStore, connectorCredentials);
        runtime = new T3Runtime(connectorStore, new AgentStore(connectorStore.Source), connectorCredentials, t3, t3SignIn) { Zone = Zone(settings) };
        dispatch = new Dispatcher(new DispatchStore(connectorStore.Source), runtime, connectorStore, new Principals(connectorStore.Source));
        return this;
    }

    // The install's time zone (rhythm.yaml timezone), for the times Agent Team shows a person; UTC when it can't be found.
    static TimeZoneInfo Zone(RhythmConfig? config)
    {
        try { return config?.Zone ?? TimeZoneInfo.Utc; }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }

    // The definitions as the database holds them now, and their providers with the policies their descriptors state: an
    // installed provider is live or reference, never a trusted archive.
    public async Task<IReadOnlyList<ConnectorDefinition>> Reload(CancellationToken ct)
    {
        var found = await Store.Definitions(ct);
        var policies = new Dictionary<string, ProviderPolicy>(StringComparer.Ordinal);
        foreach (var definition in found)
            foreach (var provider in definition.Descriptor.Providers)
                policies.TryAdd(provider.Id, new(provider.Policy == "reference" ? SourceAuthority.ReferenceOnly : SourceAuthority.LiveSource, provider.Domain));
        (definitions, providers) = (found, policies);
        return found;
    }

    // The host token the install made for a definition: secrets/adapters/connector-<id>_host_token, read on every use.
    public static string? HostToken(string connector) =>
        new AdapterSettings($"connector-{connector}", new Dictionary<string, object?>()).SecretFile("host_token") is { } path
        && File.Exists(path) && File.ReadAllText(path).Trim() is { Length: >= 16 } token ? token : null;

    ConnectorTarget Target(ConnectorDefinition definition, Connection connection) =>
        new(definition.Endpoint, HostToken(definition.Id) ?? throw new ConnectorCallFailed(ConnectorCallFailed.Host,
            "The provider's host token is missing: run rhythm connector install again."), definition.Protocol, connection.Id, connection.Account)
        { Settings = connection.Settings };

    // ---- the map ----

    public async Task<SourceListing> List(SourcePass pass, CancellationToken ct)
    {
        var known = await Reload(ct);
        var connections = (await Store.Connections(ct)).Where(c => c.Origin == Connection.Installed).ToArray();
        var records = new List<DiscoveryRecord>();
        var complete = new HashSet<(string Provider, string Account)>();
        var notes = new List<string>();
        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var connection in connections)
        {
            var definition = known.FirstOrDefault(d => d.Id == connection.Connector);
            // A disconnected connection's records leave the map: an empty, complete listing of its account.
            if (!connection.Live)
            {
                if (definition is not null && connection.Account is { } gone)
                    foreach (var provider in definition.Descriptor.Providers) complete.Add((provider.Id, gone));
                continue;
            }
            if (!connection.Runs || connection.Account is null) continue;
            if (definition is null)
            {
                await Store.Listed(connection.Id, null, "Its provider is not installed.", ct);
                notes.Add("connectors: a connection whose provider is not installed");
                continue;
            }
            if (!definition.Descriptor.Can("resources.list")) continue;
            var budget = pass.MemoriesOf(connection.Subject) - used.GetValueOrDefault(connection.Subject);
            try
            {
                var (listed, whole) = await ListOne(definition, connection, pass, Math.Min(budget, MaxRecords), ct);
                records.AddRange(listed);
                used[connection.Subject] = used.GetValueOrDefault(connection.Subject) + listed.Count;
                if (whole) foreach (var provider in definition.Descriptor.Providers) complete.Add((provider.Id, connection.Account));
                else notes.Add($"connectors: a {definition.Id} connection listed only part of its account (past its share or page limit)");
                await Store.Listed(connection.Id, listed.Count, null, ct);
            }
            catch (ConnectorCallFailed e)
            {
                notes.Add($"connectors: a {definition.Id} connection's listing failed ({e.Kind})");
                await Store.Listed(connection.Id, null, e.Message, ct);
                if (e.Kind is ConnectorCallFailed.Unauthorized or ConnectorCallFailed.Host or ConnectorCallFailed.Incompatible)
                    await Store.Health(connection.Id, HealthOf(e), e.Message, ct);
            }
        }
        return new SourceListing(records, false)
        {
            CompleteFor = key => complete.Contains((key.Provider, key.Account)),
            Note = notes.Count == 0 ? null : string.Join("; ", notes.Distinct()),
        };
    }

    async Task<(List<DiscoveryRecord> Records, bool Whole)> ListOne(ConnectorDefinition definition, Connection connection, SourcePass pass,
        int budget, CancellationToken ct)
    {
        var credential = Credentials.Read(connection.Id)
            ?? throw new ConnectorCallFailed(ConnectorCallFailed.Unauthorized, "Its key is missing: enter it again in Connections.");
        var target = Target(definition, connection);
        var mine = definition.Descriptor.Providers.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        var previous = pass.Previous.Values.Where(r => r.Status == "current" && mine.Contains(r.Key.Provider) && r.Key.Account == connection.Account
            && r.Key.Subject == connection.Subject).ToList();
        // A checkpoint is worth passing only when the last listing is here to keep.
        var checkpoint = previous.Count > 0 ? await Store.Checkpoint(connection.Id, ct) : null;
        var now = DateTimeOffset.UtcNow;
        var records = new List<DiscoveryRecord>();
        string? after = null;
        for (var page = 0; page < MaxPages; page++)
        {
            var listed = await client.List(target, credential, checkpoint, after, ct);
            if (listed.Unchanged)
            {
                records.AddRange(previous.Take(budget).Select(r => r with { RetrievedAt = now }));
                return (records, previous.Count <= budget);
            }
            foreach (var resource in listed.Resources)
            {
                if (definition.Descriptor.Resource(resource.Type) is not { } type) continue;
                if (records.Count >= budget) return (records, false);
                records.Add(Record(connection, type, resource, pass, now));
            }
            if (listed.Complete)
            {
                await Store.SaveCheckpoint(connection.Id, listed.Checkpoint, ct);
                return (records, true);
            }
            after = listed.Next ?? throw new ConnectorCallFailed(ConnectorCallFailed.Invalid, "The provider's listing ended without saying it was whole.");
        }
        return (records, false);
    }

    static DiscoveryRecord Record(Connection connection, ConnectorResourceType type, ConnectorResource resource, SourcePass pass, DateTimeOffset now)
    {
        var key = new ResourceKey(connection.Subject, type.Provider, connection.Account!, resource.ExternalId);
        var revision = resource.Revision ?? resource.ModifiedAt?.ToString("O") ?? "";
        return new DiscoveryRecord(key, connection.Scope, type.Kind, resource.Title, resource.Url, resource.Revision, resource.ModifiedAt, now, [],
            ContentRevision: revision, Embedding: pass.Vector(key, revision, resource.Title, resource.Overview ?? resource.Title),
            Groups: [new RecordGroup($"connection:{connection.Id:D}", connection.Label)], Overview: resource.Overview);
    }

    // The definition and live connection a record of this host's belongs to, by its key: its provider names the
    // definition and its account the connection. Null when either is gone.
    async Task<(ConnectorDefinition Definition, Connection Connection)?> Owner(ResourceKey key, CancellationToken ct)
    {
        var known = definitions.Count == 0 ? await Reload(ct) : definitions;
        if (known.FirstOrDefault(d => d.Descriptor.Providers.Any(p => p.Id == key.Provider)) is not { } definition) return null;
        var connection = (await Store.Connections(ct)).FirstOrDefault(c => c.Live && c.Origin == Connection.Installed
            && c.Connector == definition.Id && c.Account == key.Account);
        return connection is null ? null : (definition, connection);
    }

    public async Task<string?> ReadText(DiscoveryRecord record, CancellationToken ct) =>
        await Contents(record, ct) is { } read && read["text"] is JsonValue text ? text.GetValue<string>() : null;

    // A dashboard's contents feed, or a star opened: read now from the record's own account.
    public async Task<JsonObject?> Contents(DiscoveryRecord record, CancellationToken ct)
    {
        if (await Owner(record.Key, ct) is not { } owner)
            return new JsonObject { ["status"] = "unavailable", ["reason"] = "This account is not connected now." };
        var (definition, connection) = owner;
        if (!connection.Runs) return new JsonObject { ["status"] = "unavailable", ["reason"] = "This connection is paused." };
        if (!definition.Descriptor.Can("resources.read"))
            return new JsonObject { ["status"] = "unavailable", ["reason"] = "This provider does not serve its resources' text." };
        var credential = Credentials.Read(connection.Id);
        if (credential is null) return new JsonObject { ["status"] = "unavailable", ["reason"] = "This connection's key is missing." };
        try { return await client.Read(Target(definition, connection), credential, record.Key.ExternalId, ct); }
        catch (ConnectorCallFailed e) { return new JsonObject { ["status"] = "unavailable", ["reason"] = e.Message }; }
    }

    // ---- actions ----

    public async Task<WriteOutcome> Write(WriteRequest request, CancellationToken ct)
    {
        var declared = request.Declared;
        if (await Owner(request.Star.Key, ct) is not { } owner) throw new DashboardWriteRefused("That star's account is not connected now.");
        var (definition, connection) = owner;
        if (connection.Mode != Connection.Operate)
            throw new DashboardWriteRefused("Actions are off for this connection. Allow them in Settings → Connections.");
        var action = declared.Action is { } named ? definition.Descriptor.Action(named) : null;
        if (action is null || !definition.Descriptor.Can("actions"))
            throw new DashboardWriteRefused($"{definition.Name} has no action {declared.Action} now.");
        if (definition.Descriptor.Resource(action.Target)?.Provider != request.Star.Key.Provider)
            throw new DashboardWriteRefused($"{action.Label} does not act on that star.");
        var (input, revision) = Input(action, request.Change);
        var call = new ConnectorRequest(Guid.NewGuid(), connection.Id, action.Name, request.Star.Key.ExternalId, input, revision,
            request.Dashboard, request.Version, declared.Name, null, request.Principal ?? throw new DashboardWriteRefused("No one asked for this change."),
            ConnectorRequest.Pending, null, null, null, null, null, null, 0, DateTimeOffset.UtcNow, null, null, null);
        var outcome = await Send(definition, connection, call, ct);
        return new WriteOutcome(Target(definition, connection, call, request.Star.Key.Provider, outcome.Receipt), $"{action.Label}: {request.Star.Title}",
            outcome.Before, outcome.After!);
    }

    // What a later Undo or read-back needs to find the request again: the connection, its account and the action.
    static JsonObject Target(ConnectorDefinition definition, Connection connection, ConnectorRequest call, string provider, JsonObject? receipt) => new()
    {
        ["connector"] = definition.Id, ["connection"] = connection.Id.ToString("D"), ["provider"] = provider,
        ["account"] = connection.Account, ["externalId"] = call.Target, ["action"] = call.Action,
        ["requestId"] = call.Id.ToString("D"), ["receipt"] = receipt?.DeepClone(),
    };

    // A request's dashboard history entry, as Write gives it: the target Undo finds it by, and a summary. Null when its
    // connection or provider is gone.
    public async Task<(JsonObject Target, string Summary)?> Describe(ConnectorRequest request, CancellationToken ct)
    {
        var connection = await Store.Connection(request.Connection, ct);
        var definition = connection is null ? null : (await Reload(ct)).FirstOrDefault(d => d.Id == connection.Connector);
        if (connection is null || definition?.Descriptor.Action(request.Action) is not { } action
            || definition.Descriptor.Resource(action.Target) is not { } type) return null;
        return (Target(definition, connection, request, type.Provider, request.Receipt), $"{action.Label}: {request.Target}");
    }

    // Puts back what an action replaced, with its declared undo action and what the action recorded as before, while the
    // resource is still at the revision the action made.
    public async Task Undo(UndoRequest request, CancellationToken ct)
    {
        var target = request.Target;
        if (target["provider"]?.GetValue<string>() is not { } provider || target["account"]?.GetValue<string>() is not { } account
            || target["externalId"]?.GetValue<string>() is not { } external || target["action"]?.GetValue<string>() is not { } named)
            throw new DashboardWriteRefused("That change can't be undone.");
        if (await Owner(new ResourceKey("", provider, account, external), ct) is not { } owner)
            throw new DashboardWriteRefused("That change's account is not connected now.");
        var (definition, connection) = owner;
        if (connection.Mode != Connection.Operate)
            throw new DashboardWriteRefused("Actions are off for this connection. Allow them in Settings → Connections.");
        if (definition.Descriptor.Action(named)?.Undo is not { } undoName || definition.Descriptor.Action(undoName) is not { } undo)
            throw new DashboardWriteRefused("This kind of change can't be undone.");
        if (request.Before is not JsonObject before) throw new DashboardWriteRefused("That change kept nothing to put back.");
        var input = new JsonObject();
        foreach (var field in undo.Input.Keys)
            input[field] = before[field] is JsonValue v && v.TryGetValue<string>(out var s) ? s : throw new DashboardWriteRefused("That change kept nothing to put back.");
        var revision = undo.Revision ? (request.After as JsonObject)?["revision"]?.GetValue<string>() : null;
        var call = new ConnectorRequest(Guid.NewGuid(), connection.Id, undo.Name, external, input, revision, null, null, null,
            Guid.TryParse(target["requestId"]?.GetValue<string>(), out var original) ? original : null,
            request.Principal ?? throw new DashboardWriteRefused("No one asked for this change."),
            ConnectorRequest.Pending, null, null, null, null, null, null, 0, DateTimeOffset.UtcNow, null, null, null);
        await Send(definition, connection, call, ct);
    }

    // The change's members, checked against the action: exactly its inputs, each text within its bounds, and the revision
    // the page read when the action takes one.
    static (JsonObject Input, string? Revision) Input(ConnectorAction action, JsonElement change)
    {
        var names = action.Input.Keys.Concat(action.Revision ? ["revision"] : []).ToArray();
        DashboardWriter.Only(change, names);
        var input = new JsonObject();
        foreach (var (name, bounds) in action.Input)
        {
            var text = DashboardWriter.Text(change, name, bounds.MaxLength);
            if (text is null || text.Trim().Length < Math.Max(bounds.MinLength, 1) || text.Contains('\n') || text.Contains('\r'))
                throw new DashboardWriteRefused($"{name} is text of {Math.Max(bounds.MinLength, 1)}-{bounds.MaxLength} characters on one line.");
            input[name] = text.Trim();
        }
        string? revision = null;
        if (action.Revision && (revision = DashboardWriter.Text(change, "revision", 200)) is null)
            throw new DashboardWriteRefused("revision is the one this page read, so a change made since is not overwritten.");
        return (input, revision);
    }

    // Records the request, sends it once, and settles it from the answer. A lost answer leaves it unknown, to be read back.
    async Task<ActionOutcome> Send(ConnectorDefinition definition, Connection connection, ConnectorRequest call, CancellationToken ct)
    {
        var credential = Credentials.Read(connection.Id) ?? throw new DashboardWriteRefused("This connection's key is missing. Enter it again in Connections.");
        var target = Target(definition, connection);
        await Store.Begin(call, ct);
        await Store.Sent(call.Id, ct);
        ActionOutcome outcome;
        try { outcome = await client.Invoke(target, credential, new ActionCall(call.Id.ToString("D"), call.Action, call.Target, call.Input, call.ExpectedRevision), ct); }
        catch (ConnectorCallFailed e) when (e.Kind is ConnectorCallFailed.Unreachable or ConnectorCallFailed.Invalid or ConnectorCallFailed.Failed)
        {
            await Store.Settle(call.Id, ConnectorRequest.Unknown, null, CancellationToken.None);
            throw new DashboardWriteRefused($"Rhythm didn't hear back from {definition.Name}, so it doesn't know yet whether the change was made. "
                + "It will ask by this change's request id and never send it twice.");
        }
        catch (ConnectorCallFailed e)
        {
            // A refusal of the request itself: by the protocol nothing was applied.
            await Store.Settle(call.Id, ConnectorRequest.Rejected, new(call.Id.ToString("D"), ActionOutcome.Rejected, null, null, null,
                e.Code ?? e.Kind, null, false), CancellationToken.None);
            throw new DashboardWriteRefused(e.Message);
        }
        catch (OperationCanceledException)
        {
            await Store.Settle(call.Id, ConnectorRequest.Unknown, null, CancellationToken.None);
            throw;
        }
        if (outcome.Status == ActionOutcome.Rejected)
        {
            await Store.Settle(call.Id, ConnectorRequest.Rejected, outcome, CancellationToken.None);
            throw new DashboardWriteRefused(outcome.Code switch
            {
                "revision_conflict" => "It changed since this page read it. Read it again, then make the change.",
                "not_found" => "It is no longer there.",
                _ => $"{definition.Name} refused the change ({outcome.Code}).",
            });
        }
        await Store.Settle(call.Id, ConnectorRequest.Applied, outcome, CancellationToken.None);
        return outcome;
    }

    // Reads back every request whose outcome is still open: an answer lost to a dropped connection, a timeout or a restart.
    // A read-back settles it as the provider holds it (applied or rejected), or as never received; one that cannot be
    // read now stays unknown for the next turn. `applied` records an applied dashboard action in its history.
    public async Task<int> Recover(Func<ConnectorRequest, ActionOutcome, Task>? applied, CancellationToken ct)
    {
        var known = await Reload(ct);
        var settled = 0;
        foreach (var request in await Store.Open(TimeSpan.FromMinutes(2), 50, ct))
        {
            var connection = await Store.Connection(request.Connection, ct);
            var definition = connection is null ? null : known.FirstOrDefault(d => d.Id == connection.Connector);
            var credential = connection is null ? null : Credentials.Read(connection.Id);
            if (connection is null || definition is null || credential is null) { await Store.Checked(request.Id, ct); continue; }
            ActionOutcome? outcome;
            try { outcome = await client.Get(Target(definition, connection), credential, request.Id.ToString("D"), ct); }
            catch (ConnectorCallFailed) { await Store.Checked(request.Id, ct); continue; }
            if (outcome is null)
            {
                if (await Store.Settle(request.Id, ConnectorRequest.NotApplied, null, ct, checkedNow: true)) settled++;
                continue;
            }
            var state = outcome.Status == ActionOutcome.Applied ? ConnectorRequest.Applied : ConnectorRequest.Rejected;
            if (!await Store.Settle(request.Id, state, outcome, ct, checkedNow: true)) continue;
            settled++;
            if (state == ConnectorRequest.Applied && applied is not null) await applied(request, outcome);
        }
        return settled;
    }

    // ---- connections a person manages ----

    public ConnectorDefinition Definition(string id) => definitions.FirstOrDefault(d => d.Id == id)
        ?? throw new ConnectorRefused("That provider is not installed.");

    // Checks a key with the provider, then makes a connection bound to the account it opens (paused until turned on).
    public async Task<Connection> Connect(string connector, string subject, string label, string credential, Guid? principal, CancellationToken ct)
    {
        await Reload(ct);
        var definition = Definition(connector);
        if (config is not null && !config.IsSubject(subject)) throw new ConnectorRefused("Whose it is must be a person of this install or the household.");
        if (!ConnectorProtocol.Words(label, 60)) throw new ConnectorRefused("A name is 1-60 characters on one line.");
        if (!ConnectorCredentials.Valid(credential)) throw new ConnectorRefused("A key is 1-4096 characters on one line.");
        var probe = new ConnectorTarget(definition.Endpoint, HostToken(definition.Id) ?? throw new ConnectorRefused(
            "The provider's host token is missing: run rhythm connector install again."), definition.Protocol, Guid.NewGuid(), null);
        HealthAnswer health;
        try { health = await client.Health(probe, credential, ct); }
        catch (ConnectorCallFailed e) { throw new ConnectorRefused(e.Kind == ConnectorCallFailed.Unauthorized ? "The provider did not accept that key." : e.Message); }
        var (connection, _) = await Store.Connect(definition.Id, subject, label.Trim(), health.Account, health.AccountLabel, principal,
            ConnectorCredentials.Reference, ct);
        Credentials.Save(connection.Id, credential);
        return connection;
    }

    // Checks a connection now: an installed provider's with its own key (and that the key still opens the bound account),
    // a built-in adapter's with its own check when it has one, an ingest plugin's never (it only writes in).
    public async Task<Connection> Check(Guid id, Guid? principal, CancellationToken ct)
    {
        var connection = await Store.Connection(id, ct) ?? throw new ConnectorRefused("No such connection.");
        if (!connection.Live) throw new ConnectorRefused("That connection is disconnected.");
        var (state, reason, label) = await Probe(connection, ct);
        await Store.Health(id, state, reason, ct, label);
        if (principal is not null) await Store.Event(connection.Connector, id, "checked", null, state, principal, ct);
        return (await Store.Connection(id, ct))!;
    }

    async Task<(string State, string? Reason, string? AccountLabel)> Probe(Connection connection, CancellationToken ct)
    {
        switch (connection.Origin)
        {
            case Connection.Plugin: return ("ingest-only", "It only writes in; Rhythm cannot reach it to check.", null);
            case Connection.Runtime: return await Runtime.Probe(connection, ct);
            case Connection.Adapter:
                var adapter = Registry?.Enabled.FirstOrDefault(a => a.Name == connection.Connector);
                if (adapter is null) return ("not-configured", "It is off in rhythm.yaml.", null);
                if (adapter is not IConnectionCheck checkable || await checkable.CheckConnection(ct) is not { } found) return ("unchecked", null, null);
                return (found.State, found.Reason, null);
        }
        var known = await Reload(ct);
        if (known.FirstOrDefault(d => d.Id == connection.Connector) is not { } definition) return ("error", "Its provider is not installed.", null);
        if (Credentials.Read(connection.Id) is not { } credential) return ("unauthorized", "Its key is missing: enter it again.", null);
        try
        {
            var health = await client.Health(Target(definition, connection), credential, ct);
            if (health.Account != connection.Account) return ("error", "The key now opens a different account. Connect that account as a connection of its own.", null);
            return ("ok", null, health.AccountLabel);
        }
        catch (ConnectorCallFailed e) { return (HealthOf(e), e.Message, null); }
    }

    static string HealthOf(ConnectorCallFailed e) => e.Kind switch
    {
        ConnectorCallFailed.Unauthorized => "unauthorized",
        ConnectorCallFailed.Unreachable => "unreachable",
        ConnectorCallFailed.Incompatible => "incompatible",
        _ => "error",
    };

    // A new key for a connection: accepted only when it opens the account the connection is bound to.
    public async Task<Connection> Rotate(Guid id, string credential, Guid? principal, CancellationToken ct)
    {
        var connection = await Managed(id, ct);
        if (connection.Origin == Connection.Runtime) throw new ConnectorRefused("A T3 connection takes a new sign-in, not a key: sign in to T3 again.");
        if (!ConnectorCredentials.Valid(credential)) throw new ConnectorRefused("A key is 1-4096 characters on one line.");
        var definition = (await Reload(ct)).FirstOrDefault(d => d.Id == connection.Connector) ?? throw new ConnectorRefused("Its provider is not installed.");
        HealthAnswer health;
        try { health = await client.Health(Target(definition, connection), credential, ct); }
        catch (ConnectorCallFailed e) { throw new ConnectorRefused(e.Kind == ConnectorCallFailed.Unauthorized ? "The provider did not accept that key." : e.Message); }
        if (health.Account != connection.Account)
            throw new ConnectorRefused("That key opens a different account. Connect it as a connection of its own; this one keeps its key.");
        Credentials.Save(connection.Id, credential);
        await Store.Change(id, "rotated", principal, ct, accountLabel: health.AccountLabel);
        await Store.Health(id, "ok", null, ct, health.AccountLabel);
        return (await Store.Connection(id, ct))!;
    }

    public async Task<Connection> Rename(Guid id, string label, Guid? principal, CancellationToken ct)
    {
        await Managed(id, ct);
        if (!ConnectorProtocol.Words(label, 60)) throw new ConnectorRefused("A name is 1-60 characters on one line.");
        await Store.Change(id, "renamed", principal, ct, label: label.Trim());
        return (await Store.Connection(id, ct))!;
    }

    // paused, observe or operate. Turning one on needs a key that still opens its account.
    public async Task<Connection> SetMode(Guid id, string mode, Guid? principal, CancellationToken ct)
    {
        var connection = await Managed(id, ct);
        if (mode is not (Connection.Paused or Connection.Observe or Connection.Operate)) throw new ConnectorRefused("A mode is paused, observe or operate.");
        if (mode == Connection.Operate && connection.Origin == Connection.Runtime && T3Runtime.Access(connection) != "operate")
            throw new ConnectorRefused("Rhythm's T3 sign-in is read only. Sign in again and choose Full access to allow actions.");
        if (mode == Connection.Operate && connection.Origin != Connection.Runtime && !Definition(connection.Connector).Descriptor.Can("actions"))
            throw new ConnectorRefused("This provider has no actions to allow.");
        if (mode != Connection.Paused && Credentials.Read(id) is null)
            throw new ConnectorRefused(connection.Origin == Connection.Runtime ? "Sign in to T3 again first." : "Enter this connection's key again first.");
        await Store.Change(id, mode switch { Connection.Paused => "paused", Connection.Observe => "observing", _ => "operating" }, principal, ct, mode: mode);
        return (await Store.Connection(id, ct))!;
    }

    // Stops a connection for good and forgets its key; its records leave the map at the next pass. Connecting the same
    // account again brings back this connection, with its id and history.
    public async Task<Connection> Disconnect(Guid id, Guid? principal, CancellationToken ct)
    {
        var connection = await Managed(id, ct);
        // A T3 sign-in is ended at T3 too, and what Rhythm observed of that environment leaves with it.
        if (connection.Origin == Connection.Runtime) await Runtime.Disconnect(connection, ct);
        await Store.Change(id, "disconnected", principal, ct, disconnect: true);
        Credentials.Delete(id);
        return (await Store.Connection(id, ct))!;
    }

    async Task<Connection> Managed(Guid id, CancellationToken ct)
    {
        await Reload(ct);
        var connection = await Store.Connection(id, ct) ?? throw new ConnectorRefused("No such connection.");
        if (connection.ManagedBy != "rhythm")
            throw new ConnectorRefused("rhythm.yaml manages this connection: change it with ./rhythm connect or ./rhythm disconnect.");
        if (!connection.Live) throw new ConnectorRefused("That connection is disconnected. Connect its account again to bring it back.");
        return connection;
    }
}
