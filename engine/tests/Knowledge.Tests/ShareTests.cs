using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Adapters;
using Knowledge.Adapters.Demo;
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

// Made-up guests' Cloudflare Access sign-ins: a key pair of the test's own, published as the made-up team's keys.
internal sealed class FakeAccess : IDisposable
{
    public const string Team = "demo-team";
    public static readonly string Audience = new('a', 64);
    public const string Kid = "demo-key-1";
    public readonly RSA Key = RSA.Create(2048);
    public readonly RSA Other = RSA.Create(2048);
    public int Fetches;
    public static SharingSettings Settings => new(true, "https://share.example.invalid", Team, Audience, 30, 90, null, null);

    public string Keys()
    {
        var p = Key.ExportParameters(false);
        return JsonSerializer.Serialize(new { keys = new[] { new { kid = Kid, kty = "RSA", alg = "RS256", use = "sig", n = B64(p.Modulus!), e = B64(p.Exponent!) } } });
    }
    public AccessTokens Tokens(TimeProvider? clock = null) => new(Settings, (url, _) =>
    {
        Assert.Equal($"https://{Team}.cloudflareaccess.com/cdn-cgi/access/certs", url);
        Interlocked.Increment(ref Fetches);
        return Task.FromResult(Keys());
    }, clock);

    // A token as Cloudflare makes one, with what the test changes on top.
    public string Token(string email, Action<Dictionary<string, object?>>? change = null, RSA? signer = null, string kid = Kid, string alg = "RS256",
        DateTimeOffset? at = null)
    {
        var now = at ?? DateTimeOffset.UtcNow;
        var claims = new Dictionary<string, object?>
        {
            ["aud"] = new[] { Audience }, ["email"] = email, ["exp"] = now.AddHours(23).ToUnixTimeSeconds(), ["iat"] = now.AddHours(-1).ToUnixTimeSeconds(),
            ["nbf"] = now.AddHours(-1).ToUnixTimeSeconds(), ["iss"] = $"https://{Team}.cloudflareaccess.com", ["type"] = "app",
            ["identity_nonce"] = "demo", ["sub"] = Guid.NewGuid().ToString(), ["country"] = "XX",
        };
        change?.Invoke(claims);
        var header = B64(JsonSerializer.SerializeToUtf8Bytes(new { alg, kid, typ = "JWT" }));
        var body = B64(JsonSerializer.SerializeToUtf8Bytes(claims));
        var signature = (signer ?? Key).SignData(Encoding.ASCII.GetBytes(header + "." + body), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return header + "." + body + "." + B64(signature);
    }

    public static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public void Dispose() { Key.Dispose(); Other.Dispose(); }
}

// The engine's check of a guest's Access token, without a database: every rule AccessTokens names.
public sealed class AccessTokenTests : IDisposable
{
    readonly FakeAccess access = new();
    public void Dispose() => access.Dispose();

    [Fact] public async Task AcceptsCloudflaresTokenAndAnswersTheEmailInLowerCase()
    {
        Assert.Equal("alex@example.invalid", await access.Tokens().Email(access.Token("Alex@Example.invalid"), default));
        // The audience as a plain string too, as Access may send it.
        Assert.Equal("sam@example.invalid", await access.Tokens().Email(access.Token("sam@example.invalid", c => c["aud"] = FakeAccess.Audience), default));
    }

    [Fact] public async Task RefusesEveryTokenThatIsNotThatTeamsForThatApplication()
    {
        var tokens = access.Tokens();
        string?[] refused =
        [
            null, "", "a.b", "not.a.token", access.Token("alex@example.invalid") + "x",
            access.Token("alex@example.invalid", signer: access.Other),                                              // forged
            access.Token("alex@example.invalid", kid: "made-up-key"),                                               // unknown key
            access.Token("alex@example.invalid", alg: "none"),
            access.Token("alex@example.invalid", alg: "HS256"),
            access.Token("alex@example.invalid", c => c["aud"] = new[] { new string('b', 64) }),                    // another application
            access.Token("alex@example.invalid", c => c["iss"] = "https://other-team.cloudflareaccess.com"),        // another team
            access.Token("alex@example.invalid", c => c["exp"] = DateTimeOffset.UtcNow.AddSeconds(-5).ToUnixTimeSeconds()),       // expired
            access.Token("alex@example.invalid", c => c["iat"] = DateTimeOffset.UtcNow.AddDays(-2).ToUnixTimeSeconds()),          // lasts two days
            access.Token("alex@example.invalid", c => c["nbf"] = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()),          // not yet
            access.Token("alex@example.invalid", c => c.Remove("iat")),
            access.Token("alex@example.invalid", c => c["type"] = "org"),
            access.Token(""),                                                                                       // a service token: no email
            access.Token("not an email"),
            access.Token("alex@example.invalid", c => c["email"] = 7),
        ];
        foreach (var token in refused) Assert.Null(await tokens.Email(token, default));
        // A run of made-up key ids fetches the team's keys at most once a minute.
        var before = access.Fetches;
        for (var i = 0; i < 5; i++) Assert.Null(await tokens.Email(access.Token("alex@example.invalid", kid: $"made-up-{i}"), default));
        Assert.True(access.Fetches - before <= 1, $"{access.Fetches - before} fetches");
    }

    [Fact] public async Task WithoutTheTeamsKeysNothingIsAccepted()
    {
        var tokens = new AccessTokens(FakeAccess.Settings, (_, _) => throw new HttpRequestException("unreachable"));
        Assert.Null(await tokens.Email(access.Token("alex@example.invalid"), default));
        Assert.Null(await new AccessTokens(SharingSettings.Off).Email(access.Token("alex@example.invalid"), default));
    }

    [Fact] public void KeysUnder2048BitsOrOfAnotherKindAreLeftOut()
    {
        using var small = RSA.Create(1024);
        var p = small.ExportParameters(false);
        var keys = AccessTokens.Parse(JsonSerializer.Serialize(new { keys = new object[] {
            new { kid = "small", kty = "RSA", n = FakeAccess.B64(p.Modulus!), e = FakeAccess.B64(p.Exponent!) },
            new { kid = "ec", kty = "EC", crv = "P-256", x = "AA", y = "AA" } } }));
        Assert.Empty(keys);
    }
}

// sharing in rhythm.yaml: off by default, on only with its address, team and audience; the shape of every key.
public sealed class SharingSettingsTests
{
    static RhythmConfig With(string sharing) => RhythmConfig.Parse(TestSettings.Yaml + "\nsharing: { " + sharing + " }\n");
    static string Problem(string sharing) => Assert.Throws<ConfigException>(() => With(sharing)).Message;
    static readonly string Aud = new('c', 64);

    [Fact] public void OffUnlessSaidAndOnWithWhatItNeeds()
    {
        Assert.False(SharingSettings.From(RhythmConfig.Parse(TestSettings.Yaml)).On);
        Assert.False(SharingSettings.From(With("enabled: off")).On);
        var on = SharingSettings.From(With($"enabled: on, address: 'https://Share.example.invalid/', team: demo-team, audience: {Aud}"));
        Assert.True(on.On);
        Assert.Equal("https://share.example.invalid", on.Address);
        Assert.Equal((30, 365), (on.Days, on.MaxDays));
        Assert.Equal("https://demo-team.cloudflareaccess.com", on.Issuer);
        Assert.Equal($"https://share.example.invalid/s/{Guid.Empty:D}", on.Link(Guid.Empty));
        Assert.False(on.SyncNamed);
        Assert.Contains("needs sharing.address, sharing.team and sharing.audience", Problem("enabled: on"));
        Assert.Contains("off or on", Problem("enabled: yes"));
    }

