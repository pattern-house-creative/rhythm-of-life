using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Knowledge.Adapters;

namespace Knowledge.Relationships;

// A refusal the page can show as it is: what went wrong and what to do. Stale: the source changed after the page read it,
// so nothing was written (a guest is told that in words of its own; docs/dev/sharing.md, Guest changes).
public class DashboardWriteRefused(string reason) : Exception(reason)
{
    public bool Stale { get; init; }
}
// The change was sent to its source and no answer came back, or one that couldn't be read: it may have been made, and
// nothing recorded it. The owner is told to check the source; a guest's stays pending and listed for the owner.
public sealed class DashboardWriteUnknown(string reason) : DashboardWriteRefused(reason);

// Two-way dashboards. A page asks, through the app, to apply one of its version's declared writes; the database
// checks the declaration and that someone allowed edits for it. A log entry is written by the database itself. A
// write at a source (a Sheet's cells, a Doc's section) is made by the adapter that names that kind (a Writer, see
// docs/dev/adapters.md), after it checks the file hasn't changed since the dashboard read it, and is recorded with
// what it replaced, so Undo can put it back while nobody has changed it since.
public sealed partial class DashboardWriter(RelationshipHost host, DashboardStore store, AdapterRegistry adapters, RhythmConfig? settings = null)
{
    public const int MaxNote = 1000;

    public async Task<string> Write(Guid principal, Guid dashboard, int version, string name, JsonElement change, CancellationToken ct)
    {
        var declared = (await store.Begin(principal, dashboard, version, name, ct)).Normalized();
        if (declared.Kind is "log" or "sheet" or "doc") Clean(change);
        if (declared.Kind == "log") return await store.Log(principal, dashboard, version, name, LogEntry(change), ct);
        // An action on an agent session (docs/dev/agent-sessions.md), or one of Agent Team's own (docs/dev/agent-team.md): no
        // star, no source revision and no Undo; its own ledger (agent_actions, the ticket, dispatch's log, handoff_pickups)
        // is its record, and the answer says how far its outcome is known.
        if (declared.Kind is Connectors.ConnectorHost.SessionKind or Connectors.ConnectorHost.TeamKind)
        {
            if (Writer(declared.Kind) is not Connectors.ConnectorHost sessions) throw new DashboardWriteRefused("Agent sessions are off in this install.");
            // A session action is asked only from the dashboard's newest version: an older page may show controls the
            // newest no longer offers.
            await using (var latest = sessions.Store.Source.CreateCommand("SELECT max(version) FROM dashboard_versions WHERE dashboard_id=@d"))
            {
                latest.Parameters.AddWithValue("d", dashboard);
                if (await latest.ExecuteScalarAsync(ct) is int newest && newest != version)
                    throw new DashboardWriteRefused($"This page is version {version} of the dashboard, and version {newest} is the newest. Reload it, then try again.");
            }
            var readable = await Connectors.ConnectorStatus.Readable(sessions.Store.Source, principal, ct);
            var acted = declared.Kind == Connectors.ConnectorHost.TeamKind
                ? await new Connectors.AgentTeam(sessions.Store.Source, sessions.Runtime) { GrillTool = MemorySettings.GrillOn(settings ?? RhythmConfig.Current) }
                    .Act(principal, dashboard, version, name, declared.Verb!, change, readable, ct)
                : await sessions.Runtime.Act(principal, dashboard, version, name, declared.Verb!, change, readable, ct);
            return new JsonObject
            {
                ["id"] = acted["id"]?.DeepClone(), ["dashboard"] = dashboard.ToString("D"), ["version"] = version, ["name"] = name,
                ["kind"] = declared.Kind, ["summary"] = acted["summary"]?.DeepClone(), ["writtenAt"] = acted["at"]?.DeepClone(), ["undoneAt"] = null,
                ["action"] = acted,
            }.ToJsonString();
        }
        var (writer, outcome) = await AtSource(principal, principal, dashboard, version, declared, change, ct);
        var recorded = await store.Record(principal, dashboard, version, name, outcome.Target, outcome.Summary, outcome.Before, outcome.After, ct);
        // A connector action keeps its history row beside its request (the read-backs then never record it twice).
        if (writer is Connectors.ConnectorHost connectors && Guid.TryParse(outcome.Target["requestId"]?.GetValue<string>(), out var request)
            && JsonNode.Parse(recorded)?["id"]?.GetValue<string>() is { } id && Guid.TryParse(id, out var write))
            await connectors.Store.Written(request, write, ct);
        return recorded;
    }

