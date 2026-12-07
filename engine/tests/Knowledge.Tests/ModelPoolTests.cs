using System.Text.Json;
using System.Text.Json.Nodes;
using Knowledge.Cli;
using Knowledge.Connectors;
using Npgsql;

namespace Knowledge.Tests;

// The model pool's pure rules (docs/dev/model-pool.md): a pool's shape and its check against what T3 offers, families,
// the order a role's work tries the pool in under its pin, what a pick skips, the pool built when none is saved, a
// guessed reset, the hand-off tool by its own name, and the times a person reads. Every instance, driver and model is made
// up: instances acct-a, acct-b, acct-c; drivers drivera and driverb; models model-one, model-two, model-three.
public sealed class ModelPoolTests
{
    static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-26T12:00:00Z");

    // T3's answer as orchestrator_capabilities gives it (OrchestratorMcpCapabilitiesResult).
    static ModelOffer Offer(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return ModelOffer.From(doc.RootElement);
    }

    static ModelOffer Listed(bool bUsable = true, bool childTasks = true) => Offer($$"""
        {"providers":[
          {"providerInstanceId":"acct-a","driverKind":"drivera","displayName":"DEMO A","canRunChildTask":true,"constraints":[],
           "models":[{"id":"model-one","label":"Model One","options":[{"id":"effort","values":["low","high","max"],"default":"high"}]},{"id":"model-three"}]},
          {"providerInstanceId":"acct-b","driverKind":"driverb","displayName":null,"canRunChildTask":{{(childTasks ? "true" : "false")}},
           "constraints":{{(bUsable ? "[]" : "[\"Provider instance is disabled.\"]")}},
           "models":[{"id":"model-two","options":[{"id":"reasoningEffort","values":["low","high"],"default":"low"}]}]},
          {"providerInstanceId":"acct-c","driverKind":"drivera","canRunChildTask":true,"constraints":[],
           "models":[{"id":"model-one","options":[{"id":"effort","values":["low","high","max"]}]}]}]}
        """);

    static Pool Pool(string? orchestrator = "lite") => new(
    [
        new("alpha", "acct-a", "drivera", "model-one", "high"),
        new("beta", "acct-b", "driverb", "model-two", "high"),
        new("spare", "acct-c", "drivera", "model-one", "high", Reserve: true),
        new("lite", "acct-a", "drivera", "model-three", PinOnly: true),
    ], orchestrator, [], false, "2026-11-26T00:00:00Z");

    static string[] Names(IReadOnlyList<PoolTarget> order) => [.. order.Select(t => t.Name)];
    static ModelLimit Out(string instance, string model, double hours = 1) => new(instance, model, null, Now.AddHours(hours), "notice", 0, "observed");

    [Fact] public void A_pool_is_checked_for_its_shape_and_against_what_T3_offers()
    {
        var (targets, reserve, orchestrator) = ModelPool.Parse("""
            {"targets":[{"name":"alpha","instance":"acct-a","model":"model-one","effort":"high"},
              {"name":"spare","instance":"acct-c","model":"model-one","reserve":true},
              {"name":"gone","instance":"acct-x","model":"model-one"}],"orchestrator":"alpha@max"}
            """);
        Assert.Equal((3, 0, "alpha@max"), (targets.Count, reserve.Count, orchestrator));
        Assert.All(targets, t => Assert.Null(t.Driver));
        // Refused: two targets of one name, no target that is neither the reserve nor pin-only, an unknown field, a bad name.
        Assert.Contains("Two targets are named alpha", Assert.Throws<FormatException>(() => ModelPool.Parse("""
            {"targets":[{"name":"alpha","instance":"acct-a","model":"model-one"},{"name":"alpha","instance":"acct-b","model":"model-two"}]}
            """)).Message);
        Assert.Contains("neither the reserve nor used only by a pin", Assert.Throws<FormatException>(() => ModelPool.Parse("""
            {"targets":[{"name":"spare","instance":"acct-c","model":"model-one","reserve":true},{"name":"lite","instance":"acct-a","model":"model-three","pinOnly":true}]}
            """)).Message);
        Assert.Throws<FormatException>(() => ModelPool.Parse("""{"targets":[{"name":"alpha","instance":"acct-a","model":"model-one","driver2":"x"}]}"""));
        Assert.Throws<FormatException>(() => ModelPool.Parse("""{"targets":[{"name":"Alpha","instance":"acct-a","model":"model-one"}]}"""));
        Assert.Throws<FormatException>(() => ModelPool.Parse("""{"targets":[],"orchestrator":"alpha"}"""));

        // Checked against T3: the driver filled from its listing; an unlisted instance or a disabled one is kept with a warning.
        var (checkedTargets, warnings) = ModelPool.Check(targets, orchestrator, Listed(bUsable: false));
        Assert.Equal(["drivera", "drivera", "-"], checkedTargets.Select(t => t.Driver ?? "-").ToArray());
        Assert.Contains(warnings, w => w.StartsWith("gone: T3 does not list the instance acct-x", StringComparison.Ordinal));
        var (_, disabled) = ModelPool.Check([new("beta", "acct-b", null, "model-two")], null, Listed(bUsable: false));
        Assert.Contains(disabled, w => w.Contains("unusable now", StringComparison.Ordinal));
        // An effort the model's effort option does not offer is refused; an orchestrator pin naming nothing too.
        Assert.Contains("offers effort low, high, max, not xhigh", Assert.Throws<FormatException>(() =>
            ModelPool.Check([new("alpha", "acct-a", null, "model-one", "xhigh")], null, Listed())).Message);
        Assert.Contains("names no target or family", Assert.Throws<FormatException>(() =>
            ModelPool.Check([new("alpha", "acct-a", null, "model-one")], "nothing", Listed())).Message);
        // A family name is a pin too.
        Assert.Single(ModelPool.Check([new("alpha", "acct-a", null, "model-one")], "drivera", Listed()).Targets);
        // T3 not asked: kept as given, with a warning.
        Assert.Contains("nothing was checked", ModelPool.Check(targets, null, ModelOffer.Unknown).Warnings[0]);
    }

    [Fact] public void A_family_is_the_drivers_leading_word_and_a_target_name_wins_over_it()
    {
        Assert.Equal("drivera", ModelPool.Family("drivera"));
        Assert.Equal("drivera", ModelPool.Family("driveraX"));
        Assert.Equal("foo", ModelPool.Family("fooAgent"));
        Assert.Equal("agent", ModelPool.Family("Agent"));
        Assert.Null(ModelPool.Family(null));
        // A target named like a family is the target.
        var pool = Pool() with { Targets = [.. Pool().Targets, new("drivera", "acct-c", "drivera", "model-one")] };
        Assert.Equal("drivera", ModelPool.Resolve(pool.Targets, "drivera")!.Value.Target!.Name);
        Assert.Equal("driverb", ModelPool.Resolve(pool.Targets, "driverb")!.Value.Family);
        Assert.Null(ModelPool.Resolve(pool.Targets, "driverc"));
    }

    [Fact] public void The_order_follows_the_pin_and_the_reserve_comes_last_for_every_role()
    {
        var pool = Pool();
        Assert.Equal(["alpha", "beta", "spare"], Names(ModelPool.Order(pool, null).Order));
        Assert.Equal(["beta", "alpha", "spare"], Names(ModelPool.Order(pool, Pin.Parse("model:beta")).Order));
        Assert.Equal(["lite", "alpha", "beta", "spare"], Names(ModelPool.Order(pool, Pin.Parse("lite", bare: true)).Order));
        Assert.Equal(["beta", "alpha", "spare"], Names(ModelPool.Order(pool, Pin.Parse("model:driverb")).Order));
        Assert.Equal(["alpha", "beta", "spare"], Names(ModelPool.Order(pool, Pin.Parse("model:drivera")).Order));
        Assert.Equal(["beta"], Names(ModelPool.Order(pool, Pin.Parse("model-require:beta")).Order));
        // A require pin on a family reaches the family's reserve only after its base (the pin-only target is never reached).
        Assert.Equal(["alpha", "spare"], Names(ModelPool.Order(pool, Pin.Parse("model-require:drivera")).Order));
        // An unknown name: a prefer pin is set aside with a note, a require pin waits.
        var unknown = ModelPool.Order(pool, Pin.Parse("model:nothing"));
        Assert.Equal(["alpha", "beta", "spare"], Names(unknown.Order));
        Assert.Equal("pin nothing names no target or family", unknown.Note);
        Assert.Empty(ModelPool.Order(pool, Pin.Parse("model-require:nothing")).Order);
        // The pin's effort is the pinned target's or family's; a fallback keeps its own, so it is not skipped for lacking it.
        Assert.Equal(["low", "high", "high"], ModelPool.Order(pool, Pin.Parse("model:beta@low")).Order.Select(t => t.Effort ?? "-").ToArray());
        Assert.Equal(["max", "high", "max"], ModelPool.Order(pool, Pin.Parse("model:drivera@max")).Order.Select(t => t.Effort ?? "-").ToArray());
        Assert.All(ModelPool.Order(pool, Pin.Parse("model-require:drivera@low")).Order, t => Assert.Equal("low", t.Effort));
        // The pick is the first usable; the reserve only when everything before it is out, for every role.
        foreach (var role in ModelPool.Roles)
        {
            Assert.Equal(("alpha", 0, "first"), Pick(pool, [], role));
            Assert.Equal("beta", Pick(pool, [Out("acct-a", "model-one")], role).Name);
            Assert.Equal(("spare", 2), (Pick(pool, [Out("acct-a", "model-one"), Out("acct-b", "model-two")], role).Name, Pick(pool, [Out("acct-a", "model-one"), Out("acct-b", "model-two")], role).Rank));
        }
        static (string? Name, int Rank, string Reason) Pick(Pool pool, IReadOnlyList<ModelLimit> limits, string role)
        {
            var p = ModelPool.Pick(pool, Listed(), limits, role, null, Now);
            return (p.Target?.Name, p.Rank, p.Reason);
        }
    }

    [Fact] public void A_pick_skips_what_T3_does_not_offer_a_limit_and_the_target_left_and_waits_for_the_first_back()
    {
        var pool = Pool();
        // Not listed, constrained, unable to run a worker, a model not listed, an effort not offered, a limit, excluded.
        Assert.Equal(("alpha", 1), ModelPool.Pick(pool with { Targets = [new("gone", "acct-x", null, "model-one"), .. pool.Targets] }, Listed(), [], "lead", null, Now) is var g
            ? (g.Target?.Name, g.Rank) : default);
        Assert.Equal("spare", ModelPool.Pick(pool, Listed(bUsable: false), [Out("acct-a", "model-one")], "lead", null, Now).Target?.Name);
        Assert.Equal("spare", ModelPool.Pick(pool, Listed(childTasks: false), [Out("acct-a", "model-one")], "worker", null, Now).Target?.Name);
        Assert.Equal("beta", ModelPool.Pick(pool, Listed(childTasks: false), [Out("acct-a", "model-one")], "lead", null, Now).Target?.Name);
        Assert.Equal("alpha", ModelPool.Pick(pool with { Targets = [new("hidden", "acct-a", "drivera", "model-nine"), .. pool.Targets] }, Listed(), [], "lead",
            Pin.Parse("model:hidden"), Now).Target?.Name);
        // A prefer pin's effort its target doesn't offer: the next target runs at its own effort (work never waits for one model
        // while another is free); a require pin's waits, and the reason says so.
        var xhigh = ModelPool.Pick(pool, Listed(), [], "lead", Pin.Parse("model:alpha@xhigh"), Now);
        Assert.Equal(("beta", "high"), (xhigh.Target?.Name, xhigh.Target?.Effort));
        Assert.Contains("model-one does not offer xhigh", xhigh.Reason);
        var required = ModelPool.Pick(pool, Listed(), [], "lead", Pin.Parse("model-require:alpha@xhigh"), Now);
        Assert.Equal((null, null), (required.Target, required.Until));
        Assert.Equal("beta", ModelPool.Pick(pool, Listed(), [], "lead", Pin.Parse("model:beta@low"), Now).Target?.Name);
        // An instance-wide limit ('*') stops every model of it.
        Assert.Equal("beta", ModelPool.Pick(pool, Listed(), [Out("acct-a", "*")], "lead", Pin.Parse("model:lite"), Now).Target?.Name);
        Assert.Equal("beta", ModelPool.Pick(pool, Listed(), [], "lead", null, Now, exclude: "alpha").Target?.Name);
        // Nothing usable: the wait's time is the earliest return among the limits that stood in the way.
        var all = ModelPool.Pick(pool, Listed(), [Out("acct-a", "model-one", 3), Out("acct-b", "model-two", 1), Out("acct-c", "model-one", 2)], "worker", null, Now);
        Assert.Equal((null, Now.AddHours(1), "every target it may use is out of usage"), (all.Target, all.Until, all.Reason));
        var requiredOut = ModelPool.Pick(pool, Listed(), [Out("acct-b", "model-two", 1)], "worker", Pin.Parse("model-require:beta"), Now);
        Assert.Equal((Now.AddHours(1), "requires beta, out of usage"), (requiredOut.Until, requiredOut.Reason));
        // An Unknown offer (no orchestrator_capabilities) runs anything not limited; a failed answer runs nothing.
        Assert.Equal("alpha", ModelPool.Pick(pool, ModelOffer.Unknown, [], "lead", null, Now).Target?.Name);
        var failed = ModelPool.Pick(pool, new(null, "T3 did not say which models it can run now"), [], "lead", null, Now);
        Assert.Equal((null, null), (failed.Target, failed.Until));
        // The pick carries the effort option T3 names, and the selection T3 takes.
        var picked = ModelPool.Pick(pool, Listed(), [Out("acct-a", "model-one")], "lead", null, Now).Target!;
        Assert.Equal("""{"instanceId":"acct-b","model":"model-two","options":[{"id":"reasoningEffort","value":"high"}]}""", picked.Selection().ToJsonString());
        Assert.Equal("""{"instanceId":"acct-a","model":"model-three","options":[]}""",
            ModelPool.Pick(pool, Listed(), [], "orchestrator", Pin.Parse("lite", bare: true), Now).Target!.Selection().ToJsonString());
    }

