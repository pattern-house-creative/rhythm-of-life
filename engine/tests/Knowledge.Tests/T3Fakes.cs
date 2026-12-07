using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Knowledge.Tests;

// A T3 Code environment served in-process, as T3's MCP server and its outside-client sign-in behave
// (docs/dev/agent-sessions.md): OAuth metadata, stateless client registration, an authorization code with PKCE, bearer
// tokens that are each a sign-in of their own, and the orchestrator tools Rhythm calls. A clientRequestId is matched only
// within the sign-in that sent it, as T3 scopes its command ids by the MCP client session. Every thread, project and
// message is fictional and labelled DEMO. Switches for the faults Rhythm must survive: T3 down, an answer lost after the
// command was applied, a token expired or revoked, a read-only sign-in, a queued delivery, answers as server-sent events.
// Each sign-in has the level a person approved (Level: T3's AuthMcpClientAccess, read-only to full-access), and refuses as
// T3 v0.1.13 does (apps/server McpToolAccess, delegatedTaskModes): its token answer's scope is mcpClientScopes(level); a
// read-only sign-in's writes are capability_denied in refuseReadOnlyClient's words; a launch asking for a mode above the
// level is runtime_mode_escalation_denied (resolveRuntimeMode), and one naming none runs at the level; a message, interrupt,
// model or answer to a thread that runs above the level is runtime_mode_escalation_denied (assertTargetWithinLimits); both
// before T3 looks at a clientRequestId it has seen; orchestrator_capabilities answers the level as its runtimeMode
// (clientModeCeiling).
// A thread may hold questions for a person (t3_pending_request), listed, read and answered as T3 v0.1.11 does. Its
// answers carry the fields of T3 v0.1.11's contract (packages/contracts/src/orchestratorMcp.ts): a t3_thread_list item
// (OrchestratorMcpThreadListItem) has no held-request count, active run, branch, checkout or archived flag; a
// t3_thread_read thread (OrchestratorMcpThreadDetail) has them all. Both carry snoozed and snoozedUntil (null unless
// snoozed); each run names the instance and model it ran on; a timeline item has its itemId (T3's id, made from the
// provider's native item id with each part URI-encoded), position, visibility and status; orchestrator_capabilities
// lists each instance with its driverKind, displayName, constraints, canRunChildTask and models (an effort option with its
// values and default); t3_thread_configure answers the dispatch's sequence, not the new model. The instances, drivers and
// models are made up (acct-a, acct-b and acct-c; drivera and driverb; model-one, model-two, model-three). Driver drivera
// stands for one that writes T3's usage-limit notice (as T3's Claude adapter does); driverb for one that writes none (as
// Codex's): its stop is the error item alone.
// A thread may hold a key card a person fills in T3 (request_secret), as T3 v0.1.13 keeps one (apps/server
// OrchestratorMcpService.requestSecret, dispatchSecretRequestRecord, turnItemText): a turn item of type secret_request on the
// run that asked, status waiting while it is open, completed once saved and cancelled once declined, timed out or its run
// ended, titled with its label, its text "Asked the user for <label>: <pending, saved, declined or cancelled>.", its id
// "turn-item:secret-request:<thread>:<run>:<key>"; next to it the request_secret call (a dynamic_tool item, running while
// the card waits). It counts in no pendingRequestCount and t3_pending_request lists none; a list item's itemCount counts it
// with every other turn item; it leaves the thread's update time and status as they were. Never a value.
internal sealed class FakeT3
{
    public const string Origin = "https://t3.example.invalid";
    public const string MappedProject = "proj-demo-mapped", OtherProject = "proj-demo-other";
    public string Environment { get; set; } = "env-demo-0001";
    public const string Manual = "thread-demo-manual", Lead = "thread-demo-lead", Child = "thread-demo-child", Unmapped = "thread-demo-unmapped",
        TwinA = "thread-demo-twin-a", TwinB = "thread-demo-twin-b";
    // A prompt's words the tests look for everywhere Rhythm keeps anything: they must be nowhere.
    public static readonly string Secretish = string.Concat("DEMO prompt words ", "never-kept-", "7f3a");

