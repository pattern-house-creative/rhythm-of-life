using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Knowledge.Connectors;

// The model pool (docs/dev/model-pool.md): the owner's own ordered list of targets, one list per T3, and the one picking
// rule every launch, move and check uses. Pure: no database, no T3. Nothing here names a provider, an account or a model.

// One option T3 lists for a model (orchestrator_capabilities' options[]): its id and its values, T3's choice ids for a select
// option, none for one that takes true or false (Boolean).
public sealed record OfferedOption(string Id, IReadOnlyList<string> Values, bool Boolean, string? Default);

// One model T3 offers on an instance: its id, T3's label for it, its effort option (the option whose id ends in "effort"),
// that option's values and default, and every option T3 lists for it. From v0.1.13 a launch is refused for an option the model does not list, a
// value outside its choices or a word for a true-or-false option (validateModelOptions in T3's orchestrator service).
public sealed record OfferedModel(string Id, string? Label, IReadOnlyList<OfferedOption> Options)
{
    OfferedOption? EffortOption => Options.FirstOrDefault(o => !o.Boolean && o.Id.EndsWith("effort", StringComparison.OrdinalIgnoreCase));
    public string? Option => EffortOption?.Id;
    public string? Default => EffortOption?.Default;
    public IReadOnlyList<string> Efforts => EffortOption?.Values ?? [];
    public OfferedOption? Named(string id) => Options.FirstOrDefault(o => o.Id == id);
}

// One provider instance as orchestrator_capabilities lists it: its driver (driverKind), why it can't run now (constraints:
// disabled, not installed, signed out, errored; each cut to 200 characters), whether it can run a delegated task, its
// models, and T3's name for it (displayName; null when T3 gives none).
public sealed record OfferedInstance(string Id, string Driver, IReadOnlyList<string> Constraints, bool ChildTasks, IReadOnlyList<OfferedModel> Models,
    string? Label = null)
{
    public bool Usable => Constraints.Count == 0;
    public OfferedModel? Model(string id) => Models.FirstOrDefault(m => m.Id == id);
}

// What T3 offers now. Unknown: the T3 server does not list orchestrator_capabilities, so every target counts as offered
// and T3 refuses what it can't run. Failure: T3 lists the tool but its answer could not be read: nothing counts as offered.
public sealed record ModelOffer(IReadOnlyList<OfferedInstance>? Instances, string? Failure = null)
{
    public static readonly ModelOffer Unknown = new((IReadOnlyList<OfferedInstance>?)null);
    public bool Known => Instances is not null && Failure is null;
    public OfferedInstance? Instance(string id) => Instances?.FirstOrDefault(i => i.Id == id);

