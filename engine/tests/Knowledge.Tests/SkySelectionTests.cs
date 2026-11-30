using System.Text.Json;
using Knowledge.Relationships;

namespace Knowledge.Tests;

// Which stars the map's bounded overview serves (RelationshipEngine.ReadSnapshot, SkyPlaces), on one small fictional
// household, so a star someone expects on the sky can be traced to the rule that keeps it off (docs/dev/sky-selection.md).
// The overview holds `limit` stars. Before the ranking, some keep a place of their own (P1, P2): pinned stars, projects
// with open work, data stars, the stars dashboards read and memories saved in the last day that no rebuild has linked
// yet, at most SkyPlaces.Share(limit) of them, in that order. The ranking fills the rest: memories, notes and what a
// memory cites by a verified link first, then documents, themes and everything else; within each, most linked, then
// newest. Search and get read every readable star, whatever the cut, and say where the overview leaves one (P4).
[Collection(SharedStateCollection.Name)]
public sealed class SkySelectionTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    const int Limit = 8;

    sealed record Household(SyntheticRelationshipSource Source, DiscoveryRecord[] Linked, DiscoveryRecord JustSaved,
        DiscoveryRecord Glucose, DiscoveryRecord Steps, DiscoveryRecord Project, DiscoveryRecord Work, Guid WorkId, MemoryLogins Who);

    // Nine linked memories in a chain (two links each, the ends one; the fourth also cites the steps star), a memory
    // saved a minute ago that no rebuild has linked yet, a data star no memory cites (Alex's glucose), a data star one
    // memory cites (Sam's steps), a project with no members but one work item still to do (a native memory's star, its
    // work read from the memory tables at each read): fourteen readable stars for eight places, four of them kept.
    async Task<Household> Fictional()
    {
        var now = DateTimeOffset.UtcNow;
        DiscoveryRecord Memory(int i) => SyntheticRelationshipSource.New("notes", "memory", "notes") with
        {
            Title = $"Fictional memory {i}", CreatedAt = now.AddDays(-30 + i), ModifiedAt = now.AddDays(-30 + i),
        };
        var glucose = SyntheticRelationshipSource.New(CatalogStars.Provider, "record", CatalogStars.DataAccount("cgm"))
            with { Title = "Alex · Glucose", ModifiedAt = now.AddMinutes(-5) };
        var steps = SyntheticRelationshipSource.New(CatalogStars.Provider, "record", CatalogStars.DataAccount("steps"))
            with { Title = "Sam · Steps", ModifiedAt = now.AddMinutes(-2), CreatedAt = now.AddMinutes(-2) };
        var project = SyntheticRelationshipSource.New("notes", "project", "notes") with { Title = "Garden plan", ModifiedAt = now.AddDays(-1) };
        var chain = Enumerable.Range(0, 9).Select(Memory).ToArray();
        for (var i = 0; i < chain.Length - 1; i++)
            chain[i] = chain[i] with { References = [new(chain[i + 1].Key, null, $"memory {i + 1}")] };
        chain[3] = chain[3] with { References = [.. chain[3].References, new(steps.Key, null, "steps")] };
        var justSaved = SyntheticRelationshipSource.New("notes", "memory", "notes") with
        {
            Title = "Fictional memory saved just now", CreatedAt = now.AddMinutes(-1), ModifiedAt = now.AddMinutes(-1),
        };
        // The work item is a real native memory, so the read finds its work (memory.work's memory_work) as the app's does.
        var who = await MemoryLogins.Make(fixture.Source, "sky-" + Guid.NewGuid().ToString("N")[..8]);
        await Scoped.Mode(fixture.Source, "off");
        var item = (await new MemoryStore(fixture.Source).CreateWork(who.Alex, new("DEMO: weed the fictional garden beds.", Scope: "shared", Project: "sky-selection-garden"),
            "task", null, null, null, MemoryLogins.Mcp, default)).Write.Id;
        var work = SyntheticRelationshipSource.New("notes", "memory", "notes") with
        {
            Key = MemoryStars.Key("household", item), Scope = "shared", Title = "DEMO: weed the fictional garden beds.", Url = null,
            CreatedAt = now.AddMinutes(-3), ModifiedAt = now.AddMinutes(-3),
            References = [new(project.Key, null, "memory:project-membership", "In project", "in_project", true, "verified", 1, true)],
        };
        var source = new SyntheticRelationshipSource();
        source.Records.AddRange([.. chain, justSaved, glucose, steps, project, work]);
        return new(source, chain, justSaved, glucose, steps, project, work, item, who);
    }

    sealed record Sky(GraphPage Page, Household Household, RelationshipEngine Engine, Guid Principal)
    {
        public Task<(GraphPage Page, IReadOnlyList<DiscoveryRecord> Shown)> Read(GraphQuery? query = null, IReadOnlyList<string>? known = null,
            SkyAsks? asks = null, TimeSpan? freshness = null) =>
            Engine.ReadSnapshot(Principal, freshness ?? TimeSpan.FromHours(1), Limit, new HashSet<string>(), _ => true,
                knownNodeIds: known, query: query, asks: asks is null ? null : (_, _) => Task.FromResult(asks));
    }

    async Task<Sky> Overview()
    {
        var principal = await new Principals(fixture.Source).System(Principals.GraphName, default);
        // Each fact reads its own household: the previous one's stars and links go first.
        await using (var clear = fixture.Source.CreateCommand(
            "DELETE FROM relationships; DELETE FROM resources WHERE relationship_snapshot IS NOT NULL"))
            await clear.ExecuteNonQueryAsync();
        var household = await Fictional();
        var engine = new RelationshipEngine(fixture.Db, household.Source) { Work = true };
        await engine.Refresh(principal);
        var (page, _) = await engine.ReadSnapshot(principal, TimeSpan.FromHours(1), Limit, new HashSet<string>(), _ => true);
        return new(page, household, engine, principal);
    }

    static bool On(GraphPage page, DiscoveryRecord record) => page.nodes.Any(n => n.id == record.Key.GraphId);
    static string[] Ids(GraphPage page) => [.. page.nodes.Select(n => n.id).Order(StringComparer.Ordinal)];

    // Today's rule 4, with the kept places (P1, P2) before it: the page is bounded, says so, and what it leaves out is
    // still read by get and search.
    [PostgresFact] public async Task A_dense_sky_is_bounded_and_get_and_search_still_read_what_it_leaves_out()
    {
        var sky = await Overview();
        var (overview, household) = (sky.Page, sky.Household);
        Assert.Equal(Limit, overview.nodes.Count);
        // The chain's two ends, one link each and older, are the least linked memories: the ranking leaves them out.
        Assert.False(On(overview, household.Linked[0]));
        Assert.False(On(overview, household.Linked[8]));
        // The page says it is bounded, how many it left out and how many places it kept.
        Assert.Contains(overview.issues, i => i.reason.Contains($"Showing {Limit} of 14 ") && i.reason.Contains(" 4 of its places are kept "));
        // Off the overview is not off the map: get and search still read both.
        foreach (var star in new[] { household.Linked[0], household.Linked[8] })
        {
            var (got, _) = await sky.Read(new GraphQuery("get", star.Key.GraphId));
            Assert.Equal(star.Key.GraphId, Assert.Single(got.nodes).id);
            var (found, _) = await sky.Read(new GraphQuery("search", star.Title));
            Assert.Equal(star.Key.GraphId, found.nodes[0].id);
        }
    }

    // Within the places the ranking fills, links outrank recency: the work item, newest with one link, waits behind older
    // memories with two; and the same snapshot serves the same overview, star for star.
    [PostgresFact] public async Task Within_the_ranked_places_links_outrank_recency_and_the_order_is_deterministic()
    {
        var sky = await Overview();
        var (overview, household) = (sky.Page, sky.Household);
        Assert.False(On(overview, household.Work));
        // The most linked memory and the newest three with two links fill the four ranked places.
        Assert.All(new[] { household.Linked[3], household.Linked[7], household.Linked[6], household.Linked[5] }, m => Assert.True(On(overview, m)));
        Assert.All(new[] { household.Linked[1], household.Linked[2], household.Linked[4] }, m => Assert.False(On(overview, m)));
        var (again, _) = await sky.Read();
        Assert.Equal(overview.nodes.Select(n => n.id), again.nodes.Select(n => n.id));
    }

    // P1: a dense sky keeps a place for every data star, cited or not, and for a project with open work. Once its work is
    // done the project waits for its rank, at the next read and with no rebuild, and nothing else on the page moves but
    // the one memory that takes its place.
    [PostgresFact] public async Task A_dense_sky_keeps_a_place_for_each_data_star_and_a_project_with_open_work()
    {
        var sky = await Overview();
        var (overview, household) = (sky.Page, sky.Household);
        Assert.True(On(overview, household.Glucose));
        Assert.True(On(overview, household.Steps));
        Assert.True(On(overview, household.Project));
        Assert.Equal(Limit, overview.nodes.Count);
        await new MemoryStore(fixture.Source).UpdateWork(household.Who.Alex, household.WorkId, null, "done", null, false, "DEMO: the beds are weeded.", null, MemoryLogins.Mcp, default);
        var (done, _) = await sky.Read();
        Assert.False(On(done, household.Project));
        Assert.Equal(Limit, done.nodes.Count);
        Assert.Equal(Ids(overview).Except([household.Project.Key.GraphId]).Append(household.Linked[4].Key.GraphId).Order(StringComparer.Ordinal), Ids(done));
        // And a further read serves the same.
        Assert.Equal(Ids(done), Ids((await sky.Read()).Page));
    }

    // P2: a memory saved in the last day keeps a place until a rebuild links it; once linked it competes by its links.
    [PostgresFact] public async Task A_memory_saved_in_the_last_day_is_on_the_overview_before_any_rebuild_links_it()
    {
        var sky = await Overview();
        var (overview, household) = (sky.Page, sky.Household);
        Assert.True(On(overview, household.JustSaved));
        // A rebuild links it from the chain's end: one link, so the ranking now leaves it out, and the end, with two
        // links and the newest of them, takes a ranked place.
        household.Source.Replace(household.Linked[8] with
        {
            References = [new(household.JustSaved.Key, null, "saved just now")], Revision = "2", RetrievedAt = DateTimeOffset.UtcNow,
        });
        await sky.Engine.Refresh(sky.Principal);
        var (linked, _) = await sky.Read();
        Assert.False(On(linked, household.JustSaved));
        Assert.True(On(linked, household.Linked[8]));
        Assert.Equal(Limit, linked.nodes.Count);
        Assert.Equal(Ids(linked), Ids((await sky.Read()).Page));
    }

    // P1's order when the share is full: pins first, then projects with open work and data stars; a star a dashboard reads
    // and the memory saved just now then wait for their rank. Asked of nothing, the overview is as before.
    [PostgresFact] public async Task A_full_share_keeps_pins_first_and_a_dashboards_star_waits_for_its_rank()
    {
        var sky = await Overview();
        var household = sky.Household;
        var (asked, _) = await sky.Read(asks: new([household.Linked[0].Key.GraphId], [household.Linked[8].Key.GraphId]));
        Assert.True(On(asked, household.Linked[0]));
        Assert.All(new[] { household.Project, household.Glucose, household.Steps }, s => Assert.True(On(asked, s)));
        Assert.False(On(asked, household.Linked[8]));
        Assert.False(On(asked, household.JustSaved));
        Assert.Equal(Limit, asked.nodes.Count);
        // A star a dashboard reads keeps a place while the share has room: no pin, so it takes the pin's.
        var (board, _) = await sky.Read(asks: new([], [household.Linked[8].Key.GraphId]));
        Assert.True(On(board, household.Linked[8]));
        Assert.False(On(board, household.JustSaved));
        // A pin or a dashboard naming a star this reader is not served keeps nothing for it.
        var (unknown, _) = await sky.Read(asks: new(["notes:notes:no-such-star"], []));
        Assert.Equal(Ids(sky.Page), Ids(unknown));
    }

    // P4: the map says why. A search, get or neighbours answer gives a star the overview leaves out its place in the
    // overview's order; an overview names, for each star it was asked about (a known id) and does not hold, the gate it
    // stopped at; a get that finds nothing does too. A star the reader is not served is named nowhere.
    [PostgresFact] public async Task The_map_names_the_gate_and_the_place_that_left_a_star_out()
    {
        var sky = await Overview();
        var household = sky.Household;
        var end = household.Linked[0].Key.GraphId;
        var (overview, _) = await sky.Read(known: [end, household.Linked[3].Key.GraphId, "notes:notes:no-such-star"]);
        Assert.Null(overview.nodes.Single(n => n.id == household.Linked[3].Key.GraphId).place);
        var ranked = Assert.Single(overview.absent!, a => a.id == end);
        Assert.Equal("ranked", ranked.gate);
        Assert.InRange(ranked.rank!.Value, Limit + 1, 14);
        Assert.Single(overview.absent!);
        // The same place on a search's match and on a get.
        var (found, _) = await sky.Read(new GraphQuery("search", household.Linked[0].Title));
        Assert.Equal(new GraphPlace(ranked.rank.Value, 14, Limit), found.nodes[0].place);
        var (got, _) = await sky.Read(new GraphQuery("get", end));
        Assert.Equal(new GraphPlace(ranked.rank.Value, 14, Limit), Assert.Single(got.nodes).place);
        Assert.Null(got.absent);
        // A star on the overview has no place in any answer.
        var (held, _) = await sky.Read(new GraphQuery("get", household.Glucose.Key.GraphId));
        Assert.Null(Assert.Single(held.nodes).place);
        // A star no rebuild confirmed within the window is stale; one never served is named nowhere. Graph ids only.
        var (stale, _) = await sky.Read(new GraphQuery("get", end), freshness: TimeSpan.FromSeconds(1));
        Assert.Empty(stale.nodes);
        Assert.Equal(new GraphAbsent(end, "stale"), Assert.Single(stale.absent!));
        var (none, _) = await sky.Read(new GraphQuery("get", "notes:notes:no-such-star"));
        Assert.Null(none.absent);
        Assert.DoesNotContain(household.Linked[0].Title, JsonSerializer.Serialize(overview.absent));
    }

    // What the household asks its sky to keep is read through the dashboards' own functions, for the app's login or a
    // harness only: its pins, oldest first, and each dashboard's newest stars. Another login reads nothing extra.
    [PostgresFact] public async Task The_host_reads_pins_and_dashboard_stars_for_the_app_and_harnesses_only()
    {
        var s = fixture.Source;
        var who = await MemoryLogins.Make(s, "sky-asks");
        await Scoped.Mode(s, "off");
        var store = new DashboardStore(s);
        var graph = await new Principals(s).System(Principals.GraphName, default);
        const string pin = "notes:notes:sky-asks-pinned", read = "notes:notes:sky-asks-read";
        var draft = new DashboardDraft("DEMO sky asks", "", "<p>DEMO</p>", [new("week", "memories", null!)], "First version.");
        Assert.Null(draft.Problem());
        await store.SetPin(who.App, pin, true, default);
        var (board, _) = await store.Save(who.House, null, null, draft, [new(read, "Fictional star")], "First version.", default);
        try
        {
            foreach (var reader in new[] { who.App, who.House })
            {
                var asks = await RelationshipHost.Asks(fixture.Db, reader, [], default);
                Assert.Contains(pin, asks.Pins);
                Assert.Contains(read, asks.Dashboards);
            }
            Assert.Same(SkyAsks.None, await RelationshipHost.Asks(fixture.Db, graph, [], default));
        }
        finally
        {
            await store.SetPin(who.App, pin, false, default);
            await store.Delete(who.House, board, "DEMO sky asks", default);
        }
    }
}

