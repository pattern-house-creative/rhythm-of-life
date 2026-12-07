namespace Knowledge.Tests;

// A release ticket's record as the Releases view reads it (docs/dev/agent-team.md, The Releases view): its
// labelled lines, the version its title or Done summary names when no Version line does, a launcher build's version from
// the start of its launcher-apk evidence, and the words Package these files. Every version, commit and ticket is made up.
public sealed class ReleaseRecordTests
{
    [Fact] public void Read_TakesEachLabelledLine_TheLastOfALabel_AndNotesAddUp()
    {
        var f = ReleaseRecord.Read("""
            DEMO release ticket for the garden alpha
            Version: v0.3.0-alpha.2
            Released: 2026-11-30
            Commit: 1a2b3c4d
            Tag: v0.3.0-alpha.2
            CI run: https://example.invalid/demo/actions/runs/42
            Store read-back: not uploaded
            Artifact: demo-garden-0.3.0.zip
            Link: https://example.invalid/demo/releases/tag/v0.3.0-alpha.2
            Notes: Weeding shows the beds in order.
            Note: Watering waits for rain.
            Notes: Weeding shows the beds in order.
            Verification: the release workflow passed on the tag
            [Update 2026-12-01]: Commit: 5e6f7a8b
            """, null);
        Assert.Equal(("0.3.0-alpha.2", (int?)null, "2026-11-30", "5e6f7a8b", "v0.3.0-alpha.2"), (f.Version, f.Code, f.Released, f.Commit, f.Tag));
        Assert.Equal(("https://example.invalid/demo/actions/runs/42", "not uploaded", "demo-garden-0.3.0.zip"), (f.Ci, f.ReadBack, f.Artifact));
        Assert.Equal("https://example.invalid/demo/releases/tag/v0.3.0-alpha.2", f.Link);
        Assert.Equal(["Weeding shows the beds in order.", "Watering waits for rain."], f.Notes);
        Assert.Equal("the release workflow passed on the tag", f.Verification);
    }

    [Fact] public void Read_WithNoVersionLine_TakesTheTitles_ThenTheSummarys_AndLeavesTheRestNull()
    {
        Assert.Equal(("0.22.1", (int?)35), Pick(ReleaseRecord.Read("DEMO Play internal build 0.22.1/code35\nUploaded for testers.", null)));
        Assert.Equal(("0.4.1", (int?)7), Pick(ReleaseRecord.Read("DEMO Play build\nUploaded for testers.", "Shipped v0.4.1 (code 7) to internal testing.")));
        var none = ReleaseRecord.Read("DEMO release with no record yet", null);
        Assert.Equal((null, null, null, null, null), (none.Version, none.Commit, none.Tag, none.Ci, none.Verification));
        Assert.Empty(none.Notes);
        // A Version line that names no version is shown as written.
        Assert.Equal(("the next alpha", (int?)null), Pick(ReleaseRecord.Read("DEMO\nVersion: the next alpha", null)));
        static (string?, int?) Pick(ReleaseFields f) => (f.Version, f.Code);
    }

    [Fact] public void Read_KeepsAtMostEightNotes_AndCutsALongValue()
    {
        var f = ReleaseRecord.Read(string.Join("\n", Enumerable.Range(1, 12).Select(i => $"Notes: DEMO note {i}")) + "\nCommit: " + new string('a', 400), null);
        Assert.Equal(ReleaseRecord.MaxNotes, f.Notes.Count);
        Assert.Equal(ReleaseRecord.MaxValue, f.Commit!.Length);
        Assert.EndsWith("…", f.Commit);
    }

    [Fact] public void ApkVersion_OnlyWhenTheEvidenceStartsWithOne()
    {
        Assert.Equal(("0.1.27", (int?)28), ReleaseRecord.ApkVersion("0.1.27 (code 28) built and installed on the DEMO phone"));
        Assert.Equal(("0.1.28", (int?)29), ReleaseRecord.ApkVersion("  v0.1.28/code 29, signed with the release key"));
        Assert.Equal(("0.1.30", (int?)null), ReleaseRecord.ApkVersion("0.1.30 installed"));
        Assert.Null(ReleaseRecord.ApkVersion("built and installed 0.1.27 on the DEMO phone"));
        Assert.Null(ReleaseRecord.ApkVersion("installed on the DEMO phone"));
    }

    [Fact] public void Words_NameTheTarget_EachTicket_AndThatPublishingWaitsForTheOwner()
    {
        var target = ReleaseRecord.Target("public-github")!;
        var tickets = new[] { Guid.Parse("00000000-0000-4000-8000-000000000001"), Guid.Parse("00000000-0000-4000-8000-000000000002") };
        var words = ReleaseRecord.Words(target, tickets);
        Assert.StartsWith("Release: Public GitHub, 2 tickets waiting to go out\n", words);
        Assert.Equal("Release: Public GitHub, 2 tickets waiting to go out", ReleaseRecord.Title(words));
        Assert.Contains("The press is Good to go for the packaging only", words);
        Assert.Contains("Publishing waits for the owner's explicit approval, asked under Needs you", words);
        Assert.Contains("nothing is pushed, tagged, uploaded or published before it", words);
        Assert.Contains("(tags release and public-release)", words);
        foreach (var t in tickets) Assert.Contains("\n" + t.ToString("D") + "\n", words);
        Assert.Contains("move from public-release-ready to public-release-shipped", words);
        Assert.StartsWith("Release: Public GitHub, 1 ticket waiting", ReleaseRecord.Words(target, [tickets[0]]));
        // The record its version takes reads back through Read once its lines are added.
        Assert.Null(ReleaseRecord.Read(words, null).Version);
        Assert.Empty(ReleaseRecord.Read(words, null).Notes);
    }

    [Fact] public void Targets_PublicGithubQueues_ApkHasNoTicketOfItsOwn_PlayStoreHasNoQueue()
    {
        Assert.Equal(["public-github", "launcher-apk", "play-store"], ReleaseRecord.Targets.Select(t => t.Key));
        Assert.Equal(("public-release", "public-release-ready"), (ReleaseRecord.Target("public-github")!.Tag, ReleaseRecord.Target("public-github")!.Ready));
        Assert.Equal(((string?)null, (string?)null), (ReleaseRecord.Target("launcher-apk")!.Tag, ReleaseRecord.Target("launcher-apk")!.Ready));
        Assert.Equal(("google-play", (string?)null), (ReleaseRecord.Target("play-store")!.Tag, ReleaseRecord.Target("play-store")!.Ready));
        Assert.Null(ReleaseRecord.Target("release"));
    }
}