    // orchestrator_capabilities' answer (OrchestratorMcpCapabilitiesResult in T3's contract): every instance it lists,
    // usable or not, with its driver, constraints, child-task ability and models.
    public static ModelOffer From(JsonElement answer)
    {
        if (!answer.TryGetProperty("providers", out var list) || list.ValueKind != JsonValueKind.Array)
            return new(null, "T3 did not say which models it can run now");
        var found = new List<OfferedInstance>();
        foreach (var p in list.EnumerateArray())
        {
            if (T3Client.Text(p, "providerInstanceId") is not { } id || !ModelPool.InstancePattern().IsMatch(id) || found.Any(f => f.Id == id)) continue;
            var driver = T3Client.Text(p, "driverKind") is { Length: > 0 and <= 80 } d && !d.Any(char.IsControl) ? d : id;
            var constraints = p.TryGetProperty("constraints", out var c) && c.ValueKind == JsonValueKind.Array
                ? c.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? T3Client.Bounded(x.GetString(), 200) ?? "constrained" : "constrained").Take(10).ToArray() : [];
            var child = !(p.TryGetProperty("canRunChildTask", out var ch) && ch.ValueKind == JsonValueKind.False);
            var models = new List<OfferedModel>();
            if (p.TryGetProperty("models", out var ms) && ms.ValueKind == JsonValueKind.Array)
                foreach (var m in ms.EnumerateArray())
                {
                    if (T3Client.Text(m, "id") is not { } model || !ModelPool.ModelPattern().IsMatch(model) || models.Any(x => x.Id == model)) continue;
                    var all = new List<OfferedOption>();
                    if (m.TryGetProperty("options", out var os) && os.ValueKind == JsonValueKind.Array)
                        foreach (var o in os.EnumerateArray())
                        {
                            if (T3Client.Text(o, "id") is not { Length: > 0 and <= 80 } oid || oid.Any(char.IsControl) || all.Any(x => x.Id == oid)) continue;
                            var values = o.TryGetProperty("values", out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().ToArray() : [];
                            IReadOnlyList<string> words = [.. values.Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)];
                            all.Add(new(oid, words, values.Any(x => x.ValueKind is JsonValueKind.True or JsonValueKind.False), T3Client.Text(o, "default")));
                        }
                    models.Add(new(model, T3Client.Bounded(T3Client.Text(m, "label"), 80), all));
                }
            found.Add(new(id, driver, constraints, child, models, T3Client.Bounded(T3Client.Text(p, "displayName"), 80)));
        }
        return new(found);
    }

    // The offer in the shape T3 answers it, so From reads it back (kept for the operator's commands). keep: when given, only
    // these models (and each instance's first) are kept, for an answer too long to store whole.
    public JsonObject Json(IReadOnlySet<(string Instance, string Model)>? keep = null) => new()
    {
        ["providers"] = new JsonArray([.. (Instances ?? []).Select(i => (JsonNode)new JsonObject
        {
            ["providerInstanceId"] = i.Id, ["driverKind"] = i.Driver, ["displayName"] = i.Label, ["canRunChildTask"] = i.ChildTasks,
            ["constraints"] = new JsonArray([.. i.Constraints.Select(c => (JsonNode)c)]),
            ["models"] = new JsonArray([.. i.Models.Where((m, n) => keep is null || n == 0 || keep.Contains((i.Id, m.Id))).Select(m =>
            {
                var model = new JsonObject { ["id"] = m.Id };
                if (m.Label is not null) model["label"] = m.Label;
                if (m.Options.Count > 0)
                    model["options"] = new JsonArray([.. m.Options.Select(o => (JsonNode)new JsonObject
                    {
                        ["id"] = o.Id,
                        ["values"] = o.Boolean ? new JsonArray(false, true) : new JsonArray([.. o.Values.Select(e => (JsonNode)e)]),
                        ["default"] = o.Default,
                    })]);
                return (JsonNode)model;
            })]),
        })]),
    };

    // A search's models join the instances the first answer listed (T3 lists a short list first).
    public ModelOffer With(ModelOffer more)
    {
        if (!Known || !more.Known) return this;
        return this with
        {
            Instances = [.. Instances!.Select(i => more.Instance(i.Id) is { } extra
                ? i with { Models = [.. i.Models, .. extra.Models.Where(m => i.Model(m.Id) is null)] } : i)],
        };
    }
}

// A usage limit on (instance, model) of one T3, '*' for every model of the instance.
public sealed record ModelLimit(string Instance, string Model, string? Window, DateTimeOffset Until, string UntilFrom, int Guesses, string SetBy,
    string? Thread = null, string? Run = null, DateTimeOffset ObservedAt = default, DateTimeOffset? LastTriedAt = null)
{
    public static readonly TimeSpan RetryInterval = TimeSpan.FromHours(6);
    public DateTimeOffset? RetryAt => SetBy != "owner" && UntilFrom is "snooze" or "guess" or "carried"
        ? (LastTriedAt > ObservedAt ? LastTriedAt.Value : ObservedAt) + RetryInterval : null;
}

// A uniquely reserved early retry admits only the observed limit records it reserved.
internal sealed record ModelRetry(PickedTarget Target, IReadOnlyList<ModelLimit> Reserved)
{
    internal bool Admits(ModelLimit live) => live.RetryAt is not null && live.LastTriedAt is not null
        && live.Instance == Target.Instance && (live.Model == Target.Model || live.Model == "*")
        && Reserved.Any(r => r.Instance == live.Instance && r.Model == live.Model && r.ObservedAt == live.ObservedAt
            && r.Until == live.Until && r.LastTriedAt != live.LastTriedAt);
}

// One target of the pool. Driver: the instance's driverKind as T3 named it when the pool was saved (null when T3 did not
// list the instance then), so a family needs no call to T3. Effort null: the model's own default. Option: the id of the
// effort option, else the one T3 lists. Reserve: used only when every other target the rule allows is out. PinOnly: used
// only when a pin names it.
public sealed record PoolTarget(string Name, string Instance, string? Driver, string Model, string? Effort = null, string? Option = null,
    bool Reserve = false, bool PinOnly = false)
{
    public string? Family => ModelPool.Family(Driver);

    public JsonObject Json(bool auto = false)
    {
        var o = new JsonObject { ["name"] = Name, ["instance"] = Instance, ["driver"] = Driver, ["model"] = Model };
        if (Effort is not null) o["effort"] = Effort;
        if (Option is not null) o["option"] = Option;
        if (Reserve) o["reserve"] = true;
        if (PinOnly) o["pinOnly"] = true;
        if (auto) o["auto"] = true;
        return o;
    }
}

