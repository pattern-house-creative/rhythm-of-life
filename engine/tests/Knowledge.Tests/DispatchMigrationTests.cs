using Knowledge;
using Npgsql;

namespace Knowledge.Tests;

// Migration 106 (docs/dev/dispatch.md, Upgrading from pickup) on a database at 105 with live data: what it carries and
// says, each refusal changing nothing, and the history it keeps letting every delete through. Every project, thread and
// model is made up.
public sealed class DispatchMigrationTests
{
    static (string Version, string Sql)[] Before106 => [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations.106") < 0)];
    static (string Version, string Sql) Migration106 => Database.Migrations().Single(m => m.Version.EndsWith("_slim_dispatch.sql", StringComparison.Ordinal));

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

    static async Task<T> With<T>(Func<NpgsqlDataSource, Task<T>> test)
    {
        var name = "rhythm_test_" + Guid.NewGuid().ToString("N")[..12];
        var source = await MemoryRows.NewDatabase(name);
        try
        {
            await Apply(source, Before106);
            return await test(source);
        }
        finally { await MemoryRows.DropDatabase(source, name); }
    }

    static async Task<object?> Scalar(NpgsqlDataSource s, string sql, params (string, object?)[] args) => await MemoryRows.Scalar(s, sql, args);
    static async Task<long> Count(NpgsqlDataSource s, string sql, params (string, object?)[] args) => Convert.ToInt64(await MemoryRows.Scalar(s, sql, args));

    // What an install at 105 holds while dispatch is paused and drained.
    sealed record Seeded(Guid Connection, Guid House, Guid Lead, Guid ClosedLead, Guid TwinLead, Guid GhostLead, Guid Review, Guid Launched,
        Guid Reserved, Guid Done, Guid Returned, Guid Released, Guid Manual, Guid ManualNone, Guid Twin, Guid TwinElsewhere, Guid Pickup, Guid Operator,
        Guid Registrar, Guid Acknowledger, Dictionary<Guid, Guid> Grants, long[] DeadReceipts, long[] LiveReceipts);

    static readonly Guid LeadId = Guid.Parse("00000000-0000-4000-8000-00000000a001"), ClosedId = Guid.Parse("00000000-0000-4000-8000-00000000a002"),
        TwinId = Guid.Parse("00000000-0000-4000-8000-00000000a003"), GhostId = Guid.Parse("00000000-0000-4000-8000-00000000a004");

    // A paused install at 105: one T3 with two supervisors, rules for a project, a slug two projects share and a slug of no
    // project, a runtime mode; an open lead with tickets launched, bound (in Review), reserved, done, returned and
    // released; a closed lead; a lead of the shared slug placed by its tickets and one of no project; a lead a person
    // registered by hand for a ticket with an approval and one without; untold receipts of every carried kind and of each
    // dead kind, a woken and an acknowledged one; a future and a fired follow-up; two decisions; the engine's two logins.
    static async Task<Seeded> Seed(NpgsqlDataSource source)
    {
        await new Principals(source).Install(TestSettings.Use(), default);
        var house = await Scoped.Principal(source, "upgrade-house", "harness");
        var principals = new Principals(source);
        var pickup = await principals.System("pickup", default);
        var @operator = await principals.System("pickup-operator", default);
        var registrar = await Scoped.Principal(source, "upgrade-registrar", "harness");
        var acknowledger = await Scoped.Principal(source, "upgrade-acknowledger", "harness");
        var store = new MemoryStore(source);
        async Task<Guid> Ticket(string words, string state, string project = "up-demo") =>
            (await store.CreateWork(house, new("DEMO: " + words, Project: project), "task", state, null, null, MemoryLogins.Mcp, default)).Write.Id;
        var (review, launched, reserved, done) = (await Ticket("review the gate", "review"), await Ticket("oil the hinge", "ready"),
            await Ticket("paint the fence", "ready"), await Ticket("sweep the path", "active"));
        await store.UpdateWork(house, done, null, "done", null, false, "DEMO: swept.", null, MemoryLogins.Mcp, default);
        var (returned, released, manual, manualNone) = (await Ticket("fix the latch", "ready"), await Ticket("trim the hedge", "ready"),
            await Ticket("mend the roof", "active"), await Ticket("clean the gutter", "active"));
        var twin = await Ticket("stake the beans", "ready", "up-twin");
        // The same slug, a person's own project (per-person scopes on).
        await Scoped.Mode(source, "on");
        var sam = await Scoped.Principal(source, "upgrade-sam", "harness", "sam");
        var samsTwin = (await store.CreateWork(sam, new("DEMO: sow the seeds", Scope: "private", Project: "up-twin"), "task", "ready", null, null, MemoryLogins.Mcp, default)).Write.Id;
        var twinElsewhere = (Guid)(await Scalar(source, "SELECT project_id FROM memories WHERE id=@t", ("t", samsTwin)))!;
        var connection = Guid.NewGuid();
        var grants = new Dictionary<Guid, Guid>();
        foreach (var t in new[] { review, launched, reserved, done, returned, released, manual, twin }) grants[t] = Guid.NewGuid();
        await MemoryRows.Run(source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,managed_by,mode,account,settings)
              VALUES(@c,'t3','runtime','household','DEMO T3','rhythm','operate','env-demo-up',
                '{"projects":{"proj-up":{"collection":"up-demo"},"proj-twin":{"collection":"up-twin"}}}');
            UPDATE pickup_control SET connection_id=@c,owner='native',mode='paused',supervisors=ARRAY['thread-up-orch','thread-up-extra'],
              project_rules='{"up-demo":{"ship":true,"autoApprove":["bug"]},"up-twin":{"ship":false},"up-ghost":{"ship":true}}',
              runtime_modes='{"up-demo":"auto"}';
            INSERT INTO agent_threads(connection_id,thread_id,project_id,collection,status,first_seen_at,observed_at) VALUES
              (@c,'thread-up-lead','proj-up','up-demo','completed',now(),now()),(@c,'thread-up-worker','proj-up','up-demo','completed',now(),now()),
              (@c,'thread-up-manual','proj-up','up-demo','completed',now(),now()),(@c,'thread-up-orch','proj-up','up-demo','completed',now(),now());
            INSERT INTO pickup_leads(id,project,connection_id,title,thread,generation,source,state,closed_at) VALUES
              (@l1,'up-demo',@c,'DEMO lead','thread-up-lead',2,'native','running',NULL),
              (@l2,'up-demo',@c,'DEMO old lead','thread-up-old',2,'native','closed',now()),
              (@l3,'up-twin',@c,'DEMO twin lead','thread-up-twin',2,'native','running',NULL),
              (@l4,'up-ghost',@c,'DEMO ghost lead','thread-up-ghost',2,'native','running',NULL);
            INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_at)
              SELECT m.id,m.project_id,(@grants::jsonb->>(m.id::text))::uuid,'board',m.revision,now()-interval '1 day' FROM memories m
              WHERE @grants::jsonb ? m.id::text;
            INSERT INTO pickup_assignments(id,item,grant_id,project,revision,lead_id,worker_request,connection_id,worker_thread,generation,source,state,outcome,ended_at,execution)
              SELECT gen_random_uuid(),x.item,(@grants::jsonb->>(x.item::text))::uuid,x.project,1,x.lead,encode(sha256(convert_to(x.item::text,'UTF8')),'hex'),@c,x.worker,2,'native',x.state,x.outcome,
                CASE WHEN x.outcome IS NOT NULL THEN now() END,x.execution
              FROM (VALUES (@review,'up-demo',@l1,'thread-up-worker','bound',NULL,'worker'),(@launched,'up-demo',@l1,NULL,'launched',NULL,NULL),
                (@reserved,'up-demo',NULL,NULL,'reserved',NULL,NULL),(@done,'up-demo',@l1,'thread-up-worker','ended','done','worker'),
                (@returned,'up-demo',@l1,NULL,'ended','returned',NULL),(@released,'up-demo',@l1,NULL,'ended','released',NULL),
                (@twin,'up-twin',@l3,NULL,'launched',NULL,NULL)) x(item,project,lead,worker,state,outcome,execution);
            INSERT INTO pickup_manual_owners(item,project,connection_id,thread,reference,registered_by)
              SELECT m.id,m.project_id,@c,'thread-up-manual','DEMO appointment',@reg FROM memories m WHERE m.id IN (@manual,@none);
            INSERT INTO pickup_followups(item,due_at,source) VALUES(@launched,now()+interval '1 day','native'),(@returned,now()-interval '1 hour','native');
            INSERT INTO pickup_route_decisions(id,connection_id,project,actor,decision,result,notified) VALUES
              (gen_random_uuid(),@c,'up-demo','thread-up-orch','{"op":"route","generation":2}','{"ok":true}',true),
              (gen_random_uuid(),@c,'up-demo','thread-up-orch','{"op":"nonsense"}','{"refused":"DEMO"}',true);
            INSERT INTO agent_actions(id,connection_id,verb,target,fingerprint,sign_in,principal_id,state)
              VALUES(gen_random_uuid(),@c,'launch','thread-up-lead',repeat('d',64),1,@pickup,'confirmed');
            """, ("c", connection), ("l1", LeadId), ("l2", ClosedId), ("l3", TwinId), ("l4", GhostId),
            ("grants", System.Text.Json.JsonSerializer.Serialize(grants.ToDictionary(g => g.Key.ToString(), g => g.Value.ToString()))),
            ("review", review), ("launched", launched), ("reserved", reserved), ("done", done), ("returned", returned), ("released", released),
            ("twin", twin), ("manual", manual), ("none", manualNone), ("reg", registrar), ("pickup", pickup));
        // Receipts: one untold of each carried kind, each dead kind, and a woken and an acknowledged one.
        async Task<long> Receipt(string kind, Guid item, string? target = null, bool woken = false, bool acked = false) => Convert.ToInt64(await Scalar(source, """
            INSERT INTO pickup_receipts(assignment,item,grant_id,kind,revision,source,key,woken_at,acknowledged_at,acknowledged_by,target_connection,target_thread)
            SELECT (SELECT a.id FROM pickup_assignments a WHERE a.item=@i),@i,CASE WHEN @t::text IS NULL THEN (@g)::uuid END,@k,1,'observed',
              'demo-'||@k||'-'||gen_random_uuid(),CASE WHEN @w THEN now() END,CASE WHEN @a THEN now() END,CASE WHEN @a THEN @by END,
              CASE WHEN @t::text IS NOT NULL THEN @c END,@t
            RETURNING id
            """, ("i", item), ("g", grants.TryGetValue(item, out var g) ? g : Guid.NewGuid()), ("k", kind), ("t", target), ("w", woken), ("a", acked),
            ("by", acknowledger), ("c", connection)));
        var live = new[] { await Receipt("review", review), await Receipt("arrival", launched), await Receipt("mode_capped", review),
            await Receipt("missing_lead", returned, "thread-up-orch"), await Receipt("followup", returned) };
        var dead = new[] { await Receipt("verified", done), await Receipt("rework", review), await Receipt("decision", review), await Receipt("help", review),
            await Receipt("answered", review), await Receipt("review", launched, woken: true), await Receipt("interrupted", returned, acked: true) };
        return new(connection, house, LeadId, ClosedId, TwinId, GhostId, review, launched, reserved, done, returned, released, manual, manualNone, twin,
            twinElsewhere, pickup, @operator, registrar, acknowledger, grants, dead, live);
    }

    // Every row of every table the upgrade reads or writes, as one checksum.
    static async Task<string> Checksum(NpgsqlDataSource source)
    {
        var tables = new[] { "pickup_control", "pickup_events", "pickup_leads", "pickup_assignments", "pickup_receipts", "pickup_followups", "pickup_waits",
            "pickup_route_requests", "pickup_route_decisions", "pickup_route_readers", "pickup_choice_waits", "pickup_manual_owners", "work_approvals",
            "work_receipts", "work_lanes", "principals", "agent_runs", "agent_actions", "memory_work_claims", "memory_work" };
        var parts = new List<string>();
        foreach (var t in tables) parts.Add((string)(await Scalar(source, $"SELECT md5(coalesce(string_agg(x::text,'|' ORDER BY x::text),'')) FROM {t} x"))!);
        parts.Add((string)(await Scalar(source, "SELECT md5(string_agg(proname||prosrc,'|' ORDER BY proname,oid)) FROM pg_proc WHERE pronamespace=current_schema()::regnamespace"))!);
        return string.Join(",", parts);
    }

    [PostgresFact] public async Task Upgrade_CarriesLeadsApprovalsNoticesDecisionsRulesAndOutcomes() => await With(async source =>
    {
        var s = await Seed(source);
        var notices = new List<string>();
        await Apply(source, [Migration106], notices);
        // The counts the release compares, one line each.
        Assert.True(notices.Contains("dispatch: 3 leads carried (2 open), 1 hand-registered leads, 1 leads with no project and 0 with no T3 connection left as history"), string.Join(" | ", notices));
        Assert.True(notices.Contains("dispatch: 7 approvals carry their lead, 1 wait for one, 1 released approvals withdrawn, 1 owner approvals made"), string.Join(" | ", notices));
        Assert.True(notices.Contains("dispatch: 5 notices, 2 follow-ups and 2 decisions carried; 4 upgrade notices wait until dispatch is on"), string.Join(" | ", notices));
        Assert.True(notices.Contains("dispatch: rules for 3 projects; 1 T3 row(s) with an orchestrator; 1 extra supervisors dropped"), string.Join(" | ", notices));
        Assert.True(notices.Contains("dispatch: 0 open lead(s) whose project no longer maps to their T3; before resuming dispatch, fix that T3's project "
            + "mapping in Connections, or end each with rhythm dispatch end <lead> --reason <text>"), string.Join(" | ", notices));
        Assert.True(notices.Contains("dispatch: 0 outcome receipt(s) of hand-registered leads take their open ticket's grant"), string.Join(" | ", notices));
        Assert.True(notices.Contains("dispatch: 1 further supervisor thread(s) are no longer followed: only the first is the orchestrator"), string.Join(" | ", notices));
        Assert.True(notices.Contains("dispatch: 1 project rule key(s) name no project and are not kept"), string.Join(" | ", notices));
        // Leads: carried with their ids, state and thread; the twin's placed by its ticket; the ghost's left as history.
        Assert.Equal("running/thread-up-lead/carried", await Scalar(source, "SELECT state||'/'||thread||'/'||source FROM dispatch_leads WHERE id=@l", ("l", s.Lead)));
        Assert.Equal("closed", await Scalar(source, "SELECT state FROM dispatch_leads WHERE id=@l", ("l", s.ClosedLead)));
        Assert.Equal(await Scalar(source, "SELECT project_id FROM memories WHERE id=@t", ("t", s.Twin)),
            await Scalar(source, "SELECT project_id FROM dispatch_leads WHERE id=@l", ("l", s.TwinLead)));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM dispatch_leads WHERE id=@l", ("l", s.GhostLead)));
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM pickup_leads WHERE id=@l", ("l", s.GhostLead)));
        var owner = (Guid)(await Scalar(source, "SELECT id FROM dispatch_leads WHERE source='owner' AND thread='thread-up-manual'"))!;
        Assert.Equal(s.Registrar, await Scalar(source, "SELECT appointed_by FROM dispatch_leads WHERE id=@l", ("l", owner)));
        // Approvals: each keeps its assignment's lead; the reserved one waits; the released one is withdrawn by the owner;
        // the hand-registered tickets are led by their lead, the one with no approval under the owner's own.
        foreach (var t in new[] { s.Review, s.Launched, s.Done, s.Returned })
            Assert.Equal(s.Lead, await Scalar(source, "SELECT lead FROM work_approvals WHERE ticket=@t AND withdrawn_at IS NULL", ("t", t)));
        Assert.Equal(s.TwinLead, await Scalar(source, "SELECT lead FROM work_approvals WHERE ticket=@t AND withdrawn_at IS NULL", ("t", s.Twin)));
        Assert.True(await Scalar(source, "SELECT lead FROM work_approvals WHERE ticket=@t AND withdrawn_at IS NULL", ("t", s.Reserved)) is DBNull or null);
        Assert.Equal("owner", await Scalar(source, "SELECT withdrawn_how FROM work_approvals WHERE ticket=@t", ("t", s.Released)));
        Assert.Equal(owner, await Scalar(source, "SELECT lead FROM work_approvals WHERE ticket=@t AND withdrawn_at IS NULL", ("t", s.Manual)));
        Assert.Equal($"owner/{owner}", await Scalar(source, "SELECT source||'/'||lead FROM work_approvals WHERE ticket=@t AND withdrawn_at IS NULL", ("t", s.ManualNone)));
        // Every grant in force is the one 105 read, but for those two.
        foreach (var (t, g) in s.Grants.Where(g => g.Key != s.Released))
            Assert.Equal(g, await Scalar(source, "SELECT work_current_grant(@t)", ("t", t)));
        // Notices: the untold receipts of the carried kinds, each to its recipient; no dead kind, woken or acknowledged one.
        Assert.Equal("arrival:lead,followup:lead,missing_lead:orchestrator,mode_capped:person,review:lead", await Scalar(source, """
            SELECT string_agg(event||':'||to_role,',' ORDER BY event) FROM dispatch_log WHERE kind='notice' AND key LIKE 'carried:%'
            """));
        Assert.Equal(s.Lead, await Scalar(source, "SELECT lead FROM dispatch_log WHERE key='carried:'||@r", ("r", s.LiveReceipts[0])));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM dispatch_log WHERE key=ANY(@k)", ("k", s.DeadReceipts.Select(d => "carried:" + d).ToArray())));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM dispatch_log WHERE (told_at IS NOT NULL OR closed_at IS NOT NULL) AND key NOT LIKE 'known:%'"));
        // What each carried lead already knew (launched with it, or its worker bound) is kept as a told, closed arrival.
        Assert.Equal(3L, await Count(source, "SELECT count(*) FROM dispatch_log WHERE key LIKE 'known:%' AND event='arrival' AND told_at IS NOT NULL AND closed_at IS NOT NULL"));
        // Follow-ups at their times, a fired one due now.
        Assert.Equal(2L, await Count(source, "SELECT count(*) FROM dispatch_log WHERE event='followup' AND key LIKE 'followup:%' AND due_at IS NOT NULL AND to_role='lead'"));
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM dispatch_log WHERE key LIKE 'followup:%' AND due_at<now()"));
        // Upgrade notices: each running lead and the orchestrator, untold until dispatch is on.
        Assert.Equal("lead,lead,lead,orchestrator", await Scalar(source, "SELECT string_agg(to_role,',' ORDER BY to_role) FROM dispatch_log WHERE event='upgrade'"));
        // Decisions: with their ids; an op no longer known recorded as refused.
        Assert.Equal("refused,route", await Scalar(source, "SELECT string_agg(event,',' ORDER BY event) FROM dispatch_log WHERE kind='decision'"));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM pickup_route_decisions d WHERE NOT EXISTS(SELECT 1 FROM dispatch_log l WHERE l.decision=d.id)"));
        // Settings: one row for the T3; the first supervisor is the orchestrator; rules by project id, under both projects of
        // the shared slug, the runtime mode as the project's mode; the board's write names renamed.
        Assert.Equal("paused/thread-up-orch/setDispatch,handoffDispatch", await Scalar(source,
            "SELECT mode||'/'||orchestrator||'/'||array_to_string(grant_writes,',') FROM dispatch_settings WHERE connection_id=@c", ("c", s.Connection)));
        var demo = (Guid)(await Scalar(source, "SELECT project_id FROM memories WHERE id=@t", ("t", s.Review)))!;
        Assert.Equal("""{"mode": "auto", "ship": true, "autoApprove": ["bug"]}""", await Scalar(source, "SELECT (project_rules->@p)::text FROM dispatch_settings", ("p", demo.ToString())));
        Assert.Equal(2L, await Count(source, "SELECT count(*) FROM dispatch_settings s, memory_projects p WHERE p.slug='up-twin' AND s.project_rules->(p.id::text)='{\"ship\":false}'::jsonb"));
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM dispatch_settings"));
        // The engine's logins keep their ids under their new names.
        Assert.Equal("dispatch/dispatch-operator", await Scalar(source,
            "SELECT (SELECT name FROM principals WHERE id=@p)||'/'||(SELECT name FROM principals WHERE id=@o)", ("p", s.Pickup), ("o", s.Operator)));
        // Each live outcome is the one 105 read, the turns are renamed, and 106 is recorded.
        Assert.NotNull(await Scalar(source, "SELECT to_regclass('agent_turns')::text"));
        Assert.Null(await Scalar(source, "SELECT to_regclass('agent_runs')::text"));
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM schema_versions WHERE version LIKE '%.106_slim_dispatch.sql'"));
        return true;
    });

    [PostgresFact] public async Task Upgrade_RefusesWorkInFlight_ChangingNothing() => await With(async source =>
    {
        var s = await Seed(source);
        async Task Refuses(string setup, string undo, string words)
        {
            await MemoryRows.Run(source, setup, ("c", s.Connection), ("t", s.Launched), ("p", s.Pickup), ("g", s.Grants[s.Launched]));
            var before = await Checksum(source);
            var e = await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration106]));
            Assert.Contains(words, e.MessageText);
            Assert.Equal(0L, await Count(source, "SELECT count(*) FROM schema_versions WHERE version LIKE '%106_slim_dispatch.sql'"));
            Assert.Null(await Scalar(source, "SELECT to_regclass('dispatch_leads')::text"));
            Assert.Equal(before, await Checksum(source));
            await MemoryRows.Run(source, undo, ("c", s.Connection), ("t", s.Launched), ("p", s.Pickup), ("g", s.Grants[s.Launched]));
        }
        await Refuses("UPDATE pickup_control SET mode='on'", "UPDATE pickup_control SET mode='paused'", "Pause dispatch before upgrading");
        // A worker's live claim, written past 105's own guard (which a worker's claim passed when it was made).
        await Refuses("""
            ALTER TABLE memory_work_claims DISABLE TRIGGER USER;
            INSERT INTO memory_work_claims(memory_id,claim_id,label,claimed_by,channel,claimed_at,expires_at)
              SELECT @t,gen_random_uuid(),'T3 pickup/'||@g||'/DEMO worker - demo-agent',@p,'mcp',now(),now()+interval '1 hour';
            ALTER TABLE memory_work_claims ENABLE TRIGGER USER;
            """, "ALTER TABLE memory_work_claims DISABLE TRIGGER USER; DELETE FROM memory_work_claims; ALTER TABLE memory_work_claims ENABLE TRIGGER USER",
            "A dispatched worker still holds its claim");
        await Refuses("UPDATE pickup_leads SET state='launching' WHERE thread='thread-up-twin'", "UPDATE pickup_leads SET state='running' WHERE thread='thread-up-twin'",
            "A lead is waiting to launch");
        await Refuses("UPDATE pickup_assignments SET state='held',hold_scope='ticket' WHERE item=@t", "UPDATE pickup_assignments SET state='launched',hold_scope=NULL WHERE item=@t",
            "A held assignment is not settled");
        // A decision that succeeded, its execution receipt to tell, naming an assignment still open.
        await Refuses("""
            UPDATE pickup_route_decisions SET notify_thread='thread-up-lead',notified=false,
              result=jsonb_build_object('assignments',jsonb_build_array((SELECT id::text FROM pickup_assignments WHERE item=@t)))
            WHERE decision->>'op'='route'
            """, "UPDATE pickup_route_decisions SET notify_thread=NULL,notified=true,result='{\"ok\":true}' WHERE decision->>'op'='route'",
            "An execution receipt is not delivered yet");
        await Refuses("INSERT INTO pickup_choice_waits(id,connection_id,actor,project,choice,reason) VALUES(gen_random_uuid(),@c,'thread-up-lead','up-demo','{}','DEMO')",
            "DELETE FROM pickup_choice_waits", "A decision waits for a model");
        await Refuses("UPDATE agent_actions SET state='requested' WHERE principal_id=@p", "UPDATE agent_actions SET state='confirmed' WHERE principal_id=@p",
            "A launch or a message Rhythm sent is not settled yet");
        await Refuses("UPDATE pickup_leads SET thread=NULL WHERE thread='thread-up-twin'", "UPDATE pickup_leads SET thread='thread-up-twin' WHERE title='DEMO twin lead'",
            "A running lead has no thread");
        // A worker sent its ticket (an execution receipt) that has not started it: no lead or worker may be mid-turn.
        await Refuses("UPDATE pickup_assignments SET execution='worker' WHERE item=@t", "UPDATE pickup_assignments SET execution=NULL WHERE item=@t",
            "A worker was sent its ticket and has not started it yet");
        // Settled, it applies.
        await Apply(source, [Migration106]);
        Assert.NotNull(await Scalar(source, "SELECT to_regclass('dispatch_leads')::text"));
        return true;
    });

    [PostgresFact] public async Task Upgrade_ControlRowWithoutConnection_IsDroppedWithItsNotice() => await With(async source =>
    {
        await new Principals(source).Install(TestSettings.Use(), default);
        await MemoryRows.Run(source, "UPDATE pickup_control SET project_rules='{\"up-demo\":{\"ship\":true}}'");
        var notices = new List<string>();
        await Apply(source, [Migration106], notices);
        Assert.True(notices.Contains("dispatch: no T3 connection is configured, so the settings row (mode off, 1 project rules) is not kept"), string.Join(" | ", notices));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM dispatch_settings"));
        return true;
    });

    [PostgresFact] public async Task Upgrade_LeadSlugOfTwoProjects_IsRefused_AndResolvedByItsTickets() => await With(async source =>
    {
        await new Principals(source).Install(TestSettings.Use(), default);
        // Two people's own projects of one slug, and none of the T3's subject (per-person scopes on).
        await Scoped.Mode(source, "on");
        var (alex, sam) = (await Scoped.Principal(source, "upgrade-alex", "harness", "alex"), await Scoped.Principal(source, "upgrade-sam", "harness", "sam"));
        var store = new MemoryStore(source);
        var mine = (await store.CreateWork(alex, new("DEMO: split the logs", Scope: "private", Project: "up-split"), "task", "ready", null, null, MemoryLogins.Mcp, default)).Write.Id;
        var theirs = (await store.CreateWork(sam, new("DEMO: stack the logs", Scope: "private", Project: "up-split"), "task", "ready", null, null, MemoryLogins.Mcp, default)).Write.Id;
        var a = (Guid)(await Scalar(source, "SELECT project_id FROM memories WHERE id=@t", ("t", mine)))!;
        var (c, lead) = (Guid.NewGuid(), Guid.NewGuid());
        await MemoryRows.Run(source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,managed_by,mode) VALUES(@c,'t3','runtime','household','DEMO T3','rhythm','operate');
            UPDATE pickup_control SET connection_id=@c,owner='native',mode='paused';
            INSERT INTO pickup_leads(id,project,connection_id,title,thread,generation,source,state) VALUES(@l,'up-split',@c,'DEMO lead','thread-up-split',2,'native','running');
            """, ("c", c), ("l", lead));
        Assert.NotEqual(a, await Scalar(source, "SELECT project_id FROM memories WHERE id=@t", ("t", theirs)));
        var e = await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration106]));
        Assert.Contains("names project slug up-split, which more than one project has: rename one before upgrading", e.MessageText);
        Assert.Null(await Scalar(source, "SELECT to_regclass('dispatch_leads')::text"));
        // Its tickets name one of the two: the lead is that project's.
        await MemoryRows.Run(source, """
            INSERT INTO pickup_assignments(id,item,grant_id,project,revision,lead_id,worker_request,connection_id,generation,source,state,outcome,ended_at)
              VALUES(gen_random_uuid(),@t,gen_random_uuid(),'up-split',1,@l,repeat('f',64),@c,2,'native','ended','done',now());
            """, ("t", mine), ("l", lead), ("c", c));
        await Apply(source, [Migration106]);
        Assert.Equal(a, await Scalar(source, "SELECT project_id FROM dispatch_leads WHERE id=@l", ("l", lead)));
        return true;
    });

    [PostgresFact] public async Task Upgrade_NoFunctionOrViewNamesAFoldedObject() => await With(async source =>
    {
        await Seed(source);
        await Apply(source, [Migration106]);
        const string folded = "(pickup_assignments|pickup_leads|pickup_receipts|pickup_route_|pickup_choice_waits|pickup_manual_owners|pickup_followups|pickup_waits"
            + "|pickup_control|pickup_events|agent_runs|pickup_current_|pickup_work_owners|pickup_owner_gaps|pickup_routable_leads|pickup_ineligible|pickup_candidates"
            + "|pickup_fenced|pickup_renew|pickup_request|pickup_lock_work_items|work_project_rule|work_issue_standing|work_set_rules)";
        Assert.Null(await Scalar(source, """
            SELECT string_agg(name,', ') FROM (
              SELECT p.proname::text AS name FROM pg_proc p WHERE p.pronamespace=current_schema()::regnamespace
                AND p.proname NOT IN ('dispatch_history_frozen','work_frozen','model_history_frozen','frozen_row_cleared','checked_tables')
                AND p.prosrc ~ @f
              UNION ALL SELECT v.viewname::text FROM pg_views v WHERE v.schemaname=current_schema() AND v.definition ~ @f) x
            """, ("f", folded)) as string);
        // No function keeps an old name either.
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM pg_proc WHERE pronamespace=current_schema()::regnamespace AND proname LIKE 'pickup%'"));
        return true;
    });

    [PostgresFact] public async Task Upgrade_PrincipalsRenamed_KeepTheirIds_AndAttributions() => await With(async source =>
    {
        var s = await Seed(source);
        var action = await Scalar(source, "SELECT id FROM agent_actions WHERE principal_id=@p", ("p", s.Pickup));
        await Apply(source, [Migration106]);
        Assert.Equal("dispatch", await Scalar(source, "SELECT name FROM principals WHERE id=@p", ("p", s.Pickup)));
        Assert.Equal("dispatch-operator", await Scalar(source, "SELECT name FROM principals WHERE id=@p", ("p", s.Operator)));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM principals WHERE name IN ('pickup','pickup-operator')"));
        Assert.Equal(s.Pickup, await Scalar(source, "SELECT principal_id FROM agent_actions WHERE id=@a", ("a", action)));
        // The engine names them as before, by their new names: the same logins.
        Assert.Equal(s.Pickup, await new Principals(source).System("dispatch", default));
        return true;
    });

    // F7: every table 106 freezes refuses a write, and every delete it used to let through still goes: a ticket, a project
    // and a T3 connection with rows in every frozen table, and a login named only in columns that clear. A login a hand
    // registration names stays refused, as before 106.
    [PostgresFact] public async Task Frozen_TablesRefuseWrites_AndLetEveryDeleteThrough() => await With(async source =>
    {
        var s = await Seed(source);
        var spare = Guid.NewGuid();
        await MemoryRows.Run(source, """
            INSERT INTO pickup_waits(item,grant_id,project,step,rule,reason) VALUES(@t,gen_random_uuid(),'up-demo','implementation','require:demo','DEMO wait');
            INSERT INTO pickup_route_requests(connection_id,generation,project,kind,reason) VALUES(@c,2,'up-demo','lead','DEMO request');
            -- A project with no memories of its own that a registration names.
            INSERT INTO memory_projects(id,subject_id,slug,name) VALUES(@spare,'household','up-spare','DEMO spare');
            INSERT INTO pickup_manual_owners(item,project,connection_id,thread,reference,registered_by) VALUES(@r,@spare,@c,'thread-up-spare','DEMO spare appointment',@reg);
            """, ("t", s.Review), ("c", s.Connection), ("spare", spare), ("r", s.Returned), ("reg", s.Registrar));
        await Apply(source, [Migration106]);
        var frozen = new[] { "pickup_assignments", "pickup_leads", "pickup_receipts", "pickup_route_requests", "pickup_route_decisions", "pickup_manual_owners",
            "pickup_followups", "pickup_waits" };
        foreach (var t in frozen)
        {
            Assert.True(await Count(source, $"SELECT count(*) FROM {t}") > 0, t);
            Assert.Equal("22023", await MemoryRows.Fails(source, $"INSERT INTO {t} SELECT * FROM {t} LIMIT 1"));
            Assert.Equal("22023", await MemoryRows.Fails(source, $"UPDATE {t} SET {(t == "pickup_route_requests" ? "reason='DEMO changed'" : t == "pickup_waits" ? "reason='DEMO changed'" : t == "pickup_route_decisions" ? "actor='DEMO changed'" : t == "pickup_manual_owners" ? "reference='DEMO changed'" : t == "pickup_followups" ? "source='import'" : t == "pickup_receipts" ? "summary='DEMO changed'" : t == "pickup_leads" ? "title='DEMO changed'" : "reason='DEMO changed'")}"));
        }
        // A login named only where its reference clears: deleted, the receipt kept without it.
        await MemoryRows.Run(source, "DELETE FROM principals WHERE id=@p", ("p", s.Acknowledger));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM pickup_receipts WHERE acknowledged_by IS NOT NULL"));
        // The login a hand registration names: refused, as before 106.
        Assert.Equal("23503", await MemoryRows.Fails(source, "DELETE FROM principals WHERE id=@p", ("p", s.Registrar)));
        // Into the trash and purged, as a person deletes a ticket for good.
        async Task Delete(params Guid[] tickets)
        {
            foreach (var t in tickets) await MemoryRows.Trash(source, s.House, t);
            await MemoryRows.Run(source, "UPDATE memory_trash SET trashed_at=now()-interval '15 days',purge_after=now()-interval '1 day' WHERE memory_id=ANY(@t)", ("t", tickets));
            Assert.Equal(tickets.Length, (await MemoryTrash.Purge(source, default)).Purged);
        }
        // A ticket every frozen table names (but the registrations'): deleted with its rows.
        Assert.True(await Count(source, "SELECT count(*) FROM pickup_assignments WHERE item=@t", ("t", s.Review)) > 0);
        await Delete(s.Review);
        foreach (var (t, col) in new[] { ("pickup_assignments", "item"), ("pickup_waits", "item") })
            Assert.Equal(0L, await Count(source, $"SELECT count(*) FROM {t} WHERE {col}=@t", ("t", s.Review)));
        // A receipt names the ticket by id only (no key, as before 106): kept, its assignment's reference cleared.
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM pickup_receipts WHERE item=@t AND assignment IS NOT NULL", ("t", s.Review)));
        // Tickets with a follow-up and hand registrations: deleted, their rows with them.
        await Delete(s.Launched, s.Manual, s.ManualNone);
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM pickup_followups WHERE item=@t", ("t", s.Launched)));
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM pickup_manual_owners"));
        // The project a registration names: deleted, the registration with it.
        await MemoryRows.Run(source, "DELETE FROM memory_projects WHERE id=@p", ("p", spare));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM pickup_manual_owners"));
        // The registrar is named nowhere now: deleted.
        await MemoryRows.Run(source, "DELETE FROM principals WHERE id=@p", ("p", s.Registrar));
        // The T3 connection (its threads first): deleted, the history naming it cleared or gone with it.
        await MemoryRows.Run(source, "DELETE FROM agent_actions WHERE connection_id=@c; DELETE FROM agent_threads WHERE connection_id=@c", ("c", s.Connection));
        await MemoryRows.Run(source, "DELETE FROM connector_connections WHERE id=@c", ("c", s.Connection));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM pickup_leads WHERE connection_id IS NOT NULL"));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM pickup_route_decisions"));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM dispatch_settings"));
        return true;
    });

    // ---- the review's cases: hand-registered leads' outcomes, a lead not carried, what a lead already knew ----

    // A ticket a person registered a lead for by hand (098), its approval in force, and an outcome receipt carried from
    // 098 with no grant; with or without a closed lead of the same thread.
    static async Task<(Guid Item, Guid Connection)> HandRegistered(NpgsqlDataSource source, bool closedLeadOnSameThread)
    {
        await new Principals(source).Install(TestSettings.Use(), default);
        var house = await Scoped.Principal(source, "upgrade-house", "harness");
        var registrar = await Scoped.Principal(source, "upgrade-registrar", "harness");
        var item = (await new MemoryStore(source).CreateWork(house, new("DEMO: mend the roof", Project: "up-demo"), "task", "active", null, null, MemoryLogins.Mcp, default)).Write.Id;
        var c = Guid.NewGuid();
        await MemoryRows.Run(source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,managed_by,mode,account,settings)
              VALUES(@c,'t3','runtime','household','DEMO T3','rhythm','operate','env-demo-up','{"projects":{"proj-up":{"collection":"up-demo"}}}');
            UPDATE pickup_control SET connection_id=@c,owner='native',mode='paused',supervisors=ARRAY['thread-up-orch'];
            INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_at)
              SELECT m.id,m.project_id,gen_random_uuid(),'board',m.revision,now()-interval '1 day' FROM memories m WHERE m.id=@i;
            INSERT INTO pickup_manual_owners(item,project,connection_id,thread,reference,registered_by)
              SELECT m.id,m.project_id,@c,'thread-up-hand','DEMO appointment',@reg FROM memories m WHERE m.id=@i;
            INSERT INTO work_receipts(report,ticket,kind,outcome,detail,revision,grant_id,lead_connection,lead_thread,principal_id,channel,source)
              SELECT gen_random_uuid(),m.id,'receipt','DEMO checked it','{"kind":"team","owner":"lead","action":"DEMO","trigger":"DEMO","checkAt":"2030-01-01T00:00:00Z"}',
                m.revision,NULL,@c,'thread-up-hand',@h,'mcp','carried' FROM memories m WHERE m.id=@i;
            """, ("c", c), ("i", item), ("reg", registrar), ("h", house));
        if (closedLeadOnSameThread)
            await MemoryRows.Run(source, """
                INSERT INTO pickup_leads(id,project,connection_id,title,thread,generation,source,state,closed_at)
                  VALUES(gen_random_uuid(),'up-demo',@c,'DEMO old lead','thread-up-hand',1,'native','closed',now()-interval '1 day');
                """, ("c", c));
        return (item, c);
    }

    static Task<object?> OldOutcome(NpgsqlDataSource s, Guid item) => MemoryRows.Scalar(s, "SELECT outcome FROM pickup_current_outcomes WHERE item=@i", ("i", item));
    static Task<object?> NewOutcome(NpgsqlDataSource s, Guid item) => MemoryRows.Scalar(s, "SELECT outcome FROM work_current_outcomes WHERE item=@i", ("i", item));

    [PostgresFact] public async Task Upgrade_HandRegisteredLead_KeepsItsCarriedOutcome_WithOrWithoutAClosedLeadOfItsThread()
    {
        foreach (var closed in new[] { false, true })
            await With(async source =>
            {
                var (item, _) = await HandRegistered(source, closed);
                var before = await OldOutcome(source, item);
                Assert.NotNull(before);
                await Apply(source, [Migration106]);
                Assert.Equal(before, await NewOutcome(source, item));
                return true;
            });
    }

    // A person released the assignment, then registered a lead by hand, whose report carries the approval's grant: the
    // approval is not withdrawn but handed to that lead, and the outcome stays.
    [PostgresFact] public async Task Upgrade_ReleasedThenHandRegistered_KeepsItsApprovalAndOutcome() => await With(async source =>
    {
        var (item, c) = await HandRegistered(source, false);
        await MemoryRows.Run(source, """
            UPDATE work_receipts SET grant_id=(SELECT grant_id FROM work_approvals WHERE ticket=@i),source='agent' WHERE ticket=@i;
            INSERT INTO pickup_leads(id,project,connection_id,title,thread,generation,source,state) VALUES(gen_random_uuid(),'up-demo',@c,'DEMO lead','thread-up-lead',1,'native','running');
            INSERT INTO pickup_assignments(id,item,grant_id,project,revision,lead_id,worker_request,connection_id,generation,source,state,outcome,ended_at)
              SELECT gen_random_uuid(),a.ticket,a.grant_id,'up-demo',1,(SELECT id FROM pickup_leads LIMIT 1),repeat('e',64),@c,1,'native','ended','released',now()
              FROM work_approvals a WHERE a.ticket=@i;
            """, ("i", item), ("c", c));
        var before = await OldOutcome(source, item);
        var grant = await Scalar(source, "SELECT grant_id FROM work_approvals WHERE ticket=@i", ("i", item));
        Assert.NotNull(before);
        await Apply(source, [Migration106]);
        Assert.Equal(before, await NewOutcome(source, item));
        Assert.Equal(grant, await Scalar(source, "SELECT work_current_grant(@i)", ("i", item)));
        Assert.Equal("thread-up-hand", await Scalar(source, "SELECT l.thread FROM work_approvals a JOIN dispatch_leads l ON l.id=a.lead WHERE a.ticket=@i AND a.withdrawn_at IS NULL", ("i", item)));
        return true;
    });

    // The outcome check refuses, changing nothing and naming the ticket, when an outcome would be lost: here a receipt its
    // lead wrote under its assignment with no grant (105 matched it by the assignment; 106 matches by the grant).
    [PostgresFact] public async Task Upgrade_RefusesWhenAnOutcomeWouldBeLost() => await With(async source =>
    {
        var (item, c, house) = await Bare(source);
        var lead = Guid.NewGuid();
        await MemoryRows.Run(source, """
            INSERT INTO pickup_leads(id,project,connection_id,title,thread,generation,source,state) VALUES(@l,'up-demo',@c,'DEMO lead','thread-up-lead',1,'native','running');
            INSERT INTO pickup_assignments(id,item,grant_id,project,revision,lead_id,worker_request,connection_id,worker_thread,generation,source,state,execution)
              SELECT gen_random_uuid(),a.ticket,a.grant_id,'up-demo',1,@l,repeat('e',64),@c,'thread-up-worker',1,'native','bound','worker' FROM work_approvals a WHERE a.ticket=@i;
            INSERT INTO work_receipts(report,ticket,kind,outcome,detail,revision,grant_id,assignment,lead_connection,lead_thread,principal_id,channel,source)
              SELECT gen_random_uuid(),m.id,'receipt','DEMO checked it','{"kind":"team","owner":"lead","action":"DEMO","trigger":"DEMO","checkAt":"2030-01-01T00:00:00Z"}',
                m.revision,NULL,(SELECT id FROM pickup_assignments WHERE item=m.id),@c,'thread-up-lead',@h,'mcp','agent' FROM memories m WHERE m.id=@i;
            """, ("c", c), ("i", item), ("l", lead), ("h", house));
        Assert.NotNull(await OldOutcome(source, item));
        var e = await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration106]));
        Assert.Contains($"Outcome carry-over differs on 1 accepted tickets ({item:D})", e.MessageText);
        Assert.Null(await Scalar(source, "SELECT to_regclass('dispatch_leads')::text"));
        return true;
    });

    // A started ticket whose assignment's lead was not carried (it had no T3): its approval keeps when it was handed, so it
    // is a gap the orchestrator is told of; the notice counts the lead.
    [PostgresFact] public async Task Upgrade_StartedTicketOfALeadNotCarried_IsAGap() => await With(async source =>
    {
        await new Principals(source).Install(TestSettings.Use(), default);
        var house = await Scoped.Principal(source, "upgrade-house", "harness");
        var item = (await new MemoryStore(source).CreateWork(house, new("DEMO: tile the floor", Project: "up-demo"), "task", "review", null, null, MemoryLogins.Mcp, default)).Write.Id;
        var (c, l) = (Guid.NewGuid(), Guid.NewGuid());
        await MemoryRows.Run(source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,managed_by,mode,account,settings)
              VALUES(@c,'t3','runtime','household','DEMO T3','rhythm','operate','env-demo-up','{"projects":{"proj-up":{"collection":"up-demo"}}}');
            UPDATE pickup_control SET connection_id=@c,owner='native',mode='paused',supervisors=ARRAY['thread-up-orch'];
            INSERT INTO pickup_leads(id,project,connection_id,title,thread,generation,source,state) VALUES(@l,'up-demo',NULL,'DEMO lead','thread-up-lead',1,'native','running');
            INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_at)
              SELECT m.id,m.project_id,gen_random_uuid(),'board',m.revision,now()-interval '1 day' FROM memories m WHERE m.id=@i;
            INSERT INTO pickup_assignments(id,item,grant_id,project,revision,lead_id,worker_request,connection_id,worker_thread,generation,source,state,execution)
              SELECT gen_random_uuid(),a.ticket,a.grant_id,'up-demo',1,@l,repeat('e',64),@c,'thread-up-worker',1,'native','bound','worker' FROM work_approvals a WHERE a.ticket=@i;
            """, ("c", c), ("i", item), ("l", l));
        var notices = new List<string>();
        await Apply(source, [Migration106], notices);
        Assert.Contains(notices, n => n.StartsWith("dispatch: 0 leads carried (0 open), 0 hand-registered leads, 0 leads with no project and 1 with no T3 connection", StringComparison.Ordinal));
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM dispatch_owner_gaps WHERE item=@i", ("i", item)));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM dispatch_candidates(@c) WHERE ticket=@i", ("c", c), ("i", item)));
        return true;
    });

    // A lead told of an unstarted ticket before 106 (its arrival told, so not carried as a notice): a withdrawal after the
    // upgrade still tells it.
    [PostgresFact] public async Task Upgrade_KeepsWhatALeadWasTold_SoAWithdrawalAfterItReachesTheLead() => await With(async source =>
    {
        var s = await Seed(source);
        // The returned ticket (its assignment ended, nothing started) went back to its lead, which was told of it before the
        // upgrade: its arrival receipt is told, so it is no notice to carry.
        await MemoryRows.Run(source, """
            INSERT INTO pickup_receipts(assignment,item,grant_id,kind,revision,source,key,woken_at)
              SELECT a.id,a.item,a.grant_id,'arrival',1,'observed','demo-told-arrival-'||a.id,now()-interval '1 hour' FROM pickup_assignments a WHERE a.item=@t;
            """, ("t", s.Returned));
        await Apply(source, [Migration106]);
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM dispatch_log WHERE key LIKE 'known:%' AND ticket=@t", ("t", s.Returned)));
        await MemoryRows.Run(source, "UPDATE work_approvals SET withdrawn_at=now(),withdrawn_how='board' WHERE ticket=@t AND withdrawn_at IS NULL", ("t", s.Returned));
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='withdrawn' AND ticket=@t AND lead=@l",
            ("t", s.Returned), ("l", s.Lead)));
        return true;
    });

    // ---- the second review: decisions never delivered, outcomes 105 matched by an ended assignment or a withdrawn grant ----

    // Decisions refused (their result an error) or whose assignments all ended, with a thread to tell and never told, are
    // history: 106 applies and carries them, as an upgrade of a database with that history needs.
    [PostgresFact] public async Task Upgrade_RefusedOrEndedDecisionsNeverDelivered_AreHistory() => await With(async source =>
    {
        var s = await Seed(source);
        await MemoryRows.Run(source, """
            UPDATE pickup_route_decisions SET notify_thread='thread-up-orch',wake=gen_random_uuid(),notified=false,
              result='{"error":"One or more assignments already has an owner or is outside this queue."}' WHERE decision->>'op'='nonsense';
            UPDATE pickup_route_decisions SET notify_thread='thread-up-lead',notified=false,
              result=jsonb_build_object('assignments',jsonb_build_array((SELECT id::text FROM pickup_assignments WHERE item=@d)))
            WHERE decision->>'op'='route';
            """, ("d", s.Done));
        await Apply(source, [Migration106]);
        Assert.Equal(2L, await Count(source, "SELECT count(*) FROM dispatch_log WHERE kind='decision' AND carried"));
        return true;
    });

    // A lead a person registered by hand reported under the approval then in force, which was withdrawn since: 105 still
    // shows that outcome (it matched by "no assignment"); 106 gives the ticket the owner's approval and the receipt its grant.
    [PostgresFact] public async Task Upgrade_HandRegistered_ReportUnderAnApprovalWithdrawnSince_KeepsItsOutcome() => await With(async source =>
    {
        var (item, _) = await HandRegistered(source, false);
        await MemoryRows.Run(source, """
            UPDATE work_receipts SET grant_id=(SELECT grant_id FROM work_approvals WHERE ticket=@i),source='agent' WHERE ticket=@i;
            UPDATE work_approvals SET withdrawn_at=now(),withdrawn_how='board' WHERE ticket=@i;
            """, ("i", item));
        var before = await OldOutcome(source, item);
        Assert.NotNull(before);
        var notices = new List<string>();
        await Apply(source, [Migration106], notices);
        Assert.Contains("dispatch: 1 outcome receipt(s) of hand-registered leads take their open ticket's grant", notices);
        Assert.Equal(before, await NewOutcome(source, item));
        Assert.Equal("owner", await Scalar(source, "SELECT source FROM work_approvals WHERE ticket=@i AND withdrawn_at IS NULL", ("i", item)));
        return true;
    });

    // A lead whose worker's assignment ended returned went on and reported again under the same grant: 105 shows the older
    // receipt (it matched the returned assignment's), 106 the newer one. Allowed: the same lead, the same grant, a later report.
    [PostgresFact] public async Task Upgrade_ReturnedAssignment_TheLeadsLaterReportIsItsOutcome() => await With(async source =>
    {
        var (item, c, house) = await Bare(source);
        var lead = Guid.NewGuid();
        await MemoryRows.Run(source, """
            INSERT INTO pickup_leads(id,project,connection_id,title,thread,generation,source,state) VALUES(@l,'up-demo',@c,'DEMO lead','thread-up-lead',1,'native','running');
            INSERT INTO pickup_assignments(id,item,grant_id,project,revision,lead_id,worker_request,connection_id,worker_thread,generation,source,state,execution,outcome,ended_at)
              SELECT gen_random_uuid(),a.ticket,a.grant_id,'up-demo',1,@l,repeat('e',64),@c,'thread-up-worker',1,'native','ended','worker','returned',now()-interval '2 hours'
              FROM work_approvals a WHERE a.ticket=@i;
            INSERT INTO work_receipts(report,ticket,kind,outcome,detail,revision,grant_id,assignment,lead_connection,lead_thread,principal_id,channel,source)
              SELECT gen_random_uuid(),m.id,'receipt','DEMO first','{"kind":"team","owner":"lead","action":"DEMO","trigger":"DEMO","checkAt":"2030-01-01T00:00:00Z"}',
                m.revision,a.grant_id,(SELECT id FROM pickup_assignments WHERE item=m.id),@c,'thread-up-lead',@h,'mcp','agent'
              FROM memories m JOIN work_approvals a ON a.ticket=m.id WHERE m.id=@i;
            INSERT INTO work_receipts(report,ticket,kind,outcome,detail,revision,grant_id,assignment,lead_connection,lead_thread,principal_id,channel,source)
              SELECT gen_random_uuid(),m.id,'receipt','DEMO later','{"kind":"team","owner":"lead","action":"DEMO again","trigger":"DEMO","checkAt":"2030-01-01T00:00:00Z"}',
                m.revision,a.grant_id,NULL,@c,'thread-up-lead',@h,'mcp','agent'
              FROM memories m JOIN work_approvals a ON a.ticket=m.id WHERE m.id=@i;
            """, ("c", c), ("i", item), ("l", lead), ("h", house));
        var before = await OldOutcome(source, item);
        var later = await Scalar(source, "SELECT id FROM work_receipts WHERE ticket=@i AND outcome='DEMO later'", ("i", item));
        Assert.NotNull(before);
        Assert.NotEqual(later, before);
        await Apply(source, [Migration106]);
        Assert.Equal(later, await NewOutcome(source, item));
        return true;
    });

    // A hand registration whose T3 connection was deleted since: not carried, said in a notice, and the upgrade goes on.
    [PostgresFact] public async Task Upgrade_HandRegistrationOfADeletedConnection_IsSkippedWithANotice() => await With(async source =>
    {
        var (item, _, _) = await Bare(source);
        var registrar = await Scoped.Principal(source, "upgrade-registrar", "harness");
        await MemoryRows.Run(source, """
            INSERT INTO pickup_manual_owners(item,project,connection_id,thread,reference,registered_by)
              SELECT m.id,m.project_id,gen_random_uuid(),'thread-up-hand','DEMO appointment',@reg FROM memories m WHERE m.id=@i;
            """, ("i", item), ("reg", registrar));
        var notices = new List<string>();
        await Apply(source, [Migration106], notices);
        Assert.Contains("dispatch: 1 hand-registered lead(s) of a T3 connection deleted since are not carried (kept in pickup_manual_owners)", notices);
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM dispatch_leads WHERE source='owner'"));
        return true;
    });

    // The migrate command says a migration's own refusal in its words; any other database error keeps its text hidden.
    [PostgresFact] public async Task Migrate_SaysAMigrationsOwnRefusal_AndHidesAnyOtherDatabaseError() => await With(async source =>
    {
        await Seed(source);
        await MemoryRows.Run(source, "UPDATE pickup_control SET mode='on'");
        var refused = await Assert.ThrowsAsync<MigrationRefused>(() => Engine.ApplyMigrations(new Database(source), null, _ => { }, default));
        Assert.StartsWith("Pause dispatch before upgrading", refused.Message);
        Assert.Equal("A migration refused, and nothing was changed: " + refused.Message, Engine.Failure(refused));
        var other = new PostgresException("DEMO value naming a person's data", "ERROR", "ERROR", "23505");
        Assert.DoesNotContain("DEMO value", Engine.Failure(other));
        Assert.Contains("SQLSTATE 23505", Engine.Failure(other));
        return true;
    });

    // A ticket and an approval on a paused 105 install with one T3 (for the cases above that need nothing else).
    static async Task<(Guid Item, Guid Connection, Guid House)> Bare(NpgsqlDataSource source)
    {
        await new Principals(source).Install(TestSettings.Use(), default);
        var house = await Scoped.Principal(source, "upgrade-house", "harness");
        var item = (await new MemoryStore(source).CreateWork(house, new("DEMO: mend the roof", Project: "up-demo"), "task", "active", null, null, MemoryLogins.Mcp, default)).Write.Id;
        var c = Guid.NewGuid();
        await MemoryRows.Run(source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,managed_by,mode,account,settings)
              VALUES(@c,'t3','runtime','household','DEMO T3','rhythm','operate','env-demo-up','{"projects":{"proj-up":{"collection":"up-demo"}}}');
            UPDATE pickup_control SET connection_id=@c,owner='native',mode='paused',supervisors=ARRAY['thread-up-orch'];
            INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_at)
              SELECT m.id,m.project_id,gen_random_uuid(),'board',m.revision,now()-interval '1 day' FROM memories m WHERE m.id=@i;
            """, ("c", c), ("i", item));
        return (item, c, house);
    }

    // A hand registration on a finished ticket is history: it makes no lead and no upgrade notice; one on an open ticket
    // still makes its lead.
    [PostgresFact] public async Task Upgrade_HandRegistrationOnAFinishedTicket_MakesNoLead() => await With(async source =>
    {
        var (open, c, house) = await Bare(source);
        var store = new MemoryStore(source);
        var done = (await store.CreateWork(house, new("DEMO: sweep the yard", Project: "up-demo"), "task", "active", null, null, MemoryLogins.Mcp, default)).Write.Id;
        await store.UpdateWork(house, done, null, "done", null, false, "DEMO: swept.", null, MemoryLogins.Mcp, default);
        var registrar = await Scoped.Principal(source, "upgrade-registrar", "harness");
        await MemoryRows.Run(source, """
            INSERT INTO pickup_manual_owners(item,project,connection_id,thread,reference,registered_by)
              SELECT m.id,m.project_id,@c,CASE WHEN m.id=@d THEN 'thread-up-finished' ELSE 'thread-up-open' END,'DEMO appointment',@reg
              FROM memories m WHERE m.id IN (@o,@d);
            """, ("c", c), ("o", open), ("d", done), ("reg", registrar));
        await Apply(source, [Migration106]);
        Assert.Equal("thread-up-open", await Scalar(source, "SELECT string_agg(thread,',') FROM dispatch_leads WHERE source='owner'"));
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='upgrade' AND to_role='lead'"));
        return true;
    });
}
