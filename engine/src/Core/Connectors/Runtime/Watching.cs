namespace Knowledge.Connectors;

// Whether someone is watching Agent Team now (docs/dev/agent-sessions.md, Observing): the time a team or sessions feed was
// last read in full (DashboardFeeds; a launcher card's preview read is no watching). While that was within For, the
// connector loop observes T3 every ConnectorJobs.WatchedEvery between its minute ticks. In memory only: a restart forgets
// it, and the next read sets it again.
public sealed class Watching(TimeProvider? clock = null)
{
    public static readonly TimeSpan For = TimeSpan.FromSeconds(90);
    readonly TimeProvider time = clock ?? TimeProvider.System;
    // UtcTicks of the last read; 0 (the year 1) until the first.
    long at;

    public void Seen() => Interlocked.Exchange(ref at, time.GetUtcNow().UtcTicks);

    public bool Watched => time.GetUtcNow().UtcTicks - Interlocked.Read(ref at) <= For.Ticks;
}