    [Fact] public void EachKeyHasItsShape()
    {
        Assert.Contains("sharing.address", Problem("address: 'http://share.example.invalid'"));
        Assert.Contains("sharing.address", Problem("address: 'https://share.example.invalid/s/x'"));
        Assert.Contains("sharing.address", Problem("address: 'https://user@share.example.invalid'"));
        Assert.Contains("sharing.team", Problem("team: Demo_Team"));
        Assert.Contains("sharing.audience", Problem("audience: abc"));
        Assert.Contains("sharing.days", Problem("days: 0"));
        Assert.Contains("sharing.days", Problem("days: 60, maxDays: 30"));
        Assert.Contains("both account and policy", Problem($"cloudflare: {{ account: {new string('d', 32)} }}"));
        Assert.Contains("sharing.cloudflare.policy", Problem($"cloudflare: {{ account: {new string('d', 32)}, policy: nope }}"));
        Assert.Contains("did you mean sharing.maxDays", Problem("maxdays: 30"));
        var named = SharingSettings.From(With($"cloudflare: {{ account: {new string('d', 32)}, policy: {Guid.NewGuid():D} }}"));
        Assert.True(named.SyncNamed);
    }
}

// app_sharing's arguments, checked before any work; and what a guest is never sent.
public sealed class ShareArgumentTests
{
    static bool Allowed(object args) => AppSharing.Allowed(JsonSerializer.SerializeToElement(args));
    static readonly string Id = Guid.NewGuid().ToString("D");

    [Fact] public void EachOpTakesExactlyItsMembers()
    {
        Assert.True(Allowed(new { op = "status" }));
        Assert.True(Allowed(new { op = "list" }));
        Assert.True(Allowed(new { op = "list", dashboard = Id }));
        Assert.True(Allowed(new { op = "make", dashboard = Id, version = 1, emails = new[] { "alex@example.invalid" }, from = "Alex", days = 30 }));
        Assert.True(Allowed(new { op = "make", dashboard = Id, version = 1, emails = new[] { "alex@example.invalid" }, from = "Alex", ends = "2030-01-01T00:00:00Z" }));
        Assert.True(Allowed(new { op = "remove", share = Id, person = Id }));
        Assert.True(Allowed(new { op = "confirm", share = Id, version = 3 }));
        Assert.True(Allowed(new { op = "notes", since = "2030-01-01T00:00:00Z" }));
        Assert.False(Allowed(new { op = "make", dashboard = Id, version = 1, emails = new[] { "alex@example.invalid" }, from = "Alex" }));                 // no end
        Assert.False(Allowed(new { op = "make", dashboard = Id, emails = new[] { "alex@example.invalid" }, from = "Alex", days = 3 }));                  // no version
        Assert.False(Allowed(new { op = "make", dashboard = Id, version = 0, emails = new[] { "alex@example.invalid" }, from = "Alex", days = 3 }));
        Assert.False(Allowed(new { op = "make", dashboard = Id, version = 1, emails = new[] { "alex@example.invalid" }, from = "Alex", days = 3, ends = "2030-01-01T00:00:00Z" }));
        Assert.False(Allowed(new { op = "make", dashboard = Id, version = 1, emails = Array.Empty<string>(), from = "Alex", days = 3 }));
        Assert.False(Allowed(new { op = "make", dashboard = Id, version = 1, emails = Enumerable.Repeat("a@example.invalid", 21).ToArray(), from = "Alex", days = 3 }));
        Assert.False(Allowed(new { op = "make", dashboard = Id, version = 1, emails = new[] { "alex@example.invalid" }, from = "Al\nex", days = 3 }));
        Assert.False(Allowed(new { op = "make", dashboard = "nope", version = 1, emails = new[] { "alex@example.invalid" }, from = "Alex", days = 3 }));
        Assert.False(Allowed(new { op = "end", share = Id, dashboard = Id }));
        Assert.False(Allowed(new { op = "status", share = Id }));
        Assert.False(Allowed(new { op = "drop", share = Id }));
        Assert.False(Allowed(new { share = Id }));
        Assert.False(Allowed(new { op = "change_end", share = Id, days = 400 }));
        // A snapshot saved names its dashboard, version, format and width, nothing else: never an image or a file.
        Assert.True(Allowed(new { op = "snapshot", dashboard = Id, version = 2, format = "png", width = "phone" }));
        Assert.True(Allowed(new { op = "snapshot", dashboard = Id, version = 2, format = "pdf", width = "desktop" }));
        Assert.False(Allowed(new { op = "snapshot", dashboard = Id, version = 2, format = "svg", width = "phone" }));
        Assert.False(Allowed(new { op = "snapshot", dashboard = Id, version = 2, format = "png", width = "tablet" }));
        Assert.False(Allowed(new { op = "snapshot", dashboard = Id, version = 2, format = "png" }));
        Assert.False(Allowed(new { op = "snapshot", dashboard = Id, version = 2, format = "png", width = "phone", image = "iVBORw0KGgo=" }));
        Assert.False(Allowed(new { op = "snapshot", share = Id, version = 2, format = "png", width = "phone" }));
        Assert.False(Allowed(new { op = "list", format = "png" }));
    }

    [Fact] public void TheDoorsQuestionIsListOrOneShare()
    {
        static ShareEndpoint.Ask? Read(string json) => ShareEndpoint.Read(JsonDocument.Parse(json).RootElement);
        Assert.Equal(new ShareEndpoint.Ask("list", null), Read("""{"op":"list"}"""));
        Assert.Equal(new ShareEndpoint.Ask("view", Guid.Parse(Id)), Read($$"""{"op":"view","share":"{{Id}}"}"""));
        foreach (var bad in new[] { """{"op":"list","share":"x"}""", """{"op":"view"}""", """{"op":"feeds","share":"not-a-uuid"}""",
            $$"""{"op":"view","share":"{{Id}}","dashboard":"{{Id}}"}""", """{"op":"write","share":"00000000-0000-0000-0000-000000000000"}""",
            $$"""{"op":"view","share":"{{Guid.Empty:D}}"}""", """{"op":"list","op":"list"}""", """{"op":1}""" })
            Assert.Null(Read(bad));
    }

    [Fact] public void AGuestIsSentNoLinkOrAddressAnywhereInAFeed()
    {
        var read = JsonNode.Parse("""
            {"asOf":"x","feeds":{"agents":{"kind":"sessions","sessions":[{"thread":"t1","title":"Demo","link":"https://t3.example.invalid/threads/a/t1",
              "children":[{"link":"https://t3.example.invalid/threads/a/t2","links":[1,2]}]}]},
              "team":{"kind":"team","decisions":[{"link":null,"url":"https://t3.example.invalid/x","href":"https://x.example.invalid","title":"Keep"}]}}}
            """)!.AsObject();
        var text = GuestFeeds.Strip(read).ToJsonString();
        Assert.DoesNotContain("https://", text);
        Assert.Contains("\"links\":[1,2]", text);
        Assert.Contains("\"link\":null", text);
        Assert.Contains("\"title\":\"Keep\"", text);
    }

    // A payload of each feed kind, as DashboardFeeds gives it, with addresses where a source could put them: as a member's
    // value under any name, as an array's item, nested, in capitals, after white space. None reaches a guest; prose that
    // mentions an address stays as it is.
    static readonly string[] EveryKind = ["data", "contents", "links", "log", "memories", "projects", "sessions", "team"];
    static JsonObject Fixture(string kind) => JsonNode.Parse($$$"""
        {"kind":"{{{kind}}}","status":"ok","asOf":"2030-01-01T00:00:00Z","star":"rhythm:demo:{{{kind}}}","title":"DEMO {{{kind}}}",
         "rows":[{"date":"2030-01-01","value":1,"source":"https://source.example.invalid/{{{kind}}}"}],
         "content":{"text":"See https://prose.example.invalid in this sentence.","threadUrl":"https://t3.example.invalid/{{{kind}}}",
           "htmlLink":"HTTPS://docs.example.invalid/{{{kind}}}","pictures":["https://img.example.invalid/1.png","  http://img.example.invalid/2.png","caption"]},
         "links":[{"from":"a","to":"b","evidence":"http://evidence.example.invalid"}],
         "memories":[{"id":"m1","text":"DEMO memory","source":{"url":"https://memory.example.invalid/m1"}}],
         "projects":[{"slug":"demo","board":["https://board.example.invalid",["https://nested.example.invalid"]]}],
         "sessions":[{"thread":"t1","link":"https://t3.example.invalid/threads/t1","children":[{"link":"https://t3.example.invalid/threads/t2"}]}],
         "decisions":[{"title":"Keep","deepLink":"https://t3.example.invalid/d1","open":"https://t3.example.invalid/d2"}]}
        """)!.AsObject();

