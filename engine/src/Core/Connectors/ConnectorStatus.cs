using System.Globalization;
using System.Text.Json.Nodes;
using Knowledge.Adapters;
using Npgsql;

namespace Knowledge.Connectors;

// Every connector this install knows and every live connection, with health and data age kept apart: one answer for
// Sources & settings (app_connectors), a connected agent (get_sync_status's connections) and `rhythm doctor`, so the three
// agree. States, times, counts and names a person chose: never a credential, a host token or a source's own text.
//
// - an installed provider: its version, the one before, the protocols and the one chosen, what it can do;
// - a built-in adapter that reads one outside account (IConnectionCheck): configured or not in rhythm.yaml;
// - an ingest plugin: configured or not; it only writes in, so its health is ingest-only and its data age is the last
//   accepted call;
// - an agent runtime (T3 Code): each environment a person signed in to, with the access the sign-in granted, the
//   installed capability matrix and the project mappings; its data age is the last whole observation of its sessions.
public static class ConnectorStatus
{
    public static async Task<JsonObject> Overview(NpgsqlDataSource source, RhythmConfig config, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        var store = new ConnectorStore(source);
        var definitions = await store.Definitions(ct);
        var connections = (await store.Connections(ct)).Where(c => c.Live && (readable is null || readable.Contains(c.Subject))).ToArray();
        var ingest = await Ingest(source, readable, ct);
        var titles = Titles();

        var connectors = new JsonArray();
        foreach (var d in definitions)
            connectors.Add(new JsonObject
            {
                ["id"] = d.Id, ["name"] = d.Name, ["origin"] = Connection.Installed, ["configured"] = true,
                ["version"] = d.Version, ["previousVersion"] = d.PreviousVersion,
                ["protocol"] = d.Protocol, ["protocols"] = new JsonArray([.. d.Protocols.Select(p => (JsonNode)p)]),
                ["compatible"] = ConnectorProtocol.Spoken.Contains(d.Protocol),
                ["installedAt"] = Instant(d.InstalledAt), ["upgradedAt"] = Instant(d.UpgradedAt),
                ["capabilities"] = new JsonArray([.. d.Descriptor.Capabilities.Order(StringComparer.Ordinal).Select(c => (JsonNode)c)]),
                ["credential"] = new JsonObject { ["label"] = d.Descriptor.CredentialLabel, ["help"] = d.Descriptor.CredentialHelp },
                ["resources"] = new JsonArray([.. d.Descriptor.Resources.Select(r => (JsonNode)new JsonObject { ["type"] = r.Type, ["label"] = r.Label, ["kind"] = r.Kind })]),
                ["actions"] = new JsonArray([.. d.Descriptor.Actions.Select(a => (JsonNode)new JsonObject
                    { ["name"] = a.Name, ["label"] = a.Label, ["target"] = a.Target, ["undoable"] = a.Undo is not null })]),
            });
        foreach (var adapter in AdapterCatalog.Known.Select(make => make()).OfType<IConnectionCheck>().OrderBy(a => a.Name, StringComparer.Ordinal))
            connectors.Add(new JsonObject
            {
                ["id"] = adapter.Name, ["name"] = titles.GetValueOrDefault(adapter.Name, adapter.Name), ["origin"] = Connection.Adapter,
                ["configured"] = config.AdapterEnabled(adapter.Name), ["managedBy"] = "settings",
            });
        foreach (var (name, plugin) in config.Plugins.OrderBy(p => p.Key, StringComparer.Ordinal))
            connectors.Add(new JsonObject
            {
                ["id"] = name, ["name"] = name, ["origin"] = Connection.Plugin, ["configured"] = plugin.Enabled, ["managedBy"] = "settings",
            });

        connectors.Add(new JsonObject
        {
            ["id"] = T3Runtime.Connector, ["name"] = T3Runtime.Name, ["origin"] = Connection.Runtime, ["configured"] = true,
            ["credential"] = new JsonObject { ["label"] = "T3 sign-in", ["help"] = "Sign in with T3 Code's own approval page; Rhythm keeps only the token it gives." },
            ["capabilities"] = new JsonArray("observe", "steer", "interrupt", "launch"),
        });

        var listed = new JsonArray();
        foreach (var c in connections)
        {
            var recent = await store.Recent(c.Id, 5, ct);
            var (accepted, observed) = ingest.GetValueOrDefault(c.Connector);
            // A settings-managed connection's mode follows rhythm.yaml at every start (ConnectorJobs.Import): paused is off there.
            var off = c.Origin != Connection.Installed && c.Mode == Connection.Paused;
            listed.Add(new JsonObject
            {
                ["id"] = c.Id.ToString("D"), ["connector"] = c.Connector, ["origin"] = c.Origin, ["label"] = c.Label,
                ["subject"] = c.Subject, ["account"] = c.Account, ["accountLabel"] = c.AccountLabel,
                ["managedBy"] = c.ManagedBy, ["mode"] = c.Mode,
                ["credential"] = c.ManagedBy == "settings" ? "settings" : c.CredentialRef is null ? "missing" : "present",
                ["health"] = new JsonObject
                {
                    ["state"] = off ? "not-configured" : c.HealthState,
                    ["reason"] = off ? "It is off in rhythm.yaml." : c.HealthReason,
                    ["checkedAt"] = Instant(c.HealthCheckedAt),
                },
                ["data"] = new JsonObject
                {
                    // When Rhythm last had a whole listing (or an accepted ingest call), how many records, and the newest
                    // reading's time where the source gives one: the data's age, whatever the health says now.
                    ["syncedAt"] = Instant(Newest(c.ListedAt, accepted)), ["records"] = c.ListedRecords,
                    ["newestAt"] = Instant(observed),
                    ["failedAt"] = Instant(c.ListFailedAt), ["reason"] = c.ListReason,
                },
                ["actions"] = new JsonObject
                {
                    ["open"] = recent.Count(r => r.State is ConnectorRequest.Pending or ConnectorRequest.Unknown),
                    ["recent"] = new JsonArray([.. recent.Select(r => (JsonNode)new JsonObject
                    {
                        ["id"] = r.Id.ToString("D"), ["action"] = r.Action, ["state"] = r.State, ["code"] = r.Code,
                        ["at"] = Instant(r.CreatedAt), ["settledAt"] = Instant(r.SettledAt), ["checkedAt"] = Instant(r.CheckedAt),
                    })]),
                },
                ["createdAt"] = Instant(c.CreatedAt), ["updatedAt"] = Instant(c.UpdatedAt),
                ["runtime"] = c.Origin != Connection.Runtime ? null : new JsonObject
                {
                    ["address"] = T3Runtime.Address(c), ["server"] = c.Settings["server"]?.DeepClone(), ["access"] = T3Runtime.Access(c),
                    // Where every link to one of its sessions starts (T3Runtime.LinkPrefix): the launcher opens only those.
                    ["linkPrefix"] = T3Runtime.LinkPrefix(c),
                    // The sign-in's level (read-only, below-full, full), null when it was not recorded (T3Runtime.Level).
                    ["level"] = T3Runtime.Level(c),
                    ["signIn"] = T3Runtime.SignIn(c), ["signedInAt"] = c.Settings["signedInAt"]?.DeepClone(), ["expiresAt"] = c.Settings["expiresAt"]?.DeepClone(),
                    ["revocationWarning"] = c.Settings["revocationWarning"]?.GetValue<bool>() == true ? T3Runtime.RevocationWarning
                        : c.Settings["revoke"] is null ? "This T3 server did not advertise token revocation. Signing in again may leave the previous session active." : null,
                    ["capabilities"] = T3Runtime.Capabilities(c),
                    ["projects"] = new JsonArray([.. (c.Settings["projects"] as JsonObject ?? []).Select(p => (JsonNode)new JsonObject
                        { ["id"] = p.Key, ["collection"] = p.Value?["collection"]?.DeepClone() })]),
                },
            });
        }
        return new JsonObject
        {
            ["engine"] = new JsonObject { ["version"] = ModelStatus.Version, ["build"] = ModelStatus.Build },
            ["protocols"] = new JsonArray([.. ConnectorProtocol.Spoken.Select(p => (JsonNode)p)]),
            ["connectors"] = connectors,
            ["connections"] = listed,
        };
    }

