using Knowledge;
using Npgsql;

namespace Knowledge.Tests;

// Migration 107 (docs/dev/dispatch.md, The project lead) on a database as release A leaves it: what it says, that it
// backfills nothing and tells no agent anything, each refusal changing nothing, and every delete still going through
// afterwards. Every project, thread and T3 is made up.
[Trait("Dispatch", "ProjectLead")]
public sealed class ProjectLeadMigrationTests
{
    static (string Version, string Sql)[] Before107 => [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations.107") < 0)];
    static (string Version, string Sql) Migration107 => Database.Migrations().Single(m => m.Version.EndsWith("_project_lead.sql", StringComparison.Ordinal));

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
            await Apply(source, Before107);
            return await test(source);
        }
        finally { await MemoryRows.DropDatabase(source, name); }
    }

    static async Task<long> Count(NpgsqlDataSource s, string sql, params (string, object?)[] args) => Convert.ToInt64(await MemoryRows.Scalar(s, sql, args));

    sealed record Seeded(Guid House, Guid Operator, Guid One, Guid Two, Guid Alpha, Guid Beta, Guid AlphaTicket, Guid BetaTicket, Guid RunningA, Guid HeldA,
        Guid ClosedA, Guid RunningB, Guid RunningG);

    // A paused install as release A leaves it: two T3s; on the first, two open leads of one project (running and held) and a
    // closed one, and a lead of a second project; on the second, a lead of a third project; approvals handed; a notice
    // told and one not; an operator that appointed a lead and closed a notice.
    static async Task<Seeded> Seed(NpgsqlDataSource source)
    {
        await new Principals(source).Install(TestSettings.Use(), default);
        var house = await Scoped.Principal(source, "upgrade-house", "harness");
        var op = await Scoped.Principal(source, "upgrade-operator", "harness");
        var store = new MemoryStore(source);
        async Task<Guid> Ticket(string words, string project) =>
            (await store.CreateWork(house, new($"DEMO: {words}", Project: project), "task", "ready", null, null, MemoryLogins.Mcp, default)).Write.Id;
        var alphaTicket = await Ticket("mend the roof", "up-alpha");
        var betaTicket = await Ticket("sweep the yard", "up-beta");
        await Ticket("paint the shed", "up-gamma");
        Guid Project(string slug) => (Guid)MemoryRows.Scalar(source, "SELECT id FROM memory_projects WHERE slug=@s", ("s", slug)).GetAwaiter().GetResult()!;
        var (alpha, beta, gamma) = (Project("up-alpha"), Project("up-beta"), Project("up-gamma"));
        var (one, two) = (Guid.NewGuid(), Guid.NewGuid());
        var (ra, ha, ca, rb, rg) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await MemoryRows.Run(source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,managed_by,mode,account,settings) VALUES
              (@one,'t3','runtime','household','DEMO T3 one','rhythm','operate','env-demo-one','{"projects":{"proj-a":{"collection":"up-alpha"},"proj-b":{"collection":"up-beta"}}}'),
              (@two,'t3','runtime','household','DEMO T3 two','rhythm','operate','env-demo-two','{"projects":{"proj-g":{"collection":"up-gamma"}}}');
            INSERT INTO dispatch_settings(connection_id,mode,orchestrator) VALUES(@one,'paused','thread-up-orch'),(@two,'off',NULL);
            INSERT INTO dispatch_leads(id,connection_id,project_id,t3_project,title,thread,state,source,reason,appointed_by,closed_at) VALUES
              (@ra,@one,@alpha,'proj-a','DEMO roof lead','thread-up-a1','running','orchestrator',NULL,NULL,NULL),
              (@ha,@one,@alpha,'proj-a','DEMO gutter lead',NULL,'held','orchestrator','DEMO launch not confirmed',NULL,NULL),
              (@ca,@one,@alpha,'proj-a','DEMO old lead','thread-up-a0','closed','owner','DEMO finished',@op,now()),
              (@rb,@one,@beta,'proj-b','DEMO yard lead','thread-up-b1','running','orchestrator',NULL,NULL,NULL),
              (@rg,@two,@gamma,'proj-g','DEMO shed lead','thread-up-g1','running','orchestrator',NULL,NULL,NULL);
            INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_at,lead,handed_at)
              SELECT m.id,m.project_id,gen_random_uuid(),'board',m.revision,now()-interval '1 hour',CASE WHEN m.id=@at THEN @ra ELSE @rb END,now()-interval '50 minutes'
              FROM memories m WHERE m.id IN (@at,@bt);
            SELECT dispatch_notice(@one,'arrival',@at,'lead',@ra,1,NULL,'arrival:demo-untold-alpha',NULL,NULL,NULL);
            SELECT dispatch_notice(@one,'arrival',@bt,'lead',@rb,1,NULL,'arrival:demo-told-beta',NULL,NULL,NULL);
            UPDATE dispatch_log SET told_at=now() WHERE key='arrival:demo-told-beta';
            UPDATE dispatch_log SET closed_at=now(),closed_by=@op WHERE key='arrival:demo-untold-alpha';
            SELECT dispatch_notice(@one,'review',@at,'lead',@ra,1,NULL,'review:demo-untold-alpha',NULL,NULL,NULL);
            """, ("one", one), ("two", two), ("alpha", alpha), ("beta", beta), ("gamma", gamma), ("ra", ra), ("ha", ha), ("ca", ca), ("rb", rb), ("rg", rg),
            ("op", op), ("at", alphaTicket), ("bt", betaTicket));
        return new(house, op, one, two, alpha, beta, alphaTicket, betaTicket, ra, ha, ca, rb, rg);
    }

    // What 107 could change: the dispatch records, the threads, the actions sent, the columns and constraints of its
    // tables, the functions, and the applied migrations.
    static async Task<string> Checksum(NpgsqlDataSource source)
    {
        var parts = new List<string>();
        foreach (var t in new[] { "dispatch_leads", "dispatch_log", "dispatch_settings", "work_approvals", "agent_threads", "agent_actions", "schema_versions" })
            parts.Add((string)(await MemoryRows.Scalar(source, $"SELECT md5(coalesce(string_agg(x::text,'|' ORDER BY x::text),'')) FROM {t} x"))!);
        parts.Add((string)(await MemoryRows.Scalar(source, """
            SELECT md5(string_agg(table_name||'.'||column_name||':'||data_type,'|' ORDER BY table_name,column_name)) FROM information_schema.columns
            WHERE table_schema=current_schema() AND table_name IN ('dispatch_leads','agent_threads','dispatch_log')
            """))!);
        parts.Add((string)(await MemoryRows.Scalar(source, "SELECT md5(string_agg(conname||pg_get_constraintdef(oid),'|' ORDER BY conname)) FROM pg_constraint WHERE connamespace=current_schema()::regnamespace"))!);
        parts.Add((string)(await MemoryRows.Scalar(source, "SELECT md5(string_agg(indexname||indexdef,'|' ORDER BY indexname)) FROM pg_indexes WHERE schemaname=current_schema()"))!);
        parts.Add((string)(await MemoryRows.Scalar(source, "SELECT md5(string_agg(proname||prosrc,'|' ORDER BY proname,oid)) FROM pg_proc WHERE pronamespace=current_schema()::regnamespace"))!);
        return string.Join(",", parts);
    }

    // It applies on release A's database and says, by eye, what it found: four open leads in three projects, one line per
    // project with its T3's label and its leads by state. Nothing is backfilled.
    [PostgresFact] public async Task Upgrade107_NoBackfill() => await With(async source =>
    {
        var s = await Seed(source);
        var notices = new List<string>();
        await Apply(source, [Migration107], notices);
        Assert.Equal(
        [
            "project lead: 4 open leads in 3 projects keep no project lead; the next lead appointed in each project becomes it",
            "project lead: project up-alpha on T3 \"DEMO T3 one\": 2 open leads (1 running, 1 held), none its project lead yet",
            "project lead: project up-beta on T3 \"DEMO T3 one\": 1 open leads (1 running, 0 held), none its project lead yet",
            "project lead: project up-gamma on T3 \"DEMO T3 two\": 1 open leads (1 running, 0 held), none its project lead yet",
        ], notices.Where(n => n.StartsWith("project lead:", StringComparison.Ordinal)).ToArray());
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM dispatch_leads WHERE project_lead OR reports_to IS NOT NULL"));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM agent_threads WHERE asks_owner_since IS NOT NULL"));
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM schema_versions WHERE version LIKE '%.107_project_lead.sql'"));
        // The new events are accepted; one open project lead a project is all the index allows.
        await MemoryRows.Run(source, "SELECT dispatch_notice(@c,'conflict',NULL,'lead',@l,NULL,'DEMO','escalation:demo-check',NULL,NULL,NULL)",
            ("c", s.One), ("l", s.RunningA));
        await MemoryRows.Run(source, "UPDATE dispatch_leads SET project_lead=true WHERE id=@l", ("l", s.RunningA));
        Assert.Equal("23505", await MemoryRows.Fails(source, "UPDATE dispatch_leads SET project_lead=true WHERE id=@l", ("l", s.HeldA)));
        // A closed project lead does not count: another may be appointed.
        await MemoryRows.Run(source, "UPDATE dispatch_leads SET project_lead=true WHERE id=@l", ("l", s.ClosedA));
        return true;
    });

    // B6: it tells running agents nothing: no notice is written, none changes, and no message is sent.
    [PostgresFact] public async Task Upgrade107_WritesNoNoticeAndWakesNobody() => await With(async source =>
    {
        await Seed(source);
        async Task<string> Told() => (string)(await MemoryRows.Scalar(source, """
            SELECT md5(coalesce((SELECT string_agg(x::text,'|' ORDER BY x.id) FROM dispatch_log x),'')||coalesce((SELECT string_agg(a::text,'|' ORDER BY a.id) FROM agent_actions a),''))
            """))!;
        var before = await Told();
        var untold = await Count(source, "SELECT count(*) FROM dispatch_log WHERE kind='notice' AND told_at IS NULL AND closed_at IS NULL");
        await Apply(source, [Migration107]);
        Assert.Equal(before, await Told());
        Assert.Equal(untold, await Count(source, "SELECT count(*) FROM dispatch_log WHERE kind='notice' AND told_at IS NULL AND closed_at IS NULL"));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM dispatch_log WHERE event='upgrade'"));
        return true;
    });

    // It refuses, changing nothing, while dispatch is on or a lead is launching; the migrate command says its own words.
    [PostgresFact] public async Task Upgrade107_RefusesWhileOnOrLaunching_ChangingNothing() => await With(async source =>
    {
        var s = await Seed(source);
        async Task Refuses(string setup, string undo, string words)
        {
            await MemoryRows.Run(source, setup, ("one", s.One), ("ha", s.HeldA));
            var before = await Checksum(source);
            var refused = await Assert.ThrowsAsync<MigrationRefused>(() => Engine.ApplyMigrations(new Database(source), null, _ => { }, default));
            Assert.Equal(words, refused.Message);
            Assert.Equal("A migration refused, and nothing was changed: " + words, Engine.Failure(refused));
            Assert.Equal(before, await Checksum(source));
            Assert.Equal(0L, await Count(source, "SELECT count(*) FROM information_schema.columns WHERE table_name='dispatch_leads' AND column_name='project_lead'"));
            await MemoryRows.Run(source, undo, ("one", s.One), ("ha", s.HeldA));
        }
        await Refuses("UPDATE dispatch_settings SET mode='on' WHERE connection_id=@one", "UPDATE dispatch_settings SET mode='paused' WHERE connection_id=@one",
            "Pause dispatch before upgrading (rhythm dispatch pause): leads are being given a project lead");
        await Refuses("UPDATE dispatch_leads SET state='launching',reason=NULL WHERE id=@ha", "UPDATE dispatch_leads SET state='held' WHERE id=@ha",
            "A lead is waiting to launch: let it start before upgrading, so it is appointed under one rule");
        // Paused and nothing launching: it applies.
        await Engine.ApplyMigrations(new Database(source), null, _ => { }, default);
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM schema_versions WHERE version LIKE '%.107_project_lead.sql'"));
        return true;
    });

    // Afterwards, with a project lead and a lead reporting to it: a ticket, a login, a project and a T3 connection can each
    // still be deleted.
    [PostgresFact] public async Task Upgrade107_TicketProjectConnectionAndLogin_StillDelete() => await With(async source =>
    {
        var s = await Seed(source);
        await Apply(source, [Migration107]);
        await MemoryRows.Run(source, """
            UPDATE dispatch_leads SET project_lead=true WHERE id=@ra;
            UPDATE dispatch_leads SET reports_to=@ra WHERE id IN (@ha,@ca);
            UPDATE dispatch_leads SET project_lead=true WHERE id=@rb;
            """, ("ra", s.RunningA), ("ha", s.HeldA), ("ca", s.ClosedA), ("rb", s.RunningB));
        // A ticket, into the trash and purged as a person deletes one for good: its approval and notices with it.
        await MemoryRows.Trash(source, s.House, s.AlphaTicket);
        await MemoryRows.Run(source, "UPDATE memory_trash SET trashed_at=now()-interval '15 days',purge_after=now()-interval '1 day' WHERE memory_id=@t", ("t", s.AlphaTicket));
        Assert.Equal(1, (await MemoryTrash.Purge(source, default)).Purged);
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM work_approvals WHERE ticket=@t", ("t", s.AlphaTicket)));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM dispatch_log WHERE ticket=@t", ("t", s.AlphaTicket)));
        // The login that appointed a lead and closed a notice: deleted, its references cleared.
        await MemoryRows.Run(source, "DELETE FROM principals WHERE id=@p", ("p", s.Operator));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM dispatch_leads WHERE appointed_by IS NOT NULL"));
        // The project whose project lead others report to: deleted, its leads with it.
        await MemoryRows.Run(source, "DELETE FROM memory_projects WHERE id=@p", ("p", s.Alpha));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM dispatch_leads WHERE project_id=@p", ("p", s.Alpha)));
        // The T3 connection (its threads first): deleted, its leads and settings with it.
        await MemoryRows.Run(source, "DELETE FROM agent_actions WHERE connection_id=@c; DELETE FROM agent_threads WHERE connection_id=@c", ("c", s.One));
        await MemoryRows.Run(source, "DELETE FROM connector_connections WHERE id=@c", ("c", s.One));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM dispatch_leads WHERE connection_id=@c", ("c", s.One)));
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM dispatch_leads"));
        return true;
    });
}
