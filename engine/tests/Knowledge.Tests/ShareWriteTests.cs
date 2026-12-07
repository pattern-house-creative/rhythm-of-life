using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Adapters;
using Knowledge.Adapters.Demo;
using Knowledge.Adapters.Drive;
using Knowledge.Mcp;
using Knowledge.Relationships;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Knowledge.Tests;

// Guest changes on a shared dashboard (migration 125; docs/dev/sharing.md, Guest changes), without a database: the door's
// write question and the guests' own write pace.
public sealed class ShareWriteArgumentTests
{
    static JsonElement Body(string json) => JsonDocument.Parse(json).RootElement.Clone();
    const string Share = "6d3c2a10-0000-4000-8000-00000000e001", Request = "6d3c2a10-0000-4000-8000-00000000e002";

    [Fact] public void AWriteIsExactlyShareRequestNameAndAChange()
    {
        var ask = ShareEndpoint.Read(Body($$"""{"op":"write","share":"{{Share}}","request":"{{Request}}","name":"runs","change":{"note":"x"} }"""))!;
        Assert.Equal(("write", Guid.Parse(Share), Guid.Parse(Request), "runs"), (ask.Op, ask.Share!.Value, ask.Request!.Value, ask.Name));
        // No request, a bad one, no change, a change that is no object, a name that is no write's, a dashboard or version
        // named, a duplicated member: refused before anything is read.
        foreach (var bad in new[]
        {
            $$"""{"op":"write","share":"{{Share}}","name":"runs","change":{} }""",
            $$"""{"op":"write","share":"{{Share}}","request":"not-a-uuid","name":"runs","change":{} }""",
            $$"""{"op":"write","share":"{{Share}}","request":"00000000-0000-0000-0000-000000000000","name":"runs","change":{} }""",
            $$"""{"op":"write","share":"{{Share}}","request":"{{Request}}","name":"runs"}""",
            $$"""{"op":"write","share":"{{Share}}","request":"{{Request}}","name":"runs","change":"note"}""",
            $$"""{"op":"write","share":"{{Share}}","request":"{{Request}}","name":"Runs!","change":{} }""",
            $$"""{"op":"write","share":"{{Share}}","request":"{{Request}}","name":"runs","change":{},"dashboard":"{{Share}}"}""",
            $$"""{"op":"write","share":"{{Share}}","request":"{{Request}}","name":"runs","change":{},"version":1}""",
            $$"""{"op":"write","share":"{{Share}}","request":"{{Request}}","name":"runs","name":"cells","change":{} }""",
            $$"""{"op":"view","share":"{{Share}}","request":"{{Request}}"}""",
        })
            Assert.Null(ShareEndpoint.Read(Body(bad)));
        // The reads are as they were.
        Assert.Equal("list", ShareEndpoint.Read(Body("""{"op":"list"}"""))!.Op);
        Assert.Equal("feeds", ShareEndpoint.Read(Body($$"""{"op":"feeds","share":"{{Share}}"}"""))!.Op);
        // What a write asks: its name and its change, so the same id with another change is told apart.
        Assert.NotEqual(ShareEndpoint.Asked("runs", Body("""{"note":"a"}""")), ShareEndpoint.Asked("runs", Body("""{"note":"b"}""")));
        Assert.NotEqual(ShareEndpoint.Asked("runs", Body("""{"note":"a"}""")), ShareEndpoint.Asked("food", Body("""{"note":"a"}""")));
        Assert.Matches("^[0-9a-f]{64}$", ShareEndpoint.Asked("runs", Body("{}")));
    }

    [Fact] public void GuestsWritesHaveTheirOwnPace_AndReadsAreNotTouched()
    {
        var clock = new Clock(DateTimeOffset.Parse("2026-12-01T09:00:00Z"));
        var reads = new ShareReads(clock);
        var share = Guid.NewGuid(); var other = Guid.NewGuid();
        for (var i = 0; i < ShareReads.WritesPerGuest; i++) Assert.Null(reads.TakeWrite("alex@example.invalid", i % 2 == 0 ? share : other));
        // The 61st write in ten minutes, on either share, waits; it counted nothing, and reading goes on.
        Assert.NotNull(reads.TakeWrite("alex@example.invalid", share));
        Assert.NotNull(reads.WriteWait("alex@example.invalid", other));
        Assert.Null(reads.Wait("alex@example.invalid", share));
        // Another guest of the share writes on; the share's own limit stands behind them all.
        Assert.Null(reads.TakeWrite("sam@example.invalid", share));
        clock.Now += ShareReads.Window;
        Assert.Null(reads.TakeWrite("alex@example.invalid", share));
        var busy = Guid.NewGuid();
        for (var i = 0; i < ShareReads.WritesPerShare; i++) Assert.Null(reads.TakeWrite($"guest{i}@example.invalid", busy));
        Assert.NotNull(reads.TakeWrite("one-more@example.invalid", busy));
    }

    [Fact] public async Task AGuestsChangeDropsTheSharesFoldedReads_AndNoOtherShares()
    {
        var reads = new ShareReads(new Clock(DateTimeOffset.Parse("2026-12-01T09:00:00Z")));
        var share = Guid.NewGuid(); var other = Guid.NewGuid();
        var calls = 0;
        Task<JsonObject> Read(CancellationToken _) { calls++; return Task.FromResult(new JsonObject { ["feeds"] = new JsonObject() }); }
        Assert.True((await reads.Feeds(share, 1, Read, default)).Fresh);
        Assert.True((await reads.Feeds(other, 1, Read, default)).Fresh);
        Assert.False((await reads.Feeds(share, 1, Read, default)).Fresh);
        reads.Changed(share);
        Assert.True((await reads.Feeds(share, 1, Read, default)).Fresh);
        Assert.False((await reads.Feeds(other, 1, Read, default)).Fresh);
        Assert.Equal(3, calls);
    }

    sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

// Guest changes end to end on a real database, through the engine's own door, with a made-up Google (FakeGoogle) and
// made-up guests' sign-ins (FakeAccess): each write kind a guest may make (a log entry, Sheet cells, a Doc's end), each
// one they never may (session, team, action, an agent-work log, dispatch's board, a write the version does not declare),
// a guest with changes off, removed or past the share's end, two guests on the same cell, a request asked again, the
// history naming the guest with the owner's Undo, and the owner's own Allow edits as before. Every dashboard, person,
// email and file is made up.
[Collection(SharedStateCollection.Name)]
public sealed class ShareWriteTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>, IDisposable
{
    readonly FakeAccess access = new();
    readonly TestSecrets secrets = new TestSecrets().Drive();
    NpgsqlDataSource S => fixture.Source;
    ShareStore Shares => new(S);
    DashboardStore Dashboards => new(S);
    public void Dispose() { access.Dispose(); secrets.Dispose(); }

    const string Budget = "drive:drive:budget", Plan = "drive:drive:plan";

    sealed class Door : IAsyncDisposable
    {
        public readonly FakeGoogle Google = new();
        public DashboardWriter Writer = null!;
        public DashboardFeeds Feeds = null!;
        public DashboardStore Store = null!;
        WebApplication app = null!;
        HttpClient client = null!;
        string state = "";

        public static async Task<Door> Open(DatabaseFixture fixture, AccessTokens tokens)
        {
            var door = new Door();
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            var app = builder.Build();
            var config = TestSettings.Use();
            var drive = new DriveAdapter(door.Google.Handler);
            door.state = Path.Combine(Path.GetTempPath(), "rhythm-share-write-" + Guid.NewGuid().ToString("N")[..8]);
            drive.Configure(new(new("drive", new Dictionary<string, object?> { ["enabled"] = "true", ["edits"] = "true", ["roots"] = new List<object> { "root-folder" } }),
                config, fixture.Db, new Archive(Path.Combine(door.state, "archive"))));
            var registry = new AdapterRegistry([new DemoAdapter(), drive]);
            var db = new Database(fixture.Source, registry.Policies(config));
            var graph = await new Principals(fixture.Source).System(Principals.GraphName, default);
            var map = new RelationshipHost(db, () => RelationshipHostConfiguration.From(config, graph, door.state),
                c => new CatalogRelationshipSource(c, registry, (wanted, ct) => CatalogReader.Inventory(db, c.Principal, wanted, ct)), registry);
            Assert.Equal("complete", await map.Refresh(false, default));
            door.Feeds = new DashboardFeeds(db, map, registry, config);
            var store = door.Store = new DashboardStore(fixture.Source, map);
            door.Writer = new DashboardWriter(map, store, registry);
            var shares = new ShareStore(fixture.Source);
            var reads = new ShareReads();
            app.Use(new Perimeter(["engine"], () => true, fixture.Db.Authenticate, new(App: (c, _) => c.Response.WriteAsync("app"),
                Ingest: (c, _) => c.Response.WriteAsync("ingest"), Document: (c, _, _) => c.Response.WriteAsync("document"),
                Share: (c, caller) => ShareEndpoint.Handle(c, caller, shares, tokens, store, door.Feeds, reads, door.Writer))).Handle);
            await app.StartAsync();
            door.app = app;
            door.client = app.GetTestClient();
            return door;
        }

