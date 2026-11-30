using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Adapters;
using Knowledge.Connectors;
using Npgsql;

namespace Knowledge.Cli;

// `rhythm connector`: the operator's side of an installed connector provider (docs/dev/connectors.md,
// contracts/connectors/README.md). `./rhythm connector install <folder>` on the host runs, in order:
//
//   connector manifest < <folder>/connector.json   the manifest checked, as KEY=value lines the wrapper reads
//   connector token <id>                            the provider's host token, made once (kept on an upgrade)
//   (the wrapper starts the provider's own compose project on the stack's internal network)
//   connector register <id> --service <s> --port <n> --version <v>
//                                                   its descriptor read and checked against this install, then
//                                                   recorded: installed, upgraded or reinstalled, with the engine's build
//
// and `connector list` prints every connector and connection with health and data age, as Connections shows them. The
// engine itself is never rebuilt or restarted: it reads the definitions from the database.
public static partial class ConnectorCommand
{
    public const string Usage = "connector manifest < connector.json | connector token <id> | connector register <id> --service <name> --port <n> --version <v> | connector list";

    public static async Task<int> Run(DeployFolder deploy, string[] args, TextReader input, TextWriter o, CancellationToken ct,
        ConnectorClient? client = null, NpgsqlDataSource? source = null, StackCommands.Read? read = null)
    {
        try
        {
            switch (args.FirstOrDefault())
            {
                case "manifest": return Manifest(input.ReadToEnd(), o);
                case "token" when args.Length == 2: return Token(deploy, args[1], o);
                case "register" when args.Length >= 2: return await Register(deploy, args[1..], o, ct, client, source, read);
                case "list": return await List(deploy, o, ct, source);
                default: o.WriteLine(Usage); return 2;
            }
        }
        catch (ConnectorRefused e) { o.WriteLine(e.Message); return 1; }
    }

