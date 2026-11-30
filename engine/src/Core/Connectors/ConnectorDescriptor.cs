using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Knowledge.Connectors;

// What an installed provider says about itself (contracts/connectors/README.md section 4.2), read from its descriptor and
// checked against this host before any connection can use it. Everything in it is the provider's own word and untrusted:
// it is checked member by member, and anything outside the contract is refused, never guessed at.
public sealed record ConnectorDescriptor(
    IReadOnlyList<int> Protocol,
    string Id,
    string Name,
    string Version,
    IReadOnlyList<ConnectorProvider> Providers,
    IReadOnlySet<string> Capabilities,
    string CredentialLabel,
    string? CredentialHelp,
    IReadOnlyList<ConnectorResourceType> Resources,
    IReadOnlyList<ConnectorAction> Actions)
{
    public bool Can(string capability) => Capabilities.Contains(capability);
    public ConnectorResourceType? ResourceFor(string provider) => Resources.FirstOrDefault(r => r.Provider == provider);
    public ConnectorResourceType? Resource(string type) => Resources.FirstOrDefault(r => r.Type == type);
    public ConnectorAction? Action(string name) => Actions.FirstOrDefault(a => a.Name == name);
}

public sealed record ConnectorProvider(string Id, string Policy, string Domain);
public sealed record ConnectorResourceType(string Type, string Provider, string Kind, string Label);
// One typed action: what it acts on (a resource type), its input (strings with their bounds, in protocol 1), whether it
// takes the revision the page read, and the action that puts it back (Undo), which takes the same input.
public sealed record ConnectorAction(string Name, string Label, string Target, IReadOnlyDictionary<string, ConnectorInput> Input,
    bool Revision, string? Undo);
public sealed record ConnectorInput(int MinLength, int MaxLength);

public sealed class ConnectorRefused(string message) : Exception(message);

public static partial class ConnectorProtocol
{
    // The protocol versions this host speaks; the highest both sides speak is chosen.
    public static readonly IReadOnlyList<int> Spoken = [1];
    public static readonly IReadOnlySet<string> KnownCapabilities = new HashSet<string>(StringComparer.Ordinal)
        { "health", "resources.list", "resources.read", "actions" };
    // Core providers and the native memories' name: never an installed provider's.
    public static readonly IReadOnlySet<string> CoreProviders = new HashSet<string>(StringComparer.Ordinal)
        { "documents", "household-documents", "log", "memory" };

    public static int? Chosen(IEnumerable<int> offered) => offered.Where(Spoken.Contains).Select(v => (int?)v).Max();

    [GeneratedRegex("^[a-z][a-z0-9-]{1,30}$")] public static partial Regex Id();
    [GeneratedRegex(@"^[0-9]{1,6}\.[0-9]{1,6}\.[0-9]{1,6}(-[0-9A-Za-z.-]{1,40})?$")] public static partial Regex Version();
    [GeneratedRegex("^[a-z][a-z0-9-]{0,39}$")] public static partial Regex ResourceType();
    [GeneratedRegex("^[a-z][a-z0-9.-]{0,63}$")] public static partial Regex ActionName();
    [GeneratedRegex("^[a-z][a-z0-9_]{0,39}$")] public static partial Regex InputName();
    [GeneratedRegex("^[A-Za-z0-9._:-]{1,200}$")] public static partial Regex ExternalId();
    [GeneratedRegex("^[A-Za-z0-9._:-]{8,200}$")] public static partial Regex RequestId();
    [GeneratedRegex("^[a-z][a-z0-9-]{1,62}$")] public static partial Regex Service();

    // Words a person sees: one line, at most `max` characters, no control characters.
    public static bool Words(string? text, int max) =>
        text is not null && text.Trim().Length > 0 && text.Length <= max && !text.Any(char.IsControl);

