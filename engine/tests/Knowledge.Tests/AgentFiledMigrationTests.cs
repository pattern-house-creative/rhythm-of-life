using Npgsql;

namespace Knowledge.Tests;

// Migration 117 (agents file the work they find) on a database as the migrations before it leave it: the dispatch log's
// event check keeps every name it took and gains file, the approvals' source check gains filed, its NOTICE says what it
// found, an approval in force and its candidates are as before, and each refusal is in its own words and changes nothing:
// before 115, run a second time, and over an event check it does not know or one that takes file already. Every project,
// ticket and login is made up.
public sealed class AgentFiledMigrationTests
{
    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
    static (string Version, string Sql) Migration117 => Database.Migrations().Single(m => m.Version.EndsWith("_agent_filed.sql", StringComparison.Ordinal));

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

    // The names a check takes, in its order.
    static async Task<string[]> Names(NpgsqlDataSource s, string table, string check)
    {
        var def = (string)(await MemoryRows.Scalar(s, $"SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid='{table}'::regclass AND conname='{check}'"))!;
        return [.. System.Text.RegularExpressions.Regex.Matches(def, "'([a-z_]+)'").Select(m => m.Groups[1].Value)];
    }
    static Task<string[]> Events(NpgsqlDataSource s) => Names(s, "dispatch_log", "dispatch_log_event_check");
    static Task<string[]> Sources(NpgsqlDataSource s) => Names(s, "work_approvals", "work_approvals_source_check");

    // How many of 117's objects exist.
    static async Task<long> Objects(NpgsqlDataSource s) => Convert.ToInt64(await MemoryRows.Scalar(s, """
        SELECT (SELECT count(*) FROM unnest(ARRAY['work_agent_file(uuid,uuid,uuid,uuid,text,uuid,text,jsonb)','work_agent_filed_waiting(uuid)',
          'work_agent_filed_reviewed(uuid)']) f WHERE to_regprocedure(f) IS NOT NULL)+(CASE WHEN to_regclass('work_agent_filings') IS NULL THEN 0 ELSE 1 END)
        """));

    static async Task<string> Refused(NpgsqlDataSource s) =>
        (await Assert.ThrowsAsync<PostgresException>(() => Apply(s, [Migration117]))).MessageText;