    // A write at its source (a Sheet's cells, a Doc's section, a connector's action), made by the adapter that names its
    // kind on the star the declaration names, as `reader` reads the map; `by` asked for it. The owner's write is its own
    // reader. A guest's (docs/dev/sharing.md, Guest changes) uses the share maker's reader with personal scopes on, or the household reader for a shared-view share or with scopes off. It is requested
    // by the guest's own login; the share door's functions have checked it first, and record it after.
    public async Task<(IDashboardWriter Writer, WriteOutcome Outcome)> AtSource(Guid reader, Guid by, Guid dashboard, int version,
        DashboardWrite declared, JsonElement change, CancellationToken ct)
    {
        var (writer, request) = await Ready(reader, by, dashboard, version, declared, change, ct);
        return (writer, await writer.Write(request, ct));
    }
    // Everything before the adapter: its writer and the star, nothing sent anywhere. The share door tells a failure here
    // (nothing written) from one in the writer's own call (which may have sent the change).
    public async Task<(IDashboardWriter Writer, WriteRequest Request)> Ready(Guid reader, Guid by, Guid dashboard, int version,
        DashboardWrite declared, JsonElement change, CancellationToken ct)
    {
        var writer = Writer(declared.Kind);
        var (view, _) = await host.Readable(reader, ct);
        var star = view.Records.Where(r => adapters.Shows(r.Key.Provider)).FirstOrDefault(r => r.Key.GraphId == declared.Star)
            ?? throw new DashboardWriteRefused("That file isn't on the map now.");
        return (writer, new(declared, star, change) { Principal = by, Dashboard = dashboard, Version = version });
    }

    // Puts back what a write replaced, while what it wrote is still there; a log entry leaves the log.
    public async Task<string> Undo(Guid principal, Guid write, CancellationToken ct)
    {
        if (await store.Writes(principal, null, write, null, ct) is not { } found || JsonNode.Parse(found) is not JsonObject w)
            throw new DashboardWriteRefused("That change isn't in the history.");
        if (w["undoneAt"] is JsonValue) throw new DashboardWriteRefused("That change was already undone.");
        var kind = (string)w["kind"]!;
        if (kind != "log") await Writer(kind).Undo(new(kind, (JsonObject)w["target"]!, w["before"], w["after"]!) { Principal = principal }, ct);
        return await store.MarkUndone(principal, write, ct);
    }

    IDashboardWriter Writer(string kind) => adapters.Writers.FirstOrDefault(a => a.WriteKinds.Contains(kind))
        ?? throw new DashboardWriteRefused($"No adapter that makes {kind} writes is on in this install.");