    // The descriptor as a provider answered it, checked. Throws ConnectorRefused naming the first problem.
    public static ConnectorDescriptor Parse(JsonElement root)
    {
        static ConnectorRefused No(string what) => new($"The provider's descriptor is not valid: {what}.");
        if (root.ValueKind != JsonValueKind.Object) throw No("it is not an object");
        var protocol = Array(root, "protocol").Select(v => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n is >= 1 and <= 1000 ? n : throw No("protocol lists version numbers")).Distinct().ToArray();
        if (protocol.Length is < 1 or > 20) throw No("protocol lists 1-20 versions");
        var connector = Member(root, "connector", JsonValueKind.Object) ?? throw No("connector is missing");
        var id = Text(connector, "id") is { } i && Id().IsMatch(i) ? i : throw No("connector.id is lower case letters, digits or '-'");
        var name = Text(connector, "name") is { } n2 && Words(n2, 60) ? n2.Trim() : throw No("connector.name is 1-60 characters");
        var version = Text(connector, "version") is { } v2 && Version().IsMatch(v2) ? v2 : throw No("connector.version is MAJOR.MINOR.PATCH");

        var providers = Array(root, "providers").Select(p =>
        {
            if (p.ValueKind != JsonValueKind.Object) throw No("a provider is an object");
            var pid = Text(p, "id") is { } x && Id().IsMatch(x) ? x : throw No("a provider id is lower case letters, digits or '-'");
            var policy = Text(p, "policy") is "live" or "reference" ? Text(p, "policy")! : throw No($"provider {pid}'s policy is live or reference");
            var domain = Text(p, "domain") ?? "unclassified";
            if (domain is not ("health" or "household" or "unclassified")) throw No($"provider {pid}'s domain is health, household or unclassified");
            return new ConnectorProvider(pid, policy, domain);
        }).ToArray();
        if (providers.Length is < 1 or > 5 || providers.Select(p => p.Id).Distinct().Count() != providers.Length) throw No("providers lists 1-5 distinct providers");

        var capabilities = Array(root, "capabilities").Select(c => c.ValueKind == JsonValueKind.String && KnownCapabilities.Contains(c.GetString()!)
            ? c.GetString()! : throw No("capabilities are health, resources.list, resources.read or actions")).ToHashSet(StringComparer.Ordinal);
        if (!capabilities.Contains("health")) throw No("the health capability is required");

        var credential = Member(root, "credential", JsonValueKind.Object);
        var label = credential is { } c1 && Text(c1, "label") is { } l && Words(l, 60) ? l.Trim() : "Key";
        var help = credential is { } c2 && Text(c2, "help") is { } h ? Words(h, 300) ? h.Trim() : throw No("credential.help is at most 300 characters") : null;

        var resources = Array(root, "resources").Select(r =>
        {
            if (r.ValueKind != JsonValueKind.Object) throw No("a resource type is an object");
            var type = Text(r, "type") is { } t && ResourceType().IsMatch(t) ? t : throw No("a resource type's type is lower case letters, digits or '-'");
            var provider = Text(r, "provider") is { } p && providers.Any(x => x.Id == p) ? p : throw No($"resource type {type} names one of the providers");
            var kind = Text(r, "kind") is "note" or "document" ? Text(r, "kind")! : throw No($"resource type {type}'s kind is note or document");
            var shown = Text(r, "label") is { } s && Words(s, 60) ? s.Trim() : type;
            return new ConnectorResourceType(type, provider, kind, shown);
        }).ToArray();
        if (resources.Length is < 1 or > 20 || resources.Select(r => r.Type).Distinct().Count() != resources.Length) throw No("resources lists 1-20 distinct types");
        // One resource type per provider, so a record's provider says which type it is.
        if (resources.Select(r => r.Provider).Distinct().Count() != resources.Length) throw No("each resource type has a provider of its own");

        var actions = (root.TryGetProperty("actions", out _) ? Array(root, "actions") : []).Select(a =>
        {
            if (a.ValueKind != JsonValueKind.Object) throw No("an action is an object");
            var aname = Text(a, "name") is { } x && ActionName().IsMatch(x) ? x : throw No("an action's name is lower case letters, digits, '.' or '-'");
            var alabel = Text(a, "label") is { } y && Words(y, 60) ? y.Trim() : throw No($"action {aname}'s label is 1-60 characters");
            var target = Text(a, "target") is { } t && resources.Any(r => r.Type == t) ? t : throw No($"action {aname}'s target is one of the resource types");
            var input = Member(a, "input", JsonValueKind.Object) ?? throw No($"action {aname} has an input");
            var fields = new Dictionary<string, ConnectorInput>(StringComparer.Ordinal);
            foreach (var field in input.EnumerateObject())
            {
                if (!InputName().IsMatch(field.Name) || field.Name == "revision" || field.Value.ValueKind != JsonValueKind.Object || Text(field.Value, "type") != "string")
                    throw No($"action {aname}'s input {field.Name} is a string member");
                var min = Integer(field.Value, "minLength") ?? 0; var max = Integer(field.Value, "maxLength") ?? 200;
                if (min < 0 || max < 1 || max > 4000 || min > max) throw No($"action {aname}'s input {field.Name} has bounds within 0-4000");
                fields[field.Name] = new(min, max);
            }
            if (fields.Count is < 1 or > 10) throw No($"action {aname} takes 1-10 inputs");
            var revision = a.TryGetProperty("revision", out var rv) && rv.ValueKind == JsonValueKind.True;
            var undo = Text(a, "undo");
            return new ConnectorAction(aname, alabel, target, fields, revision, undo);
        }).ToArray();
        if (actions.Length > 20 || actions.Select(a => a.Name).Distinct().Count() != actions.Length) throw No("actions lists at most 20 distinct actions");
        foreach (var action in actions.Where(a => a.Undo is not null))
            if (actions.FirstOrDefault(a => a.Name == action.Undo) is not { } undo || undo.Target != action.Target
                || !undo.Input.Keys.ToHashSet().SetEquals(action.Input.Keys))
                throw No($"action {action.Name}'s undo is an action on the same type with the same input");
        if (actions.Length > 0 && !capabilities.Contains("actions")) throw No("actions are listed without the actions capability");
        return new(protocol, id, name, version, providers, capabilities, label, help, resources, actions);
    }

