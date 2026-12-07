using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Knowledge.Relationships;
using Npgsql;

namespace Knowledge.Connectors;

// One option of a question T3 holds: its label, T3's description of it (null when it says no more than the label), and
// the value T3's own page answers with when the option has one.
public sealed record QuestionOption(string Label, string? Description, string? Value);

// One question of a request: the id T3's answer names it by, its header and words, its options, and whether it takes
// several choices or an answer in words.
public sealed record QuestionItem(string Id, string? Header, string Text, IReadOnlyList<QuestionOption> Options, bool MultiSelect, bool AllowsText);

// A request T3 holds in an observed thread, as the minute's read found it, and since when (the thread's update time at
// the pass that first saw it).
public sealed record HeldQuestion(Guid Connection, string Thread, string Request, IReadOnlyList<QuestionItem> Items, DateTimeOffset Since);

// Questions under Needs you (docs/dev/agent-team.md#questions-in-a-thread). An agent that needs the owner asks in its own
// thread with its question tool, and T3 holds the question as a pending user-input request. Each minute, the threads T3
// lists with a pending request are asked which questions they hold (t3_pending_request list), and a question seen for
// the first time is read once (read). The result is a snapshot in memory only, replaced every pass and rebuilt from T3
// after a restart: Rhythm keeps no question or answer of its own. An answer from Agent Team is checked against T3 again,
// recorded as an action (verb answer, T3's request id, never the answer's words) before it is sent, sent once with
// respond, and never sent again: a lost answer is settled by reading whether T3 still waits on the question.
public sealed partial class T3Runtime
{
    // Per pass: at most this many waiting threads are asked, the longest waiting first, and this many requests each.
    // Agent Team answers a request of at most MaxItems parts, each with at most MaxOptions options (AnswerOptions), and an
    // answer in words of at most MaxAnswerText characters.
    public const int MaxQuestionThreads = 20, MaxRequests = 4, MaxItems = 4, MaxOptions = 8, AnswerOptions = MaxOptions, MaxAnswerText = 2000;
    const string QuestionTool = "t3_pending_request";
    // A question's id and an option's label or value are sent back to T3 exactly as it gave them, so they are kept whole
    // up to this length; past it the question is answered in T3.
    const int MaxQuestionText = 8000, MaxStoredItems = 20;
    // T3's id of a pending request names its thread and run, escaped again at each level: a delegated session's is
    // about 500 characters, well past what a thread or run id takes (migration 104).
    internal const int MaxRequestId = 1000;
    static string? RequestId(string? text) => text is { Length: > 0 and <= MaxRequestId } && !text.Any(char.IsControl) ? text : null;
    internal const string AnswerInT3 = "Answer it in T3.", AnsweredElsewhere = "This question was already answered, in T3 or from another page. Nothing was sent.",
        Withdrawn = "The agent's turn ended before your answer, so T3 no longer waits for it. Nothing was sent.",
        ThreadGone = "T3 no longer has this session. Nothing was sent.", Unreachable = "T3 can't be reached now. Nothing was sent; try again.",
        OnItsWay = "An answer to this question is already on its way from Agent Team. Nothing was sent twice.",
        LostAnswer = "Rhythm checks within a few minutes and never sends it again.";

    // The requests each observed thread holds, from the last pass that read it. Memory only; never the source of truth.
    readonly ConcurrentDictionary<(Guid Connection, string Thread), IReadOnlyList<HeldQuestion>> held = new();

    int PendingOf(Guid connection, string thread) => waits.TryGetValue((connection, thread), out var w) ? w.Pending ?? 0 : 0;
    static bool Lists(Connection c, string tool) => (c.Settings["tools"] as JsonArray ?? []).Any(t => t?.GetValue<string>() == tool);

