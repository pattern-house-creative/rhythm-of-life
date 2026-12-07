using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Relationships;

namespace Knowledge.Connectors;

// Agent Team's supervision switches (docs/dev/agent-team.md, The orchestrator's view; docs/dev/dispatch.md, Proactive
// supervision): the Orchestrator panel always shows the orchestrator's periodic reviews and automatic archive of finished
// managed sessions where dispatch is set up, both off included, each with its switch, and the review interval and the
// archive grace. The page's dispatch write changes them, told apart from a pause or resume by its change (Agent Team
// declares all 12 writes a page may), through the settings the command `rhythm dispatch supervision` reads and writes
// (DispatchStore.SetSupervision, under the same rules: the ranges, at least one day of grace for all sessions, untold review
// requests closed when reviews go off), from a person's app login where page settings allow it (dispatch_page_allowed); an
// agent's login is refused. One exact session's archive stays a command: the page says it is on for one session.
public sealed partial class AgentTeam
{
    // The supervision row of dispatch's summary, built afresh (never a node of another array or object): the settings as
    // SupervisionStatus reads them, without the one session's thread id, and whether this reader may change them here.
    internal async Task<JsonObject> SupervisionRow(Guid principal, Guid connection, CancellationToken ct)
    {
        var store = new DispatchStore(source);
        var s = await store.SupervisionStatus(connection, ct);
        var reason = await store.PageAllowed(principal, connection, ct);
        return new JsonObject
        {
            ["enabled"] = (bool)s["enabled"]!, ["minutes"] = (int)s["minutes"]!, ["archive"] = (bool)s["archive"]!,
            ["archiveOne"] = s["archiveOnly"] is not null, ["grace"] = (int)s["grace"]!,
            ["next"] = s["next"]?.DeepClone(), ["sent"] = s["sent"]?.DeepClone(), ["reviewed"] = s["reviewed"]?.DeepClone(),
            ["finding"] = s["finding"]?.DeepClone(), ["pending"] = (bool)s["pending"]!,
            ["editable"] = new JsonObject { ["ok"] = reason is null, ["reason"] = reason },
        };
    }

    // The members of the dispatch write's change that make it a change of supervision.
    static readonly string[] SupervisionMembers = ["review", "minutes", "archive", "graceMinutes"];
    static bool Supervising(JsonElement change) => change.ValueKind == JsonValueKind.Object && SupervisionMembers.Any(m => change.TryGetProperty(m, out _));

    // The switches, from the Orchestrator panel ({connection?, review?, minutes?, archive?, graceMinutes?}): review and archive
    // true or false (archive true is every managed session, as --archive all), minutes the review interval and graceMinutes
    // the archive grace, each a whole number of minutes as the command takes them. Each value is the one wanted, not a
    // toggle, so a stale page sets what it shows; a change that changes nothing writes nothing.
    async Task<JsonObject> Supervision(Guid principal, JsonElement change, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        DashboardWriter.Only(change, ["connection", .. SupervisionMembers]);
        var k = await Settings(change, readable, ct);
        var store = new DispatchStore(source);
        if (await store.PageAllowed(principal, k.Connection, ct) is { } reason) throw new DashboardWriteRefused(reason);
        bool? Switch(string name) => !change.TryGetProperty(name, out var v) ? null : v.ValueKind switch
        {
            JsonValueKind.True => true, JsonValueKind.False => false,
            _ => throw new DashboardWriteRefused($"{name} is true or false."),
        };
        int? Minutes(string name, int least, int most, string words) => !change.TryGetProperty(name, out var v) ? null
            : v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n >= least && n <= most ? n : throw new DashboardWriteRefused(words);
        var review = Switch("review");
        var archive = Switch("archive");
        var minutes = Minutes("minutes", DispatchStore.ReviewMinutesLeast, DispatchStore.ReviewMinutesMost,
            "Reviews run every 10 minutes to 7 days: minutes is a whole number from 10 to 10080.");
        var grace = Minutes("graceMinutes", DispatchStore.GraceMinutesLeast, DispatchStore.GraceMinutesMost,
            "The archive grace is a whole number of minutes from 1 to 525600 (a year).");
        if (review is null && archive is null && minutes is null && grace is null) throw new DashboardWriteRefused("Change review, minutes, archive or graceMinutes.");
        var before = await SupervisionRow(principal, k.Connection, ct);
        var same = (review is null || review == (bool)before["enabled"]!) && (minutes is null || minutes == (int)before["minutes"]!)
            && (archive is null || archive == (bool)before["archive"]! && !(archive == true && (bool)before["archiveOne"]!))
            && (grace is null || grace == (int)before["grace"]!);
        var more = new JsonObject { ["connection"] = k.Connection.ToString("D") };
        if (same)
        {
            more["supervision"] = before;
            return Done("dispatch", "unchanged", "Supervision is set that way already.", more);
        }
        try { await store.SetSupervision(principal, k.Connection, review, minutes, archive switch { null => null, true => "all", false => "off" }, grace, ct); }
        catch (ConnectorRefused e) { throw new DashboardWriteRefused(e.Message); }
        var after = await SupervisionRow(principal, k.Connection, ct);
        more["supervision"] = after;
        return Done("dispatch", "confirmed", Said(before, after), more);
    }

    // What the write changed, in the page's words.
    static string Said(JsonObject before, JsonObject after)
    {
        var said = new List<string>();
        var (on, every) = ((bool)after["enabled"]!, Span((int)after["minutes"]!));
        if (on != (bool)before["enabled"]!) said.Add(on ? $"Reviews on, every {every}." : "Reviews off. Review requests not yet sent were closed.");
        else if ((int)after["minutes"]! != (int)before["minutes"]!) said.Add($"Reviews every {every}.");
        var (archive, wait) = ((bool)after["archive"]!, Span((int)after["grace"]!));
        if (archive != (bool)before["archive"]! || (bool)after["archiveOne"]! != (bool)before["archiveOne"]!)
            said.Add(archive ? $"Automatic archive on for finished managed sessions, after {wait}." : "Automatic archive off.");
        else if ((int)after["grace"]! != (int)before["grace"]!) said.Add($"Automatic archive waits {wait}.");
        return said.Count > 0 ? string.Join(" ", said) : "Supervision saved.";
    }

    // A whole number of minutes in words: days, else hours, else minutes.
    internal static string Span(int minutes) => minutes % 1440 == 0 ? Units(minutes / 1440, "day") : minutes % 60 == 0 ? Units(minutes / 60, "hour") : Units(minutes, "minute");
    static string Units(int n, string unit) => $"{n} {unit}{(n == 1 ? "" : "s")}";

    // The timeline's "Supervision settings changed" (dispatch_log event supervision_settings): who changed them (the person
    // on Agent Team, by name; the operator's command on the engine's host) and what they are now, from the event's detail.
    internal static (string Who, string Text) SupervisionChanged(string? detail, string? role, string? person)
    {
        var d = detail is null ? null : JsonNode.Parse(detail) as JsonObject;
        var text = "Supervision settings changed" + (role == "system" ? " on the engine's host" : "");
        if (d?["review"] is JsonValue review && d["archive"] is JsonValue archive && d["minutes"] is JsonValue minutes && d["grace"] is JsonValue grace)
            text += " · " + ((bool)review ? $"reviews on, every {Span((int)minutes)}" : "reviews off") + " · "
                + (!(bool)archive ? "automatic archive off" : d["only"] is JsonValue ? $"automatic archive on for one session, after {Span((int)grace)}"
                    : $"automatic archive on, after {Span((int)grace)}");
        return (role == "app" ? PersonNamed(person) : "Rhythm", text);
    }
}
