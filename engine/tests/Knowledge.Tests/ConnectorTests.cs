using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge;
using Knowledge.Adapters;
using Knowledge.Cli;
using Knowledge.Connectors;
using Knowledge.Relationships;

namespace Knowledge.Tests;

// The connector host's contract checks, without a database: a provider's descriptor read and checked against this host,
// an upgrade that would strand what connections use refused, the client's refusals in its own words, and the install
// command's manifest and host token steps (docs/dev/connectors.md, contracts/connectors/README.md).
public sealed class ConnectorProtocolTests
{
    static ConnectorDescriptor Parsed(FakeBoard board) => ConnectorProtocol.Parse(JsonSerializer.SerializeToElement(board.Descriptor()));
    static readonly IReadOnlySet<string> None = new HashSet<string>();

    [Fact] public void A_descriptor_is_read_whole_and_checked_against_this_host()
    {
        var board = new FakeBoard();
        var d = Parsed(board);
        Assert.Equal(("board", "1.0.0", 1), (d.Id, d.Version, ConnectorProtocol.Chosen(d.Protocol)));
        Assert.Equal("board-cards", Assert.Single(d.Providers).Id);
        Assert.Equal(("card", "note"), (d.Resources[0].Type, d.Resources[0].Kind));
        Assert.Equal("card.rename", d.Action("card.rename")!.Undo);
        ConnectorProtocol.Check(d, "board", "1.0.0", None, None);

        Assert.Contains("protocol 2", Assert.Throws<ConnectorRefused>(() =>
            ConnectorProtocol.Check(Parsed(new FakeBoard { Protocol = [2] }), "board", "1.0.0", None, None)).Message);
        Assert.Contains("calls itself board, not other", Assert.Throws<ConnectorRefused>(() => ConnectorProtocol.Check(d, "other", "1.0.0", None, None)).Message);
        Assert.Contains("version 1.0.0, not 2.0.0", Assert.Throws<ConnectorRefused>(() => ConnectorProtocol.Check(d, "board", "2.0.0", None, None)).Message);
        Assert.Contains("already belongs", Assert.Throws<ConnectorRefused>(() =>
            ConnectorProtocol.Check(d, "board", "1.0.0", new HashSet<string> { "board-cards" }, None)).Message);
        Assert.Contains("built-in adapter", Assert.Throws<ConnectorRefused>(() =>
            ConnectorProtocol.Check(d, "board", "1.0.0", None, new HashSet<string> { "board" })).Message);
    }

    [Fact] public void A_descriptor_outside_the_contract_is_refused_member_by_member()
    {
        JsonObject Changed(Action<JsonObject> change) { var d = new FakeBoard().Descriptor(); change(d); return d; }
        void Refused(JsonObject descriptor, string words) =>
            Assert.Contains(words, Assert.Throws<ConnectorRefused>(() => ConnectorProtocol.Parse(JsonSerializer.SerializeToElement(descriptor))).Message);
        Refused(Changed(d => d["providers"]![0]!["policy"] = "archive"), "live or reference");
        Refused(Changed(d => d["capabilities"] = new JsonArray("resources.list")), "health capability");
        Refused(Changed(d => d["resources"]![0]!["provider"] = "elsewhere"), "names one of the providers");
        Refused(Changed(d => d["actions"]![0]!["undo"] = "card.nothing"), "undo is an action");
        Refused(Changed(d => d["actions"]![0]!["input"]!["revision"] = new JsonObject { ["type"] = "string" }), "input revision");
        Refused(Changed(d => d["connector"]!["id"] = "Board"), "connector.id");
        Refused(Changed(d => d["capabilities"] = new JsonArray("health", "resources.list")), "without the actions capability");
    }

    [Fact] public void An_upgrade_keeps_every_provider_type_and_action_connections_use()
    {
        var before = Parsed(new FakeBoard());
        ConnectorProtocol.CheckUpgrade(before, Parsed(new FakeBoard { Version = "1.1.0" }));
        Assert.Contains("drops the action card.rename", Assert.Throws<ConnectorRefused>(() =>
            ConnectorProtocol.CheckUpgrade(before, Parsed(new FakeBoard { Version = "1.2.0", Rename = "card.retitle" }))).Message);
    }