    // The subjects a principal reads (readable_subjects, migration 023), or null when it reads every one.
    public static async Task<IReadOnlySet<string>?> Readable(NpgsqlDataSource source, Guid principal, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT DISTINCT subject_id FROM readable_subjects(@p)");
        cmd.Parameters.AddWithValue("p", principal);
        var subjects = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (reader.IsDBNull(0)) return null;
            subjects.Add(reader.GetString(0));
        }
        return subjects;
    }

    // The newest accepted ingest call and observed reading per writer (a plugin, or an adapter writing through its sink).
    static async Task<Dictionary<string, (DateTimeOffset? Accepted, DateTimeOffset? Observed)>> Ingest(NpgsqlDataSource source,
        IReadOnlySet<string>? readable, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT plugin,max(last_accepted_at),max(last_observed_at) FROM ingest_freshness
            WHERE @all OR subject_id=ANY(@subjects) GROUP BY plugin
            """);
        cmd.Parameters.AddWithValue("all", readable is null);
        cmd.Parameters.AddWithValue("subjects", (readable ?? new HashSet<string>()).ToArray());
        var found = new Dictionary<string, (DateTimeOffset?, DateTimeOffset?)>(StringComparer.Ordinal);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            found[reader.GetString(0)] = (reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1),
                reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2));
        return found;
    }

    // The built-in adapters' titles from their descriptors, when the engine image carries them.
    static Dictionary<string, string> Titles()
    {
        try { return Knowledge.Cli.AdapterDescriptor.Load().ToDictionary(d => d.Name, d => d.Title, StringComparer.Ordinal); }
        catch (Exception e) when (e is not OperationCanceledException) { return []; }
    }

    static DateTimeOffset? Newest(DateTimeOffset? a, DateTimeOffset? b) => a is null ? b : b is null ? a : a > b ? a : b;
    static string? Instant(DateTimeOffset? at) => at?.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