// SkyPlaces on its own: the share, the order of the kept places when it is full, and what never keeps a place.
public sealed class SkyPlacesTests
{
    static readonly DateTimeOffset Now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
    static DiscoveryRecord Star(string id, string kind = "memory", string provider = "notes", string account = "notes", int daysAgo = 30) =>
        new(new("fixture", provider, account, id), "private", kind, $"Fictional {kind} {id}", null, "1", Now.AddDays(-daysAgo), Now, [],
            CreatedAt: Now.AddDays(-daysAgo));
    static DiscoveredLink Link(DiscoveryRecord a, DiscoveryRecord b, string type = "references") =>
        new(a.Key, b.Key, type, type, "verified", "native", [], "1", "1", null);
    static string[] Ids(IEnumerable<DiscoveryRecord> records) => [.. records.Select(r => r.Key.ExternalId)];

    [Fact] public void The_share_is_eighty_of_three_hundred_and_never_more_than_half()
    {
        Assert.Equal(80, SkyPlaces.Share(300));
        Assert.Equal(80, SkyPlaces.Share(500));
        Assert.Equal(50, SkyPlaces.Share(100));
        Assert.Equal(4, SkyPlaces.Share(8));
        Assert.Equal(0, SkyPlaces.Share(1));
    }

    [Fact] public void A_full_share_keeps_pins_then_projects_with_open_work_then_data_then_dashboards_then_new_memories()
    {
        var memories = Enumerable.Range(0, 20).Select(i => Star($"m{i}", daysAgo: 40 - i)).ToList();
        var links = new List<DiscoveredLink>();
        for (var i = 1; i < memories.Count; i++) links.Add(Link(memories[i], memories[i - 1]));
        var working = Star("p-open", "project");
        var finished = Star("p-done", "project");
        var empty = Star("p-empty", "project");
        var open = Star("w-open") with { Work = new("task", "active", null) };
        var done = Star("w-done") with { Work = new("task", "done", null) };
        links.AddRange([Link(open, working, "in_project"), Link(done, finished, "in_project")]);
        var data = Star("d1", "record", CatalogStars.Provider, CatalogStars.DataAccount("cgm"));
        var fresh = Star("new", daysAgo: 0) with { CreatedAt = Now.AddHours(-2) };
        var replaced = (Star("old-new", daysAgo: 0) with { CreatedAt = Now.AddHours(-2) }) with { ReplacedBy = "notes:notes:new" };
        var hidden = Star("hidden-data", "record", CatalogStars.Provider, CatalogStars.DataAccount("off"));
        DiscoveryRecord[] listed = [.. memories, open, done, working, finished, empty, data, fresh, replaced, hidden];
        var ranked = listed.Reverse().ToArray();
        bool Shows(string provider) => true;
        var asks = new SkyAsks([memories[0].Key.GraphId], [memories[1].Key.GraphId]);
        // Room for every kept star: limit 20, share 10.
        var (order, kept) = SkyPlaces.Overview(ranked, links, asks, 20, Now, Shows);
        Assert.Equal(["m0", "p-open", "hidden-data", "d1", "m1", "new"], Ids(order.Take(kept)));
        // A finished project, one with no work and a replaced memory saved today keep nothing; nor does a provider not shown.
        var (narrow, keptNarrow) = SkyPlaces.Overview(ranked, links, asks, 20, Now, p => p != CatalogStars.Provider);
        Assert.Equal(["m0", "p-open", "m1", "new"], Ids(narrow.Take(keptNarrow)));
        // Share 3 (limit 6): pins, then projects with open work, then the first data star in the ranking's order.
        var (full, keptFull) = SkyPlaces.Overview(ranked, links, asks, 6, Now, Shows);
        Assert.Equal(["m0", "p-open", "hidden-data"], Ids(full.Take(keptFull)));
        // Every star is still in the order, once; the rest in the ranking's own order.
        Assert.Equal(ranked.Length, full.Count);
        Assert.Equal(Ids(ranked.Where(r => !Ids(full.Take(3)).Contains(r.Key.ExternalId))), Ids(full.Skip(3)));
        // The same input gives the same order.
        Assert.Equal(Ids(full), Ids(SkyPlaces.Overview(ranked, links, asks, 6, Now, Shows).Order));
    }

    [Fact] public void An_overview_that_holds_every_star_is_the_ranking_itself()
    {
        var ranked = new[] { Star("a"), Star("b", "project"), Star("d", "record", CatalogStars.Provider, CatalogStars.DataAccount("cgm")) };
        var (order, kept) = SkyPlaces.Overview(ranked, [], new(["notes:notes:b"], []), 3, Now, _ => true);
        Assert.Equal(0, kept);
        Assert.Same(ranked, order);
    }
}
