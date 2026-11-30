using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Knowledge.Tests;

// An installed connector provider served in-process: protocol 1 (contracts/connectors/README.md) as the reference board
// speaks it (connectors/reference/), with two fictional accounts whose cards share the id card-1, and switches for the
// faults the host must survive: a provider down, one account's listing failing, and an action applied whose answer is
// lost. It records which credential each call carried, so a test can show every call used its own connection's key.
internal sealed class FakeBoard
{
    // Built at run time, so no secret-shaped text sits in the repository.
    public string Token { get; set; } = string.Join("-", "fake", "host", "token", "for", "tests");
    public static readonly string AlexKey = string.Concat("rb_", "alex", "_fictional_key_0001"), SamKey = string.Concat("rb_", "sam", "_fictional_key_0002");
    public const string Endpoint = "http://connector-board:8080";

    public string Version { get; set; } = "1.0.0";
    public int[] Protocol { get; set; } = [1];
    public bool Down { get; set; }
    public HashSet<string> FailingListings { get; } = [];
    public bool DropNextAnswer { get; set; }
    public string? Rename { get; set; } = "card.rename";
    public List<(string Path, string? Credential)> Calls { get; } = [];
    public Dictionary<string, int> Applied { get; } = [];
    readonly Dictionary<string, string> keys = new() { [AlexKey] = "board-alex", [SamKey] = "board-sam" };
    public Dictionary<string, Dictionary<string, (string Title, string Text, int Revision)>> Boards { get; } = new()
    {
        ["board-alex"] = new() { ["card-1"] = ("Restock the pantry", "Rice and oats. DEMO.", 1), ["card-2"] = ("Book the bike service", "Front brake. DEMO.", 1) },
        ["board-sam"] = new() { ["card-1"] = ("Plan the garden beds", "Beans by the fence. DEMO.", 1), ["card-3"] = ("Return the library books", "Saturday. DEMO.", 1) },
    };
    readonly Dictionary<string, (string Fingerprint, JsonObject Outcome)> requests = [];
    int receipts, changes;

    public HttpMessageHandler Handler => new Answer(this);
    // The board changed outside an action (a card removed by a test): its checkpoint moves, as a real provider's would.
    public void Changed() { lock (this) changes++; }

    public JsonObject Descriptor() => new()
    {
        ["protocol"] = new JsonArray([.. Protocol.Select(p => (JsonNode)p)]),
        ["connector"] = new JsonObject { ["id"] = "board", ["name"] = "Fake board", ["version"] = Version },
        ["providers"] = new JsonArray(new JsonObject { ["id"] = "board-cards", ["policy"] = "reference", ["domain"] = "household" }),
        ["capabilities"] = new JsonArray("health", "resources.list", "resources.read", "actions"),
        ["credential"] = new JsonObject { ["label"] = "Board key" },
        ["resources"] = new JsonArray(new JsonObject { ["type"] = "card", ["provider"] = "board-cards", ["kind"] = "note", ["label"] = "Card" }),
        ["actions"] = Rename is null ? new JsonArray() : new JsonArray(new JsonObject
        {
            ["name"] = Rename, ["label"] = "Rename a card", ["target"] = "card", ["revision"] = true, ["undo"] = Rename,
            ["input"] = new JsonObject { ["title"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 200 } },
        }),
    };

