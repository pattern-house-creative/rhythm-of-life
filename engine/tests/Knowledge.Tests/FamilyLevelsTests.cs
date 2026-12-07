using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Cli;
using Knowledge.Mcp;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using Npgsql;

namespace Knowledge.Tests;

// The three levels (docs/dev/family-accounts.md sections 4 (f), 5 and 7; migration 127): with memory scopes on a person's
// new dashboard lands Private; Share with Household shares exactly the version its owner saw, read as its owner and
// nothing else of the owner's, and Make private takes it back at the next read; Make it mine makes a memory or a
// dashboard nobody wrote one person's, once, and tells the others for 14 days; a Private dashboard shared with guests
// reads as its sharer. With scopes off every step is refused and nothing lands or reads differently. Two fictional adults
// (alex and sam), the household's own client and the app's login; every text is DEMO.
public sealed class FamilyLevelsTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    static readonly MemoryCall Mcp = MemoryLogins.Mcp;
    NpgsqlDataSource S => fixture.Source;
    DashboardStore Dashboards => new(S);
    MemoryStore Memories => new(S);
    ShareStore Shares => new(S);

    async Task<MemoryLogins> On(string tag)
    {
        var who = await MemoryLogins.Make(S, tag);
        await Scoped.Mode(S, "on");
        await MemoryLogins.Family(S);
        return who;
    }
    Task<object?> Scalar(string sql, params (string, object?)[] args) => Scoped.Scalar(S, sql, args);

    // A dashboard that names no star (it reads agent sessions), so where it lands is the landing rule's alone.
    static DashboardDraft Draft(string title, IReadOnlyList<DashboardWrite>? writes = null) =>
        new(title, "", $"<p>DEMO {title}</p>", [new("agents", "sessions", null!)], "First version.", writes);
    async Task<Guid> Board(Guid by, string title, IReadOnlyList<DashboardWrite>? writes = null) =>
        (await Dashboards.Save(by, null, null, Draft(title, writes), [], "First version.", default)).Id;
    async Task<int> Next(Guid by, Guid board, string title) =>
        (await Dashboards.Save(by, board, null, Draft(title), [], "Next version.", default)).Version;
    static JsonObject Parsed(string json) => JsonNode.Parse(json)!.AsObject();
    async Task<JsonObject?> Read(Guid by, Guid board, int? version = null) =>
        await Dashboards.Get(by, board, version, false, default) is { } found ? Parsed(found) : null;
    async Task<bool> Lists(Guid by, Guid board) =>
        JsonNode.Parse(await Dashboards.List(by, default))!.AsArray().Any(d => (string?)d!["id"] == board.ToString());
    async Task<string> Subject(Guid board) => (string)(await Scalar("SELECT subject_id FROM dashboards WHERE id=@d", ("d", board)))!;
    async Task<string> Refused(Func<Task> act) => (await Assert.ThrowsAsync<PostgresException>(act)).SqlState;
    async Task<long> Events(string evt, Guid board) => (long)(await Scalar(
        "SELECT count(*) FROM admin_events WHERE event=@e AND detail->>'dashboard'=@d", ("e", evt), ("d", board.ToString())))!;

    [PostgresFact] public async Task With_scopes_off_nothing_lands_or_reads_differently_and_every_level_step_is_refused()
    {
        var who = await MemoryLogins.Make(S, "levels-off");
        await Scoped.Mode(S, "off");
        var board = await Board(who.Alex, "DEMO · off");
        Assert.Equal("household", await Subject(board));
        var read = (await Read(who.Sam, board))!;
        foreach (var field in new[] { "level", "owner", "household", "moved", "readAs" }) Assert.False(read.ContainsKey(field), field);
        Assert.Equal("22023", await Refused(() => Dashboards.ShareHousehold(who.Alex, board, 1, default)));
        Assert.Equal("22023", await Refused(() => Dashboards.MakePrivate(who.Alex, board, default)));
        var memory = (await Memories.Create(who.House, new("DEMO: the fictional bins go out on Tuesday."), Mcp, default)).Id;
        Assert.Equal("scopes_off", await MemoryLogins.Refused(() => Memories.MakePrivate(who.Alex, memory, null, Mcp, default)));
        Assert.Equal("[]", await Dashboards.Moves(who.Alex, default));
        // Feeds read as the caller, as before; a guest's share reads as the household's app login, as 122 and 125 do.
        Assert.Equal(who.Alex, (await Dashboards.Feeds(who.Alex, board, null, default))!.Value.Reader);
        Assert.Equal(who.App, await Scalar("SELECT share_reader()"));
        Assert.Equal(0L, await Scalar("SELECT count(*) FROM dashboard_household_shares WHERE dashboard_id=@d", ("d", board)));
        Assert.Equal(0L, await Scalar("SELECT count(*) FROM private_moves WHERE memory_id=@m", ("m", memory)));
    }

    // A new dashboard lands Private; its owner shares it with the Household by the version they saw
    // and takes it back; the other adult sees exactly that version, its feeds read as its owner, never anything else of
    // it; a newer version waits for the owner's confirm; every dashboard says its level.
    [PostgresFact] public async Task A_new_dashboard_lands_private_and_the_household_reads_only_the_version_its_owner_shares()
    {
        var who = await On("levels-share");
        var board = await Board(who.Alex, "DEMO · Alex's week");
        Assert.Equal("alex", await Subject(board));
        var mine = (await Read(who.Alex, board))!;
        Assert.Equal(("private", "alex"), ((string?)mine["level"], (string?)mine["owner"]));
        Assert.Null(mine["household"]);
        foreach (var other in new[] { who.Sam, who.House, who.App })
        {
            Assert.Null(await Read(other, board));
            Assert.False(await Lists(other, board));
            Assert.Null(await Dashboards.Feeds(other, board, null, default));
        }
        // One that writes the household's log is the household's, as before; a starter page too; a memory lands Private.
        var family = await Board(who.Alex, "DEMO · Family checks", [new("check", "log", Log: "demo-checks", Subject: "household", Append: true)]);
        Assert.Equal("household", await Subject(family));
        Assert.Equal("household", (string?)(await Read(who.Sam, family))!["level"]);
        Assert.Equal("22023", await Refused(() => Dashboards.MakePrivate(who.Alex, family, default)));
        Assert.Equal("household", await Subject(family));
        var starter = Parsed((string)(await Scalar("SELECT save_dashboard(@p,NULL,NULL,@v::jsonb,ARRAY[]::text[])::text", ("p", who.Alex),
            ("v", """{"title":"DEMO · starter","description":"","html":"<p>DEMO</p>","feeds":[{"name":"agents","kind":"sessions"}],"stars":[],"note":"First version.","household":true}""")))!);
        Assert.Equal("household", await Subject(Guid.Parse((string)starter["id"]!)));
        Assert.Equal("alex", (await Memories.Create(who.Alex, new("DEMO: Alex's own fictional note."), Mcp, default)).Subject);

        // Shared with the Household by the version Alex saw: Sam and the household view read exactly it, as its owner.
        var shared = Parsed(await Dashboards.ShareHousehold(who.Alex, board, 1, default));
        Assert.Equal(("household", "shared", 1), ((string?)shared["level"], (string?)shared["how"], (int?)shared["householdVersion"]));
        Assert.Equal("unchanged", (string?)Parsed(await Dashboards.ShareHousehold(who.Alex, board, 1, default))["how"]);
        var alexReader = (Guid)(await Scalar("SELECT person_reader('alex')"))!;
        Assert.Equal((true, "alex", true), ((bool)(await Scalar("SELECT terminal FROM principals WHERE id=@p", ("p", alexReader)))!,
            (string)(await Scalar("SELECT person_id FROM principals WHERE id=@p", ("p", alexReader)))!, true));
        foreach (var other in new[] { who.Sam, who.House })
        {
            var seen = (await Read(other, board))!;
            Assert.Equal(("owner", 1, 1, "household", "alex"), ((string?)seen["readAs"], (int?)seen["version"], (int?)seen["latest"],
                (string?)seen["level"], (string?)seen["owner"]));
            Assert.Empty(seen["stars"]!.AsArray());
            Assert.Empty(seen["writes"]!.AsArray());
            Assert.True(await Lists(other, board));
            var feeds = (await Dashboards.Feeds(other, board, null, default))!.Value;
            Assert.Equal((alexReader, 1), (feeds.Reader, feeds.Version));
            // Never on the map or in search, where its owner's star would lead on to its sources.
            Assert.True((bool)(await Scalar("SELECT dashboard_household_reads(@p,@d,1)", ("p", other), ("d", board)))!);
        }
        Assert.False((bool)(await Scalar("SELECT dashboard_household_reads(@p,@d,1)", ("p", who.Alex), ("d", board)))!);
        // A newer version waits for Alex's confirm: Sam keeps reading version 1, and never reads 2 by name.
        Assert.Equal(2, await Next(who.Alex, board, "DEMO · Alex's week, v2"));
        Assert.Equal(2, (int?)(await Read(who.Alex, board))!["household"]!["waiting"]);
        Assert.Equal(1, (int?)(await Read(who.Sam, board))!["version"]);
        Assert.Null(await Read(who.Sam, board, 2));
        Assert.Equal(1, (await Dashboards.Feeds(who.Sam, board, null, default))!.Value.Version);
        // Sam reads it, and changes nothing of it: not its versions, layout, level or shares.
        Assert.Equal("42501", await Refused(() => Next(who.Sam, board, "DEMO · taken")));
        Assert.Equal("42501", await Refused(() => Dashboards.SaveLayout(who.Sam, board, 2, null, DashboardLayout.PageAlone, "Arranged.", default)));
        Assert.Equal("P0002", await Refused(() => Dashboards.ShareHousehold(who.Sam, board, 2, default)));
        Assert.Equal("P0002", await Refused(() => Dashboards.MakePrivate(who.Sam, board, default)));
        Assert.Equal("42501", await Refused(() => Dashboards.Delete(who.Sam, board, "DEMO · Alex's week", default)));
        // Only one of its versions is shared, and once shared only the newest is confirmed; then the Household reads it.
        Assert.Equal("22023", await Refused(() => Dashboards.ShareHousehold(who.Alex, board, 9, default)));
        Assert.Equal(3, await Next(who.Alex, board, "DEMO · Alex's week, v3"));
        Assert.Equal("55000", await Refused(() => Dashboards.ShareHousehold(who.Alex, board, 2, default)));
        Assert.Equal("confirmed", (string?)Parsed(await Dashboards.ShareHousehold(who.Alex, board, 3, default))["how"]);
        Assert.Equal(3, (int?)(await Read(who.Sam, board))!["version"]);
        Assert.Null(await Read(who.Sam, board, 1));
        Assert.Null(await Read(who.Sam, board, 2));

        // Make private takes it back: the Household's next read finds nothing.
        Assert.Equal("unshared", (string?)Parsed(await Dashboards.MakePrivate(who.Alex, board, default))["how"]);
        foreach (var other in new[] { who.Sam, who.House })
        {
            Assert.Null(await Read(other, board));
            Assert.False(await Lists(other, board));
            Assert.Null(await Dashboards.Feeds(other, board, null, default));
        }
        Assert.Equal("private", (string?)(await Read(who.Alex, board))!["level"]);
        Assert.Equal("unchanged", (string?)Parsed(await Dashboards.MakePrivate(who.Alex, board, default))["how"]);
        Assert.Equal((1L, 1L, 1L), (await Events("household_shared", board), await Events("household_confirmed", board), await Events("household_unshared", board)));
    }

    // Each adult moves one thing they wrote and one thing nobody wrote to Private, and the other
    // stops seeing it at the next read; the others are told for 14 days.
    [PostgresFact] public async Task Each_adult_makes_private_what_they_wrote_and_makes_theirs_what_nobody_wrote()
    {
        var who = await On("levels-mine");
        // Written by nobody: the household view's memory and dashboard.
        var memory = (await Memories.Create(who.House, new("DEMO: the fictional spare key is in the blue tin.", Scope: "shared"), Mcp, default)).Id;
        var board = await Board(who.House, "DEMO · Household meals");
        Assert.Equal("household", await Subject(board));
        Assert.NotNull(await Memories.Get(who.Sam, memory, default));

        // Alex makes the memory hers: her author, her Private; Sam's next read finds nothing.
        var mine = await Memories.MakePrivate(who.Alex, memory, 1, Mcp, default);
        Assert.Equal(("alex", "private", true, 2), (mine.Subject, mine.Scope, mine.MadeMine, mine.Revision));
        Assert.Equal("alex", await Scalar("SELECT author_id FROM memories WHERE id=@m", ("m", memory)));
        Assert.Null(await Memories.Get(who.Sam, memory, default));
        Assert.Null(await Memories.Get(who.House, memory, default));
        Assert.Equal("true", await Scalar("SELECT detail->>'madeMine' FROM memory_events WHERE memory_id=@m AND event='unshared'", ("m", memory)));
        Assert.True((await Memories.MakePrivate(who.Alex, memory, null, Mcp, default)).Unchanged);
        // Sam makes the dashboard his: his Private, Alex's next read finds nothing.
        var taken = Parsed(await Dashboards.MakePrivate(who.Sam, board, default));
        Assert.Equal(("mine", "private", "sam"), ((string?)taken["how"], (string?)taken["level"], (string?)taken["owner"]));
        Assert.Null(await Read(who.Alex, board));
        Assert.Equal("sam", (string?)(await Read(who.Sam, board))!["moved"]!["by"]);
        Assert.Equal("P0002", await Refused(() => Dashboards.MakePrivate(who.Alex, board, default)));

        // Each is told of the other's move with its title, never of their own.
        var toAlex = JsonNode.Parse(await Dashboards.Moves(who.Alex, default))!.AsArray();
        var toSam = JsonNode.Parse(await Dashboards.Moves(who.Sam, default))!.AsArray();
        Assert.Contains(toAlex, m => (string?)m!["kind"] == "dashboard" && (string?)m["by"] == "sam" && (string?)m["title"] == "DEMO · Household meals");
        Assert.DoesNotContain(toAlex, m => (string?)m!["by"] == "alex");
        Assert.Contains(toSam, m => (string?)m!["kind"] == "memory" && (string?)m["by"] == "alex" && (string?)m["title"] == "DEMO: the fictional spare key is in the blue tin.");
        Assert.DoesNotContain(toSam, m => (string?)m!["by"] == "sam");
        Assert.Contains(JsonNode.Parse(await Dashboards.Moves(who.House, default))!.AsArray(), m => (string?)m!["by"] == "alex");
        Assert.Equal(2L, await Scalar("SELECT count(*) FROM admin_events WHERE event='made_private' AND detail->>'how'='mine' AND detail->>'id' IN (@m,@d)",
            ("m", memory.ToString()), ("d", board.ToString())));

        // What each wrote goes back to its author's Private: Alex's Family memory, Sam's Household dashboard.
        var hers = (await Memories.Create(who.Alex, new("DEMO: Alex's fictional plan for the garden.", Scope: "shared"), Mcp, default)).Id;
        var back = await Memories.MakePrivate(who.Alex, hers, null, Mcp, default);
        Assert.Equal(("alex", false), (back.Subject, back.MadeMine));
        Assert.Null(await Memories.Get(who.Sam, hers, default));
        var his = await Board(who.House, "DEMO · Sam's household list");
        await Next(who.Sam, his, "DEMO · Sam's revision");
        Assert.False((bool)(await Read(who.Sam, his))!["privateMove"]!["notice"]!);
        Assert.Null((await Read(who.Alex, his))!["privateMove"]);
        Assert.Equal("42501", await Refused(() => Dashboards.MakePrivate(who.Alex, his, default)));
        Assert.Equal("taken_back", (string?)Parsed(await Dashboards.MakePrivate(who.Sam, his, default))["how"]);
        Assert.Null(await Read(who.Alex, his));
        // A memory someone wrote is never made another's: its author takes it back.
        var sams = (await Memories.Create(who.Sam, new("DEMO: Sam's fictional bike route.", Scope: "shared"), Mcp, default)).Id;
        Assert.Equal("forbidden", await MemoryLogins.Refused(() => Memories.MakePrivate(who.Alex, sams, null, Mcp, default)));

        // After 14 days a move keeps who and when, not its title, and is no longer told.
        await Scoped.Execute(S, "UPDATE private_moves SET at=at-interval '15 days' WHERE memory_id=@m OR dashboard_id=@d", ("m", memory), ("d", board));
        await Dashboards.Moves(who.Sam, default);
        Assert.Equal(0L, await Scalar("SELECT count(*) FROM private_moves WHERE (memory_id=@m OR dashboard_id=@d) AND title IS NOT NULL", ("m", memory), ("d", board)));
        Assert.DoesNotContain(JsonNode.Parse(await Dashboards.Moves(who.Sam, default))!.AsArray(), m => (string?)m!["kind"] == "memory" && (string?)m["by"] == "alex"
            && (string?)m["title"] == "DEMO: the fictional spare key is in the blue tin.");
        // And the mover shares it back: the Household reads it again.
        await Memories.Share(who.Alex, memory, "shared", null, Mcp, default);
        Assert.NotNull(await Memories.Get(who.Sam, memory, default));
    }

    // A Private dashboard shared with guests reads as its sharer (docs/dev/sharing.md, The engine decides): the door's
    // reader is its owner's own login, made when first needed, which holds no token; a share made from the shared Household view uses
    // the household app login, even if another screen has its own app login.
    [PostgresFact] public async Task A_private_dashboard_shared_with_guests_reads_as_its_sharer()
    {
        var who = await On("levels-guests");
        var door = await Scoped.Principal(S, "levels-door-" + Guid.NewGuid().ToString("N")[..6], "share-door");
        var ends = DateTimeOffset.UtcNow.AddDays(7);
        // Alex shares her Private dashboard from her own signed-in session (126's share_owner); the household view shares
        // the Household's.
        var session = await Scoped.Principal(S, "levels-session-" + Guid.NewGuid().ToString("N")[..6], "app", "alex");
        async Task<Guid> Shared(Guid sharer, Guid board, string email) =>
            Guid.Parse((string)(await Shares.Make(sharer, board, 1, [email], "Alex", ends, default))["id"]!);
        var mine = await Board(who.Alex, "DEMO · Alex's race plan");
        var share = await Shared(session, mine, "guest-one@example.invalid");
        Assert.Equal("guests", (string?)(await Read(who.Alex, mine))!["level"]);
        var opened = (await Shares.DoorOpen(door, share, "guest-one@example.invalid", "view", default))!;
        var reader = Guid.Parse((string)opened["reader"]!);
        Assert.Equal((true, "alex"), ((bool)(await Scalar("SELECT terminal FROM principals WHERE id=@p", ("p", reader)))!,
            (string)(await Scalar("SELECT person_id FROM principals WHERE id=@p", ("p", reader)))!));
        Assert.Equal(reader, await Scalar("SELECT share_reader(@s)", ("s", share)));
        // The engine reads the shared version and its feeds as Alex.
        Assert.NotNull(await Dashboards.Get(reader, mine, 1, true, default));
        Assert.Equal(reader, (await Dashboards.Feeds(reader, mine, 1, default))!.Value.Reader);
        // This share is made from the shared Household view. It keeps the household app reader when a newer screen login exists.
        var family = await Board(who.House, "DEMO · Family calendar");
        var familyShare = await Shared(who.App, family, "guest-two@example.invalid");
        await Scoped.Execute(S, "INSERT INTO principals(id,name,token_hash,role,screen) VALUES(@id,@n,@h,'app',true)",
            ("id", Guid.NewGuid()), ("n", "levels-screen-" + Guid.NewGuid().ToString("N")[..6]), ("h", Hashing.Hash(Principals.NewToken())));
        Assert.Equal(who.App.ToString(), (string?)(await Shares.DoorOpen(door, familyShare, "guest-two@example.invalid", "view", default))!["reader"]);
        Assert.Equal(who.App, await Scalar("SELECT share_reader()"));
        // With scopes off every share reads as the app login again.
        await Scoped.Mode(S, "off");
        try { Assert.Equal(who.App.ToString(), (string?)(await Shares.DoorOpen(door, share, "guest-one@example.invalid", "feeds", default))!["reader"]); }
        finally { await Scoped.Mode(S, "on"); }
    }

    [PostgresFact] public async Task Moving_a_household_board_preserves_only_the_movers_guest_share()
    {
        var who = await On("levels-move-guests");
        var door = await Scoped.Principal(S, "levels-move-door", "share-door");
        var alex = await Scoped.Principal(S, "levels-move-alex", "app", "alex");
        var sam = await Scoped.Principal(S, "levels-move-sam", "app", "sam");
        const string email = "visitor@example.invalid";
        var draft = Draft("DEMO · Household notes") with { Feeds = [new("notes", "memories", null!)] };
        foreach (var sharer in new[] { who.App, sam, alex })
        {
            var board = (await Dashboards.Save(who.House, null, null, draft, [], draft.Note, default)).Id;
            var share = Guid.Parse((string)(await Shares.Make(sharer, board, 1, [email], "DEMO", DateTimeOffset.UtcNow.AddDays(7), default))["id"]!);
            var opened = (await Shares.DoorOpen(door, share, email, "view", default))!;
            Assert.Equal("live", (string?)opened["state"]);
            var reader = Guid.Parse((string)opened["reader"]!);
            if (sharer == who.App) Assert.Equal(who.App, reader);
            else Assert.Equal(sharer == alex ? "alex" : "sam", await Scalar("SELECT person_id FROM principals WHERE id=@p", ("p", reader)));
            Assert.Equal(sharer == alex ? 0 : 1, (int?)(await Read(who.Alex, board))!["privateMove"]!["endingGuestShares"]);
            var expectedEnds = sharer == alex ? 0 : 1;
            Assert.Equal("55000", await Refused(() => Dashboards.MakePrivate(who.Alex, board, default, 1 - expectedEnds)));
            Assert.Equal("live", (string?)(await Shares.DoorOpen(door, share, email, "feeds", default))!["state"]);
            await Dashboards.MakePrivate(who.Alex, board, default, expectedEnds);
            var after = (await Shares.DoorOpen(door, share, email, "feeds", default))!;
            if (sharer == alex)
            {
                Assert.Equal("live", (string?)after["state"]);
                Assert.Equal(reader.ToString(), (string?)after["reader"]);
            }
            else
            {
                Assert.Equal("ended", (string?)after["state"]);
                Assert.Null(after["reader"]);
                var history = (await Shares.History(alex, share, null, null, default))["history"]!.AsArray();
                Assert.Contains(history, e => (string?)e!["event"] == "ended" && (string?)e["detail"]!["by"] == "alex");
            }
        }
    }

    [PostgresFact] public async Task A_registered_dispatch_board_stays_in_the_household_even_when_its_version_writes_no_log()
    {
        var who = await On("levels-dispatch");
        var board = await Board(who.House, "DEMO · Projects");
        var connection = Guid.NewGuid();
        await Scoped.Execute(S, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,managed_by,mode)
            VALUES(@c,'t3','runtime','household','DEMO T3','rhythm','operate');
            INSERT INTO dispatch_settings(connection_id,mode,board) VALUES(@c,'off',@d)
            """, ("c", connection), ("d", board));
        var refused = await Assert.ThrowsAsync<PostgresException>(() => Dashboards.MakePrivate(who.Alex, board, default));
        Assert.Equal("22023", refused.SqlState);
        Assert.Contains("Projects board", refused.MessageText);
        Assert.Equal("household", await Subject(board));
        Assert.NotNull(await Read(who.Sam, board));
    }

    [PostgresFact] public async Task Household_layout_is_pinned_and_only_readable_focus_stars_are_shown()
    {
        var who = await On("levels-layout");
        var board = await Board(who.Alex, "DEMO · Map");
        const string star = "demo:notes:alex";
        var layout = new DashboardLayout([new("page", "page", 0, 0, 6, 12), new("map", "map", 6, 0, 6, 12, new(Near: new(star)))]);
        async Task Arrange(DashboardLayout next, int revision) => await Scalar(
            "SELECT save_dashboard_layout(@p,@d,1,@r,@l::jsonb,'DEMO arrangement',@stars)",
            ("p", who.Alex), ("d", board), ("r", revision), ("l", next.ToJson()), ("stars", new[] { star }));
        await Arrange(layout, 0);
        await Scalar("SELECT share_dashboard_household(@p,@d,1,@stars)", ("p", who.Alex), ("d", board), ("stars", new[] { star }));
        var seen = (await Read(who.Sam, board))!;
        Assert.Null(seen["layout"]!["parts"]![1]!["focus"]);
        Assert.DoesNotContain(star, seen.ToJsonString());
        Assert.Equal(0, (int?)seen["layoutRevision"]);
        await Arrange(layout with { Parts = [layout.Parts[0] with { W = 8 }, layout.Parts[1] with { X = 8, W = 4 }] }, 1);
        var unchanged = (await Dashboards.Feeds(who.Sam, board, 1, default))!.Value.Layout;
        Assert.Equal(6, (int?)unchanged["layout"]!["parts"]![0]!["w"]);
        Assert.Null(unchanged["layoutNote"]);
        Assert.Null(unchanged["layoutSavedAt"]);
        // The owner can revoke by id even after losing access to the star.
        Assert.Null(await Read(who.Alex, board));
        Assert.Equal("unshared", (string?)Parsed(await Dashboards.MakePrivate(who.Alex, board, default))["how"]);
        Assert.Null(await Read(who.Sam, board));
    }

    // The same steps through the MCP tools a connected agent calls (share_with_household, make_private): the answer is the
    // engine's, and a step the caller may not take is refused in words, never a leak of whether the dashboard is there.
    [PostgresFact] public async Task A_connected_agent_shares_and_takes_back_a_dashboard_through_the_level_tools()
    {
        var who = await On("levels-mcp");
        var services = new ServiceCollection().AddSingleton(Dashboards).BuildServiceProvider();
        HarnessTools As(Guid principal) => new(new Retrieval(fixture.Db), new HarnessLogin(principal));
        var board = await Board(who.Alex, "DEMO · Alex's garden plan");
        Assert.False(await Lists(who.Sam, board));
        Assert.Contains("version", (await Assert.ThrowsAsync<McpException>(() => As(who.Alex).ShareWithHousehold(services, "dashboard", board))).Message);
        var shared = Parsed(await As(who.Alex).ShareWithHousehold(services, "dashboard", board, 1));
        Assert.Equal(("household", "shared"), ((string?)shared["level"], (string?)shared["how"]));
        Assert.True(await Lists(who.Sam, board));
        Assert.Equal("owner", (string?)(await Read(who.Sam, board))!["readAs"]);
        // Sam reads it through the share, but it is not his to take back, nor to share again.
        Assert.Equal("id names no dashboard you read",
            (await Assert.ThrowsAsync<McpException>(() => As(who.Sam).MakePrivate(services, "dashboard", board))).Message);
        Assert.Equal("id names no dashboard you read",
            (await Assert.ThrowsAsync<McpException>(() => As(who.Sam).ShareWithHousehold(services, "dashboard", board, 1))).Message);
        Assert.Equal("unshared", (string?)Parsed(await As(who.Alex).MakePrivate(services, "dashboard", board))["how"]);
        Assert.False(await Lists(who.Sam, board));
        Assert.Null(await Read(who.Sam, board));
        Assert.Equal("kind is memory, dashboard or collection",
            (await Assert.ThrowsAsync<McpException>(() => As(who.Alex).MakePrivate(services, "insight", board))).Message);
    }
}

// A rehearsed switch-on of a copy holding only Household data (docs/dev/family-accounts.md section 5): every token's
// counts unchanged, nothing made Private, and switching off again before the first Private thing returns it as it was.
// A database of its own, so nothing another test made Private is in it.
public sealed class FamilyLevelsSwitchTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    NpgsqlDataSource S => fixture.Source;

    async Task<Dictionary<Guid, long>> Counts(IEnumerable<Guid> tokens)
    {
        var counts = new Dictionary<Guid, long>();
        foreach (var t in tokens)
            counts[t] = (long)(await Scoped.Scalar(S, $"SELECT count(*) FROM resources r WHERE {Database.Visible()}", ("principal", t)))!
                + Convert.ToInt64(await Scoped.Scalar(S, "SELECT jsonb_array_length(read_dashboards(@p,NULL,NULL,false))", ("p", t)));
        return counts;
    }

    [PostgresFact] public async Task A_household_only_copy_switches_on_with_nothing_lost_and_nothing_private()
    {
        var who = await MemoryLogins.Make(S, "levels-switch");
        var terminal = await MemoryLogins.Terminal(S, "alex");
        await Scoped.Mode(S, "off");
        // The copy: Family memories and dashboards, as every install holds them today.
        foreach (var by in new[] { who.Alex, who.Sam, who.House })
        {
            await new MemoryStore(S).Create(by, new("DEMO: a fictional household note."), MemoryLogins.Mcp, default);
            await new DashboardStore(S).Save(by, null, null, new("DEMO · household board", "", "<p>DEMO</p>", [new("agents", "sessions", null!)], "First."),
                [], "First.", default);
        }
        Guid[] tokens = [who.Alex, who.Sam, who.House, who.App, terminal];
        var before = await Counts(tokens);
        Assert.All(before.Values, n => Assert.True(n > 0));
        // The switch's first start: scopes recorded on, everyone in Family.
        await Scoped.Mode(S, "on");
        await MemoryLogins.Family(S);
        Assert.Equal(before, await Counts(tokens));
        Assert.Equal(0L, await Scoped.Scalar(S, "SELECT count(*) FROM resources WHERE subject_id<>'household' AND relationship_snapshot IS NULL AND provider<>'demo'"));
        Assert.Equal(0L, await Scoped.Scalar(S, "SELECT count(*) FROM dashboards WHERE subject_id<>'household'"));
        Assert.Equal(0L, await Scoped.Scalar(S, "SELECT count(*) FROM dashboard_household_shares"));
        Assert.Equal(0L, await Scoped.Scalar(S, "SELECT count(*) FROM private_moves"));
        // The real switch succeeds before the first Private thing. Both a landing and a move then refuse it.
        var principals = new Principals(S);
        Assert.Empty(await principals.SwitchOff(default));
        Assert.Equal(before, await Counts(tokens));
        await Scoped.Mode(S, "on");
        var store = new DashboardStore(S);
        var draft = new DashboardDraft("DEMO · Private", "", "<p>DEMO</p>", [new("agents", "sessions", null!)], "First.");
        await store.Save(who.Alex, null, null, draft, [], draft.Note, default);
        var board = (await store.Save(who.House, null, null, draft, [], draft.Note, default)).Id;
        await store.MakePrivate(who.Sam, board, default);
        var refused = await principals.SwitchOff(default);
        Assert.Contains(("alex", "private dashboards", 1L), refused);
        Assert.Contains(("sam", "private dashboards", 1L), refused);
        Assert.Equal(true, await Scoped.Scalar(S, "SELECT scopes_on()"));
    }
}

// The levels' steps are made and listed only with memory.scopes on: off, every listing is as it was.
public sealed class FamilyLevelsListingTests
{
    [Fact] public void The_level_steps_are_listed_only_with_memory_scopes_on()
    {
        TestSettings.Use();
        string[] Names(RhythmConfig config) => [.. HarnessTools.Create(config, []).Select(t => t.ProtocolTool.Name)];
        var off = Names(MemoryToolSettings.With("tools: on, share: on"));
        var on = Names(MemoryToolSettings.With("scopes: on, tools: on, share: on"));
        foreach (var tool in new[] { HarnessTools.MakePrivateTool, HarnessTools.ShareHouseholdTool })
        {
            Assert.DoesNotContain(tool, off);
            Assert.Contains(tool, on);
        }
        Assert.Equal(off, on.Where(n => n is not (HarnessTools.MakePrivateTool or HarnessTools.ShareHouseholdTool)));
        Assert.DoesNotContain(HarnessTools.MakePrivateTool, Names(TestSettings.Use()));
        // The app's Make private for memories: only with the share and the levels both on.
        string[] Ops(object listing) =>
            [.. JsonSerializer.SerializeToNode(listing)!["inputSchema"]!["properties"]!["op"]!["enum"]!.AsArray().Select(o => (string)o!)];
        Assert.DoesNotContain(AppMemories.MakePrivateOp, Ops(AppMemories.Listing(true)));
        Assert.DoesNotContain(AppMemories.MakePrivateOp, Ops(AppMemories.Listing(false, true)));
        Assert.Contains(AppMemories.MakePrivateOp, Ops(AppMemories.Listing(true, true)));
        TestSettings.Use();
    }
}