        public async Task<(HttpStatusCode Status, JsonObject Answer)> Send(string token, string access, object body, CancellationToken ct = default)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "http://engine/share")
            {
                Content = new StringContent(body as string ?? JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            request.Headers.TryAddWithoutValidation(ShareEndpoint.AccessHeader, access);
            using var response = await client.SendAsync(request, ct);
            return (response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject());
        }

        public async ValueTask DisposeAsync()
        {
            client.Dispose();
            await app.DisposeAsync();
            try { Directory.Delete(state, true); } catch (DirectoryNotFoundException) { }
        }
    }

    async Task<string> DoorToken()
    {
        var file = Path.Combine(Path.GetTempPath(), $"rhythm-share-{Guid.NewGuid():N}");
        try
        {
            await new Principals(S).Create("share-door-" + Guid.NewGuid().ToString("N")[..6], "share-door", null, null, file, default);
            return File.ReadAllText(file).Trim();
        }
        finally { File.Delete(file); }
    }

    static readonly string AppToken = Principals.NewToken();
    async Task<Guid> App() => (await new Principals(S).SyncApp(AppToken, default))!.Value;
    async Task<Guid> House() => await Scoped.Principal(S, "share-house-" + Guid.NewGuid().ToString("N")[..6], "harness");
    static string Mail(string who) => $"{who}.{Guid.NewGuid().ToString("N")[..6]}@example.invalid";
    static Guid Id(JsonObject share) => Guid.Parse((string)share["id"]!);
    static string Code(JsonObject refusal) => (string)refusal["result"]!["structuredContent"]!["error"]!["code"]!;

    // A page that reads the Budget Sheet and the training Plan, and writes a household log, the Sheet's cells and the end of
    // the Doc: every kind of write a guest may make, on one page.
    static DashboardDraft Garden(string title = "Garden Budget", params DashboardWrite[] more) => new(title, "", $"<p>DEMO {title}</p>",
        [new("budget", "contents", Budget), new("plan", "contents", Plan), new("runs", "log", null!, Log: "demo-runs", Subject: "household")],
        "First version.",
        [new("runs", "log", Log: "demo-runs", Subject: "household"), new("cells", "sheet", Star: Budget, Range: "'Budget'!B2:C10"),
         new("notes", "doc", Star: Plan, Append: true), .. more]);
    static readonly DashboardStar[] Stars = [new(Budget, "Budget 2026"), new(Plan, "Training plan")];

    async Task<(Guid Dashboard, int Version)> Save(Guid house, DashboardDraft draft, Guid? dashboard = null) =>
        await Dashboards.Save(house, dashboard, null, draft, Stars, draft.Note, default);

    // A share of the dashboard's newest version with these people, its edits allowed and its guests' changes on.
    async Task<Guid> Shared(Guid app, Guid dashboard, int version, bool changes, params string[] emails)
    {
        await Dashboards.AllowEdits(app, dashboard, version, true, default);
        var share = Id(await Shares.Make(app, dashboard, version, emails, "Alex", DateTimeOffset.UtcNow.AddDays(30), default));
        if (changes) Assert.True((bool)(await Shares.Changes(app, share, version, true, default))["changes"]!["on"]!);
        return share;
    }

    static object Write(Guid share, string name, object change, Guid? request = null) =>
        new { op = "write", share = share.ToString("D"), request = (request ?? Guid.NewGuid()).ToString("D"), name, change };

    async Task<JsonArray> History(Guid app, Guid share) => (await Shares.History(app, share, null, null, default))["history"]!.AsArray();
    async Task<long> Count(string sql, params (string, object?)[] args) => (long)(await MemoryRows.Scalar(S, sql, args))!;

    [PostgresFact] public async Task EachWriteKindAGuestMayMake_IsMadeAsTheGuestAndTheOwnerUndoesIt()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex");
        await using var door = await Door.Open(fixture, access.Tokens());
        var (dashboard, version) = await Save(house, Garden());
        var share = await Shared(app, dashboard, version, true, alex);
        var token = await DoorToken();
        // The guest page is told it may offer changes.
        var (_, view) = await door.Send(token, access.Token(alex), new { op = "view", share = share.ToString("D") });
        Assert.True((bool)view["share"]!["changes"]!);
        // The Sheet's revision comes to the guest in its feed, as it does to the household.
        var (_, feeds) = await door.Send(token, access.Token(alex), new { op = "feeds", share = share.ToString("D") });
        var revision = (string)feeds["feeds"]!["budget"]!["revision"]!;

        // A log entry, Sheet cells and the end of the Doc: each made, each answered with what it did.
        var (status, logged) = await door.Send(token, access.Token(alex), Write(share, "runs", new { metric = "distance", value = 5.2, unit = "km", note = "DEMO" }));
        Assert.True(status == HttpStatusCode.OK && (bool)logged["ok"]!, logged.ToJsonString());
        Assert.Equal("log", (string?)logged["write"]!["kind"]);
        // What kind of entry, in fixed words: never the household log's name.
        Assert.Equal("Added a number", (string?)logged["write"]!["summary"]);
        Assert.DoesNotContain("demo", (string?)logged["write"]!["summary"], StringComparison.OrdinalIgnoreCase);
        var (_, set) = await door.Send(token, access.Token(alex), Write(share, "cells", new { revision, cells = "B2", values = new[] { new object[] { 1100 } } }));
        Assert.True((bool)set["ok"]!, set.ToJsonString());
        // What it did, never the file's or the tab's name.
        Assert.Equal("Set B2", (string?)set["write"]!["summary"]);
        Assert.Equal("1100", door.Google.Sheet[1][1]!.ToJsonString());
        var (_, added) = await door.Send(token, access.Token(alex), Write(share, "notes", new { revision = door.Google.Version.ToString(), text = "DEMO taper week." }));
        Assert.True((bool)added["ok"]!, added.ToJsonString());
        Assert.EndsWith("DEMO taper week.\n", door.Google.DocText());
        // The guest never gets what a write replaced, nor its id or the dashboard's.
        Assert.Null(set["write"]!["before"]);
        Assert.DoesNotContain(dashboard.ToString("D"), set.ToJsonString());

        // Each is recorded as the guest's own login, and the share's history names the guest and each change.
        var guest = (Guid)(await MemoryRows.Scalar(S, "SELECT guest FROM dashboard_share_people WHERE share_id=@s", ("s", share)))!;
        Assert.Equal(3L, await Count("SELECT count(*) FROM dashboard_writes WHERE dashboard_id=@d AND written_by=@g", ("d", dashboard), ("g", guest)));
        var changed = (await History(app, share)).Where(h => (string?)h!["event"] == "changed").ToList();
        Assert.Equal(3, changed.Count);
        Assert.All(changed, h => Assert.Equal(alex, (string?)h!["detail"]!["email"]));
        Assert.Equal(["cells", "notes", "runs"], changed.Select(h => (string)h!["detail"]!["name"]!).Order());
        Assert.Equal(["change_begun", "changes_on", "made", "person_added"], (await History(app, share)).Select(h => (string)h!["event"]!)
            .Where(e => e is not ("changed" or "first_opened" or "opened")).Distinct().Order());

        // The guest's log entry says a guest wrote it wherever it is read (the feeds an AI client's dashboard_data reads).
        var (_, read) = await door.Send(token, access.Token(alex), new { op = "feeds", share = share.ToString("D") });
        Assert.Equal("guest", (string?)read["feeds"]!["runs"]!["entries"]!.AsArray().Single()!["by"]);
        Assert.Equal("guest", (string?)await MemoryRows.Scalar(S, "SELECT r.metadata->>'by' FROM resources r JOIN dashboard_writes w ON w.entry=r.id WHERE w.dashboard_id=@d",
            ("d", dashboard)));

