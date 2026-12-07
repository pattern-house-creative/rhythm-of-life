using System.Text.Json.Nodes;
using Knowledge;
using Npgsql;

namespace Knowledge.Tests;

// Migration 109 (docs/dev/agent-work.md, History) on a database as migration 108 leaves it, with rows in every one of the
// 14 tables it drops and live work of every kind in the twelve it keeps: what it drops and keeps, the one fact it carries,
// its four NOTICE lines, each refusal changing nothing in its own words, the bodies it replaces, the engine login's
// grants and every delete after it; and an install that jumps from 0.1.0-alpha.4 in one run. Every project, thread,
// model and login is made up.
public sealed class FinishMigrationTests
{
    static readonly string[] Old = ["pickup_assignments", "pickup_capacity", "pickup_followups", "pickup_leads", "pickup_manual_owners",
        "pickup_policies", "pickup_receipts", "pickup_resumes", "pickup_route_decisions", "pickup_route_requests", "pickup_standing", "pickup_waits",
        "pickup_work_outcomes", "agent_links"];
    // The twelve tables agent work kept at migration 109 (docs/dev/agent-work.md, The tables).
    static readonly string[] Twelve = ["agent_actions", "agent_threads", "agent_turns", "dispatch_leads", "dispatch_log", "dispatch_settings",
        "handoff_pickups", "model_limits", "model_moves", "work_approvals", "work_lanes", "work_receipts"];
    static readonly string[] Dropped = ["work_frozen()", "model_history_frozen()", "dispatch_history_frozen()", "frozen_row_cleared(oid,jsonb,jsonb)"];
    static readonly string[] Replaced = ["checked_tables()", "dispatch_auto_approve(uuid)", "work_answer_check(uuid,uuid,integer,text)",
        "dispatch_set_rules(uuid,uuid,uuid,boolean,text[],text,text)"];

    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
    static (string Version, string Sql) Migration109 => Database.Migrations().Single(m => m.Version.EndsWith("_finish.sql", StringComparison.Ordinal));
    // What the migrate command applies on a database at 108: 109 and every migration after it.
    static string[] From109 => [.. Database.Migrations().Select(m => m.Version).Where(v => string.CompareOrdinal(v, "Knowledge.Migrations.109") >= 0)];