    // The manifest a provider folder carries (contracts/connectors/manifest.schema.json), checked, then printed as lines a
    // shell reads without evaluating anything: each value matches a pattern of plain characters.
    public static int Manifest(string text, TextWriter o)
    {
        JsonElement m;
        try { m = JsonDocument.Parse(text).RootElement; }
        catch (JsonException) { throw new ConnectorRefused("connector.json is not valid JSON."); }
        string Need(string name, System.Text.RegularExpressions.Regex pattern, string what) =>
            m.ValueKind == JsonValueKind.Object && m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && pattern.IsMatch(v.GetString()!)
                ? v.GetString()! : throw new ConnectorRefused($"connector.json: {name} is {what}.");
        var id = Need("id", ConnectorProtocol.Id(), "lower case letters, digits or '-', 2-31 characters");
        var version = Need("version", ConnectorProtocol.Version(), "MAJOR.MINOR.PATCH");
        var service = Need("service", ConnectorProtocol.Service(), "the compose service name, lower case letters, digits or '-'");
        var compose = Need("compose", ComposeFile(), "a file name in the provider's folder, such as compose.yaml");
        if (!m.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String || !ConnectorProtocol.Words(name.GetString(), 60))
            throw new ConnectorRefused("connector.json: name is 1-60 characters.");
        if (!m.TryGetProperty("port", out var p) || p.ValueKind != JsonValueKind.Number || !p.TryGetInt32(out var port) || port is < 1 or > 65535)
            throw new ConnectorRefused("connector.json: port is the port it listens on inside its container.");
        if (!m.TryGetProperty("protocol", out var protocol) || protocol.ValueKind != JsonValueKind.Array
            || ConnectorProtocol.Chosen(protocol.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out _)).Select(x => x.GetInt32())) is null)
            throw new ConnectorRefused($"connector.json: protocol lists no version this Rhythm speaks ({string.Join(", ", ConnectorProtocol.Spoken)}).");
        if (ReservedNames().Contains(id)) throw new ConnectorRefused($"{id} is the name of a built-in adapter; give the provider another id.");
        o.WriteLine($"id={id}");
        o.WriteLine($"version={version}");
        o.WriteLine($"service={service}");
        o.WriteLine($"port={port}");
        o.WriteLine($"compose={compose}");
        return 0;
    }

    // The provider's host token: secrets/adapters/connector-<id>_host_token, made once and kept, owned by the engine and
    // readable by the provider container's group (Owners.AdapterSecret).
    public static int Token(DeployFolder deploy, string id, TextWriter o)
    {
        if (!ConnectorProtocol.Id().IsMatch(id)) throw new ConnectorRefused("A connector id is lower case letters, digits or '-'.");
        Owners.Folder(deploy.AdapterSecrets, Owners.AdapterFolder);
        var path = deploy.AdapterSecret($"connector-{id}", "host_token");
        var kept = File.Exists(path) && File.ReadAllText(path).Trim().Length >= 16;
        if (!kept)
        {
            if (File.Exists(path)) File.Delete(path);
            Owners.WriteNew(path, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "\n",
                Owners.AdapterSecret(path));
        }
        else Owners.Apply(path, Owners.AdapterSecret(path));
        o.WriteLine($"Host token for {id}: {deploy.Shown(path)} ({(kept ? "kept" : "made")}; shown to no one).");
        return 0;
    }

    public static async Task<int> Register(DeployFolder deploy, string[] args, TextWriter o, CancellationToken ct,
        ConnectorClient? client = null, NpgsqlDataSource? source = null, StackCommands.Read? read = null)
    {
        var id = args[0];
        string? Option(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        var service = Option("--service"); var version = Option("--version");
        if (!ConnectorProtocol.Id().IsMatch(id) || service is null || !ConnectorProtocol.Service().IsMatch(service) || version is null
            || !int.TryParse(Option("--port"), out var port) || port is < 1 or > 65535)
            throw new ConnectorRefused(Usage);
        var endpoint = $"http://{service}:{port}";
        var token = File.Exists(deploy.AdapterSecret($"connector-{id}", "host_token"))
            ? File.ReadAllText(deploy.AdapterSecret($"connector-{id}", "host_token")).Trim() : "";
        if (token.Length < 16) throw new ConnectorRefused($"The host token is missing: run connector token {id} first.");
        await using var owned = source is null ? NpgsqlDataSource.Create(Engine.EngineConnection()) : null;
        var store = new ConnectorStore(source ?? owned!);
        client ??= new ConnectorClient();
        var config = Settings(deploy);

        // The provider was just started: give it up to a minute to answer.
        JsonElement answer = default;
        for (var attempt = 1; ; attempt++)
        {
            try { answer = await client.Descriptor(endpoint, token, ct); break; }
            catch (ConnectorCallFailed e) when (e.Kind == ConnectorCallFailed.Unreachable && attempt < 20) { await Task.Delay(TimeSpan.FromSeconds(3), ct); }
            catch (ConnectorCallFailed e) { throw new ConnectorRefused($"{endpoint} did not give its descriptor: {e.Message}"); }
        }
        var existing = await store.Definition(id, ct);
        ConnectorDescriptor descriptor;
        try
        {
            descriptor = ConnectorProtocol.Parse(answer);
            var definitions = await store.Definitions(ct);
            var taken = AdapterCatalog.Known.Select(make => make()).Where(a => a is not ConnectorHost).SelectMany(a => a.Providers.Keys)
                .Concat(config?.Plugins.SelectMany(p => p.Value.Providers) ?? [])
                .Concat(definitions.Where(d => d.Id != id).SelectMany(d => d.Descriptor.Providers.Select(p => p.Id)))
                .ToHashSet(StringComparer.Ordinal);
            var names = ReservedNames().Concat(config?.Plugins.Keys ?? Enumerable.Empty<string>()).ToHashSet(StringComparer.Ordinal);
            ConnectorProtocol.Check(descriptor, id, version, taken, names);
            if (existing is not null) ConnectorProtocol.CheckUpgrade(existing.Descriptor, descriptor);
        }
        catch (ConnectorRefused e)
        {
            await store.Event(id, null, "refused", version, e.Message, null, ct);
            throw new ConnectorRefused($"Refused {id} {version}; nothing changed. {e.Message}");
        }
        var protocol = ConnectorProtocol.Chosen(descriptor.Protocol)!.Value;
        var build = await EngineBuild(read, ct);
        var @event = await store.SaveDefinition(descriptor, protocol, endpoint, ct);
        await store.Event(id, null, "checked", descriptor.Version, $"engine build {build}", null, ct);
        var connections = (await store.Connections(ct)).Count(c => c.Connector == id && c.Live);
        o.WriteLine(@event switch
        {
            "installed" => $"Installed {descriptor.Name} ({id} {descriptor.Version}, protocol {protocol}) at {endpoint}.",
            "upgraded" => $"Upgraded {descriptor.Name} ({id}) from {existing!.Version} to {descriptor.Version}, protocol {protocol}: "
                + $"its {connections} connection{(connections == 1 ? "" : "s")} keep their ids, accounts, keys and cursors.",
            _ => $"Reinstalled {descriptor.Name} ({id} {descriptor.Version}, protocol {protocol}) at {endpoint}.",
        });
        o.WriteLine($"Engine {ModelStatus.Version}, build {build}: the engine was not rebuilt or restarted.");
        o.WriteLine("Connect an account in the app: Settings → Connections.");
        return 0;
    }

    public static async Task<int> List(DeployFolder deploy, TextWriter o, CancellationToken ct, NpgsqlDataSource? source = null)
    {
        var config = Settings(deploy) ?? throw new ConnectorRefused("rhythm.yaml does not load: ./rhythm doctor says why.");
        await using var owned = source is null ? NpgsqlDataSource.Create(Engine.EngineConnection()) : null;
        var overview = await ConnectorStatus.Overview(source ?? owned!, config, null, ct);
        o.WriteLine($"Connector protocol {string.Join(", ", ConnectorProtocol.Spoken)}.");
        foreach (var c in overview["connectors"]!.AsArray().OfType<JsonObject>())
            o.WriteLine((string)c["origin"]! == Connection.Installed
                ? $"connector {c["id"]} (installed): {c["name"]} {c["version"]}, protocol {c["protocol"]}, installed {c["installedAt"]}"
                    + (c["previousVersion"] is { } before ? $", upgraded from {before} at {c["upgradedAt"]}" : "")
                : (string)c["origin"]! == Connection.Runtime
                    ? $"connector {c["id"]} (runtime): {c["name"]}, built in; connect an environment with its own sign-in in Connections"
                : $"connector {c["id"]} ({c["origin"]}): {((bool)c["configured"]! ? "configured in rhythm.yaml" : "not configured")}");
        foreach (var c in overview["connections"]!.AsArray().OfType<JsonObject>())
            o.WriteLine($"connection {c["id"]} {c["connector"]} \"{c["label"]}\" ({c["subject"]}{(c["account"] is { } a ? $", account {a}" : "")}): "
                + Line(c));
        return 0;
    }

    // One connection's mode, health and data age, as doctor and list print it.
    public static string Line(JsonObject c)
    {
        var health = c["health"]!; var data = c["data"]!;
        var age = data["syncedAt"] is { } synced ? $"data synced {synced}{(data["records"] is { } n ? $" ({n} records)" : "")}" : "no data synced yet";
        if (data["failedAt"] is { } failed) age += $", last listing failed {failed}";
        var open = (int)c["actions"]!["open"]!;
        return $"{c["mode"]}; health {health["state"]}{(health["checkedAt"] is { } at ? $" (checked {at})" : "")}"
            + $"{(health["reason"] is { } why ? $": {why}" : "")}; {age}{(open > 0 ? $"; {open} action{(open == 1 ? "" : "s")} awaiting a read-back" : "")}";
    }

    // The running engine's build, as /health gives it, else this image's.
    static async Task<string> EngineBuild(StackCommands.Read? read, CancellationToken ct)
    {
        try
        {
            if (await (read ?? StackCommands.Body)("http://engine:8080/health", ct) is { } body
                && JsonNode.Parse(body)?["build"]?.GetValue<string>() is { Length: > 0 } running) return running;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        return ModelStatus.Build + " (this image's; the engine did not answer)";
    }

    static RhythmConfig? Settings(DeployFolder deploy)
    {
        try { return File.Exists(deploy.Settings) ? RhythmConfig.Parse(File.ReadAllText(deploy.Settings)) : null; }
        catch (ConfigException) { return null; }
    }

    // The built-in adapters' names, which no installed provider may take.
    static HashSet<string> ReservedNames() => AdapterCatalog.Known.Select(make => make().Name).Append("demo").ToHashSet(StringComparer.Ordinal);

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$")]
    private static partial System.Text.RegularExpressions.Regex ComposeFile();
}