        // The owner undoes each guest change as one of their own, through the same Undo; the history says who undid what.
        foreach (var h in changed)
            await door.Writer.Undo(app, Guid.Parse((string)h!["detail"]!["write"]!), default);
        Assert.Equal("1000", door.Google.Sheet[1][1]!.ToJsonString());
        Assert.EndsWith("Bricks.\n", door.Google.DocText());
        Assert.Equal(0L, await Count("SELECT count(*) FROM dashboard_writes w JOIN resources r ON r.id=w.entry WHERE w.dashboard_id=@d AND r.status<>'deleted'",
            ("d", dashboard)));
        var undone = (await History(app, share)).Where(h => (string?)h!["event"] == "change_undone").ToList();
        Assert.Equal(3, undone.Count);
        Assert.All(undone, h => Assert.Equal(alex, (string?)h!["detail"]!["email"]));
        // Nothing else moved: three writes, three requests done.
        Assert.Equal(3L, await Count("SELECT count(*) FROM dashboard_writes WHERE dashboard_id=@d", ("d", dashboard)));
        Assert.Equal(3L, await Count("SELECT count(*) FROM dashboard_share_writes WHERE share_id=@s AND state='done'", ("s", share)));
        // An AI client's view of the dashboard's history (dashboard_history): the changes, each marked by: guest (an
        // outsider's words, as dashboard_data marks a guest's log entry), with no guest, email or login in them.
        var aiHistory = (await Dashboards.Writes(house, dashboard, null, null, default))!;
        Assert.Equal(["guest", "guest", "guest"], JsonNode.Parse(aiHistory)!.AsArray().Select(w => (string?)w!["by"]));
        Assert.DoesNotContain(alex, aiHistory);
        Assert.DoesNotContain(guest.ToString("D"), aiHistory);
        // The household's own write is not marked.
        var own = JsonNode.Parse(await door.Writer.Write(app, dashboard, version, "runs", JsonSerializer.SerializeToElement(new { note = "DEMO own" }), default))!;
        Assert.Null(own["by"]);
        Assert.Null(JsonNode.Parse((await Dashboards.Writes(house, dashboard, Guid.Parse((string)own["id"]!), null, default))!)!["by"]);
    }

    [PostgresFact] public async Task A_private_share_accepts_its_allowed_log_and_document_changes()
    {
        var who = await MemoryLogins.Make(S, "private-share-write");
        await Scoped.Mode(S, "on");
        try
        {
            await MemoryLogins.Family(S);
            var session = await Scoped.Principal(S, "private-write-session", "app", "alex");
            var guest = Mail("visitor");
            await using var door = await Door.Open(fixture, access.Tokens());
            var draft = new DashboardDraft("DEMO garden", "", "<p>DEMO</p>",
                [new("notes", "log", null!, Log: "demo-garden", Subject: "alex"), new("plan", "contents", Plan)], "First version.",
                [new("note", "log", Log: "demo-garden", Subject: "alex"), new("append", "doc", Star: Plan, Append: true)]);
            var (board, version) = await door.Store.Save(who.Alex, null, null, draft, [new(Plan, "Training plan")], draft.Note, default);
            await door.Store.AllowEdits(session, board, version, true, default);
            var share = Id(await Shares.Make(session, board, version, [guest], "Alex", DateTimeOffset.UtcNow.AddDays(7), default));
            await Shares.Changes(session, share, version, true, default);
            var token = await DoorToken();
            var (_, view) = await door.Send(token, access.Token(guest), new { op = "view", share });
            Assert.True((bool)view["share"]!["changes"]!);
            var request = Guid.NewGuid();
            var ask = Write(share, "note", new { note = "DEMO watered the garden" }, request);
            var (_, result) = await door.Send(token, access.Token(guest), ask);
            Assert.True((bool?)result["ok"] == true, result.ToJsonString());
            var (_, replay) = await door.Send(token, access.Token(guest), ask);
            Assert.True((bool?)replay["replayed"]);
            Assert.Equal(1L, await Count("""
                SELECT count(*) FROM dashboard_writes w JOIN resources r ON r.id=w.entry
                JOIN dashboard_share_people g ON g.guest=w.written_by
                WHERE w.dashboard_id=@d AND g.share_id=@s AND r.subject_id='alex' AND w.subject_id='alex'
                """, ("d", board), ("s", share)));
            var (_, added) = await door.Send(token, access.Token(guest), Write(share, "append",
                new { revision = door.Google.Version.ToString(), text = "DEMO garden note." }));
            Assert.True((bool?)added["ok"] == true, added.ToJsonString());
            Assert.EndsWith("DEMO garden note.\n", door.Google.DocText());
            Assert.Null(await door.Store.Get(who.Sam, board, version, false, default));
        }
        finally { await Scoped.Mode(S, "off"); }
    }

    [PostgresFact] public async Task AgentWorkAndUndeclaredWritesAreNeverAGuests()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex");
        await using var door = await Door.Open(fixture, access.Tokens());
        var token = await DoorToken();
        // Each kind that starts, stops or answers agent work, acts on a connected account or writes agent work's own log:
        // the switch refuses it, whatever the page.
        var refused = new (string Title, DashboardWrite Write, string Words)[]
        {
            ("Session page", new("stop", "session", Verb: "interrupt"), "agent work"),
            ("Team page", new("answer", "team", Verb: "answer"), "agent work"),
            ("Account page", new("rename", "action", Star: Budget, Action: "card.rename"), "connected account"),
            ("Dispatch log page", new("approve", "log", Log: "t3-work-dispatch", Subject: "household"), "agent work"),
            ("Pickup log page", new("approve", "log", Log: "t3-work-pickup", Subject: "household"), "agent work"),
        };
        foreach (var (title, write, words) in refused)
        {
            var (dashboard, version) = await Save(house, Garden(title, write));
            var share = await Shared(app, dashboard, version, false, alex);
            Assert.Contains(words, (await Assert.ThrowsAsync<ShareRefused>(() => Shares.Changes(app, share, version, true, default))).Message);
            var listed = (await Shares.List(app, dashboard, default)).Single()!["changes"]!;
            Assert.Equal((false, true), ((bool)listed["on"]!, ((string?)listed["problem"])?.Contains(words) == true));
            // Turned on behind the switch's back (a database edit), every write is refused all the same, its own kind and the
            // allowed ones beside it: the kinds are checked at each write.
            await Scoped.Execute(S, "UPDATE dashboard_shares SET changes_version=approved_version WHERE id=@s", ("s", share));
            foreach (var name in new[] { write.Name, "runs" })
            {
                var (status, answer) = await door.Send(token, access.Token(alex), Write(share, name, new { note = "DEMO" }));
                Assert.Equal((HttpStatusCode.OK, false, "not_allowed", GuestRefused.NotAllowed), (status, (bool)answer["ok"]!, (string?)answer["code"], (string?)answer["reason"]));
            }
            Assert.False((bool)(await door.Send(token, access.Token(alex), new { op = "view", share = share.ToString("D") })).Answer["share"]!["changes"]!);
            Assert.Equal(0L, await Count("SELECT count(*) FROM dashboard_writes WHERE dashboard_id=@d", ("d", dashboard)));
        }
        // The Projects board dispatch uses: refused whatever it writes, at the switch and at each write.
        var (board, boardVersion) = await Save(house, Garden("Projects board"));
        var boardShare = await Shared(app, board, boardVersion, true, alex);
        var connection = Guid.NewGuid();
        await Scoped.Execute(S, "INSERT INTO connector_connections(id,connector,origin,subject_id,label,managed_by,mode) VALUES(@c,'t3','runtime','household','DEMO T3','rhythm','operate')",
            ("c", connection));
        await Scoped.Execute(S, "INSERT INTO dispatch_settings(connection_id,mode,board) VALUES(@c,'off',@d)", ("c", connection), ("d", board));
        try
        {
            var (_, onBoard) = await door.Send(token, access.Token(alex), Write(boardShare, "runs", new { note = "DEMO" }));
            // The guest is told a fixed sentence; why (the dispatch board) is Settings > Sharing's alone.
            Assert.Equal((false, "not_allowed", GuestRefused.NotAllowed), ((bool)onBoard["ok"]!, (string?)onBoard["code"], (string?)onBoard["reason"]));
            await Shares.Changes(app, boardShare, boardVersion, false, default);
            Assert.Contains("dispatch", (await Assert.ThrowsAsync<ShareRefused>(() => Shares.Changes(app, boardShare, boardVersion, true, default))).Message);
        }
        finally
        {
            await Scoped.Execute(S, "DELETE FROM dispatch_settings WHERE connection_id=@c", ("c", connection));
            await Scoped.Execute(S, "DELETE FROM connector_connections WHERE id=@c", ("c", connection));
        }

