using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Knowledge.Relationships;
using Npgsql;
using NpgsqlTypes;

namespace Knowledge.Connectors;

// Agent Team (docs/dev/agent-team.md): the drill-down page's own feed and writes, beside the sessions feed and the session
// writes (agent-sessions.md). The feed gathers what needs a person (the questions T3 holds in observed threads, checks a
// person must run, Ready items without a Good to go), the hand-offs to pick up with their hand-off pickup state, dispatch's
// summary, the work Outside T3 (claims no T3 session holds, the lanes outside dispatch, and agent-activity lines), each
// project's pipeline, latest delivery, leads, conflicts and rules, the model pool with its usage limits, and one
// timeline. The writes: answer (a question, sent back to the thread that asked; or a check, recorded and waking the
// item's lead), dispatch (pause or resume dispatch on a T3), handoff (continue a hand-off in a personal T3 session, copy
// it for another app, or mark it done), pool (save the model pool), limit (mark a model out of usage, or clear it) and
// rules (a project's ship rule and lead pin) (AgentTeamSettings.cs), Projects' close (a ticket in Review the owner
// closes, AgentTeamClose.cs), status (a person sets a ticket's status by hand, or deletes it, AgentTeamStatus.cs), note
// (a few lines on a ticket, its lead told, AgentTeamNote.cs), grill (a T3 session on a ticket no agent works,
// AgentTeamGrill.cs), package (Package these on the Releases view: a release ticket for a target's waiting tickets,
// AgentTeamPackage.cs); dispatch also takes the supervision switches (the orchestrator's reviews and automatic archive,
// AgentTeamSupervision.cs). Each write checks the revision or question the page read, so a stale page is refused (grill
// checks the ticket as it is now; a switch sends the value wanted, never a toggle); the page's own Allow edits gates them
// all, and page settings the pool, the rules and supervision.
// Only what the reader reads is shown or written: the visibility rules are the scopes'.
public sealed partial class AgentTeam(NpgsqlDataSource source, T3Runtime runtime, TimeProvider? clock = null)
{
    public static readonly string[] Verbs = ["answer", "dispatch", "handoff", "pool", "limit", "rules", "close", "status", "note", "grill", "charter", "package"];
    public const string Handoffs = "agent-handoffs";
    public static readonly TimeSpan PickupFor = TimeSpan.FromHours(24);
    public const int MaxHandoffs = 40, MaxTimeline = 120, MaxText = 6000;
    readonly TimeProvider time = clock ?? TimeProvider.System;
    DateTimeOffset Now => time.GetUtcNow();

    // A memory the reader sees now: of a subject it reads, not trashed, held, marked wrong or ended.
    const string Visible = """
        (@all OR m.subject_id=ANY(@subjects)) AND m.hold IS NULL AND m.status<>'deprecated' AND (m.valid_until IS NULL OR m.valid_until>now())
          AND NOT EXISTS(SELECT 1 FROM memory_trash t WHERE t.memory_id=m.id)
        """;

    // A claim on the ticket m held by a session Agent Team launched: a confirmed launch for it started a thread T3 still
    // lists. That session is in T3, on the sky with its own controls, so its claim is never shown as outside T3 (Outside,
    // OutsideLanes).
    const string LaunchedInT3 = """
        EXISTS(SELECT 1 FROM agent_actions a JOIN agent_threads t ON t.connection_id=a.connection_id AND t.thread_id=a.receipt->>'threadId'
          WHERE a.verb='launch' AND a.state='confirmed' AND a.work_id=m.id AND t.gone_at IS NULL)
        """;

    // The T3 threads a claim c names by its label (docs/dev/agent-team.md, Outside T3), for the reader (@all, @subjects): a
    // label that is no dispatch label (T3 dispatch/...) and no work hook's (Outside/...), "<session> - <agent>" split at its
    // last " - " as Who splits it, names each thread on a T3 connection the reader reads and still connected, that T3 still
    // lists (not gone) and has not archived, whose title is the session part, both without "|" and ":" (the shared
    // instructions take them out of the label), each run of spaces one space and trimmed, in the case T3 keeps it; unless
    // its agent part and the thread's provider say two agents. That is said only when both can be told: the agent part's
    // family and the family of the thread's driver (T3's kept offer, else the saved pool, names the driver of its
    // provider), each by the model pool's textual rule (model_family), are claude and codex, one each. Exactly one such
    // thread is the claim's, and that session is in T3 (ClaimedInT3); two or more can't be told apart, and none is named.
    // The sessions feed puts the claim's ticket on that thread (AgentStore.Claimed), so one rule says both.
    internal const string ClaimThreads = """
        SELECT t.connection_id,t.thread_id FROM agent_threads t JOIN connector_connections k ON k.id=t.connection_id
          CROSS JOIN LATERAL (SELECT regexp_match(c.label,'^(.+) - (.*)$') AS part) l
          LEFT JOIN dispatch_settings s ON s.connection_id=t.connection_id
          CROSS JOIN LATERAL (SELECT model_family(coalesce(
              (SELECT p->>'driverKind' FROM jsonb_array_elements(CASE WHEN s.model_offer->>'connection'=s.connection_id::text
                AND jsonb_typeof(s.model_offer->'offer'->'providers')='array' THEN s.model_offer->'offer'->'providers' ELSE '[]' END) p
                WHERE p->>'providerInstanceId'=t.provider LIMIT 1),
              (SELECT x->>'driver' FROM jsonb_array_elements(CASE WHEN jsonb_typeof(s.model_pool->'targets')='array' THEN s.model_pool->'targets' ELSE '[]' END) x
                WHERE x->>'instance'=t.provider AND x->>'driver' IS NOT NULL LIMIT 1))) AS family,
            model_family(lower(regexp_replace(l.part[2],'^\s+|\s+$','','g'))) AS agent) f
        WHERE c.label NOT LIKE 'T3 dispatch/%' AND c.label NOT LIKE 'Outside/%'
          AND k.origin='runtime' AND k.connector='t3' AND k.disconnected_at IS NULL AND (@all OR k.subject_id=ANY(@subjects))
          AND t.gone_at IS NULL AND NOT t.archived
          AND nullif(regexp_replace(regexp_replace(translate(t.title,'|:',''),'\s+',' ','g'),'^ | $','','g'),'')
            =regexp_replace(regexp_replace(translate(l.part[1],'|:',''),'\s+',' ','g'),'^ | $','','g')
          AND NOT coalesce(f.agent IN ('claude','codex') AND f.family IN ('claude','codex') AND f.agent<>f.family,false)
        """;

    // A claim c that names exactly one live T3 thread (ClaimThreads): that session's, in T3.
    internal const string ClaimedInT3 = $"(SELECT count(*) FROM ({ClaimThreads}) named)=1";

    // A live claim outside T3 (Outside, and the Outside T3 line of rhythm dispatch status, which counts these): a claim c on
    // the work item m, not run out, no dispatched claim, on no ticket a session Agent Team launched holds while T3 lists
    // its thread (LaunchedInT3), and naming no one live T3 thread by its label (ClaimedInT3); of a work item the reader
    // sees now (Visible). A work hook's label is always outside: it names no thread.
    internal const string OutsideClaim = $"""
        c.expires_at>now() AND c.label NOT LIKE 'T3 dispatch/%' AND {Visible} AND NOT {LaunchedInT3} AND NOT {ClaimedInT3}
        """;

    // ---- the feed ----

    public async Task<JsonObject> Feed(Guid principal, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        var now = Now;
        var payload = new JsonObject { ["kind"] = "team", ["status"] = "ok", ["asOf"] = T3Runtime.Instant(now) };
        var dispatch = new DispatchStore(source);
        var summary = await dispatch.Summary(ct);
        var k = (string?)summary["connection"] is { } shown ? await dispatch.Settings(Guid.Parse(shown), ct) : null;
        summary["pause"] = new JsonObject
        {
            ["ok"] = k is not null && k.Mode != DispatchSettings.Off,
            ["reason"] = k is null || k.Mode == DispatchSettings.Off ? Off : null,
        };
        if (k is not null && await new ConnectorStore(source).Connection(k.Connection, ct) is { } supervised
            && (readable is null || readable.Contains(supervised.Subject)))
        {
            // Always, both off included: the Orchestrator panel's switches (AgentTeamSupervision.cs). SupervisionRow builds the row
            // afresh: the status row is still a child of the array DispatchStore.Rows parsed, and a node takes one parent.
            summary["supervision"] = await SupervisionRow(principal, k.Connection, ct);
            var hygiene = await dispatch.HygieneHistory(k.Connection, ct);
            if (hygiene.Count > 0) summary["hygiene"] = hygiene;
        }
        payload["dispatch"] = summary;
        // Where Good to go is given: the Projects board's own approval log, opened as its star.
        payload["board"] = k?.Board is { } board ? new JsonObject { ["id"] = board.ToString("D"), ["graphId"] = $"{CatalogStars.Provider}:dashboard:{board:D}" } : null;
        // Agent Team's views installed here, for the View row each one draws.
        payload["views"] = await Views(source, readable, ct);
        payload["decisions"] = await Decisions(principal, readable, ct);
        payload["questions"] = await Questions(principal, readable, ct);
        payload["cards"] = await Cards(principal, readable, ct);
        payload["charters"] = await Charters(principal, ct);
        payload["learn"] = await Learning(readable, ct);
        payload["ready"] = await Ready(readable, ct);
        var handoffs = await HandoffList(readable, now, ct);
        payload["handoffs"] = handoffs;
        payload["personal"] = await Personal(readable, ct);
        payload["outside"] = await Outside(readable, ct);
        payload["outsideStopped"] = await OutsideStopped(readable, ct);
        payload["outsideLanes"] = await OutsideLanes(readable, ct);
        payload["leadership"] = await Leadership(readable, ct);
        payload["models"] = await Models(principal, k, readable, ct);
        var activity = await Activity(readable, ct);
        payload["activity"] = activity;
        var (projects, doneThisWeek) = await Projects(readable, ct);
        // A project dispatch works now that isn't shown on Projects is here too, by its slug, so its view has its rules.
        foreach (var slug in payload["leadership"]!.AsArray().Select(l => (string)l!["project"]!).Except(projects.Select(p => (string)p!["slug"]!)).ToArray())
            projects.Add(new JsonObject { ["slug"] = slug, ["name"] = slug, ["pipeline"] = new JsonObject(), ["delivery"] = null });
        await AddRules(projects, principal, readable, ct);
        payload["projects"] = projects;
        payload["doneThisWeek"] = doneThisWeek;
        payload["timeline"] = await Timeline(readable, handoffs, activity, ct);
        return payload;
    }

    // Agent Team's views (docs/dev/agent-team.md, The View row), in the row's fixed order: each its id (what its page knows
    // itself by), the starter template whose receipts name its dashboard (starter.<template>.<version>.<dashboard>, written
    // when the starter installs the view) and its name in the row. A later view is one more line here and its template.
    public static readonly (string View, string Template, string Label)[] TeamViews = [("sky", "agents", "Sky"), ("tower", "tower", "Tower"), ("planets", "planets", "Planets")];