    sealed class Answer(FakeBoard board) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (board.Down) throw new HttpRequestException("connection refused");
            if (request.Headers.Authorization?.Parameter != board.Token) return Json(HttpStatusCode.Unauthorized, Error("host_unauthorized"));
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path == "/.well-known/rhythm-connector") return Json(HttpStatusCode.OK, board.Descriptor());
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
            var credential = (string?)body["credential"];
            lock (board) board.Calls.Add((path, credential));
            if (credential is null || !board.keys.TryGetValue(credential, out var account)) return Json(HttpStatusCode.Unauthorized, Error("unauthorized"));
            var cards = board.Boards[account];
            switch (path)
            {
                case "/v1/health":
                    return Json(HttpStatusCode.OK, new JsonObject { ["state"] = "ok", ["account"] = new JsonObject { ["id"] = account, ["label"] = account + " (DEMO)" } });
                case "/v1/resources/list":
                {
                    if (board.FailingListings.Contains(account)) return Json(HttpStatusCode.InternalServerError, Error("internal"));
                    var checkpoint = $"{account}:{board.changes}";
                    if ((string?)body["checkpoint"] == checkpoint && body["after"] is null)
                        return Json(HttpStatusCode.OK, new JsonObject { ["unchanged"] = true, ["complete"] = true, ["checkpoint"] = checkpoint });
                    var limit = (int?)body["limit"] ?? 200; var after = (string?)body["after"];
                    var ids = cards.Keys.Order(StringComparer.Ordinal).Where(id => after is null || string.CompareOrdinal(id, after) > 0).ToArray();
                    var page = ids.Take(limit).ToArray();
                    return Json(HttpStatusCode.OK, new JsonObject
                    {
                        ["resources"] = new JsonArray([.. page.Select(id => (JsonNode)Resource(id, cards[id]))]),
                        ["next"] = ids.Length > limit ? page[^1] : null, ["complete"] = ids.Length <= limit, ["checkpoint"] = checkpoint,
                    });
                }
                case "/v1/resources/read":
                {
                    var id = (string)body["target"]!["externalId"]!;
                    if (!cards.TryGetValue(id, out var card)) return Json(HttpStatusCode.NotFound, Error("not_found"));
                    var read = Resource(id, card); read["format"] = "markdown"; read["text"] = $"# {card.Title}\n\n{card.Text}\n";
                    return Json(HttpStatusCode.OK, read);
                }
                case "/v1/actions/invoke":
                {
                    var requestId = (string)body["requestId"]!;
                    var fingerprint = new JsonArray(body["action"]?.DeepClone(), body["target"]?.DeepClone(), body["input"]?.DeepClone(), body["expectedRevision"]?.DeepClone()).ToJsonString();
                    JsonObject outcome;
                    lock (board)
                    {
                        if (board.requests.TryGetValue(account + "/" + requestId, out var earlier))
                        {
                            if (earlier.Fingerprint != fingerprint) return Json(HttpStatusCode.Conflict, Error("request_conflict"));
                            var again = (JsonObject)earlier.Outcome.DeepClone(); again["replayed"] = true;
                            return Json(HttpStatusCode.OK, again);
                        }
                        var id = (string)body["target"]!["externalId"]!;
                        if (!cards.TryGetValue(id, out var card))
                            outcome = new JsonObject { ["requestId"] = requestId, ["status"] = "rejected", ["code"] = "not_found", ["reason"] = "No such card." };
                        else if (body["expectedRevision"] is JsonValue expected && (string)expected! != $"r{card.Revision}")
                            outcome = new JsonObject { ["requestId"] = requestId, ["status"] = "rejected", ["code"] = "revision_conflict", ["reason"] = "Changed." };
                        else
                        {
                            var title = (string)body["input"]!["title"]!;
                            cards[id] = (title, card.Text, card.Revision + 1);
                            board.changes++;
                            board.Applied[requestId] = board.Applied.GetValueOrDefault(requestId) + 1;
                            outcome = new JsonObject
                            {
                                ["requestId"] = requestId, ["status"] = "applied",
                                ["receipt"] = new JsonObject { ["id"] = $"rcpt-{++board.receipts}", ["at"] = "2026-11-23T12:00:00Z", ["revision"] = $"r{card.Revision + 1}" },
                                ["before"] = new JsonObject { ["title"] = card.Title, ["revision"] = $"r{card.Revision}" },
                                ["after"] = new JsonObject { ["title"] = title, ["revision"] = $"r{card.Revision + 1}" },
                            };
                        }
                        board.requests[account + "/" + requestId] = (fingerprint, outcome);
                        if (board.DropNextAnswer) { board.DropNextAnswer = false; throw new HttpRequestException("The response ended prematurely."); }
                    }
                    var first = (JsonObject)outcome.DeepClone(); first["replayed"] = false;
                    return Json(HttpStatusCode.OK, first);
                }
                case "/v1/actions/get":
                {
                    var requestId = (string)body["requestId"]!;
                    lock (board)
                    {
                        if (!board.requests.TryGetValue(account + "/" + requestId, out var held))
                            return Json(HttpStatusCode.OK, new JsonObject { ["found"] = false, ["requestId"] = requestId });
                        var found = (JsonObject)held.Outcome.DeepClone(); found["found"] = true;
                        return Json(HttpStatusCode.OK, found);
                    }
                }
            }
            return Json(HttpStatusCode.NotFound, Error("not_found"));
        }

        static JsonObject Resource(string id, (string Title, string Text, int Revision) card) => new()
        {
            ["type"] = "card", ["externalId"] = id, ["title"] = card.Title, ["revision"] = $"r{card.Revision}",
            ["modifiedAt"] = "2026-11-20T09:00:00Z", ["overview"] = card.Text,
        };
        static JsonObject Error(string code) => new() { ["error"] = new JsonObject { ["code"] = code, ["message"] = "Refused." } };
        static HttpResponseMessage Json(HttpStatusCode status, JsonNode body) =>
            new(status) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
    }
}