    // {date?, metric, value, unit, note?} | {date?, check, note?} | {date?, note}: what a log write takes, the owner's and a
    // guest's alike.
    public static JsonObject LogEntry(JsonElement change)
    {
        Only(change, "date", "metric", "value", "unit", "check", "note");
        var today = RhythmConfig.Current.Today();
        var date = Text(change, "date", 10) is { } given
            ? DateOnly.TryParseExact(given, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d
                : throw new DashboardWriteRefused("date is a day, such as 2026-10-29.")
            : today;
        if (date < today.AddDays(-400) || date > today.AddDays(1)) throw new DashboardWriteRefused("A log date is within the last 400 days.");
        var entry = new JsonObject { ["date"] = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
        var note = Text(change, "note", MaxNote);
        if (change.TryGetProperty("value", out var value))
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number) || !double.IsFinite(number))
                throw new DashboardWriteRefused("value is a number.");
            var metric = Text(change, "metric", 100);
            if (metric is null || !Metric().IsMatch(metric)) throw new DashboardWriteRefused("metric names the number, such as body_weight.");
            var unit = Text(change, "unit", 20);
            if (string.IsNullOrWhiteSpace(unit)) throw new DashboardWriteRefused("unit says what the number counts, such as kg or min.");
            if (change.TryGetProperty("check", out _)) throw new DashboardWriteRefused("An entry is a number or a check-off, not both.");
            entry["metric"] = metric; entry["value"] = number; entry["unit"] = unit.Trim();
        }
        else if (Text(change, "check", 100) is { } check)
        {
            if (!Metric().IsMatch(check)) throw new DashboardWriteRefused("check names what was done, such as stretching.");
            if (change.TryGetProperty("metric", out _) || change.TryGetProperty("unit", out _)) throw new DashboardWriteRefused("A check-off takes no metric or unit.");
            entry["check"] = check;
        }
        else if (string.IsNullOrWhiteSpace(note)) throw new DashboardWriteRefused("An entry is a number (metric, value, unit), a check-off (check) or a note.");
        else if (change.TryGetProperty("metric", out _) || change.TryGetProperty("unit", out _)) throw new DashboardWriteRefused("A number needs a value.");
        if (!string.IsNullOrWhiteSpace(note)) entry["note"] = note.Trim();
        return entry;
    }

    // Shared with Writer adapters: the change carries only these members.
    public static void Only(JsonElement change, params string[] names)
    {
        if (change.ValueKind != JsonValueKind.Object) throw new DashboardWriteRefused("A change is an object.");
        foreach (var p in change.EnumerateObject())
            if (!names.Contains(p.Name)) throw new DashboardWriteRefused($"This write takes {string.Join(", ", names)}; not {p.Name}.");
    }
    // Shared with Writer adapters: one text member, at most `max` characters, no control characters but line breaks and tabs.
    public static string? Text(JsonElement change, string name, int max)
    {
        if (change.ValueKind != JsonValueKind.Object || !change.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.String || Read(v) is not { } text || text.Length > max || !Plain(text))
            throw new DashboardWriteRefused($"{name} is text of at most {max:N0} characters.");
        return text;
    }
    // A JSON string's text, or null when it isn't text at all: JSON can carry half of a character (a lone surrogate such as
    // \ud800), which .NET can't read as a string and the database can't store.
    public static string? Read(JsonElement v)
    {
        try { return v.ValueKind == JsonValueKind.String ? v.GetString() : null; }
        catch (InvalidOperationException) { return null; }
    }
    // Text with no control characters but line breaks and tabs (no NUL, which the database's JSON can't hold), and no half
    // of a character.
    public static bool Plain(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { i++; continue; }
            if (char.IsSurrogate(c) || char.IsControl(c) && c is not ('\n' or '\t' or '\r')) return false;
        }
        return true;
    }
    // Every text in a change, its members' names and values at any depth, checked before anything starts: text that can't
    // be read, stored or sent (a lone surrogate, a NUL, another control character but a tab or a line break) is refused
    // with nothing written, in words about the change alone. The owner's log, Sheet and Doc writes and a guest's alike.
    public static void Clean(JsonElement change)
    {
        const string Refusal = "A change's text has no control characters but tabs and line breaks, and no half of a character.";
        switch (change.ValueKind)
        {
            case JsonValueKind.String:
                if (Read(change) is not { } text || !Plain(text)) throw new DashboardWriteRefused(Refusal);
                break;
            case JsonValueKind.Object:
                foreach (var member in change.EnumerateObject())
                {
                    string name;
                    try { name = member.Name; }
                    catch (InvalidOperationException) { throw new DashboardWriteRefused(Refusal); }
                    if (!Plain(name)) throw new DashboardWriteRefused(Refusal);
                    Clean(member.Value);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in change.EnumerateArray()) Clean(item);
                break;
        }
    }
    [GeneratedRegex("^[a-z0-9_]{1,100}$")] private static partial Regex Metric();
}
