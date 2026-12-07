using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Connectors;
using Npgsql;

namespace Knowledge.Cli;

// `rhythm dispatch`: the operator's side of dispatch (docs/dev/dispatch.md, Commands). Each T3 has its own settings row;
// a command that acts on one takes --connection <id> and may leave it out while the install has one.
//
//   dispatch status                                    per T3: mode, board, orchestrator, leads, approvals, notices, moves, rules
//   dispatch configure --connection <id> [--board <id>] [--writes a,b] [--brief-file <f> | --no-brief] [--page-settings on|off]
//                      [--grill-prompt <text> | --grill-prompt-file <f> | --no-grill-prompt]
//                                                      the T3's row (made off) or a change to it; its board, writes or brief
//                                                      refused while it is on; --page-settings alone (with or without
//                                                      --connection) lets a page change ship, the lead pin and the pool;
//                                                      the grill prompt alone, likewise, is the first message of a session
//                                                      Projects' Grill it starts, {ticket} where the ticket's id goes
//   dispatch pause|resume|off [--reason <text>]        the T3's mode
//   dispatch orchestrator <thread>|none                the orchestrator's thread
//   dispatch rules [<project> [--ship on|off] [--auto-approve <type,..>|none] [--lead <pin>|none] [--worker <pin>|none]
//                  [--mode <mode>|default]]            a project's rules (by slug; its id when two projects share it); its
//                                                      worker pin is for its tickets that carry no pin of their own
//   dispatch policy <project>                          its delivery policy, read only, for a publisher (DispatchPolicy.cs): one
//                                                      JSON line, or a plain reason and exit 1 when anything is missing,
//                                                      ambiguous or off
//   dispatch completion <ticket>                       its completion checks and what is verified of them, read only, for a
//                                                      lead's completion check (DispatchCompletion.cs): one JSON line, or a
//                                                      plain reason and exit 1
//   dispatch queue <project>                           its leads, approvals waiting, by lead, dependencies, gaps, decisions
//   dispatch appoint <ticket> --revision <n> --lead <thread> --source <reference>
//                                                      the owner appoints a lead by hand
//   dispatch end <ticket>|<lead> --reason <text>       ends a dispatched ticket (its approval withdrawn) or a lead
//   dispatch bind <lead> <thread>                      a held lead settled by the thread a person found
//   dispatch inbox [--all] | ack <notice> [<notice> ..] notices for a person; acknowledged once handled
// The model pool (docs/dev/model-pool.md). T3's models are as the engine last read them (these commands do not reach T3):
//   dispatch pool | pool auto | pool set < pool.json | pool reserve <instance>.. | pool orchestrator <pin>|none
//   dispatch limits | limit <target>|<instance>:<model> --until <time> | limit clear <target>|<instance>:<model>
//   dispatch moves [--all] | move <thread> <target>
public static class DispatchCommand
{
    public const string Usage = "dispatch status | configure --connection <id> [--board <id>] [--writes a,b] [--brief-file <f> | --no-brief] [--page-settings on|off] "
        + "[--grill-prompt <text> | --grill-prompt-file <f> | --no-grill-prompt] "
        + "| supervision [--review on|off] [--minutes N] [--archive off|all|THREAD] [--grace-minutes N] | pause|resume|off [--reason <text>] | orchestrator <thread>|none "
        + "| rules [<project> [--ship on|off] [--auto-approve <type,..>|none] [--lead <pin>|none] [--worker <pin>|none] [--mode <mode>|default]] | policy <project> | completion <ticket> | queue <project> "
        + "| appoint <ticket> --revision <n> --lead <thread> --source <reference> | end <ticket>|<lead> --reason <text> | bind <lead> <thread> "
        + "| inbox [--all] | ack <notice>.. "
        + "| routing [catalog [search] | orchestrator | <project> lead|worker] [set < policy.json] "
        + "| pool [auto | set < pool.json | reserve <instance>.. | orchestrator <pin>|none] "
        + "| limits | limit <target>|<instance>:<model> --until <time> | limit clear <target>|<instance>:<model> | moves [--all] | move <thread> <target> "
        + "(each with --connection <id> when more than one T3 dispatches)";

    static readonly string[] Valued = ["--connection", "--board", "--writes", "--brief-file", "--reason", "--ship", "--auto-approve", "--lead", "--worker",
        "--review", "--minutes", "--archive", "--grace-minutes", "--mode", "--revision", "--source", "--until", "--person", "--page-settings", "--grill-prompt", "--grill-prompt-file"];

