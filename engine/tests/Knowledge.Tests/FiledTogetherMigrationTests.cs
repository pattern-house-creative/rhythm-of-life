using Npgsql;

namespace Knowledge.Tests;

// Migration 119 (agent-filed bugs go to the project's lead together) on a database as the migrations before it leave it,
// with live-shaped rows: a T3 that dispatches a project that ships on its own, its running lead holding one agent-filed
// bug, two more agent-filed bugs approved on their own and waiting, and a person's approved ticket waiting. Before it only
// the person's ticket is a candidate; after it both waiting bugs are too, no row changed, dispatch_candidates keeps its
// search path pinned and no public execution, its NOTICE counts what waits, and it refuses in its own words, changing
// nothing, before 117 and when run a second time. Every project, ticket and login is made up.
public sealed class FiledTogetherMigrationTests
{
    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
    static (string Version, string Sql) Migration119 => Database.Migrations().Single(m => m.Version.EndsWith("_filed_together.sql", StringComparison.Ordinal));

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

    // A database of its own at `before`, dropped afterwards.
    static async Task At(string before, Func<NpgsqlDataSource, Task> test)
    {
        var name = "rhythm_test_" + Guid.NewGuid().ToString("N")[..12];
        var source = await MemoryRows.NewDatabase(name);
        try
        {
            await Apply(source, Before(before));
            await test(source);
        }
        finally { await MemoryRows.DropDatabase(source, name); }
    }

    static async Task<string> Refused(NpgsqlDataSource s) =>
        (await Assert.ThrowsAsync<PostgresException>(() => Apply(s, [Migration119]))).MessageText;

    // dispatch_candidates as the catalog keeps it: definer|pinned|public may run it|its body has 117's one-at-a-time clause.
    static async Task<string> Shape(NpgsqlDataSource s) => (string)(await MemoryRows.Scalar(s, """
        SELECT coalesce((SELECT p.prosecdef::text||'|'||coalesce(p.proconfig::text ~ 'search_path',false)::text||'|'
            ||has_function_privilege('public',p.oid,'EXECUTE')::text||'|'||(p.prosrc ~ 'b\.source=''filed''')::text
          FROM pg_proc p WHERE p.oid=to_regprocedure('dispatch_candidates(uuid)')),'-')
        """))!;

    // The rows the migration must leave as they were, as one text to compare.
    static async Task<string> Rows(NpgsqlDataSource s) => (string)(await MemoryRows.Scalar(s, """
        SELECT coalesce((SELECT string_agg(ticket::text||':'||source||':'||coalesce(lead::text,'-')||':'||(withdrawn_at IS NULL)::text,',' ORDER BY ticket) FROM work_approvals),'')||' '
          ||coalesce((SELECT string_agg(id::text||':'||state,',' ORDER BY id) FROM dispatch_leads),'')||' '
          ||coalesce((SELECT string_agg(memory_id::text||':'||state,',' ORDER BY memory_id) FROM memory_work),'')||' '
          ||(SELECT count(*) FROM dispatch_log)::text
        """))!;

    [PostgresFact] public async Task Migration119_EveryWaitingFiledBugIsACandidate_ChangesNoRow_SaysWhatItFound_AndRefusesASecondRun() => await At("119", async source =>
    {
        var config = TestSettings.Use();
        await new Principals(source).Install(config, default);
        var house = await Scoped.Principal(source, "filed-together-house", "harness");
        var app = (await new Principals(source).SyncApp(Principals.NewToken(), default))!.Value;
        var store = new MemoryStore(source);
        async Task<Guid> Ticket(string words, string type) =>
            (await store.CreateWork(house, new(words, [], Project: "demo-app"), type, "ready", null, null, MemoryLogins.Mcp, default)).Write.Id;
        var held = await Ticket("DEMO: The gate latch sticks; seen at 07:00.", "bug");
        var first = await Ticket("DEMO: The pond pump trips its fuse.", "bug");
        var second = await Ticket("DEMO: The shed light flickers when the heater runs.", "bug");
        var persons = await Ticket("DEMO: Paint the fence.", "task");
        var project = (Guid)(await MemoryRows.Scalar(source, "SELECT project_id FROM memories WHERE id=@i", ("i", held)))!;
        var (connection, lead) = (Guid.NewGuid(), Guid.NewGuid());
        await MemoryRows.Run(source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,account,credential_ref,managed_by,mode,health_state,settings,projects)
              VALUES(@c,'t3','runtime','household','DEMO T3','env-demo','connection:'||@c::text,'rhythm','operate','ok',
                '{"address":"https://t3.example.invalid/mcp","access":"operate","signIn":1,"projects":{"proj-demo":{"collection":"demo-app"}}}','{demo-app}');
            INSERT INTO dispatch_settings(connection_id,mode,orchestrator,project_rules) VALUES(@c,'on','thread-demo-orchestrator',
              jsonb_build_object(@p::text,jsonb_build_object('ship',true)));
            INSERT INTO dispatch_leads(id,connection_id,project_id,title,thread,state,source) VALUES(@l,@c,@p,'DEMO lead','thread-demo-lead','running','owner');
            INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,restore,given_at,lead,handed_at)
              SELECT id,@p,gen_random_uuid(),'filed',revision,jsonb_build_object('state','backlog','assignee',NULL,'revision',revision),
                now()-interval '3 minutes'+(CASE id WHEN @h THEN 0 WHEN @f1 THEN 1 ELSE 2 END)*interval '1 second',
                CASE WHEN id=@h THEN @l END,CASE WHEN id=@h THEN now() END
              FROM memories WHERE id IN (@h,@f1,@f2);
            INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_by)
              SELECT @t,@p,gen_random_uuid(),'board',revision,@app FROM memories WHERE id=@t;
            """, ("c", connection), ("p", project), ("l", lead), ("h", held), ("f1", first), ("f2", second), ("t", persons), ("app", app));
        async Task<string?> Candidates() => (string?)await MemoryRows.Scalar(source, "SELECT string_agg(ticket::text,',') FROM dispatch_candidates(@c)", ("c", connection));
        // Before: one at a time, so the two waiting bugs are no candidates while the lead holds the first.
        Assert.Equal(persons.ToString("D"), await Candidates());
        Assert.Equal("false|true|false|true", await Shape(source));
        var rows = await Rows(source);

        var notices = new List<string>();
        await Apply(source, [Migration119], notices);
        // After: every waiting bug is a candidate at once, oldest first, beside the person's ticket; the held one stays its
        // lead's.
        Assert.Equal($"{first:D},{second:D},{persons:D}", await Candidates());
        Assert.Equal("false|true|false|false", await Shape(source));
        Assert.Equal(["filed together: 2 agent-filed bug(s) approved on their own wait for a lead in 1 project(s); each eligible one is a candidate now, all at once"],
            notices.Where(n => n.StartsWith("filed together:", StringComparison.Ordinal)).ToArray());
        Assert.Equal(rows, await Rows(source));
        // A second run is refused in its own words and changes nothing.
        Assert.Equal("dispatch_candidates hands agent-filed bugs together already: migration 119 has run, tell the maintainers", await Refused(source));
        Assert.Equal("false|true|false|false", await Shape(source));
        Assert.Equal(rows, await Rows(source));
    });

    [PostgresFact] public async Task Migration119_RefusesBefore117_ChangingNothing() => await At("117", async source =>
    {
        var before = await Shape(source);
        Assert.Equal("Migration 119 follows 117 (agents filing the work they find): upgrade to it first", await Refused(source));
        Assert.Equal(before, await Shape(source));
        Assert.Equal("false|true|false|false", before);
    });
}