    [Fact] public async Task The_client_refuses_in_its_own_words_and_never_repeats_a_key()
    {
        var board = new FakeBoard();
        var client = new ConnectorClient(board.Handler);
        var target = new ConnectorTarget(FakeBoard.Endpoint, board.Token, 1, Guid.NewGuid(), null);
        Assert.Equal("board-alex", (await client.Health(target, FakeBoard.AlexKey, default)).Account);
        var wrong = await Assert.ThrowsAsync<ConnectorCallFailed>(() => client.Health(target, "not-a-key-that-opens-anything", default));
        Assert.Equal(ConnectorCallFailed.Unauthorized, wrong.Kind);
        Assert.DoesNotContain("not-a-key", wrong.Message, StringComparison.Ordinal);
        var host = await Assert.ThrowsAsync<ConnectorCallFailed>(() => client.Health(target with { HostToken = "someone-else-entirely" }, FakeBoard.AlexKey, default));
        Assert.Equal(ConnectorCallFailed.Host, host.Kind);
        board.Down = true;
        Assert.Equal(ConnectorCallFailed.Unreachable, (await Assert.ThrowsAsync<ConnectorCallFailed>(() => client.Health(target, FakeBoard.AlexKey, default))).Kind);
    }

    [Fact] public void The_install_command_checks_the_manifest_and_makes_the_host_token_once()
    {
        var output = new StringWriter();
        Assert.Equal(0, ConnectorCommand.Manifest("""
            { "id": "reference", "name": "Reference board", "version": "1.0.0", "protocol": [1],
              "service": "connector-reference", "port": 8080, "compose": "compose.yaml", "docs": "README.md" }
            """, output));
        Assert.Equal("id=reference\nversion=1.0.0\nservice=connector-reference\nport=8080\ncompose=compose.yaml\n", output.ToString().ReplaceLineEndings("\n"));
        Assert.Contains("built-in adapter", Assert.Throws<ConnectorRefused>(() => ConnectorCommand.Manifest(
            """{ "id": "drive", "name": "x", "version": "1.0.0", "protocol": [1], "service": "s1", "port": 1, "compose": "c.yaml" }""", TextWriter.Null)).Message);
        Assert.Contains("compose", Assert.Throws<ConnectorRefused>(() => ConnectorCommand.Manifest(
            """{ "id": "board", "name": "x", "version": "1.0.0", "protocol": [1], "service": "s1", "port": 1, "compose": "../evil.yaml" }""", TextWriter.Null)).Message);
        Assert.Contains("protocol", Assert.Throws<ConnectorRefused>(() => ConnectorCommand.Manifest(
            """{ "id": "board", "name": "x", "version": "1.0.0", "protocol": [9], "service": "s1", "port": 1, "compose": "c.yaml" }""", TextWriter.Null)).Message);

        var root = Path.Combine(Path.GetTempPath(), "rhythm-connector-deploy-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var deploy = new DeployFolder(root);
            Assert.Equal(0, ConnectorCommand.Token(deploy, "board", output));
            var token = File.ReadAllText(deploy.AdapterSecret("connector-board", "host_token")).Trim();
            Assert.True(token.Length >= 40);
            ConnectorCommand.Token(deploy, "board", output);
            Assert.Equal(token, File.ReadAllText(deploy.AdapterSecret("connector-board", "host_token")).Trim());
            Assert.DoesNotContain(token, output.ToString(), StringComparison.Ordinal);
            // The engine owns it; the provider's container reads it with its group.
            Assert.Equal(new Owners.Rule(Owners.Engine, Owners.Plugin, Owners.Shared), Owners.AdapterSecret(deploy.AdapterSecret("connector-board", "host_token")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact] public void The_host_is_on_unless_turned_off_and_shows_only_installed_providers()
    {
        var on = AdapterRegistry.For(TestSettings.Use());
        Assert.Contains(on.Enabled, a => a is ConnectorHost);
        var off = AdapterRegistry.For(RhythmConfig.Parse("""
            version: 1
            people: [{ id: alex, name: Alex }]
            adapters: { connectors: { enabled: false } }
            """));
        Assert.DoesNotContain(off.Enabled, a => a is ConnectorHost);
        Assert.False(on.Shows("board-cards"));
    }
}

// The connector host through the engine's own paths, against the in-process fake provider and a real database: the
// install command's register step, two accounts with the same resource id, failures and disconnects that touch one
// account only, an action recorded before it is sent and read back after a lost answer, an upgrade that keeps
// everything connections hold, and the settings-managed connections with health apart from data age.
[Collection(SharedStateCollection.Name)]
public sealed class ConnectorDatabaseTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>, IDisposable
{
    const string AlexCard = "board-cards:board-alex:card-1", SamCard = "board-cards:board-sam:card-1";
    readonly string root = Path.Combine(Path.GetTempPath(), "rhythm-connectors-" + Guid.NewGuid().ToString("N")[..8]);
    readonly string? secretsBefore = Environment.GetEnvironmentVariable("RHYTHM_ADAPTER_SECRETS_DIR");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("RHYTHM_ADAPTER_SECRETS_DIR", secretsBefore);
        try { Directory.Delete(root, true); } catch (IOException) { }
    }

    sealed record Stack(ConnectorHost Host, AdapterRegistry Registry, Database Db, RelationshipHost Map, DashboardStore Dashboards,
        Guid App, string State);

    // One engine's worth of objects: a new Stack over the same database and folders is the engine after a restart.
    async Task<Stack> Start(FakeBoard board, Guid? keep = null)
    {
        var config = TestSettings.Use();
        var host = new ConnectorHost(new ConnectorClient(board.Handler), Path.Combine(root, "data"));
        host.Configure(new(new("connectors", new Dictionary<string, object?>()), config, fixture.Db, new Archive(Path.Combine(root, "archive"))));
        var registry = new AdapterRegistry([host]);
        host.Registry = registry;
        var db = new Database(fixture.Source, registry.Policies(config));
        var principals = new Principals(fixture.Source);
        var graph = await principals.System(Principals.GraphName, default);
        var state = Path.Combine(root, "state");
        var map = new RelationshipHost(db, () => RelationshipHostConfiguration.From(config, graph, state),
            c => new CatalogRelationshipSource(c, registry, (wanted, ct) => CatalogReader.Inventory(db, c.Principal, wanted, ct)), registry);
        // A restart keeps the app's token, so the app's principal stays the one that asked.
        var app = keep ?? (await principals.SyncApp(Principals.NewToken(), default))!.Value;
        return new(host, registry, db, map, new DashboardStore(fixture.Source), app, state);
    }

    // The install command's steps inside the engine image: the host token, then the descriptor read and recorded.
    async Task<string> Install(FakeBoard board, string version = "1.0.0")
    {
        var deploy = new DeployFolder(root);
        ConnectorCommand.Token(deploy, "board", TextWriter.Null);
        board.Token = File.ReadAllText(deploy.AdapterSecret("connector-board", "host_token")).Trim();
        Environment.SetEnvironmentVariable("RHYTHM_ADAPTER_SECRETS_DIR", deploy.AdapterSecrets);
        var output = new StringWriter();
        var code = await ConnectorCommand.Run(deploy, ["register", "board", "--service", "connector-board", "--port", "8080", "--version", version],
            TextReader.Null, output, default, new ConnectorClient(board.Handler), fixture.Source, (_, _) => Task.FromResult<string?>("""{"build":"0123456789ab"}"""));
        Assert.True(code == 0 || output.ToString().StartsWith("Refused", StringComparison.Ordinal), output.ToString());
        return output.ToString();
    }

    async Task Clean()
    {
        await using var cmd = fixture.Source.CreateCommand("""
            DELETE FROM dashboard_writes WHERE kind='action'; DELETE FROM connector_requests; DELETE FROM connector_events;
            DELETE FROM connector_connections; DELETE FROM connector_definitions; DELETE FROM job_cursors WHERE job='connector-list';
            DELETE FROM ingest_freshness WHERE plugin='cgm';
            DELETE FROM relationships WHERE source_id IN (SELECT id FROM resources WHERE provider='board-cards')
              OR target_id IN (SELECT id FROM resources WHERE provider='board-cards');
            DELETE FROM resources WHERE provider='board-cards';
            """);
        await cmd.ExecuteNonQueryAsync();
    }

    static async Task<Dictionary<string, GraphNode>> Stars(Stack s) =>
        (await s.Map.Read(s.App, null, null, default)).nodes.Where(n => n.provenance.sourceId == "board-cards").ToDictionary(n => n.id);

    async Task<string> Text(Stack s, string star)
    {
        var feeds = new DashboardFeeds(s.Db, s.Map, s.Registry);
        var feed = (await feeds.Read(s.App, [new DashboardFeed("one", "contents", star)], false, default))["feeds"]!["one"]!;
        return (string?)feed["text"] ?? $"unavailable: {feed["reason"]}";
    }

    async Task<long> Count(string sql, params (string, object)[] args)
    {
        await using var cmd = fixture.Source.CreateCommand(sql);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    [PostgresFact] public async Task Two_accounts_with_one_resource_id_list_read_and_hold_their_keys_apart()
    {
        await Clean();
        var board = new FakeBoard();
        Assert.StartsWith("Installed Fake board (board 1.0.0, protocol 1) at http://connector-board:8080.", await Install(board));
        var s = await Start(board);
        var alex = await s.Host.Connect("board", "alex", "Alex's board", FakeBoard.AlexKey, s.App, default);
        var sam = await s.Host.Connect("board", "sam", "Sam's board", FakeBoard.SamKey, s.App, default);
        Assert.Equal(("board-alex", "paused"), (alex.Account, alex.Mode));
        // One binding per account: the same key again is refused, and changes nothing.
        Assert.Contains("already connected", (await Assert.ThrowsAsync<ConnectorRefused>(() =>
            s.Host.Connect("board", "alex", "Again", FakeBoard.AlexKey, s.App, default))).Message);
        // Paused: nothing is listed yet.
        Assert.Equal("complete", await s.Map.Refresh(false, default));
        Assert.Empty(await Stars(s));
        await s.Host.SetMode(alex.Id, Connection.Observe, s.App, default);
        await s.Host.SetMode(sam.Id, Connection.Observe, s.App, default);
        Assert.Equal("complete", await s.Map.Refresh(false, default));

        var stars = await Stars(s);
        Assert.Equal(4, stars.Count);
        Assert.Equal(("Restock the pantry", "alex"), (stars[AlexCard].title, stars[AlexCard].resource.owner));
        Assert.Equal(("Plan the garden beds", "sam"), (stars[SamCard].title, stars[SamCard].resource.owner));
        Assert.All(stars.Values, n => Assert.Null(n.resource.content));
        // Each reads from its own account, with its own key.
        Assert.Contains("Rice and oats", await Text(s, AlexCard));
        Assert.Contains("Beans by the fence", await Text(s, SamCard));
        Assert.All(board.Calls.Where(c => c.Path == "/v1/resources/read"), c => Assert.Contains(c.Credential, new[] { FakeBoard.AlexKey, FakeBoard.SamKey }));
        // Opening a star reads it through the host too.
        Assert.Contains("Beans by the fence", Assert.Single((await s.Map.Read(s.App, null, null, default, new GraphQuery("content", SamCard))).nodes).resource.content);

        // No key in any stored row, and none in what Connections or a connected agent reads.
        foreach (var key in new[] { FakeBoard.AlexKey, FakeBoard.SamKey, board.Token })
        {
            Assert.Equal(0L, await Count("""
                SELECT (SELECT count(*) FROM connector_connections c WHERE c::text LIKE @k)+(SELECT count(*) FROM connector_definitions d WHERE d::text LIKE @k)
                  +(SELECT count(*) FROM connector_events e WHERE e::text LIKE @k)+(SELECT count(*) FROM resources r WHERE r::text LIKE @k)
                """, ("k", "%" + key + "%")));
            Assert.DoesNotContain(key, (await AppConnectors.Call(s.Host, s.App, JsonSerializer.SerializeToElement(new { }), default)).ToJsonString(), StringComparison.Ordinal);
            Assert.DoesNotContain(key, await new Retrieval(s.Db).Status(s.App, default), StringComparison.Ordinal);
        }
    }

    [PostgresFact] public async Task One_accounts_failure_disconnect_or_changes_never_touch_the_others_records_across_a_restart()
    {
        await Clean();
        var board = new FakeBoard();
        await Install(board);
        var s = await Start(board);
        var alex = await s.Host.Connect("board", "alex", "Alex's board", FakeBoard.AlexKey, s.App, default);
        var sam = await s.Host.Connect("board", "sam", "Sam's board", FakeBoard.SamKey, s.App, default);
        await s.Host.SetMode(alex.Id, Connection.Observe, s.App, default);
        await s.Host.SetMode(sam.Id, Connection.Observe, s.App, default);
        Assert.Equal("complete", await s.Map.Refresh(false, default));
        Assert.Equal(4, (await Stars(s)).Count);

        // Sam's listing fails: Alex's still lists, Sam's records stay, and only Sam's connection says so.
        board.FailingListings.Add("board-sam");
        board.Boards["board-alex"].Remove("card-2");
        board.Changed();
        Assert.Equal("complete", await s.Map.Refresh(false, default));
        var stars = await Stars(s);
        Assert.Contains(SamCard, stars.Keys);
        Assert.Contains("board-cards:board-sam:card-3", stars.Keys);
        Assert.DoesNotContain("board-cards:board-alex:card-2", stars.Keys);
        Assert.Contains(s.Map.Notes, n => n.Contains("listing failed", StringComparison.Ordinal));
        Assert.NotNull((await s.Host.Store.Connection(sam.Id, default))!.ListFailedAt);
        Assert.Null((await s.Host.Store.Connection(alex.Id, default))!.ListFailedAt);
        board.FailingListings.Clear();

        // Alex's key rotated (a key to another account is refused), renamed and paused: the ids hold.
        Assert.Contains("different account", (await Assert.ThrowsAsync<ConnectorRefused>(() => s.Host.Rotate(alex.Id, FakeBoard.SamKey, s.App, default))).Message);
        await s.Host.Rotate(alex.Id, FakeBoard.AlexKey, s.App, default);
        await s.Host.Rename(alex.Id, "Pantry board", s.App, default);
        // Sam disconnected: Sam's records leave at the next pass, Alex's stay.
        await s.Host.Disconnect(sam.Id, s.App, default);
        Assert.Null(s.Host.Credentials.Read(sam.Id));
        Assert.Equal("complete", await s.Map.Refresh(false, default));
        stars = await Stars(s);
        Assert.DoesNotContain(SamCard, stars.Keys);
        Assert.Contains(AlexCard, stars.Keys);

        // A restart: a new engine over the same database and folders lists Alex's board as before (its cursor says
        // nothing changed) and still serves its text.
        var again = await Start(board, s.App);
        var listed = board.Calls.Count(c => c.Path == "/v1/resources/list");
        Assert.Equal("complete", await again.Map.Refresh(false, default));
        Assert.Contains(AlexCard, (await Stars(again)).Keys);
        Assert.Contains("Rice and oats", await Text(again, AlexCard));
        Assert.Equal(listed + 1, board.Calls.Count(c => c.Path == "/v1/resources/list"));

        // Sam connects again: the same connection, id and all, and the same stars.
        var back = await again.Host.Connect("board", "sam", "Sam's board", FakeBoard.SamKey, again.App, default);
        Assert.Equal(sam.Id, back.Id);
        await again.Host.SetMode(back.Id, Connection.Observe, again.App, default);
        Assert.Equal("complete", await again.Map.Refresh(false, default));
        Assert.Contains(SamCard, (await Stars(again)).Keys);
    }

    [PostgresFact] public async Task A_dashboard_action_is_recorded_before_it_is_sent_and_a_lost_answer_is_read_back_once()
    {
        await Clean();
        var board = new FakeBoard();
        await Install(board);
        var s = await Start(board);
        var alex = await s.Host.Connect("board", "alex", "Alex's board", FakeBoard.AlexKey, s.App, default);
        await s.Host.SetMode(alex.Id, Connection.Observe, s.App, default);
        Assert.Equal("complete", await s.Map.Refresh(false, default));

        var principals = new Principals(fixture.Source);
        var harness = await principals.Create("connector-assistant-" + Guid.NewGuid().ToString("N")[..6], "harness", null, Path.Combine(root, "harness"), default);
        var draft = new DashboardDraft("Pantry", "", "<p>Pantry</p>", [new("card", "contents", AlexCard)], "First version.",
            [new("rename", "action", Star: AlexCard, Action: "card.rename")]);
        Assert.Null(draft.Problem());
        Assert.Contains("action names", new DashboardDraft("x", "", "<p>x</p>", [new("card", "contents", AlexCard)], "n",
            [new("rename", "action", Star: AlexCard)]).Problem());
        var (id, version) = await s.Dashboards.Save(harness, null, null, draft, [new(AlexCard, "Restock the pantry")], "First version.", default);
        await s.Dashboards.AllowEdits(s.App, id, version, true, default);
        var writer = new DashboardWriter(s.Map, s.Dashboards, s.Registry);
        JsonElement Change(string title, string revision) => JsonSerializer.SerializeToElement(new { title, revision });

        // Actions are off until the connection allows them.
        Assert.Contains("Actions are off", (await Assert.ThrowsAsync<DashboardWriteRefused>(() =>
            writer.Write(s.App, id, version, "rename", Change("Restock the cupboard", "r1"), default))).Message);
        await s.Host.SetMode(alex.Id, Connection.Operate, s.App, default);
        using var written = JsonDocument.Parse(await writer.Write(s.App, id, version, "rename", Change("Restock the cupboard", "r1"), default));
        Assert.Equal(("action", "Rename a card: Restock the pantry"), (written.RootElement.GetProperty("kind").GetString(), written.RootElement.GetProperty("summary").GetString()));
        Assert.Equal("Restock the cupboard", board.Boards["board-alex"]["card-1"].Title);
        var requestId = written.RootElement.GetProperty("target").GetProperty("requestId").GetString()!;
        var request = (await s.Host.Store.Request(Guid.Parse(requestId), default))!;
        Assert.Equal((ConnectorRequest.Applied, "rcpt-1"), (request.State, (string?)request.Receipt!["id"]));
        Assert.Equal(written.RootElement.GetProperty("id").GetGuid(), request.WriteId);

        // The page read r1; it is r2 now: refused, and recorded as refused.
        Assert.Contains("changed since", (await Assert.ThrowsAsync<DashboardWriteRefused>(() =>
            writer.Write(s.App, id, version, "rename", Change("Something else", "r1"), default))).Message);
        Assert.Equal(1L, await Count("SELECT count(*) FROM connector_requests WHERE state='rejected' AND code='revision_conflict'"));

        // Undo puts the title back with the declared undo action, under a request of its own.
        await writer.Undo(s.App, written.RootElement.GetProperty("id").GetGuid(), default);
        Assert.Equal("Restock the pantry", board.Boards["board-alex"]["card-1"].Title);
        Assert.Equal(1L, await Count("SELECT count(*) FROM connector_requests WHERE undoes=@r AND state='applied'", ("r", Guid.Parse(requestId))));

        // The answer is lost after the provider applied it: unknown, never sent again.
        board.DropNextAnswer = true;
        Assert.Contains("didn't hear back", (await Assert.ThrowsAsync<DashboardWriteRefused>(() =>
            writer.Write(s.App, id, version, "rename", Change("Restock the larder", "r3"), default))).Message);
        var lost = Assert.Single(await s.Host.Store.Open(TimeSpan.Zero, 10, default));
        Assert.Equal(ConnectorRequest.Unknown, lost.State);
        Assert.Equal(1, board.Applied[lost.Id.ToString("D")]);
        Assert.Equal(0L, await Count("SELECT count(*) FROM dashboard_writes WHERE target->>'requestId'=@r", ("r", lost.Id.ToString("D"))));

        // A request the engine recorded but stopped before sending: the provider never had it.
        var stranded = new ConnectorRequest(Guid.NewGuid(), alex.Id, "card.rename", "card-2", new JsonObject { ["title"] = "x" }, "r1", id, version, "rename",
            null, s.App, ConnectorRequest.Pending, null, null, null, null, null, null, 0, DateTimeOffset.UtcNow, null, null, null);
        await s.Host.Store.Begin(stranded, default);
        await Count("UPDATE connector_requests SET created_at=now()-interval '5 minutes' WHERE id=@r RETURNING 1", ("r", stranded.Id));

        // The engine restarts and reads both back: the lost one is applied (once) and recorded in the dashboard's history;
        // the stranded one was never received.
        var again = await Start(board, s.App);
        Assert.Equal(2, await again.Host.Recover((r, o) => ConnectorJobs.Record(again.Host, again.Dashboards, r, o, default), default));
        Assert.Equal(ConnectorRequest.Applied, (await again.Host.Store.Request(lost.Id, default))!.State);
        Assert.Equal(ConnectorRequest.NotApplied, (await again.Host.Store.Request(stranded.Id, default))!.State);
        Assert.Equal(1, board.Applied[lost.Id.ToString("D")]);
        Assert.Equal("Restock the larder", board.Boards["board-alex"]["card-1"].Title);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dashboard_writes WHERE target->>'requestId'=@r", ("r", lost.Id.ToString("D"))));
        Assert.Equal(0, await again.Host.Recover((r, o) => ConnectorJobs.Record(again.Host, again.Dashboards, r, o, default), default));
        Assert.Empty(await ConnectorJobs.Unrecorded(again.Host.Store, default));
        Assert.Equal(1L, await Count("SELECT count(*) FROM dashboard_writes WHERE target->>'requestId'=@r", ("r", lost.Id.ToString("D"))));
    }

    [PostgresFact] public async Task An_upgrade_keeps_ids_accounts_cursors_and_receipts_and_a_breaking_one_changes_nothing()
    {
        await Clean();
        var board = new FakeBoard();
        await Install(board);
        var s = await Start(board);
        var alex = await s.Host.Connect("board", "alex", "Alex's board", FakeBoard.AlexKey, s.App, default);
        await s.Host.SetMode(alex.Id, Connection.Operate, s.App, default);
        Assert.Equal("complete", await s.Map.Refresh(false, default));
        var cursor = await s.Host.Store.Checkpoint(alex.Id, default);
        Assert.NotNull(cursor);

        board.Version = "1.1.0";
        Assert.StartsWith("Upgraded Fake board (board) from 1.0.0 to 1.1.0, protocol 1: its 1 connection keep", await Install(board, "1.1.0"));
        var definition = (await s.Host.Store.Definition("board", default))!;
        Assert.Equal(("1.1.0", "1.0.0"), (definition.Version, definition.PreviousVersion));
        var kept = (await s.Host.Store.Connection(alex.Id, default))!;
        Assert.Equal(("board-alex", "Alex's board", Connection.Operate), (kept.Account, kept.Label, kept.Mode));
        Assert.Equal(cursor, await s.Host.Store.Checkpoint(alex.Id, default));
        Assert.Equal("complete", await s.Map.Refresh(false, default));
        Assert.Contains(AlexCard, (await Stars(s)).Keys);
        // Each register step records the engine build it ran beside, so the install and the upgrade show the same one.
        Assert.Equal(2L, await Count("SELECT count(*) FROM connector_events WHERE event='checked' AND detail='engine build 0123456789ab'"));

        // Breaking upgrades are refused and change nothing: an action dropped, another protocol, a version not the manifest's.
        board.Version = "1.2.0"; board.Rename = "card.retitle";
        Assert.Contains("drops the action card.rename", await Install(board, "1.2.0"));
        board.Rename = "card.rename"; board.Protocol = [2]; board.Version = "1.3.0";
        Assert.Contains("protocol 2", await Install(board, "1.3.0"));
        board.Protocol = [1];
        Assert.Contains("not 1.4.0", await Install(board, "1.4.0"));
        Assert.Equal("1.1.0", (await s.Host.Store.Definition("board", default))!.Version);
        Assert.Equal(3L, await Count("SELECT count(*) FROM connector_events WHERE event='refused'"));
        Assert.Equal(1L, await Count("SELECT count(*) FROM connector_events WHERE event='upgraded'"));
    }

    [PostgresFact] public async Task Settings_managed_connections_are_imported_once_with_health_apart_from_data_age()
    {
        await Clean();
        var config = TestSettings.Use();
        using var secrets = new TestSecrets().Drive();
        var google = new FakeGoogle();
        var drive = new Knowledge.Adapters.Drive.DriveAdapter(google.Handler);
        drive.Configure(new(new("drive", new Dictionary<string, object?> { ["enabled"] = "true", ["roots"] = new List<object> { "root-folder" } }),
            config, fixture.Db, new Archive(Path.Combine(root, "archive"))));
        var board = new FakeBoard();
        var host = new ConnectorHost(new ConnectorClient(board.Handler), Path.Combine(root, "data"));
        host.Configure(new(new("connectors", new Dictionary<string, object?>()), config, fixture.Db, new Archive(Path.Combine(root, "archive"))));
        var registry = new AdapterRegistry([drive, host]);
        host.Registry = registry;

        // Imported once, whatever how many starts: drive (an account adapter) and the two plugins the settings turn on.
        await ConnectorJobs.Import(registry, config, host.Store, default);
        await ConnectorJobs.Import(registry, config, host.Store, default);
        var rows = await host.Store.Connections(default);
        Assert.Equal(["cgm", "drive", "pump"], rows.Select(r => r.Connector).Order().ToArray());
        Assert.Equal(3L, await Count("SELECT count(*) FROM connector_events WHERE event='imported'"));
        var driveRow = rows.Single(r => r.Connector == "drive");
        Assert.Equal((Connection.Adapter, "settings", Connection.Observe, "drive"), (driveRow.Origin, driveRow.ManagedBy, driveRow.Mode, driveRow.Account));
        // rhythm.yaml is its one writer: Connections never changes it.
        Assert.Contains("rhythm.yaml manages", (await Assert.ThrowsAsync<ConnectorRefused>(() => host.SetMode(driveRow.Id, Connection.Paused, null, default))).Message);

        // A healthy check of old data: health ok, data age as old as it is.
        await Count("UPDATE connector_connections SET listed_at=now()-interval '30 days',listed_records=12 WHERE id=@id RETURNING 1", ("id", driveRow.Id));
        Assert.Equal("ok", (await host.Check(driveRow.Id, null, default)).HealthState);
        // A failed check keeps the last-known data's age.
        secrets.Remove("drive_read_token");
        var failed = await host.Check(driveRow.Id, null, default);
        Assert.Equal("unauthorized", failed.HealthState);
        Assert.Equal(12, failed.ListedRecords);
        // An ingest-only plugin: never reachable to check, its data age its last accepted call.
        await Count("""
            INSERT INTO ingest_freshness(plugin,provider,subject_id,last_accepted_at,last_observed_at) VALUES('cgm','cgm','alex',now()-interval '2 hours',now()-interval '3 hours')
            ON CONFLICT DO NOTHING RETURNING 1
            """);
        Assert.Equal("ingest-only", (await host.Check(rows.Single(r => r.Connector == "cgm").Id, null, default)).HealthState);

        var app = (await new Principals(fixture.Source).SyncApp(Principals.NewToken(), default))!.Value;
        var overview = await ConnectorStatus.Overview(fixture.Source, config, null, default);
        var shown = overview["connections"]!.AsArray().ToDictionary(c => (string)c!["connector"]!);
        Assert.Equal(("unauthorized", 12), ((string?)shown["drive"]!["health"]!["state"], (int?)shown["drive"]!["data"]!["records"]));
        Assert.StartsWith(DateTimeOffset.UtcNow.AddDays(-30).ToString("yyyy-MM-dd"), (string)shown["drive"]!["data"]!["syncedAt"]!);
        Assert.Equal("ingest-only", (string?)shown["cgm"]!["health"]!["state"]);
        Assert.NotNull(shown["cgm"]!["data"]!["syncedAt"]);
        // An optional connector the settings do not configure: listed, not configured, no connection.
        var garmin = overview["connectors"]!.AsArray().Single(c => (string?)c!["id"] == "garmin")!;
        Assert.False((bool)garmin["configured"]!);
        Assert.False(shown.ContainsKey("garmin"));
        Assert.Equal(ModelStatus.Build, (string?)overview["engine"]!["build"]);

        // A connected agent reads the same states, and no secret.
        var status = JsonNode.Parse(await new Retrieval(new Database(fixture.Source, registry.Policies(config))).Status(app, default))!;
        var agent = status["connections"]!.AsArray().ToDictionary(c => (string)c!["connector"]!);
        Assert.Equal("unauthorized", (string?)agent["drive"]!["health"]!["state"]);
        // It names the engine as the app does, and its schema and when it started.
        Assert.Equal((ModelStatus.Version, ModelStatus.Build, ModelStatus.Schema, ModelStatus.Started),
            ((string)status["engine"]!["version"]!, (string)status["engine"]!["build"]!, (int)status["engine"]!["schema"]!, (DateTimeOffset)status["engine"]!["started"]!));
        Assert.InRange(ModelStatus.Started, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow);
        Assert.Equal("ingest-only", (string?)agent["cgm"]!["health"]!["state"]);
        foreach (var secret in new[] { FakeGoogle.ReadRefresh, FakeGoogle.EditRefresh, TestSecrets.ClientJson })
            Assert.DoesNotContain(secret, status.ToJsonString(), StringComparison.Ordinal);
    }

    [PostgresFact] public async Task The_app_tool_lists_and_changes_connections_and_never_hands_back_a_key()
    {
        await Clean();
        var board = new FakeBoard();
        await Install(board);
        var s = await Start(board);
        Task<JsonObject> Call(object args) => AppConnectors.Call(s.Host, s.App, JsonSerializer.SerializeToElement(args), default);
        Assert.True(AppConnectors.Allowed(JsonSerializer.SerializeToElement(new { })));
        Assert.False(AppConnectors.Allowed(JsonSerializer.SerializeToElement(new { op = "connect", connector = "board" })));
        Assert.False(AppConnectors.Allowed(JsonSerializer.SerializeToElement(new { op = "check", connection = "not-a-uuid" })));
        Assert.False(AppConnectors.Allowed(JsonSerializer.SerializeToElement(new { op = "list", extra = 1 })));

        var listed = await Call(new { });
        var installed = listed["connectors"]!.AsArray().Single(c => (string?)c!["id"] == "board")!;
        Assert.Equal(("installed", "1.0.0", "Board key"), ((string?)installed["origin"], (string?)installed["version"], (string?)installed["credential"]!["label"]));

        var refused = await Call(new { op = "connect", connector = "board", label = "Alex's board", subject = "alex", credential = "not-a-board-key" });
        Assert.Equal((false, "The provider did not accept that key."), ((bool)refused["ok"]!, (string?)refused["reason"]));
        var made = await Call(new { op = "connect", connector = "board", label = "Alex's board", subject = "alex", credential = FakeBoard.AlexKey });
        Assert.True((bool)made["ok"]!);
        var connection = made["connection"]!;
        Assert.Equal(("paused", "present", "ok", "board-alex"), ((string?)connection["mode"], (string?)connection["credential"],
            (string?)connection["health"]!["state"], (string?)connection["account"]));
        var id = (string)connection["id"]!;
        Assert.Equal("observe", (string?)(await Call(new { op = "mode", connection = id, mode = "observe" }))["connection"]!["mode"]);
        Assert.Equal("Pantry", (string?)(await Call(new { op = "rename", connection = id, label = "Pantry" }))["connection"]!["label"]);
        Assert.True((bool)(await Call(new { op = "rotate", connection = id, credential = FakeBoard.AlexKey }))["ok"]!);
        Assert.Equal("ok", (string?)(await Call(new { op = "check", connection = id }))["connection"]!["health"]!["state"]);
        var gone = await Call(new { op = "disconnect", connection = id });
        Assert.Equal((true, true), ((bool)gone["ok"]!, (bool)gone["disconnected"]!));
        Assert.DoesNotContain((await Call(new { }))["connections"]!.AsArray(), c => (string?)c!["id"] == id);
        Assert.Equal("No such connection.", (string?)(await Call(new { op = "check", connection = id }))["reason"]);
        foreach (var answer in new[] { listed, made })
            Assert.DoesNotContain(FakeBoard.AlexKey, answer.ToJsonString(), StringComparison.Ordinal);
        // Every answer is the contract's shape.
        foreach (var answer in new[] { listed, refused, made, gone, await Call(new { }) })
            Schemas.Valid(Schemas.Folder("mcp"), "app_connectors.output.schema.json", answer);
    }
}