    static async Task Apply(NpgsqlDataSource source, IEnumerable<(string Version, string Sql)> migrations, List<string>? notices = null)
    {
        await using var c = await source.OpenConnectionAsync();
        if (notices is not null) c.Notice += (_, n) => notices.Add(n.Notice.MessageText);
        await using var tx = await c.BeginTransactionAsync();
        await Database.Execute(c, tx, "CREATE TABLE IF NOT EXISTS schema_versions(version text PRIMARY KEY, checksum text NOT NULL, applied_at timestamptz NOT NULL DEFAULT now())", default);
        foreach (var (name, sql) in migrations)
        {
            await Database.Execute(c, tx, sql, default);
            await using var insert = Database.Command(c, tx, "INSERT INTO schema_versions VALUES (@v,@h,now())", ("v", name), ("h", Hashing.Hash(sql)));
            await insert.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
    }

    // A database of its own at `before` (migration 108's state by default), dropped afterwards.
    static async Task<T> At<T>(Func<NpgsqlDataSource, Task<T>> test, string before = "109")
    {
        var name = "rhythm_test_" + Guid.NewGuid().ToString("N")[..12];
        var source = await MemoryRows.NewDatabase(name);
        try
        {
            await Apply(source, Before(before));
            return await test(source);
        }
        finally { await MemoryRows.DropDatabase(source, name); }
    }

    static async Task<long> Count(NpgsqlDataSource s, string sql, params (string, object?)[] args) => Convert.ToInt64(await MemoryRows.Scalar(s, sql, args));

    // The migrate command's path: every migration not yet recorded, in one transaction, a refusal in its own words.
    static async Task<IReadOnlyList<string>> Migrate(NpgsqlDataSource source, List<string>? notices = null) =>
        await Engine.ApplyMigrations(new Database(source), null, n => notices?.Add(n), default);

    sealed record Seeded(Guid Connection, Guid House, Guid App, Guid Registrar, Guid Project, Guid StandingOnly, Guid InForce, Guid Handed,
        Guid Plain, Guid Hooked, Guid Lead, Guid[] History, Guid NoProject);

    // What an install at 108 holds while it runs: a T3 with dispatch settings and a saved pool, an open project lead, an
    // approval in force waiting for a lead and one handed to it whose worker claims it in dispatch's lane, a plain claim
    // in a lane outside dispatch, a work hook's claim whose closing report waits for the household's check, a usage limit
    // and a model move, threads, a turn, actions, a notice and a decision in the log, a hand-off picked up; and the
    // tickets of history, done.
    static async Task<Seeded> Seed(NpgsqlDataSource source)
    {
        var config = TestSettings.Use();
        await new Principals(source).Install(config, default);
        var house = await Scoped.Principal(source, "finish-house", "harness");
        var app = await Scoped.Principal(source, Principals.AppName, "app");
        var registrar = await Scoped.Principal(source, "finish-registrar", "harness");
        var store = new MemoryStore(source);
        async Task<Guid> Ticket(string words, string state = "ready", string? project = "demo-app")
        {
            var id = (await store.CreateWork(house, new("DEMO: " + words, Project: project), "task", state == "done" ? "ready" : state, null, null,
                MemoryLogins.Mcp, default)).Write.Id;
            if (state == "done") await store.UpdateWork(house, id, null, "done", null, false, "DEMO: finished.", null, MemoryLogins.Mcp, default);
            return id;
        }
        var (standingOnly, inForce, handed, plain, hooked) = (await Ticket("trim the hedge"), await Ticket("oil the hinge"), await Ticket("mend the gate"),
            await Ticket("paint the fence"), await Ticket("sweep the path"));
        var history = new[] { await Ticket("dig the bed", "done"), await Ticket("lay the path", "done"), await Ticket("hang the door", "done"),
            await Ticket("fix the latch", "done") };
        // A memory in no project that a standing approval once named: it needs no approval, since none could be given.
        var noProject = (await store.Create(house, new("DEMO: water the plants"), MemoryLogins.Mcp, default)).Id;
        var project = (Guid)(await MemoryRows.Scalar(source, "SELECT project_id FROM memories WHERE id=@i", ("i", handed)))!;
        var connection = Guid.NewGuid();
        var lead = Guid.NewGuid();
        await MemoryRows.Run(source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,account,credential_ref,managed_by,mode,health_state,settings,projects)
              VALUES(@c,'t3','runtime','household','DEMO T3','env-demo','connection:'||@c::text,'rhythm','operate','ok',
                '{"address":"https://t3.example.invalid/mcp","access":"operate","signIn":1,"projects":{"proj-demo":{"collection":"demo-app"}}}','{demo-app}');
            INSERT INTO dispatch_settings(connection_id,mode,orchestrator,project_rules,model_pool)
              VALUES(@c,'on','thread-demo-orchestrator',jsonb_build_object(@p::text,'{"ship":false,"autoApprove":["task"]}'::jsonb),
                '{"targets":[{"name":"alpha","instance":"acct-a","model":"model-one","effort":"high"}],"savedAt":"2026-11-20T10:00:00Z"}');
            INSERT INTO agent_threads(connection_id,thread_id,project_id,collection,title,status) VALUES
              (@c,'thread-demo-orchestrator','proj-demo','demo-app','DEMO orchestrator','idle'),
              (@c,'thread-demo-lead','proj-demo','demo-app','DEMO lead','running'),
              (@c,'thread-demo-worker','proj-demo','demo-app','DEMO worker','running'),
              (@c,'thread-demo-owner','proj-demo','demo-app','DEMO owner''s session','idle');
            INSERT INTO agent_turns(connection_id,run_id,thread_id,ordinal,status) VALUES(@c,'run-demo-lead','thread-demo-lead',1,'running');
            INSERT INTO agent_actions(id,connection_id,verb,target,fingerprint,sign_in,principal_id,state,work_id,receipt)
              VALUES(gen_random_uuid(),@c,'launch','proj-demo',repeat('c',64),1,@app,'confirmed',@plain,'{"threadId":"thread-demo-owner"}'),
                (gen_random_uuid(),@c,'steer','thread-demo-lead',repeat('d',64),1,@app,'unknown',NULL,NULL);
            INSERT INTO dispatch_leads(id,connection_id,project_id,title,thread,state,source,project_lead)
              VALUES(@l,@c,@p,'DEMO project lead','thread-demo-lead','running','orchestrator',true);
            INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_by)
              SELECT @inForce,@p,gen_random_uuid(),'board',revision,@app FROM memories WHERE id=@inForce;
            INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_by,lead,handed_at)
              SELECT @handed,@p,gen_random_uuid(),'board',revision,@app,@l,now() FROM memories WHERE id=@handed;
            INSERT INTO model_limits(connection_id,instance,model,until,until_from,set_by)
              VALUES(@c,'acct-a','model-one',now()+interval '1 hour','owner','owner');
            INSERT INTO model_moves(connection_id,thread,role,why,to_instance,to_model,state,key)
              VALUES(@c,'thread-demo-worker','worker','owner','acct-b','model-two','done','owner:finish-demo');
            INSERT INTO dispatch_log(event,kind,connection_id,ticket,lead,to_role,revision,summary,key)
              VALUES('arrival','notice',@c,@handed,@l,'lead',1,'DEMO arrival','finish-demo-notice');
            INSERT INTO dispatch_log(event,kind,connection_id,decision,actor,choice,result)
              VALUES('route','decision',@c,gen_random_uuid(),'thread-demo-orchestrator','{"op":"route"}','{}');
            """, ("c", connection), ("p", project), ("l", lead), ("app", app), ("inForce", inForce), ("handed", handed), ("plain", plain));
        // The worker claims the handed ticket on dispatch's lane; a session outside dispatch claims another on its own branch;
        // a work hook's session claims a third and closes it, which raises the household's check.
        var grant = (Guid)(await MemoryRows.Scalar(source, "SELECT grant_id FROM work_approvals WHERE ticket=@t", ("t", handed)))!;
        async Task<int> Rev(Guid t) => await WorkReports.Revision(source, t);
        await store.ClaimWork(house, handed, null, $"T3 dispatch/{grant:D}/demo-worker - alpha", await Rev(handed), MemoryLogins.Mcp, default, "t3/demo-gate");
        await MemoryRows.Run(source, "UPDATE work_lanes SET connection_id=@c,threads=ARRAY['thread-demo-worker'] WHERE branch='t3/demo-gate'", ("c", connection));
        await store.ClaimWork(house, plain, null, "DEMO desk - claude-code", await Rev(plain), MemoryLogins.Mcp, default, "demo/fence");
        await store.ClaimWork(house, hooked, null, "Outside/3f9a12c0 - Claude Code", await Rev(hooked), MemoryLogins.Mcp, default, "demo/path");
        await WorkReports.Close(source, house, hooked, "DEMO swept and checked.", "demo/path");
        var note = (await store.Create(house, new("OPEN hand-off from DEMO desk - claude-code: DEMO the shed"), MemoryLogins.Mcp, default)).Id;
        await MemoryRows.Run(source, """
            INSERT INTO handoff_pickups(memory_id,state,how,revision,by_label,connection_id,thread_id,until)
              VALUES(@h,'picked_up','t3',1,'DEMO session',@c,'thread-demo-owner',now()+interval '1 day')
            """, ("h", note), ("c", connection));
        return new(connection, house, app, registrar, project, standingOnly, inForce, handed, plain, hooked, lead, history, noProject);
    }

    // The counts each old table is seeded with: no two alike but where a table holds one row per ticket, so the NOTICE
    // shows each table's own.
    static readonly Dictionary<string, int> Counts = new()
    {
        ["pickup_assignments"] = 2, ["pickup_capacity"] = 3, ["pickup_followups"] = 1, ["pickup_leads"] = 4, ["pickup_manual_owners"] = 2,
        ["pickup_policies"] = 5, ["pickup_receipts"] = 6, ["pickup_resumes"] = 1, ["pickup_route_decisions"] = 2, ["pickup_route_requests"] = 3,
        ["pickup_standing"] = 3, ["pickup_waits"] = 1, ["pickup_work_outcomes"] = 4, ["agent_links"] = 3,
    };

    // Rows in every old table, written as an older install wrote them, before they were frozen. The standing approvals:
    // one for a ticket no approval remembers (it ended before 102), one for a ticket with an approval and one for a ticket
    // in no project. The links: two a person made and one a launch made. Every row names the seed's ticket, project,
    // T3 connection or registrar.
    static async Task SeedOld(NpgsqlDataSource source, Seeded s)
    {
        await MemoryRows.Run(source, $$"""
            {{string.Join("\n", Old.Where(t => t != "agent_links").Select(t => $"ALTER TABLE {t} DISABLE TRIGGER USER;"))}}
            INSERT INTO pickup_leads(id,project,connection_id,title,thread,generation,source,state)
              SELECT gen_random_uuid(),'demo-app',@c,'DEMO old lead '||g,'thread-demo-old-'||g,1,'import','closed' FROM generate_series(1,4) g;
            INSERT INTO pickup_assignments(id,item,grant_id,project,revision,lead_id,worker_request,connection_id,worker_thread,generation,source,state,outcome,ended_at)
              SELECT gen_random_uuid(),(@h::uuid[])[g],gen_random_uuid(),'demo-app',1,(SELECT id FROM pickup_leads ORDER BY title LIMIT 1),repeat(md5(g::text),2),@c,
                'thread-demo-old-'||g,1,'import','ended','done',now() FROM generate_series(1,2) g;
            INSERT INTO pickup_receipts(assignment,item,grant_id,kind,source,key,target_connection,acknowledged_by)
              SELECT (SELECT id FROM pickup_assignments ORDER BY worker_request LIMIT 1),(@h::uuid[])[1+g%4],gen_random_uuid(),'review','observed','demo-receipt-'||g,@c,@reg
              FROM generate_series(1,6) g;
            INSERT INTO pickup_resumes(id,connection_id,thread,role,assignment,kind,state,key)
              SELECT gen_random_uuid(),@c,'thread-demo-old-1','worker',(SELECT id FROM pickup_assignments ORDER BY worker_request LIMIT 1),'usage_limit','gave_up','demo-resume-'||g
              FROM generate_series(1,1) g;
            INSERT INTO pickup_capacity(provider,model,until) SELECT 'acct-a','model-old-'||g,now()-interval '1 day' FROM generate_series(1,3) g;
            INSERT INTO pickup_followups(item,due_at,source) VALUES((@h::uuid[])[1],now()-interval '1 day','native');
            INSERT INTO pickup_waits(item,grant_id,project,step,rule,reason) VALUES((@h::uuid[])[2],gen_random_uuid(),'demo-app','implementation','require:demo','DEMO wait');
            INSERT INTO pickup_route_requests(connection_id,generation,project,kind,reason,resolved_at)
              SELECT @c,g,'demo-app','lead','DEMO route '||g,now() FROM generate_series(1,3) g;
            INSERT INTO pickup_route_decisions(id,connection_id,project,actor,decision,result)
              SELECT gen_random_uuid(),@c,'demo-app','thread-demo-orchestrator','{"op":"route"}','{}' FROM generate_series(1,2) g;
            INSERT INTO pickup_manual_owners(item,project,connection_id,thread,reference,registered_by)
              SELECT (@h::uuid[])[g],@p,@c,'thread-demo-old-'||g,'DEMO appointment '||g,@reg FROM generate_series(1,2) g;
            INSERT INTO pickup_policies(project,note,revision,grant_id,approval,source,adopted_by)
              SELECT 'demo-old-'||g,(@h::uuid[])[1],1,gen_random_uuid(),'DEMO approval '||g,'import',@reg FROM generate_series(1,5) g;
            INSERT INTO pickup_standing(id,project,item,item_revision,policy_grant,policy_note,policy_revision,issued_at) VALUES
              (gen_random_uuid(),'demo-app',@standingOnly,1,gen_random_uuid(),(@h::uuid[])[1],1,now()-interval '30 days'),
              (gen_random_uuid(),'demo-app',@inForce,1,gen_random_uuid(),(@h::uuid[])[1],1,now()-interval '30 days'),
              (gen_random_uuid(),'demo-app',@noProject,1,gen_random_uuid(),(@h::uuid[])[1],1,now()-interval '30 days');
            INSERT INTO pickup_work_outcomes(item,connection_id,thread,revision,detail,actor,episode,answer,answered_by,answered_at)
              SELECT (@h::uuid[])[g],@c,'thread-demo-old-'||g,1,'{"kind":"person","action":"Check the demo","owner":"household","reason":"DEMO","resumes":"Verify"}',
                @reg,gen_random_uuid(),'A',@reg,now() FROM generate_series(1,4) g;
            {{string.Join("\n", Old.Where(t => t != "agent_links").Select(t => $"ALTER TABLE {t} ENABLE TRIGGER USER;"))}}
            INSERT INTO agent_links(id,connection_id,thread_id,work_id,source,evidence,principal_id) VALUES
              (gen_random_uuid(),@c,'thread-demo-owner',@plain,'person','Linked by a person in Agent Team.',@reg),
              (gen_random_uuid(),@c,'thread-demo-lead',(@h::uuid[])[3],'person','Linked by a person in Agent Team.',@reg),
              (gen_random_uuid(),@c,'thread-demo-worker',@handed,'launch','Launched from Agent Team, request DEMO.',@reg);
            """, ("c", s.Connection), ("p", s.Project), ("reg", s.Registrar), ("h", s.History), ("standingOnly", s.StandingOnly), ("inForce", s.InForce),
            ("noProject", s.NoProject), ("plain", s.Plain), ("handed", s.Handed));
        foreach (var (table, n) in Counts) Assert.Equal(n, await Count(source, $"SELECT count(*) FROM {table}"));
    }

    [PostgresFact] public async Task Worker_pin_upgrade_repairs_only_launches_disproved_by_the_first_turn() => await At(async source =>
    {
        var connection = Guid.NewGuid();
        await MemoryRows.Run(source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,account,credential_ref,managed_by,mode,health_state)
              VALUES(@c,'t3','runtime','household','DEMO T3','demo-env','connection:'||@c::text,'rhythm','operate','ok');
            INSERT INTO agent_threads(connection_id,thread_id,project_id,collection,status,provider,model)
              SELECT @c,t,'proj-demo','demo-app','completed','acct-c','model-one' FROM unnest(ARRAY['manual','fallback','unknown']) t;
            INSERT INTO agent_turns(connection_id,thread_id,run_id,ordinal,status,provider,model)
              VALUES(@c,'manual','run-manual',1,'completed','acct-a','model-one'),(@c,'fallback','run-fallback',1,'completed','acct-c','model-one');
            INSERT INTO model_moves(connection_id,thread,role,why,state,from_instance,from_model,to_instance,to_model,key)
              SELECT @c,t,'worker','launch','done','acct-a','model-one','acct-c','model-one','launch:'||t FROM unnest(ARRAY['manual','fallback','unknown']) t;
            """, ("c", connection));
        await Migrate(source);
        Assert.Equal("outside", await MemoryRows.Scalar(source, "SELECT why FROM model_moves WHERE thread='manual'"));
        Assert.Equal(2L, await Count(source, "SELECT count(*) FROM model_moves WHERE why='launch' AND thread IN ('fallback','unknown')"));
        Assert.Equal("acct-a", await MemoryRows.Scalar(source, "SELECT first_provider FROM agent_threads WHERE thread_id='manual'"));
        Assert.Equal(2L, await Count(source, "SELECT count(*) FROM agent_threads WHERE first_provider='acct-c' AND first_model='model-one'"));
        return true;
    }, before: "128");

    // Everything a refusal must leave as it was: each old table's rows, every function 109 drops or replaces with its
    // source and settings, the column it adds, the function it makes and what schema_versions records.
    static async Task<string> State(NpgsqlDataSource source)
    {
        var tables = new List<string>();
        foreach (var t in Old)
            tables.Add(await MemoryRows.Scalar(source, "SELECT to_regclass(@t)::text", ("t", t)) is null ? $"{t} gone" : $"{t} {await Hash(source, t)}");
        return string.Join(" | ", tables) + " | " + (string)(await MemoryRows.Scalar(source, """
        SELECT concat_ws(' | ',
          (SELECT string_agg(p.oid::regprocedure::text||':'||md5(p.prosrc)||':'||coalesce(array_to_string(p.proconfig,';'),''),',' ORDER BY p.oid::regprocedure::text)
             FROM pg_proc p WHERE p.pronamespace=current_schema()::regnamespace AND p.oid::regprocedure::text=ANY(@fns)),
          (SELECT string_agg(t::text,',' ORDER BY o) FROM unnest(checked_tables()) WITH ORDINALITY x(t,o)),
          (SELECT count(*)::text FROM information_schema.columns WHERE table_name='dispatch_settings' AND column_name='page_settings'),
          (SELECT count(*)::text FROM pg_proc WHERE proname='dispatch_page_allowed'),
          (SELECT string_agg(version,',' ORDER BY version) FROM schema_versions WHERE version>'Knowledge.Migrations.107'),
          (SELECT md5(coalesce(string_agg(to_jsonb(a)::text,',' ORDER BY a.id),'')) FROM work_approvals a),
          (SELECT string_agg(t.relname::text||'.'||x.tgname::text,',' ORDER BY 1) FROM pg_trigger x JOIN pg_class t ON t.oid=x.tgrelid WHERE NOT x.tgisinternal))
        """, ("fns", Dropped.Concat(Replaced).Append("dispatch_page_allowed(uuid,uuid)").ToArray())))!;
    }

    // One table's rows as one hash, in a fixed order.
    // Compare the original fields. Later migrations add page settings, a goal and optional routing metadata.
    static async Task<string> Hash(NpgsqlDataSource source, string table, string where = "true") => (string)(await MemoryRows.Scalar(source,
        $"SELECT md5(coalesce(string_agg(row_value,E'\\n' ORDER BY row_value),'')) FROM (SELECT (to_jsonb(t)-ARRAY['page_settings','goal','model_choice','model_resolution'])::text AS row_value FROM {table} t WHERE {where}) rows"))!;

    [PostgresFact] public async Task Migration109_AppliesOn108_DropsTheFourteenAndTheFreezeFunctions() => await At(async source =>
    {
        var s = await Seed(source);
        await SeedOld(source, s);
        Assert.Equal(From109, await Migrate(source));
        foreach (var t in Old) Assert.Null(await MemoryRows.Scalar(source, "SELECT to_regclass(@t)::text", ("t", t)));
        foreach (var f in Dropped) Assert.Null(await MemoryRows.Scalar(source, "SELECT to_regprocedure(@f)::text", ("f", f)));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM pg_proc WHERE proname IN ('work_frozen','model_history_frozen','dispatch_history_frozen','frozen_row_cleared')"));
        // What it adds: page settings, off on every T3, and the function that says whether a page may change them.
        Assert.False((bool)(await MemoryRows.Scalar(source, "SELECT page_settings FROM dispatch_settings WHERE connection_id=@c", ("c", s.Connection)))!);
        Assert.NotNull(await MemoryRows.Scalar(source, "SELECT to_regprocedure('dispatch_page_allowed(uuid,uuid)')::text"));
        // Every new or replaced function runs on the schema's own search path and is not anyone's to call.
        // The current rules function has the worker-pin argument (128) and the caller's client label (132) added after 109.
        foreach (var f in Replaced.SkipLast(1).Append("dispatch_set_rules(uuid,uuid,uuid,boolean,text[],text,text,text,text)").Append("dispatch_page_allowed(uuid,uuid)"))
        {
            Assert.Equal("search_path=pg_catalog, public, pg_temp",
                await MemoryRows.Scalar(source, "SELECT array_to_string(proconfig,';') FROM pg_proc WHERE oid=to_regprocedure(@f)", ("f", f)));
            Assert.False((bool)(await MemoryRows.Scalar(source, "SELECT has_function_privilege('public',to_regprocedure(@f),'EXECUTE')", ("f", f)))!, f);
        }
        // Nothing still names a dropped table.
        Assert.Equal(0L, await Count(source, """
            SELECT count(*) FROM pg_proc WHERE pronamespace=current_schema()::regnamespace AND prosrc ~ ('\m('||array_to_string(@old::text[],'|')||')\M')
            """, ("old", Old)));
        return true;
    });

    [PostgresFact] public async Task Migration109_Notice_CountsEveryTableByName() => await At(async source =>
    {
        var s = await Seed(source);
        await SeedOld(source, s);
        var notices = new List<string>();
        await Migrate(source, notices);
        Assert.Equal([
            "finish: dropped 14 old dispatch tables holding 40 rows (pickup_assignments 2, pickup_capacity 3, pickup_followups 1, pickup_leads 4, pickup_manual_owners 2, pickup_policies 5, pickup_receipts 6, pickup_resumes 1, pickup_route_decisions 2, pickup_route_requests 3, pickup_standing 3, pickup_waits 1, pickup_work_outcomes 4, agent_links 3)",
            "finish: 1 tickets a standing rule approved before migration 102 are kept as withdrawn approvals, so none is approved again",
            "finish: 2 session links made by a person and 1 made by a launch are gone; Agent Team finds a session's ticket by its lane and its launch",
            "finish: page settings are off on 1 T3 connection(s); rhythm dispatch configure --page-settings on lets a page change ship, the lead pin and the model pool",
        ], notices.Where(n => n.StartsWith("finish: ", StringComparison.Ordinal)));
        Assert.Equal(40, Counts.Values.Sum());
        return true;
    });

    // A ticket a standing rule approved before 102, whose approval had ended by then, is a withdrawn approval after 109: its
    // project's auto-approval, which lists its type, never approves it again, and verify_grant says it was withdrawn.
    [PostgresFact] public async Task Migration109_KeepsStandingApprovals_SoNoneIsAutoApprovedAgain() => await At(async source =>
    {
        var s = await Seed(source);
        await SeedOld(source, s);
        var inForceBefore = await Hash(source, "work_approvals", $"ticket='{s.InForce}'");
        await Migrate(source);
        Assert.Equal("standing true rule true", await MemoryRows.Scalar(source, """
            SELECT a.source||' '||a.carried||' '||a.withdrawn_how||' '||(a.withdrawn_at=a.given_at) FROM work_approvals a WHERE a.ticket=@t
            """, ("t", s.StandingOnly)));
        // The ticket with an approval keeps it unchanged; the ticket in no project gets none.
        Assert.Equal(inForceBefore, await Hash(source, "work_approvals", $"ticket='{s.InForce}'"));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM work_approvals WHERE model_choice IS NOT NULL OR model_resolution IS NOT NULL"));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM work_approvals WHERE ticket=@t", ("t", s.NoProject)));
        // Auto-approval runs on the T3 and approves nothing it approved before: the standing-only ticket is Ready, a task, in a
        // project whose rule lists tasks, and stays unapproved, while a new ticket like it is approved.
        Assert.Equal("ready", await MemoryRows.Scalar(source, "SELECT state FROM memory_work WHERE memory_id=@t", ("t", s.StandingOnly)));
        var fresh = (await new MemoryStore(source).CreateWork(s.House, new("DEMO: rake the leaves", Project: "demo-app"), "task", "ready", null, null,
            MemoryLogins.Mcp, default)).Write.Id;
        Assert.Equal(1, Convert.ToInt32(await MemoryRows.Scalar(source, "SELECT dispatch_auto_approve(@c)", ("c", s.Connection))));
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM work_approvals WHERE ticket=@t AND withdrawn_at IS NULL", ("t", fresh)));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM work_approvals WHERE ticket=@t AND withdrawn_at IS NULL", ("t", s.StandingOnly)));
        var grant = await new MemoryStore(source).WorkGrant(s.House, s.StandingOnly, default);
        Assert.Equal((false, true, (Guid?)null), (grant.InForce, grant.Withdrawn, grant.Grant));
        return true;
    });

    // Each refusal leaves the database exactly as it was and says its own sentence, as the migrate command prints it.
    static async Task Refuses(NpgsqlDataSource source, string words)
    {
        var before = await State(source);
        var refused = await Assert.ThrowsAsync<MigrationRefused>(() => Migrate(source));
        Assert.Equal(words, refused.Message);
        Assert.Equal("A migration refused, and nothing was changed: " + words, Engine.Failure(refused));
        Assert.Equal(before, await State(source));
        Assert.DoesNotContain("109_finish", before);
    }

    [PostgresFact] public async Task Migration109_RefusesOptionsCheckOpen_ChangesNothing() => await At(async source =>
    {
        var s = await Seed(source);
        await SeedOld(source, s);
        // A question carried from before the work layer with its own options, the current outcome of the open lead's ticket.
        var r = Guid.NewGuid();
        await MemoryRows.Run(source, """
            INSERT INTO work_receipts(id,report,ticket,kind,outcome,detail,for_person,revision,grant_id,lead_connection,lead_thread,principal_id,channel,source)
            SELECT @r,@r,@t,'check','DEMO choose one','{"kind":"person","owner":"household","action":"DEMO choose one","options":["Keep it","Drop it","Ask later"]}',
              'household',m.revision,a.grant_id,@c,'thread-demo-lead',@reg,'mcp','carried'
            FROM memories m JOIN work_approvals a ON a.ticket=m.id WHERE m.id=@t
            """, ("r", r), ("t", s.Handed), ("c", s.Connection), ("reg", s.Registrar));
        Assert.Equal(r, await MemoryRows.Scalar(source, "SELECT outcome FROM work_current_outcomes WHERE item=@t", ("t", s.Handed)));
        await Refuses(source, OptionsWords(s.Handed));
        // Answered, or superseded, it no longer holds the upgrade back.
        await MemoryRows.Run(source, "UPDATE work_receipts SET answer='A',answered_by=@a,answered_at=now() WHERE id=@r", ("a", s.App), ("r", r));
        Assert.Equal(From109, await Migrate(source));
        return true;
    });

    static string OptionsWords(Guid ticket) =>
        $"A check asked the old way, with its own options, is still open on ticket {ticket}: start the version you ran before, answer it under Needs you on Agent Team (move the ticket to Ready first if it is in Backlog), then upgrade";

    // A person's check 102's reconcile command wrote (source engine, its own options) until 106 removed the command.
    static async Task<Guid> EngineOptionsCheck(NpgsqlDataSource source, Seeded s, Guid ticket)
    {
        var r = Guid.NewGuid();
        await MemoryRows.Run(source, """
            INSERT INTO work_receipts(id,report,ticket,kind,outcome,detail,for_person,revision,principal_id,channel,client,source)
            SELECT @r,@r,@t,'check','DEMO keep it?','{"kind":"person","owner":"household","action":"DEMO keep it?","options":["Keep it","Drop it","Ask later"]}',
              'household',m.revision,@reg,'cli','pickup reconcile','engine'
            FROM memories m WHERE m.id=@t
            """, ("r", r), ("t", ticket), ("reg", s.Registrar));
        return r;
    }

    // The same check from the reconcile command, on a Ready ticket, is refused too, and nothing changes.
    [PostgresFact] public async Task Migration109_RefusesEngineOptionsCheckOpen_ChangesNothing() => await At(async source =>
    {
        var s = await Seed(source);
        await SeedOld(source, s);
        var r = await EngineOptionsCheck(source, s, s.InForce);
        await Refuses(source, OptionsWords(s.InForce));
        await MemoryRows.Run(source, "UPDATE work_receipts SET answer='C',answered_by=@a,answered_at=now() WHERE id=@r", ("a", s.App), ("r", r));
        Assert.Equal(From109, await Migrate(source));
        return true;
    });

    // A check with its own options that a later receipt supersedes holds nothing back: Agent Team no longer shows it.
    [PostgresFact] public async Task Migration109_SupersededOptionsCheck_DoesNotRefuse() => await At(async source =>
    {
        var s = await Seed(source);
        await SeedOld(source, s);
        var r = await EngineOptionsCheck(source, s, s.InForce);
        await MemoryRows.Run(source, """
            INSERT INTO work_receipts(id,report,ticket,kind,outcome,detail,revision,principal_id,channel,source)
            SELECT gen_random_uuid(),gen_random_uuid(),@t,'receipt','DEMO asked again in the new way',jsonb_build_object('supersedes',jsonb_build_array(@r::text)),
              m.revision,@reg,'mcp','agent'
            FROM memories m WHERE m.id=@t
            """, ("t", s.InForce), ("r", r), ("reg", s.Registrar));
        Assert.Equal(From109, await Migrate(source));
        return true;
    });

    // Nor does one on a Done ticket: its work is over (no install holds one that is reopened later).
    [PostgresFact] public async Task Migration109_OptionsCheckOnDoneTicket_DoesNotRefuse() => await At(async source =>
    {
        var s = await Seed(source);
        await SeedOld(source, s);
        await EngineOptionsCheck(source, s, s.History[1]);
        Assert.Equal(From109, await Migrate(source));
        return true;
    });

    [PostgresFact] public async Task Migration109_RefusesUntoldRenameMessage_ChangesNothing() => await At(async source =>
    {
        var s = await Seed(source);
        await SeedOld(source, s);
        // 106's rename message to the orchestrator, untold, its thread still there; and one to a lead whose thread is gone,
        // which would never go out and holds nothing back.
        await MemoryRows.Run(source, """
            INSERT INTO dispatch_log(event,kind,connection_id,to_role,summary,key) VALUES('upgrade','notice',@c,'orchestrator','DEMO rename','finish-upgrade-orchestrator');
            INSERT INTO dispatch_leads(id,connection_id,project_id,title,thread,state,source) VALUES(@gone,@c,@p,'DEMO gone lead','thread-demo-gone','running','orchestrator');
            INSERT INTO dispatch_log(event,kind,connection_id,lead,to_role,summary,key) VALUES('upgrade','notice',@c,@gone,'lead','DEMO rename','finish-upgrade-gone');
            """, ("c", s.Connection), ("p", s.Project), ("gone", Guid.NewGuid()));
        var words = "Rhythm's message about the dispatch rename has not reached every running lead yet: start the version you ran before and resume dispatch until it is sent (rhythm dispatch inbox lists it), or end a lead that is gone with rhythm dispatch end <lead>, then upgrade";
        await Refuses(source, words);
        // Its thread archived in T3: it would never go out either.
        await MemoryRows.Run(source, "UPDATE agent_threads SET archived=true WHERE thread_id='thread-demo-orchestrator'");
        Assert.Equal(From109, await Migrate(source));
        return true;
    });

    [PostgresFact] public async Task Migration109_RefusesForeignKeyIntoOldTable_ChangesNothing() => await At(async source =>
    {
        var s = await Seed(source);
        await SeedOld(source, s);
        await MemoryRows.Run(source, "CREATE TABLE demo_install_notes(lead uuid REFERENCES pickup_leads(id))");
        await Refuses(source, "Migration 109 removes the old dispatch tables, but demo_install_notes still refers to pickup_leads (demo_install_notes_lead_fkey): remove that reference, then upgrade (if it is Rhythm's own, tell the maintainers)");
        await MemoryRows.Run(source, "DROP TABLE demo_install_notes");
        Assert.Equal(From109, await Migrate(source));
        return true;
    });

    [PostgresFact] public async Task Migration109_RefusesViewOnOldTable_ChangesNothing() => await At(async source =>
    {
        var s = await Seed(source);
        await SeedOld(source, s);
        await MemoryRows.Run(source, "CREATE VIEW demo_old_leads AS SELECT id,title FROM pickup_leads");
        await Refuses(source, "Migration 109 removes the old dispatch tables, but the view demo_old_leads reads pickup_leads: remove it, then upgrade (if it is Rhythm's own, tell the maintainers)");
        await MemoryRows.Run(source, "DROP VIEW demo_old_leads");
        Assert.Equal(From109, await Migrate(source));
        return true;
    });

    [PostgresFact] public async Task Migration109_RefusesFunctionNamingOldTable_ChangesNothing() => await At(async source =>
    {
        var s = await Seed(source);
        await SeedOld(source, s);
        await MemoryRows.Run(source, "CREATE FUNCTION demo_waits() RETURNS bigint LANGUAGE sql AS $$ SELECT count(*) FROM pickup_waits $$");
        await Refuses(source, "Migration 109 removes the old dispatch tables, but the function demo_waits() still names pickup_waits: change or remove it, then upgrade (if it is Rhythm's own, tell the maintainers)");
        await MemoryRows.Run(source, "DROP FUNCTION demo_waits()");
        Assert.Equal(From109, await Migrate(source));
        return true;
    });

    [PostgresFact] public async Task Migration109_RefusesMissingOldTable_ChangesNothing() => await At(async source =>
    {
        await Seed(source);
        await MemoryRows.Run(source, "DROP TABLE agent_links");
        await Refuses(source, "Migration 109 expects the old dispatch tables as migration 108 leaves them, and agent_links is missing: tell the maintainers");
        return true;
    });

    [PostgresFact] public async Task Migration109_RefusesPartialRun() => await At(async source =>
    {
        var s = await Seed(source);
        await SeedOld(source, s);
        await MemoryRows.Run(source, "ALTER TABLE dispatch_settings ADD COLUMN page_settings boolean NOT NULL DEFAULT false");
        await Refuses(source, "Migration 109 has run in part: tell the maintainers");
        await MemoryRows.Run(source, "ALTER TABLE dispatch_settings DROP COLUMN page_settings");
        await MemoryRows.Run(source, "CREATE FUNCTION dispatch_page_allowed(p_principal uuid,p_connection uuid) RETURNS text LANGUAGE sql AS $$ SELECT NULL::text $$");
        await Refuses(source, "Migration 109 has run in part: tell the maintainers");
        await MemoryRows.Run(source, "DROP FUNCTION dispatch_page_allowed(uuid,uuid)");
        await MemoryRows.Run(source, "CREATE FUNCTION dispatch_page_project(p_project uuid,p_connection uuid) RETURNS text LANGUAGE sql AS $$ SELECT NULL::text $$");
        await Refuses(source, "Migration 109 has run in part: tell the maintainers");
        return true;
    });

    // On a database at 107, 109 on its own refuses: it follows 108. (The migrate command applies 108 first, in order.)
    [PostgresFact] public async Task Migration109_RefusesWithout108() => await At(async source =>
    {
        var before = await State(source);
        var e = await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration109]));
        Assert.Equal("Migration 109 follows 108 (agents outside T3): upgrade to it first", e.MessageText);
        Assert.Equal(before, await State(source));
        return true;
    }, before: "108");

    // checked_tables() names no dropped table, keeps the rest in its order, and the engine login's grants (made from it at
    // every start) apply: it reads the memory tables and writes none of them, and writes the twelve.
    [PostgresFact] public async Task Migration109_CheckedTables_NamesNoDroppedTable_AndLoginGrantsApply() => await At(async source =>
    {
        var s = await Seed(source);
        await SeedOld(source, s);
        var was = (await MemoryRows.CheckedTables(source)).ToList();
        Assert.Contains("pickup_manual_owners", was);
        await Migrate(source);
        var now = await MemoryRows.CheckedTables(source);
        // Later migrations add filings, sharing, Private moves, the ticket-scoped worker binding and audit, the charter's
        // tables, the goal checker's looks and findings, the grill's verdicts on ideas, the Learn answers at a goal's close and
        // locked things (139's four vault tables).
        Assert.Equal(was.Where(t => t is not ("pickup_manual_owners" or "pickup_work_outcomes")).ToArray(),
            now.Where(t => t is not ("work_agent_filings" or "dashboard_shares" or "dashboard_share_people" or "dashboard_share_history"
                or "dashboard_share_writes" or "dashboard_household_shares" or "private_moves" or "dispatch_work_bindings" or "dispatch_work_actions"
                or "charter_suggestions" or "charter_notices" or "charter_notices_seen" or "work_goal_looks" or "work_goal_findings"
                or "grill_verdicts" or "goal_learnings" or "vault_recovery_keys" or "vault_keys" or "vault_items" or "vault_recoveries")).ToArray());
        Assert.Contains("dispatch_work_bindings", now);
        Assert.Contains("dispatch_work_actions", now);
        Assert.Contains("dashboard_household_shares", now);
        Assert.Contains("private_moves", now);
        Assert.Contains("dashboard_share_history", now);
        Assert.Contains("work_agent_filings", now);
        foreach (var vault in new[] { "vault_recovery_keys", "vault_keys", "vault_items", "vault_recoveries" }) Assert.Contains(vault, now);
        var database = (string)(await MemoryRows.Scalar(source, "SELECT current_database()"))!;
        await using var login = await TestLogin.Make(source, database);
        Assert.True(await Count(login.Source, "SELECT count(*) FROM memories") > 0);
        Assert.Equal("42501", await MemoryRows.Fails(login.Source, "DELETE FROM memories"));
        Assert.Equal("42501", await MemoryRows.Fails(login.Source, "DELETE FROM dispatch_work_bindings"));
        Assert.Equal("42501", await MemoryRows.Fails(login.Source, "DELETE FROM dispatch_work_actions"));
        await MemoryRows.Run(login.Source, "INSERT INTO dispatch_log(event,connection_id) VALUES('mode',@c)", ("c", s.Connection));
        return true;
    });

    // Each function 109 replaces is the body it copies with only the named lines changed: dispatch_auto_approve (106's) and
    // dispatch_set_rules (106's), work_answer_check (108's), compared as the database holds them before and after; and
    // what a body comparison can't see (security definer, volatility, strictness, return type, argument names, owner,
    // language, its settings and that PUBLIC has no execute) is as it was. The functions 109 adds are security definer
    // with their search path pinned, and PUBLIC executes none of them.
    [PostgresFact] public async Task Migration109_ReplacedBodies_ChangeOnlyTheNamedLines() => await At(async source =>
    {
        async Task<string> Body(string fn) => (string)(await MemoryRows.Scalar(source, "SELECT prosrc FROM pg_proc WHERE oid=to_regprocedure(@f)", ("f", fn)))!;
        async Task<string> Attributes(string fn) => (string)(await MemoryRows.Scalar(source, """
            SELECT concat_ws(' | ',p.prosecdef,p.provolatile,p.proisstrict,p.prorettype::regtype,array_to_string(p.proargnames,','),p.proowner::regrole,
              l.lanname,array_to_string(p.proconfig,','),has_function_privilege('public',p.oid,'EXECUTE'))
            FROM pg_proc p JOIN pg_language l ON l.oid=p.prolang WHERE p.oid=to_regprocedure(@f)
            """, ("f", fn)))!;
        var fns = new[] { "dispatch_auto_approve(uuid)", "work_answer_check(uuid,uuid,integer,text)", "dispatch_set_rules(uuid,uuid,uuid,boolean,text[],text,text)" };
        var before = new Dictionary<string, string>();
        var attributes = new Dictionary<string, string>();
        foreach (var f in fns.Append("checked_tables()")) (before[f], attributes[f]) = (await Body(f), await Attributes(f));
        // The bodies at 108 are the ones the migrations name: 106's two and 108's.
        Assert.Contains(before["work_answer_check(uuid,uuid,integer,text)"].Trim(), Database.Migrations().Single(m => m.Version.EndsWith("108_outside_work.sql", StringComparison.Ordinal)).Sql);
        Assert.Contains(before["dispatch_auto_approve(uuid)"].Trim(), Database.Migrations().Single(m => m.Version.EndsWith("106_slim_dispatch.sql", StringComparison.Ordinal)).Sql);
        Assert.Contains(before["dispatch_set_rules(uuid,uuid,uuid,boolean,text[],text,text)"].Trim(), Database.Migrations().Single(m => m.Version.EndsWith("106_slim_dispatch.sql", StringComparison.Ordinal)).Sql);
        await Seed(source);
        // 109 alone: a later migration may replace one of these bodies again (110 replaces work_answer_check's).
        await Apply(source, [Migration109]);
        foreach (var f in fns.Append("checked_tables()")) Assert.Equal((f, attributes[f]), (f, await Attributes(f)));
        var schema = (string)(await MemoryRows.Scalar(source, "SELECT current_schema()"))!;
        foreach (var (f, args) in new[] { ("dispatch_page_allowed(uuid,uuid)", "p_principal,p_connection"), ("dispatch_page_project(uuid,uuid)", "p_project,p_connection") })
            Assert.Equal((f, $"t | s | f | text | {args} | {attributes["dispatch_auto_approve(uuid)"].Split(" | ")[5]} | plpgsql | search_path=pg_catalog, {schema}, pg_temp | f"),
                (f, await Attributes(f)));
        async Task Changed(string f, string[] removed, string[] added)
        {
            var (r, a) = LineDiff.Of(before[f], await Body(f));
            Assert.Equal(removed, r);
            Assert.Equal(added, a);
        }
        await Changed(fns[0], ["   AND NOT EXISTS(SELECT 1 FROM pickup_standing s WHERE s.item=m.id)"], []);
        await Changed(fns[1],
            [
                "DECLARE r work_receipts; m memories; label text; idx integer; ship boolean; t uuid; lane work_lanes;",
                " IF p_choice IS NULL OR p_choice NOT IN ('A','B','C','D') THEN RAISE EXCEPTION 'Choose one of the current options' USING ERRCODE='22023'; END IF;",
                " idx:=ascii(p_choice)-ascii('A');",
                " label:=CASE WHEN r.detail ? 'options' THEN r.detail->'options'->>idx WHEN p_choice='A' THEN 'Completed' WHEN p_choice='B' THEN 'Didn''t work' END;",
                " IF label IS NULL THEN RAISE EXCEPTION 'Choose one of the current options' USING ERRCODE='22023'; END IF;",
            ],
            [
                "DECLARE r work_receipts; m memories; label text; ship boolean; t uuid; lane work_lanes;",
                " IF p_choice IS NULL OR p_choice NOT IN ('A','B') THEN RAISE EXCEPTION 'Choose A (Completed) or B (Didn''t work)' USING ERRCODE='22023'; END IF;",
                " label:=CASE p_choice WHEN 'A' THEN 'Completed' ELSE 'Didn''t work' END;",
            ]);
        await Changed(fns[2],
            [
                "DECLARE k dispatch_settings; rules jsonb; withdrawn integer:=0;",
                " IF NOT principal_has_role(p_principal,ARRAY['system']) OR NOT EXISTS(SELECT 1 FROM principals WHERE id=p_principal AND enabled",
                "   AND role='system' AND name='dispatch-operator') THEN",
                "   RAISE EXCEPTION 'Operator access required' USING ERRCODE='42501'; END IF;",
                " VALUES(p_principal,'rules',k.mode,p_connection,jsonb_build_object('project',p_project,'rules',rules,'withdrawn',withdrawn));",
            ],
            [
                "DECLARE k dispatch_settings; rules jsonb; withdrawn integer:=0; who text; reason text;",
                " IF NOT principal_has_role(p_principal,ARRAY['system','app']) THEN",
                "   RAISE EXCEPTION 'Changing dispatch settings is not available to this login' USING ERRCODE='42501'; END IF;",
                " who:=CASE WHEN principal_has_role(p_principal,ARRAY['system']) AND EXISTS(SELECT 1 FROM principals WHERE id=p_principal AND enabled",
                "     AND role='system' AND name='dispatch-operator') THEN 'operator' END;",
                " IF who IS NULL THEN",
                "   IF p_auto IS NOT NULL OR p_mode IS NOT NULL THEN",
                "     RAISE EXCEPTION 'Auto-approval and the permission mode are set on the engine''s host: rhythm dispatch rules <project>' USING ERRCODE='42501'; END IF;",
                "   reason:=dispatch_page_allowed(p_principal,p_connection);",
                "   IF reason IS NOT NULL THEN RAISE EXCEPTION '%',reason USING ERRCODE='42501'; END IF;",
                "   who:='page';",
                " END IF;",
                " IF who='page' THEN",
                "   reason:=dispatch_page_project(p_project,p_connection);",
                "   IF reason IS NOT NULL THEN RAISE EXCEPTION '%',reason USING ERRCODE='42501'; END IF;",
                " END IF;",
                " VALUES(p_principal,'rules',k.mode,p_connection,jsonb_build_object('project',p_project,'rules',rules,'withdrawn',withdrawn,'by',who));",
            ]);
        return true;
    });

    // After 109, a ticket, a project, a T3 connection and a login that rows of every old table named before it are each
    // deleted. Two were refused before, by references with no action: the login a hand registration and an outcome named,
    // and the T3 connection a session link named. Now they go.
    [PostgresFact] public async Task Migration109_DeletesStillWork() => await At(async source =>
    {
        var s = await Seed(source);
        await SeedOld(source, s);
        // A project of no memories of its own that a hand registration names.
        var spare = Guid.NewGuid();
        await MemoryRows.Run(source, """
            INSERT INTO memory_projects(id,subject_id,slug,name) VALUES(@spare,'household','demo-spare','DEMO spare');
            ALTER TABLE pickup_manual_owners DISABLE TRIGGER USER;
            INSERT INTO pickup_manual_owners(item,project,connection_id,thread,reference,registered_by) VALUES(@t,@spare,@c,'thread-demo-spare','DEMO spare',@reg);
            ALTER TABLE pickup_manual_owners ENABLE TRIGGER USER;
            """, ("spare", spare), ("t", s.History[3]), ("c", s.Connection), ("reg", s.Registrar));
        // Before: the login and the connection are refused (23503), and nothing changes.
        Assert.Equal("23503", await MemoryRows.Fails(source, "DELETE FROM principals WHERE id=@p", ("p", s.Registrar)));
        Assert.Equal("23503", await MemoryRows.Fails(source, """
            DELETE FROM agent_actions WHERE connection_id=@c; DELETE FROM agent_threads WHERE connection_id=@c; DELETE FROM connector_connections WHERE id=@c
            """, ("c", s.Connection)));
        await Migrate(source);
        // A ticket every old table named, into the trash and purged as a person deletes it for good.
        var ticket = s.History[0];
        await MemoryRows.Trash(source, s.House, ticket);
        await MemoryRows.Run(source, "UPDATE memory_trash SET trashed_at=now()-interval '15 days',purge_after=now()-interval '1 day' WHERE memory_id=@t", ("t", ticket));
        Assert.Equal(1, (await MemoryTrash.Purge(source, default)).Purged);
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM memories WHERE id=@t", ("t", ticket)));
        // The login the hand registrations and outcomes named.
        await MemoryRows.Run(source, "DELETE FROM principals WHERE id=@p", ("p", s.Registrar));
        // The T3 connection (its threads and actions first): its settings, leads and lanes' references go with it.
        await MemoryRows.Run(source, "DELETE FROM agent_actions WHERE connection_id=@c; DELETE FROM agent_threads WHERE connection_id=@c", ("c", s.Connection));
        await MemoryRows.Run(source, "DELETE FROM connector_connections WHERE id=@c", ("c", s.Connection));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM dispatch_settings"));
        // The project a hand registration named.
        await MemoryRows.Run(source, "DELETE FROM memory_projects WHERE id=@p", ("p", spare));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM memory_projects WHERE id=@p", ("p", spare)));
        return true;
    });

    // With rows in every one of the 14 tables and live work of every kind in the twelve, 109 applies and every row of
    // the twelve is as it was, but the standing approvals it adds.
    [PostgresFact] public async Task Migration109_KeepsEveryRowOfTheTwelve_ButTheStandingApprovalsItAdds() => await At(async source =>
    {
        var s = await Seed(source);
        await SeedOld(source, s);
        // A work hook's session still holding its claim while 109 applies (the seed's hooked claim closed its work).
        var store = new MemoryStore(source);
        var typos = (await store.CreateWork(s.House, new("DEMO: fix the typos", Project: "demo-app"), "task", "ready", null, null, MemoryLogins.Mcp, default)).Write.Id;
        await store.ClaimWork(s.House, typos, null, "Outside/9c1e77d2 - Codex", await WorkReports.Revision(source, typos), MemoryLogins.Mcp, default, "demo/typos");
        // Live work of every kind: an open project lead, an approval in force and one handed, a lane of dispatch's and one
        // outside dispatch, a dispatched, a plain and a hooked claim, and the household's check of the hooked work waiting.
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM dispatch_leads WHERE state='running'"));
        Assert.Equal(2L, await Count(source, "SELECT count(*) FROM work_approvals WHERE withdrawn_at IS NULL"));
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM work_approvals WHERE withdrawn_at IS NULL AND lead IS NOT NULL"));
        Assert.Equal((1L, 3L), (await Count(source, "SELECT count(*) FROM work_lanes WHERE state='open' AND work_lane_dispatched(id)"),
            await Count(source, "SELECT count(*) FROM work_lanes WHERE state='open' AND NOT work_lane_dispatched(id)")));
        Assert.Equal(3L, await Count(source, "SELECT count(*) FROM memory_work_claims WHERE expires_at>now()"));
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM memory_work_claims WHERE expires_at>now() AND label LIKE 'T3 dispatch/%'"));
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM memory_work_claims WHERE expires_at>now() AND label LIKE 'Outside/%'"));
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM work_receipts WHERE source='outside' AND kind='check' AND answer IS NULL"));
        foreach (var t in Twelve) Assert.True(await Count(source, $"SELECT count(*) FROM {t}") > 0, t);
        var before = new Dictionary<string, string>();
        foreach (var t in Twelve) before[t] = await Hash(source, t);
        var claims = await Hash(source, "memory_work_claims");
        var work = await Hash(source, "memory_work");
        // Compare 109's rows before later migrations add columns to the tables it kept.
        await Apply(source, [Migration109]);
        // (dispatch_settings gains page_settings, off: its rows are compared without it.)
        foreach (var t in Twelve.Where(t => t != "work_approvals")) Assert.Equal((t, before[t]), (t, await Hash(source, t)));
        Assert.Equal(before["work_approvals"], await Hash(source, "work_approvals", $"ticket<>'{s.StandingOnly}'"));
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM work_approvals WHERE ticket=@t", ("t", s.StandingOnly)));
        Assert.Equal((claims, work), (await Hash(source, "memory_work_claims"), await Hash(source, "memory_work")));
        return true;
    });

    // The backup taken before 109 is the only way back from the drop. Restored as engine/backup restores it
    // (pg_dump, pg_restore, the quarantine), an install gets the old tables back with every row, at schema 108; the next
    // migrate applies 109 again and counts the same rows.
    [RestoreFact] public async Task Restore_ADumpMadeBefore109_BringsBackTheOldTablesAt108() => await At(async source =>
    {
        var s = await Seed(source);
        await SeedOld(source, s);
        var name = new NpgsqlConnectionStringBuilder(source.ConnectionString).Database!;
        var restoredName = name + "_restored";
        NpgsqlDataSource? restored = null;
        try
        {
            restored = await MemoryRestoreTests.BackUpAndRestore(name, restoredName);
            Assert.EndsWith("108_outside_work.sql", (string)(await MemoryRows.Scalar(restored, "SELECT max(version) FROM schema_versions"))!);
            foreach (var (t, n) in Counts) Assert.Equal((t, (long)n), (t, await Count(restored, $"SELECT count(*) FROM {t}")));
            foreach (var t in Old) Assert.Equal((t, await Hash(source, t)), (t, await Hash(restored, t)));
            var notices = new List<string>();
            Assert.Equal(From109, await Migrate(restored, notices));
            Assert.StartsWith($"finish: dropped 14 old dispatch tables holding {Counts.Values.Sum()} rows (", notices.Single(n => n.StartsWith("finish: dropped", StringComparison.Ordinal)));
            foreach (var t in Old) Assert.Null(await MemoryRows.Scalar(restored, "SELECT to_regclass(@t)::text", ("t", t)));
        }
        finally { await MemoryRows.DropDatabase(restored, restoredName); }
        return true;
    });

    // An install that jumps from 0.1.0-alpha.4 (at migration 090): every packaged migration from 091 applies in one run,
    // as the migrate command runs them, on an alpha.4-shaped database (one harness and one app login, two projects, a
    // ticket in each of Backlog, Ready, Active with a live plain claim, Review twice and Done), and every count each
    // carry-over NOTICE gives is 0.
    [PostgresFact] public async Task Upgrade_FromAlpha4_AppliesEveryMigrationInOneRun() => await At(async source =>
    {
        Assert.EndsWith("090_work_summary_guard.sql", (string)(await MemoryRows.Scalar(source, "SELECT max(version) FROM schema_versions"))!);
        var (harness, app) = (Guid.NewGuid(), Guid.NewGuid());
        await MemoryRows.Run(source, """
            INSERT INTO principals(id,name,token_hash,role) VALUES(@h,'alpha-harness',repeat('a',64),'harness'),(@a,'alpha-app',repeat('b',64),'app');
            INSERT INTO memory_projects(id,subject_id,slug,name) VALUES(gen_random_uuid(),'household','demo-app','DEMO app'),(gen_random_uuid(),'household','demo-site','DEMO site');
            """, ("h", harness), ("a", app));
        var states = new[] { ("backlog", "demo-app"), ("ready", "demo-app"), ("active", "demo-site"), ("review", "demo-app"), ("review", "demo-site"), ("done", "demo-app") };
        foreach (var (state, slug) in states)
        {
            var id = await MemoryRows.Memory(source, "household", null, $"DEMO: a {state} ticket of {slug}", ",project_id,status", ",(SELECT id FROM memory_projects WHERE slug=@slug),'canonical'",
                ("slug", slug));
            await MemoryRows.Run(source, "INSERT INTO memory_work(memory_id,work_type,state) VALUES(@i,'task',@s)", ("i", id), ("s", state));
            if (state == "active")
                await MemoryRows.Run(source, "INSERT INTO memory_work_claims(memory_id,claim_id,label,claimed_by,channel,expires_at) VALUES(@i,gen_random_uuid(),'DEMO desk - claude-code',@h,'mcp',now()+interval '1 hour')",
                    ("i", id), ("h", harness));
        }
        var notices = new List<string>();
        var applied = await Migrate(source, notices);
        Assert.Equal(Database.Migrations().Count(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations.091") >= 0), applied.Count);
        Assert.Contains(applied, a => a.EndsWith("109_finish.sql", StringComparison.Ordinal));
        Assert.Equal(Database.Migrations()[^1].Version, applied[^1]);
        Assert.True(await new Database(source).Current(default));
        // Close counts the existing Review tickets without changing them. The other notices count carried data.
        Assert.True(notices.Remove("owner close: 2 ticket(s) in Review, 2 of them the owner may close from Projects"));
        // A person's own change counts the work it would end now (the live plain claim), and changes nothing.
        Assert.True(notices.Remove("owner status: 6 work item(s) listed; a person's change would end work on 1 of them (0 a lead's, 0 handed to a lead before, 1 a session's claim, 0 with a check under Needs you); 0 superseded ship check(s) no longer count as open"),
            string.Join(" | ", notices.Where(n => n.StartsWith("owner status", StringComparison.Ordinal))));
        // A note (113) counts the open tickets and whom a note on them would tell, without changing them: the live plain
        // claim's session is one Rhythm can't reach. 55 is the event names the dispatch log takes with note.
        Assert.True(notices.Remove("owner note: 5 open ticket(s): a note tells a lead on 0 (0 where dispatch is on), and nobody on 1 a session Rhythm can't reach holds; the dispatch log takes 55 event names, note among them"),
            string.Join("\n", notices.Where(n => n.StartsWith("owner note:", StringComparison.Ordinal))));
        // Following a worker (116) counts the open lanes and the live dispatched claims without changing them: none.
        Assert.True(notices.Remove("follow worker: 0 open lane(s) list 0 thread(s) whose checkout is on another branch now; 0 live dispatched claim(s) wait for the engine to read their thread from T3."),
            string.Join(" | ", notices.Where(n => n.StartsWith("follow worker:", StringComparison.Ordinal))));
        // Agent-filed work (117) counts the projects that ship on their own and the approvals in force, and changes nothing:
        // 56 is the event names the dispatch log takes with file.
        Assert.True(notices.Remove("agent filed: 0 project(s) ship on their own, where an agent-filed bug is approved on its own; approvals in force: none; the dispatch log takes 56 event names, file among them"),
            string.Join(" | ", notices.Where(n => n.StartsWith("agent filed:", StringComparison.Ordinal))));
        // Archive (118) counts what an archive could end now without changing it: the live plain claim; agent actions take
        // eight verbs with archive, unarchive and fresh.
        Assert.True(notices.Remove("agent archive: 0 session(s) observed; an archive would end 0 open lead(s) with a thread and at most 1 live claim(s); agent actions take 8 verbs, archive, unarchive and fresh among them"),
            string.Join(" | ", notices.Where(n => n.StartsWith("agent archive:", StringComparison.Ordinal))));
        // Filed together (119) counts the agent-filed bugs that wait for a lead, and changes nothing: none.
        Assert.True(notices.Remove("filed together: 0 agent-filed bug(s) approved on their own wait for a lead in 0 project(s); each eligible one is a candidate now, all at once"),
            string.Join(" | ", notices.Where(n => n.StartsWith("filed together:", StringComparison.Ordinal))));
        // The page limit (120) counts the saved versions and open Studio drafts, and changes nothing: none.
        Assert.True(notices.Remove("page limit: a dashboard page may hold 2000000 characters now; 0 saved version(s), the longest 0 characters, none changed; 0 open Studio draft(s)"),
            string.Join(" | ", notices.Where(n => n.StartsWith("page limit:", StringComparison.Ordinal))));
        // Snapshots (124) count the shares whose history would note a snapshot, and change nothing: none.
        Assert.True(notices.Remove("dashboard snapshots: 0 share(s) live or waiting now, none changed; a snapshot saved of a shared dashboard is noted in its share's history as snapshot_made"),
            string.Join(" | ", notices.Where(n => n.StartsWith("dashboard snapshots:", StringComparison.Ordinal))));
        // Guest changes (125) count the shares, each with its guests' changes off, and change nothing: none.
        Assert.True(notices.Remove("guest changes: 0 share(s), none with guest changes on; each stays off until a person turns it on in Settings > Sharing"),
            string.Join(" | ", notices.Where(n => n.StartsWith("guest changes:", StringComparison.Ordinal))));
        // Team records (146) count the Family work items any login that reads Family may change, and change nothing: the
        // six tickets, none written by a person.
        Assert.True(notices.Remove("team records: 6 Family work item(s), 0 of them written by a person, may be changed by any login that reads Family once per-person scopes are on (words, tags, work fields, append, links); no row changed"),
            string.Join(" | ", notices.Where(n => n.StartsWith("team records:", StringComparison.Ordinal))));
        // Public release calls (149) count the projects opted in and their Done code tickets with no call or a pending one, and
        // change nothing: none is opted in until a person adds the line.
        Assert.True(notices.Remove("public release calls: 0 project(s) opted in; 0 Done code ticket(s) there have no call and 0 a pending one, for supervision to raise with each project lead a batch at a time; no row changed"),
            string.Join(" | ", notices.Where(n => n.StartsWith("public release calls:", StringComparison.Ordinal))));
        // Removing a team record's depends_on links (150) counts the ones from a Family work item, and changes nothing: none.
        Assert.True(notices.Remove("team record unlink: 0 depends_on link(s) from a Family work item may be removed by any login that reads Family once per-person scopes are on, as its work fields are changed; no row changed"),
            string.Join(" | ", notices.Where(n => n.StartsWith("team record unlink:", StringComparison.Ordinal))));
        // A verification that sets its ticket's public release call (151) counts the ones left out of date: none, and nothing changes.
        Assert.True(notices.Remove("verified call: 0 ticket(s) in Review whose verification its own public release call put out of date, for the lead to verify once more; no row changed"),
            string.Join(" | ", notices.Where(n => n.StartsWith("verified call:", StringComparison.Ordinal))));
        // Grill counts the existing Backlog and Ready tickets without changing them: none is approved or claimed.
        Assert.True(notices.Remove("work grill: 0 T3(s) with dispatch settings, none with a grill prompt yet; 2 ticket(s) in Backlog or Ready, 2 of them unapproved and unclaimed"));
        // Every count each carry-over notice gives is 0: what is left of a notice once the numbers in it that are no counts
        // (a migration's number, a name with a digit, "14 old tables") are taken out has no digit but 0.
        Assert.NotEmpty(notices);
        var counted = notices.Where(n => System.Text.RegularExpressions.Regex.IsMatch(System.Text.RegularExpressions.Regex.Replace(n,
            @"\bT3\b|migrations? \d+|\b1\d\d\b(?= \()|\b14 old|\bv\d+\b|\b\d{4}-\d{2}-\d{2}\b", ""), "[1-9]")).ToArray();
        Assert.Empty(counted);
        Assert.Contains("finish: dropped 14 old dispatch tables holding 0 rows (pickup_assignments 0, pickup_capacity 0, pickup_followups 0, pickup_leads 0, pickup_manual_owners 0, pickup_policies 0, pickup_receipts 0, pickup_resumes 0, pickup_route_decisions 0, pickup_route_requests 0, pickup_standing 0, pickup_waits 0, pickup_work_outcomes 0, agent_links 0)", notices);
        // The work it held is as it was: six tickets in their states, the live claim, no approval, no dispatch settings.
        Assert.Equal("active,backlog,done,ready,review,review", await MemoryRows.Scalar(source, "SELECT string_agg(state,',' ORDER BY state) FROM memory_work"));
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM memory_work_claims WHERE expires_at>now()"));
        Assert.Equal(0L, await Count(source, "SELECT (SELECT count(*) FROM work_approvals)+(SELECT count(*) FROM dispatch_settings)"));
        return true;
    }, before: "091");
}

// The lines one text removes and adds against another, in order (a longest-common-subsequence diff).
static class LineDiff
{
    public static (string[] Removed, string[] Added) Of(string before, string after)
    {
        var a = before.Replace("\r\n", "\n").Split('\n');
        var b = after.Replace("\r\n", "\n").Split('\n');
        var lcs = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
            for (var j = b.Length - 1; j >= 0; j--)
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
        var (removed, added) = (new List<string>(), new List<string>());
        int x = 0, y = 0;
        while (x < a.Length && y < b.Length)
        {
            if (a[x] == b[y]) { x++; y++; }
            else if (lcs[x + 1, y] >= lcs[x, y + 1]) removed.Add(a[x++]);
            else added.Add(b[y++]);
        }
        removed.AddRange(a[x..]);
        added.AddRange(b[y..]);
        return ([.. removed], [.. added]);
    }
}