// The pool in force: the saved one, or one built from what T3 lists (Auto). Revision: when it was saved, so a change of
// the orchestrator's pin aligns it once per save. PassedOver: the targets T3 refused a launch on for its options since,
// by name, each passed over by every pick until the pool is saved again.
public sealed record Pool(IReadOnlyList<PoolTarget> Targets, string? Orchestrator, IReadOnlyList<string> ReserveInstances, bool Auto, string Revision)
{
    public JsonObject? Routing { get; init; }
    public JsonObject? ProjectRules { get; init; }
    public bool Bounded { get; init; }
    public bool LegacySettings { get; init; }
    public JsonObject? ForeignRules { get; init; }
    public IReadOnlySet<string>? AutomaticTargets { get; init; }
    public string? ChoiceReason { get; init; }
    public JsonObject? LastSelection { get; init; }
    public bool FixedEffort { get; init; }
    public string? PreferredModel { get; init; }
    public string? WaitReason { get; init; }
    public IReadOnlyDictionary<string, PassedOverTarget> PassedOver { get; init; } = new Dictionary<string, PassedOverTarget>();
}

// A target T3 refused a launch on for its options: when, and why in Rhythm's words (docs/dev/model-pool.md, A refused launch).
public sealed record PassedOverTarget(DateTimeOffset At, string Why);

// A pin: a ticket's tag model:<name>[@effort] (prefer: falls down the list and returns) or model-require:<name>[@effort]
// (waits for that target or family), a project's lead or worker rule in the same words, or the orchestrator's pin without
// a prefix.
public sealed record Pin(string Name, string? Effort, bool Require)
{
    public const string Prefer = "model:", Requires = "model-require:";
    public string Text => (Require ? Requires : Prefer) + Name + (Effort is null ? "" : "@" + Effort);
    public string Bare => Name + (Effort is null ? "" : "@" + Effort);

    // "model:alpha", "model-require:beta@high", or with bare true also "alpha@high" (a prefer pin).
    public static Pin? Parse(string? text, bool bare = false)
    {
        if (text is null) return null;
        var require = text.StartsWith(Requires, StringComparison.Ordinal);
        var rest = require ? text[Requires.Length..] : text.StartsWith(Prefer, StringComparison.Ordinal) ? text[Prefer.Length..] : bare ? text : null;
        if (rest is null || ModelPool.PinPattern().Match(rest) is not { Success: true } m) return null;
        return new(m.Groups["name"].Value, m.Groups["effort"].Success ? m.Groups["effort"].Value : null, require);
    }

    // The pin tags a work item carries: none, one, or (never written: the database refuses it) more.
    public static IReadOnlyList<string> Tags(IEnumerable<string> tags) =>
        [.. tags.Where(t => t.StartsWith(Prefer, StringComparison.Ordinal) || t.StartsWith(Requires, StringComparison.Ordinal))];

    public static Pin? Of(IEnumerable<string> tags) => Tags(tags) is [var one] ? Parse(one) : null;

    // The pin a ticket's worker runs by (docs/dev/model-pool.md, Picking): the ticket's own pin tag, else its project's
    // worker pin (dispatch rules <project> --worker), else none.
    public static Pin? ForWorker(IEnumerable<string> tags, Pin? project) => Of(tags) ?? project;
}

// The target a pick chose, with the effort the pin or the target gives and the effort option to send it as.
public sealed record PickedTarget(string Name, string Instance, string? Driver, string Model, string? Effort, string? Option, string? PoolRevision = null)
{
    // T3's ModelSelection: {instanceId, model, options}; no options when the target has no effort (the model's default).
    public JsonObject Selection() => new()
    {
        ["instanceId"] = Instance, ["model"] = Model,
        ["options"] = Effort is { } e && Option is { } o ? new JsonArray(new JsonObject { ["id"] = o, ["value"] = e }) : new JsonArray(),
    };
    public string Words => Name;

    // The effort a selection names ({instanceId, model, options}), or null.
    public static string? EffortOf(JsonNode? selection) =>
        selection?["options"] is JsonArray { Count: > 0 } options && options[0]?["value"] is JsonValue v && v.TryGetValue<string>(out var e) ? e : null;
}

// A pick: the first usable target of the order (Target, its Rank there), or none and the time the first one comes back
// (Until, null when no limit stood in the way). Reason: first, fallback: why the earlier ones were skipped, or why none.
public sealed record PoolPick(PickedTarget? Target, int Rank, string Reason, DateTimeOffset? Until, IReadOnlyList<PoolTarget> Order);

public static partial class ModelPool
{
    public const int MaxTargets = 16;
    public static readonly string[] Roles = ["orchestrator", "lead", "worker", "personal"];
    // A guessed reset: 15 minutes, twice as long after each guess in a row within a day, at most 4 hours.
    public static readonly TimeSpan FirstGuess = TimeSpan.FromMinutes(15), LongestGuess = TimeSpan.FromHours(4);