    public bool Down { get; set; }
    public bool DropNextAnswer { get; set; }
    // A question's answer lost on its way, before T3 applied it (so the question still waits).
    public bool DropNextRequest { get; set; }
    // T3 refuses every answer with these words (as for a project whose provider is disabled).
    public string? RespondRefusal { get; set; }
    // Each t3_pending_request call: its action and thread; and a failure its list and read answer with (a code).
    public List<(string Action, string Thread)> Pending { get; } = [];
    public string? PendingFailure { get; set; }
    // t3_pending_request does not answer at all (as a T3 that hangs on it), while every other tool does; each call is
    // noted in Pending as ("down", thread).
    public bool PendingDown { get; set; }
    int sequence = 100;
    public bool QueueSends { get; set; }
    public bool Events { get; set; }
    public bool ReadOnly { get; set; }
    public string Version { get; set; } = "0.1.11";
    public HashSet<string> MissingTools { get; } = [];
    public List<string> Calls { get; } = [];
    // The thread each t3_thread_read read, and each such read's arguments.
    public List<string> Reads { get; } = [];
    public List<JsonObject> ReadArgs { get; } = [];
    // T3 0.1.13's limit on a t3_thread_read answer (THREAD_READ_RESULT_MAX_BYTES).
    public const int ReadMaxBytes = 30_000;
    public List<(string Tool, string Key)> Applied { get; } = [];
    // The provider instances orchestrator_capabilities lists, in order: driver, models on its short list, models found only
    // by a search, and the id of their effort option. ProviderEnabled false: listed with a constraint. Each launch's arguments.
    public sealed record Instance(string Id, string Driver, string[] Models, string[] Hidden, string Option, bool ChildTasks = true);
    public List<Instance> Instances { get; } =
    [
        new("acct-a", "drivera", ["model-one", "model-three"], [], "effort"),
        new("acct-b", "driverb", ["model-two"], ["model-hidden"], "reasoningEffort"),
        new("acct-c", "drivera", ["model-one"], [], "effort"),
    ];
    public Dictionary<string, bool> ProviderEnabled { get; } = new(StringComparer.Ordinal) { ["acct-a"] = true, ["acct-b"] = true, ["acct-c"] = true };
    // A model's option descriptors as T3's provider snapshot holds them (ProviderOptionDescriptor: {id, type "select" with
    // options [{id, label}] and an optional currentValue, or type "boolean"; role "mode" for one that sets the agent's own
    // mode}), in place of the one select effort option of its instance (Instance.Option, low to max). null: the model has
    // no descriptors at all, so T3 checks none of its options; an empty list: it has none, so T3 refuses every option.
    public Dictionary<(string Instance, string Model), JsonArray?> Descriptors { get; } = [];
    public JsonArray? DescriptorsOf(Instance i, string model) => Descriptors.TryGetValue((i.Id, model), out var own) ? own
        : new JsonArray(new JsonObject { ["id"] = i.Option, ["type"] = "select", ["options"] = new JsonArray([.. new[] { "low", "medium", "high", "xhigh", "max" }
            .Select(v => (JsonNode)new JsonObject { ["id"] = v, ["label"] = v })]), ["currentValue"] = "high" });
    // The words of a disabled instance's constraint.
    public string Constraint { get; set; } = "Provider instance is disabled.";
    public int CapabilityReads;
    public List<JsonObject> Launches { get; } = [];
    // The level a person approves on T3's page for the next sign-in (ReadOnly, or operate: false, approves read-only).
    public string Level { get; set; } = "full-access";
    // Each configure call.
    public List<(string Thread, string Model)> Configured { get; } = [];
    // Each configure's whole model selection, as sent.
    public List<(string Thread, JsonObject Selection)> Selections { get; } = [];
    // The instance and model each run ran on, and when it was asked for, as T3 records them when the run starts.
    public Dictionary<string, (string Instance, string Model)> RunTargets { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, DateTimeOffset> RunAsked { get; } = new(StringComparer.Ordinal);
    // T3 refuses every message (as for a session it won't take one into).
    public bool RefuseSends { get; set; }
    // Each t3_thread_organize call T3 applied (its thread and action), and each message sent with freshContext (its thread
    // and words), in order.
    public List<(string Thread, string Action)> Organized { get; } = [];
    public List<(string Thread, string Message)> FreshSends { get; } = [];
    public bool AdvertiseRevoke { get; set; } = true;
    public bool RefuseRevoke { get; set; }
    public bool DefaultModel { get; set; } = true;
    public string? LaunchRefusal { get; set; }
    public int ActiveSignIns => tokens.Values.Count(t => !t.Revoked);
    // T3 stops an interrupted run only after this many reads of its thread (as a real run takes a moment to stop).
    public int InterruptLag { get; set; }
    // T3 refuses launches on these models, in a usage limit's words. T3's launch does not refuse for usage (a limited model
    // fails its run instead): this only exercises the engine's guard for such a refusal.
    public HashSet<string> RefuseLaunchModels { get; } = [];
    // t3_thread_wait answers naming this thread instead of the one asked about (a T3 that mixes its answers up).
    public string? WaitAnswersFor { get; set; }
    // Runs as each tool call arrives, before T3 answers it (its name and arguments): a test changes the world at an exact
    // point of the engine's work, as a person's save from another page would land then.
    public Action<string, JsonObject>? BeforeTool { get; set; }

    readonly Dictionary<string, (string Challenge, string Client, string Redirect, string Resource, string Access)> codes = [];
    // Each client registered and the redirects it registered.
    readonly Dictionary<string, string[]> clients = [];
    readonly Dictionary<string, (int Session, string Access, bool Revoked)> tokens = [];

    // T3's code for a mode above the caller's.
    public const string ModeRefused = "runtime_mode_escalation_denied";
    // T3's levels (AuthMcpClientAccess) and the scopes a sign-in at each gets (mcpClientScopes).
    public static readonly string[] Levels = ["read-only", "approval-required", "auto-accept-edits", "auto", "full-access"];
    public static string Scope(string access) => access == "read-only" ? "orchestration:read"
        : access == "full-access" ? "orchestration:read orchestration:operate settings:write source-control:write" : "orchestration:read orchestration:operate";
    // runtimeModeRank: approval-required 0 to full-access 3.
    static int Rank(string? mode) => Array.IndexOf(T3RuntimeModes, mode);
    static readonly string[] T3RuntimeModes = ["approval-required", "auto-accept-edits", "auto", "full-access"];
    // clientModeCeiling: the mode an outside client's writes are capped at (a read-only one never reaches a write).
    static string Limit(string access) => access == "read-only" ? "approval-required" : access;
    readonly Dictionary<string, JsonObject> replies = [];
    int sessions, made;

    public sealed record Message(string Id, string? Run, string Text, DateTimeOffset At, bool Assistant = false);
    // A question a thread holds for a person: T3's request id, its questions as read returns them, its status (pending,
    // resolved, cancelled, expired), and the answers respond gave it.
    public sealed class Question
    {
        public required string Id;
        public required JsonArray Items;
        public string Status = "pending";
        public JsonObject? Answers;
    }
    public sealed class Thread
    {
        public required string Id, Project, Title, Status;
        public string? Parent, Relationship;
        public string CreatedBy = "agent", Source = "mcp";
        public DateTimeOffset Created = DateTimeOffset.Parse("2026-11-20T10:00:00Z"), Updated = DateTimeOffset.Parse("2026-11-20T10:05:00Z");
        public List<(string Id, string Status, string? Executed)> Runs = [];
        public List<Message> Items = [];
        public List<JsonObject> ToolActivity = [];
        public string Provider = "acct-a", Model = "model-demo", RuntimeMode = "full-access";
        // T3 snoozes a thread stopped on a usage limit until its reset (snoozedUntil is null unless it is snoozed).
        public DateTimeOffset? SnoozedUntil;
        // What it waits on, as T3 lists it; and an interrupt asked that lands after this many reads. Each background task is
        // listed with its kind and, when set, its description (T3 v0.1.13's threadBackgroundWork: taskId, kind, description,
        // awaited; never a command).
        public int PendingRequests, BackgroundTasks, InterruptReads;
        public string BackgroundKind = "background_task";
        public string? BackgroundDescription;
        // Questions for a person; PendingRequests are the other requests T3 holds (permission approvals), never listed.
        public List<Question> Questions = [];
        public int Pending => PendingRequests + Questions.Count(q => q.Status == "pending");
        public bool BlockedOnWait, IsolatedCheckout;
        public bool Settled = false;
        // Archived in T3 (t3_thread_organize): T3 lists only its active threads, so an archived one leaves the listing.
        public bool Archived;
        public string CheckoutPath = "/demo/isolated";
        // The branch its checkout is on, which T3 gives on a read (OrchestratorMcpThreadDetail.branch), never on a list item.
        public string? Branch = "t3/demo-branch";
        // Error items of failed runs, as T3's activity view shows them (title "Usage limit reached" or "Provider error",
        // text the failure's message), and system notices (a usage-limit notice's item id names its window and reset).
        public List<(string Run, string Title, string Text)> Errors = [];
        public List<(string Run, string Text, DateTimeOffset At, string? ItemId)> Notices = [];
        // Key cards opened in it, oldest first.
        public List<Card> Cards = [];
        // What each run handed back as its result (t3_submit_output against the launch's outputSchema), by run id: T3 keeps
        // it on the run, and t3_thread_wait answers it as output.
        public Dictionary<string, JsonNode?> Outputs = [];
        // Its turn items as T3's list item counts them (itemCount): messages, tool calls, notices, errors, and each key card
        // with its request_secret call.
        public int ItemCount => Items.Count + ToolActivity.Count + Notices.Count + Errors.Count + 2 * Cards.Count;
    }
    // A key card: its T3 item id, the run that asked, its label, the reason and field labels the request_secret call gave,
    // its secretStatus (pending, saved, declined, cancelled; T3's item status waiting, completed or cancelled) and when T3
    // recorded it.
    public sealed class Card
    {
        public required string Id, Run, Label, Reason;
        public string[] Fields = [];
        public string SecretStatus = "pending";
        public DateTimeOffset At = DateTimeOffset.UtcNow;
        public string Status => SecretStatus switch { "pending" => "waiting", "saved" => "completed", _ => "cancelled" };
    }
    public Dictionary<string, Thread> Threads { get; } = new()
    {
        [Manual] = new() { Id = Manual, Project = MappedProject, Title = "DEMO manual session", Status = "running", CreatedBy = "user", Source = "app",
            Runs = [("run-manual-1", "completed", "model-demo"), ("run-manual-2", "running", null)] },
        [Lead] = new() { Id = Lead, Project = MappedProject, Title = "DEMO project lead", Status = "waiting", Runs = [("run-lead-1", "waiting", "model-demo")] },
        [Child] = new() { Id = Child, Project = MappedProject, Title = "DEMO worker", Status = "running", Parent = Lead, Relationship = "subagent",
            Runs = [("run-child-1", "running", "model-demo")] },
        [Unmapped] = new() { Id = Unmapped, Project = OtherProject, Title = "DEMO elsewhere", Status = "running", Runs = [("run-other-1", "running", null)] },
        // Two sessions with one title and a session with many runs: identity is the thread id, never the title.
        [TwinA] = new() { Id = TwinA, Project = MappedProject, Title = "DEMO same title", Status = "completed",
            Runs = [("run-twin-a-1", "completed", "model-demo"), ("run-twin-a-2", "completed", "model-demo"), ("run-twin-a-3", "completed", "model-demo")] },
        [TwinB] = new() { Id = TwinB, Project = MappedProject, Title = "DEMO same title", Status = "idle", Runs = [] },
    };

    public FakeT3()
    {
        foreach (var t in Threads.Values) t.Items.Add(new($"msg-{t.Id}-0", t.Runs.FirstOrDefault().Id, Secretish, t.Created));
    }

    public HttpMessageHandler Handler => new Answer(this);

    // A t3_thread_read as an operating sign-in makes it, answered straight from the stand-in (no sign-in, no HTTP): its
    // structured answer; a refusal throws with its text.
    public JsonElement Read(JsonObject args)
    {
        lock (this)
        {
            var result = new Answer(this).Tool("t3_thread_read", (JsonObject)args.DeepClone(), (0, "full-access", false));
            if (result["structuredContent"] is JsonObject answer) return JsonSerializer.SerializeToElement(answer);
            throw new InvalidOperationException(result.ToJsonString());
        }
    }

    // What T3's approval page does when a person approves (T3 v0.1.13 McpOAuth.approve): a code for this authorization,
    // back to the redirect it presented, which must be one its client registered (redirectMatches: an https one exactly,
    // a loopback one by host, path and query), with code, state and iss set on that address's own query (redirectWith).
    // The level approved: level, else Level; read-only when operate is false or ReadOnly is set.
    public string Approve(string authorizeUrl, bool operate = true, string? level = null)
    {
        var (q, redirect) = Authorized(authorizeUrl);
        var code = "code-" + Guid.NewGuid().ToString("N");
        var access = !operate || ReadOnly ? "read-only" : level ?? Level;
        Assert.Contains(access, Levels);
        lock (this) codes[code] = (q["code_challenge"]!, q["client_id"]!, redirect, q["resource"]!, access);
        return RedirectWith(redirect, ("code", code), ("state", q["state"]), ("iss", Origin));
    }

    // What T3's approval page does when a person chooses Deny (McpOAuth.deny).
    public string Deny(string authorizeUrl)
    {
        var (q, redirect) = Authorized(authorizeUrl);
        return RedirectWith(redirect, ("error", "access_denied"), ("state", q["state"]), ("iss", Origin));
    }

    (System.Collections.Specialized.NameValueCollection Query, string Redirect) Authorized(string authorizeUrl)
    {
        var url = new Uri(authorizeUrl);
        var q = System.Web.HttpUtility.ParseQueryString(url.Query);
        Assert.Equal(Origin + "/oauth/mcp/authorize", url.GetLeftPart(UriPartial.Path));
        Assert.Equal(("code", "S256"), (q["response_type"], q["code_challenge_method"]));
        var redirect = q["redirect_uri"]!;
        string[] registered;
        lock (this) registered = clients.TryGetValue(q["client_id"]!, out var r) ? r : [];
        Assert.Contains(registered, uri => RedirectMatches(uri, redirect));
        return (q, redirect);
    }

    static string RedirectWith(string redirect, params (string Name, string? Value)[] members)
    {
        var url = new UriBuilder(redirect);
        var query = System.Web.HttpUtility.ParseQueryString(url.Query);
        foreach (var (name, value) in members) if (value is not null) query[name] = value;
        url.Query = string.Join("&", query.AllKeys.Select(k => $"{Uri.EscapeDataString(k!)}={Uri.EscapeDataString(query[k]!)}"));
        return url.Uri.AbsoluteUri;
    }

    // T3's parseRedirect: https, or http on localhost, 127.0.0.1 or [::1]; no user, no fragment, at most 512 characters.
    static Uri? ParseRedirect(string value) =>
        value.Length <= 512 && !value.Contains('#') && Uri.TryCreate(value, UriKind.Absolute, out var u) && u.UserInfo.Length == 0
        && (u.Scheme == "https" || u.Scheme == "http" && (u.Host is "localhost" or "127.0.0.1" or "[::1]")) ? u : null;

    static bool RedirectMatches(string registered, string presented)
    {
        if (ParseRedirect(registered) is not { } left || ParseRedirect(presented) is not { } right) return false;
        if (left.Scheme == "https" || right.Scheme == "https") return left.AbsoluteUri == right.AbsoluteUri;
        return left.Host == right.Host && left.AbsolutePath == right.AbsolutePath && left.Query == right.Query;
    }

    public void Revoke() { lock (this) foreach (var k in tokens.Keys.ToArray()) tokens[k] = tokens[k] with { Revoked = true }; }

    // A sign-in made directly at a level, for a test that reads the stand-in's own answers.
    public string IssueForTests(string access = "full-access")
    {
        lock (this)
        {
            var token = string.Concat("t3", "_demo_", "direct_", (++sessions).ToString());
            tokens[token] = (sessions, access, false);
            return token;
        }
    }

    // One question as T3's read gives it, with options {label, description[, value]}; its id is its words, as Claude's are.
    public static JsonObject Item(string question, params (string Label, string? Description, string? Value)[] options) => new()
    {
        ["id"] = question, ["header"] = "DEMO", ["question"] = question,
        ["options"] = new JsonArray([.. options.Select(o =>
        {
            var option = new JsonObject { ["label"] = o.Label, ["description"] = o.Description ?? o.Label };
            if (o.Value is not null) option["value"] = o.Value;
            return (JsonNode)option;
        })]),
    };

    // A thread asks: its run waits on the question until it is answered.
    public Question Ask(string thread, string request, params JsonObject[] items)
    {
        lock (this)
        {
            var t = Threads[thread];
            var q = new Question { Id = request, Items = new JsonArray([.. items.Select(i => (JsonNode)i.DeepClone())]) };
            t.Questions.Add(q);
            var run = t.Runs.FindLastIndex(r => r.Status is "running" or "waiting");
            if (run >= 0) t.Runs[run] = (t.Runs[run].Id, "waiting", t.Runs[run].Executed);
            t.Status = "waiting"; t.Updated = DateTimeOffset.UtcNow;
            return q;
        }
    }
    public int Count(string tool) { lock (this) return Applied.Count(a => a.Tool == tool); }

    // A thread's agent opens a key card (request_secret) on its running turn: T3 records the card waiting and the agent's
    // call waits on it. Its status, update time and held-request count stay as they were.
    public Card OpenCard(string thread, string label, string reason = "DEMO the deploy needs it", params string[] fields)
    {
        lock (this)
        {
            var t = Threads[thread];
            var run = t.Runs.LastOrDefault(r => r.Status is "preparing" or "starting" or "running" or "waiting").Id
                ?? throw new InvalidOperationException("T3 refuses a key card without an active run (parent_not_active).");
            var card = new Card { Id = $"turn-item:secret-request:{Uri.EscapeDataString(thread)}:{Uri.EscapeDataString(run)}%3Amcp-{t.Cards.Count + 1}",
                Run = run, Label = label, Reason = reason, Fields = fields };
            t.Cards.Add(card);
            return card;
        }
    }

    // The item id T3 gives a provider's native item: each part URI-encoded and joined with ':' (IdAllocator.joinId).
    public static string ItemId(string driver, string native) => "turn-item:provider:" + Uri.EscapeDataString(driver) + ":native-item:" + Uri.EscapeDataString(native);

    // A call to one of Rhythm's tools as T3's activity view shows it (OrchestratorMcpThreadTimelineItem, read on a live T3
    // 0.1.13 and in its adapters' code, and checked against T3's own records of real threads), with every id and
    // word made up. Its text is T3's JSON.stringify of {toolName, input, output} with two-space indents. Claude's adapter
    // names the tool "mcp__<connector>__<tool>" and its title in words ("Claim Work"); it keeps the output as {content:
    // "<the answer's JSON text>", _meta: {serverInfo}, structuredContent: <the answer>} for a tool that returns structured
    // content, and as {content: [{type: "text", text: "<the answer's JSON text>"}], _meta} for one that returns none
    // (structured false: dispatch_handoff). Codex's names it "<server>.<tool>", titled by that name, and keeps the
    // structured answer itself (mcpToolResultOutput), the content blocks for a tool with none, or {error} when it failed.
    // A call still running carries no output: JSON.stringify leaves the missing output out of the text.
    public static JsonObject RhythmCall(FakeT3 t3, string thread, string tool, JsonObject input, JsonObject answer, bool codex = false,
        DateTimeOffset? at = null, string status = "completed", bool structured = true)
    {
        var name = codex ? $"rhythm_demo.{tool}" : $"mcp__claude_ai_Rhythm_Demo_MCP__{tool}";
        var blocks = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = answer.ToJsonString() });
        var meta = new JsonObject { ["io.modelcontextprotocol/serverInfo"] = new JsonObject { ["name"] = "rhythm-engine", ["version"] = "0.1.0" } };
        JsonNode output = codex ? (structured ? answer.DeepClone() : blocks)
            : structured ? new JsonObject { ["content"] = answer.ToJsonString(), ["_meta"] = meta, ["structuredContent"] = answer.DeepClone() }
            : new JsonObject { ["content"] = blocks, ["_meta"] = meta };
        var call = new JsonObject { ["toolName"] = name, ["input"] = input.DeepClone() };
        if (status != "running") call["output"] = output;
        var text = call.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var native = codex ? $"call_{Guid.NewGuid():N}" : $"toolu_{Guid.NewGuid():N}"[..30];
        return new JsonObject
        {
            ["position"] = 0, ["visibility"] = "local", ["sourceThreadId"] = thread, ["itemId"] = ItemId(codex ? "codex" : "claudeAgent", native),
            ["runId"] = t3.Threads[thread].Runs.LastOrDefault().Id, ["messageId"] = null, ["createdBy"] = null, ["creationSource"] = null,
            ["type"] = "dynamic_tool", ["status"] = status,
            ["title"] = codex ? tool : string.Join(' ', tool.Split('_').Select(w => char.ToUpperInvariant(w[0]) + w[1..])),
            ["text"] = text, ["textTruncated"] = false, ["nextTextOffset"] = null, ["updatedAt"] = (at ?? DateTimeOffset.UtcNow).ToString("O"),
        };
    }

    // A failed call as T3 records it: Claude's adapter keeps the error's words as the content's text ({content: "Error: ...",
    // _meta}), Codex's keeps {error_code}; the item's status is failed.
    public static JsonObject FailedRhythmCall(FakeT3 t3, string thread, string tool, JsonObject input, string words, bool codex = false)
    {
        var item = RhythmCall(t3, thread, tool, input, new JsonObject(), codex, status: "failed");
        var call = JsonNode.Parse((string)item["text"]!)!.AsObject();
        call["output"] = codex ? new JsonObject { ["error_code"] = "INVALID_ARGUMENT" } : new JsonObject
        {
            ["content"] = $"Error: An error occurred invoking '{tool}': {words}",
            ["_meta"] = new JsonObject { ["io.modelcontextprotocol/serverInfo"] = new JsonObject { ["name"] = "rhythm-engine", ["version"] = "0.1.0" } },
        };
        item["text"] = call.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        return item;
    }

    // Rhythm's answer to a claim_work that took the claim, in the answer's own shape (made-up words).
    public static JsonObject ClaimAnswer(Guid ticket, Guid claim, string label, int revision) => new()
    {
        ["ok"] = true, ["id"] = ticket.ToString("D"), ["revision"] = revision, ["scope"] = "shared", ["owner"] = "household", ["status"] = "draft",
        ["work"] = new JsonObject { ["work_type"] = "task", ["state"] = "active", ["priority"] = null }, ["changed"] = new JsonArray("work_state"),
        ["message"] = "DEMO claimed. Keep claim_id: claim_work with it renews the claim.",
        ["claim"] = new JsonObject { ["id"] = claim.ToString("D"), ["label"] = label, ["claimed_at"] = DateTimeOffset.UtcNow.ToString("O"),
            ["expires_at"] = DateTimeOffset.UtcNow.AddHours(2).ToString("O"), ["renewed"] = false },
    };

    // A run stopped on a usage limit as a T3 driver reports one: the failed run's error item, and for a driver that writes
    // one (drivera, as T3's Claude adapter) the notice whose native id is "usage-limit:<provider turn>:<window>:<reset epoch
    // seconds>". driverb (as Codex) writes no notice.
    public void UsageLimit(string thread, string window, DateTimeOffset reset, string driver = "drivera")
    {
        lock (this)
        {
            var t = Threads[thread];
            var run = t.Runs.Count > 0 ? t.Runs[^1].Id : $"run-{thread}-1";
            if (t.Runs.Count == 0) t.Runs.Add((run, "failed", null)); else t.Runs[^1] = (run, "failed", null);
            var turn = $"provider-turn:provider:{driver}:native-turn:{Uri.EscapeDataString(run)}";
            if (driver == "drivera")
                t.Notices.Add((run, $"DEMO usage limit reached. This turn is paused until the {window} limit resets.", DateTimeOffset.UtcNow,
                    ItemId(driver, $"usage-limit:{turn}:{window}:{reset.ToUnixTimeSeconds()}")));
            t.Errors.Add((run, "Usage limit reached", "DEMO the provider's usage limit was reached."));
            t.Status = "failed"; t.Updated = DateTimeOffset.UtcNow;
        }
    }

    // The UTF-8 size of a value's JSON as T3 measures it (JSON.stringify: no indents, only quotes, backslashes and control
    // characters escaped).
    static readonly JsonSerializerOptions AsJavaScript = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    static int Bytes(JsonNode node) => Encoding.UTF8.GetByteCount(node.ToJsonString(AsJavaScript));

    // An item alone too large for an answer, its text cut until it fits (timelineItemWithin), as a cut text is marked.
    static JsonObject Within(JsonObject item, int budget)
    {
        if ((string?)item["text"] is not { Length: > 1 } text) return item;
        JsonObject Cut(int chars)
        {
            var copy = (JsonObject)item.DeepClone();
            copy["text"] = text[..chars]; copy["textTruncated"] = true; copy["nextTextOffset"] = chars;
            return copy;
        }
        int low = 1, high = text.Length - 1, best = 1;
        while (low <= high)
        {
            var mid = (low + high) / 2;
            if (Bytes(Cut(mid)) <= budget) { best = mid; low = mid + 1; } else high = mid - 1;
        }
        return Cut(best);
    }

    sealed class Answer(FakeT3 t3) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (t3.Down) throw new HttpRequestException("connection refused");
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            lock (t3)
            {
                switch (path)
                {
                    case "/.well-known/oauth-protected-resource/mcp":
                        return Json(new JsonObject { ["resource"] = Origin + "/mcp", ["authorization_servers"] = new JsonArray(Origin),
                            ["scopes_supported"] = new JsonArray("orchestration:read", "orchestration:operate") });
                    case "/.well-known/oauth-authorization-server":
                        return Json(new JsonObject
                        {
                            ["issuer"] = Origin, ["authorization_endpoint"] = Origin + "/oauth/mcp/authorize", ["token_endpoint"] = Origin + "/oauth/mcp/token",
                            ["registration_endpoint"] = Origin + "/oauth/mcp/register", ["revocation_endpoint"] = t3.AdvertiseRevoke ? Origin + "/oauth/mcp/revoke" : null,
                            ["code_challenge_methods_supported"] = new JsonArray("S256"), ["scopes_supported"] = new JsonArray("orchestration:read", "orchestration:operate"),
                        });
                    case "/oauth/mcp/register":
                        var reg = JsonNode.Parse(body)!;
                        var uris = reg["redirect_uris"]!.AsArray().Select(u => (string)u!).ToArray();
                        // T3 registers between one and ten redirects, each one parseRedirect takes (McpOAuth.register).
                        if (uris.Length is 0 or > 10 || uris.Any(u => ParseRedirect(u) is null))
                            return Json(new JsonObject { ["error"] = "invalid_redirect_uri",
                                ["error_description"] = "Redirect URIs must be https, or http on localhost, 127.0.0.1 or [::1]." }, HttpStatusCode.BadRequest);
                        var client = "client-demo-" + reg["client_name"] + "-" + Guid.NewGuid().ToString("N")[..8];
                        lock (t3) t3.clients[client] = uris;
                        return Json(new JsonObject { ["client_id"] = client, ["redirect_uris"] = reg["redirect_uris"]!.DeepClone() });
                    case "/oauth/mcp/token": return Token(System.Web.HttpUtility.ParseQueryString(body));
                    case "/oauth/mcp/revoke":
                        if (t3.RefuseRevoke) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                        var revoked = System.Web.HttpUtility.ParseQueryString(body)["token"];
                        if (revoked is not null && t3.tokens.TryGetValue(revoked, out var r)) t3.tokens[revoked] = r with { Revoked = true };
                        return Json(new JsonObject());
                    case "/mcp": return Mcp(request, body);
                }
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        HttpResponseMessage Token(System.Collections.Specialized.NameValueCollection form)
        {
            var code = form["code"] ?? "";
            if (!t3.codes.Remove(code, out var pending) || form["client_id"] != pending.Client || form["redirect_uri"] != pending.Redirect
                || form["resource"] != pending.Resource
                || Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"] ?? ""))).TrimEnd('=').Replace('+', '-').Replace('/', '_') != pending.Challenge)
                return Json(new JsonObject { ["error"] = "invalid_grant" }, HttpStatusCode.BadRequest);
            var token = string.Concat("t3", "_demo_", "token_", (++t3.sessions).ToString());
            t3.tokens[token] = (t3.sessions, pending.Access, false);
            // McpOAuth.exchangeCode: the scope is encodeOAuthScope(mcpClientScopes(access)).
            return Json(new JsonObject { ["access_token"] = token, ["token_type"] = "Bearer", ["expires_in"] = 30 * 24 * 3600,
                ["scope"] = Scope(pending.Access) });
        }

        HttpResponseMessage Mcp(HttpRequestMessage request, string body)
        {
            var token = request.Headers.Authorization?.Parameter;
            if (token is null || !t3.tokens.TryGetValue(token, out var session) || session.Revoked) return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            var rpc = JsonNode.Parse(body)!.AsObject();
            var method = (string)rpc["method"]!;
            if (rpc["id"] is null) return new HttpResponseMessage(HttpStatusCode.Accepted);
            if (method == "tools/call" && t3.PendingDown && (string?)rpc["params"]!["name"] == "t3_pending_request")
            {
                t3.Pending.Add(("down", (string?)rpc["params"]!["arguments"]?["threadId"] ?? ""));
                throw new HttpRequestException("T3 did not answer");
            }
            if (method == "tools/call" && t3.DropNextRequest && (string?)rpc["params"]!["name"] == "t3_pending_request"
                && (string?)rpc["params"]!["arguments"]?["action"] == "respond")
            {
                t3.DropNextRequest = false;
                throw new HttpRequestException("the request was lost");
            }
            JsonObject result = method switch
            {
                "initialize" => new JsonObject { ["protocolVersion"] = "2025-06-18", ["serverInfo"] = new JsonObject { ["name"] = "t3-code", ["version"] = t3.Version },
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() } },
                "tools/list" => new JsonObject { ["tools"] = new JsonArray([.. new[] { "t3_environment_read", "t3_project_list", "t3_thread_list", "t3_thread_read",
                    "t3_thread_send", "t3_thread_interrupt", "t3_thread_launch", "t3_thread_wait", "orchestrator_capabilities", "t3_thread_configure",
                    "t3_pending_request", "t3_thread_organize" }.Where(n => !t3.MissingTools.Contains(n))
                    .Select(n => (JsonNode)new JsonObject { ["name"] = n })]) },
                "tools/call" => Tool((string)rpc["params"]!["name"]!, rpc["params"]!["arguments"]!.AsObject(), session),
                _ => new JsonObject(),
            };
            var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = rpc["id"]!.DeepClone(), ["result"] = result };
            if (method == "tools/call" && t3.DropNextAnswer && ((string)rpc["params"]!["name"]! is "t3_thread_send" or "t3_thread_interrupt" or "t3_thread_launch" or "t3_thread_organize"
                || (string)rpc["params"]!["name"]! == "t3_pending_request" && (string?)rpc["params"]!["arguments"]?["action"] == "respond"))
            {
                t3.DropNextAnswer = false;
                throw new HttpRequestException("the answer was lost");
            }
            var response = t3.Events
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("event: message\ndata: " + reply.ToJsonString() + "\n\n", Encoding.UTF8, "text/event-stream") }
                : Json(reply);
            if (method == "initialize") response.Headers.Add("Mcp-Session-Id", "mcp-session-demo");
            return response;
        }

        internal JsonObject Tool(string name, JsonObject args, (int Session, string Access, bool Revoked) session)
        {
            t3.Calls.Add(name);
            t3.BeforeTool?.Invoke(name, args);
            static JsonObject Ok(JsonObject o) => new() { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = o.ToJsonString() }), ["structuredContent"] = o };
            static JsonObject Fail(string code, string? message = null) => new() { ["isError"] = true, ["content"] = new JsonArray(new JsonObject { ["type"] = "text",
                ["text"] = new JsonObject { ["code"] = code, ["message"] = message ?? "DEMO refusal " + code }.ToJsonString() }) };
            // The tools that write (McpToolAccess: writesThreads for send, interrupt, organize, a configure with a model and an answer;
            // startsThreads for a launch), checked before their handler runs, so before a clientRequestId is looked up.
            var ceiling = Limit(session.Access);
            var writesThread = name is "t3_thread_send" or "t3_thread_interrupt" or "t3_thread_organize" || name == "t3_thread_configure" && args["modelSelection"] is not null
                || name == "t3_pending_request" && (string?)args["action"] == "respond";
            JsonObject? gate = null;
            // refuseReadOnlyClient.
            if ((writesThread || name == "t3_thread_launch") && session.Access == "read-only")
                gate = Fail("capability_denied", "This tool changes the environment, and this MCP client was approved for read-only access.");
            // startsThreads: resolveRuntimeMode(the caller's limit, the mode asked for; none or inherit is the limit).
            else if (name == "t3_thread_launch" && (string?)args["runtimeMode"] is { } asked && asked != "inherit" && Rank(asked) > Rank(ceiling))
                gate = Fail(ModeRefused, $"Child runtime mode {asked} is broader than parent mode {ceiling}.");
            // writesThreads: assertTargetWithinLimits for a thread T3 holds (one it does not is the handler's thread_not_found).
            else if (writesThread && t3.Threads.TryGetValue((string?)args["threadId"] ?? "", out var target) && Rank(target.RuntimeMode) > Rank(ceiling))
                gate = Fail(ModeRefused, $"Thread \"{target.Id}\" runs in {target.RuntimeMode}/default, above this caller's {ceiling}/default limit. "
                    + "For linked calls, this limit is also capped by the link's approved access. This call does not create an approval request. "
                    + "Have the user act directly in the target thread through an authorized client.");
            if (gate is not null)
            {
                if (name == "t3_pending_request") t3.Pending.Add(("respond", (string?)args["threadId"] ?? ""));
                return gate;
            }
            if (name == "t3_thread_send" && t3.RefuseSends) return Fail("thread_busy");
            if (name == "t3_thread_launch" && t3.LaunchRefusal is { } why) return Fail(why);
            if (name == "t3_thread_launch" && (string?)args["modelSelection"]?["model"] is { } refused && t3.RefuseLaunchModels.Contains(refused))
                return Fail("provider_unavailable", $"DEMO usage limit reached on {refused}");
            // A clientRequestId is matched within the sign-in that sent it, as T3 scopes its command ids.
            var key = $"{session.Session}:{name}:{args["clientRequestId"]}";
            if (args["clientRequestId"] is not null && t3.replies.TryGetValue(key, out var earlier)) return Ok((JsonObject)earlier.DeepClone());
            // A new launch's model selection is checked as T3 v0.1.13 checks it (a replay of an accepted one is not): the
            // options it picks first (refuseAgentModePick), then each option against the model's descriptors (validateModelOptions).
            if (name == "t3_thread_launch" && args["modelSelection"] is JsonObject selection && LaunchOptions(selection, ceiling) is { } optionsRefused) return optionsRefused;
            JsonObject answer;
            switch (name)
            {
                case "t3_environment_read": return Ok(new JsonObject { ["environmentId"] = t3.Environment, ["label"] = "DEMO environment", ["serverVersion"] = t3.Version });
                case "orchestrator_capabilities":
                {
                    t3.CapabilityReads++;
                    // A search replaces the short list: it lists the models matching the words, hidden ones included.
                    var search = (string?)args["search"];
                    // A model's options as T3 answers them (capabilityModelOption): each descriptor's id, its values (a select's
                    // choice ids, false and true for a boolean) and its current value; none listed when it has none.
                    JsonObject Model(Instance i, string m)
                    {
                        var model = new JsonObject { ["id"] = m, ["label"] = $"DEMO {m}" };
                        if (t3.DescriptorsOf(i, m) is { Count: > 0 } descriptors)
                            model["options"] = new JsonArray([.. descriptors.Select(d =>
                            {
                                var option = new JsonObject { ["id"] = (string)d!["id"]!, ["values"] = (string?)d["type"] == "boolean" ? new JsonArray(false, true)
                                    : new JsonArray([.. d["options"]!.AsArray().Select(o => o!["id"]!.DeepClone())]) };
                                if (d["currentValue"] is { } value) option["default"] = value.DeepClone();
                                return (JsonNode)option;
                            })]);
                        return model;
                    }
                    JsonObject Provider(Instance i) => new()
                    {
                        ["providerInstanceId"] = i.Id, ["driverKind"] = i.Driver, ["displayName"] = $"DEMO {i.Id}",
                        ["models"] = new JsonArray([.. (search is null ? i.Models : i.Models.Concat(i.Hidden).Where(m => m.Contains(search, StringComparison.Ordinal)))
                            .Select(m => (JsonNode)Model(i, m))]),
                        ["canRunChildTask"] = i.ChildTasks, ["canRunCrossProviderChildTask"] = true,
                        ["constraints"] = t3.ProviderEnabled.GetValueOrDefault(i.Id) ? new JsonArray() : new JsonArray(t3.Constraint),
                    };
                    // An outside client's runtimeMode is its limit (OrchestratorMcpService.capabilities, clientModeCeiling).
                    return Ok(new JsonObject { ["parentThreadId"] = null, ["inheritedProviderInstanceId"] = null, ["inheritedModel"] = null,
                        ["runtimeMode"] = ceiling, ["interactionMode"] = "default", ["providers"] = new JsonArray([.. t3.Instances.Select(i => (JsonNode)Provider(i))]) });
                }
                // T3 v0.1.13's wait (OrchestratorMcpService.waitForThread, a read): the run asked for (none: the newest), its
                // status, timedOut while it has not ended (Rhythm asks it to wait a millisecond), and the result the run
                // handed back, when it did.
                case "t3_thread_wait":
                {
                    if (!t3.Threads.TryGetValue((string?)args["threadId"] ?? "", out var waited)) return Fail("thread_not_found");
                    var asked = (string?)args["runId"];
                    var run = asked is null ? waited.Runs.LastOrDefault() : waited.Runs.FirstOrDefault(r => r.Id == asked);
                    if (asked is not null && run.Id is null) return Fail("run_not_found");
                    var status = run.Id is null ? "idle" : run.Status;
                    var waitAnswer = new JsonObject
                    {
                        ["threadId"] = t3.WaitAnswersFor ?? waited.Id, ["runId"] = run.Id, ["status"] = status,
                        ["timedOut"] = status is not ("idle" or "completed" or "interrupted" or "failed" or "cancelled" or "rolled_back"),
                    };
                    if (run.Id is not null && waited.Outputs.TryGetValue(run.Id, out var submitted)) waitAnswer["output"] = submitted?.DeepClone();
                    return Ok(waitAnswer);
                }
                case "t3_project_list":
                    return Ok(new JsonObject { ["projects"] = new JsonArray(new JsonObject { ["projectId"] = MappedProject, ["title"] = "DEMO project A",
                        ["defaultModelSelection"] = t3.DefaultModel ? new JsonObject { ["model"] = "model-demo" } : null },
                        new JsonObject { ["projectId"] = OtherProject, ["title"] = "DEMO project B" }), ["nextCursor"] = null });
                case "t3_thread_list":
                {
                    var all = t3.Threads.Values.Where(t => !t.Archived).OrderByDescending(t => t.Updated).ToArray();
                    var from = args["cursor"]?.GetValue<int>() ?? 0;
                    var limit = args["limit"]?.GetValue<int>() ?? 20;
                    var page = all.Skip(from).Take(limit).ToArray();
                    return Ok(new JsonObject
                    {
                        ["threads"] = new JsonArray([.. page.Select(t => (JsonNode)new JsonObject
                        {
                            ["threadId"] = t.Id, ["projectId"] = t.Project, ["title"] = t.Title, ["createdBy"] = t.CreatedBy, ["creationSource"] = t.Source,
                            ["status"] = t.Status, ["latestRunId"] = t.Runs.LastOrDefault().Id, ["providerInstanceId"] = t.Provider, ["model"] = t.Model,
                            ["runtimeMode"] = t.RuntimeMode, ["interactionMode"] = "default", ["linkedPullRequest"] = null,
                            ["settled"] = t.Settled, ["settledAt"] = t.Settled ? t.Updated.ToString("O") : null, ["snoozed"] = Snoozed(t), ["snoozedUntil"] = Snoozed(t) ? t.SnoozedUntil!.Value.ToString("O") : null,
                            ["openPullRequestCount"] = 0, ["pinned"] = false, ["blockedOnThreadWait"] = t.BlockedOnWait, ["pendingBackgroundTasks"] = Background(t),
                            ["parentThreadId"] = t.Parent, ["relationshipToParent"] = t.Relationship, ["itemCount"] = t.ItemCount,
                            ["createdAt"] = t.Created.ToString("O"), ["updatedAt"] = t.Updated.ToString("O"),
                        })]),
                        ["nextCursor"] = from + limit < all.Length ? from + limit : null, ["total"] = all.Length,
                    });
                }
                case "t3_thread_read":
                {
                    t3.Reads.Add((string)args["threadId"]!);
                    t3.ReadArgs.Add((JsonObject)args.DeepClone());
                    if (!t3.Threads.TryGetValue((string)args["threadId"]!, out var t)) return Fail("thread_not_found");
                    var max = args["maxCharsPerItem"]?.GetValue<int>() ?? 20000;
                    if (t.InterruptReads > 0 && --t.InterruptReads == 0)
                    {
                        var stopping = t.Runs.FindLastIndex(r => r.Status is "running" or "waiting");
                        if (stopping >= 0) t.Runs[stopping] = (t.Runs[stopping].Id, "interrupted", t.Runs[stopping].Executed);
                        t.Status = "interrupted"; t.Updated = DateTimeOffset.UtcNow;
                        // As T3 does when an interrupted run ends: the next queued run starts.
                        var following = t.Runs.FindIndex(r => r.Status == "queued");
                        if (following >= 0) { t.Runs[following] = (t.Runs[following].Id, "running", t.Runs[following].Executed); t.Status = "running"; }
                    }
                    var history = t.Items.Select((m, position) => (JsonNode)new JsonObject
                    {
                        ["messageId"] = m.Id, ["runId"] = m.Run, ["type"] = m.Assistant ? "assistant_message" : "user_message", ["createdBy"] = "agent",
                        ["position"] = position, ["itemId"] = m.Id, ["sourceThreadId"] = t.Id, ["visibility"] = "local", ["status"] = "completed",
                        ["text"] = m.Text.Length > max ? m.Text[..max] : m.Text, ["createdAt"] = m.At.ToString("O"),
                    });
                    if ((string?)args["view"] == "activity")
                    {
                        // T3's timeline items (OrchestratorMcpThreadTimelineItem): a system notice's title and text are its
                        // message; an error's title is "Usage limit reached" or "Provider error" and its text the failure's message.
                        JsonObject Item(string run, string type, string status, string? title, string text, string itemId) => new()
                        {
                            ["position"] = 0, ["visibility"] = "local", ["sourceThreadId"] = t.Id, ["itemId"] = itemId, ["runId"] = run, ["messageId"] = null,
                            ["createdBy"] = null, ["creationSource"] = null, ["type"] = type, ["status"] = status, ["title"] = title,
                            ["text"] = text.Length > max ? text[..max] : text, ["textTruncated"] = text.Length > max, ["updatedAt"] = DateTimeOffset.UtcNow.ToString("O"),
                        };
                        // A tool item's text is cut to maxCharsPerItem like every other item's (textTruncated, nextTextOffset).
                        JsonNode Cut(JsonObject tool)
                        {
                            var copy = (JsonObject)tool.DeepClone();
                            if ((string?)copy["text"] is { } text && text.Length > max)
                            {
                                copy["text"] = text[..max]; copy["textTruncated"] = true; copy["nextTextOffset"] = max;
                            }
                            return copy;
                        }
                        history = history.Concat(t.ToolActivity.Select(Cut))
                            .Concat(t.Notices.Select(n => { var o = Item(n.Run, "system_notice", "completed", n.Text, n.Text,
                                n.ItemId ?? ItemId("drivera", $"notice:{n.Run}:{n.At.ToUnixTimeMilliseconds()}")); o["updatedAt"] = n.At.ToString("O"); return (JsonNode)o; }))
                            .Concat(t.Errors.Select(e => (JsonNode)Item(e.Run, "error", "failed", e.Title, e.Text, ItemId("drivera", $"terminal-failure:{e.Run}"))))
                            // Each key card after the request_secret call that opened it: the call's text is T3's JSON of
                            // {toolName, input, output}, cut like every other item's; the card's is turnItemText's line.
                            .Concat(t.Cards.SelectMany(card =>
                            {
                                var input = new JsonObject { ["label"] = card.Label, ["reason"] = card.Reason, ["timeoutMs"] = 3_600_000 };
                                if (card.Fields.Length > 0)
                                    input["fields"] = new JsonArray([.. card.Fields.Select((f, i) => (JsonNode)new JsonObject { ["name"] = $"field{i + 1}", ["label"] = f })]);
                                var call = new JsonObject { ["toolName"] = "mcp__t3-code__request_secret", ["input"] = input };
                                if (card.SecretStatus != "pending") call["output"] = new JsonObject { ["status"] = card.SecretStatus };
                                var tool = Item(card.Run, "dynamic_tool", card.SecretStatus == "pending" ? "running" : "completed", "request_secret",
                                    call.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), ItemId("claudeAgent", $"toolu_{Uri.EscapeDataString(card.Id)}"));
                                tool["updatedAt"] = card.At.ToString("O");
                                var item = Item(card.Run, "secret_request", card.Status, card.Label, $"Asked the user for {card.Label}: {card.SecretStatus}.", card.Id);
                                item["updatedAt"] = card.At.ToString("O");
                                return new JsonNode[] { tool, item };
                            }));
                    }
                    var limit = args["limit"]?.GetValue<int>() ?? 20;
                    // Each item's position is its place in the thread's timeline, as T3 numbers it.
                    var timeline = history.Select((item, position) => { item["position"] = position; return item; }).ToList();
                    // This is an external OAuth session. Only an explicit beforePosition reads backward from the tail; an itemId
                    // reads that one item.
                    var page = (args["itemId"] is JsonValue only ? timeline.Where(i => (string?)i["itemId"] == only.GetValue<string>()).Take(1)
                        : args["beforePosition"] is JsonValue before
                        ? timeline.TakeWhile((_, position) => position < before.GetValue<long>()).TakeLast(limit) : args["afterPosition"] is JsonValue after
                            ? timeline.Skip((int)after.GetValue<long>()+1).Take(limit) : timeline.Take(limit)).ToList();
                    // T3's paging (OrchestratorMcpService.readThread): the last item's position, whether later items follow, and
                    // the position to read earlier items before (beforePosition) when there are any.
                    var first = page.Count == 0 ? -1 : (int)page[0]["position"]!;
                    var last = page.Count == 0 ? -1 : (int)page[^1]["position"]!;
                    var read = new JsonObject
                    {
                        // T3's active run: the newest run that is preparing, starting, running or waiting.
                        ["thread"] = new JsonObject
                        {
                            ["threadId"] = t.Id, ["projectId"] = t.Project, ["title"] = t.Title, ["createdBy"] = t.CreatedBy, ["creationSource"] = t.Source,
                            ["status"] = t.Status, ["latestRunId"] = t.Runs.LastOrDefault().Id,
                            ["activeRunId"] = t.Runs.LastOrDefault(r => r.Status is "preparing" or "starting" or "running" or "waiting").Id,
                            ["providerInstanceId"] = t.Provider, ["model"] = t.Model, ["runtimeMode"] = t.RuntimeMode, ["interactionMode"] = "default",
                            ["linkedPullRequest"] = null, ["titleRegeneration"] = null, ["branch"] = t.Branch,
                            ["worktreePath"] = t.IsolatedCheckout ? t.CheckoutPath : null, ["parentThreadId"] = t.Parent, ["relationshipToParent"] = t.Relationship,
                            ["runCount"] = t.Runs.Count, ["itemCount"] = t.Items.Count, ["pendingRequestCount"] = t.Pending, ["archived"] = t.Archived,
                            ["settled"] = t.Settled, ["settledAt"] = t.Settled ? t.Updated.ToString("O") : null, ["snoozed"] = Snoozed(t), ["snoozedUntil"] = Snoozed(t) ? t.SnoozedUntil!.Value.ToString("O") : null,
                            ["openPullRequestCount"] = 0, ["pinned"] = false,
                            ["blockedOnThreadWait"] = t.BlockedOnWait, ["pendingBackgroundTasks"] = Background(t),
                            ["createdAt"] = t.Created.ToString("O"), ["updatedAt"] = t.Updated.ToString("O"),
                        },
                        ["recentRuns"] = new JsonArray([.. t.Runs.Select((r, i) => (JsonNode)new JsonObject
                        {
                            ["runId"] = r.Id, ["ordinal"] = i + 1, ["status"] = r.Status,
                            ["providerInstanceId"] = t3.RunTargets.TryGetValue(r.Id, out var ran) ? ran.Instance : t.Provider,
                            ["model"] = t3.RunTargets.TryGetValue(r.Id, out var on) ? on.Model : t.Model,
                            ["executedModel"] = r.Executed, ["requestedAt"] = (t3.RunAsked.TryGetValue(r.Id, out var asked) ? asked : t.Created.AddMinutes(i)).ToString("O"),
                            ["startedAt"] = t.Created.AddMinutes(i).ToString("O"), ["completedAt"] = r.Status is "running" or "waiting" ? null : t.Created.AddMinutes(i + 1).ToString("O"),
                        }).Reverse()]),
                        ["items"] = new JsonArray(),
                        ["nextPosition"] = null,
                        ["hasMore"] = false,
                        ["earlierPosition"] = null,
                    };
                    // T3 0.1.13 (timelineItemsWithinBudget): the answer keeps the page's items, from the end the caller pages
                    // toward, while their JSON fits ReadMaxBytes less the rest of the answer (at least half of it); a first item
                    // too large alone is kept with its text cut until it fits. Then nextPosition is the last kept item's
                    // position, and earlierPosition the first kept item's when items before it were left out.
                    var newestFirst = args["beforePosition"] is not null || args["itemId"] is not null;
                    var budget = Math.Max(ReadMaxBytes - Bytes(read), ReadMaxBytes / 2);
                    var kept = new List<JsonNode>();
                    var bytes = 0;
                    foreach (var item in newestFirst ? Enumerable.Reverse(page) : page)
                    {
                        bytes += Bytes(item) + (kept.Count == 0 ? 0 : 1);
                        if (bytes <= budget) { kept.Add(item); continue; }
                        if (kept.Count == 0) kept.Add(Within((JsonObject)item, budget));
                        break;
                    }
                    if (newestFirst) kept.Reverse();
                    var start = newestFirst ? page.Count - kept.Count : 0;
                    read["items"] = new JsonArray([.. kept]);
                    read["nextPosition"] = kept.Count == 0 ? null : (int)kept[^1]["position"]!;
                    read["hasMore"] = args["itemId"] is null && (page.Count > 0 && last < timeline.Count - 1 || !newestFirst && kept.Count < page.Count);
                    read["earlierPosition"] = args["itemId"] is null && kept.Count > 0 && (first > 0 || start > 0) ? (int)kept[0]["position"]! : null;
                    return Ok(read);
                }
                case "t3_thread_send":
                {
                    if (!t3.Threads.TryGetValue((string)args["threadId"]!, out var t)) return Fail("thread_not_found");
                    var running = t.Runs.LastOrDefault(r => r.Status == "running").Id;
                    // A fresh-context message (T3 v0.1.13 ThreadSendInput.freshContext) never steers: behind a running turn it waits.
                    var fresh = args["freshContext"] is JsonValue f && f.GetValueKind() == JsonValueKind.True;
                    if (fresh) t3.FreshSends.Add((t.Id, (string)args["message"]!));
                    string run, delivery;
                    if (running is not null && (t3.QueueSends || fresh)) { run = $"run-{t.Id}-{t.Runs.Count + 1}"; t.Runs.Add((run, "queued", null)); delivery = "queued"; }
                    else if (running is not null) { run = running; delivery = "steered"; }
                    else { run = $"run-{t.Id}-{t.Runs.Count + 1}"; t.Runs.Add((run, "running", null)); t.Status = "running"; delivery = "started"; }
                    t3.RunTargets.TryAdd(run, (t.Provider, t.Model));
                    t3.RunAsked.TryAdd(run, DateTimeOffset.UtcNow);
                    var id = $"msg-{t.Id}-{t.Items.Count}";
                    t.Items.Add(new(id, run, (string)args["message"]!, DateTimeOffset.UtcNow));
                    t.Updated = DateTimeOffset.UtcNow;
                    answer = new JsonObject { ["threadId"] = t.Id, ["messageId"] = id, ["runId"] = run, ["status"] = delivery == "queued" ? "queued" : "running", ["delivery"] = delivery };
                    break;
                }
                case "t3_thread_interrupt":
                {
                    if (!t3.Threads.TryGetValue((string)args["threadId"]!, out var t)) return Fail("thread_not_found");
                    if (t.Parent is not null) return Fail("thread_not_interruptible");
                    // As T3 0.1.13 answers (ThreadManagementService.interruptThread): a named run it does not hold is refused; a
                    // named run that ended answers its status; a named queued run is cancelled and the turn in progress goes on;
                    // with no run in progress, no run named says so and a named one is refused; a named run that is not the one
                    // in progress is refused; else the run in progress is interrupted.
                    var named = (string?)args["runId"];
                    if (named is not null)
                    {
                        var at = t.Runs.FindIndex(r => r.Id == named);
                        if (at < 0) return Fail("run_not_found");
                        if (t.Runs[at].Status is "completed" or "interrupted" or "failed" or "cancelled" or "rolled_back")
                        { answer = new JsonObject { ["threadId"] = t.Id, ["runId"] = named, ["status"] = t.Runs[at].Status }; break; }
                        if (t.Runs[at].Status == "queued")
                        {
                            t.Runs[at] = (named, "cancelled", t.Runs[at].Executed);
                            t.Updated = DateTimeOffset.UtcNow;
                            answer = new JsonObject { ["threadId"] = t.Id, ["runId"] = named, ["status"] = "interrupt_requested" };
                            break;
                        }
                    }
                    var index = t.Runs.FindLastIndex(r => r.Status is "preparing" or "starting" or "running" or "waiting");
                    if (index < 0)
                    {
                        if (named is not null) return Fail("thread_not_interruptible");
                        answer = new JsonObject { ["threadId"] = t.Id, ["runId"] = null, ["status"] = "no_active_run" };
                        break;
                    }
                    if (named is not null && t.Runs[index].Id != named) return Fail("thread_not_interruptible");
                    var run = t.Runs[index];
                    if (t3.InterruptLag > 0) t.InterruptReads = t3.InterruptLag;
                    else
                    {
                        t.Runs[index] = (run.Id, "interrupted", run.Executed);
                        t.Status = "interrupted"; t.Updated = DateTimeOffset.UtcNow;
                        // An interrupt does not hold the queue (only T3's Stop does): the next queued run starts.
                        var following = t.Runs.FindIndex(r => r.Status == "queued");
                        if (following >= 0) { t.Runs[following] = (t.Runs[following].Id, "running", t.Runs[following].Executed); t.Status = "running"; }
                    }
                    answer = new JsonObject { ["threadId"] = t.Id, ["runId"] = run.Id, ["status"] = "interrupt_requested" };
                    break;
                }
                case "t3_pending_request":
                {
                    var action = (string)args["action"]!;
                    var threadId = (string?)args["threadId"] ?? "";
                    t3.Pending.Add((action, threadId));
                    if (!t3.Threads.TryGetValue(threadId, out var t)) return Fail("thread_not_found", "DEMO thread not found");
                    if (t3.PendingFailure is { } failure && action != "respond") return Fail(failure, "DEMO pending failure");
                    if (action == "list")
                        return Ok(new JsonObject { ["requestIds"] = new JsonArray([.. t.Questions.Where(q => q.Status == "pending").Select(q => (JsonNode)q.Id)]) });
                    // read and respond both read the question first, as T3 does.
                    var asked = t.Questions.FirstOrDefault(q => q.Id == (string?)args["requestId"]);
                    if (asked is null) return Fail("invalid_request", "The pending user-input request was not found.");
                    if (asked.Status != "pending")
                        return Fail("invalid_request", asked.Status == "resolved" ? "The user-input request was already answered."
                            : $"The user-input request is no longer pending ({asked.Status}).");
                    if (action == "read") return Ok(new JsonObject { ["requestId"] = asked.Id, ["questions"] = asked.Items.DeepClone() });
                    if (t3.RespondRefusal is { } refusal) return Fail("orchestration_error", refusal);
                    asked.Status = "resolved";
                    asked.Answers = (JsonObject?)args["answers"]?.DeepClone();
                    // The run that waited on it carries on.
                    var waiting = t.Runs.FindLastIndex(r => r.Status == "waiting");
                    if (waiting >= 0) t.Runs[waiting] = (t.Runs[waiting].Id, "running", t.Runs[waiting].Executed);
                    t.Status = "running"; t.Updated = DateTimeOffset.UtcNow;
                    answer = new JsonObject { ["sequence"] = ++t3.sequence };
                    break;
                }
                case "t3_thread_organize":
                {
                    // As T3 v0.1.13 (thread/tools.ts ThreadOrganizeTool, strict arguments; Orchestrator.ts): an unknown argument
                    // is refused; archive refuses a thread archived already or one with running delegated tasks, unarchive
                    // one not archived, each as an orchestration_error in T3's words; else the command's sequence.
                    if (args.Select(a => a.Key).FirstOrDefault(k => k is not ("environmentId" or "threadId" or "action" or "snoozedUntil")) is { } unknown)
                        return Fail("invalid_request", $"Unknown argument \"{unknown}\"");
                    if (!t3.Threads.TryGetValue((string?)args["threadId"] ?? "", out var t)) return Fail("thread_not_found");
                    var what = (string?)args["action"];
                    if (what == "archive")
                    {
                        if (t.Archived) return Fail("orchestration_error", $"Thread {t.Id} is already archived.");
                        if (t3.Threads.Values.Any(x => x.Parent == t.Id && x.Status is "running" or "waiting" or "starting" or "preparing" or "queued"))
                            return Fail("orchestration_error", $"Thread {t.Id} has running delegated tasks. Wait for them or cancel them before archiving.");
                        t.Archived = true;
                    }
                    else if (what == "unarchive")
                    {
                        if (!t.Archived) return Fail("orchestration_error", $"Thread {t.Id} is not archived.");
                        t.Archived = false;
                    }
                    else return Fail("invalid_request");
                    t.Updated = DateTimeOffset.UtcNow;
                    t3.Organized.Add((t.Id, what));
                    answer = new JsonObject { ["sequence"] = ++t3.sequence };
                    break;
                }
                case "t3_thread_configure":
                {
                    // With modelSelection T3 dispatches the change and answers its sequence (OrchestrationV2DispatchCommandResult).
                    if (!t3.Threads.TryGetValue((string)args["threadId"]!, out var t)) return Fail("thread_not_found");
                    if (args["modelSelection"] is null)
                    {
                        var options = t3.Selections.LastOrDefault(x => x.Thread == t.Id && (string?)x.Selection["instanceId"] == t.Provider && (string?)x.Selection["model"] == t.Model).Selection?["options"];
                        return Ok(new JsonObject { ["threadId"]=t.Id, ["modelSelection"]=new JsonObject
                        { ["instanceId"]=t.Provider, ["model"]=t.Model, ["options"]=options?.DeepClone() ?? new JsonArray() } });
                    }
                    t.Provider = (string)args["modelSelection"]!["instanceId"]!;
                    t.Model = (string)args["modelSelection"]!["model"]!;
                    t3.Configured.Add((t.Id, t.Model));
                    t3.Selections.Add((t.Id, (JsonObject)args["modelSelection"]!.DeepClone()));
                    t.Updated = DateTimeOffset.UtcNow;
                    return Ok(new JsonObject { ["sequence"] = ++t3.sequence });
                }
                case "t3_thread_launch":
                {
                    var project = (string)args["projectId"]!;
                    t3.Launches.Add((JsonObject)args.DeepClone());
                    var id = $"thread-demo-launched-{++t3.made}";
                    t3.Threads[id] = new() { Id = id, Project = project, Title = (string)args["title"]!, Status = "running", Created = DateTimeOffset.UtcNow,
                        Updated = DateTimeOffset.UtcNow, Runs = [($"run-{id}-1", "running", null)] };
                    t3.Threads[id].IsolatedCheckout = (string?)args["workspaceStrategy"]?["type"]=="worktree";
                    // A worktree's own branch; a shared checkout's is the project's.
                    t3.Threads[id].Branch = t3.Threads[id].IsolatedCheckout ? $"t3/{id}" : "main";
                    t3.Threads[id].Items.Add(new($"msg-{id}-0", $"run-{id}-1", (string)args["message"]!, DateTimeOffset.UtcNow));
                    // The mode asked for (one above the level was refused before), or none or inherit: the sign-in's level.
                    t3.Threads[id].RuntimeMode = (string?)args["runtimeMode"] is { } asked && asked != "inherit" ? asked : ceiling;
                    if ((string?)args["modelSelection"]?["model"] is { } launchedModel) t3.Threads[id].Model = launchedModel;
                    if ((string?)args["modelSelection"]?["instanceId"] is { } launchedProvider) t3.Threads[id].Provider = launchedProvider;
                    t3.RunTargets[$"run-{id}-1"] = (t3.Threads[id].Provider, t3.Threads[id].Model);
                    t3.RunAsked[$"run-{id}-1"] = DateTimeOffset.UtcNow;
                    answer = new JsonObject { ["threadId"] = id, ["projectId"] = project, ["runId"] = $"run-{id}-1" };
                    break;
                }
                default: return Fail("invalid_request");
            }
            t3.Applied.Add((name, key));
            t3.replies[key] = (JsonObject)answer.DeepClone();
            return Ok(answer);
        }

        // T3 v0.1.13's checks of a launch's modelSelection.options (apps/server/src/mcp/toolkits/project/handlers.ts, the
        // launch's validateSelection): refuseAgentModePick (delegatedTaskModes.ts) for a caller below full access, then, for
        // an instance T3 lists, validateModelOptions (OrchestratorMcpService.ts: withLegacyUltracodeEffort, then
        // invalidOptionSelections), each refusal in T3's own code and words; null when T3 takes the selection. caller: the
        // sign-in's limit (clientModeCeiling). Not modelled: requireAdvertisedModel's model_unavailable for a model the
        // instance does not list, and t3_thread_configure's own refuseAgentModePick (Rhythm sends it effort options only).
        JsonObject? LaunchOptions(JsonObject selection, string caller)
        {
            static JsonObject Refuse(string code, string message) => new() { ["isError"] = true, ["content"] = new JsonArray(new JsonObject { ["type"] = "text",
                ["text"] = new JsonObject { ["code"] = code, ["message"] = message }.ToJsonString() }) };
            var instance = t3.Instances.FirstOrDefault(i => i.Id == (string?)selection["instanceId"]);
            var model = (string?)selection["model"] ?? "";
            var picked = (selection["options"] as JsonArray ?? []).OfType<JsonObject>().ToArray();
            // Every option the provider advertises, across its models; the synthetic mode id always counts as a mode.
            JsonObject[] all = instance is null ? [] : [.. instance.Models.Concat(instance.Hidden).SelectMany(m => t3.DescriptorsOf(instance, m) ?? []).OfType<JsonObject>()];
            if (caller != "full-access" && picked.FirstOrDefault(p => (string?)p["id"] == "_t3/session-mode"
                || all.Any(d => (string?)d["id"] == (string?)p["id"] && (string?)d["role"] == "mode")) is { } mode)
                return Refuse(ModeRefused,
                    $"Option {(string?)mode["id"]} sets the agent's own mode, which T3 cannot hold to {caller}. Only a full-access caller may set it; leave it out.");
            if (instance is null) return null;
            JsonObject[]? descriptors = instance.Models.Concat(instance.Hidden).Contains(model) && t3.DescriptorsOf(instance, model) is { } listed ? [.. listed.OfType<JsonObject>()] : null;
            // withLegacyUltracodeEffort: effort ultracode on a model with a boolean ultracode option runs at xhigh with it on.
            static bool Ultra(JsonObject p) => p["value"] is JsonValue v && v.TryGetValue<string>(out var word) && word == "ultracode";
            if (picked.FirstOrDefault(p => (string?)p["id"] == "effort") is { } first && Ultra(first)
                && descriptors?.Any(d => (string?)d["id"] == "ultracode" && (string?)d["type"] == "boolean") == true)
            {
                var before = picked;
                picked = [.. before.Select(p => (string?)p["id"] == "effort" && Ultra(p) ? new JsonObject { ["id"] = "effort", ["value"] = "xhigh" } : p)];
                if (!before.Any(p => (string?)p["id"] == "ultracode")) picked = [.. picked, new JsonObject { ["id"] = "ultracode", ["value"] = true }];
            }
            var problems = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in picked)
            {
                var id = (string?)p["id"] ?? "";
                if (!seen.Add(id)) { problems.Add($"Option {id} was specified more than once."); continue; }
                if (descriptors is null) continue;
                var d = descriptors.FirstOrDefault(x => (string?)x["id"] == id);
                if (d is null)
                {
                    problems.Add($"Unknown option {id}; supported options: {(descriptors.Length == 0 ? "none" : string.Join(", ", descriptors.Select(x => (string?)x["id"])))}.");
                    continue;
                }
                var value = p["value"] as JsonValue;
                if ((string?)d["type"] == "boolean" && value?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                {
                    problems.Add($"Option {id} expects a boolean value.");
                    continue;
                }
                if ((string?)d["type"] == "select" && !(value is not null && value.TryGetValue<string>(out var chosen) && d["options"]!.AsArray().Any(o => (string?)o!["id"] == chosen)))
                    problems.Add($"Option {id} must be one of: {string.Join(", ", d["options"]!.AsArray().Select(o => (string?)o!["id"]))}.");
            }
            return problems.Count == 0 ? null : Refuse("invalid_request", $"Model {model} on provider {instance.Id} rejected options: {string.Join(" ", problems)}");
        }

        static bool Snoozed(Thread t) => t.SnoozedUntil is { } until && until > DateTimeOffset.UtcNow;

        // Background work still open on the thread, as T3 reports it.
        static JsonArray Background(Thread t) =>
            new([.. Enumerable.Range(0, t.BackgroundTasks).Select(i =>
            {
                var task = new JsonObject { ["taskId"] = $"task-{i}", ["kind"] = t.BackgroundKind };
                if (t.BackgroundDescription is { } d) task["description"] = d;
                return (JsonNode)task;
            })]);

        static HttpResponseMessage Json(JsonNode body, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
    }
}
