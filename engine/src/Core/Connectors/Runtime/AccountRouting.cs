using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Knowledge.Connectors;

// Account membership is independent of model selection. Materialize a role-specific Pool so every
// existing capacity, retry, move and return decision can use the same ModelPool picker.
public static class AccountRouting
{
    public static JsonObject DefaultRow() => new() { ["source"] = "default", ["mode"] = "auto" };

    public static JsonObject Row(Pool pool, Guid? project, string role)
    {
        if (role == "orchestrator") return pool.Routing?["orchestrator"] as JsonObject ?? DefaultRow();
        var rules = pool.ProjectRules?[project?.ToString("D") ?? ""];
        return rules?[role + "Route"] as JsonObject ?? ((string?)rules?[role] is { } pin
            ? new JsonObject { ["source"]="legacy",["mode"]="auto",["legacyPin"]=pin } : DefaultRow());
    }

    public static string TargetName(string instance, string model) =>
        "r-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(instance + "\n" + model)))[..32];

    public static bool Configured(PoolTarget target, ModelOffer offer, JsonObject? selection)
    {
        if (selection is null || (string?)selection["instanceId"] != target.Instance || (string?)selection["model"] != target.Model) return false;
        if (target.Effort is null) return true;
        var model = offer.Instance(target.Instance)?.Model(target.Model);
        var option = target.Option ?? model?.Option;
        if (selection["options"] is not JsonArray options) return false;
        var selected = options.OfType<JsonObject>().FirstOrDefault(o => (string?)o["id"] == option);
        var effective = selected is null ? model?.Named(option ?? "")?.Default : (string?)selected["value"];
        return effective == target.Effort;
    }

    static JsonArray Members(JsonObject routing, JsonObject row)
    {
        var source = (string?)row["source"] ?? "";
        if (source.StartsWith("account:", StringComparison.Ordinal))
            return new JsonArray(new JsonObject { ["instance"] = source[8..] });
        var name = source == "default" ? (string?)routing["defaultPool"] : source.StartsWith("pool:", StringComparison.Ordinal) ? source[5..] : null;
        return name is not null && routing["pools"]?[name] is JsonArray members ? members : [];
    }