    // Each view installed: the dashboard its newest receipt names, while that dashboard is here and the reader reads it (not
    // a test fixture), with its title now. {view, label, id, graphId, title}, a view the starter never installed left out.
    internal static async Task<JsonArray> Views(NpgsqlDataSource source, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("""
            SELECT DISTINCT ON (r.template) r.template,d.id,v.title FROM
              (SELECT split_part(key,'.',2) AS template,split_part(key,'.',3) AS version,split_part(key,'.',4) AS dashboard
                 FROM install_settings WHERE key LIKE 'starter.%') r
              JOIN dashboards d ON d.id::text=r.dashboard AND NOT d.test AND (@all OR d.subject_id=ANY(@subjects))
              CROSS JOIN LATERAL (SELECT title FROM dashboard_versions WHERE dashboard_id=d.id ORDER BY version DESC LIMIT 1) v
            WHERE r.template=ANY(@templates) AND r.version ~ '^[0-9]{1,6}$'
            ORDER BY r.template,r.version::int DESC,d.updated_at DESC
            """);
        cmd.Parameters.AddWithValue("all", readable is null);
        cmd.Parameters.AddWithValue("subjects", (readable ?? new HashSet<string>()).ToArray());
        cmd.Parameters.AddWithValue("templates", TeamViews.Select(v => v.Template).ToArray());
        var found = new Dictionary<string, (Guid Id, string Title)>();
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) found[r.GetString(0)] = (r.GetGuid(1), r.GetString(2));
        var list = new JsonArray();
        foreach (var (view, template, label) in TeamViews)
            if (found.TryGetValue(template, out var d))
                list.Add(new JsonObject { ["view"] = view, ["label"] = label, ["id"] = d.Id.ToString("D"),
                    ["graphId"] = $"{CatalogStars.Provider}:dashboard:{d.Id:D}", ["title"] = d.Title });
        return list;
    }

    NpgsqlCommand Command(string sql, IReadOnlySet<string>? readable)
    {
        var cmd = source.CreateCommand(sql);
        cmd.Parameters.AddWithValue("all", readable is null);
        cmd.Parameters.AddWithValue("subjects", (readable ?? new HashSet<string>()).ToArray());
        return cmd;
    }

    // The same, on a connection inside a transaction.
    static NpgsqlCommand Command(string sql, IReadOnlySet<string>? readable, NpgsqlConnection c, NpgsqlTransaction tx)
    {
        var cmd = new NpgsqlCommand(sql, c, tx);
        cmd.Parameters.AddWithValue("all", readable is null);
        cmd.Parameters.AddWithValue("subjects", (readable ?? new HashSet<string>()).ToArray());
        return cmd;
    }

    static string FirstLine(string text, int max = 160)
    {
        var line = text.Split('\n', 2)[0].Trim();
        return line.Length <= max ? line : line[..(max - 1)] + "…";
    }

    static string Star(string subject, Guid id) => MemoryStars.Key(subject, id).GraphId;

    // The checks a person must run on work items the reader reads (work_receipts, kind check, unanswered): an agent's, one
    // carried from an accepted-work request, the engine's ship check of a lane that waits for the owner to merge and
    // deploy, and the person's check of outside work. Each in a person action's shape: Mark completed answers A
    // (Completed), Didn't work answers B (migration 109 takes nothing else). Who may answer is work_answer_check's rule
    // (migration 110): an app login; with memory scopes off any check (the household's shared login speaks for no person,
    // so a check that names one is the household's), with them on a household check or one naming the login's own person.
    // whoAnswers says, in Rhythm's words, who can when this reader can't.
    async Task<JsonArray> Decisions(Guid principal, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        var found = new JsonArray();
        await using var actions = Command($"""
            SELECT m.id,m.subject_id,m.revision,w.state,p.slug,m.content,q.id,q.detail::text,
              a.role='app' AND a.enabled AND (NOT scopes_on() OR q.for_person='household' OR a.person_id IS NOT DISTINCT FROM q.for_person) AS can_answer,q.source,
              a.role='app' AND a.enabled AS app,q.for_person
            FROM work_receipts q JOIN memories m ON m.id=q.ticket JOIN memory_work w ON w.memory_id=q.ticket
            LEFT JOIN memory_projects p ON p.id=m.project_id JOIN principals a ON a.id=@principal
            WHERE {Visible} AND w.state IN ('ready','active','review') AND q.kind='check' AND q.answer IS NULL
              AND NOT EXISTS(SELECT 1 FROM work_receipts s WHERE s.ticket=q.ticket AND s.detail->'supersedes' ? q.id::text)
              AND (q.source<>'carried' OR EXISTS(SELECT 1 FROM work_current_outcomes o WHERE o.item=q.ticket AND o.outcome=q.id))
            ORDER BY q.written_at DESC LIMIT 100
            """, readable);
        actions.Parameters.AddWithValue("principal",principal);
        await using var requests = await actions.ExecuteReaderAsync(ct);
        while (await requests.ReadAsync(ct))
        {
            var id = requests.GetGuid(0);
            var detail = JsonNode.Parse(requests.GetString(7))!;
            var can = requests.GetBoolean(8);
            found.Add(new JsonObject {
                ["work"]=id.ToString("D"), ["graphId"]=Star(requests.GetString(1),id), ["revision"]=requests.GetInt32(2),
                ["state"]=requests.GetString(3), ["project"]=requests.IsDBNull(4) ? null : requests.GetString(4), ["title"]=FirstLine(requests.GetString(5)),
                ["key"]=requests.GetGuid(6).ToString("D"), ["question"]=detail["action"]?.DeepClone(), ["owner"]=detail["owner"]?.DeepClone(),
                ["reason"]=detail["reason"]?.DeepClone(), ["resumes"]=detail["resumes"]?.DeepClone(), ["canAnswer"]=can,
                ["whoAnswers"]=can ? null : WhoAnswers(requests.GetBoolean(10), requests.GetString(11)),
                // The person's check of outside work (migration 108): no lead follows it and none is woken by its answer.
                ["action"]=true, ["lead"]=requests.GetString(9) != "outside", ["source"]=requests.GetString(9),
                ["commitment"]=Guid.TryParse((string?)detail["commitment"],out var loop) ? Star(requests.GetString(1),loop) : null,
                ["options"]=new JsonArray(new JsonObject { ["letter"]="A", ["text"]="Completed" }, new JsonObject { ["letter"]="B", ["text"]="Didn't work" })
            });
        }
        return found;
    }

    // Who can answer a check this reader can't: a person on the app (for a reader that is no app login, such as an AI client
    // reading the feed through Rhythm's tools), else, with memory scopes on, the one person it names, by name.
    static string WhoAnswers(bool app, string person) => !app ? "A person marks it on Agent Team."
        : $"Only {RhythmConfig.Current.DisplayName(person)} can mark this check, signed in as themselves.";

    // The questions T3 holds in the threads Rhythm observes, on the live connections this reader reads that run, longest
    // waiting first (docs/dev/agent-team.md#questions-in-a-thread): who asks (its role), its ticket and project when known,
    // since when, the link that opens the thread in T3, the question's words and options as T3 gave them, and whether it
    // can be answered here (else why not). The words go to a person only: a reader that is not the app's own (an AI
    // client reading the feed through Rhythm's tools) gets each entry without them, to be answered by a person.
    async Task<JsonArray> Questions(Guid principal, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        var connections = await AskingConnections(readable, ct);
        var held = connections.Keys.SelectMany(runtime.Held).ToArray();
        var found = new JsonArray();
        if (held.Length == 0) return found;
        var person = await IsPerson(principal, ct);
        var pairs = held.Select(h => (h.Connection, h.Thread)).Distinct().ToArray();
        var (known, behind) = await Askers(pairs, readable, ct);
        var threads = new Dictionary<(Guid, string), AgentThread?>();
        foreach (var pair in pairs) threads[pair] = await runtime.Agents.Thread(pair.Connection, pair.Thread, ct);
        foreach (var q in held.Where(h => known.ContainsKey((h.Connection, h.Thread))).OrderBy(h => h.Since).ThenBy(h => h.Thread, StringComparer.Ordinal)
            .ThenBy(h => h.Request, StringComparer.Ordinal).Take(50))
        {
            var (role, project, work, graphId, title) = known[(q.Connection, q.Thread)];
            var connection = connections[q.Connection];
            var reason = person ? runtime.AnswerReason(connection, threads[(q.Connection, q.Thread)], q) : "A person answers it on Agent Team or in T3.";
            found.Add(new JsonObject
            {
                ["connection"] = q.Connection.ToString("D"), ["thread"] = q.Thread, ["request"] = q.Request, ["role"] = role,
                ["title"] = title, ["project"] = project, ["work"] = work?.ToString("D"), ["graphId"] = graphId,
                ["since"] = T3Runtime.Instant(q.Since), ["link"] = T3Runtime.DeepLink(connection, q.Thread),
                ["items"] = person ? new JsonArray([.. q.Items.Take(T3Runtime.MaxItems).Select(i => (JsonNode)new JsonObject
                {
                    ["header"] = Shown(i.Header, 60), ["question"] = Shown(i.Text, 1000),
                    ["options"] = new JsonArray([.. i.Options.Take(T3Runtime.MaxOptions).Select(o => (JsonNode)new JsonObject
                        { ["label"] = Shown(o.Label, 200), ["description"] = Shown(o.Description, 300) })]),
                    ["multiSelect"] = i.MultiSelect, ["allowsText"] = i.AllowsText,
                })]) : new JsonArray(),
                ["answerable"] = reason is null, ["reason"] = reason,
                ["ticketsBehind"] = role == "lead" ? behind.GetValueOrDefault((q.Connection, q.Thread)) : null,
            });
        }
        return found;
    }

    // The key cards T3 holds open in the threads Rhythm observes (docs/dev/agent-team.md#key-cards-in-a-thread), on the
    // live connections this reader reads that run, longest waiting first: who asks, its ticket and project when known,
    // since when, the link that opens the thread in T3, and the card's label. A card is never answered here: a key goes
    // into T3's card and nowhere else, and Rhythm never sees one. The label goes to a person only, as a question's words do.
    async Task<JsonArray> Cards(Guid principal, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        var connections = await AskingConnections(readable, ct);
        var held = connections.Keys.SelectMany(runtime.HeldCards).ToArray();
        var found = new JsonArray();
        if (held.Length == 0) return found;
        var person = await IsPerson(principal, ct);
        var (known, behind) = await Askers([.. held.Select(h => (h.Connection, h.Thread)).Distinct()], readable, ct);
        foreach (var c in held.Where(h => known.ContainsKey((h.Connection, h.Thread))).OrderBy(h => h.Since).ThenBy(h => h.Thread, StringComparer.Ordinal)
            .ThenBy(h => h.Card, StringComparer.Ordinal).Take(50))
        {
            var (role, project, work, graphId, title) = known[(c.Connection, c.Thread)];
            found.Add(new JsonObject
            {
                ["connection"] = c.Connection.ToString("D"), ["thread"] = c.Thread, ["card"] = c.Card, ["role"] = role,
                ["title"] = title, ["project"] = project, ["work"] = work?.ToString("D"), ["graphId"] = graphId,
                ["since"] = T3Runtime.Instant(c.Since), ["link"] = T3Runtime.DeepLink(connections[c.Connection], c.Thread),
                ["label"] = person ? c.Label : null,
                ["ticketsBehind"] = role == "lead" ? behind.GetValueOrDefault((c.Connection, c.Thread)) : null,
            });
        }
        return found;
    }

    static string? Shown(string? text, int max)
    {
        var t = text?.Trim();
        return string.IsNullOrEmpty(t) ? null : t.Length <= max ? t : t[..(max - 1)] + "…";
    }

    // The T3 connections whose questions and cards this reader sees: live T3 connections that run, on a subject it reads.
    async Task<Dictionary<Guid, Connection>> AskingConnections(IReadOnlySet<string>? readable, CancellationToken ct) =>
        (await new ConnectorStore(source).Connections(ct)).Where(c => T3Runtime.Is(c) && c.Runs && (readable is null || readable.Contains(c.Subject)))
            .ToDictionary(c => c.Id);

    // Whether the reader is a person on the app (an enabled app login), not an AI client reading through Rhythm's tools.
    async Task<bool> IsPerson(Guid principal, CancellationToken ct)
    {
        await using var who = source.CreateCommand("SELECT coalesce((SELECT role='app' AND enabled FROM principals WHERE id=@p),false)");
        who.Parameters.AddWithValue("p", principal);
        return await who.ExecuteScalarAsync(ct) is true;
    }

    // What Rhythm knows of each thread that asks the owner (a question or a key card): its role, its ticket (a worker's
    // lane's, else the work item of the confirmed launch that started it, only when this reader reads it), its project,
    // and T3's title for it; and, for a lead, how many of its tickets wait behind it.
    async Task<(Dictionary<(Guid, string), (string Role, string? Project, Guid? Work, string? GraphId, string? Title)> Known, Dictionary<(Guid, string), int> Behind)>
        Askers((Guid Connection, string Thread)[] pairs, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        await using var cmd = Command($"""
            SELECT x.c,x.t,
              CASE WHEN k.orchestrator=x.t THEN 'orchestrator' WHEN l.project IS NOT NULL THEN 'lead'
                WHEN wa.item IS NOT NULL THEN 'worker' WHEN th.collection='{Handoffs}' THEN 'personal' ELSE 'session' END,
              coalesce(l.project,w.slug,CASE WHEN EXISTS(SELECT 1 FROM memory_projects p WHERE p.slug=th.collection) THEN th.collection END),w.id,w.subject_id,w.content,th.title
            FROM unnest(@cs::uuid[],@ts::text[]) x(c,t)
            JOIN agent_threads th ON th.connection_id=x.c AND th.thread_id=x.t
            LEFT JOIN dispatch_settings k ON k.connection_id=x.c
            LEFT JOIN LATERAL (SELECT p.slug AS project FROM dispatch_leads d JOIN memory_projects p ON p.id=d.project_id
              WHERE d.connection_id=x.c AND d.thread=x.t AND d.state<>'closed' ORDER BY d.created_at DESC LIMIT 1) l ON true
            LEFT JOIN LATERAL (SELECT tk AS item FROM work_lanes lane CROSS JOIN unnest(lane.tickets) tk WHERE lane.state='open' AND lane.connection_id=x.c
              AND x.t=ANY(lane.threads) AND dispatch_thread(x.c,x.t)
              AND EXISTS(SELECT 1 FROM work_approvals a WHERE a.ticket=tk AND a.withdrawn_at IS NULL AND a.lead IS NOT NULL)
              ORDER BY lane.opened_at DESC LIMIT 1) wa ON true
            LEFT JOIN LATERAL (SELECT m.id,m.subject_id,m.content,p.slug FROM memories m LEFT JOIN memory_projects p ON p.id=m.project_id
              WHERE m.id=coalesce(wa.item,(SELECT g.work_id FROM agent_actions g WHERE g.connection_id=x.c AND g.verb='launch'
                AND g.state='confirmed' AND g.work_id IS NOT NULL AND g.receipt->>'threadId'=x.t
                ORDER BY coalesce(g.confirmed_at,g.created_at) DESC LIMIT 1)) AND {Visible}) w ON true
            """, readable);
        cmd.Parameters.AddWithValue("cs", pairs.Select(p => p.Connection).ToArray());
        cmd.Parameters.AddWithValue("ts", pairs.Select(p => p.Thread).ToArray());
        var known = new Dictionary<(Guid, string), (string Role, string? Project, Guid? Work, string? GraphId, string? Title)>();
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                known[(r.GetGuid(0), r.GetString(1))] = (r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetGuid(4),
                    r.IsDBNull(4) ? null : Star(r.GetString(5), r.GetGuid(4)), r.IsDBNull(4) ? r.IsDBNull(7) ? null : r.GetString(7) : FirstLine(r.GetString(6)));
        // How many of an asking lead's tickets wait behind its question or card: a count, never their words
        // (docs/dev/dispatch.md, Work behind a question).
        var behind = new Dictionary<(Guid, string), int>();
        await using (var db = await source.OpenConnectionAsync(ct))
            foreach (var row in await DispatchStore.Rows(db, $"SELECT b.connection_id AS c,b.thread AS t,count(DISTINCT b.ticket)::int AS n FROM ({DispatchStore.BehindOwner}) b GROUP BY 1,2",
                ct, DispatchStore.AskingArgs(pairs.ToHashSet())))
                behind[((Guid)row!["c"]!, (string)row["t"]!)] = (int)row["n"]!;
        return (known, behind);
    }

    // Ready items that could be picked up but have no Good to go: a person gives it on the Projects board.
    async Task<JsonArray> Ready(IReadOnlySet<string>? readable, CancellationToken ct)
    {
        await using var cmd = Command($"""
            SELECT m.id,m.subject_id,m.revision,m.content,p.slug FROM memory_work w JOIN memories m ON m.id=w.memory_id
              JOIN memory_projects p ON p.id=m.project_id
            WHERE w.state='ready' AND {Visible} AND dispatch_ineligible(m.id) IS NULL AND work_current_grant(m.id) IS NULL
              AND NOT EXISTS(SELECT 1 FROM dispatch_owners o WHERE o.item=m.id)
            ORDER BY m.created_at,m.id LIMIT 20
            """, readable);
        var found = new JsonArray();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            found.Add(new JsonObject
            {
                ["work"] = r.GetGuid(0).ToString("D"), ["graphId"] = Star(r.GetString(1), r.GetGuid(0)), ["revision"] = r.GetInt32(2),
                ["title"] = FirstLine(r.GetString(3)), ["project"] = r.GetString(4),
            });
        return found;
    }

    // The hand-offs of agent-handoffs the reader reads, newest first: open, picked up (by whom, until when) or done. A
    // note whose first word is DONE is done whatever its hand-off pickup says; one whose hand-off pickup ran out is open again.
    async Task<JsonArray> HandoffList(IReadOnlySet<string>? readable, DateTimeOffset now, CancellationToken ct)
    {
        await using var cmd = Command($"""
            SELECT m.id,m.subject_id,m.scope,m.revision,m.content,m.tags,m.updated_at,h.state,h.how,h.by_label,h.until,h.thread_id,h.updated_at,
              h.connection_id
            FROM memories m JOIN memory_projects p ON p.id=m.project_id LEFT JOIN handoff_pickups h ON h.memory_id=m.id
            WHERE p.slug='{Handoffs}' AND NOT EXISTS(SELECT 1 FROM memory_work w WHERE w.memory_id=m.id) AND {Visible}
              AND ('handoff'=ANY(m.tags) OR m.content ~ '^(OPEN|DONE)\M')
              AND NOT ('agent-activity'=ANY(m.tags) OR 'agent-activity-log'=ANY(m.tags) OR m.content LIKE 'ACTIVITY log of coding agents%')
            ORDER BY m.updated_at DESC LIMIT {MaxHandoffs}
            """, readable);
        var found = new JsonArray();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var content = r.GetString(4);
            var head = HandoffHead().Match(FirstLine(content, 300));
            var done = content.StartsWith("DONE", StringComparison.Ordinal) || !r.IsDBNull(7) && r.GetString(7) == "done";
            var live = !done && !r.IsDBNull(7) && r.GetString(7) == "picked_up" && r.GetFieldValue<DateTimeOffset>(10) > now;
            var tags = r.GetFieldValue<string[]>(5);
            var id = r.GetGuid(0);
            found.Add(new JsonObject
            {
                ["id"] = id.ToString("D"), ["graphId"] = Star(r.GetString(1), id), ["revision"] = r.GetInt32(3),
                ["private"] = r.GetString(2) == "private",
                ["title"] = head.Success && head.Groups[3].Value.Trim().Length > 0 ? head.Groups[3].Value.Trim() : FirstLine(content),
                ["from"] = head.Success && head.Groups[2].Success ? head.Groups[2].Value.Trim() : null,
                ["kind"] = tags.FirstOrDefault(t => t is not ("handoff" or "agent-activity") && !t.StartsWith("agent:", StringComparison.Ordinal)),
                ["state"] = done ? "done" : live ? "picked_up" : "open",
                ["by"] = live || done && !r.IsDBNull(9) ? r.IsDBNull(9) ? null : r.GetString(9) : null,
                ["how"] = r.IsDBNull(8) ? null : r.GetString(8),
                ["until"] = live ? T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(10)) : null,
                ["thread"] = live && !r.IsDBNull(11) ? r.GetString(11) : null,
                ["connection"] = live && !r.IsDBNull(13) ? r.GetGuid(13).ToString("D") : null,
                ["pickedAt"] = r.IsDBNull(12) ? null : T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(12)),
                ["updatedAt"] = T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(6)),
                // The words, for "Copy for another app": only what this reader reads already.
                ["text"] = content.Length <= MaxText ? content : content[..MaxText],
            });
        }
        return found;
    }

    // "OPEN hand-off from <session> - <agent>: <subject>", or without "from ...", "hand-off" or "handoff": the subject is the title.
    [GeneratedRegex(@"^(OPEN|DONE)\s+hand-?off(?:\s+from\s+([^:]{1,120}))?\s*:\s*(.*)$", RegexOptions.IgnoreCase)] private static partial Regex HandoffHead();

    // The permission mode a hand-off session is launched in.
    const string HandoffMode = "full-access";

    // Where "Continue in T3" starts a session: the one T3 project mapped to agent-handoffs, on a live connection this reader
    // reads; or why not.
    async Task<JsonObject> Personal(IReadOnlySet<string>? readable, CancellationToken ct)
    {
        var (connection, project, target, reason) = await PersonalProject(readable, ct);
        return new JsonObject
        {
            ["ok"] = reason is null, ["state"] = reason is null ? "ready" : "not_ready", ["reason"] = reason,
            ["connection"] = connection?.Id.ToString("D"), ["project"] = project,
            ["model"] = target is null ? null : new JsonObject { ["target"] = target.Name, ["provider"] = target.Instance, ["model"] = target.Model, ["effort"] = target.Effort },
        };
    }

    // The project, and the model a hand-off session runs on: the first target of the T3's model pool that can run now, with
    // no pin (docs/dev/model-pool.md). None that can run is a reason, and Continue in T3 waits. What T3 offers is read at most
    // every two minutes per connection (the feed asks on every refresh).
    async Task<(Connection? Connection, string? Project, PickedTarget? Target, string? Reason)> PersonalProject(IReadOnlySet<string>? readable, CancellationToken ct)
    {
        var (c, project, reason) = await PersonalMapping(readable, ct);
        if (reason is not null || c is null) return (c, project, null, reason);
        var models = new ModelStore(source);
        var (pool, offer) = await models.Pool(runtime, c, ct);
        var pick = ModelPool.Pick(pool, offer, await models.Limits(c.Id, ct), "personal", null, Now);
        return pick.Target is null
            ? (c, project, null, pick.Until is { } until
                ? $"Not ready: every model it may use is out of usage until {ModelPool.Clock(until, runtime.Zone, Now)}."
                : $"Not ready: no model can run a hand-off session now ({pick.Reason}).")
            : (c, project, pick.Target, null);
    }

    async Task<(Connection? Connection, string? Project, string? Reason)> PersonalMapping(IReadOnlySet<string>? readable, CancellationToken ct)
    {
        var store = new ConnectorStore(source);
        var mapped = (await store.Connections(ct)).Where(c => T3Runtime.Is(c) && c.Live && (readable is null || readable.Contains(c.Subject)))
            .SelectMany(c => (c.Settings["projects"] as JsonObject ?? []).Where(p => p.Value?["collection"]?.GetValue<string>() == Handoffs)
                .Select(p => (Connection: c, Project: p.Key))).ToArray();
        if (mapped.Length == 0) return (null, null, "Map a T3 project to the agent-handoffs collection in Connections to continue hand-offs in T3.");
        if (mapped.Length > 1) return (null, null, "More than one T3 project is mapped to agent-handoffs; map one.");
        var (c, project) = mapped[0];
        var launch = T3Runtime.Capabilities(c)["launch"];
        if (launch?["supported"]?.GetValue<bool>() != true) return (c, project, launch?["reason"]?.GetValue<string>() ?? "This connection can't launch sessions.");
        if (c.HealthState is not ("ok" or "unchecked")) return (c, project, $"T3 can't be used now ({c.HealthState}).");
        // A hand-off session runs at Full access, which a sign-in below it can't launch.
        if (T3Runtime.HeldLaunch(c, HandoffMode) is { } held) return (c, project, held);
        return (c, project, null);
    }

    // Outside T3: live claims on work items the reader reads that are no dispatched claim, no claim on work a launch
    // from Agent Team started in a thread T3 still lists, and no claim whose label names one live T3 thread (OutsideClaim:
    // those sessions are in T3, and the sessions feed lists the ticket as theirs), by the label the claim carries
    // ("<session> - <agent>"); each with its lane's branch when it is a lane
    // outside dispatch (work_lane_dispatched: it holds no ticket handed to a lead, whatever T3 its threads gave it), its
    // client (the label's agent part), whether a work hook gave the label (Outside/<tag> - <client>), and the receipts
    // reported under this claim (docs/dev/agent-team.md, Outside T3).
    async Task<JsonArray> Outside(IReadOnlySet<string>? readable, CancellationToken ct)
    {
        await using var cmd = Command($"""
            SELECT m.id,m.subject_id,m.content,p.slug,c.label,c.claimed_at,c.expires_at,w.state,(SELECT l.branch FROM work_lanes l WHERE l.state='open' AND l.tickets @> ARRAY[m.id] AND NOT work_lane_dispatched(l.id) ORDER BY l.opened_at LIMIT 1),r.n,r.last
            FROM memory_work_claims c JOIN memories m ON m.id=c.memory_id JOIN memory_work w ON w.memory_id=m.id
              CROSS JOIN LATERAL (SELECT count(*) AS n,max(x.written_at) AS last FROM work_receipts x
                WHERE x.ticket=m.id AND x.source='agent' AND x.claim_label=c.label AND x.claimed_at=c.claimed_at) r
              LEFT JOIN memory_projects p ON p.id=m.project_id
            WHERE {OutsideClaim}
            ORDER BY c.claimed_at DESC LIMIT 30
            """, readable);
        var found = new JsonArray();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var label = r.GetString(4);
            var (session, agent) = Who(label);
            found.Add(new JsonObject
            {
                ["work"] = r.GetGuid(0).ToString("D"), ["graphId"] = Star(r.GetString(1), r.GetGuid(0)), ["title"] = FirstLine(r.GetString(2)),
                ["project"] = r.IsDBNull(3) ? null : r.GetString(3), ["state"] = r.GetString(7), ["label"] = label, ["session"] = session, ["agent"] = agent,
                ["claimedAt"] = T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(5)), ["expiresAt"] = T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(6)),
                ["lane"] = r.IsDBNull(8) ? null : r.GetString(8), ["client"] = agent, ["hooked"] = Hooked(label), ["receipts"] = r.GetInt64(9),
                ["lastReceiptAt"] = r.IsDBNull(10) ? null : T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(10)),
            });
        }
        return found;
    }

    // A label a work hook gave a session outside T3 (harness/hooks/work-hooks.md): "Outside/<tag> - <client>". Only the hook
    // writes one; a malformed one is still taken as hooked.
    static bool Hooked(string? label) => label?.StartsWith("Outside/", StringComparison.Ordinal) == true;

    // What a claim that ran out leaves (docs/dev/work-layer.md, Outside T3): a hooked claim whose time passed in the last
    // seven days with its ticket still Active and nothing moved since. A new claim overwrites the row and the entry goes:
    // it is read by the row's own time, never by the claim before it.
    const string RanOut = """
        c.label LIKE 'Outside/%' AND c.expires_at<=now() AND c.expires_at>now()-interval '7 days' AND w.state='active'
          AND NOT EXISTS(SELECT 1 FROM memory_work_states st WHERE st.memory_id=m.id AND st.recorded_at>c.expires_at)
        """;

    // The claims that ran out with their ticket Active, newest first, at most 20. Only hooked claims are read (RanOut), and
    // a work hook's label names no T3 thread (ClaimThreads), so each is outside T3 by the same rule as Outside.
    async Task<JsonArray> OutsideStopped(IReadOnlySet<string>? readable, CancellationToken ct)
    {
        await using var cmd = Command($"""
            SELECT m.id,m.subject_id,m.content,p.slug,c.label,c.expires_at,(SELECT l.branch FROM work_lanes l WHERE l.state='open' AND l.tickets @> ARRAY[m.id] AND NOT work_lane_dispatched(l.id) ORDER BY l.opened_at LIMIT 1)
            FROM memory_work_claims c JOIN memories m ON m.id=c.memory_id JOIN memory_work w ON w.memory_id=m.id
              LEFT JOIN memory_projects p ON p.id=m.project_id
            WHERE {RanOut} AND {Visible}
            ORDER BY c.expires_at DESC LIMIT 20
            """, readable);
        var found = new JsonArray();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var (session, agent) = Who(r.GetString(4));
            found.Add(new JsonObject
            {
                ["work"] = r.GetGuid(0).ToString("D"), ["graphId"] = Star(r.GetString(1), r.GetGuid(0)), ["title"] = FirstLine(r.GetString(2)),
                ["project"] = r.IsDBNull(3) ? null : r.GetString(3), ["label"] = r.GetString(4), ["session"] = session, ["agent"] = agent,
                ["lane"] = r.IsDBNull(6) ? null : r.GetString(6), ["ranOutAt"] = T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(5)),
            });
        }
        return found;
    }

    // "<session title> - <agent>" as its two parts; a label without the dash is an agent's name alone.
    static (string? Session, string Agent) Who(string label)
    {
        var at = label.LastIndexOf(" - ", StringComparison.Ordinal);
        return at > 0 ? (label[..at].Trim(), label[(at + 3)..].Trim()) : (null, label.Trim());
    }

    // The agents' activity lines: agent-activity memories ("<session> - <agent> | <repo> | <what>") and the lines of the
    // ACTIVITY log, newest first.
    async Task<JsonArray> Activity(IReadOnlySet<string>? readable, CancellationToken ct)
    {
        await using var cmd = Command($"""
            SELECT m.content,m.created_at,m.updated_at,'agent-activity'=ANY(m.tags) FROM memories m JOIN memory_projects p ON p.id=m.project_id
            WHERE p.slug='{Handoffs}' AND {Visible}
              AND ('agent-activity'=ANY(m.tags) OR 'agent-activity-log'=ANY(m.tags) OR m.content LIKE 'ACTIVITY log of coding agents%')
              AND NOT EXISTS(SELECT 1 FROM memory_work w WHERE w.memory_id=m.id)
            ORDER BY m.created_at DESC LIMIT 40
            """, readable);
        var lines = new List<(DateTimeOffset At, string Line)>();
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
            {
                if (r.GetBoolean(3)) { lines.Add((r.GetFieldValue<DateTimeOffset>(1), FirstLine(r.GetString(0), 300))); continue; }
                // The log: each later line, its own date when it carries one, else the log's last change.
                foreach (var line in r.GetString(0).Split('\n').Skip(1).Select(l => l.Trim()).Where(l => l.Length > 0).Reverse().Take(20))
                {
                    var dated = LogDate().Match(line);
                    var at = dated.Success && DateTimeOffset.TryParse(dated.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)
                        ? d : r.GetFieldValue<DateTimeOffset>(2);
                    lines.Add((at, UpdatePrefix().Replace(line, "").Trim()));
                }
            }
        var found = new JsonArray();
        foreach (var (at, line) in lines.OrderByDescending(l => l.At).Take(40))
        {
            var parts = line.Split(" | ", 3);
            var (session, agent) = Who(parts[0]);
            var work = WorkRef().Match(line);
            var text = (parts.Length == 3 ? parts[2] : parts.Length == 2 ? parts[1] : parts[0]).Trim();
            found.Add(new JsonObject
            {
                ["at"] = T3Runtime.Instant(at), ["agent"] = agent, ["session"] = session, ["repo"] = parts.Length == 3 ? parts[1].Trim() : null,
                ["text"] = text.Length <= 300 ? text : text[..299] + "…",
                ["work"] = work.Success ? work.Groups[1].Value : null,
            });
        }
        return found;
    }

    [GeneratedRegex(@"^\[Update (\d{4}-\d{2}-\d{2})\]")] private static partial Regex LogDate();
    [GeneratedRegex(@"^\[Update [^\]]{1,32}\]:\s*")] private static partial Regex UpdatePrefix();
    [GeneratedRegex(@"\(work ([0-9a-f]{8})\)")] private static partial Regex WorkRef();

    // Each project shown on Projects: its pipeline (how many items are Ready, Active, In review and done this week, with the
    // newest title in each) and its latest delivery: the newest done ticket's verified receipt (its checks and evidence).
    async Task<(JsonArray Projects, long DoneThisWeek)> Projects(IReadOnlySet<string>? readable, CancellationToken ct)
    {
        await using var cmd = Command($"""
            SELECT p.slug,p.name,w.state,count(*),(array_agg(m.content ORDER BY m.updated_at DESC))[1]
            FROM memory_work w JOIN memories m ON m.id=w.memory_id JOIN memory_projects p ON p.id=m.project_id
            WHERE p.status='active' AND NOT p.held AND memory_work_listed(m.id) AND {Visible} AND w.state IN ('ready','active','review','done')
              AND (w.state<>'done' OR m.updated_at>now()-interval '7 days')
            GROUP BY 1,2,3
            """, readable);
        var projects = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        long done = 0;
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
            {
                var slug = r.GetString(0);
                if (!projects.TryGetValue(slug, out var p))
                    projects[slug] = p = new JsonObject { ["slug"] = slug, ["name"] = r.GetString(1), ["pipeline"] = new JsonObject(), ["delivery"] = null };
                p["pipeline"]![r.GetString(2)] = new JsonObject { ["count"] = r.GetInt64(3), ["newest"] = FirstLine(r.GetString(4), 100) };
                if (r.GetString(2) == "done") done += r.GetInt64(3);
            }
        await using var delivered = Command($"""
            SELECT DISTINCT ON (p.slug) p.slug,v.detail::text,m.updated_at FROM memory_work w JOIN memories m ON m.id=w.memory_id
              JOIN memory_projects p ON p.id=m.project_id
              CROSS JOIN LATERAL (SELECT x.detail FROM work_receipts x WHERE x.ticket=m.id AND x.outcome_kind='verified' ORDER BY x.sequence DESC LIMIT 1) v
            WHERE w.state='done' AND memory_work_listed(m.id) AND {Visible}
            ORDER BY p.slug,m.updated_at DESC
            """, readable);
        await using (var r = await delivered.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
            {
                if (!projects.TryGetValue(r.GetString(0), out var p)) continue;
                var detail = JsonNode.Parse(r.GetString(1)) as JsonObject;
                var evidence = (string?)detail?["evidence"];
                p["delivery"] = new JsonObject
                {
                    ["checks"] = new JsonArray([.. (detail?["checks"] as JsonObject ?? []).Select(c => c.Key).Take(6).Select(c => (JsonNode)c)]),
                    ["evidence"] = evidence is null ? null : evidence.Length <= 160 ? evidence : evidence[..159] + "…",
                    ["at"] = T3Runtime.Instant(r.GetFieldValue<DateTimeOffset>(2)),
                };
            }
        var shown = new HashSet<string>(StringComparer.Ordinal);
        await using (var listed = Command("SELECT slug FROM memory_projects WHERE show_in_projects AND status='active' AND NOT held", null))
        await using (var r = await listed.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) shown.Add(r.GetString(0));
        return (new JsonArray([.. projects.Values.Where(p => shown.Count == 0 || shown.Contains((string)p["slug"]!))
            .OrderBy(p => (string)p["name"]!, StringComparer.OrdinalIgnoreCase).Select(p => (JsonNode)p)]), done);
    }

    // One timeline, newest first: dispatch's own events, decisions and notices and the actions people asked of sessions
    // (Dispatch), the agents' activity lines (Activity), and hand-offs picked up or closed (Hand-offs). Each names its
    // project and session when it has one, so a page can scope it to a project or an agent. Only Rhythm's own words and
    // titles, never a ticket's or a message's.
    // One timeline row: when, its kind (dispatch, activity, handoff), its project and thread and ticket when it has them, who,
    // the tone of its dot and Rhythm's words.
    static JsonObject TimelineItem(DateTimeOffset at, string kind, string? project, string? thread, string? work, string who, string tone, string text) => new()
    {
        ["at"] = T3Runtime.Instant(at), ["kind"] = kind, ["project"] = project, ["thread"] = thread, ["work"] = work, ["who"] = who,
        ["tone"] = tone, ["text"] = text.Length <= 300 ? text : text[..299] + "…",
    };

    async Task<JsonArray> Timeline(IReadOnlySet<string>? readable, JsonArray handoffs, JsonArray activity, CancellationToken ct)
    {
        var items = new List<(DateTimeOffset At, JsonObject Item)>();
        static JsonObject Item(DateTimeOffset at, string kind, string? project, string? thread, string? work, string who, string tone, string text) =>
            TimelineItem(at, kind, project, thread, work, who, tone, text);
        // A change of supervision's settings names who made it (SupervisionChanged), from the login that wrote it.
        await using (var events = Command("""
            SELECT e.at,e.event,coalesce(e.mode,''),e.reason,e.detail::text,pr.role,pr.person_id FROM dispatch_log e
            LEFT JOIN connector_connections c ON c.id=e.connection_id LEFT JOIN principals pr ON pr.id=e.principal_id
            WHERE e.kind='event' AND (@all OR c.subject_id=ANY(@subjects)) ORDER BY e.id DESC LIMIT 40
            """, readable))
        await using (var r = await events.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
            {
                var (tone, text) = EventWords(r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3));
                var who = "Rhythm";
                if (r.GetString(1) == "supervision_settings")
                    (who, text) = SupervisionChanged(r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6));
                items.Add((r.GetFieldValue<DateTimeOffset>(0), Item(r.GetFieldValue<DateTimeOffset>(0), "dispatch", null, null, null, who, tone, text)));
            }
        var connections = (await new ConnectorStore(source).Connections(ct)).Where(c => readable is null || readable.Contains(c.Subject)).ToDictionary(c => c.Id);
        // Each decision in Rhythm's own words, its scope, the model it chose and its error; a lead's own words for a
        // conflict it raised or settled never (escalate, settle: as leadership), other decisions' reasons as main shows them.
        // A result's lead is a lead's id where it is text; the checker's recorded look (op check, migration 135) keeps a count
        // under the same key, which names no lead.
        await using (var choices = Command($"""
            SELECT d.at,d.detail->>'project',CASE WHEN jsonb_typeof(d.result->'lead')='string' THEN h.thread ELSE d.actor END,d.event,
              concat_ws(' · ',d.choice->>'scope',h.model,CASE WHEN d.event NOT IN ('escalate','settle') THEN d.choice->>'reason' END,d.result->>'error'),
              h.status,d.connection_id,d.choice->>'op',d.result->>'filed',coalesce(d.result->>'approved','false')='true',
              left(split_part(d.choice->>'content',chr(10),1),100)
            FROM dispatch_log d JOIN connector_connections connection ON connection.id=d.connection_id
              AND (@all OR connection.subject_id=ANY(@subjects))
            LEFT JOIN LATERAL ({DispatchStore.HandoffStatusSql} WHERE l.id=CASE WHEN jsonb_typeof(d.result->'lead')='string' THEN (d.result->>'lead')::uuid END) h ON true
            WHERE d.kind='decision'
            ORDER BY d.at DESC LIMIT 40
            """, readable))
        await using (var r = await choices.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
            {
                var at = r.GetFieldValue<DateTimeOffset>(0);
                var op = DecisionWords(r.GetString(3));
                // A filing (op file, migration 117): the ticket it filed and whether it was approved on its own; a refused one
                // keeps the finding's first line beside why, as dispatch's log keeps it.
                var filing = !r.IsDBNull(7) && r.GetString(7) == "file";
                if (filing) op = r.GetString(3) == "refused" ? "A finding was not filed" : r.GetBoolean(9) ? "Filed a bug it found · approved on its own" : "Filed a ticket it found";
                var finding = filing && r.GetString(3) == "refused" && !r.IsDBNull(10) ? r.GetString(10) : null;
                var thread = r.IsDBNull(2) ? null : r.GetString(2);
                var status = r.IsDBNull(5) ? null : r.GetString(5);
                var tone = r.GetString(3) == "refused" || status is "Launch refused" or "Run failed" or "Resume needs attention" ? "stuck"
                    : status is "Run completed" or "Run stopped" ? "idle"
                    : status is null or "Run started" or "Resumed in the same thread" ? "run" : "wait";
                var row = Item(at,"dispatch",r.IsDBNull(1) ? null : r.GetString(1),thread,filing && !r.IsDBNull(8) ? r.GetString(8) : null,"Rhythm",tone,
                    string.Join(" · ", new[] { op, finding, status, r.GetString(4) }.Where(s => !string.IsNullOrEmpty(s))));
                if (thread is not null && connections.TryGetValue(r.GetGuid(6), out var connection))
                    row["link"] = T3Runtime.DeepLink(connection, thread);
                items.Add((at,row));
            }
        await using (var notices = Command($"""
            SELECT q.at,q.event,q.ticket,p.slug,m.subject_id,m.content,CASE q.to_role WHEN 'lead' THEN l.thread WHEN 'orchestrator' THEN s.orchestrator END,q.to_role,q.summary
            FROM dispatch_log q JOIN memories m ON m.id=q.ticket LEFT JOIN memory_projects p ON p.id=m.project_id
            LEFT JOIN dispatch_leads l ON l.id=q.lead LEFT JOIN dispatch_settings s ON s.connection_id=q.connection_id
            WHERE q.kind='notice' AND {Visible} ORDER BY q.id DESC LIMIT 40
            """, readable))
        await using (var r = await notices.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
            {
                var (tone, words) = NoticeWords(r.GetString(1), r.IsDBNull(7) ? null : r.GetString(7));
                if (r.GetString(1) == "alignment" && !r.IsDBNull(8)) words = r.GetString(8);
                items.Add((r.GetFieldValue<DateTimeOffset>(0), Item(r.GetFieldValue<DateTimeOffset>(0), "dispatch", r.IsDBNull(3) ? null : r.GetString(3),
                    r.IsDBNull(6) ? null : r.GetString(6), r.GetGuid(2).ToString("D"), "Rhythm", tone, $"{words} · {FirstLine(r.GetString(5), 100)}")));
            }
        // What agents reported with report_work, in Rhythm's own words: never an outcome's text.
        await using (var reports = Command($"""
            SELECT q.written_at,q.kind,q.outcome_kind,q.merged IS NOT NULL,q.ticket,p.slug,m.content,l.branch,q.source
            FROM work_receipts q JOIN memories m ON m.id=q.ticket LEFT JOIN memory_projects p ON p.id=m.project_id
            LEFT JOIN work_lanes l ON l.id=q.lane
            WHERE {Visible} AND q.source<>'carried' AND (q.kind IN ('closing','check') OR q.outcome_kind='verified' OR q.merged IS NOT NULL)
              AND coalesce(q.claim_label,'') NOT LIKE 'Outside/%' AND q.source<>'outside'
            ORDER BY q.sequence DESC LIMIT 40
            """, readable))
        await using (var r = await reports.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
            {
                var at = r.GetFieldValue<DateTimeOffset>(0);
                var lane = r.IsDBNull(7) ? "" : $" on {r.GetString(7)}";
                var (tone, words) = (r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetBoolean(3), r.GetString(8)) switch
                {
                    ("closing", _, _, _) => ("wait", $"Closing report{lane} · waiting for the lead"),
                    ("check", _, _, "engine") => ("wait", $"Waiting for the owner to merge and deploy{lane}"),
                    ("check", _, _, _) => ("wait", "A check for a person"),
                    (_, "verified", true, _) => ("run", $"Verified and merged{lane}"),
                    (_, "verified", _, _) => ("run", "Verified by the lead"),
                    _ => ("run", $"Branch merged{lane}"),
                };
                items.Add((at, Item(at, "dispatch", r.IsDBNull(5) ? null : r.GetString(5), null, r.GetGuid(4).ToString("D"), "Rhythm", tone,
                    $"{words} · {FirstLine(r.GetString(6), 100)}")));
            }
        // Work a session outside T3 did under a work hook's label (docs/dev/agent-team.md, Outside T3), as activity beside
        // dispatch's, so the page shows it at the top, under Activity, in the Outside view and on the agent's own view: its
        // receipts, checks and closing report, the person's check raised and answered, and a claim that ran out with its
        // ticket Active. Rhythm's words and titles only, never a receipt's text.
        await using (var outside = Command($"""
            SELECT x.at,x.what,x.ticket,p.slug,m.content,x.branch,x.label,x.moved,x.total FROM (
              SELECT q.written_at AS at,CASE WHEN q.source='outside' THEN 'raised'
                  WHEN q.kind='receipt' AND q.outcome_kind='verified' AND q.merged IS NOT NULL THEN 'verified-merged'
                  WHEN q.kind='receipt' AND q.outcome_kind='verified' THEN 'verified' WHEN q.kind='receipt' AND q.merged IS NOT NULL THEN 'merged'
                  ELSE q.kind END AS what,
                q.ticket,l.branch,q.claim_label AS label,q.sequence AS n,0::bigint AS moved,0::bigint AS total
              FROM work_receipts q LEFT JOIN work_lanes l ON l.id=q.lane
              WHERE q.source='outside' OR q.source='agent' AND q.claim_label LIKE 'Outside/%'
              UNION ALL
              SELECT q.answered_at,CASE WHEN q.answer='A' THEN 'checked' ELSE 'not-working' END,q.ticket,l.branch,q.claim_label,q.sequence,
                {Moved},{Closed}
              FROM work_receipts q LEFT JOIN work_lanes l ON l.id=q.lane WHERE q.source='outside' AND q.answer IS NOT NULL
              UNION ALL
              SELECT c.expires_at,'ran-out',c.memory_id,(work_lane_of(m.id)).branch,c.label,0,0,0
              FROM memory_work_claims c JOIN memories m ON m.id=c.memory_id JOIN memory_work w ON w.memory_id=m.id WHERE {RanOut}
            ) x JOIN memories m ON m.id=x.ticket LEFT JOIN memory_projects p ON p.id=m.project_id
            WHERE {Visible} ORDER BY x.at DESC,x.n DESC LIMIT 40
            """, readable))
        await using (var r = await outside.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
            {
                var at = r.GetFieldValue<DateTimeOffset>(0);
                var on = r.IsDBNull(5) ? "" : $" on {r.GetString(5)}";
                var agent = r.IsDBNull(6) ? "An agent" : Who(r.GetString(6)).Agent;
                var (who, tone, words) = r.GetString(1) switch
                {
                    "receipt" => (agent, "run", $"Receipt{on}"),
                    "verified" => (agent, "run", $"Verified{on}"),
                    "verified-merged" => (agent, "run", $"Verified and merged{on}"),
                    "merged" => (agent, "run", $"Branch merged{on}"),
                    "check" => (agent, "wait", "A check for a person"),
                    "closing" => (agent, "wait", $"Closing report{on} · waiting for your check"),
                    "raised" => ("Rhythm", "wait", $"Waiting for you to check the work{on}"),
                    "checked" => r.GetInt64(7) switch
                    {
                        0 => ("A person", "idle", "Checked by you · nothing moved"),
                        var moved when moved >= r.GetInt64(8) => ("A person", "run", "Checked by you · Done"),
                        var moved => ("A person", "run", $"Checked by you · {moved} of {r.GetInt64(8)} Done"),
                    },
                    "not-working" => ("A person", "stuck", "You marked it as not working"),
                    _ => (agent, "stuck", $"Claim ran out with the ticket Active{on}"),
                };
                items.Add((at, Item(at, "activity", r.IsDBNull(3) ? null : r.GetString(3), null, r.GetGuid(2).ToString("D"), who, tone,
                    $"{words} · {FirstLine(r.GetString(4), 100)}")));
            }
        await using (var actions = source.CreateCommand("""
            SELECT a.created_at,a.verb,a.state,a.target,t.collection,coalesce(t.title,'a session'),a.receipt->>'model'
            FROM agent_actions a LEFT JOIN agent_threads t ON t.connection_id=a.connection_id AND t.thread_id=a.target
            WHERE a.write_name IS NOT NULL AND a.write_name<>'managedArchive' ORDER BY a.created_at DESC LIMIT 40
            """))
        await using (var r = await actions.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
            {
                var (verb, state) = (r.GetString(1), r.GetString(2));
                var outcome = state switch { "confirmed" => "confirmed", "queued" => "queued", "refused" => "refused", "failed" => "failed", "unknown" => "outcome unknown", _ => "sent" };
                var text = verb switch
                {
                    "steer" => $"Message → {r.GetString(5)} · {outcome}",
                    "interrupt" => $"Interrupted {r.GetString(5)} · {outcome}",
                    "model" => $"Switched {r.GetString(5)} to {(r.IsDBNull(6) ? "another model" : r.GetString(6))} · same thread · {outcome}",
                    "answer" => $"Answered a question in {r.GetString(5)} · {outcome}",
                    "archive" => $"Archived {r.GetString(5)} · {outcome}",
                    "unarchive" => $"Brought back {r.GetString(5)} (archive undone) · {outcome}",
                    "fresh" => $"Started {r.GetString(5)} fresh · its own brief, earlier context cleared · {outcome}",
                    _ => $"Launched a session · {outcome}",
                };
                items.Add((r.GetFieldValue<DateTimeOffset>(0), Item(r.GetFieldValue<DateTimeOffset>(0), "dispatch", r.IsDBNull(4) ? null : r.GetString(4),
                    verb == "launch" ? null : r.GetString(3), null, "A person", state is "refused" or "failed" ? "stuck" : "run", text)));
            }
        items.AddRange(await Moves(readable, connections, null, MaxMoves, ct));
        foreach (var a in activity.OfType<JsonObject>())
            if (DateTimeOffset.TryParse((string?)a["at"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
                items.Add((at, Item(at, "activity", null, null, (string?)a["work"], (string?)a["agent"] ?? "An agent", "idle",
                    (string?)a["repo"] is { } repo ? $"{repo} · {a["text"]}" : (string)a["text"]!)));
        foreach (var h in handoffs.OfType<JsonObject>())
        {
            if ((string?)h["pickedAt"] is not { } picked || !DateTimeOffset.TryParse(picked, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) continue;
            var title = (bool?)h["private"] == true ? "a private hand-off" : (string)h["title"]!;
            var text = (string?)h["state"] == "done" ? $"Closed hand-off: {title}"
                : (string?)h["how"] == "t3" ? $"Picked up {title} · new T3 session with its context" : $"Picked up {title} · copied for another app";
            items.Add((at, Item(at, "handoff", Handoffs, (string?)h["thread"], null, (string?)h["by"] ?? "A person", (string?)h["state"] == "done" ? "idle" : "run", text)));
        }
        return new JsonArray([.. items.OrderByDescending(i => i.At).Take(MaxTimeline).Select(i => (JsonNode)i.Item)]);
    }

    // How many of the model pool's moves the timeline reads, and how many the Models tab lists (models.moves).
    const int MaxMoves = 40, RecentMoves = 8;

    // The model pool's moves (docs/dev/model-pool.md, Agent Team), newest first, at most `limit` shown, of every T3 the reader
    // reads or of the one named: each a timeline row scoped to its thread and its project, in Rhythm's own words, with the
    // link that opens its thread in T3. One reader for the timeline and the Models tab's Recent moves, so a move has one
    // wording. A thread that waits for usage shows its time, so the page draws it as out of usage. A move that took a thread
    // away is touched again when the thread returns: it keeps the time it was made (ModelMove.SetAt), or a return would show
    // the old move again as if it had just happened.
    async Task<List<(DateTimeOffset At, JsonObject Item)>> Moves(IReadOnlySet<string>? readable, IReadOnlyDictionary<Guid, Connection> connections,
        Guid? connection, int limit, CancellationToken ct)
    {
        var found = new List<(DateTimeOffset At, JsonObject Item)>();
        await using var moves = Command("""
            SELECT CASE WHEN m.returned_at IS NULL THEN m.updated_at ELSE m.created_at END,m.why,m.state,coalesce(m.from_target,m.from_model),
              coalesce(m.to_target,m.to_model),m.until,m.reason,m.thread,t.collection,m.connection_id,m.created_at,m.role
            FROM model_moves m JOIN connector_connections c ON c.id=m.connection_id AND (@all OR c.subject_id=ANY(@subjects))
            LEFT JOIN agent_threads t ON t.connection_id=m.connection_id AND t.thread_id=m.thread
            WHERE m.state<>'ignored' AND (@connection::uuid IS NULL OR m.connection_id=@connection) ORDER BY 1 DESC,m.id LIMIT @read
            """, readable);
        moves.Parameters.Add(new("connection", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)connection ?? DBNull.Value });
        // Some states draw no line (a move superseded, one still waiting to be sent): read past them, within a bound.
        moves.Parameters.AddWithValue("read", Math.Max(limit, MaxMoves));
        await using var r = await moves.ExecuteReaderAsync(ct);
        while (found.Count < limit && await r.ReadAsync(ct))
        {
            var at = r.GetFieldValue<DateTimeOffset>(0);
            var (why, state, from, to) = (r.GetString(1), r.GetString(2), r.IsDBNull(3) ? "its model" : r.GetString(3), r.IsDBNull(4) ? "another model" : r.GetString(4));
            DateTimeOffset? until = r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5);
            var reason = r.IsDBNull(6) ? null : r.GetString(6);
            (string Tone, string Text)? shown = (why, state) switch
            {
                ("limit", "waiting") when until is { } u => ("limit", reason is { } w && w.StartsWith("Waits for ", StringComparison.Ordinal) && !w.StartsWith("Waits for a model", StringComparison.Ordinal)
                    ? w : $"Out of usage on every model it may use · waits until {ModelPool.Clock(u, runtime.Zone, Now)}"),
                ("limit", "waiting") => ("limit", $"Stopped on a usage limit on {from} · {reason ?? "moves to another model"}"),
                ("limit", "sent") => ("limit", $"Stopped on a usage limit on {from} · continued on {to}"),
                ("limit", "done") => ("run", $"Stopped on a usage limit on {from} · continued on {to}"),
                ("learned", "done") => ("limit", $"Moved off {from} (out of usage) to {to}"),
                ("back", "done") => ("run", $"Moved back to {to}"),
                ("pin", "done") => ("run", r.GetString(11) switch
                {
                    "worker" => $"Worker set to its required target {to}",
                    "lead" => $"Lead set to its required target {to}",
                    _ => $"Orchestrator set to {to}",
                }),
                // A worker's or a lead's move to its required target that waits for the thread to be between turns says
                // why (ModelMoves.PendingRequired); one not looked at yet draws no line.
                ("pin", "waiting") when reason is not null => ("wait", reason),
                ("owner" or "outside", _) => ("idle", $"Switched by hand to {to} · stays until it next runs out"),
                ("launch", _) => ("idle", $"Launched on {to}, not on its first target {from}"),
                (_, "gave_up") => ("stuck", $"Gave up continuing in place: {reason ?? "see dispatch moves"}"),
                _ => null,
            };
            if (shown is not { } s) continue;
            var row = TimelineItem(at, "dispatch", r.IsDBNull(8) ? null : r.GetString(8), r.GetString(7), null, "Rhythm", s.Tone, s.Text);
            if (connections.TryGetValue(r.GetGuid(9), out var c)) row["link"] = T3Runtime.DeepLink(c, r.GetString(7));
            found.Add((at, row));
        }
        return found;
    }

    // Rhythm's own words for each dispatch event the timeline shows (dispatch_log.event): an event, a decision and a notice
    // by its name. None is ever shown by its raw name: a name the log's check allows that a kind does not use reads as the
    // plain words of the kind that does (FinishPagesTests walks every name the check allows).
    public static (string Tone, string Text) EventWords(string ev, string mode, string? reason) => ev switch
    {
        "mode" => (mode == "on" ? "run" : "wait", mode == "on" ? "Dispatch resumed" : mode == "paused" ? "Dispatch paused · running work continues, no new launches" : "Dispatch turned off"),
        "configured" => ("idle", "Dispatch settings changed"),
        "supervision_settings" => ("idle", "Supervision settings changed"),
        // An orchestrator review its thread's account move left unanswerable (migration 148): the reason says why, and what follows.
        "supervision_retired" => ("wait", reason ?? "An orchestrator review was retired after its thread moved to another account"),
        "switched" => ("idle", "Dispatch moved to another T3"),
        "fenced" => ("stuck", "Another engine runs dispatch on this T3, so this one waits"),
        "imported" => ("idle", "Earlier dispatch records carried over"),
        "held" => ("stuck", reason ?? "A launch is held for a person"),
        "released" => ("idle", reason ?? "A held launch was released"),
        "withdrawn" => ("stuck", reason ?? "An approval was withdrawn"),
        "unattributed" => ("stuck", "A claim names no approval it can be matched to"),
        "legacy_writer" => ("stuck", "An older page wrote Good to go"),
        // A lead held for a Full access sign-in waits on a person, not on usage (Dispatcher.LaunchLead).
        "waiting" => (reason?.StartsWith(T3Runtime.NeedsFullAccess, StringComparison.Ordinal) == true ? "wait" : "limit", reason ?? "Waiting for a model"),
        "woken" => ("run", reason ?? "Lead woken"),
        "resume" => ("limit", reason ?? "Resume"),
        "rules" => ("idle", "Project rules changed"),
        "orchestrator" => ("run", "Orchestrator set"),
        "upgrade" => ("idle", "Leads told of the dispatch rename"),
        "launched" => ("run", "Lead launched"),
        "bound" => ("run", "Lead's thread found"),
        "ended" => ("idle", reason is null ? "Ended by a person" : $"Ended by a person: {reason}"),
        "appointed" => ("run", "A lead appointed by hand"),
        "project_lead" => ("run", "A project lead appointed"),
        _ => ("idle", DecisionNames.TryGetValue(ev, out var d) ? d : NoticeNames.TryGetValue(ev, out var n) ? n.Text : "A dispatch event"),
    };

    static readonly Dictionary<string, string> DecisionNames = new(StringComparer.Ordinal)
    {
        ["assessment"] = "Recorded supervision review", ["appoint"] = "Appointed project lead", ["split"] = "Split project lead scope", ["route"] = "Assigned lead", ["self"] = "Lead took the work",
        ["worker"] = "Assigned worker", ["assign"] = "Assigned worker to the approved ticket", ["attach"] = "Added work to existing worker", ["wake"] = "Checked project lead",
        ["select"] = "Checked the worker account and model", ["recover"] = "Ended a claim no live thread could use",
        ["propose"] = "Gave tickets back to the orchestrator", ["refused"] = "Decision refused", ["escalate"] = "Raised a conflict",
        ["settle"] = "Settled a conflict", ["replace"] = "Replaced the project lead", ["file"] = "Filed a ticket it found",
        ["look"] = "Asked the checker to look at a goal", ["check"] = "The checker sent what it found", ["dispute"] = "Put a checker's finding to the owner",
    };

    public static string DecisionWords(string ev) => DecisionNames.TryGetValue(ev, out var words) ? words : "Routing decision";

    static readonly Dictionary<string, (string Tone, string Text)> NoticeNames = new(StringComparer.Ordinal)
    {
        ["supervision"] = ("run", "Orchestrator review requested"), ["alignment"] = ("wait", "Lead follow-up requested"),
        ["arrival"] = ("wait", "Handed to its project lead"), ["moved"] = ("wait", "Handed to another lead"), ["review"] = ("wait", "Waiting in Review"),
        ["owner_answer"] = ("run", "Owner response recorded"), ["team_check"] = ("wait", "Team check due"), ["missing_outcome"] = ("wait", "Lead follow-up due"),
        ["missing_lead"] = ("stuck", "Orchestrator follow-up due"), ["request"] = ("wait", "Waiting for a lead"),
        ["dependency"] = ("wait", "Waiting on another project"), ["interrupted"] = ("stuck", "Work stopped before it was done"),
        ["withdrawn"] = ("stuck", "Approval withdrawn"), ["blocked"] = ("wait", "Waiting on other work"),
        ["unblocked"] = ("run", "No longer waiting on other work"), ["pinned"] = ("stuck", "Claim ended: its model does not satisfy the ticket's pin"),
        ["limited"] = ("limit", "Stopped on a usage limit · resumes in the same thread"), ["resume"] = ("stuck", "Gave up resuming in place"),
        ["followup"] = ("idle", "Release follow-up due"), ["mode_capped"] = ("stuck", "A lead runs with fewer permissions than asked"),
        ["conflict"] = ("wait", "A conflict raised"), ["release"] = ("wait", "A release step for the orchestrator"),
        ["lead_unavailable"] = ("stuck", "The project lead is unavailable"), ["settled"] = ("run", "A conflict settled"),
        ["upgrade"] = ("idle", "Told of the dispatch rename"), ["lead_escalation"] = ("stuck", "Orchestrator follow-up due"),
        ["note"] = ("run", "The owner added a note"),
        ["checker"] = ("run", "The checker started on a goal"), ["looked"] = ("run", "The checker's look is in"),
    };

    public static (string Tone, string Text) NoticeWords(string ev, string? to) => ev switch
    {
        "lead_escalation" when to == "lead" => ("stuck", "Project lead follow-up due"),
        "lead_escalation" => ("stuck", "Orchestrator follow-up due"),
        _ => NoticeNames.TryGetValue(ev, out var n) ? n : ("idle", DecisionNames.TryGetValue(ev, out var d) ? d : EventWords(ev, "", null).Text),
    };

    // ---- the writes ----

    public async Task<JsonObject> Act(Guid principal, Guid dashboard, int version, string name, string verb, JsonElement change,
        IReadOnlySet<string>? readable, CancellationToken ct)
    {
        if (!Verbs.Contains(verb)) throw new DashboardWriteRefused($"A team write's verb is {string.Join(", ", Verbs)}.");
        return verb switch
        {
            "answer" => await Answer(principal, dashboard, version, name, change, readable, ct),
            "dispatch" => await Dispatch(principal, change, readable, ct),
            "pool" => await Pool(principal, change, readable, ct),
            "limit" => await Limit(principal, change, readable, ct),
            "rules" => await Rules(principal, change, readable, ct),
            "close" => await Close(principal, change, readable, ct),
            "status" => await Status(principal, change, readable, ct),
            "note" => await Note(principal, change, readable, ct),
            "grill" => await Grill(principal, dashboard, version, name, change, readable, ct),
            "charter" => await Charter(principal, verb, change, ct),
            "package" => await Package(principal, change, ct),
            _ => await Handoff(principal, change, readable, ct),
        };
    }

    static int Revision(JsonElement change, string what) =>
        change.TryGetProperty("revision", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n >= 1 ? n
            : throw new DashboardWriteRefused($"revision is the {what}'s revision this page read.");

    static Guid Id(JsonElement change, string member, string what) =>
        Guid.TryParse(DashboardWriter.Text(change, member, 36), out var id) ? id : throw new DashboardWriteRefused($"{member} is {what}'s id.");

    JsonObject Done(string verb, string state, string summary, JsonObject? more = null)
    {
        var answer = new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString("D"), ["verb"] = verb, ["state"] = state, ["code"] = null, ["reason"] = null,
            ["summary"] = summary.Length <= 300 ? summary : summary[..299] + "…", ["at"] = T3Runtime.Instant(Now),
        };
        foreach (var (k, v) in more ?? []) answer[k] = v?.DeepClone();
        return answer;
    }

    // Who asked, by name: the person the login speaks for; else, on the household's shared app login (which says nothing
    // of who is using it), the install's one person, or the household.
    async Task<string> Person(Guid principal, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT person_id FROM principals WHERE id=@p");
        cmd.Parameters.AddWithValue("p", principal);
        return PersonNamed(await cmd.ExecuteScalarAsync(ct) as string);
    }

    // A login's person by name (Person), from its person_id as principals keeps it.
    static string PersonNamed(string? person)
    {
        var config = RhythmConfig.Current;
        if (person is { Length: > 0 }) return config.DisplayName(person);
        return config.People.Count == 1 ? config.DisplayName(config.People[0].Id) : config.DisplayName(RhythmConfig.Household);
    }

    // A person answers one open check on a ticket (work_answer_check): A Completed, B Didn't work. Nothing is appended to
    // the ticket; the accountable lead is woken, and a ship check answered Completed makes its lane's verified tickets Done.
    async Task<JsonObject> AnswerOutcome(Guid principal, Guid work, Guid request, JsonElement change, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        await using var cmd = Command($"""
            SELECT work_answer_check(@p,q.id,@revision,@choice),q.source FROM work_receipts q JOIN memories m ON m.id=q.ticket
            WHERE q.id=@request AND m.id=@work AND {Visible}
            """,readable);
        cmd.Parameters.AddWithValue("p",principal);
        cmd.Parameters.AddWithValue("work",work);
        cmd.Parameters.AddWithValue("request",request);
        cmd.Parameters.AddWithValue("revision",Revision(change,"ticket"));
        cmd.Parameters.AddWithValue("choice",DashboardWriter.Text(change,"choice",1) ?? "");
        try
        {
            int written; string kind;
            await using (var r = await cmd.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct)) throw new DashboardWriteRefused("That work item isn't here.");
                (written, kind) = (r.GetInt32(0), r.GetString(1));
            }
            // The person's check of outside work wakes no lead: its Completed makes the closing report's tickets that are still
            // in Review and not closed again since Done, and says how many it moved.
            var summary = kind != "outside" ? "Answer recorded. The accountable lead has a pending notification."
                : DashboardWriter.Text(change, "choice", 1) != "A" ? "Answer recorded: the work stays in Review for rework."
                : await CheckedSummary(request, ct);
            return Done("answer","confirmed",summary, new JsonObject { ["work"]=work.ToString("D"), ["revision"]=written });
        }
        catch (PostgresException e) { throw new DashboardWriteRefused(e.MessageText); }
    }

    // How many tickets of its closing report the person's check of outside work moved to Done (work_answer_check moves each
    // with that check as its receipt), out of how many the report closed.
    // Only the events of the closing report's tickets, so the index on memory_events(memory_id) finds them.
    const string Moved = "(SELECT count(*) FROM memory_events e WHERE e.memory_id IN (SELECT y.ticket FROM work_receipts y WHERE y.report=(q.detail->'outside'->>'closing')::uuid AND y.kind='closing') "
        + "AND e.event='work_changed' AND e.detail->>'cause'='owner' AND e.detail->>'receipt'=q.id::text)";
    const string Closed = "(SELECT count(*) FROM work_receipts y WHERE y.report=(q.detail->'outside'->>'closing')::uuid AND y.kind='closing')";

    async Task<string> CheckedSummary(Guid check, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand($"SELECT {Moved},{Closed} FROM work_receipts q WHERE q.id=@q");
        cmd.Parameters.AddWithValue("q", check);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var (moved, total) = await r.ReadAsync(ct) ? (r.GetInt64(0), r.GetInt64(1)) : (0L, 0L);
        return moved == 0 ? "Answer recorded, and nothing moved: its tickets were closed again since or are no longer in Review."
            : moved >= total ? "Checked: the tickets its closing report names are Done."
            : $"Checked: {moved} of the {total} tickets its closing report names are Done; the others were closed again since or are no longer in Review.";
    }

    // An answer from Needs you: to a question T3 holds ({connection, thread, question, request} with answers, one per part,
    // or choice for a question of one part), sent back to the thread that asked (T3Runtime.AnswerFor); or to a check a
    // person must run ({work, decision, choice, revision}); or to a charter's suggestion or change ({suggestion, choice} or
    // {notice, choice}, AgentTeamCharter.cs).
    async Task<JsonObject> Answer(Guid principal, Guid dashboard, int version, string name, JsonElement change, IReadOnlySet<string>? readable,
        CancellationToken ct)
    {
        if (change.ValueKind == JsonValueKind.Object && (change.TryGetProperty("suggestion", out _) || change.TryGetProperty("notice", out _)))
            return await Charter(principal, "answer", change, ct);
        if (change.ValueKind == JsonValueKind.Object && change.TryGetProperty("thread", out _))
        {
            DashboardWriter.Only(change, "connection", "thread", "question", "choice", "answers", "request");
            return await runtime.AnswerFor(principal, dashboard, version, name, change, readable, ct);
        }
        DashboardWriter.Only(change, "work", "decision", "choice", "revision");
        var work = Id(change, "work", "the work item");
        var check = Guid.TryParse(DashboardWriter.Text(change, "decision", 36), out var id) ? id
            : throw new DashboardWriteRefused("decision is the check's id, as the feed gives it.");
        return await AnswerOutcome(principal, work, check, change, readable, ct);
    }

    const string Off = "Dispatch is off. An operator turns it on with rhythm dispatch resume.";

    // Pause or resume dispatch on a T3 (the one named, or the only one): a pause stops new launches, wakes and moves and lets
    // the running work go on (drain); off is the operator's.
    async Task<JsonObject> Dispatch(Guid principal, JsonElement change, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        // The supervision switches are this write too, told apart by their change (AgentTeamSupervision.cs): Agent Team
        // declares all 12 writes a page may (Dashboards.MaxWrites).
        if (Supervising(change)) return await Supervision(principal, change, readable, ct);
        DashboardWriter.Only(change, "mode", "connection");
        var mode = DashboardWriter.Text(change, "mode", 10) is { } m && m is DispatchSettings.Paused or DispatchSettings.On ? m
            : throw new DashboardWriteRefused("mode is paused or on.");
        Guid? named = DashboardWriter.Text(change, "connection", 36) is { } c ? Guid.TryParse(c, out var id) ? id
            : throw new DashboardWriteRefused("connection is the T3 connection's id.") : null;
        var store = new DispatchStore(source);
        DispatchSettings k;
        try { k = await store.Only(named, ct); }
        catch (ConnectorRefused e) { throw new DashboardWriteRefused(e.Message); }
        // Only a T3 of a subject the reader reads: another person's T3 is theirs to pause.
        if (readable is not null && (await new ConnectorStore(source).Connection(k.Connection, ct) is not { } owner || !readable.Contains(owner.Subject)))
            throw new DashboardWriteRefused("This T3 is not one you can see: its own people pause or resume it.");
        if (k.Mode == DispatchSettings.Off) throw new DashboardWriteRefused(Off);
        if (k.Mode == mode) return Done("dispatch", "unchanged", mode == DispatchSettings.On ? "Dispatch is already on." : "Dispatch is already paused.",
            new JsonObject { ["mode"] = mode, ["connection"] = k.Connection.ToString("D") });
        try { k = await store.SetMode(principal, k.Connection, mode, mode == DispatchSettings.Paused ? "Paused from Agent Team." : "Resumed from Agent Team.", ct); }
        catch (ConnectorRefused e) { throw new DashboardWriteRefused(e.Message); }
        return Done("dispatch", "confirmed", mode == DispatchSettings.Paused ? "Dispatch paused · running work continues, nothing new starts" : "Dispatch resumed",
            new JsonObject { ["mode"] = k.Mode, ["connection"] = k.Connection.ToString("D") });
    }

    // A hand-off picked up once: in a personal T3 session (how t3, launched at full access in the T3 project mapped to
    // agent-handoffs, told to read the note itself), copied for another app (how copy, picked up by the person), or marked
    // done. Each names the note's revision it read. A hand-off pickup that is still live refuses another, whoever asks.
    async Task<JsonObject> Handoff(Guid principal, JsonElement change, IReadOnlySet<string>? readable, CancellationToken ct)
    {
        DashboardWriter.Only(change, "note", "revision", "how", "request");
        var note = Id(change, "note", "the hand-off note");
        var revision = Revision(change, "hand-off");
        var how = DashboardWriter.Text(change, "how", 10) is { } h && h is "t3" or "copy" or "done" ? h
            : throw new DashboardWriteRefused("how is t3 (continue in a T3 session), copy (for another app) or done.");
        Guid? request = how == "t3"
            ? Guid.TryParse(DashboardWriter.Text(change, "request", 36), out var rq) && rq != Guid.Empty ? rq
                : throw new DashboardWriteRefused("request is this action's own id (a UUID the page makes once per action), so a second click is the same action.")
            : null;
        string content, scope;
        int current;
        await using (var cmd = Command($"""
            SELECT m.scope,m.revision,m.content FROM memories m JOIN memory_projects p ON p.id=m.project_id
            WHERE m.id=@id AND p.slug='{Handoffs}' AND {Visible} AND NOT EXISTS(SELECT 1 FROM memory_work w WHERE w.memory_id=m.id)
              AND NOT ('agent-activity'=ANY(m.tags) OR 'agent-activity-log'=ANY(m.tags) OR m.content LIKE 'ACTIVITY log of coding agents%')
            """, readable))
        {
            cmd.Parameters.AddWithValue("id", note);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new DashboardWriteRefused("That isn't a hand-off here.");
            (scope, current, content) = (r.GetString(0), r.GetInt32(1), r.GetString(2));
        }
        if (current != revision) throw new DashboardWriteRefused($"The hand-off changed since this page read it (revision {current} now). Reload, then try again.");
        var who = await Person(principal, ct);
        var title = HandoffHead().Match(FirstLine(content, 300)) is { Success: true } head && head.Groups[3].Value.Trim().Length > 0
            ? head.Groups[3].Value.Trim() : FirstLine(content);
        var named = scope == "private" ? "a private hand-off" : title;
        Connection? connection = null;
        string? project = null;
        PickedTarget? target = null;
        if (how == "t3")
        {
            (connection, project, target, var reason) = await PersonalProject(readable, ct);
            if (reason is not null) throw new DashboardWriteRefused(reason);
        }

        // The handoff_pickups row decides, under its lock: one live hand-off pickup at a time, and nothing after done.
        await using (var c = await source.OpenConnectionAsync(ct))
        await using (var tx = await c.BeginTransactionAsync(ct))
        {
            await using (var lk = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended('rhythm-handoff:'||@n::text,0))", c, tx))
            {
                lk.Parameters.AddWithValue("n", note);
                await lk.ExecuteNonQueryAsync(ct);
            }
            await using (var check = new NpgsqlCommand("SELECT state,by_label,until,request_id FROM handoff_pickups WHERE memory_id=@n", c, tx))
            {
                check.Parameters.AddWithValue("n", note);
                await using var r = await check.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct))
                {
                    var (state, by, until, earlier) = (r.GetString(0), r.GetString(1), r.IsDBNull(2) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(2),
                        r.IsDBNull(3) ? (Guid?)null : r.GetGuid(3));
                    if (state == "done")
                    {
                        if (how == "done") return Done("handoff", "unchanged", $"{Capital(named)} is already done.", new JsonObject { ["note"] = note.ToString("D") });
                        throw new DashboardWriteRefused("That hand-off is done.");
                    }
                    if (how != "done" && until > Now)
                    {
                        // The same continuation asked again (a second click, or the page after a restart) is answered from its record.
                        if (how == "t3" && earlier == request && await runtime.Agents.Action(request!.Value, ct) is { } recorded)
                            return Done("handoff", recorded.State, $"Continuing {named} in T3", new JsonObject { ["note"] = note.ToString("D"),
                                ["thread"] = recorded.Receipt?["threadId"]?.DeepClone(), ["request"] = recorded.Id.ToString("D") });
                        throw new DashboardWriteRefused($"{by} picked it up already (until {T3Runtime.Instant(until)}); a hand-off is continued once.");
                    }
                }
            }
            await using (var set = new NpgsqlCommand("""
                INSERT INTO handoff_pickups(memory_id,state,how,revision,by_label,principal_id,connection_id,request_id,thread_id,until)
                VALUES(@n,@state,@how,@rev,@by,@p,@c,@req,NULL,@until)
                ON CONFLICT(memory_id) DO UPDATE SET state=excluded.state,how=excluded.how,revision=excluded.revision,by_label=excluded.by_label,
                  principal_id=excluded.principal_id,connection_id=excluded.connection_id,request_id=excluded.request_id,thread_id=NULL,
                  until=excluded.until,updated_at=now()
                """, c, tx))
            {
                set.Parameters.AddWithValue("n", note);
                set.Parameters.AddWithValue("state", how == "done" ? "done" : "picked_up");
                set.Parameters.AddWithValue("how", how);
                set.Parameters.AddWithValue("rev", revision);
                set.Parameters.AddWithValue("by", how == "t3" ? "A T3 session" : who);
                set.Parameters.AddWithValue("p", principal);
                set.Parameters.Add(new("c", NpgsqlDbType.Uuid) { Value = (object?)connection?.Id ?? DBNull.Value });
                set.Parameters.Add(new("req", NpgsqlDbType.Uuid) { Value = (object?)request ?? DBNull.Value });
                set.Parameters.Add(new("until", NpgsqlDbType.TimestampTz) { Value = how == "done" ? DBNull.Value : Now.Add(PickupFor).UtcDateTime });
                await set.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
        if (how == "done") return Done("handoff", "confirmed", $"Closed {named}", new JsonObject { ["note"] = note.ToString("D") });
        if (how == "copy") return Done("handoff", "confirmed", $"Picked up {named} · copied for another app", new JsonObject { ["note"] = note.ToString("D") });

        // Continue in T3: a session of its own in the personal project, at full access, told to read the note itself. Its
        // words never travel in the message: the session reads them through its own Rhythm connection, as its reader may.
        var sessionTitle = $"Hand-off: {(scope == "private" ? "private" : title)}";
        if (sessionTitle.Length > T3Runtime.MaxTitle) sessionTitle = sessionTitle[..(T3Runtime.MaxTitle - 1)] + "…";
        var message = $"Rhythm hand-off: continue it with the person who picked it up. Read the hand-off note {note:D} (revision {revision}) with Rhythm's get tool; "
            + "it is your context. Rhythm marks it picked up by this session for 24 hours so no other session takes it. When it is finished, update the note so its "
            + "first word is DONE and add a line on what happened; if you stop before it is done, leave a new OPEN hand-off saying where it stands.";
        AgentAction action;
        try { action = await runtime.LaunchFor(principal, connection!, project!, sessionTitle, message, request!.Value, ct, target!.Selection(), HandoffMode); }
        catch (ConnectorRefused e)
        {
            await Forget(note, request!.Value, ct);
            throw new DashboardWriteRefused(e.Message);
        }
        if (action.State is AgentAction.Refused or AgentAction.Failed)
        {
            await Forget(note, request!.Value, ct);
            // Refused for the model options it sent: that target is passed over until the pool is saved again, as for a lead.
            if (action.Code == T3Runtime.OptionsRefused)
            {
                await new ModelStore(source).PassOver(connection!.Id, target!, ct);
                throw new DashboardWriteRefused($"T3 refused the model options sent by the launch on {target!.Name}. Check its option and effort, then save the pool.");
            }
            throw new DashboardWriteRefused(action.Reason ?? "T3 refused the session.");
        }
        var thread = action.Receipt?["threadId"]?.GetValue<string>();
        // Picked up by the session, by its label: "<session title> - <agent>".
        var label = $"{sessionTitle} - {target!.Name}";
        if (label.Length > 120) label = label[..119] + "…";
        if (thread is not null)
            await using (var bind = source.CreateCommand("UPDATE handoff_pickups SET thread_id=@t,by_label=@by,updated_at=now() WHERE memory_id=@n AND request_id=@r"))
            {
                bind.Parameters.AddWithValue("t", thread); bind.Parameters.AddWithValue("n", note); bind.Parameters.AddWithValue("r", request!.Value);
                bind.Parameters.AddWithValue("by", label);
                await bind.ExecuteNonQueryAsync(ct);
            }
        return Done("handoff", action.State, $"Session started in T3 with {named} as its context", new JsonObject
        {
            ["note"] = note.ToString("D"), ["thread"] = thread, ["request"] = action.Id.ToString("D"),
            ["link"] = thread is null ? null : T3Runtime.DeepLink(connection!, thread),
        });
    }

    // A continuation that started nothing leaves the hand-off open again.
    async Task Forget(Guid note, Guid request, CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("DELETE FROM handoff_pickups WHERE memory_id=@n AND request_id=@r AND state='picked_up'");
        cmd.Parameters.AddWithValue("n", note); cmd.Parameters.AddWithValue("r", request);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