    public static async Task<int> Run(string[] args, TextReader input, TextWriter o, CancellationToken ct, NpgsqlDataSource? source = null, T3Runtime? runtime = null)
    {
        await using var owned = source is null ? NpgsqlDataSource.Create(Engine.EngineConnection()) : null;
        var db = source ?? owned!;
        var store = new DispatchStore(db);
        string? Option(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        // The words that are no option nor an option's value.
        var plain = args.Where((a, i) => !a.StartsWith("--", StringComparison.Ordinal) && (i == 0 || !Valued.Contains(args[i - 1]))).ToArray();
        Guid? Named() => Option("--connection") is { } c ? Guid.TryParse(c, out var id) ? id : throw new ConnectorRefused("--connection is a connection id.") : null;
        async Task<DispatchSettings> Settings() => await store.Only(Named(), ct);
        async Task<Guid> Operator() => await new Principals(db).System(Dispatcher.OperatorName, ct);
        try
        {
            switch (plain.FirstOrDefault())
            {
                case "status": await Status(store, o, ct); return 0;
                case "supervision":
                {
                    var k = await Settings();
                    int? Minutes(string key) => !args.Contains(key) ? null : int.TryParse(Option(key), out var n)
                        ? n : throw new ConnectorRefused($"{key} requires a whole number of minutes.");
                    bool? review = args.Contains("--review") ? Option("--review") switch
                    { "on" => true, "off" => false, _ => throw new ConnectorRefused("--review takes on or off.") } : null;
                    var archive = Option("--archive");
                    if (args.Contains("--archive") && (string.IsNullOrEmpty(archive) || archive.StartsWith("--")))
                        throw new ConnectorRefused("--archive takes off, all, or one exact thread id.");
                    var cadence = Minutes("--minutes");
                    var grace = Minutes("--grace-minutes");
                    if (review.HasValue || archive is not null || cadence.HasValue || grace.HasValue)
                        await store.SetSupervision(await Operator(), k.Connection, review, cadence, archive, grace, ct);
                    o.WriteLine((await store.SupervisionStatus(k.Connection, ct)).ToJsonString());
                    return 0;
                }
                case "routing":
                {
                    var settings = await Settings();
                    var models = new ModelStore(db);
                    var (pool, catalog, _) = await models.KeptPool(settings.Connection, ct);
                    if (plain is ["routing","catalog",var query])
                    {
                        if (string.IsNullOrWhiteSpace(query) || query.Length > 120 || query.Any(char.IsControl))
                            throw new ConnectorRefused("Supply a model name of up to 120 characters.");
                        var connectors = new ConnectorStore(db);
                        if (await connectors.Connection(settings.Connection,ct) is not { Live:true } live)
                            throw new ConnectorRefused("The T3 connection is unavailable.");
                        runtime ??= new T3Runtime(connectors,new AgentStore(db),new ConnectorCredentials(ConnectorCredentials.DefaultDirectory));
                        await runtime.DiscoverModels(live,query,ct);
                        (catalog,_) = await models.KeptOffer(settings.Connection,ct);
                    }
                    if (plain is ["routing","catalog"] or ["routing","catalog",_]) { o.WriteLine(catalog.Json().ToJsonString()); return 0; }
                    if (plain is ["routing","orchestrator"])
                    {
                        var scoped = AccountRouting.Scope(pool,catalog,null,"orchestrator");
                        var pick = ModelPool.Pick(scoped,catalog,await models.Limits(settings.Connection,ct),"orchestrator",Pin.Parse(pool.Orchestrator,bare:true),DateTimeOffset.UtcNow);
                        o.WriteLine(new JsonObject { ["target"] = pick.Target is null ? null : Dispatcher.DelegateTarget(pick.Target), ["reason"] = pick.Reason }.ToJsonString());
                        return pick.Target is null ? 1 : 0;
                    }
                    if (plain is ["routing", "orchestrator", "set"])
                    {
                        var row = JsonNode.Parse(await input.ReadToEndAsync(ct)) as JsonObject ?? throw new ConnectorRefused("Supply the orchestrator role.");
                        var routing = pool.Routing?.DeepClone().AsObject() ?? throw new ConnectorRefused("Save the global account pools first.");
                        routing["orchestrator"] = row;
                        await models.SaveRouting(await Operator(), settings.Connection, null, null, routing, pool.Revision, false, ct);
                        o.WriteLine(row.ToJsonString());
                        return 0;
                    }
                    var set = plain.LastOrDefault() == "set";
                    var words = set ? plain[..^1] : plain;
                    if (words.Length != 1 && !(words.Length == 3 && words[2] is "lead" or "worker"))
                        throw new ConnectorRefused("routing [catalog|orchestrator|<project> lead|worker] [set < policy.json]");
                    Guid? project = words.Length == 3 ? await Project(store,words[1],ct) : null;
                    var role = words.ElementAtOrDefault(2);
                    if (set)
                    {
                        var json = JsonNode.Parse(await input.ReadToEndAsync(ct)) as JsonObject ?? throw new ConnectorRefused("Supply one policy object.");
                        await models.SaveRouting(await Operator(),settings.Connection,project,role,json,pool.Revision,false,ct);
                        (pool,_,_) = await models.KeptPool(settings.Connection,ct);
                    }
                    o.WriteLine((role is null ? pool.Routing : AccountRouting.Row(pool,project,role))?.ToJsonString() ?? "{}");
                    return 0;
                }
                case "configure":
                {
                    // Page settings alone change nothing else of the T3's row, and name the T3 only when more than one dispatches.
                    bool? page = args.Contains("--page-settings") ? Option("--page-settings") switch
                    {
                        "on" => true, "off" => false,
                        _ => throw new ConnectorRefused("--page-settings is on or off."),
                    } : null;
                    // So does Grill's prompt (docs/dev/agent-team.md, Projects): given as text or in a file, or cleared.
                    var grill = Option("--grill-prompt") ?? (Option("--grill-prompt-file") is { } g ? await File.ReadAllTextAsync(g, ct) : null);
                    if (args.Contains("--grill-prompt") && Option("--grill-prompt") is null || args.Contains("--grill-prompt-file") && grill is null)
                        throw new ConnectorRefused("--grill-prompt takes the prompt's text, with {ticket} where the ticket's id goes.");
                    var clearGrill = args.Contains("--no-grill-prompt");
                    if (clearGrill && grill is not null) throw new ConnectorRefused("Give a grill prompt or --no-grill-prompt, not both.");
                    var only = (page is not null || grill is not null || clearGrill) && !args.Any(a => a is "--board" or "--writes" or "--brief-file" or "--no-brief");
                    var connection = Named() ?? (only ? (await Settings()).Connection : throw new ConnectorRefused("Name the T3: --connection <id>."));
                    Guid? board = Option("--board") is { } b ? Guid.TryParse(b, out var bid) ? bid : throw new ConnectorRefused("--board is a dashboard id.") : null;
                    var brief = Option("--brief-file") is { } f ? await File.ReadAllTextAsync(f, ct) : null;
                    var writes = Option("--writes")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    await store.Configure(await Operator(), connection, board, brief, args.Contains("--no-brief"), writes, ct, pageSettings: page,
                        grillPrompt: grill, clearGrill: clearGrill);
                    await Status(store, o, ct);
                    return 0;
                }
                case "pause" or "resume" or "off":
                {
                    var k = await Settings();
                    await store.SetMode(await Operator(), k.Connection,
                        plain[0] switch { "pause" => DispatchSettings.Paused, "resume" => DispatchSettings.On, _ => DispatchSettings.Off }, Option("--reason"), ct);
                    await Status(store, o, ct);
                    return 0;
                }
                case "orchestrator" when plain.Length >= 2:
                {
                    var k = await Settings();
                    await store.SetOrchestrator(await Operator(), k.Connection, plain[1] == "none" ? null : plain[1], ct);
                    o.WriteLine(plain[1] == "none" ? "No orchestrator: approvals no lead can take wait." : $"The orchestrator is {plain[1]}.");
                    return 0;
                }
                case "rules": return await RulesCommand(plain, Option, o, db, store, Settings, Operator, ct);
                // Read only, and nothing else on its line: no option, no T3, no login made.
                case "policy" when args.Length == 2 && plain.Length == 2:
                    o.WriteLine((await DispatchPolicy.Read(db, plain[1], ct)).ToJsonString());
                    return 0;
                case "completion" when args.Length == 2 && plain.Length == 2:
                    o.WriteLine((await DispatchCompletion.Read(db, plain[1], ct)).ToJsonString());
                    return 0;
                case "queue" when plain.Length == 2:
                {
                    var project = await Project(store, plain[1], ct);
                    var queue = await store.Queue(project, ct);
                    // Use the pool of the T3 that will actually dispatch the ticket. Its rules can be kept on another T3.
                    var connection = await store.ConnectionOf(project, ct);
                    queue["workers"] = connection is { } id && (Named() is not { } named || named == id)
                        ? await Workers(db, id, project, ct) : null;
                    o.WriteLine(queue.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                    return 0;
                }
                case "appoint" when plain.Length >= 2 && Guid.TryParse(plain[1], out var ticket):
                {
                    if (!int.TryParse(Option("--revision"), out var revision) || Option("--lead") is not { } thread || Option("--source") is not { } reference)
                        throw new ConnectorRefused("Name the ticket's revision, the lead's thread and the authorization: --revision <n> --lead <thread> --source <reference>.");
                    var k = await Settings();
                    var lead = await store.AppointOwner(await Operator(), k.Connection, ticket, revision, thread, reference, ct);
                    var row = await store.Lead(lead, ct);
                    o.WriteLine($"Lead {lead:D} ({thread}) leads {ticket:D}"
                        + (row?.ProjectLead == true ? "; it is its project's lead." : row?.ReportsTo is { } pl ? $"; it reports to project lead {pl:D}." : "."));
                    return 0;
                }
                case "end" when plain.Length >= 2 && Guid.TryParse(plain[1], out var id):
                {
                    var reason = Option("--reason") ?? throw new ConnectorRefused("Say why it ends: --reason <text>.");
                    var ended = await store.Lead(id, ct) is not null ? await store.EndLead(await Operator(), id, reason, ct) : await store.EndTicket(await Operator(), id, reason, ct);
                    o.WriteLine((bool?)ended["ended"] == true ? ended.ToJsonString() : (string?)ended["reason"] ?? "Nothing to end.");
                    return 0;
                }
                case "bind" when plain.Length >= 3 && Guid.TryParse(plain[1], out var lead):
                    o.WriteLine(await store.Bind(await Operator(), lead, plain[2], ct) ? "Bound: the lead runs in that thread." : "Nothing bound: that lead is not held.");
                    return 0;
                case "inbox":
                    o.WriteLine(new JsonArray([.. (await store.Inbox(args.Contains("--all"), 200, ct)).Select(r => (JsonNode)r)]).ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                    return 0;
                case "ack" when plain.Length >= 2:
                {
                    var ids = plain[1..].Select(a => long.TryParse(a, out var n) && n > 0 ? n : throw new ConnectorRefused("ack takes notice numbers (dispatch inbox).")).ToArray();
                    o.WriteLine($"Acknowledged {await store.Ack(await Operator(), ids, ct)} notice(s).");
                    return 0;
                }
                case "pool": return await PoolCommand(plain, input, o, db, Operator, Settings, ct);
                case "limits":
                {
                    var k = await Settings();
                    var models = new ModelStore(db);
                    var (pool, _, _) = await models.KeptPool(k.Connection, ct);
                    var limits = await models.Limits(k.Connection, ct);
                    if (limits.Count == 0) o.WriteLine("No usage limit is live.");
                    foreach (var l in limits)
                    {
                        var targets = pool.Targets.Where(t => t.Instance == l.Instance && (l.Model == "*" || t.Model == l.Model)).Select(t => t.Name).ToArray();
                        o.WriteLine($"{(targets.Length == 0 ? "(no target)" : string.Join(",", targets))} {l.Instance} {l.Model}{(l.Window is { } w ? $" window {w}" : "")} "
                            + $"until {T3Runtime.Instant(l.Until)} ({l.UntilFrom}, {l.SetBy}), observed {T3Runtime.Instant(l.ObservedAt)}");
                    }
                    return 0;
                }
                case "limit" when plain.Length >= 3 && plain[1] == "clear":
                {
                    var k = await Settings();
                    var (instance, models) = await LimitKey(db, k.Connection, plain[2], ct);
                    var ended = await new ModelStore(db).ClearLimit(k.Connection, instance, models, await Operator(), ct);
                    o.WriteLine(ended == 0 ? "No live limit on that key." : $"Ended {ended} live limit(s) on {plain[2]}.");
                    return 0;
                }
                case "limit" when plain.Length >= 2:
                {
                    var until = Option("--until") is { } when ? Instant(when) : throw new ConnectorRefused("Name when its usage returns: --until <time with its offset>.");
                    if (until <= DateTimeOffset.UtcNow) throw new ConnectorRefused("Name a future time with its offset, such as 2026-12-01T15:00Z.");
                    var k = await Settings();
                    var (instance, models) = await LimitKey(db, k.Connection, plain[1], ct);
                    foreach (var model in models.Take(1))
                        await new ModelStore(db).Limit(k.Connection, instance, model, null, until, "owner", 0, null, null, "owner", await Operator(), ct);
                    o.WriteLine($"{plain[1]} is out of usage until {T3Runtime.Instant(until)}: nothing is launched or moved there until then.");
                    return 0;
                }
                case "moves":
                {
                    var k = await Settings();
                    var moves = await new ModelStore(db).Moves(k.Connection, !args.Contains("--all"), 100, ct);
                    if (moves.Count == 0) o.WriteLine(args.Contains("--all") ? "No moves." : "No move is in flight.");
                    foreach (var m in moves)
                        o.WriteLine($"{T3Runtime.Instant(m.CreatedAt)} {m.Why} {m.State} {m.Role} {m.Thread}: {m.FromTarget ?? m.FromModel ?? "-"} -> {m.ToTarget ?? m.ToModel ?? "-"}"
                            + $"{(m.Until is { } u ? $" until {T3Runtime.Instant(u)}" : "")}{(m.Attempts > 0 ? $", attempts {m.Attempts}" : "")}"
                            + $"{(m.ReturnedAt is { } back ? $", returned {T3Runtime.Instant(back)}" : "")}{(m.Reason is { } why ? $": {why}" : "")}");
                    return 0;
                }
                case "move" when plain.Length >= 3:
                {
                    var k = await Settings();
                    var models = new ModelStore(db, await Operator());
                    var role = await models.RoleOf(k.Connection, plain[1], ct)
                        ?? throw new ConnectorRefused("Move only a thread dispatch follows: a worker in a dispatched lane, a running lead or the orchestrator.");
                    var (pool, offer, _) = await models.KeptPool(k.Connection, ct);
                    (pool, _) = await models.ForThread(pool, offer, k.Connection,plain[1],ct);
                    var target = pool.Targets.FirstOrDefault(t => t.Name == plain[2])
                        ?? throw new ConnectorRefused($"A target is one of {string.Join(", ", pool.Targets.Select(t => t.Name))}.");
                    var thread = await new AgentStore(db).Thread(k.Connection, plain[1], ct);
                    var id = await models.AddMove(k.Connection, plain[1], role, "owner", (thread?.Provider, thread?.Model, null), (target.Instance, target.Model, target.Effort, target.Name),
                        null, ModelMove.Waiting, $"owner:{Guid.NewGuid():D}", ct, reason: "Asked by the operator.", principal: await Operator());
                    o.WriteLine(id is null ? "A move of that thread is in flight already: try again once it settles (dispatch moves)."
                        : $"The {role} moves to {target.Name} between turns (after any question it holds is answered), and stays there until it next runs out.");
                    return 0;
                }
                default: o.WriteLine(Usage); return 2;
            }
        }
        catch (ConnectorRefused e) { o.WriteLine(e.Message); return 1; }
        catch (MemoryRefused e) { o.WriteLine(e.Message); return 1; }
        catch (JsonException e) { o.WriteLine($"Invalid JSON: {e.Message}"); return 1; }
    }

    // A project by its slug, or its id when two share it.
    internal static async Task<Guid> Project(DispatchStore store, string named, CancellationToken ct)
    {
        if (Guid.TryParse(named, out var id)) return id;
        return await store.ProjectsNamed(named, ct) switch
        {
            [var one] => one,
            [] => throw new ConnectorRefused("No project by that slug."),
            _ => throw new ConnectorRefused($"Two projects share the slug {named}: name its id."),
        };
    }

    static async Task<int> RulesCommand(string[] plain, Func<string, string?> option, TextWriter o, NpgsqlDataSource db, DispatchStore store,
        Func<Task<DispatchSettings>> settings, Func<Task<Guid>> @operator, CancellationToken ct)
    {
        var work = new WorkStore(db);
        if (plain.Length >= 2)
        {
            var project = await Project(store, plain[1], ct);
            bool? ship = option("--ship") switch { null => null, "on" => true, "off" => false, _ => throw new ConnectorRefused("--ship is on or off.") };
            IReadOnlyList<string>? auto = option("--auto-approve") switch
            {
                null => null, "none" => [],
                var list => list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            };
            var lead = option("--lead") switch
            {
                null => null, "none" => "",
                var named => Pin.Parse(named)?.Text ?? throw new ConnectorRefused("A lead pin is model:<name>[@effort] (falls back) or model-require:<name>[@effort] (waits), or none."),
            };
            // The pin of the project's tickets that carry none of their own (a ticket's own pin still comes first).
            var worker = option("--worker") switch
            {
                null => null, "none" => "",
                var named => Pin.Parse(named)?.Text ?? throw new ConnectorRefused("A worker pin is model:<name>[@effort] (falls back) or model-require:<name>[@effort] (waits), or none."),
            };
            var mode = option("--mode") switch
            {
                null => null, "default" => "",
                var named when T3Runtime.RuntimeModes.Contains(named) => named,
                _ => throw new ConnectorRefused($"--mode is one of {string.Join(", ", T3Runtime.RuntimeModes)}, or default."),
            };
            var k = await settings();
            if (k.ModelPool?["routing"] is not null && (bool?)k.ModelPool["legacyImport"] != true && (lead is not null || worker is not null))
                throw new ConnectorRefused("Set role accounts and models with dispatch routing <project> lead|worker set.");
            if (ship is null && auto is null && lead is null && worker is null && mode is null)
            {
                o.WriteLine($"{plain[1]}: {Rules((await work.Rules(null, ct))[project.ToString()] as JsonObject)}.");
                return 0;
            }
            foreach (var (text, who) in new[] { (lead, "leads"), (worker, "workers") })
                if (text is { Length: > 0 } && Pin.Parse(text) is { } pin)
                {
                    var (pool, _, _) = await new ModelStore(db).KeptPool(k.Connection, ct);
                    if (ModelPool.Resolve(pool.Targets, pin.Name) is null)
                        o.WriteLine($"Note: {pin.Name} names no target or family of the pool now: {(pin.Require ? $"its {who} wait until it does" : "it is set aside until it does")}.");
                }
            var set = await work.SetRules(await @operator(), k.Connection, project, ship, auto, lead, mode, ct, worker);
            o.WriteLine($"{plain[1]}: {Rules(set["rules"] as JsonObject)}"
                + ((int?)set["withdrawn"] is > 0 and var n ? $"; {n} auto-approval(s) of types no longer listed withdrawn" : "") + ".");
            return 0;
        }
        var all = await work.Rules(null, ct);
        if (all.Count == 0) o.WriteLine("No project rules: no lead merges and deploys without asking, and nothing is approved in advance.");
        foreach (var (project, rules) in all.OrderBy(p => p.Key, StringComparer.Ordinal)) o.WriteLine($"{await Slug(db, project, ct)} ({project}): {Rules(rules as JsonObject)}");
        return 0;
    }

    // The worker target of each of a project's approved tickets not finished, as its brief or an arrival names it now (from
    // the pool and T3's models as the engine last read them): the pin it runs by and whose it is (the ticket's own, else the
    // project's worker pin), and the target picked, or why it waits.
    internal static async Task<JsonArray> Workers(NpgsqlDataSource db, Guid connection, Guid project, CancellationToken ct)
    {
        var models = new ModelStore(db);
        var (pool, offer, _) = await models.KeptPool(connection, ct);
        var limits = await models.Limits(connection, ct);
        var projectPin = await models.WorkerPin(project, ct);
        var now = DateTimeOffset.UtcNow;
        var list = new JsonArray();
        await using var cmd = db.CreateCommand("""
            SELECT a.ticket,m.tags,a.model_choice::text FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket JOIN memories m ON m.id=a.ticket
            WHERE a.project_id=@p AND a.withdrawn_at IS NULL AND w.state NOT IN ('done','cancelled') ORDER BY a.given_at,a.ticket
            """);
        cmd.Parameters.AddWithValue("p", project);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var tags = r.GetFieldValue<string[]>(1);
            var pin = Pin.ForWorker(tags, projectPin);
            var scoped = AccountRouting.Scope(pool,offer,project,"worker",pin,r.IsDBNull(2) ? null : JsonNode.Parse(r.GetString(2))?.AsObject());
            var pick = ModelPool.Pick(scoped, offer, limits, "worker", pin, now);
            var target = pick.Target is { } t ? Dispatcher.DelegateTarget(t) : null;
            if (target is not null) target["name"] = pick.Target!.Name;
            list.Add(new JsonObject
            {
                ["ticket"] = r.GetGuid(0).ToString("D"), ["pin"] = pin?.Text,
                ["pinFrom"] = Pin.Of(tags) is not null ? "ticket" : pin is not null ? "project" : null,
                ["target"] = target, ["waits"] = pick.Target is null ? pick.Reason : null,
            });
        }
        return list;
    }

    static async Task<string> Slug(NpgsqlDataSource db, string project, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT slug FROM memory_projects WHERE id::text=@p");
        cmd.Parameters.AddWithValue("p", project);
        return await cmd.ExecuteScalarAsync(ct) as string ?? "?";
    }

    // A time the operator names, with its offset, as UTC.
    static DateTimeOffset Instant(string text) =>
        System.Text.RegularExpressions.Regex.IsMatch(text, "(Z|[+-][0-9]{2}:?[0-9]{2})$")
        && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at)
            ? at.ToUniversalTime() : throw new ConnectorRefused("Name a time with its offset, such as 2026-12-01T15:00Z.");

    // A project's rules as the operator reads them.
    static string Rules(JsonObject? rules) =>
        $"ship {((bool?)rules?["ship"] == true ? "on (its lead may merge and deploy without asking)" : "off (the owner merges and deploys)")}, auto-approve "
        + (rules?["autoApprove"] is JsonArray { Count: > 0 } types ? string.Join(",", types.Select(t => (string?)t)) : "none")
        + ((string?)rules?["lead"] is { } lead ? $", lead pin {lead}" : "")
        + ((string?)rules?["worker"] is { } worker ? $", worker pin {worker}" : "")
        + ((string?)rules?["mode"] is { } mode ? $", leads ask for {mode}" : "");

    // A limit's key: a target of the pool (its instance and model; clearing one ends its instance's whole-instance limit
    // too), or <instance>:<model> (or <instance>:* for the whole instance).
    static async Task<(string Instance, IReadOnlyList<string> Models)> LimitKey(NpgsqlDataSource db, Guid connection, string named, CancellationToken ct)
    {
        var (pool, _, _) = await new ModelStore(db).KeptPool(connection, ct);
        if (pool.Targets.FirstOrDefault(t => t.Name == named) is { } target) return (target.Instance, [target.Model, "*"]);
        var cut = named.IndexOf(':');
        if (cut > 0 && ModelPool.InstancePattern().IsMatch(named[..cut]) && (named[(cut + 1)..] == "*" || ModelPool.ModelPattern().IsMatch(named[(cut + 1)..])))
            return (named[..cut], [named[(cut + 1)..]]);
        throw new ConnectorRefused($"Name a target ({string.Join(", ", pool.Targets.Select(t => t.Name))}) or <instance>:<model>.");
    }

    // dispatch pool: what is in force, the built one, a save, the reserve and the orchestrator's pin.
    static async Task<int> PoolCommand(string[] plain, TextReader input, TextWriter o, NpgsqlDataSource db, Func<Task<Guid>> @operator,
        Func<Task<DispatchSettings>> settings, CancellationToken ct)
    {
        var k = await settings();
        var models = new ModelStore(db);
        var (pool, offer, at) = await models.KeptPool(k.Connection, ct);
        string Seen() => at is { } when ? $"T3's models as the engine read them at {T3Runtime.Instant(when)}" : "T3's models not read yet by the engine (it reads them while it observes T3)";
        switch (plain.ElementAtOrDefault(1))
        {
            case null:
                await PrintPool(models, db, k.Connection, pool, offer, Seen(), o, ct);
                return 0;
            case "auto":
            {
                var built = ModelPool.Auto(offer, pool.ReserveInstances);
                if (built.Count == 0) { o.WriteLine($"T3 lists no usable instance ({Seen()})."); return 1; }
                var json = new JsonObject { ["targets"] = new JsonArray([.. built.Select(t => { var j = t.Json(); j.Remove("driver"); return (JsonNode)j; })]) };
                if (pool.Orchestrator is not null) json["orchestrator"] = pool.Orchestrator;
                o.WriteLine(json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            case "set":
            {
                IReadOnlyList<PoolTarget> targets; IReadOnlyList<string> reserve; string? orchestrator;
                try { (targets, reserve, orchestrator) = ModelPool.Parse(await input.ReadToEndAsync(ct)); }
                catch (FormatException e) { throw new ConnectorRefused($"Nothing was saved: {e.Message}"); }
                IReadOnlyList<string> warnings;
                var given = targets.Count > 0;
                try { (targets, warnings) = ModelPool.Check(given ? targets : pool.Targets, orchestrator, offer); }
                catch (FormatException e) { throw new ConnectorRefused($"Nothing was saved: {e.Message}"); }
                o.WriteLine($"Checked against {Seen()}.");
                foreach (var w in warnings) o.WriteLine("Warning: " + w);
                // No targets given: the pool stays built from what T3 lists, with these reserve instances and pin.
                await models.SavePool(await @operator(), k.Connection, given ? targets : null, reserve, orchestrator, ct);
                (pool, offer, at) = await models.KeptPool(k.Connection, ct);
                await PrintPool(models, db, k.Connection, pool, offer, Seen(), o, ct);
                return 0;
            }
            case "reserve":
            {
                var instances = plain[2..];
                if (instances.Length == 0 || instances.Any(i => !ModelPool.InstancePattern().IsMatch(i)))
                    throw new ConnectorRefused("Name the provider instances kept for last, as orchestrator_capabilities lists them.");
                var stored = ModelPool.Stored(await models.Column(k.Connection, ct));
                if (stored.Targets is not null && !stored.AutoTargets)
                    o.WriteLine("Note: the saved targets give way to the pool built from what T3 lists; save targets again with pool set to return to them.");
                await models.SavePool(await @operator(), k.Connection, null, instances, stored.Orchestrator, ct);
                (pool, offer, at) = await models.KeptPool(k.Connection, ct);
                await PrintPool(models, db, k.Connection, pool, offer, Seen(), o, ct);
                return 0;
            }
            case "orchestrator" when plain.Length >= 3:
            {
                var named = plain[2];
                var pin = named == "none" ? null : Pin.Parse(named, bare: true) ?? throw new ConnectorRefused("A pin is a target or family name, with an optional @effort.");
                if (pin is not null && ModelPool.Resolve(pool.Targets, pin.Name) is null) throw new ConnectorRefused($"{pin.Name} names no target or family of the pool.");
                var stored = ModelPool.Stored(await models.Column(k.Connection, ct));
                await models.SavePool(await @operator(), k.Connection, stored.AutoTargets ? null : stored.Targets, stored.Reserve, pin?.Bare, ct);
                (pool, offer, at) = await models.KeptPool(k.Connection, ct);
                await PrintPool(models, db, k.Connection, pool, offer, Seen(), o, ct);
                return 0;
            }
            default: o.WriteLine(Usage); return 2;
        }
    }

    static async Task PrintPool(ModelStore models, NpgsqlDataSource db, Guid connection, Pool pool, ModelOffer offer, string seen, TextWriter o, CancellationToken ct)
    {
        var limits = await models.Limits(connection, ct);
        o.WriteLine($"Model pool: {(pool.Auto ? "none saved, built from what T3 lists" : $"saved {pool.Revision}")}; {seen}.");
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < pool.Targets.Count; i++)
        {
            var t = pool.Targets[i];
            var listed = !offer.Known ? "not checked" : offer.Instance(t.Instance) is not { } inst ? "instance not listed"
                : !inst.Usable ? $"instance unusable ({string.Join("; ", inst.Constraints)})" : inst.Model(t.Model) is null ? "model not listed" : "listed";
            var limit = ModelPool.LimitOn(limits, t.Instance, t.Model, now);
            o.WriteLine($"  {i + 1}. {t.Name}: {t.Instance} {t.Model}{(t.Effort is { } e ? $" @{e}" : "")}{(t.Option is { } op ? $" (option {op})" : "")}, family {t.Family ?? "unknown"}, {listed}"
                + $"{(t.Reserve ? ", reserve" : "")}{(t.PinOnly ? ", pin only" : "")}{(limit is not null ? $", out of usage until {T3Runtime.Instant(limit.Until)} ({limit.UntilFrom}), observed {T3Runtime.Instant(limit.ObservedAt)}" : "")}"
                + $"{(pool.PassedOver.TryGetValue(t.Name, out var passed) ? $", passed over since {T3Runtime.Instant(passed.At)}: T3 refused its options at launch (save the pool to try it again)" : "")}");
        }
        o.WriteLine($"Orchestrator's pin: {pool.Orchestrator ?? "none (it takes the list like any role)"}.");
        foreach (var (project, rules) in (await new WorkStore(db).Rules(connection, ct)).OrderBy(p => p.Key, StringComparer.Ordinal))
            if ((string?)rules?["lead"] is { } lead) o.WriteLine($"Lead pin of {await Slug(db, project, ct)}: {lead}.");
    }

    static async Task Status(DispatchStore store, TextWriter o, CancellationToken ct)
    {
        var all = await store.AllSettings(ct);
        if (all.Count == 0) o.WriteLine("Dispatch is not configured: rhythm dispatch configure --connection <id> sets it up for a T3.");
        await using var db = await store.Source.OpenConnectionAsync(ct);
        foreach (var k in all)
        {
            o.WriteLine($"T3 {k.Connection:D}: mode {k.Mode}; board {k.Board?.ToString("D") ?? "not set"}, grant writes {string.Join(",", k.GrantWrites)}, "
                + $"orchestrator {k.Orchestrator ?? "none"}, brief {(k.Brief is null ? "none" : "set")}, page settings {(k.PageSettings ? "on" : "off")}, "
                + $"grill prompt {(k.GrillPrompt is null ? "none" : "set")}; changed {T3Runtime.Instant(k.ChangedAt)}{(k.Reason is { } r ? $" ({r})" : "")}");
            var c = (await DispatchStore.Rows(db, $"""
                SELECT (SELECT count(*) FROM dispatch_leads WHERE connection_id=@c AND state<>'closed') AS open,
                  (SELECT count(*) FROM dispatch_leads WHERE connection_id=@c AND state='held') AS held,
                  (SELECT count(*) FROM dispatch_leads WHERE connection_id=@c AND state='launching') AS launching,
                  (SELECT count(*) FROM work_approvals a WHERE a.withdrawn_at IS NULL AND dispatch_connection_of(a.project_id)=@c AND a.source='board') AS board,
                  (SELECT count(*) FROM work_approvals a WHERE a.withdrawn_at IS NULL AND dispatch_connection_of(a.project_id)=@c AND a.source='standing') AS standing,
                  (SELECT count(*) FROM work_approvals a WHERE a.withdrawn_at IS NULL AND dispatch_connection_of(a.project_id)=@c AND a.source='owner') AS owner,
                  (SELECT count(*) FROM work_approvals a WHERE a.withdrawn_at IS NULL AND dispatch_connection_of(a.project_id)=@c AND a.source='filed') AS filed,
                  (SELECT count(*) FROM dispatch_candidates(@c)) AS unhanded,
                  (SELECT count(*) FROM work_approvals a JOIN memory_work w ON w.memory_id=a.ticket WHERE a.withdrawn_at IS NULL
                    AND dispatch_connection_of(a.project_id)=@c AND a.waiting IS NOT NULL AND w.state NOT IN ('done','cancelled')) AS model,
                  (SELECT count(DISTINCT b.ticket) FROM ({DispatchStore.BehindOwner}) b WHERE b.connection_id=@c) AS behind,
                  (SELECT count(*) FROM dispatch_leads l JOIN agent_threads t ON t.connection_id=l.connection_id AND t.thread_id=l.thread
                    WHERE l.connection_id=@c AND l.state<>'closed' AND t.asks_owner_since IS NOT NULL AND t.observed_at>now()-interval '5 minutes') AS asking,
                  (SELECT count(DISTINCT x.project_id) FROM dispatch_leads x WHERE x.connection_id=@c AND x.state<>'closed' AND NOT EXISTS(
                    SELECT 1 FROM dispatch_leads y WHERE y.connection_id=x.connection_id AND y.project_id=x.project_id AND y.project_lead AND y.state<>'closed')) AS unled,
                  (SELECT count(*) FROM dispatch_log WHERE kind='notice' AND connection_id=@c AND event IN ('conflict','release','lead_unavailable') AND to_role='lead'
                    AND closed_at IS NULL AND key LIKE 'escalation:%') AS escalated_leads,
                  (SELECT count(*) FROM dispatch_log WHERE kind='notice' AND connection_id=@c AND event IN ('conflict','release','lead_unavailable') AND to_role='orchestrator'
                    AND closed_at IS NULL AND key LIKE 'escalation:%') AS escalated_orchestrator,
                  (SELECT count(*) FROM work_lanes WHERE state='open' AND connection_id=@c) AS lanes,
                  (SELECT count(*) FROM dispatch_log WHERE kind='notice' AND connection_id=@c AND told_at IS NULL AND closed_at IS NULL AND to_role='lead') AS leads,
                  (SELECT count(*) FROM dispatch_log WHERE kind='notice' AND connection_id=@c AND told_at IS NULL AND closed_at IS NULL AND to_role='orchestrator') AS orchestrator,
                  (SELECT count(*) FROM dispatch_log WHERE kind='notice' AND closed_at IS NULL AND to_role='person') AS person,
                  (SELECT count(*) FROM model_moves WHERE connection_id=@c AND state IN ('waiting','sent')) AS moves,
                  (SELECT count(*) FROM model_limits WHERE connection_id=@c AND until>now()) AS limits
                """, ct, [("c", k.Connection), .. DispatchStore.AskingArgs(null)]))[0]!;
            o.WriteLine($"  leads {c["open"]} open ({c["held"]} held, {c["launching"]} launching); approvals in force {c["board"]} from Good to go, "
                + $"{c["standing"]} by auto-approval, {c["owner"]} by the owner, {c["filed"]} agent-filed bugs approved on their own; {c["unhanded"]} wait for a lead, {c["model"]} for a model; {c["lanes"]} open lanes");
            o.WriteLine($"  {c["behind"]} wait behind a question for the owner (leads asking now: {c["asking"]}; Agent Team, Needs you); {c["unled"]} projects have open leads but no project lead "
                + $"(the next lead appointed in each becomes it); escalations open: {c["escalated_leads"]} with project leads, {c["escalated_orchestrator"]} with the orchestrator");
            o.WriteLine($"  notices untold: {c["leads"]} to leads, {c["orchestrator"]} to the orchestrator; {c["person"]} for a person (dispatch inbox); "
                + $"{c["moves"]} moves in flight, {c["limits"]} limits live");
            foreach (var (project, rules) in (await new WorkStore(store.Source).Rules(k.Connection, ct)).OrderBy(p => p.Key, StringComparer.Ordinal))
                o.WriteLine($"  rules {await Slug(store.Source, project, ct)} ({project}): {Rules(rules as JsonObject)}");
            var (pool, _, _) = await new ModelStore(store.Source).KeptPool(k.Connection, ct);
            o.WriteLine($"  model pool: {(pool.Auto ? "none saved" : "saved")}, {pool.Targets.Count} target(s), orchestrator pin {pool.Orchestrator ?? "none"} (dispatch pool)");
            // A target T3 refused a launch on for its options, passed over until the pool is saved again.
            foreach (var (name, passed) in pool.PassedOver.OrderBy(p => p.Key, StringComparer.Ordinal))
                o.WriteLine($"  passed over: {name} since {T3Runtime.Instant(passed.At)}: {passed.Why}; fix its option or effort and save the pool (dispatch pool set) to try it again");
            foreach (var e in (await store.Events(k.Connection, 5, ct)).AsEnumerable().Reverse())
                o.WriteLine($"  event {e["at"]} {e["event"]} ({e["mode"]}){(e["reason"] is { } why ? $": {why}" : "")}");
        }
        // Work outside dispatch (docs/dev/work-layer.md, Outside T3): lanes that hold no ticket handed to a lead
        // (work_lane_dispatched), whatever T3 their branch's threads gave them, which no line above counts; and the live
        // claims outside T3, counted as Agent Team's Outside T3 lists them for a reader who reads everything
        // (AgentTeam.OutsideClaim: a claim of a session in T3, launched from Agent Team or naming its one live thread by its
        // label, is not one), those a work hook labelled among them.
        var outside = (await DispatchStore.Rows(db, $"""
            SELECT (SELECT count(*) FROM work_lanes l WHERE l.state='open' AND NOT work_lane_dispatched(l.id)) AS lanes,
              (SELECT coalesce(string_agg(p.slug||':'||l.branch,', ' ORDER BY p.slug,l.branch),'') FROM (SELECT * FROM work_lanes x
                WHERE x.state='open' AND NOT work_lane_dispatched(x.id) ORDER BY x.opened_at DESC LIMIT 10) l JOIN memory_projects p ON p.id=l.project_id) AS named,
              (SELECT count(*) FROM memory_work_claims c JOIN memories m ON m.id=c.memory_id JOIN memory_work w ON w.memory_id=m.id
                WHERE {AgentTeam.OutsideClaim}) AS claims,
              (SELECT count(*) FROM memory_work_claims c JOIN memories m ON m.id=c.memory_id JOIN memory_work w ON w.memory_id=m.id
                WHERE {AgentTeam.OutsideClaim} AND c.label LIKE 'Outside/%') AS hooked,
              (SELECT count(*) FROM work_receipts r JOIN memory_work w ON w.memory_id=r.ticket WHERE r.source='outside' AND r.answer IS NULL
                AND w.state IN ('ready','active','review') AND NOT EXISTS(SELECT 1 FROM work_receipts s WHERE s.ticket=r.ticket AND s.detail->'supersedes' ? r.id::text)) AS checks
            """, ct, ("all", true), ("subjects", Array.Empty<string>())))[0]!;
        o.WriteLine($"Outside T3: {outside["lanes"]} open lanes outside dispatch{((string?)outside["named"] is { Length: > 0 } named ? $" ({named})" : "")}; "
            + $"{outside["claims"]} live claims outside T3 ({outside["hooked"]} labelled Outside/); {outside["checks"]} checks of outside work wait for you under Needs you");
        // A project two T3s map: dispatch uses the oldest; the mapping should be one.
        foreach (var twice in await DispatchStore.Rows(db, """
            SELECT p.slug FROM memory_projects p WHERE (SELECT count(*) FROM dispatch_settings s JOIN connector_connections c ON c.id=s.connection_id
              WHERE EXISTS(SELECT 1 FROM jsonb_each(CASE WHEN jsonb_typeof(c.settings->'projects')='object' THEN c.settings->'projects' ELSE '{}'::jsonb END) x
                WHERE x.value->>'collection'=p.slug))>1
            """, ct))
            o.WriteLine($"Project {(string)twice!["slug"]!} is mapped by more than one T3 that dispatches: map it on one.");
    }
}
