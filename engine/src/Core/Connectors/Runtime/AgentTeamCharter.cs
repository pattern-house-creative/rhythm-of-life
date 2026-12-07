using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Relationships;

namespace Knowledge.Connectors;

// A project's protected charter on Agent Team and Projects (migration 132; Charters.cs; docs/dev/agent-team.md, A
// charter's suggestions and changes). The feed's charters: the suggestions an AI client's change of a charter became,
// waiting for a person, and the changes of a charter that landed (a marked login's, another person's) not yet seen, under
// Needs you. The taps, on Needs you's answer write or Projects' charter write: apply a suggestion (its stored words,
// exactly) or let it go; undo a change (the version before) or mark it seen; put back an earlier version from the
// charter's page. Only a person on the app taps them: the database refuses an AI client's login whatever the page sends.
public sealed partial class AgentTeam
{
    // A person's Needs you lists the suggestions that person may apply (migration 133: any login that reads a charter may
    // suggest, and only one who may change it applies it); the charter's page on Projects shows the one waiting to every
    // reader, with Apply for those who may. An AI client reading the feed still sees each, without its words.
    async Task<JsonObject> Charters(Guid principal, CancellationToken ct)
    {
        var charters = new Knowledge.Charters(source);
        var person = await charters.IsPerson(principal, ct);
        var waiting = await charters.Waiting(principal, person, ct);
        return new JsonObject
        {
            ["suggestions"] = person ? new JsonArray([.. waiting.Where(s => (bool)s!["mayApply"]!).Select(s => (JsonNode?)s!.DeepClone())]) : waiting,
            ["notices"] = await charters.Notices(principal, person, ct),
        };
    }

    // {suggestion, choice: apply | dismiss}, {notice, choice: undo | seen}, or {memory, to, revision}: put the charter back
    // to version `to` while it is still at the revision the page read.
    async Task<JsonObject> Charter(Guid principal, string verb, JsonElement change, CancellationToken ct)
    {
        var charters = new Knowledge.Charters(source);
        if (change.ValueKind != JsonValueKind.Object) throw new DashboardWriteRefused("A change is an object.");
        if (!await charters.IsPerson(principal, ct))
            throw new DashboardWriteRefused("A charter's suggestion is applied, and its changes undone, by a person on the app, never by an AI client.");
        var app = new MemoryCall("app");
        try
        {
            if (change.TryGetProperty("suggestion", out _))
            {
                DashboardWriter.Only(change, "suggestion", "choice");
                var id = Id(change, "suggestion", "the suggestion");
                switch (DashboardWriter.Text(change, "choice", 10))
                {
                    case "apply":
                        var applied = await charters.Apply(principal, id, app.Channel, null, ct);
                        var fill = applied.GetProperty("kind").GetString() == "fill";
                        // The standing rules for agents (migration 145) have no project: every agent's next claim carries them.
                        var said = applied.GetProperty("project") is { ValueKind: JsonValueKind.Object } project
                            ? fill ? $"Applied: that memory is the {project.GetProperty("slug").GetString()} charter now. The charter's page has Put back."
                                : $"Applied: the {project.GetProperty("slug").GetString()} charter holds the suggested words now, word for word. The charter's page has Put back."
                            : fill ? "Applied: those words are the standing rules for agents now, and every agent's next claim carries them."
                                : "Applied: the standing rules for agents hold the suggested words now, word for word, and every agent's next claim carries them.";
                        return Done(verb, "confirmed", said,
                            new JsonObject { ["suggestion"] = id.ToString("D"), ["memory"] = applied.GetProperty("id").GetString(),
                                ["revision"] = applied.GetProperty("revision").GetInt32() });
                    case "dismiss":
                        var dismissed = await charters.Dismiss(principal, id, app.Channel, null, ct);
                        return Done(verb, dismissed.TryGetProperty("unchanged", out _) ? "unchanged" : "confirmed",
                            dismissed.TryGetProperty("unchanged", out _) ? "That suggestion was decided already." : "Let go: the charter is as it was.",
                            new JsonObject { ["suggestion"] = id.ToString("D") });
                    default: throw new DashboardWriteRefused("choice is apply or dismiss.");
                }
            }
            if (change.TryGetProperty("notice", out var n))
            {
                DashboardWriter.Only(change, "notice", "choice");
                var notice = n.ValueKind == JsonValueKind.Number && n.TryGetInt64(out var k) && k >= 1 ? k
                    : throw new DashboardWriteRefused("notice is the notice's number, as the feed gives it.");
                switch (DashboardWriter.Text(change, "choice", 10))
                {
                    case "seen":
                        await charters.Seen(principal, notice, app.Channel, ct);
                        return Done(verb, "confirmed", "Seen.", new JsonObject { ["notice"] = notice });
                    case "undo":
                        var (memory, revision) = await charters.Notice(principal, notice, ct) ?? throw new DashboardWriteRefused("That change isn't here.");
                        var undone = await charters.PutBack(principal, memory, null, revision, app, ct);
                        await charters.Seen(principal, notice, app.Channel, ct);
                        return Done(verb, "confirmed", $"Undone: the charter is back to the version before (revision {undone.To ?? revision - 1}).",
                            new JsonObject { ["notice"] = notice, ["memory"] = memory.ToString("D"), ["revision"] = undone.Revision });
                    default: throw new DashboardWriteRefused("choice is undo or seen.");
                }
            }
            DashboardWriter.Only(change, "memory", "to", "revision");
            var charter = Id(change, "memory", "the charter");
            var to = change.TryGetProperty("to", out var t) && t.ValueKind == JsonValueKind.Number && t.TryGetInt32(out var v) && v >= 1 ? v
                : throw new DashboardWriteRefused("to is the revision to put back.");
            var back = await charters.PutBack(principal, charter, to, Revision(change, "charter"), app, ct);
            return Done(verb, back.Unchanged ? "unchanged" : "confirmed",
                back.Unchanged ? "The charter holds those words already." : $"Put back: the charter holds revision {to}'s words again, as a new version.",
                new JsonObject { ["memory"] = charter.ToString("D"), ["revision"] = back.Revision });
        }
        catch (MemoryRefused e) { throw new DashboardWriteRefused(e.Code == "unknown" ? "That charter or suggestion isn't one you can see." : e.Message); }
    }
}