    // One pass for one connection, after its listing is recorded: a thread with nothing pending leaves the snapshot without
    // a call, one the listing no longer names leaves when the listing was whole, and each waiting thread (bounded) is asked
    // again. A failed list or read keeps what the thread had (a question's words do not change while it waits); a thread
    // T3 no longer has leaves. A T3 that does not answer (unreachable, or its transport fails) ends the pass for this
    // connection at once, every thread keeping what it had: each call waits at most the client's timeout, and only once.
    async Task ReadQuestions(Connection connection, T3Session session, IReadOnlyList<AgentThread> threads, bool whole, CancellationToken ct)
    {
        var listed = threads.Select(t => t.Thread).ToHashSet(StringComparer.Ordinal);
        foreach (var key in held.Keys.Where(k => k.Connection == connection.Id).ToArray())
            if (listed.Contains(key.Thread) ? PendingOf(connection.Id, key.Thread) == 0 : whole) held.TryRemove(key, out _);
        // A T3 server without the tool: no call, and each pending request shows as one T3 holds.
        if (!Lists(connection, QuestionTool)) { Forget(connection.Id); return; }
        var waiting = threads.Where(t => PendingOf(connection.Id, t.Thread) > 0)
            .OrderBy(t => t.UpdatedAt ?? DateTimeOffset.MaxValue).ThenBy(t => t.Thread, StringComparer.Ordinal).Take(MaxQuestionThreads);
        foreach (var t in waiting)
        {
            var key = (connection.Id, t.Thread);
            try
            {
                var list = await t3.Call(session, QuestionTool, new JsonObject { ["action"] = "list", ["threadId"] = t.Thread }, ct);
                if (!list.TryGetProperty("requestIds", out var ids) || ids.ValueKind != JsonValueKind.Array) throw T3Client.Invalid("t3_pending_request lists requestIds");
                var before = held.GetValueOrDefault(key) ?? [];
                var now = new List<HeldQuestion>();
                foreach (var id in ids.EnumerateArray().Select(i => i.ValueKind == JsonValueKind.String ? RequestId(i.GetString()) : null).OfType<string>().Distinct().Take(MaxRequests))
                {
                    if (before.FirstOrDefault(q => q.Request == id) is { } known) { now.Add(known); continue; }
                    try
                    {
                        var read = await t3.Call(session, QuestionTool, new JsonObject { ["action"] = "read", ["threadId"] = t.Thread, ["requestId"] = id }, ct);
                        if (Items(read) is { } items) now.Add(new(connection.Id, t.Thread, id, items, t.UpdatedAt ?? Now));
                    }
                    // Read again at a later pass; until then it shows as a request T3 holds.
                    catch (RuntimeCallFailed e) when (e.Code != "thread_not_found" && !Silent(e)) { }
                }
                if (now.Count == 0) held.TryRemove(key, out _);
                else held[key] = now;
            }
            catch (RuntimeCallFailed e) when (e.Code == "thread_not_found") { held.TryRemove(key, out _); }
            catch (RuntimeCallFailed e) when (Silent(e)) { return; }
            catch (RuntimeCallFailed) { }
        }
    }

    static bool Silent(RuntimeCallFailed e) => e.Kind is RuntimeCallFailed.Unreachable or RuntimeCallFailed.Transport;

    // The questions T3 holds in this connection's observed threads, as the last pass read them.
    public IReadOnlyList<HeldQuestion> Held(Guid connection) => [.. held.Where(h => h.Key.Connection == connection).SelectMany(h => h.Value)];

    // The threads that wait on a question or a key card now (T3KeyCards.cs): Projects says a person owns the next action of
    // their work, dispatch holds its notices to them, and Agent Team counts them as needing the owner.
    public IReadOnlySet<(Guid Connection, string Thread)> Asking() =>
        held.Where(h => h.Value.Count > 0).Select(h => h.Key).Concat(cards.Where(c => c.Value.Count > 0).Select(c => c.Key)).ToHashSet();

    // One request leaves the snapshot (answered from Agent Team, or T3 says it no longer waits).
    public void Forget(Guid connection, string thread, string request)
    {
        if (!held.TryGetValue((connection, thread), out var list)) return;
        var rest = list.Where(q => q.Request != request).ToArray();
        if (rest.Length == 0) held.TryRemove((connection, thread), out _);
        else held[(connection, thread)] = rest;
    }