    [PostgresFact] public async Task Migration117_AddsFileAndFiled_KeepsEveryName_CandidatesAsBefore_SaysWhatItFound_AndRefusesASecondRun() => await At("117", async source =>
    {
        var config = TestSettings.Use();
        await new Principals(source).Install(config, default);
        var house = await Scoped.Principal(source, "filed-migration-house", "harness");
        var app = (await new Principals(source).SyncApp(Principals.NewToken(), default))!.Value;
        var store = new MemoryStore(source);
        var approved = (await store.CreateWork(house, new("DEMO: Mend the gate.", [], Project: "demo-app"), "bug", "ready", null, null, MemoryLogins.Mcp, default)).Write.Id;
        var project = (Guid)(await MemoryRows.Scalar(source, "SELECT project_id FROM memories WHERE id=@i", ("i", approved)))!;
        var connection = Guid.NewGuid();
        await MemoryRows.Run(source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,account,credential_ref,managed_by,mode,health_state,settings,projects)
              VALUES(@c,'t3','runtime','household','DEMO T3','env-demo','connection:'||@c::text,'rhythm','operate','ok',
                '{"address":"https://t3.example.invalid/mcp","access":"operate","signIn":1,"projects":{"proj-demo":{"collection":"demo-app"}}}','{demo-app}');
            INSERT INTO dispatch_settings(connection_id,mode,orchestrator,project_rules) VALUES(@c,'on','thread-demo-orchestrator',
              jsonb_build_object(@p::text,jsonb_build_object('ship',true)));
            INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_by)
              SELECT @t,@p,gen_random_uuid(),'board',revision,@app FROM memories WHERE id=@t;
            """, ("c", connection), ("p", project), ("app", app), ("t", approved));
        var candidates = await MemoryRows.Scalar(source, "SELECT string_agg(ticket::text,',') FROM dispatch_candidates(@c)", ("c", connection));
        Assert.Equal(approved.ToString("D"), candidates);
        var events = await Events(source);
        var sources = await Sources(source);
        Assert.DoesNotContain("file", events);
        Assert.Equal(["board", "standing", "owner"], sources);
        var notices = new List<string>();
        await Apply(source, [Migration117], notices);
        var eventsNow = await Events(source);
        var sourcesNow = await Sources(source);
        Assert.Equal([.. events, "file"], eventsNow);
        Assert.Equal([.. sources, "filed"], sourcesNow);
        Assert.Equal(4L, await Objects(source));
        Assert.Equal($"agent filed: 1 project(s) ship on their own, where an agent-filed bug is approved on its own; approvals in force: board 1; the dispatch log takes {events.Length + 1} event names, file among them",
            Assert.Single(notices, n => n.StartsWith("agent filed:", StringComparison.Ordinal)));
        // The approval in force is a candidate as before; nothing was filed or moved.
        Assert.Equal(candidates, await MemoryRows.Scalar(source, "SELECT string_agg(ticket::text,',') FROM dispatch_candidates(@c)", ("c", connection)));
        Assert.Equal(0L, Convert.ToInt64(await MemoryRows.Scalar(source, "SELECT count(*) FROM work_agent_filings")));
        Assert.Equal("ready", await MemoryRows.Scalar(source, "SELECT state FROM memory_work WHERE memory_id=@t", ("t", approved)));
        // The filings table is a checked table, and its functions are the definer's alone with the search path pinned.
        Assert.Contains("work_agent_filings", await MemoryRows.CheckedTables(source));
        Assert.Equal(0L, Convert.ToInt64(await MemoryRows.Scalar(source, """
            SELECT count(*) FROM pg_proc p WHERE p.proname IN ('work_agent_file','work_agent_filed_waiting','work_agent_filed_reviewed','dispatch_candidates')
              AND (has_function_privilege('public',p.oid,'EXECUTE') OR NOT coalesce(p.proconfig::text ~ 'search_path',false))
            """)));
        // Only the engine's own login files: a person's app login is refused, changing nothing.
        var refused = await Assert.ThrowsAsync<PostgresException>(() => MemoryRows.Run(source,
            "SELECT work_agent_file(@p,@t,gen_random_uuid(),NULL,'orchestrator',NULL,'thread-demo-orchestrator','[]')", ("p", app), ("t", approved)));
        Assert.Equal("Filing for an agent is not available to this login", refused.MessageText);
        // A second run: refused in its own words, changing nothing.
        var after = await Events(source);
        Assert.Equal("Migration 117 has run in part: tell the maintainers", await Refused(source));
        Assert.Equal(after, await Events(source));
    });

    [PostgresFact] public async Task Migration117_RefusesBefore115_AndOverAnEventCheckItDoesNotKnow_ChangingNothing()
    {
        await At("115", async source =>
        {
            Assert.Equal("Migration 117 follows 115 (Grill it's hold): upgrade to it first", await Refused(source));
            Assert.Equal(0L, await Objects(source));
        });
        await At("117", async source =>
        {
            var sources = await Sources(source);
            // An event check another change rewrote to names this migration does not know.
            await MemoryRows.Run(source, "ALTER TABLE dispatch_log DROP CONSTRAINT dispatch_log_event_check, ADD CONSTRAINT dispatch_log_event_check CHECK(event IN ('configured','mode'))");
            Assert.Equal("The dispatch log's event check is not one this migration knows (2 names): tell the maintainers", await Refused(source));
            Assert.Equal(["configured", "mode"], await Events(source));
            Assert.Equal(sources, await Sources(source));
            Assert.Equal(0L, await Objects(source));
            // One that takes file already.
            await MemoryRows.Run(source, "ALTER TABLE dispatch_log DROP CONSTRAINT dispatch_log_event_check, ADD CONSTRAINT dispatch_log_event_check CHECK(event IN ('configured','mode','file'))");
            Assert.Equal("The dispatch log takes file already: migration 117 has run in part, tell the maintainers", await Refused(source));
            Assert.Equal(["configured", "mode", "file"], await Events(source));
            Assert.Equal(0L, await Objects(source));
        });
    }
}
