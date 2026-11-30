using Knowledge;
using Npgsql;

namespace Knowledge.Tests;

// Migration 108 (docs/dev/work-layer.md, Outside T3) on a database as release B (107) leaves it: what its NOTICE says, by
// eye, about the claims and lanes it finds; that it changes no claim, lane or approval and only widens two checks; each
// refusal leaving the database as it was in its own words; and every delete still going through afterwards. Every project,
// thread and label is made up.
public sealed class OutsideMigrationTests
{
    static (string Version, string Sql)[] Before(string number) => [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, $"Knowledge.Migrations.{number}") < 0)];
    static (string Version, string Sql) Migration108 => Database.Migrations().Single(m => m.Version.EndsWith("_outside_work.sql", StringComparison.Ordinal));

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

    static async Task<T> With<T>(Func<NpgsqlDataSource, Task<T>> test, string upTo = "108")
    {
        var name = "rhythm_test_" + Guid.NewGuid().ToString("N")[..12];
        var source = await MemoryRows.NewDatabase(name);
        try
        {
            await Apply(source, Before(upTo));
            return await test(source);
        }
        finally { await MemoryRows.DropDatabase(source, name); }
    }

    static async Task<long> Count(NpgsqlDataSource s, string sql, params (string, object?)[] args) => Convert.ToInt64(await MemoryRows.Scalar(s, sql, args));

    sealed record Seeded(Guid House, Guid App, Guid Connection, Guid Lead, Guid Project, Guid Dispatched, Guid HeldPlain, Guid Person, Guid Hooked, Guid Unhooked,
        Guid HeldClaim, Guid LeadsMilestone, Guid HookedMilestone);

    // An install as release B leaves it: a T3 whose project has its project lead; a ticket handed to it and worked by its
    // worker in a T3 lane under a dispatched claim; a second one handed to it that an agent claimed under a plain label
    // before 108 (allowed then); a person's claim on a third; an outside session's claim under a work hook's label in its own
    // lane, which an observed T3 thread on its branch gave a connection; an unhooked plain claim with no branch; and two
    // milestones handed to the lead by hand, one claimed under the lead's plain label, one under a work hook's.
    static async Task<Seeded> Seed(NpgsqlDataSource source)
    {
        await new Principals(source).Install(TestSettings.Use(), default);
        var app = (await new Principals(source).SyncApp(Principals.NewToken(), default))!.Value;
        var house = await Scoped.Principal(source, "outside-house", "harness");
        var store = new MemoryStore(source);
        async Task<Guid> Ticket(string words) => (await store.CreateWork(house, new($"DEMO: {words}", Project: "up-outside"), "task", "ready", null, null, MemoryLogins.Mcp, default)).Write.Id;
        var (dispatched, heldPlain, person, hooked, unhooked) = (await Ticket("build the export job"), await Ticket("write the export docs"), await Ticket("check the copy"),
            await Ticket("add the export button"), await Ticket("tidy the footer"));
        async Task<Guid> Milestone(string words) => (await store.CreateWork(house, new($"Milestone: {words} (DEMO)", Project: "up-outside"), "feature", "ready", null, null,
            MemoryLogins.Mcp, default)).Write.Id;
        var (leadsMilestone, hookedMilestone) = (await Milestone("the export release"), await Milestone("the import release"));
        var project = (Guid)(await MemoryRows.Scalar(source, "SELECT id FROM memory_projects WHERE slug='up-outside'"))!;
        var (connection, lead) = (Guid.NewGuid(), Guid.NewGuid());
        var grant = Guid.NewGuid();
        await MemoryRows.Run(source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,managed_by,mode,account,settings)
              VALUES(@c,'t3','runtime','household','DEMO T3','rhythm','operate','env-demo-outside','{"projects":{"proj-o":{"collection":"up-outside"}}}');
            INSERT INTO dispatch_settings(connection_id,mode) VALUES(@c,'paused');
            INSERT INTO dispatch_leads(id,connection_id,project_id,t3_project,title,thread,state,source,project_lead)
              VALUES(@l,@c,@p,'proj-o','DEMO export lead','thread-up-o1','running','orchestrator',true);
            INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_at,lead,handed_at)
              SELECT m.id,m.project_id,CASE WHEN m.id=@d THEN @g ELSE gen_random_uuid() END,'board',m.revision,now()-interval '1 hour',@l,now()-interval '50 minutes'
              FROM memories m WHERE m.id IN (@d,@h,@m1,@m2);
            """, ("c", connection), ("l", lead), ("p", project), ("d", dispatched), ("h", heldPlain), ("g", grant), ("m1", leadsMilestone), ("m2", hookedMilestone));
        async Task<int> Rev(Guid id) => await WorkReports.Revision(source, id);
        await store.ClaimWork(house, dispatched, null, $"T3 dispatch/{grant:D}/demo-worker - alpha", await Rev(dispatched), MemoryLogins.Mcp, default, "t3/up-export");
        await store.ClaimWork(house, heldPlain, null, "DEMO desk - demo-agent", await Rev(heldPlain), MemoryLogins.Mcp, default);
        await store.ClaimWork(app, person, null, "DEMO owner", await Rev(person), new MemoryCall("app", "DEMO app"), default);
        await store.ClaimWork(house, hooked, null, "Outside/3f9a12c0 - Claude Code", await Rev(hooked), MemoryLogins.Mcp, default, "feat-x");
        await store.ClaimWork(house, unhooked, null, "DEMO session - demo-agent", await Rev(unhooked), MemoryLogins.Mcp, default);
        await store.ClaimWork(house, leadsMilestone, null, "DEMO export lead - claude", await Rev(leadsMilestone), MemoryLogins.Mcp, default);
        await store.ClaimWork(house, hookedMilestone, null, "Outside/0badcafe - Codex", await Rev(hookedMilestone), MemoryLogins.Mcp, default);
        // An observed T3 thread on the hooked lane's branch gave it a connection, as each pass does whoever started the thread.
        await MemoryRows.Run(source, "UPDATE work_lanes SET connection_id=@c WHERE branch='feat-x'", ("c", connection));
        var heldClaim = (Guid)(await MemoryRows.Scalar(source, "SELECT claim_id FROM memory_work_claims WHERE memory_id=@t", ("t", heldPlain)))!;
        return new(house, app, connection, lead, project, dispatched, heldPlain, person, hooked, unhooked, heldClaim, leadsMilestone, hookedMilestone);
    }

    // What 108 could change: the work records, the logins, the applied migrations, the constraints, the functions and the
    // triggers.
    static async Task<string> Checksum(NpgsqlDataSource source)
    {
        var parts = new List<string>();
        foreach (var t in new[] { "memory_work_claims", "work_lanes", "work_approvals", "work_receipts", "memory_work", "principals", "dispatch_leads", "schema_versions" })
            parts.Add((string)(await MemoryRows.Scalar(source, $"SELECT md5(coalesce(string_agg(x::text,'|' ORDER BY x::text),'')) FROM {t} x"))!);
        parts.Add((string)(await MemoryRows.Scalar(source, "SELECT md5(string_agg(conname||pg_get_constraintdef(oid),'|' ORDER BY conname)) FROM pg_constraint WHERE connamespace=current_schema()::regnamespace"))!);
        parts.Add((string)(await MemoryRows.Scalar(source, "SELECT md5(string_agg(proname||prosrc||coalesce(proconfig::text,''),'|' ORDER BY proname,oid)) FROM pg_proc WHERE pronamespace=current_schema()::regnamespace"))!);
        parts.Add((string)(await MemoryRows.Scalar(source, "SELECT md5(coalesce(string_agg(tgname,'|' ORDER BY tgname),'')) FROM pg_trigger WHERE NOT tgisinternal"))!);
        return string.Join(",", parts);
    }

    // It applies on release B's database and says, by eye, what it found: the plain claims the rule would refuse now (the
    // agent's on a handed ticket and the work hook's on a handed milestone, each named with its label, its end and its lead;
    // never the lead's own on its milestone, nor one on a handed ticket moved to another project since), the open lane outside
    // dispatch (connection or not), the live hooked claims. Every claim, lane and approval stays as it was, and the plain claim
    // it names keeps running: its renewal is never checked.
    [PostgresFact] public async Task Migration108_AppliesOn107() => await With(async source =>
    {
        var s = await Seed(source);
        // One more: a ticket handed to the lead and claimed under a plain label, then moved to another project. Its approval is
        // not in force there (work_current_grant), so the NOTICE leaves it out.
        var moved = (await new MemoryStore(source).CreateWork(s.House, new("DEMO: move the export docs", Project: "up-outside"), "task", "ready", null, null,
            MemoryLogins.Mcp, default)).Write.Id;
        await MemoryRows.Run(source, """
            INSERT INTO work_approvals(ticket,project_id,grant_id,source,item_revision,given_at,lead,handed_at)
              SELECT m.id,m.project_id,gen_random_uuid(),'board',m.revision,now()-interval '1 hour',@l,now()-interval '50 minutes' FROM memories m WHERE m.id=@t
            """, ("l", s.Lead), ("t", moved));
        await new MemoryStore(source).ClaimWork(s.House, moved, null, "DEMO desk - demo-agent", await WorkReports.Revision(source, moved), MemoryLogins.Mcp, default);
        await MemoryRows.Run(source, """
            INSERT INTO memory_projects(id,subject_id,slug,name) VALUES(gen_random_uuid(),'household','up-elsewhere','DEMO elsewhere');
            UPDATE memories SET project_id=(SELECT id FROM memory_projects WHERE slug='up-elsewhere') WHERE id=@t
            """, ("t", moved));
        var before = (string)(await MemoryRows.Scalar(source, "SELECT md5(string_agg(x::text,'|' ORDER BY x::text)) FROM memory_work_claims x"))!;
        var lanes = (string)(await MemoryRows.Scalar(source, "SELECT md5(string_agg(x::text,'|' ORDER BY x::text)) FROM work_lanes x"))!;
        var approvals = (string)(await MemoryRows.Scalar(source, "SELECT md5(string_agg(x::text,'|' ORDER BY x::text)) FROM work_approvals x"))!;
        async Task<string> Until(Guid t) => (string)(await MemoryRows.Scalar(source, "SELECT to_char(expires_at AT TIME ZONE 'UTC','YYYY-MM-DD HH24:MI') FROM memory_work_claims WHERE memory_id=@t", ("t", t)))!;
        var held = new[] { (Ticket: s.HeldPlain, Label: "DEMO desk - demo-agent"), (Ticket: s.HookedMilestone, Label: "Outside/0badcafe - Codex") }
            .OrderBy(x => x.Ticket.ToString("D"), StringComparer.Ordinal).ToArray();
        var heldLines = new List<string>();
        foreach (var (ticket, label) in held)
            heldLines.Add($"outside work: ticket {ticket:D} in project up-outside (active) is claimed by \"{label}\" until {await Until(ticket)} UTC while dispatch holds it (lead {s.Lead:D}): the claim keeps running until it ends");
        var opened = (string)(await MemoryRows.Scalar(source, "SELECT to_char(opened_at AT TIME ZONE 'UTC','YYYY-MM-DD') FROM work_lanes WHERE branch='feat-x'"))!;
        var notices = new List<string>();
        await Apply(source, [Migration108], notices);
        Assert.Equal(
        [
            "outside work: 2 live plain claims on tickets dispatch holds keep running until they end; 1 open lanes outside dispatch; 2 live claims labelled Outside/",
            .. heldLines,
            $"outside work: lane feat-x in project up-outside is outside dispatch: 1 tickets, opened {opened}",
        ], notices.Where(n => n.StartsWith("outside work:", StringComparison.Ordinal)).ToArray());
        Assert.Equal(before, await MemoryRows.Scalar(source, "SELECT md5(string_agg(x::text,'|' ORDER BY x::text)) FROM memory_work_claims x"));
        Assert.Equal(lanes, await MemoryRows.Scalar(source, "SELECT md5(string_agg(x::text,'|' ORDER BY x::text)) FROM work_lanes x"));
        Assert.Equal(approvals, await MemoryRows.Scalar(source, "SELECT md5(string_agg(x::text,'|' ORDER BY x::text)) FROM work_approvals x"));
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM schema_versions WHERE version LIKE '%.108_outside_work.sql'"));
        // The three checks are wider, and only those.
        Assert.Contains("'work-hook'", (string)(await MemoryRows.Scalar(source, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname='principals_role_check'"))!);
        Assert.Contains("'outside'", (string)(await MemoryRows.Scalar(source, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname='work_receipts_source_check'"))!);
        Assert.Contains("'work-hook'", (string)(await MemoryRows.Scalar(source, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname='principals_person_role'"))!);
        // The plain claim on the handed ticket runs on: its renewal is not checked; a new plain claim there would be refused.
        var store = new MemoryStore(source);
        Assert.True((await store.ClaimWork(s.House, s.HeldPlain, s.HeldClaim, null, null, MemoryLogins.Mcp, default)).Claimed!.Renewed);
        // Every new or replaced function has its own search path and nobody but its owner may call it.
        Assert.Equal(0L, await Count(source, """
            SELECT count(*) FROM pg_proc WHERE pronamespace=current_schema()::regnamespace
              AND proname IN ('work_outside_claim','work_lane_sides','work_outside_closing','work_hook_view','work_hook_title','work_lane_join','work_answer_check','admin_audit_principals')
              AND (proconfig IS NULL OR NOT EXISTS(SELECT 1 FROM unnest(proconfig) c WHERE c LIKE 'search_path=%') OR has_function_privilege('public',oid,'EXECUTE'))
            """));
        return true;
    });

    // On an install with nothing of the kind, the counts are 0 and no line follows them.
    [PostgresFact] public async Task Migration108_NoticeCounts() => await With(async source =>
    {
        await new Principals(source).Install(TestSettings.Use(), default);
        var notices = new List<string>();
        await Apply(source, [Migration108], notices);
        Assert.Equal(["outside work: 0 live plain claims on tickets dispatch holds keep running until they end; 0 open lanes outside dispatch; 0 live claims labelled Outside/"],
            notices.Where(n => n.StartsWith("outside work:", StringComparison.Ordinal)).ToArray());
        return true;
    });

    // Each refusal leaves the database as it was, and the migrate command says its own words: token roles not as 100 made
    // them, receipt sources not as 102 made them, a part of 108 already there.
    [PostgresFact] public async Task Migration108_RefusesUnexpectedRoleCheck_ChangesNothing() => await With(async source =>
    {
        await Seed(source);
        async Task Refuses(string setup, string undo, string words)
        {
            await MemoryRows.Run(source, setup);
            var before = await Checksum(source);
            var refused = await Assert.ThrowsAsync<MigrationRefused>(() => Engine.ApplyMigrations(new Database(source), null, _ => { }, default));
            Assert.Equal(words, refused.Message);
            Assert.Equal("A migration refused, and nothing was changed: " + words, Engine.Failure(refused));
            Assert.Equal(before, await Checksum(source));
            Assert.Equal(0L, await Count(source, "SELECT count(*) FROM schema_versions WHERE version LIKE '%.108_outside_work.sql'"));
            await MemoryRows.Run(source, undo);
        }
        const string roles = "ALTER TABLE principals DROP CONSTRAINT principals_role_check, ADD CONSTRAINT principals_role_check CHECK(role IN ('legacy','system','harness','app','ingest','capture','reader'%s))";
        await Refuses(roles.Replace("%s", ",'other'"), roles.Replace("%s", ""), "Migration 108 expects the token roles migration 100 made: tell the maintainers");
        const string persons = "ALTER TABLE principals DROP CONSTRAINT principals_person_role, ADD CONSTRAINT principals_person_role CHECK(person_id IS NULL OR role IN ('harness','app','capture'%s))";
        await Refuses(persons.Replace("%s", ",'reader'"), persons.Replace("%s", ""), "Migration 108 expects the tokens that may speak for a person as migration 067 left them: tell the maintainers");
        const string sources = "ALTER TABLE work_receipts DROP CONSTRAINT work_receipts_source_check, ADD CONSTRAINT work_receipts_source_check CHECK(source IN ('agent','engine','carried'%s))";
        await Refuses(sources.Replace("%s", ",'other'"), sources.Replace("%s", ""), "Migration 108 expects receipt sources as migration 102 made them: tell the maintainers");
        await Refuses("CREATE FUNCTION work_hook_title(p text) RETURNS text LANGUAGE sql AS $$ SELECT p $$", "DROP FUNCTION work_hook_title(text)",
            "Migration 108 has run in part: tell the maintainers");
        // As it stands: it applies.
        await Engine.ApplyMigrations(new Database(source), null, _ => { }, default);
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM schema_versions WHERE version LIKE '%.108_outside_work.sql'"));
        return true;
    });

    [PostgresFact] public async Task Migration108_RefusesPartialRun() => await With(async source =>
    {
        await new Principals(source).Install(TestSettings.Use(), default);
        await MemoryRows.Run(source, "CREATE FUNCTION work_outside_claim() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NULL; END $$");
        var before = await Checksum(source);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration108]));
        Assert.Equal("Migration 108 has run in part: tell the maintainers", refused.MessageText);
        Assert.Equal(before, await Checksum(source));
        return true;
    });

    // On a database still at 106, its words name what is missing and do not suggest going back.
    [PostgresFact] public async Task Migration108_RefusesWithout107_ChangesNothing() => await With(async source =>
    {
        await new Principals(source).Install(TestSettings.Use(), default);
        var before = await Checksum(source);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration108]));
        Assert.Equal("Migration 108 needs migrations 106 and 107 (slim dispatch and one project lead per project) applied first: upgrade to them, then run it", refused.MessageText);
        Assert.Equal(before, await Checksum(source));
        return true;
    }, upTo: "107");

    // Afterwards, with a work-hook login, a ticket with the person's check of outside work, an outside lane and a T3 lane: a
    // ticket, a login, a project and a T3 connection can each still be deleted.
    [PostgresFact] public async Task Migration108_DeletesStillWork() => await With(async source =>
    {
        var s = await Seed(source);
        await Apply(source, [Migration108]);
        var file = Path.Combine(Path.GetTempPath(), $"rhythm-up-{Guid.NewGuid():N}");
        var login = await new Principals(source).Create("up-laptop", "work-hook", null, null, file, default);
        File.Delete(file);
        await WorkReports.Close(source, s.House, s.Hooked, branch: "feat-x");
        var check = (Guid)(await MemoryRows.Scalar(source, "SELECT id FROM work_receipts WHERE source='outside' AND ticket=@t", ("t", s.Hooked)))!;
        // The login, as for every token: its audit rows stay, its row goes.
        await MemoryRows.Run(source, "DELETE FROM principals WHERE id=@p", ("p", login));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM principals WHERE id=@p", ("p", login)));
        // The ticket with the check, into the trash and purged: its receipts with it.
        await MemoryRows.Trash(source, s.House, s.Hooked);
        await MemoryRows.Run(source, "UPDATE memory_trash SET trashed_at=now()-interval '15 days',purge_after=now()-interval '1 day' WHERE memory_id=@t", ("t", s.Hooked));
        Assert.Equal(1, (await MemoryTrash.Purge(source, default)).Purged);
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM work_receipts WHERE id=@c OR ticket=@t", ("c", check), ("t", s.Hooked)));
        // The T3 connection (its threads first): its leads and settings go, its lane keeps its tickets and loses its T3.
        await MemoryRows.Run(source, "DELETE FROM agent_actions WHERE connection_id=@c; DELETE FROM agent_threads WHERE connection_id=@c", ("c", s.Connection));
        await MemoryRows.Run(source, "DELETE FROM connector_connections WHERE id=@c", ("c", s.Connection));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM dispatch_leads WHERE connection_id=@c", ("c", s.Connection)));
        Assert.Equal(1L, await Count(source, "SELECT count(*) FROM work_lanes WHERE branch='t3/up-export' AND connection_id IS NULL AND tickets @> ARRAY[@t]", ("t", s.Dispatched)));
        // The project, once its other tickets are deleted for good too: its lanes with it.
        foreach (var t in new[] { s.Dispatched, s.HeldPlain, s.Person, s.Unhooked, s.LeadsMilestone, s.HookedMilestone })
            await MemoryRows.Trash(source, s.House, t);
        await MemoryRows.Run(source, "UPDATE memory_trash SET trashed_at=now()-interval '15 days',purge_after=now()-interval '1 day'");
        Assert.Equal(6, (await MemoryTrash.Purge(source, default)).Purged);
        await MemoryRows.Run(source, "DELETE FROM memory_projects WHERE id=@p", ("p", s.Project));
        Assert.Equal(0L, await Count(source, "SELECT count(*) FROM work_lanes WHERE project_id=@p", ("p", s.Project)));
        return true;
    });
}