    void Forget(Guid connection)
    {
        foreach (var key in held.Keys.Where(k => k.Connection == connection).ToArray()) held.TryRemove(key, out _);
    }

    // The questions of a read ({requestId, questions}), with each text as T3 gave it; null when they can't be read.
    static IReadOnlyList<QuestionItem>? Items(JsonElement read)
    {
        if (!read.TryGetProperty("questions", out var questions) || questions.ValueKind != JsonValueKind.Array) return null;
        static string? Whole(string? text) => text is { Length: > 0 and <= MaxQuestionText } ? text : null;
        var items = new List<QuestionItem>();
        foreach (var q in questions.EnumerateArray().Take(MaxStoredItems))
        {
            if (Whole(T3Client.Text(q, "id")) is not { } id || Whole(T3Client.Text(q, "question")) is not { } text) return null;
            var options = new List<QuestionOption>();
            if (q.TryGetProperty("options", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var o in list.EnumerateArray().Take(MaxStoredItems))
                {
                    if (Whole(T3Client.Text(o, "label")) is not { } label) return null;
                    var description = Whole(T3Client.Text(o, "description"));
                    options.Add(new(label, description is null || description.Trim() == label.Trim() ? null : description, Whole(T3Client.Text(o, "value"))));
                }
            items.Add(new(id, Whole(T3Client.Text(q, "header")), text, options,
                q.TryGetProperty("multiSelect", out var multi) && multi.ValueKind == JsonValueKind.True,
                !(q.TryGetProperty("allowCustomAnswer", out var custom) && custom.ValueKind == JsonValueKind.False)));
        }
        return items.Count == 0 ? null : items;
    }

    // Why a question can't be answered from Agent Team now, or null: the feed's reason and the write's refusal alike. The
    // connection may answer (the server lists the tool, the sign-in and the connection allow actions), T3 is usable, the
    // view is fresh, the session is still there, and the request has 1 to 4 parts, each with 1 to 8 options or taking an
    // answer in words.
    // Unlike the controls, no claim on the session's work and no earlier action on it stops an answer: a question is the
    // person's to answer whoever holds the session.
    public string? AnswerReason(Connection c, AgentThread? thread, HeldQuestion? question)
    {
        if (Capabilities(c)["answer"] is { } answer && answer["supported"]?.GetValue<bool>() != true)
            return answer["reason"]?.GetValue<string>() ?? AnswerInT3;
        if (c.HealthState is not ("ok" or "unchecked")) return $"T3 can't be used now ({c.HealthState}). {c.HealthReason}".Trim();
        if (Stale(c, Now)) return "Rhythm's view of T3 is out of date; answers wait for a fresh observation.";
        if (thread is null || thread.GoneAt is not null) return "T3 no longer lists this session.";
        if (thread.Archived) return "This session is archived in T3.";
        // T3 refuses an answer to a session above the sign-in's level.
        if (AboveSignIn(c, thread.RuntimeMode)) return FullAccessSession;
        return question is null ? null : Shape(question.Request, question.Items);
    }

    static string? Shape(string request, IReadOnlyList<QuestionItem> items)
    {
        if (request.Length > MaxRequestId || items.Count == 0) return AnswerInT3;
        if (items.Count > MaxItems) return $"It asks {items.Count} questions at once: answer them in T3.";
        foreach (var item in items)
        {
            if (item.Options.Count > AnswerOptions) return "It offers more choices than this page shows: answer it in T3.";
            if (item.Options.Count == 0 && !item.AllowsText) return AnswerInT3;
        }
        return null;
    }

    // One part's answer as the page sends it: {choice: <index>}, {choices: [<index>, ...]} or {text: "<words>"}.
    sealed record PartAnswer(int? Choice, IReadOnlyList<int>? Choices, string? Text);

    // The answers a write gives, in the shape alone (answers, one per part in order, or choice for a question of one part);
    // checked against the request's parts once T3 has said what it holds now.
    static IReadOnlyList<PartAnswer> Parts(JsonElement change)
    {
        var hasChoice = change.TryGetProperty("choice", out var c);
        var hasAnswers = change.TryGetProperty("answers", out var a);
        // A client that sends an untyped argument as its JSON text sends the list so: read it as the list it holds.
        if (hasAnswers && a.ValueKind == JsonValueKind.String && a.GetString() is { Length: <= 64_000 } text && text.TrimStart().StartsWith('['))
            try { using var parsed = JsonDocument.Parse(text); a = parsed.RootElement.Clone(); }
            catch (JsonException) { }
        if (hasChoice == hasAnswers) throw new DashboardWriteRefused("Give answers, one answer for each of the question's parts in order (choice is enough for a question of one part).");
        if (hasChoice)
            return [c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var n) && n is >= 0 and < AnswerOptions ? new PartAnswer(n, null, null)
                : throw new DashboardWriteRefused($"choice is the chosen option's place in the question's list, 0 to {AnswerOptions - 1}.")];
        if (a.ValueKind != JsonValueKind.Array || a.GetArrayLength() is 0 or > MaxItems)
            throw new DashboardWriteRefused("answers gives one answer for each of the question's parts, in order.");
        var parts = new List<PartAnswer>();
        var k = 0;
        foreach (var part in a.EnumerateArray())
        {
            k++;
            if (part.ValueKind != JsonValueKind.Object || part.EnumerateObject().Count() != 1)
                throw new DashboardWriteRefused($"Part {k} is one of {{choice}}, {{choices}} or {{text}}.");
            var only = part.EnumerateObject().First();
            parts.Add(only.Name switch
            {
                "choice" => only.Value.ValueKind == JsonValueKind.Number && only.Value.TryGetInt32(out var i) && i is >= 0 and < AnswerOptions ? new(i, null, null)
                    : throw new DashboardWriteRefused($"Part {k} takes one of its choices (choice)."),
                "choices" => only.Value.ValueKind == JsonValueKind.Array && only.Value.GetArrayLength() is >= 1 and <= AnswerOptions
                    && only.Value.EnumerateArray().All(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out var v) && v is >= 0 and < AnswerOptions)
                    && only.Value.EnumerateArray().Select(x => x.GetInt32()).Distinct().Count() == only.Value.GetArrayLength()
                    ? new(null, [.. only.Value.EnumerateArray().Select(x => x.GetInt32())], null)
                    : throw new DashboardWriteRefused($"Part {k} takes one or more of its choices (choices)."),
                "text" => only.Value.ValueKind == JsonValueKind.String && only.Value.GetString() is { } words
                    ? words.Length > MaxAnswerText ? throw new DashboardWriteRefused("An answer in words is at most 2,000 characters.")
                    : words.Trim().Length == 0 || words.Any(ch => char.IsControl(ch) && ch is not '\n') ? throw new DashboardWriteRefused($"Part {k} is one line or more of words, with no control characters.")
                    : new(null, null, words)
                    : throw new DashboardWriteRefused($"Part {k} is one line or more of words, with no control characters."),
                _ => throw new DashboardWriteRefused($"Part {k} is one of {{choice}}, {{choices}} or {{text}}."),
            });
        }
        return parts;
    }

    // T3's answers object: each part's id to an option's value (its label when it has none), a list of those for
    // several choices (a Claude thread joins them with ", ", a Codex thread takes each), or the words as they are.
    static JsonObject T3Answers(IReadOnlyList<QuestionItem> items, IReadOnlyList<PartAnswer> parts)
    {
        if (parts.Count != items.Count) throw new DashboardWriteRefused($"answers gives one answer for each of the question's {items.Count} parts, in order.");
        var answers = new JsonObject();
        for (var i = 0; i < items.Count; i++)
        {
            var (item, part, k) = (items[i], parts[i], i + 1);
            string Option(int at) => item.Options.ElementAtOrDefault(at) is { } o ? o.Value ?? o.Label
                : throw new DashboardWriteRefused($"Part {k} has {item.Options.Count} choices: choose one of them.");
            answers[item.Id] = part switch
            {
                { Choice: { } one } when item.MultiSelect => throw new DashboardWriteRefused($"Part {k} takes one or more of its choices (choices)."),
                { Choice: { } one } => Option(one),
                { Choices: { } many } when !item.MultiSelect => throw new DashboardWriteRefused($"Part {k} takes one of its choices (choice)."),
                { Choices: { } many } => new JsonArray([.. many.Select(c => (JsonNode)Option(c))]),
                { Text: { } words } when !item.AllowsText => throw new DashboardWriteRefused($"Part {k} takes no answer in words: choose one of its options."),
                { Text: { } words } => words,
                _ => throw new DashboardWriteRefused($"Part {k} is one of {{choice}}, {{choices}} or {{text}}."),
            };
        }
        return answers;
    }

    // An answer's fingerprint: the parts as given, each answer in words replaced by its own SHA-256, so the same answer
    // again is the same action and no words are kept (as for a message).
    static string Fingerprint(string thread, string question, JsonElement change, IReadOnlyList<PartAnswer> parts) =>
        change.TryGetProperty("choice", out _)
            ? Hash(JsonSerializer.Serialize(new { verb = "answer", target = thread, question, choice = parts[0].Choice }))
            : Hash(JsonSerializer.Serialize(new { verb = "answer", target = thread, question, answers = parts.Select(p => new { p.Choice, p.Choices,
                Text = p.Text is null ? null : Hash(p.Text) }) }));

    // How T3 says a request is settled, by its code or its exact words (T3 v0.1.11's read and respond): "answered" (it
    // was answered), "withdrawn" (the request itself no longer waits: cancelled, expired, or missing from a thread that
    // exists), "thread_gone"; else null, and the question stays. Any other refusal, such as a provider session T3 can't
    // find, leaves the request pending.
    static string? Settled(RuntimeCallFailed e)
    {
        if (e.Code == "thread_not_found") return "thread_gone";
        var said = e.Said ?? "";
        if (AnsweredWords().IsMatch(said)) return "answered";
        if (WithdrawnWords().IsMatch(said)) return "withdrawn";
        return null;
    }

    [GeneratedRegex(@"^(The user-input request was already answered|Runtime request .+ is resolved)\.$")] private static partial Regex AnsweredWords();
    [GeneratedRegex(@"^(The user-input request is no longer pending \((cancelled|expired)\)|The pending user-input request was not found|Runtime request .+ (was not found|is (cancelled|expired)))\.$")]
    private static partial Regex WithdrawnWords();

    static string SettledWords(string code) => code switch { "answered" => AnsweredElsewhere, "withdrawn" => Withdrawn, _ => ThreadGone };

    // A person's answer to one request T3 holds, asked from Agent Team ({connection, thread, question, request} with answers,
    // one per part in order, or choice for a request of one part): checked against the connection, the mapping and the
    // snapshot, read again from T3, recorded (never its words), then sent once. The same request id again answers from its
    // record and sends nothing; a second live answer to one question is refused.
    public async Task<JsonObject> AnswerFor(Guid principal, Guid dashboard, int version, string name, JsonElement change, IReadOnlySet<string>? readable,
        CancellationToken ct)
    {
        DashboardWriter.Only(change, "connection", "thread", "question", "choice", "answers", "request");
        var connection = Guid.TryParse(DashboardWriter.Text(change, "connection", 36), out var cid) ? await store.Connection(cid, ct) : null;
        if (connection is null || !Is(connection) || !connection.Live || readable is not null && !readable.Contains(connection.Subject))
            throw new DashboardWriteRefused("That T3 connection isn't here.");
        var named = DashboardWriter.Text(change, "thread", 400) ?? throw new DashboardWriteRefused("thread names the session.");
        var thread = await agents.Thread(connection.Id, named, ct);
        if (thread is null || !(connection.Settings["projects"]?[thread.Project]?["collection"] is JsonValue))
            throw new DashboardWriteRefused("That session isn't one Rhythm observes in a mapped T3 project.");
        var question = DashboardWriter.Text(change, "question", MaxQuestionText) is { Length: > 0 } q ? q
            : throw new DashboardWriteRefused("question is the id of the request T3 holds, as the feed gives it.");
        if (RequestId(question) is null) throw new DashboardWriteRefused(AnswerInT3);
        var parts = Parts(change);
        var request = Request(change);
        var fingerprint = Fingerprint(thread.Thread, question, change, parts);
        if (await agents.Action(request, ct) is { } existing)
        {
            if (existing.Connection != connection.Id || existing.Verb != "answer" || existing.Target != thread.Thread || existing.Question != question
                || existing.Fingerprint != fingerprint || existing.Principal != principal)
                throw new DashboardWriteRefused("That request id belongs to another action.");
            // The same answer again (a second click, or the page after a restart): from its record. A question is never
            // answered twice, so nothing is sent again, whatever its outcome.
            return Answered(existing, thread);
        }
        var known = held.GetValueOrDefault((connection.Id, thread.Thread))?.FirstOrDefault(h => h.Request == question);
        if (AnswerReason(connection, thread, known) is { } reason) throw new DashboardWriteRefused(reason);
        // The parts against the request as the page read it, before T3 is asked again.
        if (known is not null) T3Answers(known.Items, parts);

        // T3 again: the question as it holds it now. Nothing is recorded or sent when it no longer waits.
        T3Session session;
        try { session = await Session(connection, ct); }
        catch (ConnectorRefused) { throw new DashboardWriteRefused(Unreachable); }
        IReadOnlyList<QuestionItem> items;
        try
        {
            items = Items(await t3.Call(session, QuestionTool, new JsonObject { ["action"] = "read", ["threadId"] = thread.Thread, ["requestId"] = question }, ct))
                ?? throw new DashboardWriteRefused(AnswerInT3);
        }
        catch (RuntimeCallFailed e)
        {
            if (Settled(e) is { } settled)
            {
                if (settled == "thread_gone") held.TryRemove((connection.Id, thread.Thread), out _);
                else Forget(connection.Id, thread.Thread, question);
                throw new DashboardWriteRefused(SettledWords(settled));
            }
            throw new DashboardWriteRefused(e.Kind switch
            {
                RuntimeCallFailed.Unreachable or RuntimeCallFailed.Transport or RuntimeCallFailed.Invalid => Unreachable,
                RuntimeCallFailed.Unauthorized or RuntimeCallFailed.Denied => $"{e.Message} Nothing was sent.",
                _ => $"Not answered: {e.Said ?? e.Message}",
            });
        }
        if (Shape(question, items) is { } shape) throw new DashboardWriteRefused(shape);
        var answers = T3Answers(items, parts);

        var action = new AgentAction(request, connection.Id, "answer", thread.Thread, null, null, fingerprint, null, SignIn(connection), dashboard, version, name,
            principal, AgentAction.Requested, null, null, null, 0, Now, null, null, null, null, question);
        try
        {
            if (!await agents.Begin(action, ct)) return Answered((await agents.Action(request, ct))!, thread);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation && e.ConstraintName == "agent_actions_answer_once")
        {
            throw new DashboardWriteRefused(OnItsWay);
        }
        var said = new StrongBox<string?>();
        var outcome = Answered(await Send(connection, (await agents.Action(request, ct))!, null, null, ct, answers: answers, said: said), thread);
        // A refusal in T3's own words goes to the page that asked, in this answer only: the record keeps T3's code.
        if (said.Value is { } words && (string?)outcome["state"] is AgentAction.Refused or AgentAction.Failed) outcome["reason"] = $"Not answered: {words}";
        return outcome;
    }

    // An answer's outcome in the words the page shows: the thread's title only, never the question or the option.
    static JsonObject Answered(AgentAction a, AgentThread thread) =>
        Answer(a, a.State == AgentAction.Confirmed ? $"Answer sent · {thread.Title ?? "the session"} carries on" : Label("answer", thread, null));

}