    [Fact] public void Save_and_pick_check_the_named_options_own_choices_on_its_model()
    {
        var offer = Offer("""
            {"providers":[{"providerInstanceId":"acct-a","models":[{"id":"model-one","options":[
            {"id":"effort","values":["low"]},{"id":"depth","values":["high"]},{"id":"fast","values":[false,true]},{"id":"empty","values":[]}]}]}]}
            """);
        offer = Offer(offer.Json().ToJsonString()); // The CLI sees the kept listing.
        var first = Pool().Targets[0] with { Option = "depth" };
        Assert.Single(ModelPool.Check([first], null, offer).Targets);
        var pool = Pool() with { Targets = [first] };
        Assert.Equal("depth", (string?)ModelPool.Pick(pool, offer, [], "lead", null, Now).Target!.Selection()["options"]![0]!["id"]);
        foreach (var option in new[] { "missing", "fast", "empty", "effort" })
        {
            var wrong = first with { Option = option };
            Assert.Throws<FormatException>(() => ModelPool.Check([wrong], null, offer));
            Assert.Null(ModelPool.Pick(pool with { Targets = [wrong] }, offer, [], "worker", null, Now).Target);
        }
        Assert.Empty(ModelPool.Pick(pool, ModelOffer.Unknown, [], "lead", null, Now).Target!.Selection()["options"]!.AsArray());
    }

    [Fact] public async Task Fake_launch_options_match_T3_0_1_13_codes_and_messages()
    {
        var t3 = new FakeT3();
        var descriptors = t3.DescriptorsOf(t3.Instances[0], "model-one")!;
        descriptors.Add(new JsonObject { ["id"] = "ultracode", ["type"] = "boolean" });
        t3.Descriptors[("acct-a", "model-one")] = descriptors;
        var signIn = new T3SignIn(t3.Handler);
        var endpoint = T3Client.Endpoint(FakeT3.Origin);
        var (pending, url) = await signIn.Start(endpoint, "household", "DEMO T3", null, null, default);
        var grant = (await signIn.Finish(pending.Id, t3.Approve(url), default)).Grant;
        var client = new T3Client(t3.Handler);
        var session = await client.Open(endpoint, grant.Token, default);
        Task<JsonElement> Launch(string options, string key) => client.Call(session, "t3_thread_launch", new JsonObject
        {
            ["projectId"] = FakeT3.MappedProject, ["title"] = "DEMO garden", ["message"] = "DEMO garden", ["clientRequestId"] = key,
            ["modelSelection"] = new JsonObject { ["instanceId"] = "acct-a", ["model"] = "model-one", ["options"] = JsonNode.Parse(options) }
        }, default);
        var refused = await Assert.ThrowsAsync<RuntimeCallFailed>(() => Launch("""
            [{"id":"unknown","value":"high"},{"id":"effort","value":"wrong"},{"id":"effort","value":"low"},{"id":"ultracode","value":"yes"}]
            """, "wrong"));
        Assert.Equal("invalid_request", refused.Code);
        Assert.Equal("Model model-one on provider acct-a rejected options: Unknown option unknown; supported options: effort, ultracode. " +
            "Option effort must be one of: low, medium, high, xhigh, max. Option effort was specified more than once. Option ultracode expects a boolean value.", refused.Said);
        Assert.True(T3Runtime.OptionWords(refused.Code, refused.Said));
        Assert.False(T3Runtime.OptionWords("invalid_request", "Other launch settings were refused."));
        const string legacy = """[{"id":"effort","value":"ultracode"}]""";
        var accepted = await Launch(legacy, "accepted");
        t3.Descriptors[("acct-a", "model-one")] = [];
        Assert.Equal(accepted.ToString(), (await Launch(legacy, "accepted")).ToString());
        Assert.Contains("supported options: none", (await Assert.ThrowsAsync<RuntimeCallFailed>(() => Launch(legacy, "empty"))).Said);
        t3.Descriptors[("acct-a", "model-one")] = null;
        await Launch(legacy, "no-descriptors");
        var repeated = await Assert.ThrowsAsync<RuntimeCallFailed>(() => Launch("""[{"id":"flag","value":true},{"id":"flag","value":false}]""", "duplicate"));
        Assert.EndsWith("Option flag was specified more than once.", repeated.Said);
    }

    [Fact] public void With_no_pool_saved_one_target_per_usable_instance_is_built_the_reserve_last()
    {
        var offer = Offer("""
            {"providers":[{"providerInstanceId":"Acct_A.main","driverKind":"drivera","models":[{"id":"model-one"},{"id":"model-three"}],"canRunChildTask":true,"constraints":[]},
              {"providerInstanceId":"acct-b","driverKind":"driverb","models":[{"id":"model-two"}],"canRunChildTask":true,"constraints":["Provider instance is disabled."]},
              {"providerInstanceId":"acct-a-main","driverKind":"drivera","models":[{"id":"model-one"}],"canRunChildTask":true,"constraints":[]},
              {"providerInstanceId":"9acct","driverKind":"drivera","models":[],"canRunChildTask":true,"constraints":[]},
              {"providerInstanceId":"acct-c","driverKind":"drivera","models":[{"id":"model-one"}],"canRunChildTask":true,"constraints":[]}]}
            """);
        var built = ModelPool.Auto(offer, ["acct-a-main"]);
        Assert.Equal(["acct-a-main", "acct-a-main-2", "acct-c"], built.Select(t => t.Name).ToArray());
        Assert.Equal(("Acct_A.main", "model-one", null, false), (built[0].Instance, built[0].Model, built[0].Effort, built[0].Reserve));
        Assert.True(built[1].Reserve);
        var pool = ModelPool.Resolve(new JsonObject { ["reserveInstances"] = new JsonArray("acct-a-main") }, offer);
        Assert.True(pool.Auto);
        Assert.Equal(["acct-a-main", "acct-c", "acct-a-main-2"], Names(ModelPool.Order(pool, null).Order));
        // A saved pool is the one in force; an auto pool written back is rebuilt from T3's listing, else kept as written.
        Assert.False(ModelPool.Resolve(new JsonObject { ["targets"] = new JsonArray(new PoolTarget("alpha", "acct-a", "drivera", "model-one").Json()) }, offer).Auto);
        var written = new JsonObject { ["targets"] = new JsonArray(new PoolTarget("old", "acct-z", "drivera", "model-one").Json(auto: true)) };
        Assert.Equal("acct-a-main", ModelPool.Resolve(written, offer).Targets[0].Name);
        Assert.Equal("old", ModelPool.Resolve(written, new(null, "failed")).Targets[0].Name);
    }

    [Fact] public void Pins_read_as_tags_bundles_agree_and_a_thread_satisfies_a_require_pin_by_name_or_family()
    {
        Assert.Equal(new Pin("alpha", "high", false), Pin.Parse("model:alpha@high"));
        Assert.Equal(new Pin("driverb", null, true), Pin.Parse("model-require:driverb"));
        Assert.Null(Pin.Parse("alpha"));
        Assert.Equal(new Pin("alpha", null, false), Pin.Parse("alpha", bare: true));
        Assert.Null(Pin.Parse("model:Alpha"));
        Assert.Null(Pin.Of(["DEMO", "model:alpha", "model:beta"]));
        Assert.Equal("model:alpha", Pin.Of(["DEMO", "model:alpha"])!.Text);
        Assert.Equal("model-require:beta", ModelPool.Bundle([Pin.Parse("model:alpha"), Pin.Parse("model-require:beta"), null])!.Text);
        Assert.Equal("model:alpha", ModelPool.Bundle([Pin.Parse("model:alpha"), Pin.Parse("model:alpha")])!.Text);
        Assert.Null(ModelPool.Bundle([Pin.Parse("model:alpha"), Pin.Parse("model:beta")]));
        Assert.Contains("separate workers", Assert.Throws<ConnectorRefused>(() => ModelPool.Bundle([Pin.Parse("model-require:alpha"), Pin.Parse("model-require:beta")])).Message);
        var pool = Pool();
        Assert.True(ModelPool.Satisfies(pool, Pin.Parse("model-require:alpha"), "acct-a", "model-one"));
        Assert.False(ModelPool.Satisfies(pool, Pin.Parse("model-require:alpha"), "acct-c", "model-one"));
        Assert.True(ModelPool.Satisfies(pool, Pin.Parse("model-require:drivera"), "acct-c", "model-one"));
        Assert.False(ModelPool.Satisfies(pool, Pin.Parse("model-require:driverb"), "acct-c", "model-one"));
        Assert.True(ModelPool.Satisfies(pool, Pin.Parse("model:driverb"), "acct-c", "model-one"));
    }

    [Fact] public void A_guess_doubles_within_a_day_up_to_four_hours_and_a_person_reads_the_install_zone()
    {
        Assert.Equal((Now.AddMinutes(15), 1), ModelPool.Guess(null, Now));
        var previous = new ModelLimit("acct-a", "model-one", null, Now, "guess", 3, "observed", ObservedAt: Now.AddHours(-1));
        Assert.Equal((Now.AddHours(2), 4), ModelPool.Guess(previous, Now));
        Assert.Equal(Now.AddHours(4), ModelPool.Guess(previous with { Guesses = 9 }, Now).Until);
        Assert.Equal(Now.AddMinutes(15), ModelPool.Guess(previous with { ObservedAt = Now.AddDays(-2) }, Now).Until);
        Assert.Equal(Now.AddMinutes(15), ModelPool.Guess(previous with { UntilFrom = "notice" }, Now).Until);
        Assert.Equal("13:30 UTC", ModelPool.Clock(Now.AddMinutes(90), TimeZoneInfo.Utc, Now));
        Assert.Equal("2026-11-27 13:30 UTC", ModelPool.Clock(Now.AddHours(25.5), TimeZoneInfo.Utc, Now));
        var zone = TimeZoneInfo.CreateCustomTimeZone("Demo/Zone", TimeSpan.FromHours(2), "Demo/Zone", "Demo/Zone");
        Assert.Equal("15:30 Demo/Zone", ModelPool.Clock(Now.AddMinutes(90), zone, Now));
    }

    [Fact] public void The_hand_off_tool_is_known_by_its_own_name_whatever_the_server_is_called()
    {
        Assert.True(T3Runtime.IsHandoffTool("dispatch_handoff"));
        Assert.True(T3Runtime.IsHandoffTool("mcp__x__dispatch_handoff"));
        Assert.True(T3Runtime.IsHandoffTool("app.x.dispatch_handoff"));
        Assert.False(T3Runtime.IsHandoffTool("dispatch_handoff_v2"));
        Assert.False(T3Runtime.IsHandoffTool("xdispatch_handoff"));
        Assert.False(T3Runtime.IsHandoffTool("mcp__x__dispatch_handoffs"));
        // The old name is no longer the tool's: a call to it is refused by the call filter (DispatchTests).
        Assert.False(T3Runtime.IsHandoffTool("pickup_handoff"));
    }

