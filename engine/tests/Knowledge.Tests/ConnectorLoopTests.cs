using Knowledge.Connectors;

namespace Knowledge.Tests;

// The connector loop's clock (ConnectorJobs.Run, docs/dev/agent-sessions.md#observing): each minute its work, an
// observation and dispatch, as before; while someone watches Agent Team (a team or sessions feed read in full within the
// last 90 seconds, Watching), T3 is observed again every 15 seconds between those minutes. Dispatch, listings and
// read-backs stay once a minute, no two observations run at once, and a slow T3 skips a beat rather than holding the
// minute up. No database: the loop's work is stood in for, and its clock moves only when the loop waits or works.
public sealed class ConnectorLoopTests
{
    sealed class Clock : TimeProvider
    {
        public DateTimeOffset At = DateTimeOffset.Parse("2026-11-29T12:00:00Z");
        public override DateTimeOffset GetUtcNow() => At;
    }

    // What the loop did, and when (seconds after it started): "before" (listings, read-backs), "observe" (the minute's
    // observation), "quick" (a pass while watched), "dispatch" (dispatch and health), each with the second it ended.
    sealed record Step(string What, double At, double Ended);

    // Runs the loop for `seconds` of its own clock. took: how long an observation takes, by whether it is quick.
    static async Task<List<Step>> Loop(Clock clock, double seconds, Func<bool> watched, Func<bool, double>? took = null)
    {
        var start = clock.At;
        var steps = new List<Step>();
        var observing = 0;
        double Now() => (clock.At - start).TotalSeconds;
        using var stop = new CancellationTokenSource();
        var loopClock = new ConnectorJobs.LoopClock(() => clock.At, (delay, _) =>
        {
            Assert.True(delay >= TimeSpan.Zero, "the loop waits forward only");
            clock.At += delay;
            if (Now() >= seconds) stop.Cancel();
            return Task.CompletedTask;
        });
        Task Work(string what, double length)
        {
            var at = Now();
            clock.At += TimeSpan.FromSeconds(length);
            steps.Add(new(what, at, Now()));
            return Task.CompletedTask;
        }
        async Task Observe(bool quick)
        {
            // One observation at a time: none starts while another is under way.
            Assert.Equal(1, Interlocked.Increment(ref observing));
            await Task.Yield();
            await Work(quick ? "quick" : "observe", took?.Invoke(quick) ?? 1);
            Interlocked.Decrement(ref observing);
        }
        await ConnectorJobs.Run(() => Work("before", 0), Observe, () => Work("dispatch", 0), watched, loopClock, stop.Token);
        return steps;
    }

    static double[] At(IEnumerable<Step> steps, string what) => [.. steps.Where(s => s.What == what).Select(s => s.At)];

    [Fact] public async Task Watched_T3_is_observed_every_15_seconds_and_dispatch_still_once_a_minute()
    {
        var steps = await Loop(new Clock(), 184, () => true);
        // Each minute: listings and read-backs, the observation (1 second here), dispatch; then three quick passes, 15, 30
        // and 45 seconds after the minute's work ended, and the next minute's work 60 seconds after it, as unwatched.
        Assert.Equal([0, 61, 122, 183], At(steps, "before"));
        Assert.Equal([0, 61, 122, 183], At(steps, "observe"));
        Assert.Equal([1, 62, 123, 184], At(steps, "dispatch"));
        Assert.Equal([16, 31, 46, 77, 92, 107, 138, 153, 168], At(steps, "quick"));
        // No observation overlaps another (the loop asserts it as it runs), and every quick pass ends before the minute's work.
        Assert.All(steps.Where(s => s.What == "quick"), q => Assert.True(At(steps, "before").First(b => b > q.At) >= q.Ended));
    }

    [Fact] public async Task Unwatched_the_loop_is_as_before_one_observation_and_one_dispatch_a_minute()
    {
        var steps = await Loop(new Clock(), 184, () => false);
        Assert.Equal([0, 61, 122, 183], At(steps, "observe"));
        Assert.Equal([1, 62, 123, 184], At(steps, "dispatch"));
        Assert.Empty(At(steps, "quick"));
    }

    [Fact] public async Task One_read_keeps_T3_watched_for_90_seconds_then_the_quick_passes_stop()
    {
        var clock = new Clock();
        var watching = new Watching(clock);
        Assert.False(watching.Watched, "nobody has read Agent Team");
        watching.Seen();
        var steps = await Loop(clock, 244, () => watching.Watched);
        // Read at 0: quick passes at 16, 31 and 46, then 77 (77 seconds after the read); at 92 the read is 92 seconds old.
        Assert.Equal([16, 31, 46, 77], At(steps, "quick"));
        Assert.Equal([1, 62, 123, 184], At(steps, "dispatch"));
        Assert.False(watching.Watched);
        // Another read starts them again at the next beat.
        watching.Seen();
        Assert.True(watching.Watched);
        clock.At += Watching.For;
        Assert.True(watching.Watched, "90 seconds on, still watched");
        clock.At += TimeSpan.FromSeconds(1);
        Assert.False(watching.Watched, "91 seconds on, no longer");
    }

    [Fact] public async Task A_slow_T3_skips_a_beat_and_never_holds_the_minute_up()
    {
        // The minute's observation takes 1 second, a quick pass 20: one quick pass a minute fits, at its first beat; the beat
        // it runs past is skipped, and the last would run into the next minute, so it is skipped too.
        var steps = await Loop(new Clock(), 184, () => true, quick => quick ? 20 : 1);
        Assert.Equal([16, 77, 138], At(steps, "quick"));
        Assert.Equal([0, 61, 122, 183], At(steps, "before"));
        Assert.Equal([1, 62, 123, 184], At(steps, "dispatch"));
        // A minute whose own observation takes 50 seconds leaves no room for any quick pass.
        var slow = await Loop(new Clock(), 300, () => true, _ => 50);
        Assert.Empty(At(slow, "quick"));
        Assert.Equal([50, 160, 270], At(slow, "dispatch"));
    }

    [Fact] public async Task Quick_passes_run_one_after_another_on_their_beats_and_one_longer_than_a_beat_skips_the_next()
    {
        // 14 seconds a pass: each ends before the next beat, so all three run, back to back, and the minute comes on time.
        var fits = await Loop(new Clock(), 123, () => true, quick => quick ? 14 : 1);
        Assert.Equal([16, 31, 46, 77, 92, 107], At(fits, "quick"));
        Assert.Equal([0, 61, 122], At(fits, "before"));
        // 16 seconds: the first runs past the second beat, which is skipped, and the third would run into the minute.
        var over = await Loop(new Clock(), 123, () => true, quick => quick ? 16 : 1);
        Assert.Equal([16, 77], At(over, "quick"));
        Assert.Equal([0, 61, 122], At(over, "before"));
    }
}