    public static Pool Scope(Pool all, ModelOffer offer, Guid? project, string role, Pin? ticket = null, JsonObject? choice = null)
    {
        if (all.Routing is not { } routing || role == "personal") return all;
        var row = Row(all, project, role);
        var mode = (string?)row["mode"];
        var source = (string?)row["source"];
        var fixedModel = (string?)row["model"];
        var result = all with { Auto = all.Auto && source == "default" && mode == "auto", Bounded = true, FixedEffort = mode == "fixed" && row["effort"] is not null, Orchestrator = null, ReserveInstances = [],
            PreferredModel = mode == "prefer" ? fixedModel : null, WaitReason = $"No available {mode} model in {source} for the {role}.", Targets = [] };
        if (project is Guid id && (bool?)all.ForeignRules?[id.ToString("D")]?[role] == true)
            return result with { WaitReason = $"This project's {role} account settings belong to another T3 connection. Check the project mapping and its saved settings." };
        if (!offer.Known) return result with { WaitReason = "Waiting for the connected T3 account and model catalog." };
        if (row["legacyPin"] is JsonValue legacy)
        {
            var pin = Pin.Parse((string?)legacy, bare: true);
            if (pin is null || ModelPool.Resolve(all.Targets, pin.Name) is null)
                return result with { WaitReason = "The saved pin needs an account selection." };
            var ordered = ModelPool.Order(all, pin).Order;
            return Narrow(result with { Targets = [.. ordered.Select(t => t with { PinOnly = false })], FixedEffort = pin.Require && ordered.Count == 1 && ordered[0].Effort is not null }, all, ticket);
        }
        if (mode is not ("auto" or "fixed" or "prefer")) return result;
        var targets = new List<PoolTarget>();
        var automatic = new HashSet<string>(StringComparer.Ordinal);
        var members = Members(routing, row);
        if (members.Count == 0) return result with { WaitReason = $"Select an account for the {role} in its account settings or add one to its pool." };
        foreach (var member in members.OfType<JsonObject>())
        {
            var account = (string?)member["instance"];
            if (account is null || offer.Instance(account) is not { } instance) continue;
            var usual = (string?)member["model"] ?? all.Targets.FirstOrDefault(t => t.Instance == account && !t.PinOnly)?.Model ?? instance.Models.FirstOrDefault()?.Id;
            foreach (var model in instance.Models.OrderByDescending(m => m.Id == usual))
            {
                if (mode == "fixed" && model.Id != fixedModel) continue;
                var named = all.Targets.FirstOrDefault(t => t.Instance == account && t.Model == model.Id);
                var effort = mode != "auto" && model.Id == fixedModel ? (string?)row["effort"] : null;
                effort ??= model.Id == usual ? (string?)member["effort"] : null;
                var option = mode != "auto" && model.Id == fixedModel ? (string?)row["option"] : null;
                option ??= model.Id == usual ? (string?)member["option"] : null;
                option ??= model.Option;
                var descriptor = option is null ? null : model.Named(option);
                if (mode == "auto" || model.Id != fixedModel)
                    effort ??= descriptor?.Values.Contains("xhigh") == true ? "xhigh" : descriptor?.Default;
                if (effort is not null && descriptor?.Values.Contains(effort) != true) continue;
                var name = named?.Name ?? TargetName(account, model.Id);
                if (model.Id == usual || model.Id == fixedModel || name == ticket?.Name || ticket?.Name == ModelPool.Family(instance.Driver)
                    || account == (string?)choice?["instance"] && model.Id == (string?)choice?["model"]) automatic.Add(name);
                targets.Add(new(name, account, instance.Driver, model.Id, effort, option,
                    Reserve: (bool?)member["reserve"] == true));
            }
        }
        // Reserve is the outermost priority. Within a tier a preferred model comes first, then
        // each account's usual model, in the saved account order.
        var orderedTargets = targets.OrderBy(t => t.Reserve).ThenByDescending(t => mode == "prefer" && t.Model == fixedModel).ToList();
        if (all.LegacySettings && source == "default" && mode == "auto" && choice is null)
        {
            // A legacy account can have several ordinary targets interleaved with other accounts.
            // Preserve that order and its explicit options while the migrated Default is in force.
            var previous = ModelPool.Order(all,null).Order;
            var retained = previous.Where(old => targets.Any(t => t.Instance == old.Instance && t.Model == old.Model)).ToArray();
            var oldPairs = retained.Select(t => (t.Instance,t.Model)).ToHashSet();
            orderedTargets = [.. retained, .. orderedTargets.Where(t => !oldPairs.Contains((t.Instance,t.Model)))];
            foreach (var old in retained) automatic.Add(old.Name);
        }
        var scoped = Narrow(result with { Targets = orderedTargets, AutomaticTargets = automatic,
            ChoiceReason = "Role policy · account order and usual model" }, all, ticket);
        if (choice is not null && mode != "fixed")
        {
            var index = scoped.Targets.ToList().FindIndex(t => t.Instance == (string?)choice["instance"] && t.Model == (string?)choice["model"]);
            if (index >= 0)
            {
                var selected = scoped.Targets[index];
                foreach (var equivalent in scoped.Targets.Where(t => t.Model == selected.Model)) automatic.Add(equivalent.Name);
                var offered = offer.Instance(selected.Instance)!.Model(selected.Model)!;
                var descriptor = selected.Option is null ? null : offered.Named(selected.Option);
                var effort = scoped.FixedEffort ? selected.Effort : (string?)choice["effort"]
                    ?? (descriptor?.Values.Contains("xhigh") == true ? "xhigh" : descriptor?.Default);
                if (effort is null || descriptor?.Values.Contains(effort) == true)
                {
                    var reordered = scoped.Targets.Select(t => t == selected ? selected with { Effort = effort } : t)
                        .OrderBy(t => t.Reserve).ThenByDescending(t => mode == "prefer" && t.Model == fixedModel)
                        .ThenByDescending(t => t.Model == selected.Model);
                    scoped = scoped with { Targets = reordered.ToArray(), ChoiceReason = (string?)choice["reason"] };
                }
            }
        }
        return scoped;
    }

    static Pool Narrow(Pool scoped, Pool original, Pin? pin)
    {
        if (pin is null) return scoped;
        var named = original.Targets.FirstOrDefault(t => t.Name == pin.Name) ?? scoped.Targets.FirstOrDefault(t => t.Name == pin.Name);
        bool Matches(PoolTarget t) => named is null ? t.Family == pin.Name : t.Instance == named.Instance && t.Model == named.Model;
        if (!scoped.Targets.Any(Matches))
            return scoped with { Targets = [], WaitReason = $"Ticket pin {pin.Bare} conflicts with the role's allowed accounts or model. Change the pin or the role." };
        if (pin.Effort is not null && scoped.FixedEffort && !scoped.Targets.Any(t => Matches(t) && t.Effort == pin.Effort))
            return scoped with { Targets = [], WaitReason = "The ticket effort conflicts with the fixed role effort." };
        var ordered = scoped.Targets.Where(t => !pin.Require || Matches(t)).OrderBy(t => t.Reserve).ThenByDescending(Matches)
            .Select(t => Matches(t) && pin.Effort is not null && (!scoped.FixedEffort || pin.Effort == t.Effort) ? t with { Effort = pin.Effort } : t);
        return scoped with { Targets = ordered.ToArray(), FixedEffort = scoped.FixedEffort || pin.Require && pin.Effort is not null };
    }