    [Fact] public void The_continuation_names_no_ticket_and_says_where_to_carry_on()
    {
        var worker = Dispatcher.Continuation("worker", "alpha", "beta", false, "t3/demo-lane");
        Assert.StartsWith("Rhythm: your last turn stopped on a usage limit on alpha. This thread now runs on beta.", worker);
        Assert.Contains("on branch t3/demo-lane", worker);
        Assert.Contains("Never start a replacement", worker);
        Assert.Contains("in the same checkout", Dispatcher.Continuation("worker", "alpha", "beta", false, null));
        Assert.EndsWith("Continue leading the same tickets; recheck your queue before acting.", Dispatcher.Continuation("lead", "alpha", "beta", false, null));
        Assert.Equal("Rhythm: usage is back on alpha. Continue where you left off.", Dispatcher.Continuation("orchestrator", "alpha", "alpha", true, null));
    }

    static ModelMove Move(string why, string state, DateTimeOffset created, DateTimeOffset updated, DateTimeOffset? returned = null) => new(Guid.NewGuid(),
        Guid.Empty, "thread-one", "lead", why, "acct-a", "model-one", "alpha", "acct-b", "model-two", "high", "beta", why == "limit" ? "run-one" : null, state, 0,
        created, null, null, null, null, $"{why}:{created:O}", returned, created, updated);

    [Fact] public void A_returned_move_counts_from_when_it_was_made()
    {
        // The stop that took the thread away at noon was touched again at its return, an hour later.
        var away = Move("limit", ModelMove.Done, Now, Now.AddHours(1), returned: Now.AddHours(1));
        var back = Move("back", ModelMove.Done, Now.AddMinutes(59), Now.AddHours(1));
        Assert.Equal(Now, away.SetAt);
        Assert.Equal(Now.AddHours(1), back.SetAt);
        Assert.Same(back, new[] { away, back }.MaxBy(m => m.SetAt));
        Assert.Equal(Now.AddMinutes(5), Move("limit", ModelMove.Done, Now, Now.AddMinutes(5)).SetAt);
    }

    [Fact] public void A_choice_by_hand_holds_until_the_next_stop_and_an_ignored_one_never_counts()
    {
        var stop = Move("limit", ModelMove.Done, Now, Now);
        Assert.False(Dispatcher.ChosenByHand([stop]));
        Assert.True(Dispatcher.ChosenByHand([stop, Move("outside", ModelMove.Done, Now.AddMinutes(1), Now.AddMinutes(1))]));
        Assert.True(Dispatcher.ChosenByHand([stop, Move("owner", ModelMove.Waiting, Now.AddMinutes(1), Now.AddMinutes(1))]));
        Assert.False(Dispatcher.ChosenByHand([Move("outside", ModelMove.Done, Now.AddMinutes(-1), Now.AddMinutes(-1)), stop]));
        Assert.False(Dispatcher.ChosenByHand([stop, Move("outside", ModelMove.Ignored, Now.AddMinutes(1), Now.AddMinutes(1))]));
    }
}

// The model pool against a database and the T3 stand-in: limits, moves, the reserve, moving back, the orchestrator's pin,
// hand switches, the pin guard, the claim check, the operator's commands, the conversion of the old routing and the
// upgrade of an install at migration 104.
public sealed partial class DispatchTests
{
    const string OwnerPool = """
        {"targets":[{"name":"alpha","instance":"acct-a","model":"model-one","effort":"high"},
          {"name":"beta","instance":"acct-b","model":"model-two","effort":"high"},
          {"name":"spare","instance":"acct-c","model":"model-one","effort":"high","reserve":true},
          {"name":"lite","instance":"acct-a","model":"model-three","pinOnly":true}],
         "orchestrator":"lite"}
        """;

    async Task<Guid> Conn() => (Guid)(await MemoryRows.Scalar(fixture.Source, "SELECT connection_id FROM dispatch_settings ORDER BY connection_id LIMIT 1"))!;
    async Task<(Pool Pool, ModelOffer Offer, DateTimeOffset? At)> Kept() => await new ModelStore(fixture.Source).KeptPool(await Conn(), default);

    // A dispatching install with the pool above saved through the operator's command, checked against what T3 lists.
    async Task<(Connection C, Guid Board)> Pooled(Stack s, FakeT3 t3, string pool = OwnerPool, string mode = DispatchSettings.On,
        bool alignOrchestrator = true)
    {
        if (alignOrchestrator && pool == OwnerPool) t3.Threads[FakeT3.Manual].Model = "model-three";
        var (c, board) = await Dispatching(s, t3, mode: mode, defaultAccounts:false);
        await s.Runtime.ObserveAll(default);
        var (code, text) = await Command(pool, "pool", "set");
        Assert.True(code == 0, text);
        return (c, board);
    }

    // The worker target a ticket's arrival names: the pool's first its pin allows that has usage.
    async Task<PickedTarget> WorkerTarget(Stack s, Guid item)
    {
        var c = (await s.Host.Store.Connection(await Conn(), default))!;
        var models = new ModelStore(fixture.Source);
        var (pool, offer) = await models.Pool(s.Runtime, c, default, write: false);
        var tags = (await new MemoryStore(fixture.Source).Get(s.House, item, default))!.Tags;
        return ModelPool.Pick(pool, offer, await models.Limits(c.Id, default), "worker", Pin.Of(tags), DateTimeOffset.UtcNow).Target!;
    }

    // An approved ticket handed to its lead, whose worker (a child it delegated, on the target the arrival named and a
    // branch of its own) claims it: Active, in that branch's lane, followed from the lane.
    async Task<(Guid Item, Guid Grant, string Lead, string Worker)> Working(Stack s, FakeT3 t3, Guid board, string words, string? launchTarget = null)
    {
        var item = await Work(s, words);
        var grant = await Receipt(s, board, $"dispatch/1 {Demo} +{item}");
        await Appoint(s, Demo);
        await s.Dispatch.Tick(default);
        var lead = (await LeadThread(item))!;
        var connection = (await s.Host.Store.Connection(await Conn(), default))!;
        var approval = (await s.Store.ApprovalsOf([item], default))[item];
        var target = (await s.Dispatch.Lines(connection, [approval], null, default)).Single().Target!;
        if (launchTarget is not null)
        {
            var pool = (await Kept()).Pool;
            var fallback = pool.Targets.Single(t => t.Name == launchTarget);
            target = target with { Name = fallback.Name, Instance = fallback.Instance, Model = fallback.Model };
        }
        var branch = $"t3/demo-{item:N}"[..20];
        var worker = Delegate(t3, lead, branch, target.Instance, target.Model);
        await s.Runtime.ObserveAll(default);
        await Claim(s, item, grant, target: target.Name, branch: branch);
        await s.Dispatch.Tick(default);
        return (item, grant, lead, worker);
    }

    async Task<IReadOnlyList<ModelMove>> MovesOf(string thread) => await new ModelStore(fixture.Source).Moves(null, false, 50, default, thread);
    async Task<IReadOnlyList<ModelLimit>> LiveLimits(Guid connection) => await new ModelStore(fixture.Source).Limits(connection, default);


    // ---- limits ----