    static IEnumerable<string> Strings(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(p => Strings(p.Value)),
        JsonArray a => a.SelectMany(Strings),
        JsonValue v when v.GetValueKind() == JsonValueKind.String => [v.GetValue<string>()],
        _ => [],
    };

    [Fact] public void NoGuestPayloadOfAnyFeedKindHoldsAnAddress()
    {
        var read = new JsonObject { ["asOf"] = "2030-01-01T00:00:00Z", ["feeds"] = new JsonObject(EveryKind.Select(k => KeyValuePair.Create(k, (JsonNode?)Fixture(k)))) };
        var strings = Strings(GuestFeeds.Strip(read)).ToList();
        Assert.DoesNotContain(strings, t => t.TrimStart().StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || t.TrimStart().StartsWith("https://", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(EveryKind.Length, strings.Count(t => t == "See https://prose.example.invalid in this sentence."));
        Assert.Equal(EveryKind.Length, strings.Count(t => t == "caption"));
        Assert.Contains("DEMO memory", strings);
    }

    // The engine's own pace for guests: 240 reads of one share and 600 of all a guest's shares in ten minutes, 1200 a share;
    // a read counted only once proved (Wait counts nothing); a full key table refuses a new key rather than dropping an old
    // one; identical feed reads within five seconds are read once, and only the first is counted.
    [Fact] public async Task TheEngineKeepsItsOwnPaceAndFoldsIdenticalReads()
    {
        var clock = new ManualClock(DateTimeOffset.Parse("2030-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var reads = new ShareReads(clock);
        Guid race = Guid.NewGuid(), pantry = Guid.NewGuid();
        // Waiting counts nothing: a guest refused (not shared, ended) any number of times keeps their whole allowance.
        for (var i = 0; i < 1000; i++) Assert.Null(reads.Wait("alex@example.invalid", race));
        for (var i = 0; i < ShareReads.PerGuestShare; i++) { Assert.Null(reads.Wait("alex@example.invalid", race)); reads.Count("alex@example.invalid", race); }
        Assert.True(reads.Wait("alex@example.invalid", race) is > 0 and <= 600);
        // Their other shares still read, until all of theirs pass 600.
        var garden = Guid.NewGuid();
        for (var i = ShareReads.PerGuestShare; i < ShareReads.PerGuest; i++)
        {
            var other = i < 2 * ShareReads.PerGuestShare ? pantry : garden;
            Assert.Null(reads.Wait("alex@example.invalid", other));
            reads.Count("alex@example.invalid", other);
        }
        Assert.NotNull(reads.Wait("alex@example.invalid", garden));
        Assert.NotNull(reads.Wait("alex@example.invalid", Guid.NewGuid()));
        Assert.NotNull(reads.Wait("alex@example.invalid", null));
        Assert.Null(reads.Wait("sam@example.invalid", race));
        clock.Now += ShareReads.Window;
        Assert.Null(reads.Wait("alex@example.invalid", race));
        // A share's ceiling among all its people.
        var busy = Guid.NewGuid();
        for (var i = 0; i < ShareReads.PerShare; i++) reads.Count($"guest{i % 10}@example.invalid", busy);
        Assert.NotNull(reads.Wait("guest99@example.invalid", busy));
        // A flood of new keys never pushes a guest's count out.
        var flood = new ShareReads(clock);
        for (var i = 0; i < ShareReads.PerGuestShare; i++) flood.Count("alex@example.invalid", race);
        for (var i = 0; flood.Wait($"x{i}@example.invalid", null) is null && i < ShareReads.MaxKeys * 2; i++) flood.Count($"x{i}@example.invalid", null);
        Assert.NotNull(flood.Wait("new@example.invalid", null));
        Assert.NotNull(flood.Wait("alex@example.invalid", race));
        // Folded reads: one read for two asks in five seconds, only the first fresh, each its own copy.
        var calls = 0;
        Task<JsonObject> Read(CancellationToken _) { calls++; return Task.FromResult(new JsonObject { ["asOf"] = "x", ["feeds"] = new JsonObject() }); }
        var (first, fresh) = await reads.Feeds(race, 3, Read, default);
        Assert.True(fresh);
        first["version"] = 3;
        var (second, again) = await reads.Feeds(race, 3, Read, default);
        Assert.False(again);
        Assert.Equal(1, calls);
        Assert.Null(second["version"]);
        Assert.True((await reads.Feeds(race, 4, Read, default)).Fresh);
        Assert.Equal(2, calls);
        clock.Now += TimeSpan.FromSeconds(6);
        Assert.True((await reads.Feeds(race, 3, Read, default)).Fresh);
        Assert.Equal(3, calls);
    }

    // A guest with an Agent Team dashboard open in three tabs, at the guest page's own pace (its feeds every 15 seconds, its
    // version checked every two minutes, its share list on open), reads all day without being refused.
    [Fact] public async Task ThreeTabsOfATeamDashboardAtTheirPaceStayUnderTheLimits()
    {
        var clock = new ManualClock(DateTimeOffset.Parse("2030-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var reads = new ShareReads(clock);
        var share = Guid.NewGuid();
        const string guest = "alex@example.invalid";
        Task<JsonObject> Read(CancellationToken _) => Task.FromResult(new JsonObject { ["feeds"] = new JsonObject() });
        var refused = 0;
        async Task Ask(string op)
        {
            if (reads.Wait(guest, op == "list" ? null : share) is not null) { refused++; return; }
            if (op == "feeds") { if ((await reads.Feeds(share, 1, Read, default)).Fresh) reads.Count(guest, share); }
            else reads.Count(guest, op == "list" ? null : share);
        }
        // Three tabs opened a few seconds apart, so their reads never fold; 30 minutes, three windows.
        for (var second = 0; second < 30 * 60; second++)
        {
            for (var tab = 0; tab < 3; tab++)
            {
                var at = second - tab * 7;
                if (at < 0) continue;
                if (at == 0) { await Ask("list"); await Ask("view"); }
                if (at % 15 == 0) await Ask("feeds");
                if (at > 0 && at % 120 == 0) await Ask("view");
            }
            clock.Now += TimeSpan.FromSeconds(1);
        }
        Assert.Equal(0, refused);
    }

    sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

// Dashboard sharing end to end on a real database (migration 122), through the engine's own door: what an invited email
// reads, and everything that gets nothing (an uninvited email, a forwarded link, a removed person, an ended, expired or
// deleted share, a tampered id, a missing or forged Access token); a guest reads only the served version's feeds, never
// another share's; a wider version waits for Confirm; only the app's own login manages shares. Every dashboard, person
// and email is made up.
[Collection(SharedStateCollection.Name)]
public sealed class ShareTests(DatabaseFixture fixture) : IClassFixture<DatabaseFixture>, IDisposable
{
    readonly FakeAccess access = new();
    NpgsqlDataSource S => fixture.Source;
    ShareStore Shares => new(S);
    DashboardStore Dashboards => new(S);
    public void Dispose() => access.Dispose();

    sealed class Door : IAsyncDisposable
    {
        WebApplication app = null!;
        HttpClient client = null!;

        public static async Task<Door> Open(DatabaseFixture fixture, AccessTokens? tokens, bool on = true)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            var app = builder.Build();
            var config = TestSettings.Use();
            var registry = new AdapterRegistry([new DemoAdapter()]);
            var db = new Database(fixture.Source, registry.Policies(config));
            var graph = await new Principals(fixture.Source).System(Principals.GraphName, default);
            var state = Path.Combine(Path.GetTempPath(), "rhythm-share-" + Guid.NewGuid().ToString("N")[..8]);
            var map = new RelationshipHost(db, () => RelationshipHostConfiguration.From(config, graph, state),
                c => new CatalogRelationshipSource(c, registry, (wanted, ct) => CatalogReader.Inventory(db, c.Principal, wanted, ct)), registry);
            var feeds = new DashboardFeeds(db, map, registry, config);
            var shares = new ShareStore(fixture.Source);
            var reads = new ShareReads();
            app.Use(new Perimeter(["engine"], () => true, fixture.Db.Authenticate, new(App: (c, _) => c.Response.WriteAsync("app"),
                Ingest: (c, _) => c.Response.WriteAsync("ingest"), Document: (c, _, _) => c.Response.WriteAsync("document"),
                Share: on ? (c, caller) => ShareEndpoint.Handle(c, caller, shares, tokens!, new DashboardStore(fixture.Source), feeds, reads) : null)).Handle);
            app.MapPost("/mcp", () => "harness");
            await app.StartAsync();
            return new Door { app = app, client = app.GetTestClient() };
        }

        public async Task<(HttpStatusCode Status, string Text, string? Cache)> Send(string token, string? access, object body, string path = "/share")
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "http://engine" + path)
            {
                Content = new StringContent(body as string ?? JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            if (access is not null) request.Headers.TryAddWithoutValidation(ShareEndpoint.AccessHeader, access);
            using var response = await client.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.CacheControl?.ToString());
        }

        public async ValueTask DisposeAsync() { client.Dispose(); await app.DisposeAsync(); }
    }

    static string Code(string text) => JsonNode.Parse(text)!["result"]!["structuredContent"]!["error"]!["code"]!.GetValue<string>();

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

    async Task<Guid> App() => (await new Principals(S).SyncApp(AppToken, default))!.Value;
    static readonly string AppToken = Principals.NewToken();
    async Task<Guid> House() => await Scoped.Principal(S, "share-house-" + Guid.NewGuid().ToString("N")[..6], "harness");

    // Every test dashboard also reads agent sessions, which names no star (a dashboard names a star or reads such a feed);
    // with no connector host here it reads as unavailable.
    static DashboardDraft Draft(string title, string note, params DashboardFeed[] feeds) =>
        new(title, "", $"<p>DEMO {title}</p>", [new("agents", "sessions", null!), .. feeds], note);
    static DashboardFeed Log(string name, string log) => new(name, "log", null!, Log: log, Subject: "household");

    async Task<(Guid Id, int Version)> Dashboard(Guid house, string title, params DashboardFeed[] feeds) =>
        await Dashboards.Save(house, null, null, Draft(title, "First version.", feeds), [], "First version.", default);

    // A share of the dashboard's newest version, as the Share sheet makes one of the version it shows.
    async Task<JsonObject> Make(Guid app, Guid dashboard, params string[] emails) =>
        await Shares.Make(app, dashboard, (int)(await MemoryRows.Scalar(S, "SELECT max(version) FROM dashboard_versions WHERE dashboard_id=@d", ("d", dashboard)))!,
            emails, "Alex", DateTimeOffset.UtcNow.AddDays(30), default);

    static Guid Id(JsonObject share) => Guid.Parse((string)share["id"]!);
    // A made-up address of this test's own: the tests of this class share one database.
    static string Mail(string who) => $"{who}.{Guid.NewGuid().ToString("N")[..6]}@example.invalid";

    [PostgresFact] public async Task AnInvitedEmailReadsTheLivePageAndItsFeeds_NoStore()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex"); var sam = Mail("sam");
        var (dashboard, _) = await Dashboard(house, "Race Week", Log("runs", "demo-runs"));
        var share = await Make(app, dashboard, alex.ToUpperInvariant(), sam);
        Assert.Equal("live", (string?)share["state"]);
        Assert.Equal([alex, sam], share["people"]!.AsArray().Select(p => (string)p!["email"]!).Order());
        await using var door = await Door.Open(fixture, access.Tokens());
        var token = await DoorToken();
        var (status, text, cache) = await door.Send(token, access.Token(alex), new { op = "view", share = Id(share).ToString("D") });
        Assert.True(status == HttpStatusCode.OK, text);
        Assert.Equal("no-store", cache);
        var view = JsonNode.Parse(text)!.AsObject();
        Assert.Equal("Race Week", (string?)view["share"]!["title"]);
        Assert.Equal("Alex", (string?)view["share"]!["from"]);
        Assert.True((bool)view["share"]!["firstVisit"]!);
        Assert.Contains("DEMO Race Week", (string?)view["page"]!["html"]);
        Assert.Null(view["page"]!["layout"]);
        // The dashboard's id is never sent to a guest.
        Assert.DoesNotContain(dashboard.ToString("D"), text);
        var feeds = JsonNode.Parse((await door.Send(token, access.Token(alex), new { op = "feeds", share = Id(share).ToString("D") })).Text)!;
        Assert.Equal(["agents", "runs"], feeds["feeds"]!.AsObject().Select(f => f.Key));
        Assert.Equal(1, (int)feeds["version"]!);
        // A second view is no first visit, and the list names the share for that email.
        Assert.False((bool)JsonNode.Parse((await door.Send(token, access.Token(alex), new { op = "view", share = Id(share).ToString("D") })).Text)!["share"]!["firstVisit"]!);
        var list = JsonNode.Parse((await door.Send(token, access.Token(alex.ToUpperInvariant()), new { op = "list" })).Text)!;
        Assert.Equal(alex, (string?)list["email"]);
        Assert.Equal(Id(share).ToString("D"), (string?)Assert.Single(list["shares"]!.AsArray())!["id"]);
        Assert.Equal("Race Week", (string?)list["shares"]![0]!["title"]);
        // The owner sees the first open, once, in the history and in the notes.
        var listed = Assert.Single(await Shares.List(app, dashboard, default))!.AsObject();
        Assert.NotNull(listed["people"]!.AsArray().Single(p => (string?)p!["email"] == alex)!["firstOpenedAt"]);
        var notes = await Shares.Notes(app, DateTimeOffset.UtcNow.AddMinutes(-5), default);
        Assert.Equal(alex, (string?)Assert.Single(notes, n => (string?)n!["share"] == Id(share).ToString("D"))!["email"]);
        var history = (await Shares.History(app, Id(share), null, null, default))["history"]!.AsArray().Select(h => (string)h!["event"]!).ToList();
        Assert.Equal(1, history.Count(e => e == "first_opened"));
        Assert.Contains("made", history);
    }

    [PostgresFact] public async Task EverythingElseGetsNothing()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex"); var sam = Mail("sam");
        var (dashboard, _) = await Dashboard(house, "Race Week", Log("runs", "demo-runs"));
        var (other, _) = await Dashboard(house, "Pantry", Log("stock", "demo-stock"));
        var share = Id(await Make(app, dashboard, alex));
        var otherShare = Id(await Make(app, other, sam));
        await using var door = await Door.Open(fixture, access.Tokens());
        var token = await DoorToken();
        async Task<(HttpStatusCode, string)> View(string? signIn, Guid id, string op = "view")
        {
            var (status, text, cache) = await door.Send(token, signIn, new { op, share = id.ToString("D") });
            Assert.Equal("no-store", cache);
            return (status, status == HttpStatusCode.OK ? "" : Code(text));
        }
        // A forwarded link: an email the share doesn't name; another share's id; a made-up id. All the same answer.
        Assert.Equal((HttpStatusCode.NotFound, "not_shared"), await View(access.Token(Mail("stranger")), share));
        Assert.Equal((HttpStatusCode.NotFound, "not_shared"), await View(access.Token(alex), otherShare));
        Assert.Equal((HttpStatusCode.NotFound, "not_shared"), await View(access.Token(alex), otherShare, "feeds"));
        Assert.Equal((HttpStatusCode.NotFound, "not_shared"), await View(access.Token(alex), Guid.NewGuid()));
        // No sign-in, a forged one, another application's, an expired one.
        Assert.Equal((HttpStatusCode.Unauthorized, "not_signed_in"), await View(null, share));
        Assert.Equal((HttpStatusCode.Unauthorized, "not_signed_in"), await View(access.Token(alex, signer: access.Other), share));
        Assert.Equal((HttpStatusCode.Unauthorized, "not_signed_in"),
            await View(access.Token(alex, c => c["aud"] = new[] { new string('e', 64) }), share));
        Assert.Equal((HttpStatusCode.Unauthorized, "not_signed_in"),
            await View(access.Token(alex, c => c["exp"] = DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds()), share));
        // A body naming a dashboard is refused before anything is read.
        Assert.Equal(HttpStatusCode.BadRequest, (await door.Send(token, access.Token(alex),
            new { op = "view", share = share.ToString("D"), dashboard = dashboard.ToString("D") })).Status);
        // Removed: the next read gets nothing.
        Assert.Equal(HttpStatusCode.OK, (await View(access.Token(alex), share, "feeds")).Item1);
        var person = (await Shares.List(app, dashboard, default)).Single()!["people"]!.AsArray().Single()!["id"]!.GetValue<string>();
        await Shares.Remove(app, share, Guid.Parse(person), default);
        Assert.Equal((HttpStatusCode.NotFound, "not_shared"), await View(access.Token(alex), share, "feeds"));
        // Ended: the next read is told so; an email it never named still gets nothing.
        await Shares.End(app, otherShare, default);
        Assert.Equal((HttpStatusCode.Gone, "ended"), await View(access.Token(sam), otherShare, "feeds"));
        Assert.Equal((HttpStatusCode.NotFound, "not_shared"), await View(access.Token(Mail("stranger")), otherShare));
        Assert.Empty(JsonNode.Parse((await door.Send(token, access.Token(sam), new { op = "list" })).Text)!["shares"]!.AsArray());
    }

    [PostgresFact] public async Task PastItsEndOrItsDashboardDeleted_TheShareHasEnded()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex"); var sam = Mail("sam");
        var (expiring, _) = await Dashboard(house, "Recovery", Log("sleep", "demo-sleep"));
        var (deleted, _) = await Dashboard(house, "Garden", Log("water", "demo-water"));
        var expired = Id(await Make(app, expiring, alex));
        var gone = Id(await Make(app, deleted, sam));
        await Scoped.Execute(S, "UPDATE dashboard_shares SET ends_at=now()-interval '1 second' WHERE id=@s", ("s", expired));
        await Scoped.Execute(S, "DELETE FROM dashboards WHERE id=@d", ("d", deleted));
        await using var door = await Door.Open(fixture, access.Tokens());
        var token = await DoorToken();
        var (status, text, _) = await door.Send(token, access.Token(alex), new { op = "view", share = expired.ToString("D") });
        Assert.Equal((HttpStatusCode.Gone, "ended"), (status, Code(text)));
        Assert.Contains("Ask Alex", JsonNode.Parse(text)!["result"]!["structuredContent"]!["error"]!["message"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Gone, (await door.Send(token, access.Token(sam), new { op = "feeds", share = gone.ToString("D") })).Status);
        var ended = (await Shares.List(app, null, default)).Select(x => x!.AsObject()).Single(x => Id(x) == gone);
        Assert.Equal("ended", (string?)ended["state"]);
        Assert.Null(ended["dashboard"]);
        Assert.Contains((await Shares.History(app, gone, null, null, default))["history"]!.AsArray().Select(h => h!["detail"]!["why"]?.GetValue<string>()), w => w == "dashboard deleted");
        // A share past its end can be given a new end; one its dashboard took with it can't.
        var renewed = await Shares.ChangeEnd(app, expired, DateTimeOffset.UtcNow.AddDays(7), default);
        Assert.Equal("live", (string?)renewed["state"]);
        await Assert.ThrowsAsync<ShareRefused>(() => Shares.ChangeEnd(app, gone, DateTimeOffset.UtcNow.AddDays(7), default));
    }

    [PostgresFact] public async Task EveryNewVersionWaitsForConfirm_WhateverItChanges()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex");
        var (dashboard, _) = await Dashboard(house, "Race Week", Log("runs", "demo-runs"));
        var share = Id(await Make(app, dashboard, alex));
        await using var door = await Door.Open(fixture, access.Tokens());
        var token = await DoorToken();
        async Task<JsonNode> Read(string op) => JsonNode.Parse((await door.Send(token, access.Token(alex), new { op, share = share.ToString("D") })).Text)!;
        // Version 2 changes only the page and its title: held all the same, guests keep version 1's page and title.
        await Dashboards.Save(house, dashboard, null, new("Race Week (new)", "", "<p>DEMO a page an AI rewrote</p>", [new("agents", "sessions", null!), Log("runs", "demo-runs")],
            "Page only."), [], "Page only.", default);
        var view = await Read("view");
        Assert.Equal(1, (int)view["page"]!["version"]!);
        Assert.Equal("Race Week", (string?)view["share"]!["title"]);
        Assert.DoesNotContain("rewrote", (string?)view["page"]!["html"]);
        Assert.Equal(1, (int)(await Read("feeds"))["version"]!);
        var listed = (await Shares.List(app, dashboard, default)).Single()!.AsObject();
        Assert.Equal("waiting", (string?)listed["state"]);
        Assert.Equal((2, 1, 1), ((int)listed["waiting"]!["version"]!, (int)listed["servedVersion"]!, (int)listed["approvedVersion"]!));
        var changes = listed["waiting"]!["changes"]!;
        Assert.Equal((true, true, false), ((bool)changes["page"]!, (bool)changes["title"]!, (bool)changes["controls"]!));
        Assert.Empty(changes["feeds"]!.AsArray());
        Assert.Empty(changes["stars"]!.AsArray());
        // Version 3 reads another log: still version 1 for guests, and the change names the new feed.
        await Dashboards.Save(house, dashboard, null, Draft("Race Week", "Adds a log.", Log("runs", "demo-runs"), Log("food", "demo-food")), [], "Adds a log.", default);
        Assert.Equal(["agents", "runs"], (await Read("feeds"))["feeds"]!.AsObject().Select(f => f.Key));
        listed = (await Shares.List(app, dashboard, default)).Single()!.AsObject();
        Assert.Equal("food", (string?)Assert.Single(listed["waiting"]!["changes"]!["feeds"]!.AsArray())!["name"]);
        Assert.Equal([2, 3], (await Shares.History(app, share, null, null, default))["history"]!.AsArray().Where(h => (string?)h!["event"] == "version_held")
            .Select(h => (int)h!["detail"]!["version"]!).Order());
        Assert.True(await Shares.Shared(dashboard, default));
        // Keep the approved version: no longer waiting, guests still read version 1.
        Assert.Equal("live", (string?)(await Shares.Keep(app, share, 3, default))["state"]);
        Assert.Equal(1, (int)(await Read("feeds"))["version"]!);
        // Confirm a newer one: guests read it.
        await Dashboards.Save(house, dashboard, null, Draft("Race Week", "And sleep.", Log("miles", "demo-runs"), Log("sleep", "demo-sleep")), [], "And sleep.", default);
        Assert.Equal("waiting", (string?)(await Shares.List(app, dashboard, default)).Single()!["state"]);
        await Assert.ThrowsAsync<ShareRefused>(() => Shares.Confirm(app, share, 3, default));
        Assert.Equal("live", (string?)(await Shares.Confirm(app, share, 4, default))["state"]);
        var confirmed = await Read("feeds");
        Assert.Equal(4, (int)confirmed["version"]!);
        Assert.Equal(["agents", "miles", "sleep"], confirmed["feeds"]!.AsObject().Select(f => f.Key));
    }

    [PostgresFact] public async Task ShareApprovesExactlyTheVersionItWasGiven()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex");
        var (dashboard, _) = await Dashboard(house, "Race Week", Log("runs", "demo-runs"));
        var (other, _) = await Dashboard(house, "Pantry", Log("stock", "demo-stock"));
        await Dashboards.Save(house, dashboard, null, Draft("Race Week", "Adds a log.", Log("runs", "demo-runs"), Log("food", "demo-food")), [], "Adds a log.", default);
        // A version that is not this dashboard's is refused.
        await Assert.ThrowsAsync<ShareRefused>(() => Shares.Make(app, dashboard, 7, [alex], "Alex", DateTimeOffset.UtcNow.AddDays(7), default));
        // The person saw version 1: guests read version 1, and version 2, saved before, waits for Confirm.
        var share = await Shares.Make(app, dashboard, 1, [alex], "Alex", DateTimeOffset.UtcNow.AddDays(7), default);
        Assert.Equal((1, 1, "waiting"), ((int)share["approvedVersion"]!, (int)share["servedVersion"]!, (string?)share["state"]));
        Assert.Equal(2, (int)share["waiting"]!["version"]!);
        Assert.Contains((await Shares.History(app, Id(share), null, null, default))["history"]!.AsArray(), h => (string?)h!["event"] == "version_held" && (int)h["detail"]!["version"]! == 2);
        await using var door = await Door.Open(fixture, access.Tokens());
        var feeds = JsonNode.Parse((await door.Send(await DoorToken(), access.Token(alex), new { op = "feeds", share = Id(share).ToString("D") })).Text)!;
        Assert.Equal(["agents", "runs"], feeds["feeds"]!.AsObject().Select(f => f.Key));
        _ = other;
    }

    [PostgresFact] public async Task OnlyTheAppsOwnLoginManagesShares_AndOnlyTheDoorReadsThem()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex"); var sam = Mail("sam");
        var (dashboard, _) = await Dashboard(house, "Race Week", Log("runs", "demo-runs"));
        // No AI client, reader, capture or work-hook login, no screen and no session past its 30 days lists, makes or changes
        // a share. A signed-in person's own session does (migration 126; SignInShareTests).
        var lapsed = await Scoped.Principal(S, "share-viewer-" + Guid.NewGuid().ToString("N")[..6], "app", "alex");
        await Scoped.Execute(S, "UPDATE principals SET created_at=now()-interval '31 days' WHERE id=@id", ("id", lapsed));
        var screen = Guid.NewGuid();
        await Scoped.Execute(S, "INSERT INTO principals(id,name,token_hash,role,screen) VALUES(@id,@n,@h,'app',true)",
            ("id", screen), ("n", "share-screen-" + Guid.NewGuid().ToString("N")[..6]), ("h", Hashing.Hash(Principals.NewToken())));
        foreach (var login in new[] { house, lapsed, screen, await Scoped.Principal(S, "share-capture-" + Guid.NewGuid().ToString("N")[..6], "capture") })
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Make(login, dashboard, alex));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Shares.List(login, null, default));
        }
        var share = Id(await Make(app, dashboard, alex));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Shares.End(house, share, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Shares.History(house, share, null, null, default));
        // One live share a dashboard; a person is not an address twice; an address must be one.
        await Assert.ThrowsAsync<ShareRefused>(() => Make(app, dashboard, sam));
        Assert.Single((await Shares.Add(app, share, [alex.ToUpperInvariant(), sam], default))["people"]!.AsArray(), p => (string?)p!["email"] == alex);
        await Assert.ThrowsAsync<ShareRefused>(() => Shares.Add(app, share, ["not an address"], default));
        // The door's functions are the share-door login's alone.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Shares.DoorList(app, alex, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Shares.DoorOpen(house, share, alex, "view", default));
        // A guest login is no token: the door never admits one.
        var guest = (await Shares.List(app, dashboard, default)).Single()!["people"]!.AsArray()[0]!["id"]!.GetValue<string>();
        await using (var cmd = S.CreateCommand("SELECT role FROM principals p JOIN dashboard_share_people x ON x.guest=p.id WHERE x.id=@x"))
        {
            cmd.Parameters.AddWithValue("x", Guid.Parse(guest));
            Assert.Equal("guest", await cmd.ExecuteScalarAsync());
        }
        // The history is add-only.
        await Assert.ThrowsAsync<PostgresException>(() => Scoped.Execute(S, "UPDATE dashboard_share_history SET event='made' WHERE share_id=@s", ("s", share)));
        await Assert.ThrowsAsync<PostgresException>(() => Scoped.Execute(S, "DELETE FROM dashboard_share_history WHERE share_id=@s", ("s", share)));
        // The share-door token reaches /share alone; no other token reaches /share.
        await using var door = await Door.Open(fixture, access.Tokens());
        var token = await DoorToken();
        Assert.Equal(HttpStatusCode.Forbidden, (await door.Send(token, null, "{}", "/mcp")).Status);
        var harness = Principals.NewToken();
        await using (var insert = S.CreateCommand("INSERT INTO principals(id,name,token_hash,role) VALUES(gen_random_uuid(),'share-test-harness',@h,'harness')"))
        { insert.Parameters.AddWithValue("h", Hashing.Hash(harness)); await insert.ExecuteNonQueryAsync(); }
        foreach (var other in new[] { harness, AppToken })
            Assert.Equal(HttpStatusCode.Forbidden, (await door.Send(other, access.Token(alex), new { op = "list" })).Status);
        // Off, the route is no route at all.
        await using var off = await Door.Open(fixture, null, on: false);
        Assert.Equal(HttpStatusCode.NotFound, (await off.Send(token, access.Token(alex), new { op = "list" })).Status);
        // A revoked share-door token gets 401 at once.
        await new Principals(S).RevokeAll(default);
        Assert.Equal(HttpStatusCode.Unauthorized, (await door.Send(token, access.Token(alex), new { op = "list" })).Status);
    }

    [PostgresFact] public async Task AppSharing_AnswersOkOrAReasonAndKeepsTheAllowListInStep()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex"); var sam = Mail("sam");
        var (dashboard, _) = await Dashboard(house, "Race Week", Log("runs", "demo-runs"));
        var settings = FakeAccess.Settings;
        using var services = new ServiceCollection().AddSingleton(Shares).AddSingleton(settings).BuildServiceProvider();
        async Task<JsonObject> Call(object args)
        {
            var (status, result) = await AppSharing.Call(services, settings, app, JsonSerializer.SerializeToElement(args), default);
            Assert.Equal(200, status);
            return JsonSerializer.SerializeToNode(result)!["structuredContent"]!.AsObject();
        }
        var status = await Call(new { op = "status" });
        Assert.Equal(("https://share.example.invalid", 30, 90, "off"), ((string?)status["address"], (int)status["days"]!, (int)status["maxDays"]!, (string?)status["allowList"]!["state"]));
        Assert.False(AppSharing.Allowed(JsonSerializer.SerializeToElement(new { op = "make", dashboard = dashboard.ToString("D"), emails = new[] { alex }, from = "Alex", days = 7 })));
        var made = await Call(new { op = "make", dashboard = dashboard.ToString("D"), version = 1, emails = new[] { alex }, from = "Alex", days = 7 });
        Assert.True((bool)made["ok"]!);
        var id = (string)made["share"]!["id"]!;
        Assert.Equal($"https://share.example.invalid/s/{id}", (string?)made["share"]!["link"]);
        var refused = await Call(new { op = "make", dashboard = dashboard.ToString("D"), version = 1, emails = new[] { sam }, from = "Alex", days = 7 });
        Assert.False((bool)refused["ok"]!);
        Assert.Contains("shared already", (string?)refused["reason"]);
        Assert.Contains("at most 90 days", (string?)(await Call(new { op = "change_end", share = id, days = 120 }))["reason"]);
        Assert.Contains("90 days", (string?)(await Call(new { op = "change_end", share = id, ends = DateTimeOffset.UtcNow.AddDays(200).ToString("O") }))["reason"]);
        Assert.Equal("ended", (string?)(await Call(new { op = "end", share = id }))["share"]!["state"]);
        Assert.Equal(["ended", "person_added", "made"],
            (await Call(new { op = "history", share = id }))["history"]!.AsArray().Select(h => (string)h!["event"]!));
        Assert.Contains((await Call(new { op = "list" }))["shares"]!.AsArray(), x => (string?)x!["id"] == id && (string?)x["state"] == "ended");
        Assert.DoesNotContain(alex, await Shares.GuestEmails(default));
        // Another login gets 403, as for a tool it does not have.
        Assert.Equal(403, (await AppSharing.Call(services, settings, house, JsonSerializer.SerializeToElement(new { op = "list" }), default)).Item1);
    }

    // A still snapshot saved in the app (migration 124): noted in the history of the dashboard's share while it has one,
    // with the version's title, the version, the format and the width; nothing else is noted, and nowhere else.
    [PostgresFact] public async Task ASnapshotSaved_IsNotedInItsDashboardsShareAlone_NeverTheImage()
    {
        var app = await App(); var house = await House(); var alex = Mail("alex");
        var (shared, _) = await Dashboard(house, "Race Week", Log("runs", "demo-runs"));
        var (alone, _) = await Dashboard(house, "Pantry", Log("stock", "demo-stock"));
        var share = Id(await Make(app, shared, alex));
        await Dashboards.Save(house, shared, null, Draft("Race Week (taper)", "Taper.", Log("runs", "demo-runs")), [], "Taper.", default);
        // The snapshot of version 2, which guests don't read yet: noted with version 2's title.
        Assert.True(await Shares.Snapshot(app, shared, 2, "pdf", "phone", default));
        var noted = (await Shares.History(app, share, null, null, default))["history"]!.AsArray().Select(h => h!.AsObject()).First();
        Assert.Equal("snapshot_made", (string?)noted["event"]);
        Assert.Equal("""{"title":"Race Week (taper)","width":"phone","format":"pdf","version":2}""", noted["detail"]!.ToJsonString());
        // A dashboard with no share notes nothing anywhere.
        var before = await MemoryRows.Scalar(S, "SELECT count(*) FROM dashboard_share_history");
        Assert.False(await Shares.Snapshot(app, alone, 1, "png", "desktop", default));
        Assert.Equal(before, await MemoryRows.Scalar(S, "SELECT count(*) FROM dashboard_share_history"));
        // Refused: a version that isn't the dashboard's, a format or width that isn't one, a dashboard that isn't one.
        await Assert.ThrowsAsync<ShareRefused>(() => Shares.Snapshot(app, shared, 9, "png", "phone", default));
        await Assert.ThrowsAsync<ShareRefused>(() => Shares.Snapshot(app, shared, 1, "gif", "phone", default));
        await Assert.ThrowsAsync<ShareRefused>(() => Shares.Snapshot(app, shared, 1, "png", "tablet", default));
        await Assert.ThrowsAsync<ShareRefused>(() => Shares.Snapshot(app, Guid.NewGuid(), 1, "png", "phone", default));
        // Only the app's own login notes one.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Shares.Snapshot(house, shared, 1, "png", "phone", default));
        // Through app_sharing: {ok, recorded}. Once the share has ended, a snapshot is noted nowhere.
        var settings = FakeAccess.Settings;
        using var services = new ServiceCollection().AddSingleton(Shares).AddSingleton(settings).BuildServiceProvider();
        async Task<JsonObject> Call(object args) =>
            JsonSerializer.SerializeToNode((await AppSharing.Call(services, settings, app, JsonSerializer.SerializeToElement(args), default)).Item2)!["structuredContent"]!.AsObject();
        var answer = await Call(new { op = "snapshot", dashboard = shared.ToString("D"), version = 1, format = "png", width = "desktop" });
        Assert.Equal((true, true), ((bool)answer["ok"]!, (bool)answer["recorded"]!));
        await Shares.End(app, share, default);
        answer = await Call(new { op = "snapshot", dashboard = shared.ToString("D"), version = 1, format = "png", width = "desktop" });
        Assert.Equal((true, false), ((bool)answer["ok"]!, (bool)answer["recorded"]!));
        Assert.Equal(["ended", "snapshot_made", "snapshot_made", "version_held", "person_added", "made"],
            (await Shares.History(app, share, null, null, default))["history"]!.AsArray().Select(h => (string)h!["event"]!));
        Assert.False((bool)(await Call(new { op = "snapshot", dashboard = shared.ToString("D"), version = 7, format = "png", width = "phone" }))["ok"]!);
    }

    [PostgresFact] public async Task TheAllowListSync_SendsTheLiveSharesPeopleToTheNamedPolicyAlone()
    {
        var app = await App(); var house = await House();
        var (dashboard, _) = await Dashboard(house, "Race Week", Log("runs", "demo-runs"));
        // Every share of this class's earlier tests ended first, so the list is this test's own.
        foreach (var earlier in await Shares.List(app, null, default)) await Shares.End(app, Guid.Parse((string)earlier!["id"]!), default);
        await Make(app, dashboard, "alex@example.invalid", "sam@example.invalid");
        var key = Path.Combine(Path.GetTempPath(), $"rhythm-share-key-{Guid.NewGuid():N}");
        var account = new string('f', 32); var policy = Guid.NewGuid().ToString("D");
        var settings = FakeAccess.Settings with { CloudflareAccount = account, CloudflarePolicy = policy };
        var cloudflare = new FakeCloudflare(policy);
        var policyUrl = $"https://api.cloudflare.com/client/v4/accounts/{account}/access/policies/{policy}";
        try
        {
            // Without the key file it does nothing.
            Assert.Equal("off", (await new ShareAccessSync(settings, Shares, handler: cloudflare, keyFile: key).Sync(default)).State);
            Assert.Empty(cloudflare.Calls);
            File.WriteAllText(key, "demo-" + new string('k', 36) + "\n");
            var sync = new ShareAccessSync(settings, Shares, handler: cloudflare, keyFile: key);
            Assert.Equal("ok", (await sync.Sync(default)).State);
            Assert.Equal(["GET " + policyUrl, $"GET https://api.cloudflare.com/client/v4/accounts/{account}/access/apps?page=1&per_page=50",
                $"GET https://api.cloudflare.com/client/v4/accounts/{account}/access/apps?page=2&per_page=50", "PUT " + policyUrl],
                cloudflare.Calls.Select(c => c.Method + " " + c.Url));
            Assert.All(cloudflare.Calls, c => Assert.Equal("Bearer demo-" + new string('k', 36), c.Authorization));
            var sent = JsonNode.Parse(cloudflare.Calls[^1].Body!)!;
            Assert.Equal(["alex@example.invalid", "sam@example.invalid"], sent["include"]!.AsArray().Select(r => (string)r!["email"]!["email"]!));
            // What Rhythm doesn't own is sent back as it was.
            Assert.Equal("24h", (string?)sent["session_duration"]);
            Assert.Equal("demo.invalid", (string?)sent["exclude"]![0]!["email_domain"]!["domain"]);
            // In step: nothing is sent.
            cloudflare.Calls.Clear();
            Assert.Equal("ok", (await sync.Sync(default)).State);
            Assert.DoesNotContain(cloudflare.Calls, c => c.Method == "PUT");
            // Every share ended: the one address that can receive no mail.
            foreach (var share in await Shares.List(app, null, default)) await Shares.End(app, Guid.Parse((string)share!["id"]!), default);
            await sync.Sync(default);
            Assert.Equal(ShareAccessSync.Nobody, (string?)Assert.Single(JsonNode.Parse(cloudflare.Calls[^1].Body!)!["include"]!.AsArray())!["email"]!["email"]);
            await Make(app, dashboard, "alex@example.invalid");

            // The policy must be the share's alone, or nothing is written, and the owner is told why.
            async Task<string> Refused(Action<FakeCloudflare> change)
            {
                var fake = new FakeCloudflare(policy);
                change(fake);
                var answer = await new ShareAccessSync(settings, Shares, handler: fake, keyFile: key).Sync(default);
                Assert.Equal("failing", answer.State);
                Assert.DoesNotContain(fake.Calls, c => c.Method == "PUT");
                Assert.DoesNotContain("demo-k", answer.Reason);
                Assert.Contains("Rhythm changed nothing", answer.Reason);
                return answer.Reason!;
            }
            // Also on the household app's Access application.
            Assert.Contains("used by an application other than the share address's", await Refused(f =>
                { f.Apps.Add(FakeCloudflare.App("household", new string('c', 64), "rhythm.example.invalid", policy)); f.Policy["app_count"] = 2; }));
            // And when Cloudflare's own count says so before the apps are compared.
            Assert.Contains("but Rhythm found 2", await Refused(f => f.Apps.Add(FakeCloudflare.App("household", new string('c', 64), "rhythm.example.invalid", policy))));
            // Not a reusable policy.
            Assert.Contains("not a reusable policy", await Refused(f => f.Policy["reusable"] = false));
            Assert.Contains("not a reusable policy", await Refused(f => f.Policy.Remove("reusable")));
            // On an application of the share's host with another AUD tag, or of the share's AUD with another domain too.
            Assert.Contains("other than the share address's", await Refused(f => f.Apps[0]["aud"] = new string('d', 64)));
            Assert.Contains("other than the share address's", await Refused(f => f.Apps[0]["domain"] = "rhythm.example.invalid"));
            Assert.Contains("other than the share address's", await Refused(f => f.Apps[0]["self_hosted_domains"] = new JsonArray("share.example.invalid", "rhythm.example.invalid")));
            // Used by no application at all.
            Assert.Contains("No Access application uses", await Refused(f => f.Apps.Clear()));
            // Cloudflare's own count of the policy's applications must be what was found, and given.
            Assert.Contains("Cloudflare says 2 applications use the policy", await Refused(f => f.Policy["app_count"] = 2));
            Assert.Contains("did not say how many applications", await Refused(f => f.Policy.Remove("app_count")));
            // An application listed without its policies can't be told apart from one that uses the policy.
            Assert.Contains("without its policies", await Refused(f => f.Apps[0].Remove("policies")));
            Assert.Contains("without its policies", await Refused(f => f.Second.Remove("policies")));
            // Without total_pages, a full page means another follows: the household app on page 2 is found there too.
            var paged = await Refused(f => { f.TotalPages = false; f.Fillers = 49; f.Second = FakeCloudflare.App("household", new string('c', 64), "rhythm.example.invalid", policy); f.Policy["app_count"] = 2; });
            Assert.Contains("other than the share address's", paged);
            // Settings Rhythm does not change, which a PUT could drop.
            Assert.Contains("mfa_config", await Refused(f => f.Policy["mfa_config"] = new JsonObject { ["allowed_authenticators"] = new JsonArray("totp") }));
            Assert.Contains("connection_rules", await Refused(f => f.Policy["connection_rules"] = new JsonObject { ["ssh"] = new JsonObject { ["usernames"] = new JsonArray("demo") } }));
            // Not an Allow policy.
            Assert.Contains("not an Allow policy", await Refused(f => f.Policy["decision"] = "bypass"));
            // An answer of a shape no one expects is a failing state, never an exception.
            Assert.Contains("Rhythm changed nothing", await Refused(f => f.Policy["decision"] = 7));
            Assert.Contains("Rhythm changed nothing", await Refused(f => f.AppsAnswer = "{\"success\":true,\"result\":{\"odd\":1}}"));
            Assert.Contains("Rhythm changed nothing", await Refused(f => f.Apps[0]["policies"] = "not a list"));
            // Without total_pages and a page that isn't full, that page is the last: the share app alone, and it syncs.
            var single = new FakeCloudflare(policy) { TotalPages = false, Fillers = 10 };
            Assert.Equal("ok", (await new ShareAccessSync(settings, Shares, handler: single, keyFile: key).Sync(default)).State);
            Assert.DoesNotContain(single.Calls, c => c.Url.Contains("page=2", StringComparison.Ordinal));
            // Without total_pages and a full first page, the second is read.
            var full = new FakeCloudflare(policy) { TotalPages = false, Fillers = 49 };
            Assert.Equal("ok", (await new ShareAccessSync(settings, Shares, handler: full, keyFile: key).Sync(default)).State);
            Assert.Contains(full.Calls, c => c.Url.Contains("page=2", StringComparison.Ordinal));
            // Cloudflare refusing is a state the owner sees, with no key or address in it.
            var refusing = new FakeCloudflare(policy) { Refuse = true };
            var failing = await new ShareAccessSync(settings, Shares, handler: refusing, keyFile: key).Sync(default);
            Assert.Equal("failing", failing.State);
            Assert.DoesNotContain("demo-k", failing.Reason);
            Assert.DoesNotContain("alex@", failing.Reason);
        }
        finally { File.Delete(key); }
    }

    // Cloudflare's Access API, made up: one reusable Allow policy (its include list as last PUT), and the account's Access
    // applications on two pages: the share's, which uses the policy (with Fillers more that use others), and the household
    // app's on the second (Second), which uses another; result_info's total_pages unless TotalPages is false.
    sealed class FakeCloudflare : HttpMessageHandler
    {
        public readonly List<(string Method, string Url, string? Authorization, string? Body)> Calls = [];
        public bool Refuse;
        public readonly JsonObject Policy;
        public readonly List<JsonObject> Apps;
        public string? AppsAnswer;
        public bool TotalPages = true;
        public int Fillers;
        public JsonObject Second;

        public FakeCloudflare(string policy)
        {
            Policy = new JsonObject
            {
                ["id"] = policy, ["name"] = "DEMO share guests", ["decision"] = "allow",
                ["include"] = new JsonArray(new JsonObject { ["email"] = new JsonObject { ["email"] = "old@example.invalid" } }),
                ["exclude"] = new JsonArray(new JsonObject { ["email_domain"] = new JsonObject { ["domain"] = "demo.invalid" } }),
                ["require"] = new JsonArray(), ["session_duration"] = "24h", ["reusable"] = true, ["app_count"] = 1,
                ["created_at"] = "2030-01-01T00:00:00Z", ["updated_at"] = "2030-01-01T00:00:00Z", ["mfa_config"] = null, ["connection_rules"] = new JsonObject(),
            };
            Apps = [App("share", FakeAccess.Audience, "share.example.invalid", policy)];
            Second = App("household", new string('b', 64), "rhythm.example.invalid", Guid.NewGuid().ToString("D"));
        }

        public static JsonObject App(string name, string aud, string domain, string policy) => new()
        {
            ["id"] = Guid.NewGuid().ToString("D"), ["name"] = $"DEMO {name}", ["type"] = "self_hosted", ["aud"] = aud, ["domain"] = domain,
            ["self_hosted_domains"] = new JsonArray(domain), ["destinations"] = new JsonArray(new JsonObject { ["type"] = "public", ["uri"] = domain }),
            ["policies"] = new JsonArray(new JsonObject { ["id"] = policy, ["name"] = "DEMO", ["decision"] = "allow", ["precedence"] = 1 }),
        };

        static HttpResponseMessage Ok(JsonNode answer) => new(HttpStatusCode.OK) { Content = new StringContent(answer.ToJsonString()) };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request.Method.Method, request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), body));
            if (Refuse) return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("""{"success":false,"errors":[{"message":"demo"}]}""") };
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/access/apps", StringComparison.Ordinal))
            {
                if (AppsAnswer is not null) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(AppsAnswer) };
                var page = request.RequestUri.Query.Contains("page=2", StringComparison.Ordinal) ? 2 : 1;
                // The share's (and the fillers) on the first page, the household app's on the second.
                var apps = page == 1
                    ? new JsonArray([.. Apps.Select(a => (JsonNode)a.DeepClone()),
                        .. Enumerable.Range(0, Fillers).Select(i => (JsonNode)App($"filler {i}", new string('e', 64), $"filler{i}.example.invalid", Guid.NewGuid().ToString("D")))])
                    : new JsonArray(Second.DeepClone());
                var answer = new JsonObject { ["success"] = true, ["result"] = apps };
                if (TotalPages) answer["result_info"] = new JsonObject { ["page"] = page, ["per_page"] = 50, ["total_pages"] = 2 };
                return Ok(answer);
            }
            if (request.Method == HttpMethod.Put) Policy["include"] = JsonNode.Parse(body!)!["include"]!.DeepClone();
            return Ok(new JsonObject { ["success"] = true, ["result"] = Policy.DeepClone() });
        }
    }
}
