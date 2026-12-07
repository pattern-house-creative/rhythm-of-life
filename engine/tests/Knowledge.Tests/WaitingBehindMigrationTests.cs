using Npgsql;

namespace Knowledge.Tests;

// Migration 121 (approved tickets that wait go to their prerequisites' lead: dispatch_mark_waiting) on a database as the
// migrations before it leave it, with live-shaped rows: a T3 dispatching a project, its running lead holding a ticket not
// started that waits on an open one and a ticket that waits on nothing, and an approved ticket with no lead that waits.
// It adds the function and changes no row, says what it found, keeps the search path pinned and no public execution; the
// function marks only the handed ticket not started that waits, once, for the engine's own login alone; the migration
// refuses in its own words, changing nothing, before 106 and when run a second time. Every project, ticket and login is
// made up.
public sealed class WaitingBehindMigrationTests
{
    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
    static (string Version, string Sql) Migration121 => Database.Migrations().Single(m => m.Version.EndsWith("_waiting_behind.sql", StringComparison.Ordinal));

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
        (await Assert.ThrowsAsync<PostgresException>(() => Apply(s, [Migration121]))).MessageText;

    // dispatch_mark_waiting as the catalog keeps it: definer|pinned|public may run it; '-' when it does not exist.
    static async Task<string> Shape(NpgsqlDataSource s) => (string)(await MemoryRows.Scalar(s, """
        SELECT coalesce((SELECT p.prosecdef::text||'|'||coalesce(p.proconfig::text ~ 'search_path=pg_catalog',false)::text||'|'
            ||has_function_privilege('public',p.oid,'EXECUTE')::text
          FROM pg_proc p WHERE p.oid=to_regprocedure('dispatch_mark_waiting(uuid,uuid)')),'-')
        """))!;

    // The rows the migration must leave as they were, as one text to compare.
    static async Task<string> Rows(NpgsqlDataSource s) => (string)(await MemoryRows.Scalar(s, """
        SELECT coalesce((SELECT string_agg(ticket::text||':'||coalesce(lead::text,'-')||':'||coalesce(blocked_at::text,'-'),',' ORDER BY ticket) FROM work_approvals),'')||' '
          ||coalesce((SELECT string_agg(id::text||':'||state,',' ORDER BY id) FROM dispatch_leads),'')||' '
          ||coalesce((SELECT string_agg(memory_id::text||':'||state,',' ORDER BY memory_id) FROM memory_work),'')||' '
          ||(SELECT count(*) FROM dispatch_log)::text
        """))!;

    [PostgresFact] public async Task Migration121_AddsTheMark_ChangesNoRow_SaysWhatItFound_MarksOnlyWhatWaits_AndRefusesASecondRun() => await At("121", async source =>
    {
        var config = TestSettings.Use();
        await new Principals(source).Install(config, default);
        var house = await Scoped.Principal(source, "waiting-behind-house", "harness");
        var engine = await new Principals(source).System("dispatch", default);
        var store = new MemoryStore(source);
        async Task<Guid> Ticket(string words) =>
            (await store.CreateWork(house, new(words, [], Project: "demo-app"), "task", "ready", null, null, MemoryLogins.Mcp, default)).Write.Id;
        var prerequisite = await Ticket("DEMO: Dig the pond.");
        var waits = await Ticket("DEMO: Stock the pond.");
        var free = await Ticket("DEMO: Edge the lawn.");
        var unhanded = await Ticket("DEMO: Plant the pond's edge.");
        foreach (var item in new[] { waits, unhanded })
            await store.Link(house, item, prerequisite, MemoryWork.DependsOn, null, MemoryLogins.Mcp, default, work: true);
        var project = (Guid)(await MemoryRows.Scalar(source, "SELECT project_id FROM memories WHERE id=@i", ("i", waits)))!;
        var (connection, lead) = (Guid.NewGuid(), Guid.NewGuid());
        await MemoryRows.Run(source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,account,credential_ref,managed_by,mode,health_state,settings,projects)
              VALUES(@c,'t3','runtime','household','DEMO T3','env-demo','connection:'||@c::text,'rhythm','operate','ok',
                '{"address":"https://t3.example.invalid/mcp","access":"operate","signIn":1,"projects":{"proj-demo":{"collection":"demo-app"}}}','{demo-app}');
            INSERT INTO dispatch_settings(connection_id,mode,orchestrator) VALUES(@c,'on','thread-demo-orchestrator');
            INSERT INTO dispatch_leads(id,connection_id,project_id,title,thread,state,source) VALUES(@l,@c,@p,'DEMO lead','thread-demo-lead','running','owner');
            INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_at,lead,handed_at)
              SELECT id,@p,gen_random_uuid(),'owner',revision,now(),CASE WHEN id=@u THEN NULL ELSE @l END,CASE WHEN id=@u THEN NULL ELSE now() END
              FROM memories WHERE id IN (@pre,@w,@f,@u);
            """, ("c", connection), ("p", project), ("l", lead), ("pre", prerequisite), ("w", waits), ("f", free), ("u", unhanded));
        Assert.Equal("-", await Shape(source));
        var rows = await Rows(source);

        var notices = new List<string>();
        await Apply(source, [Migration121], notices);
        Assert.Equal("true|true|false", await Shape(source));
        Assert.Equal(["waiting behind: 1 handed ticket(s) not started wait on other work (the next pass marks each); 1 approved ticket(s) with no lead wait on other work"],
            notices.Where(n => n.StartsWith("waiting behind:", StringComparison.Ordinal)).ToArray());
        Assert.Equal(rows, await Rows(source));

        // The engine's login marks the handed ticket not started that waits, once; nothing else.
        Assert.Equal(1, Convert.ToInt32(await MemoryRows.Scalar(source, "SELECT dispatch_mark_waiting(@p,@c)", ("p", engine), ("c", connection))));
        Assert.Equal(waits.ToString("D"), (string?)await MemoryRows.Scalar(source,
            "SELECT string_agg(ticket::text,',') FROM work_approvals WHERE blocked_at IS NOT NULL"));
        Assert.Equal(0, Convert.ToInt32(await MemoryRows.Scalar(source, "SELECT dispatch_mark_waiting(@p,@c)", ("p", engine), ("c", connection))));
        // Another login may not.
        Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() =>
            MemoryRows.Scalar(source, "SELECT dispatch_mark_waiting(@p,@c)", ("p", house), ("c", connection)))).SqlState);

        // A second run is refused in its own words and changes nothing.
        var after = await Rows(source);
        Assert.Equal("dispatch_mark_waiting exists already: migration 121 has run, tell the maintainers", await Refused(source));
        Assert.Equal("true|true|false", await Shape(source));
        Assert.Equal(after, await Rows(source));
    });

    [PostgresFact] public async Task Migration121_RefusesBefore106_ChangingNothing() => await At("106", async source =>
    {
        Assert.Equal("Migration 121 follows 106 (dispatch_follow and an approval's blocked_at): upgrade to it first", await Refused(source));
        Assert.Equal("-", await Shape(source));
    });
}
