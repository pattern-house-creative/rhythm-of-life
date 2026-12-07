using System.Data;
using System.Text.Json;
using Knowledge.Adapters;
using Knowledge.Relationships;
using Npgsql;

namespace Knowledge.Tests;

// The map's statement reads each star's record without its vectors from the column the row keeps beside it (the
// star_record migration; docs/dev/performance.md, What a dashboard read asks the map), and the record keeps in step with
// every write of the whole one. Every form of the statement answers exactly as it did before (StarsBefore/*.sql: the
// statements as RelationshipEngine.LoadSql wrote them before, kept as they were): the same rows, in the same order, with
// the same values, for every reader, with scopes on, through a hold, a share and its taking back, a private memory, a
// moved memory, a replaced memory, a work item, a held project, the trash and a star that stops being current.
// Fictional people only: alex, sam and the household; every text is DEMO.
public sealed class StarRecordTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    MemoryStore Store => new(fixture.Source);
    static readonly MemoryCall Mcp = MemoryLogins.Mcp;

    // Each form of the statement: its name in StarsBefore and how LoadSql writes it now.
    static readonly (string Name, Func<string> Now)[] Forms =
    [
        ("serving", () => RelationshipEngine.LoadSql(false, serving: true)),
        ("serving-replaced-work", () => RelationshipEngine.LoadSql(false, serving: true, replaced: true, work: true)),
        ("serving-replaced-work-documents", () => RelationshipEngine.LoadSql(false, serving: true, replaced: true, work: true, checkCatalogDocuments: true)),
        ("rebuild", () => RelationshipEngine.LoadSql(false)),
        ("rebuild-vectors", () => RelationshipEngine.LoadSql(true)),
    ];
    static string Before(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "StarsBefore", name + ".sql"));

    // Every row a statement gives `reader`, whole, as text, in the statement's own order.
    static async Task<List<string>> Rows(NpgsqlConnection c, NpgsqlTransaction tx, string sql, Guid reader)
    {
        await using var cmd = Database.Command(c, tx, $"SELECT q::text FROM ({sql}) q", ("principal", reader), ("catalog", CatalogStars.Provider));
        var rows = new List<string>();
        await using var read = await cmd.ExecuteReaderAsync();
        while (await read.ReadAsync()) rows.Add(read.GetString(0));
        return rows;
    }

    // Each form before and now, for each reader, in one snapshot: the same rows with the same values. Answers the served
    // rows of the live form (serving-replaced-work) for each reader, so a step can show what it changed.
    async Task<Dictionary<Guid, List<string>>> Same(string step, params Guid[] readers)
    {
        await using var c = await fixture.Source.OpenConnectionAsync();
        await using var tx = await c.BeginTransactionAsync(IsolationLevel.RepeatableRead);
        var served = new Dictionary<Guid, List<string>>();
        foreach (var (name, now) in Forms)
            foreach (var reader in readers)
            {
                var before = await Rows(c, tx, Before(name), reader);
                var after = await Rows(c, tx, now(), reader);
                Assert.True(before.SequenceEqual(after), $"{step}: the {name} statement answered {reader} {after.Count} rows, not the {before.Count} it did before, or other values");
                if (name == "serving-replaced-work") served[reader] = after;
            }
        // The record each row keeps is the whole one without its vectors, whatever wrote it.
        Assert.Equal(0L, (long)(await Scoped.Scalar(fixture.Source, """
            SELECT count(*) FROM resources WHERE relationship_record IS DISTINCT FROM relationship_snapshot - '{Embedding,MapEmbedding,MapEmbeddingModel}'::text[]
            """))!);
        return served;
    }

    sealed record Map(RelationshipHost Host, string State, Guid App) : IDisposable
    {
        public void Dispose() { try { Directory.Delete(State, true); } catch (IOException) { } }
    }
    async Task<Map> Rebuilt(RhythmConfig config)
    {
        var registry = new AdapterRegistry([]);
        var db = new Database(fixture.Source, registry.Policies(config));
        var principals = new Principals(fixture.Source);
        var graph = await principals.System(Principals.GraphName, default);
        var app = (await principals.SyncApp(Principals.NewToken(), default))!.Value;
        var state = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var host = new RelationshipHost(db, () => RelationshipHostConfiguration.From(config, graph, state),
            c => new CatalogRelationshipSource(c, registry, (wanted, ct) => CatalogReader.Inventory(db, c.Principal, wanted, ct)), registry);
        Assert.Equal("complete", await host.Refresh(false, default));
        return new(host, state, app);
    }
    static bool Has(List<string> rows, Guid memory) => rows.Any(r => r.Contains(memory.ToString(), StringComparison.Ordinal));
    // The served row of `old`'s star names `fresh` as the memory that replaced it.
    static bool Replaced(string row, Guid old, Guid fresh) => row.Contains(old.ToString(), StringComparison.Ordinal) && row.Contains(fresh.ToString(), StringComparison.Ordinal);

    [PostgresFact] public async Task Every_form_of_the_maps_statement_answers_every_reader_as_before()
    {
        var s = fixture.Source;
        var who = await MemoryLogins.Make(s, "star-record");
        await Scoped.Mode(s, "on");
        await MemoryLogins.Family(s);
        try
        {
            var family = (await Store.Create(who.Sam, new("DEMO: the family allotment is plot nine.", Scope: "shared"), Mcp, default)).Id;
            var mine = await Store.Create(who.Alex, new("DEMO: Alex's private fictional plan for the allotment shed.", Project: "star-record-shed"), Mcp, default);
            var held = (await Store.Create(who.Sam, new("DEMO: a fictional note to be held.", Scope: "shared"), Mcp, default)).Id;
            var swap = (await Store.Create(who.Alex, new("DEMO: the fictional seed swap is on Saturday."), Mcp, default)).Id;
            var gate = (await Store.CreateWork(who.Sam, new("DEMO: mend the allotment gate.", Scope: "shared", Project: "star-record-gate"), "bug", null, 2, null,
                Mcp, default)).Write.Id;
            var old = (await Store.Create(who.Alex, new("DEMO: the allotment water is on Tuesdays."), Mcp, default)).Id;
            var fresh = (await Store.Create(who.Alex, new("DEMO: the allotment water is on Thursdays now."), Mcp, default)).Id;
            var plan = await Store.Supersede(who.Alex, fresh, old, null, Mcp, default);
            await Store.Supersede(who.Alex, fresh, old, plan.Confirmation, Mcp, default);
            // A source's star that carries both vectors, as a pass with an embedding model and graph.similarity.model leaves it.
            var drive = await Scoped.Star(s, new DiscoveryRecord(new("household", "drive", "drive", "star-record-doc"), "shared", "document",
                "DEMO · the allotment rota", "https://example.invalid/rota", "r1", DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow, [],
                Embedding: [0.5f, -0.25f, 0.125f, 1f], EmbeddingModel: "demo-model", Groups: [new("drive:folder:allotment", "Allotment")])
                { MapEmbedding = [1f, 0f, 0f, 0f], MapEmbeddingModel = "demo-map-model" });
            Assert.Equal((true, true, false, false), (await KeptHas(drive, "Embedding"), await KeptHas(drive, "MapEmbedding"),
                await RecordHas(drive, "Embedding"), await RecordHas(drive, "MapEmbedding")));

            using var map = await Rebuilt(MemoryToolSettings.With("tools: on, work: on"));
            Guid[] readers = [who.Alex, who.Sam, who.House, map.App];
            var first = await Same("after the pass", readers);
            Assert.True(Has(first[who.Alex], mine.Id) && !Has(first[who.Sam], mine.Id), "Alex's private memory is hers alone");
            Assert.True(Has(first[who.Sam], family) && Has(first[who.Alex], family) && Has(first[who.Sam], gate) && Has(first[who.Alex], old));
            Assert.Contains(first[who.Sam], r => r.Contains(gate.ToString(), StringComparison.Ordinal) && r.Contains("backlog", StringComparison.Ordinal));
            Assert.Contains(first[who.Alex], r => Replaced(r, old, fresh));

            // A hold: no one's star at once, and back once released.
            await Scoped.Execute(s, "UPDATE memories SET hold='instructions' WHERE id=@id", ("id", held));
            Assert.False(Has((await Same("held", readers))[who.Sam], held));
            await Scoped.Execute(s, "UPDATE memories SET hold=NULL WHERE id=@id", ("id", held));
            Assert.True(Has((await Same("released", readers))[who.Sam], held));

            // Shared after the pass: the share takes its star rows away until the next pass, so no one is served it yet.
            var before = await StarRow(swap);
            await Store.Share(who.Alex, swap, "shared", null, Mcp, default);
            Assert.False(Has((await Same("shared after the pass", readers))[who.Sam], swap));
            // A pass that read it before the share finishes after it: its row is Alex's and the memory the household's, a
            // moved memory, served as built from the live one to its readers now (Sam among them).
            await Late(before);
            var moved = await Same("a pass finished under the old subject", readers);
            Assert.True(Has(moved[who.Sam], swap), "Sam is served the moved memory");
            Assert.Contains(moved[who.Sam], r => r.Contains(swap.ToString(), StringComparison.Ordinal) && r.Contains("household", StringComparison.Ordinal));
            // Passed over, then taken back: Alex's alone again, and once more as a moved memory after a late pass.
            Assert.Equal("complete", await map.Host.Refresh(false, default));
            Assert.True(Has((await Same("shared and passed over", readers))[who.Sam], swap));
            var household = await StarRow(swap);
            await Store.Share(who.Alex, swap, "personal", null, Mcp, default);
            Assert.False(Has((await Same("taken back", readers))[who.Alex], swap));
            await Late(household);
            var back = await Same("taken back, and a pass finished under the household", readers);
            Assert.False(Has(back[who.Sam], swap));
            Assert.True(Has(back[who.Alex], swap));

            // A work item moved, then the replacement marked wrong and brought back.
            await Store.UpdateWork(who.Sam, gate, null, "active", null, false, null, null, Mcp, default);
            Assert.Contains((await Same("work moved", readers))[who.Sam], r => r.Contains(gate.ToString(), StringComparison.Ordinal) && r.Contains("active", StringComparison.Ordinal));
            await Store.SetStatus(who.Alex, fresh, "deprecated", null, Mcp, default);
            Assert.DoesNotContain((await Same("replacement marked wrong", readers))[who.Alex], r => Replaced(r, old, fresh));
            await Store.Undo(who.Alex, fresh, null, null, Mcp, default);
            Assert.Contains((await Same("replacement back", readers))[who.Alex], r => Replaced(r, old, fresh));

            // A held project: the private memory in it is no one's star while it is held.
            await Scoped.Execute(s, "UPDATE memory_projects SET held=true WHERE id=@id", ("id", mine.Project!.Id));
            Assert.False(Has((await Same("project held", readers))[who.Alex], mine.Id));
            await Scoped.Execute(s, "UPDATE memory_projects SET held=false WHERE id=@id", ("id", mine.Project!.Id));
            Assert.True(Has((await Same("project released", readers))[who.Alex], mine.Id));

            // In the trash (its own row marked deleted): no one's.
            await Scoped.Execute(s, "UPDATE resources SET status='deleted' WHERE id=@id", ("id", family));
            Assert.False(Has((await Same("trashed", readers))[who.Sam], family));
            await Scoped.Execute(s, "UPDATE resources SET status='current' WHERE id=@id", ("id", family));
            await Same("restored", readers);

            // A star that stops being current: 009's trigger rewrites its record (Unavailable), and the kept record follows.
            await Scoped.Execute(s, "UPDATE resources SET status='missing' WHERE id=@id", ("id", drive));
            await Same("a star no longer current", readers);
            Assert.Equal("Unavailable", (string)(await Scoped.Scalar(s, "SELECT relationship_record->>'Title' FROM resources WHERE id=@id", ("id", drive)))!);
            Assert.False(await RecordHas(drive, "Embedding"));
            Assert.True(await KeptHas(drive, "Embedding"));
        }
        finally
        {
            await MemoryLogins.Family(s);
            await Scoped.Mode(s, "off");
        }
    }

    // With scopes off every form answers as before too.
    [PostgresFact] public async Task With_scopes_off_every_form_answers_as_before()
    {
        var s = fixture.Source;
        var who = await MemoryLogins.Make(s, "star-record-off");
        await Scoped.Mode(s, "off");
        var walk = (await Store.Create(who.Alex, new("DEMO: the canal walk at dawn.", Project: "star-record-canal"), Mcp, default)).Id;
        var held = (await Store.Create(who.Alex, new("DEMO: a held fictional canal note."), Mcp, default)).Id;
        using var map = await Rebuilt(MemoryToolSettings.With("tools: on, work: on"));
        Assert.True(Has((await Same("scopes off", who.Alex, who.Sam, who.House, map.App))[who.Sam], walk));
        await Scoped.Execute(s, "UPDATE memories SET hold='instructions' WHERE id=@id", ("id", held));
        Assert.False(Has((await Same("held, scopes off", who.Alex, who.Sam, who.House, map.App))[who.Sam], held));
    }

    // A native memory's star row as the last pass left it, whole, and that row written again under a new id, as a pass
    // that read the memory before a move and finished after it writes it.
    async Task<string> StarRow(Guid memory) => (string)(await Scoped.Scalar(fixture.Source, """
        SELECT row_to_json(r)::text FROM resources r WHERE r.provider='memory' AND r.relationship_snapshot IS NOT NULL
          AND r.external_id=@e ORDER BY (r.relationship_snapshot->>'RetrievedAt')::timestamptz DESC LIMIT 1
        """, ("e", MemoryStars.Key("household", memory).CatalogId)))!;
    Task Late(string row) => Scoped.Execute(fixture.Source, """
        INSERT INTO resources(id,subject_id,provider,external_id,kind,scope,title,source_url,revision,source_updated_at,relationship_snapshot,status,domain)
        SELECT gen_random_uuid(),x.subject_id,x.provider,x.external_id,x.kind,x.scope,x.title,x.source_url,x.revision,x.source_updated_at,
          x.relationship_snapshot,x.status,x.domain FROM json_populate_record(NULL::resources,@row::json) x
        """, ("row", row));

    // The record kept beside the whole one has no vectors; the whole one keeps them.
    async Task<bool> RecordHas(Guid row, string key) =>
        (bool)(await Scoped.Scalar(fixture.Source, "SELECT relationship_record ? @k FROM resources WHERE id=@id", ("k", key), ("id", row)))!;
    async Task<bool> KeptHas(Guid row, string key) =>
        (bool)(await Scoped.Scalar(fixture.Source, "SELECT relationship_snapshot ? @k FROM resources WHERE id=@id", ("k", key), ("id", row)))!;
}
