using System.Text.Json.Nodes;

namespace Knowledge.Tests;

// The answer schemas a client holds across an engine update (contracts/README.md 2.1, Answers across an update). A client
// checks each structuredContent against the outputSchema it loaded from tools/list when its session started (Claude Code
// does, through the MCP SDK's Client.callTool), and keeps that schema until the session restarts: Rhythm's /mcp is
// stateless, so it cannot tell a running session that the tools changed. So a newer engine's answer must still fit every
// schema an older engine listed. Misfits says where it might not: an answer the newer schema allows that the older one
// refuses (a type that got wider, null included; a member the older one required that the newer one may leave out; a
// format the newer one no longer promises; a variant that fits none of the older one's). A member only the newer schema
// names, required or not, fits: the listed schemas are open. Open lists the keywords that would close or bound one.
public static class AnswerSchemas
{
    // What the engine's listed answer schemas are made of (MemoryTools.OutputSchema): nothing that closes an object
    // (additionalProperties, unevaluatedProperties), bounds a list or a text (maxItems, maxLength) or fixes a word (enum,
    // const), so an answer that gains a member, an item or a word still fits a schema loaded before. Misfits reads these
    // and no other, and refuses a schema with another, so it never passes a constraint it did not compare.
    public static readonly IReadOnlySet<string> Keywords = new HashSet<string>(["type", "format", "properties", "required", "items", "anyOf", "$ref"]);
    static readonly HashSet<string> Annotations = ["default", "description", "title", "$schema", "$comment", "$defs"];

    // Each keyword of an answer schema outside Keywords and the annotations, by where it is.
    public static IReadOnlyList<string> Closed(JsonNode schema)
    {
        var found = new List<string>();
        void Walk(JsonNode? node, string at)
        {
            if (node is JsonValue no && no.GetValueKind() == System.Text.Json.JsonValueKind.False) found.Add($"{(at.Length > 0 ? at : "/")}: false");
            if (node is not JsonObject s) return;
            foreach (var (key, value) in s)
            {
                if (!Keywords.Contains(key) && !Annotations.Contains(key)) found.Add($"{(at.Length > 0 ? at : "/")}: {key}");
                switch (key)
                {
                    case "properties":
                        foreach (var (name, member) in value as JsonObject ?? []) Walk(member, $"{at}/{name}");
                        break;
                    case "items": Walk(value, $"{at}/items"); break;
                    case "anyOf":
                        var i = 0;
                        foreach (var branch in value as JsonArray ?? []) Walk(branch, $"{at}/anyOf/{i++}");
                        break;
                }
            }
        }
        Walk(schema, "");
        return found;
    }

    // Why an answer valid under newer might be refused by a client holding older: empty when every one fits. Each line
    // names where (a JSON pointer into the answer) and what.
    public static IReadOnlyList<string> Misfits(JsonObject newer, JsonObject older) =>
        Fit([new(newer, newer)], [new(older, older)], "");

    // A schema and the document its "#/..." references point into.
    readonly record struct View(JsonObject Schema, JsonObject Root);

    static IReadOnlyList<string> Fit(List<View> newer, List<View> older, string at)
    {
        var problems = new List<string>();
        var olders = Alternatives(older);
        foreach (var variant in Alternatives(newer))
        {
            List<string>? closest = null;
            foreach (var old in olders)
            {
                var misfit = Flat(variant, old, at);
                if (misfit.Count == 0) { closest = null; break; }
                if (closest is null || misfit.Count < closest.Count) closest = misfit;
            }
            if (closest is null) continue;
            problems.AddRange(olders.Count == 1 ? closest
                : closest.Select(p => $"{p} (and the newer variant fits none of the older schema's {olders.Count} variants)"));
        }
        return problems;
    }

