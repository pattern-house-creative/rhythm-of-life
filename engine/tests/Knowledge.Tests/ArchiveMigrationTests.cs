using Npgsql;

namespace Knowledge.Tests;

// Migration 118 (Archive and Start fresh on Agent Team) on a database as the migrations before it leave it: it adds
// agent_archive_end with its search path pinned and public execution revoked, widens agent actions' verb check by three
// verbs keeping the five it had, says in its NOTICE what an archive could end now, changes no row, and refuses in its own
// words, changing nothing, before 117 and when run a second time. Every project, thread and login is made up.
public sealed class ArchiveMigrationTests
{
    static (string Version, string Sql)[] Before(string number) =>
        [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations." + number) < 0)];
    static (string Version, string Sql) Migration118 => Database.Migrations().Single(m => m.Version.EndsWith("_agent_archive.sql", StringComparison.Ordinal));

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

    // 118's objects as the catalog keeps them: its function as definer|pinned|public may run it, and the verb check.
    static async Task<string> Shape(NpgsqlDataSource s) => (string)(await MemoryRows.Scalar(s, """
        SELECT coalesce((SELECT p.prosecdef::text||'|'||coalesce(p.proconfig::text ~ 'search_path',false)::text||'|'||has_function_privilege('public',p.oid,'EXECUTE')::text
            FROM pg_proc p WHERE p.oid=to_regprocedure('agent_archive_end(uuid,uuid,text,uuid[],text[],text)')),'-')
          ||' '||pg_get_constraintdef((SELECT oid FROM pg_constraint WHERE conrelid='agent_actions'::regclass AND conname='agent_actions_verb_check'))
        """))!;

    static async Task<string> Refused(NpgsqlDataSource s) =>
        (await Assert.ThrowsAsync<PostgresException>(() => Apply(s, [Migration118]))).MessageText;

    [PostgresFact] public async Task Migration118_AddsItsFunction_WidensTheVerbs_SaysWhatItFound_AndRefusesASecondRun() => await At("118", async source =>
    {
        // A T3 with two sessions (one archived already), an open lead with its thread, and a live claim.
        await MemoryRows.Run(source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,account,credential_ref,managed_by,mode,health_state,settings,projects)
            VALUES('00000000-0000-4000-8000-0000000002a1','t3','runtime','household','DEMO T3','env-demo','connection:00000000-0000-4000-8000-0000000002a1','rhythm','operate','ok',
              '{"address":"https://t3.example.invalid/mcp","access":"operate","signIn":1,"projects":{"proj-demo":{"collection":"demo-shed"}}}','{demo-shed}');
            INSERT INTO memory_projects(id,subject_id,slug,name) VALUES('00000000-0000-4000-8000-0000000002b1','household','demo-shed','DEMO shed');
            INSERT INTO agent_threads(connection_id,thread_id,project_id,collection,title,status,archived)
            VALUES('00000000-0000-4000-8000-0000000002a1','thread-demo-lead','proj-demo','demo-shed','DEMO lead','idle',false),
                  ('00000000-0000-4000-8000-0000000002a1','thread-demo-old','proj-demo','demo-shed','DEMO old','completed',true);
            INSERT INTO dispatch_leads(id,connection_id,project_id,title,thread,state,source)
            VALUES('00000000-0000-4000-8000-0000000002c1','00000000-0000-4000-8000-0000000002a1','00000000-0000-4000-8000-0000000002b1','DEMO lead','thread-demo-lead','running','owner');
            """);
        var rows = await Rows(source);
        var before = await Shape(source);
        Assert.StartsWith("- CHECK ((verb = ANY (ARRAY['steer'::text, 'interrupt'::text, 'launch'::text, 'model'::text, 'answer'::text", before);
        var notices = new List<string>();
        await Apply(source, [Migration118], notices);
        Assert.Equal(["agent archive: 1 session(s) observed; an archive would end 1 open lead(s) with a thread and at most 0 live claim(s); agent actions take 8 verbs, archive, unarchive and fresh among them"],
            notices.Where(n => n.StartsWith("agent archive:", StringComparison.Ordinal)).ToArray());
        var after = await Shape(source);
        Assert.StartsWith("true|true|false CHECK ((verb = ANY (ARRAY['steer'::text, 'interrupt'::text, 'launch'::text, 'model'::text, 'answer'::text, 'archive'::text, 'unarchive'::text, 'fresh'::text", after);
        // No row changed: the lead is open, the sessions as they were.
        Assert.Equal(rows, await Rows(source));
        // Only the app's login: a login that is no app's is refused in its words.
        var refused = await Assert.ThrowsAsync<PostgresException>(() => MemoryRows.Scalar(source,
            "SELECT agent_archive_end(gen_random_uuid(),'00000000-0000-4000-8000-0000000002a1','thread-demo-lead','{}','{}','DEMO')"));
        Assert.Equal(("42501", "A person archives a session from the app"), (refused.SqlState, refused.MessageText));
        // A second run is refused in its own words and changes nothing.
        Assert.Equal("Migration 118 has run in part: tell the maintainers", await Refused(source));
        Assert.Equal(after, await Shape(source));
    });

    [PostgresFact] public async Task Migration118_RefusesBefore117_ChangingNothing() => await At("117", async source =>
    {
        var before = await Shape(source);
        Assert.Equal("Migration 118 follows 117 (agents filing the work they find): upgrade to it first", await Refused(source));
        Assert.Equal(before, await Shape(source));
        Assert.StartsWith("- ", before);
    });

    // The rows an archive would touch, as one text to compare.
    static async Task<string> Rows(NpgsqlDataSource s) => (string)(await MemoryRows.Scalar(s, """
        SELECT coalesce((SELECT string_agg(thread_id||':'||status||':'||archived::text,',' ORDER BY thread_id) FROM agent_threads),'')||' '
          ||coalesce((SELECT string_agg(id::text||':'||state,',' ORDER BY id) FROM dispatch_leads),'')||' '
          ||(SELECT count(*) FROM agent_actions)::text
        """))!;
}