    [GeneratedRegex("^[a-z][a-z0-9-]{0,39}$")] public static partial Regex NamePattern();
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$")] public static partial Regex InstancePattern();
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._:/-]{0,119}$")] public static partial Regex ModelPattern();
    [GeneratedRegex("^[a-z]{1,20}$")] public static partial Regex EffortPattern();
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_.-]{0,39}$")] public static partial Regex OptionPattern();
    [GeneratedRegex("^(?<name>[a-z0-9][a-z0-9-]{0,39})(?:@(?<effort>[a-z]{1,20}))?$")] public static partial Regex PinPattern();

    // A driver's family: its leading lowercase letters and digits, lowercased, else the whole driver lowercased. The same
    // rule as the database's model_family.
    public static string? Family(string? driver)
    {
        if (driver is null) return null;
        var m = Regex.Match(driver, "^[a-z0-9]+");
        return m.Success ? m.Value.ToLowerInvariant() : driver.ToLowerInvariant();
    }

    public static Pool Empty => new([], null, [], true, "none");

    // ---- the saved pool ----

    // The column as saved: its own targets (unless they are an auto pool written back), reserve instances, orchestrator pin
    // and revision. Throws FormatException for a column no save could have written.
    public static (IReadOnlyList<PoolTarget>? Targets, bool AutoTargets, IReadOnlyList<string> Reserve, string? Orchestrator, string Revision) Stored(JsonObject? column)
    {
        if (column is null) return (null, false, [], null, "none");
        var reserve = column["reserveInstances"] is JsonArray r ? r.Select(x => (string?)x).OfType<string>().ToArray() : [];
        var orchestrator = (string?)column["orchestrator"];
        var revision = (string?)column["savedAt"] ?? "none";
        if (column["targets"] is not JsonArray list) return (null, false, reserve, orchestrator, revision);
        var auto = list.Count > 0 && list.All(t => (bool?)t?["auto"] == true);
        return ([.. list.Select(t => Target(t as JsonObject ?? throw new FormatException("A target is an object.")))], auto, reserve, orchestrator, revision);
    }

    static PoolTarget Target(JsonObject t) => new((string?)t["name"] ?? "", (string?)t["instance"] ?? "", (string?)t["driver"], (string?)t["model"] ?? "",
        (string?)t["effort"], (string?)t["option"], (bool?)t["reserve"] == true, (bool?)t["pinOnly"] == true);

    // The pool in force: the saved targets, else the one built from what T3 lists now (or, when T3 lists nothing now, the
    // auto targets last written back), with the targets passed over since it was saved.
    public static Pool Resolve(JsonObject? column, ModelOffer offer, JsonObject? refusedOptions = null)
    {
        var (targets, autoTargets, reserve, orchestrator, revision) = Stored(column);
        var passed = Passed(refusedOptions);
        if (column?["routing"] is JsonObject routing)
            return new(targets ?? [], orchestrator, reserve, (bool?)column["legacyAuto"] == true, revision) { PassedOver = passed, Routing = routing, LegacySettings = column.ContainsKey("legacyAuto") || (bool?)column["legacyImport"] == true };
        if (targets is not null && !autoTargets) return new(targets, orchestrator, reserve, false, revision) { PassedOver = passed };
        var built = Auto(offer, reserve);
        return new(built.Count > 0 || targets is null ? built : targets, orchestrator, reserve, true, revision) { PassedOver = passed };
    }

    // The column refused_options: {"<target>": {"at", "why"}}, written by the engine when T3 refuses a launch for its options
    // (ModelStore.PassOver), gone with the next save. One it can't read is not there.
    static IReadOnlyDictionary<string, PassedOverTarget> Passed(JsonObject? passed)
    {
        var found = new Dictionary<string, PassedOverTarget>(StringComparer.Ordinal);
        if (passed is null) return found;
        foreach (var (name, value) in passed)
            if (NamePattern().IsMatch(name) && value is JsonObject o && (string?)o["why"] is { } why
                && DateTimeOffset.TryParse((string?)o["at"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
                found[name] = new(at, why);
        return found;
    }

    // No pool saved: one target per instance T3 lists with no constraint, in its order, on the instance's first listed
    // model, with no effort; the instances the owner marked are the reserve. Names are the instance id lowercased, every
    // character outside [a-z0-9-] a "-", cut to 40, made unique with -2, -3.
    public static IReadOnlyList<PoolTarget> Auto(ModelOffer offer, IReadOnlyList<string> reserve)
    {
        var made = new List<PoolTarget>();
        foreach (var i in (offer.Known ? offer.Instances! : []).Where(i => i.Usable && i.Models.Count > 0))
        {
            var name = Regex.Replace(i.Id.ToLowerInvariant(), "[^a-z0-9-]", "-");
            if (!Regex.IsMatch(name, "^[a-z]")) name = "t-" + name;
            name = name.Length > 40 ? name[..40] : name;
            var unique = name;
            for (var n = 2; made.Any(t => t.Name == unique); n++)
                unique = (name.Length > 37 ? name[..37] : name) + "-" + n;
            made.Add(new(unique, i.Id, i.Driver, i.Models[0].Id, Reserve: reserve.Contains(i.Id)));
        }
        return made;
    }

    // The owner's pool as given to pool set: checked for its shape, before T3 is asked. Throws FormatException with what
    // is wrong.
    public static (IReadOnlyList<PoolTarget> Targets, IReadOnlyList<string> Reserve, string? Orchestrator) Parse(string json)
    {
        JsonObject root;
        try { root = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("A pool is one JSON object."); }
        catch (JsonException) { throw new FormatException("A pool is one JSON object."); }
        foreach (var key in root.Select(p => p.Key))
            if (key is not ("targets" or "reserveInstances" or "orchestrator"))
                throw new FormatException($"A pool names targets, reserveInstances and orchestrator, not {key}.");
        IReadOnlyList<string> reserve = root["reserveInstances"] switch
        {
            null => [],
            JsonArray a when a.All(x => x is JsonValue v && v.TryGetValue<string>(out var s) && InstancePattern().IsMatch(s)) => [.. a.Select(x => (string)x!)],
            _ => throw new FormatException("reserveInstances lists provider instance ids."),
        };
        var orchestrator = root["orchestrator"] switch
        {
            null => null,
            JsonValue v when v.TryGetValue<string>(out var s) && PinPattern().IsMatch(s) => s,
            _ => throw new FormatException("orchestrator is a pin: a target or family name, with an optional @effort."),
        };
        if (root["targets"] is null) return ([], reserve, orchestrator);
        if (root["targets"] is not JsonArray list || list.Count is 0 or > MaxTargets)
            throw new FormatException($"targets lists 1 to {MaxTargets} targets, in the order you want them used.");
        var targets = new List<PoolTarget>();
        foreach (var node in list)
        {
            if (node is not JsonObject t) throw new FormatException("A target is an object.");
            foreach (var key in t.Select(p => p.Key))
                if (key is not ("name" or "instance" or "driver" or "model" or "effort" or "option" or "reserve" or "pinOnly"))
                    throw new FormatException($"A target names name, instance, model, effort, option, reserve and pinOnly, not {key}.");
            string Text(string key, Regex pattern, string what) => t[key] is JsonValue v && v.TryGetValue<string>(out var s) && pattern.IsMatch(s) ? s
                : throw new FormatException(what);
            var name = Text("name", NamePattern(), "A target's name is a-z, 0-9 and -, starting with a letter, at most 40 characters.");
            if (targets.Any(x => x.Name == name)) throw new FormatException($"Two targets are named {name}.");
            var instance = Text("instance", InstancePattern(), $"{name}: instance is a provider instance id as orchestrator_capabilities lists it.");
            var model = Text("model", ModelPattern(), $"{name}: model is a model id as orchestrator_capabilities lists it.");
            var effort = t["effort"] is null ? null : Text("effort", EffortPattern(), $"{name}: effort is a word such as high.");
            var option = t["option"] is null ? null : Text("option", OptionPattern(), $"{name}: option is the id of the model's effort option.");
            bool Flag(string key) => t[key] switch
            {
                null => false,
                JsonValue v when v.TryGetValue<bool>(out var b) => b,
                _ => throw new FormatException($"{name}: {key} is true or false."),
            };
            targets.Add(new(name, instance, null, model, effort, option, Flag("reserve"), Flag("pinOnly")));
        }
        if (!targets.Any(t => !t.Reserve && !t.PinOnly)) throw new FormatException("At least one target is neither the reserve nor used only by a pin.");
        return (targets, reserve, orchestrator);
    }

    // The pool checked against what T3 lists now: each target's driver filled from it. A target on an instance T3 does not
    // list, on an instance with a constraint, or on a model it does not list is kept with a warning (T3 may list it later);
    // an effort the model's effort option does not offer, and an orchestrator pin that names no target or family, are
    // refused (FormatException).
    public static (IReadOnlyList<PoolTarget> Targets, IReadOnlyList<string> Warnings) Check(IReadOnlyList<PoolTarget> targets, string? orchestrator, ModelOffer offer)
    {
        var warnings = new List<string>();
        var checkedTargets = new List<PoolTarget>();
        if (!offer.Known) warnings.Add(offer.Failure is { } why ? $"T3 could not be asked which models it runs ({why}): nothing was checked against it."
            : "This T3 does not list orchestrator_capabilities: nothing was checked against it.");
        foreach (var t in targets)
        {
            if (!offer.Known) { checkedTargets.Add(t); continue; }
            if (offer.Instance(t.Instance) is not { } i)
            {
                warnings.Add($"{t.Name}: T3 does not list the instance {t.Instance} now; it is skipped until T3 lists it.");
                checkedTargets.Add(t);
                continue;
            }
            if (!i.Usable) warnings.Add($"{t.Name}: T3 lists {t.Instance} as unusable now ({string.Join("; ", i.Constraints)}); it is skipped until that clears.");
            if (i.Model(t.Model) is not { } m) warnings.Add($"{t.Name}: T3 does not list the model {t.Model} on {t.Instance} now; it is skipped until it does.");
            else
            {
                // The option a launch sends (the target's own, else the model's effort option) is one T3 lists for this model,
                // takes a word, and offers the effort: T3 refuses anything else at launch, from v0.1.13.
                if (t.Option is { } own && m.Named(own) is null)
                    throw new FormatException($"{t.Name}: T3 lists no option {own} for {t.Model} ({(m.Options.Count == 0 ? "it lists none" : "it lists " + string.Join(", ", m.Options.Select(o => o.Id)))}), "
                        + "so a launch with it would be refused. Name one it lists, or leave option out.");
                var sent = t.Option is { } id ? m.Named(id) : m.Option is { } effort ? m.Named(effort) : null;
                if (sent is { Boolean: true } && (t.Option is not null || t.Effort is not null))
                    throw new FormatException($"{t.Name}: {sent.Id} of {t.Model} takes true or false, not an effort. Name its effort option, or leave option out.");
                if (t.Effort is { } e && sent is not null && !sent.Values.Contains(e))
                    throw new FormatException($"{t.Name}: {t.Model} offers {sent.Id} {string.Join(", ", sent.Values)}, not {e}.");
                if (t.Effort is not null && sent is null)
                    warnings.Add($"{t.Name}: T3 lists no effort option for {t.Model}; it runs at the model's default.");
            }
            checkedTargets.Add(t with { Driver = i.Driver });
        }
        if (orchestrator is not null && Pin.Parse(orchestrator, bare: true) is { } pin && Resolve(checkedTargets, pin.Name) is null)
            throw new FormatException($"The orchestrator's pin {orchestrator} names no target or family in this pool.");
        return (checkedTargets, warnings);
    }

    // What a pin name means in this pool: a target of that name, else a family one of its targets belongs to, else null.
    public static (PoolTarget? Target, string? Family)? Resolve(IReadOnlyList<PoolTarget> targets, string name)
    {
        if (targets.FirstOrDefault(t => t.Name == name) is { } target) return (target, null);
        if (targets.Any(t => t.Family == name)) return (null, name);
        return null;
    }

    // ---- picking ----

    // The order a role's work tries the pool in, under its pin (docs/dev/model-pool.md, Picking). Note: why a pin was set
    // aside (it names nothing in the pool).
    public static (IReadOnlyList<PoolTarget> Order, string? Note) Order(Pool pool, Pin? pin)
    {
        if (pool.Bounded) return (pool.Targets, pool.Targets.Count == 0 ? pool.WaitReason : null);
        var all = pool.Targets;
        var @base = all.Where(t => !t.PinOnly && !t.Reserve).ToArray();
        var reserves = all.Where(t => t.Reserve && !t.PinOnly).ToArray();
        IEnumerable<PoolTarget> order;
        string? note = null;
        var resolved = pin is null ? null : Resolve(all, pin.Name);
        if (pin is null) order = [.. @base, .. reserves];
        else if (resolved is null)
        {
            note = $"pin {pin.Name} names no target or family";
            order = pin.Require ? [] : [.. @base, .. reserves];
        }
        else if (resolved.Value.Target is { } t)
            order = pin.Require ? [t] : [t, .. @base.Where(x => x != t), .. reserves.Where(x => x != t)];
        else
        {
            var f = resolved.Value.Family!;
            order = pin.Require ? [.. @base.Where(x => x.Family == f), .. reserves.Where(x => x.Family == f)]
                : [.. @base.Where(x => x.Family == f), .. @base.Where(x => x.Family != f), .. reserves.Where(x => x.Family == f), .. reserves.Where(x => x.Family != f)];
        }
        var list = order.ToList();
        // The pin's effort is the pinned target's or family's; a fallback keeps its own (it may not offer the pin's effort).
        if (pin?.Effort is { } effort && resolved is { } named)
            list = [.. list.Select(x => named.Target == x || named.Family is { } fam && x.Family == fam ? x with { Effort = effort } : x)];
        return (list, note);
    }

    // The first target of the order that can run now. A candidate is skipped when T3 does not list its instance, lists it
    // with a constraint (or, for a worker, as unable to run a delegated task), does not list its model, does not offer its
    // effort, or when a live limit stands on its instance and model or on the whole instance; and the target a thread is
    // leaving (exclude). An Unknown offer lists everything; a failed one nothing.
    public static PoolPick Pick(Pool pool, ModelOffer offer, IReadOnlyList<ModelLimit> limits, string role, Pin? pin, DateTimeOffset now,
        string? exclude = null)
    {
        var (order, note) = Order(pool, pin);
        var skipped = new List<string>();
        DateTimeOffset? until = null;
        for (var rank = 0; rank < order.Count; rank++)
        {
            var t = order[rank];
            if (pool.AutomaticTargets is not null && !pool.AutomaticTargets.Contains(t.Name)) continue;
            string? why = null;
            OfferedModel? offered = null;
            if (offer.Failure is { } failure) why = failure;
            else if (pool.PassedOver.ContainsKey(t.Name)) why = $"T3 refused {t.Name}'s options at launch; it is passed over until the pool is saved again";
            else if (offer.Known)
            {
                var i = offer.Instance(t.Instance);
                if (i is null) why = $"T3 does not list {t.Instance}";
                else if (!i.Usable) why = $"{t.Instance} can't run now ({string.Join("; ", i.Constraints)})";
                else if (role == "worker" && !i.ChildTasks) why = $"{t.Instance} can't run a delegated task";
                else if ((offered = i.Model(t.Model)) is null) why = $"{t.Model} is not offered on {t.Instance}";
                // Never an option the offer does not list for the model, nor a value outside its choices: T3 refuses either.
                else if (t.Effort is { } e && (t.Option ?? offered.Option) is { } sent)
                    why = offered.Named(sent) is not { } o ? $"{t.Model} lists no option {sent}"
                        : o.Boolean ? $"{sent} of {t.Model} takes true or false"
                        : !o.Values.Contains(e) ? $"{t.Model} does not offer {e}" : null;
            }
            if (why is null && LimitOn(limits, t.Instance, t.Model, now) is { } limit)
            {
                // No time in the words: the pick's Until carries it, and each reader shows it in its own way.
                why = $"{t.Name} is out of usage";
                until = until is { } u && u <= limit.Until ? u : limit.Until;
            }
            if (why is null && exclude is not null && t.Name == exclude) why = $"{t.Name} is the target it leaves";
            if (why is not null) { skipped.Add(why); continue; }
            var option = offered is null ? null : t.Option ?? offered.Option;
            var picked = new PickedTarget(t.Name, t.Instance, t.Driver, t.Model, t.Effort, option, pool.Revision);
            var said = new List<string>();
            if (pool.Bounded && t.Effort != "xhigh")
                said.Add(pool.ChoiceReason is not null && !pool.ChoiceReason.StartsWith("Role policy",StringComparison.Ordinal)
                    ? pool.ChoiceReason : offered?.Efforts.Contains("xhigh") == true ? "using the saved effort" : "xhigh is unavailable on this model");
            if (note is not null) said.Add(note);
            said.AddRange(skipped);
            return new(picked, rank, said.Count == 0 ? pool.ChoiceReason ?? "first" : (skipped.Count > 0 ? "fallback: " : "") + string.Join("; ", said), null, order);
        }
        string reason;
        if (order.Count == 0) reason = note ?? (pin is { Require: true } ? $"requires {pin.Name}, which no target of the pool is" : "the pool has no target it may use");
        else if (until is not null && skipped.All(s => s.Contains("out of usage", StringComparison.Ordinal) || s.Contains("the target it leaves", StringComparison.Ordinal)))
            reason = pin is { Require: true } ? $"requires {pin.Name}, out of usage" : "every target it may use is out of usage";
        else reason = skipped.Count == 0 ? pool.WaitReason ?? "No automatically eligible target." : string.Join("; ", skipped);
        return new(null, order.Count, reason, until, order);
    }

    // Use this only to place real work when the ordinary pick found no available target. The
    // caller must reserve the retry in the database before it sends or launches a turn.
    public static PoolPick PickForWork(Pool pool, ModelOffer offer, IReadOnlyList<ModelLimit> limits, string role, Pin? pin,
        DateTimeOffset now, out bool retryEstimate)
    {
        var pick = Pick(pool, offer, limits, role, pin, now);
        retryEstimate = false;
        if (pick.Target is not null || pick.Until is null || !limits.Any(l => l.RetryAt <= now)) return pick;
        var stillLimited = limits.Where(l => l.RetryAt is null || l.RetryAt > now).ToArray();
        var retry = Pick(pool, offer, stillLimited, role, pin, now);
        retryEstimate = retry.Target is not null;
        return retryEstimate ? retry : pick;
    }

    // The live limit on a target, if any: its own model's, or the whole instance's, the later one.
    public static ModelLimit? LimitOn(IReadOnlyList<ModelLimit> limits, string instance, string model, DateTimeOffset now) =>
        limits.Where(l => l.Instance == instance && (l.Model == model || l.Model == "*") && l.Until > now).MaxBy(l => l.Until);

    // A thread's place in its order: the first target on its instance and model, or past the end when none is.
    public static int Rank(IReadOnlyList<PoolTarget> order, string? instance, string? model)
    {
        for (var i = 0; i < order.Count; i++) if (order[i].Instance == instance && order[i].Model == model) return i;
        return order.Count;
    }

    // The pool's target a thread on (instance, model) runs on: the first one listed.
    public static PoolTarget? TargetOf(Pool pool, string? instance, string? model) =>
        pool.Targets.FirstOrDefault(t => t.Instance == instance && t.Model == model);

    // Whether a thread on (instance, model) satisfies a require pin: on a target of that name, or on an instance of that
    // family. A prefer pin, or none, is always satisfied. The same rule as the database's model_pin_admits.
    public static bool Satisfies(Pool pool, Pin? pin, string? instance, string? model)
    {
        if (pin is not { Require: true }) return true;
        if (pool.Targets.Any(t => t.Name == pin.Name)) return pool.Targets.Any(t => t.Name == pin.Name && t.Instance == instance && t.Model == model);
        return pool.Targets.Any(t => t.Instance == instance && t.Family == pin.Name);
    }

    // The pin a bundle of tickets carries (pins in ticket order): their one require pin (two different ones refuse the
    // bundle), else their prefer pin when every prefer pin is the same, else none.
    public static Pin? Bundle(IReadOnlyList<Pin?> pins)
    {
        var requires = pins.OfType<Pin>().Where(p => p.Require).Select(p => p.Text).Distinct().ToArray();
        if (requires.Length > 1) throw new ConnectorRefused("These tickets require different models: give them separate workers.");
        if (requires.Length == 1) return Pin.Parse(requires[0]);
        var prefers = pins.OfType<Pin>().Select(p => p.Text).Distinct().ToArray();
        return prefers.Length == 1 ? Pin.Parse(prefers[0]) : null;
    }

    // Switch model's choices on Agent Team: every target of the pool T3 lists now (pin-only ones too), in pool order. A page
    // draws label (the target's name, T3's model label and its effort, which tells a main and a reserve account apart) and
    // sends target; model is T3's label for the model (its id when T3 gives none), modelId the id.
    public static JsonArray SwitchChoices(Pool pool, ModelOffer offer, IReadOnlyList<ModelLimit> limits, DateTimeOffset now)
    {
        var list = new JsonArray();
        foreach (var t in pool.Targets)
        {
            var offered = offer.Known ? offer.Instance(t.Instance)?.Model(t.Model) : null;
            if (offer.Known && offered is null || offer.Failure is not null) continue;
            var effort = t.Effort ?? offered?.Default ?? "default";
            var label = $"{(pool.Bounded ? offer.Instance(t.Instance)?.Label ?? t.Instance : t.Name)} · {offered?.Label ?? t.Model}{(t.Effort is null ? "" : $" · {t.Effort}")}";
            list.Add(new JsonObject
            {
                ["target"] = t.Name, ["label"] = label, ["model"] = offered?.Label ?? t.Model, ["modelId"] = t.Model, ["provider"] = t.Instance,
                ["effort"] = effort, ["efforts"] = new JsonArray([.. (offered?.Efforts ?? []).Select(e => (JsonNode)e)]),
                ["reserve"] = t.Reserve, ["limitedUntil"] = T3Runtime.Instant(LimitOn(limits, t.Instance, t.Model, now)?.Until),
            });
        }
        return list;
    }

    // A guessed reset: the key's earlier guess in a row (within a day) doubles the wait, at most 4 hours.
    public static (DateTimeOffset Until, int Guesses) Guess(ModelLimit? previous, DateTimeOffset now)
    {
        var guesses = previous is { UntilFrom: "guess" } p && now - p.ObservedAt <= TimeSpan.FromHours(24) ? p.Guesses : 0;
        var wait = TimeSpan.FromTicks(Math.Min(LongestGuess.Ticks, FirstGuess.Ticks * (1L << Math.Clamp(guesses, 0, 10))));
        return (now + wait, Math.Min(guesses + 1, 20));
    }

    // A time shown to a person: hours and minutes in the install's time zone, with the date when it is not today there, and
    // the zone named. Command output and JSON keep UTC.
    public static string Clock(DateTimeOffset at, TimeZoneInfo zone, DateTimeOffset now)
    {
        var local = TimeZoneInfo.ConvertTime(at, zone);
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        var name = zone == TimeZoneInfo.Utc || zone.Id is "UTC" or "Etc/UTC" ? "UTC" : zone.Id;
        return (local.Date == today ? local.ToString("HH:mm", CultureInfo.InvariantCulture) : local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)) + " " + name;
    }
}