    public static PickedTarget Choose(Pool all, ModelOffer offer, Guid project, string role, Pin? pin, JsonObject choice,
        IReadOnlyList<ModelLimit> limits, DateTimeOffset now)
    {
        var row = Row(all, project, role);
        if (all.Routing is null || (string?)row["mode"] == "fixed" || row["legacyPin"] is not null)
            throw new ConnectorRefused("This role does not allow an Auto choice.");
        if (choice.Any(p => p.Key is not ("instance" or "model" or "effort" or "reason"))
            || choice.Any(p => p.Value is not JsonValue v || !v.TryGetValue<string>(out _))
            || (string?)choice["reason"] is not { Length: > 0 and <= 300 } reason || string.IsNullOrWhiteSpace(reason) || reason.Any(char.IsControl))
            throw new ConnectorRefused("Supply instance, model and a one-line chooser reason (up to 300 characters), with optional effort.");
        var scoped = Scope(all, offer, project, role, pin, choice);
        var picked = ModelPool.Pick(scoped, offer, limits, role, null, now);
        if (picked.Target is not { } selected || selected.Instance != (string?)choice["instance"] || selected.Model != (string?)choice["model"]
            || choice["effort"] is not null && selected.Effort != (string?)choice["effort"])
            throw new ConnectorRefused($"That selection is unavailable under this role's accounts, model, effort and capacity order. {picked.Reason}");
        return selected;
    }

    public static void ValidateRow(JsonObject row, JsonObject routing, ModelOffer offer, JsonObject? previous = null)
    {
        if (JsonNode.DeepEquals(row, previous)) return; // an unchanged unavailable choice remains restrictive
        if (row.Any(p => p.Key is not ("source" or "mode" or "model" or "effort" or "option") || p.Value is not JsonValue v || !v.TryGetValue<string>(out _)))
            throw new ConnectorRefused("A role has an account source, mode, and optionally model and effort.");
        var source = (string?)row["source"];
        var mode = (string?)row["mode"];
        if (source is null || !(source == "default" || source.StartsWith("pool:") && routing["pools"]?[source[5..]] is JsonArray
            || source.StartsWith("account:") && offer.Instance(source[8..]) is not null))
            throw new ConnectorRefused("Choose the Default pool, a named pool or a connected account.");
        if (mode == "auto" && row["model"] is null && row["effort"] is null && row["option"] is null) return;
        var model = (string?)row["model"];
        var effort = (string?)row["effort"];
        if (mode is not ("fixed" or "prefer") || model is null || !Members(routing, row).OfType<JsonObject>()
            .Any(m => offer.Instance((string)m["instance"]!)?.Model(model) is { } o && ((string?)row["option"] is { } option ? o.Named(option) is { Boolean:false } field && (effort is null || field.Values.Contains(effort)) : effort is null || o.Efforts.Contains(effort))))
            throw new ConnectorRefused("Choose a model and effort offered by an account in this role.");
    }

    public static void Validate(JsonObject config, ModelOffer offer, JsonObject? previous)
    {
        if (config.Any(p => p.Key is not ("defaultPool" or "pools" or "orchestrator")) || config["pools"] is not JsonObject pools
            || config["defaultPool"] is not JsonValue v || !v.TryGetValue<string>(out var name) || !pools.ContainsKey(name)
            || config["orchestrator"] is not JsonObject row) throw new ConnectorRefused("Name the defaultPool, pools and orchestrator role.");
        foreach (var (key, list) in pools)
        {
            if (key.Length is 0 or > 80 || key != key.Trim() || key.Any(char.IsControl) || list is not JsonArray members)
                throw new ConnectorRefused("Each named pool lists its ordered accounts.");
            var ids = new HashSet<string>();
            foreach (var item in members)
            {
                if (item is not JsonObject m || m.Any(p => p.Key is not ("instance" or "model" or "effort" or "reserve" or "option"))
                    || m["instance"] is not JsonValue id || !id.TryGetValue<string>(out var instance) || !ids.Add(instance)
                    || m["reserve"] is not null && !(m["reserve"] is JsonValue reserve && reserve.TryGetValue<bool>(out _)))
                    throw new ConnectorRefused("A pool lists each account once, with a usual model, effort and reserve flag.");
                if (previous?["pools"]?[key] is JsonArray old && old.Any(p => JsonNode.DeepEquals(p,m))) continue;
                if (offer.Instance(instance) is not { } account || m["model"] is not JsonValue mv || !mv.TryGetValue<string>(out var model)
                    || account.Model(model) is not { } offered || m["option"] is not null && !(m["option"] is JsonValue opt && opt.TryGetValue<string>(out var option) && offered.Named(option) is { Boolean:false })
                    || m["effort"] is not null && !(m["effort"] is JsonValue ev && ev.TryGetValue<string>(out var effort)
                        && offered.Named((string?)m["option"] ?? offered.Option ?? "")?.Values.Contains(effort) == true))
                    throw new ConnectorRefused("Choose a connected account and one of its offered models and efforts.");
            }
        }
        ValidateRow(row, config, offer, previous?["orchestrator"] as JsonObject);
    }
}