    // Refuses a descriptor this install cannot take, before anything uses it: protocol, identity, and provider ids no one
    // else here owns. `taken` names every provider another adapter, plugin or definition holds.
    public static void Check(ConnectorDescriptor descriptor, string id, string version, IReadOnlySet<string> taken, IReadOnlySet<string> names)
    {
        if (Chosen(descriptor.Protocol) is null)
            throw new ConnectorRefused($"The provider speaks protocol {string.Join(", ", descriptor.Protocol)}; this Rhythm speaks {string.Join(", ", Spoken)}.");
        if (descriptor.Id != id) throw new ConnectorRefused($"The provider calls itself {descriptor.Id}, not {id} as its manifest says.");
        if (descriptor.Version != version) throw new ConnectorRefused($"The provider runs version {descriptor.Version}, not {version} as its manifest says.");
        if (names.Contains(id)) throw new ConnectorRefused($"{id} is the name of a built-in adapter or a plugin in this install.");
        foreach (var provider in descriptor.Providers)
        {
            if (CoreProviders.Contains(provider.Id)) throw new ConnectorRefused($"The provider id {provider.Id} is Rhythm's own.");
            if (taken.Contains(provider.Id)) throw new ConnectorRefused($"The provider id {provider.Id} already belongs to another adapter, plugin or connector here.");
        }
    }

    // An upgrade keeps what connections use: every provider id, resource type and action of the version before.
    public static void CheckUpgrade(ConnectorDescriptor before, ConnectorDescriptor after)
    {
        foreach (var provider in before.Providers.Where(p => after.Providers.All(x => x.Id != p.Id)))
            throw new ConnectorRefused($"Version {after.Version} drops the provider id {provider.Id} that existing records use.");
        foreach (var type in before.Resources.Where(r => after.Resource(r.Type) is not { } kept || kept.Provider != r.Provider))
            throw new ConnectorRefused($"Version {after.Version} drops or moves the resource type {type.Type}.");
        foreach (var action in before.Actions.Where(a => after.Action(a.Name) is null))
            throw new ConnectorRefused($"Version {after.Version} drops the action {action.Name} that dashboards may declare.");
    }

    public static JsonObject Json(ConnectorDescriptor d) => new()
    {
        ["protocol"] = new JsonArray([.. d.Protocol.Select(p => (JsonNode)p)]),
        ["connector"] = new JsonObject { ["id"] = d.Id, ["name"] = d.Name, ["version"] = d.Version },
        ["providers"] = new JsonArray([.. d.Providers.Select(p => (JsonNode)new JsonObject { ["id"] = p.Id, ["policy"] = p.Policy, ["domain"] = p.Domain })]),
        ["capabilities"] = new JsonArray([.. d.Capabilities.Order(StringComparer.Ordinal).Select(c => (JsonNode)c)]),
        ["credential"] = new JsonObject { ["label"] = d.CredentialLabel, ["help"] = d.CredentialHelp },
        ["resources"] = new JsonArray([.. d.Resources.Select(r => (JsonNode)new JsonObject { ["type"] = r.Type, ["provider"] = r.Provider, ["kind"] = r.Kind, ["label"] = r.Label })]),
        ["actions"] = new JsonArray([.. d.Actions.Select(a => (JsonNode)new JsonObject
        {
            ["name"] = a.Name, ["label"] = a.Label, ["target"] = a.Target, ["revision"] = a.Revision, ["undo"] = a.Undo,
            ["input"] = new JsonObject(a.Input.Select(i => KeyValuePair.Create(i.Key, (JsonNode?)new JsonObject
                { ["type"] = "string", ["minLength"] = i.Value.MinLength, ["maxLength"] = i.Value.MaxLength })))
        })]),
    };

    static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array && v.GetArrayLength() <= 50 ? v.EnumerateArray()
            : throw new ConnectorRefused($"The provider's descriptor is not valid: {name} is a list.");
    static JsonElement? Member(JsonElement e, string name, JsonValueKind kind) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == kind ? v : null;
    static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static int? Integer(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
}