    // One variant of each side: a conjunction of schemas with no anyOf left at this level.
    static List<string> Flat(List<View> newer, List<View> older, string at)
    {
        var here = at.Length > 0 ? at : "/";
        var problems = new List<string>();
        var types = Types(newer);
        var took = Types(older);
        if (took is not null)
        {
            if (types is null) problems.Add($"{here}: may be any type; the older schema takes only {string.Join(" or ", took)}");
            else if (types.Where(t => !took.Contains(t) && !(t == "integer" && took.Contains("number"))).ToArray() is { Length: > 0 } wider)
                problems.Add($"{here}: may be {string.Join(" or ", wider)}; the older schema takes only {string.Join(" or ", took)}");
        }
        var promised = newer.SelectMany(v => v.Schema["format"] is { } f ? [(string)f!] : Array.Empty<string>()).ToHashSet();
        foreach (var format in older.SelectMany(v => v.Schema["format"] is { } f ? [(string)f!] : Array.Empty<string>()).Distinct())
            if (!promised.Contains(format)) problems.Add($"{here}: the older schema checks format {format}, which the newer one does not promise");
        if (types is null || types.Contains("object"))
        {
            var required = newer.SelectMany(v => Required(v.Schema)).ToHashSet();
            foreach (var name in older.SelectMany(v => Required(v.Schema)).Distinct())
                if (!required.Contains(name)) problems.Add($"{here}: {name} may be left out; the older schema requires it");
            var members = Members(newer);
            foreach (var (name, was) in Members(older))
            {
                // A member the newer schema neither names nor requires is one its answer does not carry (each listed schema
                // is made from the record that writes the answer).
                if (!members.TryGetValue(name, out var now) && !required.Contains(name)) continue;
                problems.AddRange(Fit(now ?? [], was, $"{at}/{name}"));
            }
        }
        if (types is null || types.Contains("array"))
        {
            var was = older.SelectMany(v => Items(v)).ToList();
            if (was.Count > 0) problems.AddRange(Fit([.. newer.SelectMany(v => Items(v))], was, $"{at}/items"));
        }
        return problems;
    }

    // The variants of a conjunction: its $refs followed, and each anyOf spread into one conjunction per branch.
    static List<List<View>> Alternatives(List<View> conjunction)
    {
        var variants = new List<List<View>> { new() };
        foreach (var view in conjunction.SelectMany(Expand))
        {
            Check(view.Schema);
            var own = new View(Without(view.Schema, "anyOf"), view.Root);
            if (view.Schema["anyOf"] is not JsonArray branches) { foreach (var v in variants) v.Add(own); continue; }
            variants = [.. variants.SelectMany(v => branches.SelectMany(b => Alternatives([.. v, own, new(Schema(b), view.Root)])))];
        }
        return variants;
    }

    // A schema with its $ref's target beside it: in draft 2020-12 a $ref holds together with its siblings.
    static IEnumerable<View> Expand(View view)
    {
        if (view.Schema["$ref"] is not { } reference) { yield return view; yield break; }
        var pointer = (string)reference!;
        if (!pointer.StartsWith("#/", StringComparison.Ordinal)) throw new InvalidOperationException($"$ref {pointer} is not into its own schema");
        JsonNode? target = view.Root;
        foreach (var part in pointer[2..].Split('/')) target = target?[part.Replace("~1", "/").Replace("~0", "~")];
        if (target is null) throw new InvalidOperationException($"$ref {pointer} does not resolve");
        yield return new(Without(view.Schema, "$ref"), view.Root);
        foreach (var v in Expand(new(Schema(target), view.Root))) yield return v;
    }

    static void Check(JsonObject schema)
    {
        if (schema.Select(p => p.Key).FirstOrDefault(k => !Keywords.Contains(k) && !Annotations.Contains(k)) is { } other)
            throw new InvalidOperationException($"an answer schema uses {other}, which Misfits does not compare (AnswerSchemas.Keywords)");
    }

    static JsonObject Without(JsonObject schema, string key) =>
        new(schema.Where(p => p.Key != key).Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())));

    // The types a conjunction allows, or null for any.
    static HashSet<string>? Types(List<View> conjunction)
    {
        HashSet<string>? allowed = null;
        foreach (var view in conjunction)
        {
            if (view.Schema["type"] is not { } type) continue;
            var these = (type is JsonArray list ? list.Select(t => (string)t!) : [(string)type!]).ToHashSet();
            if (these.Contains("number")) these.Add("integer");
            allowed = allowed is null ? these : [.. allowed.Where(these.Contains)];
        }
        return allowed;
    }

    static IEnumerable<string> Required(JsonObject schema) => (schema["required"] as JsonArray ?? []).Select(r => (string)r!);

    static Dictionary<string, List<View>> Members(List<View> conjunction)
    {
        var members = new Dictionary<string, List<View>>(StringComparer.Ordinal);
        foreach (var view in conjunction)
            foreach (var (name, member) in view.Schema["properties"] as JsonObject ?? [])
                (members.TryGetValue(name, out var list) ? list : members[name] = []).Add(new(Schema(member), view.Root));
        return members;
    }

    static IEnumerable<View> Items(View view) => view.Schema["items"] is { } items ? [new(Schema(items), view.Root)] : [];

    // A schema as an object: true (any value, as the SDK lists an untyped member) is the empty schema.
    static JsonObject Schema(JsonNode? node) => node switch
    {
        JsonObject schema => schema,
        JsonValue any when any.GetValueKind() == System.Text.Json.JsonValueKind.True => [],
        _ => throw new InvalidOperationException($"an answer schema is {node?.ToJsonString() ?? "null"}, which Misfits does not compare"),
    };
}