    [PostgresFact] public async Task A_limit_keeps_the_later_reset_the_owners_is_exact_and_one_window_on_two_models_is_the_instances()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3, mode: DispatchSettings.Paused);
        var models = new ModelStore(fixture.Source);
        var soon = DateTimeOffset.UtcNow.AddHours(1);
        await models.Limit(c.Id, "acct-a", "model-one", "five_hour", soon.AddHours(1), "notice", 0, "thread-x", "run-x", "observed", null, default);
        Assert.Equal(soon.AddHours(1), await models.Limit(c.Id, "acct-a", "model-one", null, soon, "words", 0, null, null, "observed", null, default), TimeSpan.FromSeconds(1));
        var row = (await LiveLimits(c.Id)).Single();
        Assert.Equal(("five_hour", "words"), (row.Window, row.UntilFrom));
        // The owner's time is exact, earlier or not.
        Assert.Equal(soon, await models.Limit(c.Id, "acct-a", "model-one", null, soon, "owner", 0, null, null, "owner", s.App, default), TimeSpan.FromSeconds(1));
        // Another model of the same instance stops on the same window with a reset within two minutes: the whole instance.
        await models.Limit(c.Id, "acct-a", "model-one", "seven_day", soon.AddHours(5), "notice", 0, null, null, "observed", null, default);
        await models.Limit(c.Id, "acct-a", "model-three", "seven_day", soon.AddHours(5).AddMinutes(1), "notice", 0, null, null, "observed", null, default);
        Assert.Equal(soon.AddHours(5).AddMinutes(1), (await LiveLimits(c.Id)).Single(l => l.Model == "*").Until, TimeSpan.FromSeconds(1));
        // Ended by the owner: the model's own and the whole instance's.
        Assert.Equal(2, await models.ClearLimit(c.Id, "acct-a", ["model-one", "*"], s.App, default));
        Assert.Equal(["model-three"], (await LiveLimits(c.Id)).Select(l => l.Model).ToArray());
        // Written only through its functions: a direct write by the engine's login is refused, as for the memory tables.
        Assert.Contains("model_limits", (await MemoryRows.CheckedTables(fixture.Source)).ToArray());
        Assert.Contains("model_moves", (await MemoryRows.CheckedTables(fixture.Source)).ToArray());
    }

    // T3's recorded shapes: Claude's notice names the window and the reset in its item id; a failed run's error item titled
    // "Usage limit reached" takes its reset from the thread's snooze; words with a time or a countdown; a context-length
    // error is no limit; a run with no terminal item yet is read again.
    [PostgresFact] public async Task A_stop_is_read_from_T3s_notice_first_then_its_error_mark_the_snooze_and_the_words()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3, mode: DispatchSettings.Paused);
        var t = t3.Threads[FakeT3.TwinA];
        var reset = DateTimeOffset.UtcNow.AddHours(3);
        t3.UsageLimit(FakeT3.TwinA, "seven_day", DateTimeOffset.FromUnixTimeSeconds(reset.ToUnixTimeSeconds()));
        var run = t.Runs[^1].Id;
        Assert.Matches("%3A", t.Notices[^1].ItemId!);
        Assert.Equal(new T3Runtime.RunStop(true, "seven_day", DateTimeOffset.FromUnixTimeSeconds(reset.ToUnixTimeSeconds())),
            await s.Runtime.RunFailure(c, FakeT3.TwinA, run, default));
        // Two windows rejected in one run (one notice each): the latest reset is the run's, with its window, as T3's own
        // resume takes it, whichever notice comes first.
        var sooner = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds());
        t3.UsageLimit(FakeT3.TwinA, "five_hour", sooner);
        Assert.Equal(new T3Runtime.RunStop(true, "seven_day", DateTimeOffset.FromUnixTimeSeconds(reset.ToUnixTimeSeconds())),
            await s.Runtime.RunFailure(c, FakeT3.TwinA, run, default));
        t.Notices.Clear(); t.Errors.Clear();
        t3.UsageLimit(FakeT3.TwinA, "five_hour", sooner);
        // The error mark alone: limited, the window unknown, no time of its own; T3's snooze of the thread gives it (the
        // listing's snoozedUntil, null unless snoozed).
        t.Notices.Clear();
        Assert.Equal(new T3Runtime.RunStop(true), await s.Runtime.RunFailure(c, FakeT3.TwinA, run, default));
        await s.Runtime.ObserveAll(default);
        Assert.Null(s.Runtime.Snoozed(c.Id, FakeT3.TwinA));
        t.SnoozedUntil = DateTimeOffset.FromUnixTimeSeconds(reset.ToUnixTimeSeconds()); t.Updated = DateTimeOffset.UtcNow;
        await s.Runtime.ObserveAll(default);
        Assert.Equal(t.SnoozedUntil, s.Runtime.Snoozed(c.Id, FakeT3.TwinA));
        // With no error mark, words in a notice (an older T3): a time they name, or a countdown from the notice.
        t.Errors.Clear();
        t.Notices.Add((run, $"DEMO usage limit reached; it resets at {reset:yyyy-MM-ddTHH:mm:ssZ}.", DateTimeOffset.UtcNow, null));
        Assert.Equal(DateTimeOffset.Parse($"{reset:yyyy-MM-ddTHH:mm:ssZ}"), (await s.Runtime.RunFailure(c, FakeT3.TwinA, run, default)).WordsReset);
        t.Notices.Clear();
        var said = DateTimeOffset.UtcNow.AddMinutes(-30);
        t.Notices.Add((run, "DEMO usage limit reached. This turn is paused until the limit resets in 2h 15m.", said, null));
        Assert.Equal(said.AddHours(2).AddMinutes(15), (await s.Runtime.RunFailure(c, FakeT3.TwinA, run, default)).WordsReset!.Value, TimeSpan.FromSeconds(1));
        // T3's "Provider error" wins over usage words in a notice of the run (a tool server's "Too Many Requests", a quoted
        // message): no usage limit. A context-length error is none either.
        t.Notices.Add((run, "DEMO tool server answered 429 Too Many Requests", DateTimeOffset.UtcNow, null));
        t.Errors.Add((run, "Provider error", "DEMO the provider stopped the turn: usage limit reached."));
        Assert.Equal(new T3Runtime.RunStop(false), await s.Runtime.RunFailure(c, FakeT3.TwinA, run, default));
        t.Notices.Clear(); t.Errors.Clear();
        t.Errors.Add((run, "Provider error", "DEMO the context window is too long for this model."));
        Assert.Equal(new T3Runtime.RunStop(false), await s.Runtime.RunFailure(c, FakeT3.TwinA, run, default));
        t.Errors.Clear();
        Assert.Equal(new T3Runtime.RunStop(null), await s.Runtime.RunFailure(c, FakeT3.TwinA, run, default));
    }

    // ---- moves ----

    // The done-when: with the first target out of usage work carries on on the next, reaches the reserve only when both are
    // out, and comes back afterwards, the thread on the reserve first.
    [PostgresFact] public async Task A_stopped_worker_moves_to_the_next_target_reaches_the_reserve_last_and_returns()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (item, _, lead, worker) = await Working(s, t3, board, "mend the gate");
        Assert.Equal(("acct-a", "model-one"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));
        var launches = t3.Count("t3_thread_launch");

        // It stops on T3's own usage-limit notice: limited, moved to beta in place with one message, its lead told.
        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddHours(3));
        await s.Runtime.ObserveAll(default);
        var stopped = await s.Dispatch.Tick(default);
        Assert.True(stopped.Resumed == 1, string.Join(" | ", stopped.Notes ?? []) + " :: " + string.Join("; ", (await MovesOf(worker)).Select(m => $"{m.Why}/{m.State}/{m.Reason}")));
        var limit = (await LiveLimits(c.Id)).Single();
        Assert.Equal(("acct-a", "model-one", "five_hour", "notice"), (limit.Instance, limit.Model, limit.Window, limit.UntilFrom));
        Assert.Equal(("acct-b", "model-two"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));
        Assert.Equal("""{"instanceId":"acct-b","model":"model-two","options":[{"id":"reasoningEffort","value":"high"}]}""", t3.Selections[^1].Selection.ToJsonString());
        var said = t3.Threads[worker].Items[^1].Text;
        Assert.StartsWith("Rhythm: your last turn stopped on a usage limit on alpha. This thread now runs on beta.", said);
        Assert.DoesNotContain("mend the gate", said);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='limited' AND ticket=@i AND to_role='lead'", ("i", item)));
        Assert.Equal(launches, t3.Count("t3_thread_launch"));
        var move = (await MovesOf(worker)).Single(m => m.Why == "limit");
        Assert.Equal((ModelMove.Sent, "alpha", "beta"), (move.State, move.FromTarget, move.ToTarget));
        // A second pass sends nothing more; the newer run it started settles the move.
        var sent = t3.Threads[worker].Items.Count;
        await Pass(s);
        Assert.Equal(sent, t3.Threads[worker].Items.Count);
        Assert.Equal(ModelMove.Done, (await MovesOf(worker)).Single(m => m.Why == "limit").State);
        // The lead was launched on alpha too, before the limit: a new launch now goes to beta, and records that it is away.
        Assert.Equal("beta", ModelPool.Pick(await Kept() is var (pool, offer, _) ? pool : null!, offer,
            await LiveLimits(c.Id), "lead", null, DateTimeOffset.UtcNow).Target?.Name);

        // beta runs out too, on a driver that writes no notice and with T3's snooze off: its reset is a guess. The worker
        // reaches the reserve.
        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddHours(2), driver: "driverb");
        await s.Runtime.ObserveAll(default);
        Assert.Equal(1, (await s.Dispatch.Tick(default)).Resumed);
        Assert.Equal(("acct-c", "model-one"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));
        var guessed = (await LiveLimits(c.Id)).Single(l => l.Instance == "acct-b");
        Assert.Equal(("guess", 1), (guessed.UntilFrom, guessed.Guesses));
        Assert.InRange(guessed.Until, DateTimeOffset.UtcNow.AddMinutes(14), DateTimeOffset.UtcNow.AddMinutes(16));
        await Pass(s);

        // beta has usage again, and the thread looked idle at the last listing but started a turn since: the fresh read right
        // before the move sees the run, and the move waits for the next pass.
        Finish(t3, worker);
        await s.Runtime.ObserveAll(default);
        t3.Threads[worker].Runs.Add(($"run-{worker}-busy", "running", null));
        t3.Threads[worker].Status = "running";
        await new ModelStore(fixture.Source).ClearLimit(c.Id, "acct-b", ["model-two", "*"], s.App, default);
        await s.Dispatch.Tick(default);
        Assert.Equal("acct-c", t3.Threads[worker].Provider);
        Assert.Contains(await MovesOf(worker), m => m.Why == "back" && m.State == ModelMove.Superseded);
        // Between turns, the thread on the reserve moves up first, with no message.
        Finish(t3, worker);
        var quiet = t3.Threads[worker].Items.Count;
        await Pass(s);
        Assert.Equal(("acct-b", "model-two"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));
        Assert.Equal(quiet, t3.Threads[worker].Items.Count);
        Assert.Contains(await MovesOf(worker), m => m.Why == "back" && m.State == ModelMove.Done && m.ToTarget == "beta");
        // alpha has usage again: back to the first target, and its away moves end.
        await new ModelStore(fixture.Source).ClearLimit(c.Id, "acct-a", ["model-one", "*"], s.App, default);
        await Pass(s);
        Assert.Equal(("acct-a", "model-one"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));
        Assert.All((await MovesOf(worker)).Where(m => m.Why == "limit"), m => Assert.NotNull(m.ReturnedAt));
        // The return touched the moves that took it away. Later passes do not read one of those as Rhythm's last change, so
        // its own move back is never taken for a switch by hand.
        await Pass(s);
        await Pass(s);
        Assert.DoesNotContain(await MovesOf(worker), m => m.Why == "outside");
        Assert.Equal(("acct-a", "model-one"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));
        // Agent Team: the moves are on the timeline, scoped to the thread, each at the time it was made: the stop that
        // took it to beta (made an hour ago here) stays an hour before its return, and nothing says it was switched by hand.
        await MemoryRows.Run(fixture.Source, "UPDATE model_moves SET created_at=created_at-interval '1 hour' WHERE thread=@t AND why='limit'", ("t", worker));
        var timeline = (await new AgentTeam(fixture.Source, s.Runtime).Feed(s.House, null, default))["timeline"]!.AsArray();
        Assert.Contains(timeline, e => (string?)e!["thread"] == worker && ((string)e["text"]!).StartsWith("Moved back to alpha", StringComparison.Ordinal));
        Assert.Contains(timeline, e => (string?)e!["thread"] == worker && ((string)e["text"]!).Contains("continued on beta", StringComparison.Ordinal));
        Assert.DoesNotContain(timeline, e => (string?)e!["thread"] == worker && ((string)e["text"]!).StartsWith("Switched by hand", StringComparison.Ordinal));
        DateTimeOffset At(string words) => DateTimeOffset.Parse((string)timeline.First(e => (string?)e!["thread"] == worker
            && ((string)e["text"]!).Contains(words, StringComparison.Ordinal))!["at"]!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(At("continued on beta") < At("Moved back to alpha").AddMinutes(-50), $"{At("continued on beta"):O} / {At("Moved back to alpha"):O}");
        Assert.Equal(launches, t3.Count("t3_thread_launch"));
        _ = lead;
    }

    // Everything it may use is out: the move waits, Agent Team shows until when (and draws it as out of usage); at the time
    // it continues. On its own instance Rhythm waits ten minutes more, and leaves it when T3 continued it itself first.
    [PostgresFact] public async Task A_worker_with_nothing_usable_waits_with_its_time_and_never_doubles_T3s_own_resume()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (_, _, _, worker) = await Working(s, t3, board, "paint the shed");
        var models = new ModelStore(fixture.Source);
        var back = DateTimeOffset.UtcNow.AddHours(2);
        await models.Limit(c.Id, "acct-b", "model-two", null, back.AddHours(1), "owner", 0, null, null, "owner", s.App, default);
        await models.Limit(c.Id, "acct-c", "model-one", null, back.AddHours(2), "owner", 0, null, null, "owner", s.App, default);
        t3.UsageLimit(worker, "five_hour", back);
        await s.Runtime.ObserveAll(default);
        Assert.Equal(0, (await s.Dispatch.Tick(default)).Resumed);
        var waiting = (await MovesOf(worker)).Single(m => m.Why == "limit");
        Assert.Equal(ModelMove.Waiting, waiting.State);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(back.ToUnixTimeSeconds()), waiting.Until);
        // Its first target is on its own instance: the next look is ten minutes after the reset.
        Assert.Equal(waiting.Until!.Value + Dispatcher.OwnInstanceGrace, waiting.NextAt, TimeSpan.FromSeconds(1));
        var timeline = (await new AgentTeam(fixture.Source, s.Runtime).Feed(s.House, null, default))["timeline"]!.AsArray();
        var shown = timeline.First(e => (string?)e!["thread"] == worker)!;
        Assert.Equal("limit", (string?)shown["tone"]);
        Assert.StartsWith("Out of usage on every model it may use · waits until ", (string)shown["text"]!);
        // A time a person reads is in the install's time zone, named.
        Assert.EndsWith(" " + (s.Runtime.Zone.Id is "UTC" or "Etc/UTC" ? "UTC" : s.Runtime.Zone.Id), (string)shown["text"]!);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE event='waiting' AND detail->>'thread'=@t", ("t", worker)));
        await Pass(s);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE event='waiting' AND detail->>'thread'=@t", ("t", worker)));

        // T3 continued it itself at the reset (its own wait-and-resume, on the same instance): Rhythm sends nothing.
        var t = t3.Threads[worker];
        t.Runs.Add(($"run-{worker}-t3", "running", null));
        t.Status = "running"; t.Updated = DateTimeOffset.UtcNow;
        await MemoryRows.Run(fixture.Source, "UPDATE model_limits SET until=now()-interval '1 minute' WHERE instance='acct-a'");
        await MemoryRows.Run(fixture.Source, "UPDATE model_moves SET next_at=now()-interval '1 minute' WHERE id=@m", ("m", waiting.Id));
        var before = t.Items.Count;
        await Pass(s);
        Assert.Equal(ModelMove.Superseded, (await MovesOf(worker)).Single(m => m.Id == waiting.Id).State);
        Assert.Equal(before, t.Items.Count);

        // Next time it stops and T3 doesn't continue it: at the reset it is continued on the same target, once.
        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddHours(1));
        await Pass(s);
        var second = (await MovesOf(worker)).Single(m => m.Why == "limit" && m.State == ModelMove.Waiting);
        await MemoryRows.Run(fixture.Source, "UPDATE model_limits SET until=now()-interval '1 minute' WHERE instance='acct-a'");
        await MemoryRows.Run(fixture.Source, "UPDATE model_moves SET next_at=now()-interval '1 minute' WHERE id=@m", ("m", second.Id));
        await s.Runtime.ObserveAll(default);
        var continued = await s.Dispatch.Tick(default);
        Assert.True(continued.Resumed == 1, string.Join(" | ", continued.Notes ?? []) + " :: " + string.Join("; ", (await MovesOf(worker)).Select(m => $"{m.Why}/{m.State}/{m.NextAt:O}/{m.Reason}")));
        Assert.Equal("Rhythm: usage is back on alpha.", t.Items[^1].Text.Split(" Continue")[0]);
        Assert.Equal(ModelMove.Sent, (await MovesOf(worker)).Single(m => m.Id == second.Id).State);
    }

    // A limit learned on one thread moves the idle ones on that target before their next turn, with no message; a running
    // one is left to find out. A thread that holds a question for a person is never moved.
    [PostgresFact] public async Task Idle_threads_leave_a_limited_target_unless_they_run_or_hold_a_question()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (_, _, lead, worker) = await Working(s, t3, board, "fix the latch");
        Finish(t3, lead);
        // The worker still runs; the lead is idle but asks the owner a question.
        t3.Ask(lead, "DEMO which colour?", FakeT3.Item("DEMO which colour?", ("Red", null, null), ("Blue", null, null)));
        t3.Threads[lead].Status = "completed";
        await new ModelStore(fixture.Source).Limit(c.Id, "acct-a", "model-one", null, DateTimeOffset.UtcNow.AddHours(1), "owner", 0, null, null, "owner", s.App, default);
        await Pass(s);
        Assert.Empty(await MovesOf(worker));
        Assert.DoesNotContain(t3.Configured, x => x.Thread == lead);
        // The question answered, the lead is between turns: moved to beta with no message.
        t3.Threads[lead].Questions.Clear();
        var said = t3.Threads[lead].Items.Count;
        await Pass(s);
        await Pass(s);
        Assert.Equal(("acct-b", "model-two"), (t3.Threads[lead].Provider, t3.Threads[lead].Model));
        Assert.Equal(said, t3.Threads[lead].Items.Count);
        Assert.Contains(await MovesOf(lead), m => m.Why == "learned" && m.State == ModelMove.Done && m.FromTarget == "alpha");
        Assert.DoesNotContain(t3.Configured, x => x.Thread == worker);
    }

    // A model switched by hand stays until the thread next runs out: Agent Team's switch and an outside one both end the
    // moves that took it off its first target; its next stop moves it, and moving back then follows its pin again.
    [PostgresFact] public async Task A_model_switched_by_hand_stays_until_the_thread_next_runs_out()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (_, _, _, worker) = await Working(s, t3, board, "oil the hinge");
        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddHours(3));
        await Pass(s);
        await Pass(s);
        Finish(t3, worker);
        // Switched in T3 itself to the reserve: recorded as the owner's choice; nothing moves it back while alpha is out.
        t3.Threads[worker].Provider = "acct-c"; t3.Threads[worker].Model = "model-one"; t3.Threads[worker].Updated = DateTimeOffset.UtcNow;
        await Pass(s);
        Assert.Contains(await MovesOf(worker), m => m.Why == "outside" && m.ToInstance == "acct-c");
        Assert.All((await MovesOf(worker)).Where(m => m.Why == "limit"), m => Assert.NotNull(m.ReturnedAt));
        await new ModelStore(fixture.Source).ClearLimit(c.Id, "acct-a", ["model-one", "*"], s.App, default);
        await Pass(s);
        Assert.Equal("acct-c", t3.Threads[worker].Provider);
        // Its next stop is an ordinary move, and then it returns to its first target.
        t3.Threads[worker].Runs.Add(($"run-{worker}-again", "running", null));
        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddHours(1), driver: "drivera");
        await Pass(s);
        Assert.Equal(("acct-a", "model-one"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));

        // The operator's move: recorded, made between turns, and it ends the away moves.
        await Pass(s);
        Finish(t3, worker);
        var (code, text) = await Command("", "move", worker, "beta");
        Assert.True(code == 0, text);
        await Pass(s);
        Assert.Equal(("acct-b", "model-two"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));
        Assert.Contains(await MovesOf(worker), m => m.Why == "owner" && m.State == ModelMove.Done && m.ToTarget == "beta");
        Assert.Contains("Move only a thread dispatch follows", (await Command("", "move", FakeT3.TwinB, "beta")).Text);
        Assert.Contains("A target is one of alpha, beta, spare, lite", (await Command("", "move", worker, "gamma")).Text);
    }

    // The orchestrator is pinned to its own target with fallback and return: aligned between turns once per pool save,
    // down the list on a stop (the reserve included), back when its pin has usage.
    [PostgresFact] public async Task The_orchestrator_is_aligned_to_its_pin_falls_back_and_returns()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3, alignOrchestrator: false);
        var orchestrator = FakeT3.Manual;
        Finish(t3, orchestrator);
        await s.Runtime.ObserveAll(default);
        var aligning = await s.Dispatch.Tick(default);
        Assert.True(t3.Threads[orchestrator].Model == "model-three", string.Join(" | ", aligning.Notes ?? []) + " :: "
            + string.Join("; ", (await MovesOf(orchestrator)).Select(m => $"{m.Why}/{m.State}/{m.Reason}")));
        Assert.Equal(("acct-a", "model-three"), (t3.Threads[orchestrator].Provider, t3.Threads[orchestrator].Model));
        Assert.Contains(await MovesOf(orchestrator), m => m.Why == "pin" && m.State == ModelMove.Done && m.ToTarget == "lite");
        Assert.Equal("""{"instanceId":"acct-a","model":"model-three","options":[]}""", t3.Selections[^1].Selection.ToJsonString());
        // Once per pool save: a pass later finds nothing to align.
        var aligned = t3.Configured.Count;
        await Pass(s);
        Assert.Equal(aligned, t3.Configured.Count);
        // Its instance runs out on a window that covers every model: it falls to beta, then (beta out too) to the reserve.
        var models = new ModelStore(fixture.Source);
        await models.Limit(c.Id, "acct-b", "model-two", null, DateTimeOffset.UtcNow.AddHours(1), "owner", 0, null, null, "owner", s.App, default);
        t3.Threads[orchestrator].Runs.Add(("run-manual-pin", "running", null));
        t3.UsageLimit(orchestrator, "five_hour", DateTimeOffset.UtcNow.AddHours(2));
        await models.Limit(c.Id, "acct-a", "*", null, DateTimeOffset.UtcNow.AddHours(2), "owner", 0, null, null, "owner", s.App, default);
        await Pass(s);
        Assert.Equal(("acct-c", "model-one"), (t3.Threads[orchestrator].Provider, t3.Threads[orchestrator].Model));
        Assert.EndsWith("Continue where you left off.", t3.Threads[orchestrator].Items[^1].Text);
        // Usage back on its pin: between turns it returns to lite.
        await Pass(s);
        Finish(t3, orchestrator);
        await models.ClearLimit(c.Id, "acct-a", ["model-one", "model-three", "*"], s.App, default);
        await Pass(s);
        Assert.Equal(("acct-a", "model-three"), (t3.Threads[orchestrator].Provider, t3.Threads[orchestrator].Model));
        // Back on its pin by Rhythm's own move: no later pass records that as a switch by hand.
        await Pass(s);
        await Pass(s);
        Assert.DoesNotContain(await MovesOf(orchestrator), m => m.Why == "outside");
        Assert.Equal(("acct-a", "model-three"), (t3.Threads[orchestrator].Provider, t3.Threads[orchestrator].Model));
    }

    // A require pin a lane's threads don't satisfy is refused at the claim; a family pin is met by the family's reserve;
    // a lane with no thread observed admits it.
    [PostgresFact] public async Task A_require_pin_is_checked_at_the_claim_against_the_lanes_threads()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3, mode: DispatchSettings.Paused);
        var lane = Guid.NewGuid();
        var ticket = await Work(s, "pinned work");
        await MemoryRows.Run(fixture.Source, """
            INSERT INTO work_lanes(id,project_id,branch,threads,connection_id) SELECT @l,m.project_id,'t3/demo-pins',ARRAY['thread-pin-a','thread-pin-c'],@c FROM memories m WHERE m.id=@t;
            -- Two workers a lead of the project started: only dispatch's own threads count for a pin.
            INSERT INTO dispatch_leads(id,connection_id,project_id,title,thread,state,source)
              SELECT gen_random_uuid(),@c,m.project_id,'DEMO lead','thread-pin-lead','running','orchestrator' FROM memories m WHERE m.id=@t;
            INSERT INTO agent_threads(connection_id,thread_id,project_id,collection,status,provider,model,first_seen_at,observed_at,parent_thread_id,relationship)
              VALUES(@c,'thread-pin-a',@p,@col,'running','acct-a','model-one',now(),now(),'thread-pin-lead','subagent'),
                (@c,'thread-pin-c',@p,@col,'running','acct-c','model-one',now(),now(),'thread-pin-lead','subagent');
            """, ("l", lane), ("t", ticket), ("c", c.Id), ("p", FakeT3.MappedProject), ("col", Demo));
        async Task<string?> Admits(string pin)
        {
            await MemoryRows.Run(fixture.Source, "UPDATE memories SET tags=ARRAY[@p] WHERE id=@t", ("p", pin), ("t", ticket));
            return await MemoryRows.Scalar(fixture.Source, "SELECT work_lane_admits(@l,@t)", ("l", lane), ("t", ticket)) as string;
        }
        Assert.Null(await Admits("model:beta"));
        Assert.Null(await Admits("model-require:alpha"));
        Assert.Null(await Admits("model-require:drivera"));
        Assert.Equal("This ticket requires beta, and the threads working branch t3/demo-pins run on other models", await Admits("model-require:beta@high"));
        Assert.NotNull(await Admits("model-require:driverb"));
        await MemoryRows.Run(fixture.Source, "UPDATE agent_threads SET provider=NULL WHERE thread_id LIKE 'thread-pin-%'");
        Assert.Null(await Admits("model-require:beta"));
    }

    // At most one pin a ticket on every channel; on approved work an AI client's change of the pin is refused, the owner's
    // through the app stands; a plain task's pin an AI client may change. Every write path inserts its event in the same
    // transaction, which the guard relies on.
    [PostgresFact] public async Task A_pin_on_approved_work_is_the_owners_to_change()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3, mode: DispatchSettings.Paused);
        var store = new MemoryStore(fixture.Source);
        var plain = await Work(s, "a plain task");
        var approved = await Work(s, "approved work");
        await Receipt(s, board, $"dispatch/1 {Demo} +{approved}");
        var app = new MemoryCall("app", "DEMO app");
        await store.Update(s.House, plain, new MemoryChange(Tags: ["model:alpha"]), null, MemoryLogins.Mcp, default);
        await store.Update(s.House, plain, new MemoryChange(Tags: ["model:beta"]), null, MemoryLogins.Mcp, default);
        var twice = await Assert.ThrowsAsync<MemoryRefused>(() => store.Update(s.App, plain, new MemoryChange(Tags: ["model:beta", "model-require:alpha"]), null, app, default));
        Assert.Equal("pinned", twice.Code);
        var refused = await Assert.ThrowsAsync<MemoryRefused>(() => store.Update(s.House, approved, new MemoryChange(Tags: ["model:beta"]), null, MemoryLogins.Mcp, default));
        Assert.Equal(("pinned", "A model pin on approved work is the owner's to change. Nothing was changed"), (refused.Code, refused.Message));
        Assert.Empty(Pin.Tags((await store.Get(s.House, approved, default))!.Tags));
        var owner = await store.Update(s.App, approved, new MemoryChange(Tags: ["model-require:driverb"]), null, app, default);
        // An AI client's other changes to the ticket stand; its undo of the owner's pin is refused too.
        await store.Update(s.House, approved, new MemoryChange(Tags: ["model-require:driverb", "DEMO"]), null, MemoryLogins.Mcp, default);
        Assert.Equal(["demo", "model-require:driverb"], (await store.Get(s.House, approved, default))!.Tags.Order().ToArray());
        Assert.Equal(1L, await Count("SELECT count(*) FROM memory_events WHERE memory_id=@i AND revision=@r", ("i", approved), ("r", owner.Revision)));
        Assert.Equal("pinned", (await Assert.ThrowsAsync<MemoryRefused>(() =>
            store.Update(s.House, approved, new MemoryChange(Tags: ["DEMO"]), null, MemoryLogins.Mcp, default))).Code);
    }

    // A refused lead launch limits its model only when T3's words say it is out of usage.
    [PostgresFact] public async Task A_refused_launch_limits_its_model_only_for_a_usage_limit()
    {
        await Clean();
        var t3 = new FakeT3();
        t3.LaunchRefusal = "project_not_ready";
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var item = await Work(s, "hang the bell");
        await Receipt(s, board, $"dispatch/1 {Demo} +{item}");
        await Appoint(s, Demo);
        Assert.Equal(0, (await s.Dispatch.Tick(default)).Launched);
        Assert.Empty(await LiveLimits(c.Id));
        t3.LaunchRefusal = null;
        t3.RefuseLaunchModels.Add("model-one");
        await Appoint(s, Demo);
        Assert.Equal(0, (await s.Dispatch.Tick(default)).Launched);
        var limit = (await LiveLimits(c.Id)).Single();
        Assert.Equal(("acct-a", "model-one", "refused", "guess"), (limit.Instance, limit.Model, limit.SetBy, limit.UntilFrom));
        await Appoint(s, Demo);
        Assert.Equal(1, (await s.Dispatch.Tick(default)).Launched);
        Assert.Equal(("acct-b", "model-two"), ((string?)t3.Launches[^1]["modelSelection"]!["instanceId"], (string?)t3.Launches[^1]["modelSelection"]!["model"]));
        // Launched off its first target: a move records it, so it returns once alpha has usage.
        var lead = await LeadThread(item);
        Assert.NotNull(lead);
        Assert.Contains(await MovesOf(lead), m => m.Why == "launch" && m.FromTarget == "alpha" && m.ToTarget == "beta");
    }

    [PostgresFact] public async Task Both_pool_editors_refuse_the_wrong_option_without_changing_the_pool()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Pooled(s, t3);
        await PageSettings(s, c, true);
        var before = (await Kept()).Pool;
        var pool = JsonNode.Parse(OwnerPool)!;
        pool["targets"]![0]!["option"] = "reasoningEffort"; // Listed by beta, not by alpha.
        var (code, words) = await Command(pool.ToJsonString(), "pool", "set");
        Assert.NotEqual(0, code);
        const string why = "T3 lists no option reasoningEffort for model-one";
        Assert.Contains(why, words);
        Assert.Contains(why, await TeamRefused(s, "pool", new { connection = c.Id, revision = before.Revision, pool }));
        Assert.Equal(before.Revision, (await Kept()).Pool.Revision);
        await TwoMorePasses(s, await Moved());
        Assert.Empty(t3.Launches);
    }

    [PostgresFact] public async Task A_launch_refused_for_options_passes_over_only_its_target_until_a_new_save()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var item = await Work(s, "hang the bell");
        await Receipt(s, board, $"dispatch/1 {Demo} +{item}");
        await Appoint(s, Demo);
        // The cached listing offers effort=high. At launch the provider no longer accepts that option.
        t3.Descriptors[("acct-a", "model-one")] = [];
        Assert.Equal(0, (await s.Dispatch.Tick(default)).Launched);
        var (pool, _, _) = await Kept();
        var passed = Assert.Single(pool.PassedOver);
        Assert.Equal("alpha", passed.Key);
        Assert.Contains("effort high", passed.Value.Why);
        Assert.Empty(await LiveLimits(c.Id));
        Assert.Contains("passed over: alpha", (await Command("", "status")).Text);
        var row = (await TeamFeed(s))["models"]!["targets"]![0]!;
        Assert.Equal(passed.Value.Why, (string?)row["passedOver"]!["why"]);
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='refused'"));
        var firstPick = new PickedTarget("alpha", "acct-a", "drivera", "model-one", "high", "effort", pool.Revision);
        var models = new ModelStore(fixture.Source);
        await models.PassOver(c.Id, firstPick, default); // Recovery of the same refusal.
        t3.Descriptors.Remove(("acct-a", "model-one"));
        await Appoint(s, Demo);
        Assert.Equal(1, (await s.Dispatch.Tick(default)).Launched);
        Assert.Equal("acct-b", (string?)Assert.Single(t3.Launches)["modelSelection"]!["instanceId"]);
        await Pass(s);
        var calls = t3.Calls.Count(x => x == "t3_thread_launch");
        await TwoMorePasses(s, await Moved());
        Assert.Equal(calls, t3.Calls.Count(x => x == "t3_thread_launch"));
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE kind='notice' AND event='refused'"));
        Assert.Equal(0, (await Command(OwnerPool, "pool", "set")).Code);
        // A late refusal from the previous pool cannot disable a target of the new one.
        await models.PassOver(c.Id, firstPick, default);
        var fresh = await Kept();
        Assert.Empty(fresh.Pool.PassedOver);
        Assert.Equal("alpha", ModelPool.Pick(fresh.Pool, fresh.Offer, [], "lead", null, DateTimeOffset.UtcNow).Target!.Name);
        await TwoMorePasses(s, await Moved());
        Assert.Equal(calls, t3.Calls.Count(x => x == "t3_thread_launch"));
    }

    // ---- when moves happen ----

    // While dispatch is paused nothing's model changes: not the orchestrator, not a stopped worker (as right after the
    // upgrade, before a pool is saved).
    [PostgresFact] public async Task Nothing_is_moved_while_dispatch_is_paused()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (_, _, _, worker) = await Working(s, t3, board, "paused work");
        await s.Store.SetMode(s.App, await Conn(), DispatchSettings.Paused, "DEMO pause", default);
        Finish(t3, FakeT3.Manual);
        t3.Threads[FakeT3.Manual].Provider = "acct-b"; t3.Threads[FakeT3.Manual].Model = "model-two";
        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddHours(1));
        await Pass(s);
        await Pass(s);
        Assert.Equal(("acct-b", "model-two"), (t3.Threads[FakeT3.Manual].Provider, t3.Threads[FakeT3.Manual].Model));
        Assert.Equal(("acct-a", "model-one"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));
        Assert.Empty(t3.Selections);
        Assert.Empty(await MovesOf(worker));
        Assert.Empty(await LiveLimits(c.Id));
        // On again: the stopped worker is moved and continued.
        await s.Store.SetMode(s.App, await Conn(), DispatchSettings.On, "DEMO on", default);
        await Pass(s);
        Assert.Equal(("acct-b", "model-two"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));
    }

    // Observation before 141 saved the auto-built targets with auto=true.
    async Task UpgradeBuiltPool(Stack s, Connection c)
    {
        var (_,offer) = await new ModelStore(fixture.Source).Pool(s.Runtime,c,default);
        var snapshot = new JsonObject { ["targets"] = new JsonArray([.. ModelPool.Auto(offer,[]).Select(t => (JsonNode)t.Json(auto:true))]) };
        await MemoryRows.Run(fixture.Source,"UPDATE dispatch_settings SET model_pool=dispatch_migrate_pool_document(@old::jsonb) WHERE connection_id=@c",
            ("c",c.Id),("old",snapshot.ToJsonString()));
    }

    // Right after the upgrade: no pool saved and dispatch paused. The orchestrator stays on the model it has.
    [PostgresFact] public async Task A_paused_install_with_no_pool_moves_no_orchestrator()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (connection,_) = await Dispatching(s, t3, mode: DispatchSettings.Paused,defaultAccounts:false);
        await UpgradeBuiltPool(s,connection);
        Finish(t3, FakeT3.Manual);
        t3.Threads[FakeT3.Manual].Provider = "acct-b"; t3.Threads[FakeT3.Manual].Model = "model-two";
        await Pass(s);
        await Pass(s);
        Assert.Equal(DispatchSettings.Paused, (await s.Store.Settings(await Conn(), default))!.Mode);
        Assert.Equal(("acct-b", "model-two"), (t3.Threads[FakeT3.Manual].Provider, t3.Threads[FakeT3.Manual].Model));
        Assert.Empty(t3.Selections);
        Assert.Empty(await MovesOf(FakeT3.Manual));
    }

    // With no pool saved (the one built from what T3 lists), only a stopped thread is moved, as the old resume did: the
    // orchestrator is never aligned, no idle thread leaves a limited target and nothing is moved back.
    [PostgresFact] public async Task With_no_pool_saved_only_a_stopped_thread_is_moved()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Dispatching(s, t3,defaultAccounts:false);
        await UpgradeBuiltPool(s,c);
        var (_, _, lead, worker) = await Working(s, t3, board, "unpooled work");
        Assert.True((await Kept()).Pool.Auto);
        Finish(t3, FakeT3.Manual);
        t3.Threads[FakeT3.Manual].Provider = "acct-b"; t3.Threads[FakeT3.Manual].Model = "model-two";
        Finish(t3, lead);
        // The worker stops on the first instance's limit: moved to the next and continued. The idle lead on the same target stays.
        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddHours(1));
        await Pass(s);
        Assert.Equal(("acct-b", "model-two"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));
        Assert.StartsWith("Rhythm: your last turn stopped on a usage limit on acct-a.", t3.Threads[worker].Items[^1].Text);
        await Pass(s);
        Assert.Equal("acct-a", t3.Threads[lead].Provider);
        Assert.Equal(("acct-b", "model-two"), (t3.Threads[FakeT3.Manual].Provider, t3.Threads[FakeT3.Manual].Model));
        // Usage back on the first instance: the worker is not moved back.
        Finish(t3, worker);
        await new ModelStore(fixture.Source).ClearLimit(c.Id, "acct-a", ["model-one", "*"], s.App, default);
        await Pass(s);
        Assert.Equal("acct-b", t3.Threads[worker].Provider);
        Assert.DoesNotContain(await MovesOf(worker), m => m.Why == "back");
        Assert.Empty(await MovesOf(FakeT3.Manual));
        Assert.Empty(await MovesOf(lead));
    }

    // A saved pool that names no orchestrator pin leaves the orchestrator where it is.
    [PostgresFact] public async Task The_orchestrator_is_aligned_only_when_the_pool_names_its_pin()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var unpinned = JsonNode.Parse(OwnerPool)!.AsObject();
        unpinned.Remove("orchestrator");
        await Pooled(s, t3, pool: unpinned.ToJsonString());
        Assert.Null((await Kept()).Pool.Orchestrator);
        Finish(t3, FakeT3.Manual);
        await Pass(s);
        await Pass(s);
        Assert.Equal(("acct-a", "model-demo"), (t3.Threads[FakeT3.Manual].Provider, t3.Threads[FakeT3.Manual].Model));
        Assert.Empty(await MovesOf(FakeT3.Manual));
    }

    // A switch by hand to a target that is out of usage stays until the thread next runs out: the next pass does not move it
    // off again.
    [PostgresFact] public async Task A_switch_by_hand_to_a_limited_target_stays()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (_, _, _, worker) = await Working(s, t3, board, "switched by hand");
        Finish(t3, worker);
        await new ModelStore(fixture.Source).Limit(c.Id, "acct-b", "model-two", null, DateTimeOffset.UtcNow.AddHours(2), "guess", 0, null, null, "observed", null, default);
        var (code, text) = await Command("", "move", worker, "beta");
        Assert.True(code == 0, text);
        await Pass(s);
        Assert.Equal(("acct-b", "model-two"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));
        await Pass(s);
        await Pass(s);
        Assert.Equal(("acct-b", "model-two"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));
        Assert.DoesNotContain(await MovesOf(worker), m => m.Why == "learned");
        await Assert.ThrowsAsync<ConnectorRefused>(() => s.Runtime.CheckRoleTarget(c, worker, default));
    }

    // A target whose limit was a guess is not proven to have usage when the guess runs out: idle threads are not moved back
    // onto it until a run there (a launch, a stopped thread's move) shows it works.
    [PostgresFact] public async Task Nothing_is_moved_back_onto_an_untested_guess()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (_, _, lead, worker) = await Working(s, t3, board, "guessed reset");
        // The worker's driver writes no notice and T3's snooze is off: the first target's limit is a guess.
        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddHours(1), driver: "driverb");
        await Pass(s);
        Assert.Equal("guess", (await LiveLimits(c.Id)).Single().UntilFrom);
        Assert.Equal("acct-b", t3.Threads[worker].Provider);
        await Pass(s);
        Finish(t3, worker);
        // The guess runs out; every run so far was asked for before it.
        foreach (var run in t3.RunAsked.Keys.ToArray()) t3.RunAsked[run] = DateTimeOffset.UtcNow.AddHours(-2);
        await MemoryRows.Run(fixture.Source, "UPDATE model_limits SET until=now()-interval '1 hour'; UPDATE agent_turns SET requested_at=now()-interval '2 hours'");
        await Pass(s);
        await Pass(s);
        Assert.Equal("acct-b", t3.Threads[worker].Provider);
        // A run on the first target since the guess ran out proves it: the worker moves back.
        var proof = $"run-{lead}-proof";
        t3.Threads[lead].Runs.Add((proof, "completed", "model-one"));
        t3.RunTargets[proof] = ("acct-a", "model-one");
        t3.RunAsked[proof] = DateTimeOffset.UtcNow;
        t3.Threads[lead].Updated = DateTimeOffset.UtcNow;
        await Pass(s);
        Assert.Equal(("acct-a", "model-one"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));
    }

    // A notice whose reset has passed (the engine was down over it) is usage back: no limit, and the thread is continued on
    // the target it stopped on.
    [PostgresFact] public async Task A_reset_already_past_is_usage_back()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (_, _, _, worker) = await Working(s, t3, board, "past reset");
        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddMinutes(-20));
        await Pass(s);
        Assert.Empty(await LiveLimits(c.Id));
        Assert.Equal(("acct-a", "model-one"), (t3.Threads[worker].Provider, t3.Threads[worker].Model));
        Assert.StartsWith("Rhythm: usage is back on alpha.", t3.Threads[worker].Items[^1].Text);
        Assert.DoesNotContain(t3.Configured, x => x.Thread == worker);
    }

    // A wait's time is replaced or cleared when its cause changes: a wait for usage that becomes a wait for T3 to offer a
    // target shows no time any more, and says so once.
    [PostgresFact] public async Task A_waits_time_is_cleared_when_its_cause_changes()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, board) = await Pooled(s, t3);
        var (_, _, _, worker) = await Working(s, t3, board, "wait cause");
        var models = new ModelStore(fixture.Source);
        await models.Limit(c.Id, "acct-b", "model-two", null, DateTimeOffset.UtcNow.AddHours(2), "owner", 0, null, null, "owner", s.App, default);
        await models.Limit(c.Id, "acct-c", "model-one", null, DateTimeOffset.UtcNow.AddHours(2), "owner", 0, null, null, "owner", s.App, default);
        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddHours(1));
        await Pass(s);
        var waiting = (await MovesOf(worker)).Single(m => m.Why == "limit");
        Assert.NotNull(waiting.Until);
        // Every limit ends, but T3 now lists every instance as disabled: still waiting, for another reason, and no time.
        foreach (var i in t3.ProviderEnabled.Keys.ToArray()) t3.ProviderEnabled[i] = false;
        s.Runtime.ForgetOffer(c.Id);
        await MemoryRows.Run(fixture.Source, "UPDATE model_limits SET until=now()-interval '1 minute'");
        await MemoryRows.Run(fixture.Source, "UPDATE model_moves SET next_at=now()-interval '1 minute' WHERE id=@m", ("m", waiting.Id));
        await Pass(s);
        var cleared = (await MovesOf(worker)).Single(m => m.Id == waiting.Id);
        Assert.Equal((ModelMove.Waiting, (DateTimeOffset?)null), (cleared.State, cleared.Until));
        Assert.StartsWith("Waits for a model: ", cleared.Reason);
        Assert.Equal(2L, await Count("SELECT count(*) FROM dispatch_log WHERE event='waiting' AND detail->>'thread'=@t", ("t", worker)));
        var shown = (await new AgentTeam(fixture.Source, s.Runtime).Feed(s.House, null, default))["timeline"]!.AsArray().First(e => (string?)e!["thread"] == worker)!;
        Assert.DoesNotContain("waits until", (string)shown["text"]!);
    }

    // A stopped thread with background tasks is not moved to another instance until they finish (the move would release
    // the provider session and cut them off).
    [PostgresFact] public async Task A_stopped_thread_with_background_tasks_waits_for_them()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (_, board) = await Pooled(s, t3);
        var (_, _, _, worker) = await Working(s, t3, board, "background work");
        t3.Threads[worker].BackgroundTasks = 1;
        t3.UsageLimit(worker, "five_hour", DateTimeOffset.UtcNow.AddHours(1));
        await Pass(s);
        Assert.Equal("acct-a", t3.Threads[worker].Provider);
        var move = (await MovesOf(worker)).Single(m => m.Why == "limit");
        Assert.Equal((ModelMove.Waiting, "It waits on background tasks that a move would cut off: a task (background_task task-0)."), (move.State, move.Reason));
        t3.Threads[worker].BackgroundTasks = 0;
        await MemoryRows.Run(fixture.Source, "UPDATE model_moves SET next_at=now()-interval '1 minute' WHERE id=@m", ("m", move.Id));
        await Pass(s);
        Assert.Equal("acct-b", t3.Threads[worker].Provider);
    }

    // T3's answer is kept for the operator's commands within the column's bound: each constraint cut to 200 characters, an
    // answer too long keeps the pool's models, and the move pass never fails on it.
    [PostgresFact] public async Task The_kept_offer_stays_within_its_bounds()
    {
        await Clean();
        var t3 = new FakeT3();
        t3.Constraint = new string('x', 5000);
        t3.ProviderEnabled["acct-c"] = false;
        t3.Instances.Add(new("acct-many", "driverb", [.. Enumerable.Range(0, 900).Select(i => $"model-{i:D4}-" + new string('m', 90))], [], "effort"));
        var s = await Start(t3);
        await Pooled(s, t3);
        // Kept again as the engine observes T3 once the pool is saved: now with the pool's own models.
        await s.Runtime.ObserveAll(default);
        var kept = (string?)await MemoryRows.Scalar(fixture.Source, "SELECT model_offer::text FROM dispatch_settings");
        Assert.NotNull(kept);
        Assert.True(kept!.Length < 64000);
        var (_, offer, at) = await Kept();
        Assert.NotNull(at);
        Assert.Equal(200, offer.Instance("acct-c")!.Constraints[0].Length);
        Assert.Single(offer.Instance("acct-many")!.Models);
        Assert.NotNull(offer.Instance("acct-a")!.Model("model-three"));
        // T3's name for each instance is kept, cut to 80 characters: the Models tab draws it (instanceLabel).
        Assert.Equal("DEMO acct-a", offer.Instance("acct-a")!.Label);
        Assert.True(offer.Instance("acct-many")!.Label!.Length <= 80);
        await Pass(s);
    }

    // ---- the operator's commands ----

    [PostgresFact] public async Task The_operator_saves_and_reads_the_pool_marks_limits_and_sets_pins()
    {
        await Clean();
        var t3 = new FakeT3();
        var s = await Start(t3);
        var (c, _) = await Dispatching(s, t3, mode: DispatchSettings.Paused, defaultAccounts: false);
        await s.Runtime.ObserveAll(default);
        // No pool saved: one target per instance T3 lists, printed ready to edit.
        var (code, auto) = await Command("", "pool", "auto");
        Assert.Equal(0, code);
        Assert.Equal(["acct-a", "acct-b", "acct-c"], JsonNode.Parse(auto)!["targets"]!.AsArray().Select(t => (string)t!["name"]!).ToArray());
        Assert.Contains("Nothing was saved", (await Command("""{"targets":[{"name":"alpha","instance":"acct-a","model":"model-one","effort":"ultra"}]}""", "pool", "set")).Text);
        var (saved, text) = await Command(OwnerPool, "pool", "set");
        Assert.True(saved == 0, text);
        Assert.Contains("1. alpha: acct-a model-one @high, family drivera, listed", text);
        Assert.Contains("3. spare: acct-c model-one @high, family drivera, listed, reserve", text);
        Assert.Contains("4. lite: acct-a model-three, family drivera, listed, pin only", text);
        Assert.Contains("Orchestrator's pin: lite.", text);
        Assert.Contains("drivera", (string?)await MemoryRows.Scalar(fixture.Source, "SELECT model_pool->'targets'->0->>'driver' FROM dispatch_settings"));
        Assert.Equal(1L, await Count("SELECT count(*) FROM dispatch_log WHERE event='configured' AND detail ? 'modelPool'"));
        // A limit by hand on a target, listed, then ended.
        Assert.Equal(0, (await Command("", "limit", "beta", "--until", DateTimeOffset.UtcNow.AddHours(3).ToString("yyyy-MM-ddTHH:mm:ssZ"))).Code);
        Assert.Contains("beta acct-b model-two until", (await Command("", "limits")).Text);
        Assert.Contains("out of usage until", (await Command("", "pool")).Text);
        Assert.Contains("Ended 1 live limit(s)", (await Command("", "limit", "clear", "beta")).Text);
        Assert.Contains("No usage limit is live", (await Command("", "limits")).Text);
        Assert.Contains("Name a target", (await Command("", "limit", "gamma", "--until", "2030-01-01T00:00Z")).Text);
        // The orchestrator's pin and a project's lead pin.
        await Work(s, "prepare the project for a lead pin", state: "backlog");
        Assert.Contains("Orchestrator's pin: beta@high.", (await Command("", "pool", "orchestrator", "beta@high")).Text);
        Assert.Contains("names no target or family", (await Command("", "pool", "orchestrator", "gamma")).Text);
        Assert.Equal(0, (await Command("", "rules", Demo, "--lead", "model-require:driverb")).Code);
        Assert.Equal("model-require:driverb", (string?)await MemoryRows.Scalar(fixture.Source, "SELECT project_rules->(SELECT id::text FROM memory_projects WHERE slug=@p LIMIT 1)->>'lead' FROM dispatch_settings", ("p", Demo)));
        Assert.Contains("lead pin model-require:driverb", (await Command("", "rules")).Text);
        Assert.Equal(0, (await Command("", "rules", Demo, "--lead", "none")).Code);
        Assert.Null(await MemoryRows.Scalar(fixture.Source, "SELECT project_rules->(SELECT id::text FROM memory_projects WHERE slug=@p LIMIT 1)->>'lead' FROM dispatch_settings", ("p", Demo)));
        Assert.Contains("No move is in flight", (await Command("", "moves")).Text);
        // The old commands are gone.
        Assert.DoesNotContain("handoff <thread>", DispatchCommand.Usage);
        Assert.Equal(2, (await Command("", "resumes")).Code);
        // A newly configured T3 has its own empty Default pool. Commands disambiguate the two connections.
        var other = Guid.NewGuid();
        await MemoryRows.Run(fixture.Source, "INSERT INTO connector_connections(id,connector,origin,subject_id,label,managed_by,mode,account) VALUES(@c,'t3','runtime','household','DEMO T3 two','rhythm','operate','env-demo-two')", ("c", other));
        Assert.Equal(0, (await Command("", "configure", "--connection", other.ToString("D"))).Code);
        var store = new ModelStore(fixture.Source);
        var fresh = await store.Column(other, default);
        Assert.Equal("Default", (string?)fresh?["routing"]?["defaultPool"]);
        Assert.Empty(fresh!["routing"]!["pools"]!["Default"]!.AsArray());
        Assert.Equal(["alpha", "beta", "spare", "lite"], (await store.KeptPool(c.Id, default)).Pool.Targets.Select(t => t.Name));
        Assert.Contains("More than one T3 dispatches", (await Command("", "pool")).Text);
        Assert.Contains("orchestrator pin beta@high", (await Command("", "status")).Text);
        Assert.Contains("Model pool: saved", (await Command("", "pool", "--connection", c.Id.ToString("D"))).Text);
        await MemoryRows.Run(fixture.Source, "DELETE FROM dispatch_settings WHERE connection_id=@c; DELETE FROM connector_connections WHERE id=@c", ("c", other));
    }

    // Migration 105 keeps resume history frozen, yet a ticket whose old worker resume names its assignment can still be
    // deleted (the foreign key clears the reference) and the trash purge takes it; a login a frozen 102 row names likewise.
    // A real change of a frozen row is still refused.
    [PostgresFact] public async Task Frozen_history_still_lets_a_ticket_and_a_login_it_names_be_deleted()
    {
        var name = "rhythm_test_" + Guid.NewGuid().ToString("N")[..12];
        var source = await MemoryRows.NewDatabase(name);
        try
        {
            await Apply(source, Before105);
            await SeedAt104(source);
            var adopter = Guid.NewGuid();
            await MemoryRows.Run(source, """
                INSERT INTO principals(id,name,token_hash,role) VALUES(@p,'upgrade-adopter',md5(@p::text),'system');
                -- The standing history 102 keeps: written as an older install wrote it, before it was frozen.
                ALTER TABLE pickup_policies DISABLE TRIGGER work_frozen;
                INSERT INTO pickup_policies(project,note,revision,grant_id,approval,source,adopted_by,revoked_by)
                  SELECT 'upgrade-demo',m.id,1,gen_random_uuid(),'DEMO approval','adopted',@p,@p FROM memories m WHERE 't3-model-routing-v1'=ANY(m.tags);
                ALTER TABLE pickup_policies ENABLE TRIGGER work_frozen;
                """, ("p", adopter));
            await Apply(source, [Migration105]);
            var ticket = (Guid)(await MemoryRows.Scalar(source, "SELECT item FROM pickup_assignments LIMIT 1"))!;
            var house = (Guid)(await MemoryRows.Scalar(source, "SELECT id FROM principals WHERE name='upgrade-house'"))!;
            // Into the trash, due now: the daily purge deletes it, its assignment with it, and the resume keeps its row.
            await MemoryRows.Trash(source, house, ticket);
            await MemoryRows.Run(source, "UPDATE memory_trash SET trashed_at=now()-interval '15 days',purge_after=now()-interval '1 day' WHERE memory_id=@t", ("t", ticket));
            Assert.Equal(1, (await MemoryTrash.Purge(source, default)).Purged);
            Assert.Equal(0L, Convert.ToInt64(await MemoryRows.Scalar(source, "SELECT count(*) FROM memories WHERE id=@t", ("t", ticket))));
            Assert.Equal(0L, Convert.ToInt64(await MemoryRows.Scalar(source, "SELECT count(*) FROM pickup_assignments")));
            Assert.Null(await MemoryRows.Scalar(source, "SELECT assignment FROM pickup_resumes WHERE id='00000000-0000-4000-8000-0000000000f1'"));
            // The login an adopted standing rule names is deleted: the reference is cleared, the rest of the row stays.
            await MemoryRows.Run(source, "DELETE FROM principals WHERE id=@p", ("p", adopter));
            Assert.Equal("adopted", await MemoryRows.Scalar(source, "SELECT source FROM pickup_policies WHERE adopted_by IS NULL AND revoked_by IS NULL"));
            // A change that is more than a cleared reference is refused, on both kinds of frozen table.
            Assert.Equal("22023", await MemoryRows.Fails(source, "UPDATE pickup_resumes SET assignment=NULL,state='superseded' WHERE id='00000000-0000-4000-8000-0000000000f2'"));
            Assert.Equal("22023", await MemoryRows.Fails(source, "UPDATE pickup_policies SET approval='DEMO changed'"));
            Assert.Equal("22023", await MemoryRows.Fails(source, "UPDATE pickup_capacity SET until=now()"));
        }
        finally { await MemoryRows.DropDatabase(source, name); }
    }

    // ---- the upgrade of an install at migration 104 ----

    static (string Version, string Sql)[] Before105 => [.. Database.Migrations().Where(m => string.CompareOrdinal(m.Version, "Knowledge.Migrations.105") < 0)];
    static (string Version, string Sql) Migration105 => Database.Migrations().Single(m => m.Version.EndsWith("_model_pool.sql", StringComparison.Ordinal));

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

    // An install at 104 as dispatch leaves it paused: a routing note, a live usage limit and an expired one, a worker and a
    // lead moved by confirmed resumes (one still on the model it was moved to, one moved again since), an open lead and its
    // assignment with their models, and resume history of every other kind.
    static async Task<Guid> SeedAt104(NpgsqlDataSource source)
    {
        var config = TestSettings.Use();
        await new Principals(source).Install(config, default);
        var house = await Scoped.Principal(source, "upgrade-house", "harness");
        var store = new MemoryStore(source);
        var note = await store.Create(house, new("DEMO routing\nModel routing v1: {\"coordination\":\"prefer:codex\"}", ["t3-model-routing-v1"], Scope: "shared",
            Project: "agent-handoffs"), MemoryLogins.Mcp, default);
        var ticket = (await store.CreateWork(house, new("DEMO: upgrade work", Project: "upgrade-demo"), "task", "active", null, null, MemoryLogins.Mcp, default)).Write.Id;
        var connection = Guid.NewGuid();
        await MemoryRows.Run(source, """
            INSERT INTO connector_connections(id,connector,origin,subject_id,label,managed_by,mode,account) VALUES(@c,'t3','runtime','household','DEMO T3','rhythm','operate','env-demo-up');
            UPDATE pickup_control SET connection_id=@c,owner='native',mode='paused',supervisors=ARRAY['thread-up-orch'];
            INSERT INTO agent_threads(connection_id,thread_id,project_id,collection,status,provider,model,first_seen_at,observed_at) VALUES
              (@c,'thread-up-worker','proj-up','upgrade-demo','completed','acct-b','model-two',now(),now()),
              (@c,'thread-up-lead','proj-up','upgrade-demo','completed','acct-a','model-one',now(),now()),
              (@c,'thread-up-orch','proj-up','agent-handoffs','completed','acct-b','model-two',now(),now());
            INSERT INTO pickup_leads(id,project,connection_id,title,thread,generation,source,state,provider,model,effort)
              VALUES('00000000-0000-4000-8000-0000000000e1','upgrade-demo',@c,'DEMO lead','thread-up-lead',1,'native','running','acct-a','model-one','high');
            INSERT INTO pickup_assignments(id,item,grant_id,project,revision,lead_id,worker_request,connection_id,worker_thread,generation,source,state,execution,provider,model,effort,step)
              VALUES('00000000-0000-4000-8000-0000000000e2',@t,gen_random_uuid(),'upgrade-demo',1,'00000000-0000-4000-8000-0000000000e1',repeat('e',64),@c,
                'thread-up-worker',1,'native','bound','worker','acct-a','model-one','high','implementation');
            INSERT INTO pickup_capacity(provider,model,until,source_run) VALUES('acct-a','model-one',now()+interval '3 hours','run-up-1'),('acct-a','model-three',now()-interval '1 hour','run-up-0');
            INSERT INTO pickup_resumes(id,connection_id,thread,role,assignment,kind,source_run,rule,provider,model,effort,state,key) VALUES
              ('00000000-0000-4000-8000-0000000000f1',@c,'thread-up-worker','worker','00000000-0000-4000-8000-0000000000e2','usage_limit','run-up-1','prefer:claude','acct-b','model-two','xhigh','confirmed','limit:up-1'),
              ('00000000-0000-4000-8000-0000000000f2',@c,'thread-up-lead','lead',NULL,'usage_limit','run-up-2','prefer:claude','acct-b','model-two','xhigh','confirmed','limit:up-2'),
              ('00000000-0000-4000-8000-0000000000f3',@c,'thread-up-orch','supervisor',NULL,'usage_limit','run-up-3','prefer:claude','acct-b','model-two','high','confirmed','limit:up-3'),
              ('00000000-0000-4000-8000-0000000000f4',@c,'thread-up-worker','worker',NULL,'next_step','run-up-4','prefer:codex','acct-b','model-two','xhigh','confirmed','next:up-4'),
              ('00000000-0000-4000-8000-0000000000f5',@c,'thread-up-lead','lead',NULL,'usage_limit','run-up-5','prefer:claude',NULL,NULL,NULL,'gave_up','limit:up-5');
            """, ("c", connection), ("t", ticket));
        _ = note;
        return connection;
    }

    [PostgresFact] public async Task Migration_105_carries_live_limits_and_displaced_threads_and_says_so()
    {
        var name = "rhythm_test_" + Guid.NewGuid().ToString("N")[..12];
        var source = await MemoryRows.NewDatabase(name);
        try
        {
            await Apply(source, Before105);
            var connection = await SeedAt104(source);
            var notices = new List<string>();
            await Apply(source, [Migration105], notices);
            Assert.Contains("model pool: 1 limits carried, 2 displaced threads carried", notices);
            var limit = await MemoryRows.Scalar(source, "SELECT instance||'/'||model||'/'||until_from||'/'||set_by||'/'||run FROM model_limits WHERE connection_id=@c", ("c", connection));
            Assert.Equal("acct-a/model-one/carried/carried/run-up-1", limit);
            // The worker and the orchestrator are still where a resume put them: away. The lead was moved again since: not carried.
            Assert.Equal("orchestrator:thread-up-orch:acct-b:model-two:high,worker:thread-up-worker:acct-b:model-two:xhigh", await MemoryRows.Scalar(source, """
                SELECT string_agg(role||':'||thread||':'||to_instance||':'||to_model||':'||to_effort,',' ORDER BY role) FROM model_moves
                WHERE why='carried' AND state='done' AND returned_at IS NULL AND from_instance IS NULL
                """));
            // The rest is history: unchanged, and its tables refuse writes; the two-provider rule check is gone.
            Assert.Equal(5L, Convert.ToInt64(await MemoryRows.Scalar(source, "SELECT count(*) FROM pickup_resumes")));
            Assert.Equal("22023", await MemoryRows.Fails(source, "INSERT INTO pickup_capacity(provider,model,until) VALUES('acct-x','model-x',now())"));
            Assert.Equal("22023", await MemoryRows.Fails(source, "UPDATE pickup_resumes SET state='superseded'"));
            Assert.Equal(0L, Convert.ToInt64(await MemoryRows.Scalar(source, "SELECT count(*) FROM pg_constraint WHERE conrelid='pickup_resumes'::regclass AND pg_get_constraintdef(oid) LIKE '%prefer|require%'")));
            // Routing notes are not touched (pins convert turns them into pins); leads and assignments keep their models.
            Assert.Equal(1L, Convert.ToInt64(await MemoryRows.Scalar(source, "SELECT count(*) FROM memories WHERE 't3-model-routing-v1'=ANY(tags)")));
            Assert.Equal("acct-a/model-one/implementation", await MemoryRows.Scalar(source, "SELECT provider||'/'||model||'/'||step FROM pickup_assignments"));
            Assert.Null(await MemoryRows.Scalar(source, "SELECT model_pool FROM pickup_control"));
            // Recorded as applied.
            Assert.Equal(1L, Convert.ToInt64(await MemoryRows.Scalar(source, "SELECT count(*) FROM schema_versions WHERE version LIKE '%.105_model_pool.sql'")));
        }
        finally { await MemoryRows.DropDatabase(source, name); }
    }

    [PostgresFact] public async Task Migration_105_refuses_and_changes_nothing_while_work_is_in_flight_under_the_old_rules()
    {
        var name = "rhythm_test_" + Guid.NewGuid().ToString("N")[..12];
        var source = await MemoryRows.NewDatabase(name);
        try
        {
            await Apply(source, Before105);
            var connection = await SeedAt104(source);
            async Task Refuses(string setup, string undo, string words)
            {
                await MemoryRows.Run(source, setup, ("c", connection));
                var e = await Assert.ThrowsAsync<PostgresException>(() => Apply(source, [Migration105]));
                Assert.Contains(words, e.MessageText);
                Assert.Equal(0L, Convert.ToInt64(await MemoryRows.Scalar(source, "SELECT count(*) FROM schema_versions WHERE version LIKE '%105_model_pool.sql'")));
                Assert.Null(await MemoryRows.Scalar(source, "SELECT to_regclass('model_moves')::text"));
                Assert.Equal(0L, Convert.ToInt64(await MemoryRows.Scalar(source, "SELECT count(*) FROM information_schema.columns WHERE table_name='pickup_control' AND column_name='model_pool'")));
                await MemoryRows.Run(source, undo, ("c", connection));
            }
            await Refuses("UPDATE pickup_control SET mode='on'", "UPDATE pickup_control SET mode='paused'", "Pause dispatch before upgrading");
            await Refuses("UPDATE pickup_resumes SET state='waiting' WHERE id='00000000-0000-4000-8000-0000000000f5'",
                "UPDATE pickup_resumes SET state='gave_up' WHERE id='00000000-0000-4000-8000-0000000000f5'", "A session resume is open");
            await Refuses("INSERT INTO pickup_choice_waits(id,connection_id,actor,project,choice,reason) VALUES(gen_random_uuid(),@c,'thread-up-lead','upgrade-demo','{}','DEMO')",
                "DELETE FROM pickup_choice_waits", "A decision waits for a model");
            await Refuses("UPDATE pickup_leads SET state='launching'", "UPDATE pickup_leads SET state='running'", "A lead is waiting to launch");
            await Refuses("UPDATE pickup_assignments SET state='launched',worker_thread=NULL", "UPDATE pickup_assignments SET state='bound',worker_thread='thread-up-worker'",
                "A worker request was sent on an old target");
            // Settled, it applies.
            await Apply(source, [Migration105]);
            Assert.NotNull(await MemoryRows.Scalar(source, "SELECT to_regclass('model_moves')::text"));
        }
        finally { await MemoryRows.DropDatabase(source, name); }
    }
}
