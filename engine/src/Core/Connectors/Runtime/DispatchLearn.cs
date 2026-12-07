using System.Text.Json.Nodes;

namespace Knowledge.Connectors;

// A goal as Projects shows it (docs/dev/goals.md, Projects; migrations 134, 135 and 137): each of its done-lines with where
// it stands by the fresh checker's newest second look, and its Learn question. The engine judges nothing here either: a
// done-line is met when that look found nothing against it, or the owner marked its card completed (a done-line only a person
// can test, or a lead's dispute the owner sided with); not met when the look found it unmet and nobody disputed it, or the
// owner answered its card Didn't work; the owner's while its card waits under Needs you; and unchecked before any second
// look is done (a goal approved before the checker, or one closed by hand before it).
public sealed partial class DispatchStore
{
    // Lines: [{line, text, state: met | unmet | yours | unchecked}]; Learn: goal_learn_state (null for a goal whose project
    // has no charter and that has no answer).
    public sealed record GoalPage(JsonArray Lines, JsonObject? Learn);

    public async Task<IReadOnlyDictionary<Guid, GoalPage>> GoalPages(IReadOnlyCollection<Guid> goals, CancellationToken ct)
    {
        var found = new Dictionary<Guid, GoalPage>();
        if (goals.Count == 0) return found;
        await using var db = await source.OpenConnectionAsync(ct);
        foreach (var row in (await Rows(db, """
            SELECT m.id AS goal,work_done_lines(m.content) AS lines,
              (SELECT l.state FROM work_goal_looks l WHERE l.id=work_goal_look_now(m.id,2::smallint)) AS look,
              coalesce((SELECT jsonb_agg(jsonb_build_object('line',f.done_line,'kind',f.kind,'disputed',f.disputed_at IS NOT NULL,'answer',r.answer))
                FROM work_goal_findings f LEFT JOIN work_receipts r ON r.id=f.card
                WHERE f.look=work_goal_look_now(m.id,2::smallint) AND f.kind IN ('unmet','person') AND f.done_line IS NOT NULL),'[]'::jsonb) AS found,
              goal_learn_state(m.id) AS learn
            FROM memories m WHERE m.id=ANY(@g)
            """, ct, ("g", goals.ToArray()))).OfType<JsonObject>())
        {
            var look = (string?)row["look"];
            var findings = row["found"]!.AsArray();
            var lines = new JsonArray();
            var n = 0;
            foreach (var text in row["lines"]!.AsArray())
            {
                n++;
                lines.Add(new JsonObject { ["line"] = n, ["text"] = (string?)text, ["state"] = LineState(look, findings, n) });
            }
            found[(Guid)row["goal"]!] = new(lines, row["learn"] as JsonObject is { } learn ? (JsonObject)learn.DeepClone() : null);
        }
        return found;
    }

    // Where done-line `line` stands by the newest second look (its state, and its unmet and person findings with their
    // cards' answers: A Mark completed, B Didn't work).
    public static string LineState(string? look, JsonArray findings, int line)
    {
        if (look != "done") return "unchecked";
        var state = "met";
        foreach (var f in findings.OfType<JsonObject>().Where(f => (int?)f["line"] == line))
        {
            var answer = (string?)f["answer"];
            var disputed = (bool?)f["disputed"] == true;
            var said = (string?)f["kind"] == "unmet" && !disputed ? "unmet"
                : answer == "A" ? "met" : answer == "B" ? "unmet" : "yours";
            if (said == "unmet") return "unmet";
            if (said == "yours") state = "yours";
        }
        return state;
    }
}
