using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Cli;
using Knowledge.Mcp;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Npgsql;

namespace Knowledge.Tests;

// Family sign-in (docs/dev/family-accounts.md sections 4 to 6, individual sign-in; docs/security.md, Signing in): screen codes, the
// Members page, the guest door's owner side for a signed-in adult, and the shared AI account's token. Every person, code,
// token and record is fictional: alex and sam.
public sealed class SignInDatabaseTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    static readonly string Mcp = Schemas.Folder("mcp");
    NpgsqlDataSource S => fixture.Source;

    async Task<(Guid Id, string Token)> SharedApp()
    {
        var token = Principals.NewToken();
        return ((await new Principals(S).SyncApp(token, default))!.Value, token);
    }

    async Task<string> Session(Guid app, string person)
    {
        var (code, _) = await new ViewerSessions(S).Invite(person, 15, default);
        var credential = Principals.NewToken();
        Assert.Equal(person, await new ViewerSessions(S).Enrol(app, code, credential, default));
        return credential;
    }

    [PostgresFact] public async Task A_screen_code_opens_a_household_only_session_that_is_never_the_shared_token()
    {
        var sessions = new ViewerSessions(S);
        var principals = new Principals(S);
        var (app, shared) = await SharedApp();
        var (code, expires) = await sessions.InviteScreen("kitchen", 15, default);
        Assert.InRange(expires, DateTimeOffset.UtcNow.AddMinutes(14), DateTimeOffset.UtcNow.AddMinutes(16));
        await Assert.ThrowsAsync<ArgumentException>(() => sessions.InviteScreen("Kitchen Screen", 15, default));
        await Assert.ThrowsAsync<ArgumentException>(() => sessions.InviteScreen("kitchen", 61, default));

        var credential = Principals.NewToken();
        Assert.Equal(new ViewerSessions.Opened(null, "kitchen"), await sessions.Open(app, code, credential, default));
        Assert.Equal(new ViewerSessions.Opened(null, null), await sessions.Open(app, code, Principals.NewToken(), default));
        var screen = await fixture.Db.Authenticate(credential, true, default);
        Assert.NotNull(screen);
        Assert.Equal("app", screen.Role);
        Assert.StartsWith(ViewerSessions.ScreenPrefix + "kitchen-", screen.Name);
        // Refused while signing in is off, as every session is; it speaks for no person and is no admin.
        Assert.Null(await fixture.Db.Authenticate(credential, false, default));
        Assert.Equal(new ViewerSessions.Login(null, "kitchen", false), await sessions.Who(screen.Id, default));
        Assert.Equal(new ViewerSessions.Login(null, null, false), await sessions.Who(app, default));
        // A screen reads the household view: the same subjects as the shared token, never a person's private scope.
        Assert.Equal(await Scoped.Scalar(S, "SELECT array_agg(x ORDER BY x) FROM readable_subjects(@p) x", ("p", app)),
            await Scoped.Scalar(S, "SELECT array_agg(x ORDER BY x) FROM readable_subjects(@p) x", ("p", screen.Id)));
        // A screen's credential opens no session, manages no share and is not the app's one login with no person: the
        // shared token's file taken back again finds the shared token, and a new one ends the screen with it.
        var (another, _) = await sessions.InviteScreen("hall", 15, default);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => sessions.Open(screen.Id, another, Principals.NewToken(), default));
        Assert.Equal("42501", await Scoped.Refused(() => Scoped.Scalar(S, "SELECT share_owner(@p)", ("p", screen.Id))));
        Assert.Equal(app, await principals.SyncApp(shared, default));
        Assert.NotNull(await fixture.Db.Authenticate(credential, true, default));
        // The database keeps a screen login a screen, and never a person's.
        await Assert.ThrowsAsync<PostgresException>(() => Scoped.Execute(S, "UPDATE principals SET person_id='alex' WHERE id=@p", ("p", screen.Id)));
        await Assert.ThrowsAsync<PostgresException>(() => Scoped.Execute(S, "UPDATE principals SET screen=false WHERE id=@p", ("p", screen.Id)));

        // rhythm viewer lists it by its screen and revoke --screen ends it and its waiting codes, nothing else.
        var deploy = new DeployFolder(Path.GetTempPath());
        async Task<string> Run(params string[] args)
        {
            var o = new StringWriter();
            Assert.Equal(0, await ViewerCommand.Run(deploy, args, o, sessions, new ViewerSettings(true)));
            return o.ToString();
        }
        Assert.Matches("Code for the screen porch: [0-9A-Z]{4}-[0-9A-Z]{4}-[0-9A-Z]{4}", await Run("invite", "--screen", "porch", "--minutes", "5"));
        Assert.Contains($"{screen.Name}\tscreen kitchen\t", await Run("list"));
        Assert.Contains("code waiting\tscreen porch", await Run("list"));
        var alex = await Session(app, "alex");
        Assert.Contains("Ended 1 session(s) of the screen kitchen and removed 0 unused code(s).", await Run("revoke", "--screen", "kitchen"));
        Assert.Null(await fixture.Db.Authenticate(credential, true, default));
        Assert.NotNull(await fixture.Db.Authenticate(alex, true, default));
        Assert.Contains("removed 1 unused code(s)", await Run("revoke", "--screen", "porch"));
        // token list names it a screen while it lasts; revoke --all ends screens too.
        var (last, _) = await sessions.InviteScreen("den", 15, default);
        var den = Principals.NewToken();
        Assert.Equal("den", (await sessions.Open(app, last, den, default)).Screen);
        Assert.Contains(await principals.List(default), t => t.Role == "screen" && t.Name.StartsWith(ViewerSessions.ScreenPrefix + "den-", StringComparison.Ordinal));
        await principals.RevokeAll(default);
        Assert.Null(await fixture.Db.Authenticate(den, true, default));
    }

    [PostgresFact] public async Task The_Members_page_opens_only_for_a_Family_admins_own_session()
    {
        await Scoped.Members(S, "alex", "sam");
        await Scoped.Execute(S, "UPDATE memberships SET role=CASE WHEN person_id='alex' THEN 'admin' ELSE 'member' END WHERE person_id IN ('alex','sam')");
        var (app, shared) = await SharedApp();
        var alex = await Session(app, "alex");
        var sam = await Session(app, "sam");
        var (screenCode, _) = await new ViewerSessions(S).InviteScreen("kitchen", 15, default);
        var screen = Principals.NewToken();
        await new ViewerSessions(S).Open(app, screenCode, screen, default);
        await using var door = await ViewerDoor.Open(fixture.Db);
        Task<(HttpStatusCode Status, JsonNode? Content)> Members(string token, object args) => door.Call(token, AppMembers.Name, args);

        Assert.Contains(AppMembers.Name, await door.Tools(alex));
        var (_, who) = await door.Call(alex, AppEndpoint.Viewer, new { op = "whoami" });
        Assert.Equal(("alex", true), ((string?)who!["person"], (bool)who["admin"]!));
        Schemas.Valid(Mcp, "app_viewer.output.schema.json", who);
        Assert.False((bool)(await door.Call(sam, AppEndpoint.Viewer, new { op = "whoami" })).Content!["admin"]!);
        var (_, kitchen) = await door.Call(screen, AppEndpoint.Viewer, new { op = "whoami" });
        Assert.Equal("kitchen", (string?)kitchen!["screen"]);
        Schemas.Valid(Mcp, "app_viewer.output.schema.json", kitchen);

        // The shared token's household view, a member's session and a screen are refused as for a tool they don't have.
        foreach (var other in new[] { shared, sam, screen })
            Assert.Equal(HttpStatusCode.Forbidden, (await Members(other, new { op = "list" })).Status);
        // So is an admin's session past its 30 days, and one whose person is no admin any more.
        var (status, list) = await Members(alex, new { op = "list" });
        Assert.Equal(HttpStatusCode.OK, status);
        Schemas.Valid(Mcp, "app_members.output.schema.json", list);
        var people = list!["people"]!.AsArray();
        Assert.Equal("admin", (string?)people.Single(p => (string?)p!["id"] == "alex")!["family"]);
        Assert.Single(people.Single(p => (string?)p!["id"] == "sam")!["sessions"]!.AsArray());
        Assert.Contains(list["screens"]!.AsArray(), x => (string?)x!["name"] == "kitchen");
        // It shows no record and no secret: people, roles, session names and times alone.
        Assert.DoesNotContain(alex, list.ToJsonString());
        Assert.DoesNotContain("DEMO", list.ToJsonString());

        // Arguments outside each op's schema are refused before anything is done.
        foreach (var wrong in new object[] { new { op = "list", person = "alex" }, new { op = "code" }, new { op = "code", person = "Alex" },
                     new { op = "screen_code", screen = "Kitchen" }, new { op = "sign_out", person = "sam", session = "x" }, new { op = "promote", person = "sam" } })
            Assert.Equal(HttpStatusCode.BadRequest, (await Members(alex, wrong)).Status);

        // A code for a member and one for a screen, each shown once; sign-out of a member ends their sessions at once.
        var (_, made) = await Members(alex, new { op = "code", person = "sam", minutes = 10 });
        Schemas.Valid(Mcp, "app_members.output.schema.json", made);
        Assert.Matches("^[0-9A-Z]{4}-[0-9A-Z]{4}-[0-9A-Z]{4}$", (string)made!["code"]!);
        var (_, screenMade) = await Members(alex, new { op = "screen_code", screen = "hall" });
        Assert.Equal("hall", (string?)screenMade!["screen"]);
        var (_, signedOut) = await Members(alex, new { op = "sign_out", person = "sam" });
        Schemas.Valid(Mcp, "app_members.output.schema.json", signedOut);
        Assert.Equal((1, 1), ((int)signedOut!["sessions"]!, (int)signedOut["codes"]!));
        Assert.Equal(HttpStatusCode.Unauthorized, (await door.Call(sam, AppEndpoint.Viewer, new { op = "whoami" })).Status);
        var (_, ended) = await Members(alex, new { op = "end_screen", screen = "kitchen" });
        Assert.Equal(1, (int)ended!["sessions"]!);
        Assert.Equal(HttpStatusCode.Unauthorized, (await door.Call(screen, AppEndpoint.Viewer, new { op = "whoami" })).Status);
        Assert.Equal(1, (int)(await Members(alex, new { op = "end_screen", screen = "hall" })).Content!["codes"]!);
        await Members(alex, new { op = "code", person = "sam" });
        var (_, revoked) = await Members(alex, new { op = "revoke_codes", person = "sam" });
        Schemas.Valid(Mcp, "app_members.output.schema.json", revoked);
        Assert.Equal(1, (int)revoked!["codes"]!);

        // An admin can't remove themselves; removing a member signs them out and takes them out of Family once the
        // switch's first start has been (here: memory scopes on).
        var (_, self) = await Members(alex, new { op = "remove", person = "alex" });
        Assert.False((bool)self!["ok"]!);
        Assert.Contains("can't remove yourself", (string?)self["reason"]);
        Schemas.Valid(Mcp, "app_members.output.schema.json", self);
        var sam2 = await Session(app, "sam");
        await Scoped.Mode(S, "on");
        try
        {
            var (_, removed) = await Members(alex, new { op = "remove", person = "sam" });
            Schemas.Valid(Mcp, "app_members.output.schema.json", removed);
            Assert.True((bool)removed!["left"]!);
            Assert.Equal(HttpStatusCode.Unauthorized, (await door.Call(sam2, AppEndpoint.Viewer, new { op = "whoami" })).Status);
            Assert.Null(await Scoped.Scalar(S, "SELECT role FROM memberships WHERE person_id='sam'"));
            // Invite brings them back into Family with a new code.
            var (_, invited) = await Members(alex, new { op = "invite", person = "sam" });
            Schemas.Valid(Mcp, "app_members.output.schema.json", invited);
            Assert.True((bool)invited!["joined"]!);
            Assert.Equal("member", await Scoped.Scalar(S, "SELECT role FROM memberships WHERE person_id='sam'"));
            // Inviting a suspended person is refused in one step: they don't join Family and no code is made.
            await Members(alex, new { op = "remove", person = "sam" });
            await new Principals(S).Suspend("sam", default);
            try
            {
                var codes = await Scoped.Scalar(S, "SELECT count(*) FROM viewer_codes WHERE person_id='sam'");
                var (_, refused) = await Members(alex, new { op = "invite", person = "sam" });
                Assert.False((bool)refused!["ok"]!);
                Assert.Contains("suspended", (string?)refused["reason"]);
                Assert.Null(await Scoped.Scalar(S, "SELECT role FROM memberships WHERE person_id='sam'"));
                Assert.Equal(codes, await Scoped.Scalar(S, "SELECT count(*) FROM viewer_codes WHERE person_id='sam'"));
            }
            finally { await new Principals(S).Unsuspend("sam", default); }
            Assert.True((bool)(await Members(alex, new { op = "invite", person = "sam" })).Content!["joined"]!);
            // Each step is in the admin audit as the admin's own session.
            Assert.True((long)(await Scoped.Scalar(S, "SELECT count(*) FROM admin_events WHERE channel='app' AND actor_id=(SELECT id FROM principals WHERE token_hash=@h)",
                ("h", Hashing.Hash(alex))))! >= 2);
        }
        finally { await Scoped.Mode(S, "off"); }

        // An admin's session past its 30 days opens nothing, and nor does one whose person is no longer an admin.
        await Scoped.Execute(S, "UPDATE memberships SET role='member' WHERE person_id='alex'");
        Assert.Equal(HttpStatusCode.Forbidden, (await Members(alex, new { op = "list" })).Status);
        await Scoped.Execute(S, "UPDATE memberships SET role='admin' WHERE person_id='alex'");
        await Scoped.Execute(S, "UPDATE principals SET created_at=now()-interval '31 days' WHERE token_hash=@h", ("h", Hashing.Hash(alex)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Members(alex, new { op = "list" })).Status);
    }

    // The guest door's owner side (section 7): a signed-in adult's own session lists, makes and ends shares as the
    // household's login does; after sign-out it manages nothing. Guests see no change (ShareTests).
    [PostgresFact] public async Task A_signed_in_adults_session_manages_shares_and_sign_out_ends_that()
    {
        var (app, _) = await SharedApp();
        var alex = await Session(app, "alex");
        var login = (await fixture.Db.Authenticate(alex, true, default))!.Id;
        var house = await Scoped.Principal(S, "sign-in-house-" + Guid.NewGuid().ToString("N")[..6], "harness");
        var dashboards = new DashboardStore(S);
        var (dashboard, version) = await dashboards.Save(house, null, null,
            new DashboardDraft("Sign-in Week", "", "<p>DEMO Sign-in Week</p>", [new("agents", "sessions", null!)], "First version."), [], "First version.", default);
        var shares = new ShareStore(S);
        var email = $"guest.{Guid.NewGuid().ToString("N")[..6]}@example.invalid";
        var made = await shares.Make(login, dashboard, version, [email], "Alex", DateTimeOffset.UtcNow.AddDays(7), default);
        var share = Guid.Parse((string)made["id"]!);
        Assert.Contains((await shares.List(login, dashboard, default)).AsArray(), x => (string?)x!["id"] == share.ToString());
        Assert.Contains((await shares.List(app, dashboard, default)).AsArray(), x => (string?)x!["id"] == share.ToString());
        Assert.True(await new ViewerSessions(S).End(login, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => shares.List(login, dashboard, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => shares.End(login, share, default));
        await shares.End(app, share, default);
    }
}

// The shared AI account (section 4 (a)): one harness token acts per call for the adult the call names, the owner when it
// names none, over the engine's real MCP server behind its door, with memory tools and memory scopes on.
public sealed class SharedAccountTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>
{
    NpgsqlDataSource S => fixture.Source;

    async Task<string> Token(string name, string? person = null, bool shared = false)
    {
        var file = Path.Combine(Path.GetTempPath(), "rhythm-shared-" + Guid.NewGuid().ToString("N"), "token");
        await new Principals(S).Create(name, "harness", null, person, file, default, sharedAccount: shared);
        var token = await File.ReadAllTextAsync(file);
        Directory.Delete(Path.GetDirectoryName(file)!, true);
        return token;
    }

    static string Text(CallToolResult result) => string.Join(" ", result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    [PostgresFact] public async Task The_shared_account_reads_and_writes_as_the_named_adult_alone_and_the_owner_by_default()
    {
        await Scoped.Mode(S, "on");
        await Scoped.Members(S, "alex", "sam");
        await Scoped.Execute(S, "UPDATE memberships SET role=CASE WHEN person_id='alex' THEN 'admin' ELSE 'member' END WHERE person_id IN ('alex','sam')");
        TestSettings.Use();
        var config = MemoryToolSettings.On;
        await using var engine = await McpEngine.Start(config, fixture.Db, Engine.Door(fixture.Db, config));

        // Only a harness token with no person and no read options is one.
        await Assert.ThrowsAsync<ArgumentException>(() => Token("shared-wrong", "alex", shared: true));
        var token = await Token("family-ai", shared: true);
        Assert.Contains(await new Principals(S).List(default), t => t.Name == "family-ai" && t.Role == "shared-account");
        await using var ai = await McpEngine.Connect(engine.Handler(), "Bearer " + token);
        Assert.Contains("shared AI account", ai.ServerInstructions);
        Assert.Contains("convenience, not protection", ai.ServerInstructions);

        // Every tool takes speaker, naming the household's adults, the owner first.
        var tools = await ai.ListToolsAsync();
        var remember = tools.Single(t => t.Name == "remember");
        var speaker = remember.JsonSchema.GetProperty("properties").GetProperty(SharedAccount.Speaker);
        Assert.Equal(["alex", "sam"], speaker.GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
        Assert.Contains("not protection", speaker.GetProperty("description").GetString());
        Assert.All(tools, t => Assert.True(t.JsonSchema.GetProperty("properties").TryGetProperty(SharedAccount.Speaker, out _), t.Name));

        // No speaker: the owner, alex. speaker sam: sam. Each lands in its adult's own scope.
        async Task<Guid> Save(string content, string? as_ = null)
        {
            var args = new Dictionary<string, object?> { ["content"] = content };
            if (as_ is not null) args[SharedAccount.Speaker] = as_;
            var made = await ai.CallToolAsync("remember", args);
            Assert.True(made.IsError != true, Text(made));
            return Guid.Parse((string)JsonNode.Parse(Text(made))!["id"]!);
        }
        var owners = await Save("DEMO: alex keeps the spare key under the blue pot.");
        var sams = await Save("DEMO: sam's library books are due on Friday.", "sam");
        Assert.Equal("alex", await Scoped.Scalar(S, "SELECT subject_id FROM memories WHERE id=@id", ("id", owners)));
        Assert.Equal("sam", await Scoped.Scalar(S, "SELECT subject_id FROM memories WHERE id=@id", ("id", sams)));

        // Never both adults' Private in one call: as alex, sam's is unknown; as sam, alex's is.
        async Task<string> Get(Guid id, string? as_ = null)
        {
            var args = new Dictionary<string, object?> { ["id"] = id };
            if (as_ is not null) args[SharedAccount.Speaker] = as_;
            return Text(await ai.CallToolAsync("get", args));
        }
        Assert.Contains("spare key", await Get(owners));
        Assert.DoesNotContain("library books", await Get(sams));
        Assert.Contains("library books", await Get(sams, "sam"));
        Assert.DoesNotContain("spare key", await Get(owners, "sam"));
        Assert.Contains("spare key", await Get(owners, "alex"));

        // A household token (no person) reads neither adult's Private.
        await using (var household = await McpEngine.Connect(engine.Handler(), "Bearer " + await Token("household-ai")))
        {
            Assert.DoesNotContain("spare key", Text(await household.CallToolAsync("get", new Dictionary<string, object?> { ["id"] = owners })));
            Assert.DoesNotContain("library books", Text(await household.CallToolAsync("get", new Dictionary<string, object?> { ["id"] = sams })));
            // Nor does it take a speaker: only the shared account's door does.
            Assert.True((await household.CallToolAsync("get", new Dictionary<string, object?> { ["id"] = owners, [SharedAccount.Speaker] = "alex" })).IsError);
        }

        // A speaker who is no current adult of the household is refused before any tool runs.
        string Call(string tool, object args) => new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = 7, ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = JsonSerializer.SerializeToNode(args) },
        }.ToJsonString();
        var (unknown, body, _) = await engine.Send("POST", "/mcp", Call("get", new { id = owners, speaker = "jo" }), "Bearer " + token);
        Assert.Equal(HttpStatusCode.Forbidden, unknown);
        Assert.Contains("speaker names one of: alex, sam", body!.ToJsonString());
        Assert.Equal(HttpStatusCode.BadRequest, (await engine.Send("POST", "/mcp", Call("get", new { id = owners, speaker = 7 }), "Bearer " + token)).Status);
        await new Principals(S).Suspend("sam", default);
        try { Assert.Equal(HttpStatusCode.Forbidden, (await engine.Send("POST", "/mcp", Call("get", new { id = sams, speaker = "sam" }), "Bearer " + token)).Status); }
        finally { await new Principals(S).Unsuspend("sam", default); }

        // Its logins for each adult hold no token, are not listed, and end with it.
        Assert.Equal(2L, await Scoped.Scalar(S, "SELECT count(*) FROM principals WHERE delegate_of=(SELECT id FROM principals WHERE name='family-ai' AND delegate_of IS NULL)"));
        Assert.DoesNotContain(await new Principals(S).List(default), t => t.Name.Contains('/'));
        Assert.Equal(1, await new Principals(S).Revoke("family-ai", default));
        Assert.Equal(0L, await Scoped.Scalar(S, "SELECT count(*) FROM principals WHERE enabled AND delegate_of IS NOT NULL AND name LIKE 'family-ai/%'"));
        var e = await Assert.ThrowsAsync<HttpRequestException>(() => ai.CallToolAsync("get", new Dictionary<string, object?> { ["id"] = owners }).AsTask());
        Assert.Equal(HttpStatusCode.Unauthorized, e.StatusCode);
        await Scoped.Mode(S, "off");
    }

    // The default adult (docs/security.md, The shared AI account): once Family was filled, the one current Family admin,
    // whatever order rhythm.yaml lists people in and whenever they joined; with no such admin, or two, a call that names no
    // one is refused, and only what reads nothing (the handshake, ping, the tool list) is served.
    [PostgresFact] public async Task The_default_adult_is_the_one_current_Family_admin_and_without_one_every_call_names_the_speaker()
    {
        await Scoped.Mode(S, "on");
        await Scoped.Members(S, "alex", "sam");
        await Scoped.Execute(S, "UPDATE memberships SET role=CASE WHEN person_id='sam' THEN 'admin' ELSE 'member' END, added_at=now() WHERE person_id IN ('alex','sam')");
        var listed = await Scoped.Scalar(S, $"SELECT value FROM install_settings WHERE key='{Principals.ListedKey}'");
        await Scoped.Execute(S, $"INSERT INTO install_settings(key,value) VALUES('{Principals.ListedKey}','sam,alex') ON CONFLICT(key) DO UPDATE SET value=excluded.value");
        TestSettings.Use();
        var config = MemoryToolSettings.On;
        await using var engine = await McpEngine.Start(config, fixture.Db, Engine.Door(fixture.Db, config));
        var token = await Token("family-ai-owner", shared: true);
        string Call(string method, object? args = null) => new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = 9, ["method"] = method,
            ["params"] = method == "tools/call" ? JsonSerializer.SerializeToNode(args) : new JsonObject(),
        }.ToJsonString();
        async Task<(HttpStatusCode Status, string Body)> Send(string method, object? args = null)
        {
            var (status, body, response) = await engine.Send("POST", "/mcp", Call(method, args), "Bearer " + token);
            return (status, body?.ToJsonString() ?? await response.Content.ReadAsStringAsync());
        }
        try
        {
            // sam is the one admin: the owner, though sam joined with alex in one step and rhythm.yaml order says nothing here.
            var adults = await SharedAccount.Of(S, default);
            Assert.Equal("sam", adults.Owner);
            Assert.Equal(["sam", "alex"], adults.Ids);
            var saved = await Send("tools/call", new { name = "remember", arguments = new { content = "DEMO: the owner's note, made with no speaker." } });
            Assert.Equal(HttpStatusCode.OK, saved.Status);
            Assert.Equal(1L, await Scoped.Scalar(S, "SELECT count(*) FROM memories WHERE subject_id='sam' AND content LIKE 'DEMO: the owner''s note%'"));

            // The admin suspended: no owner. A call that names no one is refused, one that names alex is served, and the
            // tool list still answers; a resource read, which reads, is refused.
            await new Principals(S).Suspend("sam", default);
            try
            {
                Assert.Null((await SharedAccount.Of(S, default)).Owner);
                var refused = await Send("tools/call", new { name = "list_recent", arguments = new { } });
                Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
                Assert.Contains("Name the speaker", refused.Body);
                Assert.Equal(HttpStatusCode.OK, (await Send("tools/call", new { name = "list_recent", arguments = new { speaker = "alex" } })).Status);
                Assert.Equal(HttpStatusCode.OK, (await Send("tools/list")).Status);
                Assert.Equal(HttpStatusCode.Forbidden, (await Send("resources/list")).Status);
            }
            finally { await new Principals(S).Unsuspend("sam", default); }

            // Two admins: no single owner either.
            await Scoped.Execute(S, "UPDATE memberships SET role='admin' WHERE person_id IN ('alex','sam')");
            Assert.Null((await SharedAccount.Of(S, default)).Owner);
            var two = await Send("tools/call", new { name = "list_recent", arguments = new { } });
            Assert.Equal(HttpStatusCode.Forbidden, two.Status);
            Assert.Contains("Name the speaker", two.Body);
        }
        finally
        {
            await Scoped.Execute(S, $"UPDATE install_settings SET value=@v WHERE key='{Principals.ListedKey}'", ("v", (object?)listed ?? "alex,sam"));
            await new Principals(S).Revoke("family-ai-owner", default);
            await Scoped.Mode(S, "off");
        }
    }

    // Before Family was ever filled (memory scopes never on, so nothing is Private) the adults are the people rhythm.yaml
    // lists, in its order, and the first is the owner.
    [PostgresFact] public async Task Before_Family_was_filled_the_listed_order_names_the_owner()
    {
        var listed = await Scoped.Scalar(S, $"SELECT value FROM install_settings WHERE key='{Principals.ListedKey}'");
        var members = await Scoped.Scalar(S, "SELECT string_agg(person_id, ',') FROM memberships");
        var joined = await Scoped.Scalar(S, $"SELECT value FROM install_settings WHERE key='{Principals.JoinedKey}'");
        await Scoped.Execute(S, "DELETE FROM memberships");
        await Scoped.Execute(S, $"DELETE FROM install_settings WHERE key='{Principals.JoinedKey}'");
        await Scoped.Execute(S, $"INSERT INTO install_settings(key,value) VALUES('{Principals.ListedKey}','sam,alex') ON CONFLICT(key) DO UPDATE SET value=excluded.value");
        try
        {
            var adults = await SharedAccount.Of(S, default);
            Assert.Equal(["sam", "alex"], adults.Ids);
            Assert.Equal("sam", adults.Owner);
        }
        finally
        {
            await Scoped.Execute(S, $"UPDATE install_settings SET value=@v WHERE key='{Principals.ListedKey}'", ("v", (object?)listed ?? "alex,sam"));
            if (members is string m) await Scoped.Members(S, m.Split(','));
            if (joined is string j) await Scoped.Execute(S, "INSERT INTO install_settings(key,value) VALUES(@k,@v) ON CONFLICT DO NOTHING", ("k", Principals.JoinedKey), ("v", j));
        }
    }
}