        // A write the version does not declare, and one only a newer, held version declares: refused, nothing made.
        var (garden, v1) = await Save(house, Garden());
        var share1 = await Shared(app, garden, v1, true, alex);
        var (_, v2) = await Save(house, Garden("Garden Budget", new DashboardWrite("food", "log", Log: "demo-food", Subject: "household")), garden);
        Assert.Equal(2, v2);
        foreach (var name in new[] { "nothing", "food" })
        {
            var (_, answer) = await door.Send(token, access.Token(alex), Write(share1, name, new { note = "DEMO" }));
            Assert.Equal((false, "not_declared"), ((bool)answer["ok"]!, (string?)answer["code"]));
        }
        // Version 2 adds a write after the owner turned changes on: the owner allows edits on it, and version 1's writes
        // are no longer allowed for anyone, guests included. Confirmed for guests, changes are off until a person turns them
        // on again for it.
        await Dashboards.AllowEdits(app, garden, v2, true, default);
        var (_, editsOff) = await door.Send(token, access.Token(alex), Write(share1, "runs", new { note = "DEMO" }));
        Assert.Equal((false, "edits_off"), ((bool)editsOff["ok"]!, (string?)editsOff["code"]));
        var confirmed = await Shares.Confirm(app, share1, v2, default);
        Assert.Equal((false, 1), ((bool)confirmed["changes"]!["on"]!, (int)confirmed["changes"]!["forVersion"]!));
        var (_, off) = await door.Send(token, access.Token(alex), Write(share1, "food", new { note = "DEMO" }));
        Assert.Equal((false, "changes_off"), ((bool)off["ok"]!, (string?)off["code"]));
        await Shares.Changes(app, share1, v2, true, default);
        Assert.True((bool)(await door.Send(token, access.Token(alex), Write(share1, "food", new { note = "DEMO" }))).Answer["ok"]!);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dashboard_writes WHERE dashboard_id=@d", ("d", garden)));
    }

    [PostgresFact] public async Task SwitchedOffRemovedOrPastItsEnd_TheNextChangeIsRefused_ReadingGoesOn()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex"); var sam = Mail("sam");
        await using var door = await Door.Open(fixture, access.Tokens());
        var token = await DoorToken();
        var (dashboard, version) = await Save(house, Garden());
        var share = await Shared(app, dashboard, version, true, alex, sam);
        async Task<(HttpStatusCode, JsonObject)> Note(string who) => await door.Send(token, access.Token(who), Write(share, "runs", new { note = "DEMO" }));
        Assert.True((bool)(await Note(alex)).Item2["ok"]!);
        // Off: the next change is refused, the view says so, and the feeds still read.
        await Shares.Changes(app, share, version, false, default);
        var (status, off) = await Note(alex);
        Assert.Equal((HttpStatusCode.OK, "changes_off"), (status, (string?)off["code"]));
        Assert.False((bool)(await door.Send(token, access.Token(alex), new { op = "view", share = share.ToString("D") })).Answer["share"]!["changes"]!);
        Assert.Equal(HttpStatusCode.OK, (await door.Send(token, access.Token(alex), new { op = "feeds", share = share.ToString("D") })).Status);
        Assert.Contains((await History(app, share)), h => (string?)h!["event"] == "changes_off");
        // On again; Allow edits off on the dashboard: refused, and the switch stays as the person left it.
        await Shares.Changes(app, share, version, true, default);
        await Dashboards.AllowEdits(app, dashboard, version, false, default);
        Assert.Equal("edits_off", (string?)(await Note(alex)).Item2["code"]);
        Assert.False((bool)(await door.Send(token, access.Token(alex), new { op = "view", share = share.ToString("D") })).Answer["share"]!["changes"]!);
        var listed = (await Shares.List(app, dashboard, default)).Single()!["changes"]!;
        Assert.Equal((true, false), ((bool)listed["on"]!, (bool)listed["editsAllowed"]!));
        // Turned off, it can't be turned on again while Allow edits is off.
        await Shares.Changes(app, share, version, false, default);
        Assert.Contains("Allow edits", (await Assert.ThrowsAsync<ShareRefused>(() => Shares.Changes(app, share, version, true, default))).Message);
        await Dashboards.AllowEdits(app, dashboard, version, true, default);
        await Shares.Changes(app, share, version, true, default);
        Assert.True((bool)(await Note(sam)).Item2["ok"]!);
        // Removed: as for a read, nothing is shared with that email; sam writes on.
        var alexId = Guid.Parse((string)(await Shares.List(app, dashboard, default)).Single()!["people"]!.AsArray().Single(p => (string?)p!["email"] == alex)!["id"]!);
        await Shares.Remove(app, share, alexId, default);
        var (removed, gone) = await Note(alex);
        Assert.Equal((HttpStatusCode.NotFound, "not_shared"), (removed, Code(gone)));
        Assert.True((bool)(await Note(sam)).Item2["ok"]!);
        // Past its end: ended, for writing and for reading.
        await Scoped.Execute(S, "UPDATE dashboard_shares SET ends_at=now()-interval '1 second' WHERE id=@s", ("s", share));
        var (ended, said) = await Note(sam);
        Assert.Equal((HttpStatusCode.Gone, "ended"), (ended, Code(said)));
        // A stranger, a forged sign-in: nothing.
        Assert.Equal(HttpStatusCode.NotFound, (await Note(Mail("stranger"))).Item1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await door.Send(token, access.Token(sam, signer: access.Other), Write(share, "runs", new { note = "DEMO" }))).Status);
        // Three changes were made in all, each once.
        Assert.Equal(3L, await Count("SELECT count(*) FROM dashboard_writes WHERE dashboard_id=@d", ("d", dashboard)));
    }

    [PostgresFact] public async Task TwoGuestsOnOneCell_TheSecondIsRefused_AndARequestAskedAgainChangesNothing()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex"); var sam = Mail("sam");
        await using var door = await Door.Open(fixture, access.Tokens());
        var token = await DoorToken();
        var (dashboard, version) = await Save(house, Garden());
        var share = await Shared(app, dashboard, version, true, alex, sam);
        // Both read the Sheet at the same revision; alex sets B3 first, then sam's change to the same cell is refused by
        // the Sheet's staleness check, and the cell keeps alex's value.
        var revision = door.Google.Version.ToString();
        var (_, first) = await door.Send(token, access.Token(alex), Write(share, "cells", new { revision, cells = "B3", values = new[] { new object[] { 150 } } }));
        Assert.True((bool)first["ok"]!, first.ToJsonString());
        var samsRequest = Guid.NewGuid();
        var samsChange = new { revision, cells = "B3", values = new[] { new object[] { 175 } } };
        var (_, second) = await door.Send(token, access.Token(sam), Write(share, "cells", samsChange, samsRequest));
        Assert.False((bool)second["ok"]!);
        Assert.Equal(GuestRefused.Stale, (string?)second["reason"]);
        Assert.Equal("150", door.Google.Sheet[2][1]!.ToJsonString());
        // Asked again, sam's refused request answers as it did and reaches Google no more.
        var calls = door.Google.Handler.Requests.Count;
        var (_, again) = await door.Send(token, access.Token(sam), Write(share, "cells", samsChange, samsRequest));
        Assert.Equal((false, true), ((bool)again["ok"]!, (bool)again["replayed"]!));
        Assert.Equal(calls, door.Google.Handler.Requests.Count);
        // Two log entries at once, one each: both kept, each naming its guest.
        var (_, a) = await door.Send(token, access.Token(alex), Write(share, "runs", new { check = "watered" }));
        var (_, b) = await door.Send(token, access.Token(sam), Write(share, "runs", new { check = "watered" }));
        Assert.True((bool)a["ok"]! && (bool)b["ok"]!);
        Assert.Equal([alex, sam], (await History(app, share)).Where(h => (string?)h!["event"] == "changed" && (string?)h!["detail"]!["name"] == "runs")
            .Select(h => (string)h!["detail"]!["email"]!).Order());

        // A request replayed: the same answer, marked replayed, and nothing made twice; the same id with another change is
        // refused; another guest's request under the same id is their own.
        var request = Guid.NewGuid();
        var (_, once) = await door.Send(token, access.Token(alex), Write(share, "runs", new { metric = "rain", value = 3, unit = "mm" }, request));
        var (_, twice) = await door.Send(token, access.Token(alex), Write(share, "runs", new { metric = "rain", value = 3, unit = "mm" }, request));
        Assert.True((bool)once["ok"]! && (bool)twice["replayed"]!);
        Assert.Equal((string?)once["write"]!["writtenAt"], (string?)twice["write"]!["writtenAt"]);
        var (_, reused) = await door.Send(token, access.Token(alex), Write(share, "runs", new { metric = "rain", value = 30, unit = "mm" }, request));
        Assert.Equal((false, "reused"), ((bool)reused["ok"]!, (string?)reused["code"]));
        // The same request asked twice at once: one write.
        var together = Guid.NewGuid();
        var both = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => door.Send(token, access.Token(sam), Write(share, "runs", new { check = "weeded" }, together))));
        Assert.All(both, r => Assert.True((bool)r.Answer["ok"]!));
        Assert.Single(both, r => r.Answer["replayed"] is not null);
        // In all: alex's cell, two checks, the rain once and the weeding once; sam's cell never.
        Assert.Equal(5L, await Count("SELECT count(*) FROM dashboard_writes WHERE dashboard_id=@d", ("d", dashboard)));
        // A Sheet request still under way (or whose outcome the engine never learnt) is never made again.
        var stuck = Guid.NewGuid();
        var guest = (Guid)(await MemoryRows.Scalar(S, "SELECT guest FROM dashboard_share_people WHERE share_id=@s AND email=@e", ("s", share), ("e", alex)))!;
        var person = (Guid)(await MemoryRows.Scalar(S, "SELECT id FROM dashboard_share_people WHERE share_id=@s AND email=@e", ("s", share), ("e", alex)))!;
        var stuckChange = new { revision = door.Google.Version.ToString(), cells = "B4", values = new[] { new object[] { 1 } } };
        await Scoped.Execute(S, "INSERT INTO dashboard_share_writes(guest,request,share_id,person,dashboard_id,version,name,ask,state) VALUES(@g,@r,@s,@p,@d,@v,'cells',@a,'pending')",
            ("g", guest), ("r", stuck), ("s", share), ("p", person), ("d", dashboard), ("v", version),
            ("a", ShareEndpoint.Asked("cells", JsonSerializer.SerializeToElement(stuckChange))));
        calls = door.Google.Handler.Requests.Count;
        var (_, pending) = await door.Send(token, access.Token(alex), Write(share, "cells", stuckChange, stuck));
        Assert.Equal((false, "pending"), ((bool)pending["ok"]!, (string?)pending["code"]));
        Assert.Equal(calls, door.Google.Handler.Requests.Count);
    }

    [PostgresFact] public async Task AChangeReachesOnlyTheShareThatNamesTheGuest_AndThatSharesOwnDashboard()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex"); var sam = Mail("sam");
        await using var door = await Door.Open(fixture, access.Tokens());
        var token = await DoorToken();
        var (garden, gardenVersion) = await Save(house, Garden());
        var (orchard, orchardVersion) = await Save(house, Garden("Orchard Budget"));
        var (yard, yardVersion) = await Save(house, Garden("Yard Budget"));
        var mine = await Shared(app, garden, gardenVersion, true, alex);
        var alsoMine = await Shared(app, orchard, orchardVersion, true, alex);
        var notMine = await Shared(app, yard, yardVersion, true, sam);
        async Task<long> Made(Guid dashboard) => await Count("SELECT count(*) FROM dashboard_writes WHERE dashboard_id=@d", ("d", dashboard));
        async Task<int> Changed(Guid share) => (await History(app, share)).Count(h => (string?)h!["event"] == "changed");

        var request = Guid.NewGuid();
        var (_, first) = await door.Send(token, access.Token(alex), Write(mine, "runs", new { note = "DEMO" }, request));
        Assert.True((bool)first["ok"]!, first.ToJsonString());
        // A share that doesn't name alex, with its changes on, and a made-up one: the same refusal, nothing written.
        var (status, refused) = await door.Send(token, access.Token(alex), Write(notMine, "runs", new { note = "DEMO" }));
        Assert.Equal((HttpStatusCode.NotFound, "not_shared"), (status, Code(refused)));
        var (unknown, said) = await door.Send(token, access.Token(alex), Write(Guid.NewGuid(), "runs", new { note = "DEMO" }));
        Assert.Equal((HttpStatusCode.NotFound, "not_shared"), (unknown, Code(said)));
        Assert.Equal(0L, await Made(yard));
        // alex's other share: the same request id there is that share's own request (a guest login is one share's
        // person), made on that share's dashboard alone, never replayed from the first.
        var (_, there) = await door.Send(token, access.Token(alex), Write(alsoMine, "runs", new { note = "DEMO" }, request));
        Assert.True((bool)there["ok"]! && there["replayed"] is null, there.ToJsonString());
        Assert.Equal((1L, 1L, 0L), (await Made(garden), await Made(orchard), await Made(yard)));
        Assert.Equal(2L, await Count("SELECT count(DISTINCT guest) FROM dashboard_share_writes WHERE request=@r", ("r", request)));
        // Each share's history holds its own guest change alone.
        Assert.Equal((1, 1, 0), (await Changed(mine), await Changed(alsoMine), await Changed(notMine)));
    }

    [PostgresFact] public async Task OnlyAPersonTurnsChangesOn_AndTheOwnersOwnEditsAreAsBefore()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex");
        await using var door = await Door.Open(fixture, access.Tokens());
        var (dashboard, version) = await Save(house, Garden());
        var share = await Shared(app, dashboard, version, false, alex);
        // Off on every new share; no AI client, reader, session past its 30 days, capture or hook login can turn it on (a
        // signed-in person's own session manages shares since migration 126, SignInDatabaseTests).
        var listed = (await Shares.List(app, dashboard, default)).Single()!["changes"]!;
        Assert.Equal((false, null, true), ((bool)listed["on"]!, (string?)listed["problem"], (bool)listed["editsAllowed"]!));
        Assert.Equal(["runs", "cells", "notes"], listed["writes"]!.AsArray().Select(w => (string)w!["name"]!));
        var lapsed = await Scoped.Principal(S, "share-viewer-" + Guid.NewGuid().ToString("N")[..6], "app", "alex");
        await MemoryRows.Run(S, "UPDATE principals SET created_at=now()-interval '31 days' WHERE id=@id", ("id", lapsed));
        foreach (var login in new[] { house, lapsed,
            await Scoped.Principal(S, "share-reader-" + Guid.NewGuid().ToString("N")[..6], "reader"),
            await Scoped.Principal(S, "share-hook-" + Guid.NewGuid().ToString("N")[..6], "work-hook") })
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Shares.Changes(login, share, version, true, default));
        // Nor the share door, through the owner's function; and the owner can't make a guest's write through the door's.
        _ = await DoorToken();
        var doorLogin = (Guid)(await MemoryRows.Scalar(S, "SELECT id FROM principals WHERE role='share-door' ORDER BY created_at DESC LIMIT 1"))!;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Shares.Changes(doorLogin, share, version, true, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Shares.DoorWrite(app, share, alex, Guid.NewGuid(), "runs", new string('a', 64), default));
        // A person turns it on for exactly the version guests read; another version is refused; on is said in the history.
        await Assert.ThrowsAsync<ShareRefused>(() => Shares.Changes(app, share, version + 1, true, default));
        Assert.True((bool)(await Shares.Changes(app, share, version, true, default))["changes"]!["on"]!);
        Assert.Contains((await History(app, share)), h => (string?)h!["event"] == "changes_on" && (int)h!["detail"]!["version"]! == version);

        // The owner's own writes, as ever: refused with edits off, made with them on, undone by Undo; written by the app.
        await Dashboards.AllowEdits(app, dashboard, version, false, default);
        var entry = JsonSerializer.SerializeToElement(new { note = "DEMO owner" });
        await Assert.ThrowsAsync<PostgresException>(() => door.Writer.Write(app, dashboard, version, "runs", entry, default));
        await Dashboards.AllowEdits(app, dashboard, version, true, default);
        using var written = JsonDocument.Parse(await door.Writer.Write(app, dashboard, version, "runs", entry, default));
        var id = written.RootElement.GetProperty("id").GetGuid();
        Assert.Equal(app, (Guid)(await MemoryRows.Scalar(S, "SELECT written_by FROM dashboard_writes WHERE id=@w", ("w", id)))!);
        Assert.Equal("household", await MemoryRows.Scalar(S, "SELECT coalesce(r.metadata->>'by','household') FROM resources r JOIN dashboard_writes w ON w.entry=r.id WHERE w.id=@w", ("w", id)));
        await door.Writer.Undo(app, id, default);
        // The owner's change is no guest's: nothing about it in the share's history.
        Assert.DoesNotContain((await History(app, share)), h => (string?)h!["event"] is "changed" or "change_undone");
        // The app's Sharing tool turns it off and on, and takes exactly share, version and on.
        Assert.True(AppSharing.Allowed(JsonSerializer.SerializeToElement(new { op = "changes", share = share.ToString("D"), version, on = false })));
        foreach (var bad in new object[] { new { op = "changes", share = share.ToString("D"), version, on = "yes" }, new { op = "changes", share = share.ToString("D"), on = true },
            new { op = "changes", share = share.ToString("D"), version, on = true, dashboard = dashboard.ToString("D") }, new { op = "changes", version, on = true } })
            Assert.False(AppSharing.Allowed(JsonSerializer.SerializeToElement(bad)));
        var settings = FakeAccess.Settings;
        using var services = new ServiceCollection().AddSingleton(Shares).AddSingleton(settings).BuildServiceProvider();
        async Task<JsonObject> Call(object args)
        {
            var (status, result) = await AppSharing.Call(services, settings, app, JsonSerializer.SerializeToElement(args), default);
            Assert.Equal(200, status);
            return JsonSerializer.SerializeToNode(result)!["structuredContent"]!.AsObject();
        }
        Assert.False((bool)(await Call(new { op = "changes", share = share.ToString("D"), version, on = false }))["share"]!["changes"]!["on"]!);
        Assert.Contains("version", (string?)(await Call(new { op = "changes", share = share.ToString("D"), version = version + 1, on = true }))["reason"]);
        Assert.True((bool)(await Call(new { op = "changes", share = share.ToString("D"), version, on = true }))["share"]!["changes"]!["on"]!);
    }

    // Rework 1 (C1): every Sheet or Doc change is named in the share's history before Google is asked; one Google got and
    // never answered stays pending, is never made again, and Settings > Sharing lists it as unknown.
    [PostgresFact] public async Task ASheetChangeIsNamedBeforeGoogleIsAsked_AndOneLeftUnansweredIsListedAsUnknown()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex");
        await using var door = await Door.Open(fixture, access.Tokens());
        var token = await DoorToken();
        var (dashboard, version) = await Save(house, Garden());
        var share = await Shared(app, dashboard, version, true, alex);
        object Cells(string at, object value) => new { revision = door.Google.Version.ToString(), cells = at, values = new[] { new[] { value } } };

        var (_, made) = await door.Send(token, access.Token(alex), Write(share, "cells", Cells("B2", 1200)));
        Assert.True((bool)made["ok"]!, made.ToJsonString());
        var history = await History(app, share);
        var begun = history.Single(h => (string?)h!["event"] == "change_begun")!;
        Assert.Equal((alex, "cells", "sheet", "Budget 2026", "made"), ((string?)begun["detail"]!["email"], (string?)begun["detail"]!["name"],
            (string?)begun["detail"]!["kind"], (string?)begun["detail"]!["file"], (string?)begun["outcome"]));
        // Newest first: the change came after its start.
        Assert.True(history.IndexOf(history.Single(h => (string?)h!["event"] == "changed")) < history.IndexOf(begun));
        Assert.Empty((await Shares.List(app, dashboard, default)).Single()!["changes"]!["unsettled"]!.AsArray());

        // Google makes the next change and its answer is lost on the way back.
        door.Google.DropAnswers = true;
        var request = Guid.NewGuid();
        var lost = Write(share, "cells", Cells("B3", 90), request);
        var (status, unknown) = await door.Send(token, access.Token(alex), lost);
        door.Google.DropAnswers = false;
        Assert.Equal((HttpStatusCode.OK, false, "unknown", GuestRefused.Unknown), (status, (bool)unknown["ok"]!, (string?)unknown["code"], (string?)unknown["reason"]));
        Assert.Equal("90", door.Google.Sheet[2][1]!.ToJsonString());
        Assert.Equal(1L, await Count("SELECT count(*) FROM dashboard_share_writes WHERE request=@r AND state='pending' AND unknown_at IS NOT NULL", ("r", request)));
        // Asked again, it is never made again.
        var calls = door.Google.Handler.Requests.Count;
        Assert.Equal("pending", (string?)(await door.Send(token, access.Token(alex), lost)).Answer["code"]);
        Assert.Equal(calls, door.Google.Handler.Requests.Count);
        // Settings > Sharing lists it, as unknown, with who asked, the write and its file; its history line says the same.
        var changes = (await Shares.List(app, dashboard, default)).Single()!["changes"]!;
        var unsettled = changes["unsettled"]!.AsArray().Single()!;
        Assert.Equal((alex, "cells", "sheet", "Budget 2026", "unknown", 1L), ((string?)unsettled["email"], (string?)unsettled["name"],
            (string?)unsettled["kind"], (string?)unsettled["file"], (string?)unsettled["outcome"], (long)changes["unsettledCount"]!));
        Assert.Equal("unknown", (string?)(await History(app, share)).First(h => (string?)h!["event"] == "change_begun")!["outcome"]);
        // Nothing claims it was made: one write recorded, the first.
        Assert.Equal(1L, await Count("SELECT count(*) FROM dashboard_writes WHERE dashboard_id=@d", ("d", dashboard)));
    }

    // Rework 1 (C1): a change Google made is recorded against the declaration it began under, even when Allow edits went off
    // meanwhile, and on the engine's own deadline, even when the guest's request ended meanwhile; the owner undoes both.
    [PostgresFact] public async Task AChangeGoogleMadeIsRecorded_WhatEverHappensToAllowEditsOrTheGuestsRequest()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex");
        await using var door = await Door.Open(fixture, access.Tokens());
        var token = await DoorToken();
        var (dashboard, version) = await Save(house, Garden());
        var share = await Shared(app, dashboard, version, true, alex);
        object Cells(string at, object value) => new { revision = door.Google.Version.ToString(), cells = at, values = new[] { new[] { value } } };
        async Task<Guid> Recorded(Guid request)
        {
            for (var i = 0; i < 100 && await Count("SELECT count(*) FROM dashboard_share_writes WHERE request=@r AND state='done'", ("r", request)) == 0; i++)
                await Task.Delay(100);
            return (Guid)(await MemoryRows.Scalar(S, "SELECT write_id FROM dashboard_share_writes WHERE request=@r AND state='done'", ("r", request)))!;
        }

        // Allow edits turned off while Google makes it.
        door.Google.OnChange = _ => Dashboards.AllowEdits(app, dashboard, version, false, default).GetAwaiter().GetResult();
        var first = Guid.NewGuid();
        var (_, made) = await door.Send(token, access.Token(alex), Write(share, "cells", Cells("B2", 1300), first));
        door.Google.OnChange = null;
        Assert.True((bool)made["ok"]!, made.ToJsonString());
        Assert.Equal("1300", door.Google.Sheet[1][1]!.ToJsonString());
        // The next change is refused, as Allow edits says.
        Assert.Equal("edits_off", (string?)(await door.Send(token, access.Token(alex), Write(share, "cells", Cells("B2", 1400)))).Answer["code"]);

        // The guest's request ends while Google makes it: the engine goes on, and records it.
        await Dashboards.AllowEdits(app, dashboard, version, true, default);
        using var leave = new CancellationTokenSource();
        door.Google.OnChange = _ => { leave.Cancel(); Thread.Sleep(300); };
        var second = Guid.NewGuid();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => door.Send(token, access.Token(alex), Write(share, "cells", Cells("B3", 95), second), leave.Token));
        door.Google.OnChange = null;
        var write = await Recorded(second);
        Assert.Equal("95", door.Google.Sheet[2][1]!.ToJsonString());
        Assert.Contains(await History(app, share), h => (string?)h!["event"] == "changed" && (string?)h!["detail"]!["request"] == second.ToString("D"));

        // Each is the owner's to undo, as any guest change.
        await door.Writer.Undo(app, write, default);
        await door.Writer.Undo(app, await Recorded(first), default);
        Assert.Equal(("1000", "=B2/10"), (door.Google.Sheet[1][1]!.ToJsonString(), (string?)door.Google.Sheet[2][1]));
        Assert.Empty((await Shares.List(app, dashboard, default)).Single()!["changes"]!["unsettled"]!.AsArray());
    }

    // Rework 1 (C3): the owner's off, remove and end lock the share; a guest's write waits for them and is then refused, so
    // the history never says a guest changed it after changes went off.
    [PostgresFact] public async Task AWriteWaitsForTheOwnersOff_AndIsThenRefused()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex");
        await using var door = await Door.Open(fixture, access.Tokens());
        var token = await DoorToken();
        var (dashboard, version) = await Save(house, Garden());
        var share = await Shared(app, dashboard, version, true, alex);
        await using var owner = await S.OpenConnectionAsync();
        await using var tx = await owner.BeginTransactionAsync();
        await using (var off = new NpgsqlCommand("SELECT share_changes(@p,@s,@v,false)", owner, tx))
        {
            off.Parameters.AddWithValue("p", app); off.Parameters.AddWithValue("s", share); off.Parameters.AddWithValue("v", version);
            await off.ExecuteNonQueryAsync();
        }
        var log = door.Send(token, access.Token(alex), Write(share, "runs", new { note = "DEMO" }));
        var cells = door.Send(token, access.Token(alex), Write(share, "cells", new { revision = door.Google.Version.ToString(), cells = "B2", values = new[] { new object[] { 5 } } }));
        await Task.Delay(700);
        Assert.False(log.IsCompleted || cells.IsCompleted);
        await tx.CommitAsync();
        Assert.Equal(["changes_off", "changes_off"], (await Task.WhenAll(log, cells)).Select(r => (string?)r.Answer["code"]));
        Assert.DoesNotContain(await History(app, share), h => (string?)h!["event"] is "changed" or "change_begun");
        Assert.Equal(0L, await Count("SELECT count(*) FROM dashboard_writes WHERE dashboard_id=@d", ("d", dashboard)));
        Assert.DoesNotContain(door.Google.Handler.Requests, r => r.StartsWith("PUT ", StringComparison.Ordinal));
    }

    // Rework 1 (C5, P1): a guest is told a few fixed sentences, never a file's name or how the install is set up; a value
    // with a NUL is refused before Google is asked.
    [PostgresFact] public async Task AGuestIsToldFixedSentences_AndANulIsRefusedWithNothingSent()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex");
        await using var door = await Door.Open(fixture, access.Tokens());
        var token = await DoorToken();
        var (dashboard, version) = await Save(house, Garden());
        var share = await Shared(app, dashboard, version, true, alex);
        object Cells(object value) => new { revision = door.Google.Version.ToString(), cells = "B2", values = new[] { new[] { value } } };
        async Task<string?> Stored(Guid request) => (string?)await MemoryRows.Scalar(S, "SELECT answer::text FROM dashboard_share_writes WHERE request=@r", ("r", request));

        // A NUL in a cell: refused before anything starts, nothing sent, nothing pending, no request kept.
        var nul = Guid.NewGuid();
        var (_, refused) = await door.Send(token, access.Token(alex), Write(share, "cells", Cells("Paid\u0000"), nul));
        Assert.Equal((false, GuestRefused.NotTaken), ((bool)refused["ok"]!, (string?)refused["reason"]));
        Assert.DoesNotContain(door.Google.Handler.Requests, r => !r.StartsWith("GET ", StringComparison.Ordinal) && r.Contains("sheets.googleapis.com", StringComparison.Ordinal));
        Assert.Equal(0L, await Count("SELECT count(*) FROM dashboard_share_writes WHERE request=@r", ("r", nul)));
        // The file can't be read: the adapter's own words name the install's Google access and the file; the guest's don't.
        door.Google.Forbidden.Add("budget");
        var forbidden = Guid.NewGuid();
        var (_, cant) = await door.Send(token, access.Token(alex), Write(share, "cells", Cells(1), forbidden));
        door.Google.Forbidden.Remove("budget");
        Assert.Equal(GuestRefused.NotMade, (string?)cant["reason"]);
        Assert.DoesNotContain("Budget 2026", await Stored(forbidden));
        Assert.DoesNotContain("install", await Stored(forbidden));
        // Read too long ago: the stale sentence, which says what to do.
        var (_, stale) = await door.Send(token, access.Token(alex), Write(share, "cells", new { revision = "1", cells = "B2", values = new[] { new object[] { 1 } } }));
        Assert.Equal(GuestRefused.Stale, (string?)stale["reason"]);
        // Made: what it did, never the file's or tab's name, now and asked again.
        var made = Guid.NewGuid();
        var (_, ok) = await door.Send(token, access.Token(alex), Write(share, "cells", Cells(1250), made));
        Assert.Equal("Set B2", (string?)ok["write"]!["summary"]);
        Assert.DoesNotContain("Budget", await Stored(made));
        // A log entry's own rules speak of the change alone.
        Assert.Equal("value is a number.", (string?)(await door.Send(token, access.Token(alex), Write(share, "runs", new { metric = "rain", value = "lots", unit = "mm" }))).Answer["reason"]);
        // The owner's history keeps the summary that names the file.
        Assert.Contains(await History(app, share), h => (string?)h!["event"] == "changed" && (string?)h!["detail"]!["summary"] == "Set B2 in Budget 2026 › Budget");
    }

    // Rework 2 (N1, C1): text that can't be read or stored (half of a character, \ud800, or a control character), anywhere
    // in a change, a log note's as a Sheet's or a Doc's, is refused before anything starts: nothing pending, nothing begun,
    // nothing listed, never a 500. Only a change sent to Google can be unknown: a 5xx after it was sent is.
    [PostgresFact] public async Task TextThatCantBeRead_IsRefusedBeforeAnythingStarts_AndOnlyASentChangeIsUnknown()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex");
        await using var door = await Door.Open(fixture, access.Tokens());
        var token = await DoorToken();
        var (dashboard, version) = await Save(house, Garden());
        var share = await Shared(app, dashboard, version, true, alex);
        string Raw(string name, string change, Guid request) =>
            $$"""{"op":"write","share":"{{share:D}}","request":"{{request:D}}","name":"{{name}}","change":{{change}}}""";
        var revision = door.Google.Version.ToString();
        int Changes() => door.Google.Handler.Requests.Count(r => !r.StartsWith("GET ", StringComparison.Ordinal));
        var sent = Changes();
        foreach (var (name, change) in new[]
        {
            ("cells", $$"""{"revision":"{{revision}}","cells":"B4","values":[["Paid \ud800"]]}"""),
            ("cells", """{"revision":"\udc00","cells":"B4","values":[["x"]]}"""),
            ("cells", $$"""{"revision":"{{revision}}","cells":"B4","values":[["Paid\u0007"]]}"""),
            ("notes", $$"""{"revision":"{{revision}}","text":"DEMO \ud800 taper"}"""),
            ("runs", """{"note":"DEMO \ud800"}"""),
            ("runs", """{"note":"DEMO","x\ud800":1}"""),
        })
        {
            var request = Guid.NewGuid();
            var (status, answer) = await door.Send(token, access.Token(alex), Raw(name, change, request));
            Assert.True(status == HttpStatusCode.OK, $"{name} {change}: {status} {answer.ToJsonString()}");
            Assert.Equal((false, "refused", GuestRefused.NotTaken), ((bool)answer["ok"]!, (string?)answer["code"], (string?)answer["reason"]));
            Assert.Equal(0L, await Count("SELECT count(*) FROM dashboard_share_writes WHERE request=@r", ("r", request)));
        }
        Assert.Equal(sent, Changes());
        Assert.DoesNotContain(await History(app, share), h => (string?)h!["event"] is "change_begun" or "changed");
        Assert.Empty((await Shares.List(app, dashboard, default)).Single()!["changes"]!["unsettled"]!.AsArray());
        Assert.Equal(0L, await Count("SELECT count(*) FROM dashboard_writes WHERE dashboard_id=@d", ("d", dashboard)));
        // Half of a character in the door's own question (the write's name): not a question it takes, a 400, never a 500.
        var (bad, _) = await door.Send(token, access.Token(alex), $$"""{"op":"write","share":"{{share:D}}","request":"{{Guid.NewGuid():D}}","name":"r\ud800","change":{} }""");
        Assert.Equal(HttpStatusCode.BadRequest, bad);

        // Sent, and Google answered with its own failure (a 503): it may have been made, so unknown and listed, never refused.
        door.Google.ChangeFails = HttpStatusCode.ServiceUnavailable;
        var busy = Guid.NewGuid();
        var (_, unknown) = await door.Send(token, access.Token(alex), Write(share, "cells", new { revision = door.Google.Version.ToString(), cells = "B3", values = new[] { new object[] { 95 } } }, busy));
        door.Google.ChangeFails = null;
        Assert.Equal((false, "unknown", GuestRefused.Unknown), ((bool)unknown["ok"]!, (string?)unknown["code"], (string?)unknown["reason"]));
        Assert.Equal(1L, await Count("SELECT count(*) FROM dashboard_share_writes WHERE request=@r AND state='pending' AND unknown_at IS NOT NULL", ("r", busy)));
        Assert.Equal("unknown", (string?)(await Shares.List(app, dashboard, default)).Single()!["changes"]!["unsettled"]!.AsArray().Single()!["outcome"]);
    }

    // Rework 2 (N3): a file's title longer than the app takes (more than 200 UTF-16 units, an emoji counting two) is cut to
    // fit wherever a share lists it, never passed on whole: the declared writes, a change not settled and its history line.
    [PostgresFact] public async Task ALongFileTitle_IsCutToFit_WhereverAShareListsIt()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex");
        await using var door = await Door.Open(fixture, access.Tokens());
        var token = await DoorToken();
        var longTitle = "DEMO " + new string('b', 250);
        var emoji = string.Concat(Enumerable.Repeat("\U0001F331", 150));
        var draft = Garden();
        var (dashboard, version) = await Dashboards.Save(house, null, null, draft, [new(Budget, longTitle), new(Plan, emoji)], draft.Note, default);
        var share = await Shared(app, dashboard, version, true, alex);
        static void Fits(string? title, string whole)
        {
            Assert.NotNull(title);
            Assert.InRange(title!.Length, 1, 200);
            Assert.StartsWith(title, whole, StringComparison.Ordinal);
            Assert.False(char.IsHighSurrogate(title[^1]));
        }
        var writes = (await Shares.List(app, dashboard, default)).Single()!["changes"]!["writes"]!.AsArray();
        Fits((string?)writes.Single(w => (string?)w!["name"] == "cells")!["title"], longTitle);
        Fits((string?)writes.Single(w => (string?)w!["name"] == "notes")!["title"], emoji);
        // A change left unknown: its file, in the list and in the history, cut the same way.
        door.Google.DropAnswers = true;
        await door.Send(token, access.Token(alex), Write(share, "cells", new { revision = door.Google.Version.ToString(), cells = "B3", values = new[] { new object[] { 1 } } }));
        door.Google.DropAnswers = false;
        Fits((string?)(await Shares.List(app, dashboard, default)).Single()!["changes"]!["unsettled"]!.AsArray().Single()!["file"], longTitle);
        Fits((string?)(await History(app, share)).Single(h => (string?)h!["event"] == "change_begun")!["detail"]!["file"], longTitle);
    }

    // Rework 1 (C2): the share's history pages with a cursor, so a guest's change and its Undo stay reachable however many
    // entries follow; one person's entries alone on request.
    [PostgresFact] public async Task TheHistoryPagesWithACursor_SoEveryChangeStaysReachable()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex"); var sam = Mail("sam");
        await using var door = await Door.Open(fixture, access.Tokens());
        var token = await DoorToken();
        var (dashboard, version) = await Save(house, Garden());
        var share = await Shared(app, dashboard, version, true, alex, sam);
        Assert.True((bool)(await door.Send(token, access.Token(alex), Write(share, "runs", new { note = "DEMO" }))).Answer["ok"]!);
        // 150 entries follow it (as a flood of another guest's would).
        await Scoped.Execute(S, """
            INSERT INTO dashboard_share_history(share_id,event,detail,person,by_principal)
            SELECT @s,'opened',jsonb_build_object('email',p.email),p.id,p.guest FROM dashboard_share_people p, generate_series(1,150) WHERE p.share_id=@s AND p.email=@e
            """, ("s", share), ("e", sam));
        async Task<List<JsonNode>> All(string? email)
        {
            var seen = new List<JsonNode>(); long? before = null;
            do
            {
                var page = await Shares.History(app, share, before, email, default);
                var entries = page["history"]!.AsArray();
                Assert.InRange(entries.Count, 1, 100);
                seen.AddRange(entries.Select(e => e!.DeepClone()));
                before = page["next"] is JsonValue next ? (long)next : null;
            }
            while (before is not null);
            return seen;
        }
        Assert.Equal(100, (await Shares.History(app, share, null, null, default))["history"]!.AsArray().Count);
        var everything = await All(null);
        Assert.Equal(everything.Count, everything.Select(e => e.ToJsonString()).Count() );
        var changed = everything.Single(h => (string?)h["event"] == "changed");
        Assert.Equal((alex, false), ((string?)changed["detail"]!["email"], (bool)changed["undone"]!));
        Assert.Equal("made", (string?)everything.Last()["event"]);
        // Undone, it says so wherever it is; alex's own entries hold the change and its undo, and none of sam's.
        await door.Writer.Undo(app, Guid.Parse((string)changed["detail"]!["write"]!), default);
        var mine = await Shares.History(app, share, null, alex, default);
        Assert.Null(mine["next"]);
        var alexs = mine["history"]!.AsArray();
        Assert.True((bool)alexs.Single(h => (string?)h!["event"] == "changed")!["undone"]!);
        Assert.Contains(alexs, h => (string?)h!["event"] == "change_undone");
        Assert.All(alexs, h => Assert.Equal(alex, (string?)h!["detail"]!["email"]));
        Assert.True((bool)(await All(null)).Single(h => (string?)h["event"] == "changed")["undone"]!);
        // The app's Sharing tool takes before and email, and nothing else new.
        Assert.True(AppSharing.Allowed(JsonSerializer.SerializeToElement(new { op = "history", share = share.ToString("D"), before = 5, email = alex })));
        foreach (var bad in new object[] { new { op = "history", share = share.ToString("D"), before = 0 }, new { op = "history", share = share.ToString("D"), before = "5" },
            new { op = "history", share = share.ToString("D"), limit = 5 }, new { op = "history", before = 5 } })
            Assert.False(AppSharing.Allowed(JsonSerializer.SerializeToElement(bad)));
    }

    // Every event a share's history took before this migration stays valid after it, another migration's snapshot_made
    // among them (the dashboard snapshots one, which may run first); an unknown event is refused.
    [PostgresFact] public async Task EveryHistoryEvent_SnapshotMadeAmongThem_StaysValid()
    {
        var app = await App(); var house = await House();
        var (dashboard, version) = await Save(house, Garden());
        var share = await Shared(app, dashboard, version, false, Mail("alex"));
        foreach (var e in new[] { "made", "person_added", "person_removed", "first_opened", "opened", "end_changed", "version_held", "version_confirmed",
            "version_kept", "ended", "changes_on", "changes_off", "change_begun", "changed", "change_undone", "snapshot_made" })
            await Scoped.Execute(S, "INSERT INTO dashboard_share_history(share_id,event,detail) VALUES(@s,@e,'{}')", ("s", share), ("e", e));
        await Assert.ThrowsAsync<PostgresException>(() => Scoped.Execute(S, "INSERT INTO dashboard_share_history(share_id,event,detail) VALUES(@s,'made_up_event','{}')", ("s", share)));
    }
}
