using Mesura.Core.Update;

namespace Mesura.Core.Tests.Update;

/// <summary>
/// Product quality, Phase 3 (audit spec 02, MQ-02 client side, MQ-10): Stable is offered Stable releases only; Preview is offered the newer of the Stable and the
/// Preview manifest, each judged under the channel it is signed for, with one replay mark per channel. "Skip" and "remind me later" apply after the choice.
/// </summary>
public sealed class UpdateSelectionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
    private static readonly (byte[] Private, byte[] Public) Keys = UpdateSignature.NewKeyPair();
    private static readonly (byte[] Private, byte[] Public) Stranger = UpdateSignature.NewKeyPair();
    private static readonly string[] Trusted = [Convert.ToBase64String(Keys.Public)];

    private static UpdateManifest Manifest(string channel, string version, long sequence = 100, string sha = "", DateTimeOffset? expires = null) =>
        new(UpdateManifest.CurrentSchema, channel, version, sequence, Now.AddDays(-1), expires ?? Now.AddDays(120),
            new Dictionary<string, string> { ["en"] = "Notes." },
            [new UpdatePackage("msi", "x64", $"https://example.org/Mesura-{version}.msi", sha.Length > 0 ? sha : new string('a', 64), 1234)]);

    /// <summary>One feed judged as the client judges it: under the feed's own name, with that feed's mark, no skip or reminder.</summary>
    private static FeedCheck Judge(string feed, UpdateManifest? manifest, string installed, UpdateMarks? marks = null, byte[]? signWith = null)
    {
        var bytes = manifest!.ToJson();
        var signature = UpdateSignature.Sign(bytes, signWith ?? Keys.Private);
        return new FeedCheck(feed, UpdatePolicy.Evaluate(bytes, signature, Trusted, installed, feed, "x64", Now, UpdateSelection.JudgeState(marks ?? new UpdateMarks(), feed)));
    }

    private static UpdateChoice Offer(string installed, string? stable, string? preview, UpdateState? state = null)
    {
        var checks = new List<FeedCheck>();
        if (stable is not null)
        {
            checks.Add(Judge(UpdateChannels.Stable, Manifest(UpdateChannels.Stable, stable), installed));
        }

        if (preview is not null)
        {
            checks.Add(Judge(UpdateChannels.Preview, Manifest(UpdateChannels.Preview, preview), installed));
        }

        return UpdateSelection.Choose(checks, state ?? new UpdateState(), Now)!;
    }

    // ---- spec 02 §3.2: what each channel is offered ----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("1.0.0", "1.0.0", null, UpdateOutcome.UpToDate, null)]                  // Preview manifest not published: Stable's answer
    [InlineData("1.0.0", "1.0.1", "1.1.0-rc1", UpdateOutcome.Available, "1.1.0-rc1")]    // the preview is newer
    [InlineData("1.1.0-rc1", "1.0.1", "1.1.0-rc1", UpdateOutcome.UpToDate, null)]       // never back to an older Stable
    [InlineData("1.1.0-rc1", "1.1.0", "1.1.0-rc1", UpdateOutcome.Available, "1.1.0")]   // the finished release overtakes its candidate
    [InlineData("1.1.0-rc1", "1.1.0", "1.1.1-rc1", UpdateOutcome.Available, "1.1.1-rc1")]
    [InlineData("1.0.0", "1.2.0", "1.1.0-rc1", UpdateOutcome.Available, "1.2.0")]       // Stable newer than the preview: Stable
    [InlineData("1.0.0", "1.0.0", "1.0.0", UpdateOutcome.UpToDate, null)]                // equal versions everywhere: nothing
    public void A_preview_user_is_offered_the_newest_of_stable_and_preview(string installed, string stable, string? preview, UpdateOutcome outcome, string? offered)
    {
        var choice = Offer(installed, stable, preview);

        Assert.Equal(outcome, choice.Check.Outcome);
        if (offered is not null)
        {
            Assert.Equal(offered, choice.Check.Manifest!.Version);
            Assert.Equal(offered.Contains('-', StringComparison.Ordinal) ? UpdateChannels.Preview : UpdateChannels.Stable, choice.Feed);   // the offered release's channel is known
        }
    }

    [Fact]
    public void A_stable_user_reads_only_stable_and_never_installs_a_prerelease_whatever_a_manifest_says()
    {
        Assert.Equal([UpdateChannels.Stable], UpdateChannels.Feeds(UpdateChannels.Stable));
        Assert.Equal([UpdateChannels.Stable, UpdateChannels.Preview], UpdateChannels.Feeds(UpdateChannels.Preview));

        // A Stable manifest naming a pre-release is refused under its own name (invariant 3).
        var check = Judge(UpdateChannels.Stable, Manifest(UpdateChannels.Stable, "1.1.0-rc1"), "1.0.0");
        Assert.Equal("prerelease-on-stable", check.Check.Reason);

        // A Preview manifest is never taken for Stable: judged as Stable, its channel field refuses it (invariant 2).
        Assert.Equal("channel", Judge(UpdateChannels.Stable, Manifest(UpdateChannels.Preview, "1.1.0-rc1"), "1.0.0").Check.Reason);
        Assert.Equal("channel", Judge(UpdateChannels.Preview, Manifest(UpdateChannels.Stable, "1.0.1"), "1.0.0").Check.Reason);
    }

    // ---- skip and "later" after the choice ---------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Skipping_a_stable_does_not_hide_a_newer_preview_and_skipping_a_preview_does_not_hide_a_stable_fix()
    {
        var skippedStable = Offer("1.0.0", "1.0.1", "1.1.0-rc1", new UpdateState(SkippedVersion: "1.0.1"));
        Assert.Equal((UpdateOutcome.Available, "1.1.0-rc1"), (skippedStable.Check.Outcome, skippedStable.Check.Manifest!.Version));

        // Skipping the preview 1.1.0-rc1 doesn't hide the Stable fix 1.0.1 (spec 02 §3.2, last row).
        var skippedPreview = Offer("1.0.0", "1.0.1", "1.1.0-rc1", new UpdateState(SkippedVersion: "1.1.0-rc1"));
        Assert.Equal((UpdateOutcome.Available, "1.0.1", UpdateChannels.Stable), (skippedPreview.Check.Outcome, skippedPreview.Check.Manifest!.Version, skippedPreview.Feed));

        // With nothing else newer, the skipped preview is "skipped"; skipping a Stable covers the previews below it too.
        Assert.Equal(UpdateOutcome.Skipped, Offer("1.0.0", "1.0.0", "1.1.0-rc1", new UpdateState(SkippedVersion: "1.1.0-rc1")).Check.Outcome);
        Assert.Equal(UpdateOutcome.Skipped, Offer("1.0.0", "1.1.0", "1.1.0-rc1", new UpdateState(SkippedVersion: "1.1.0")).Check.Outcome);

        // A Stable newer than the skipped preview is offered.
        var newerStable = Offer("1.0.0", "1.1.0", "1.1.0-rc1", new UpdateState(SkippedVersion: "1.1.0-rc1"));
        Assert.Equal((UpdateOutcome.Available, "1.1.0", UpdateChannels.Stable), (newerStable.Check.Outcome, newerStable.Check.Manifest!.Version, newerStable.Feed));
    }

    [Fact]
    public void Remind_me_later_postpones_the_chosen_version_and_expires()
    {
        Assert.Equal(UpdateOutcome.Postponed, Offer("1.0.0", "1.0.1", "1.1.0-rc1", new UpdateState(RemindAfterUtc: Now.AddHours(3))).Check.Outcome);
        Assert.Equal(UpdateOutcome.Available, Offer("1.0.0", "1.0.1", "1.1.0-rc1", new UpdateState(RemindAfterUtc: Now.AddHours(-3))).Check.Outcome);
    }

    // ---- refusals of one feed never weaken the other ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_preview_manifest_with_a_bad_signature_or_from_an_unknown_key_is_ignored_and_stable_still_answers()
    {
        var checks = new List<FeedCheck>
        {
            Judge(UpdateChannels.Stable, Manifest(UpdateChannels.Stable, "1.0.1"), "1.0.0"),
            Judge(UpdateChannels.Preview, Manifest(UpdateChannels.Preview, "9.9.9-rc1"), "1.0.0", signWith: Stranger.Private),
        };

        var choice = UpdateSelection.Choose(checks, new UpdateState(), Now)!;

        Assert.Equal("signature", checks[1].Check.Reason);
        Assert.Equal((UpdateOutcome.Available, "1.0.1", UpdateChannels.Stable), (choice.Check.Outcome, choice.Check.Manifest!.Version, choice.Feed));
    }

    [Fact]
    public void When_every_manifest_is_refused_the_refusal_is_reported_and_nothing_is_offered()
    {
        var checks = new List<FeedCheck>
        {
            Judge(UpdateChannels.Stable, Manifest(UpdateChannels.Stable, "1.0.1", expires: Now.AddDays(-1)), "1.0.0"),
            Judge(UpdateChannels.Preview, Manifest(UpdateChannels.Preview, "1.1.0-rc1"), "1.0.0", signWith: Stranger.Private),
        };

        var choice = UpdateSelection.Choose(checks, new UpdateState(), Now)!;

        Assert.Equal(UpdateOutcome.Rejected, choice.Check.Outcome);
        Assert.Equal("expired", choice.Check.Reason);   // Stable's reason
        Assert.Null(UpdateSelection.Choose([], new UpdateState(), Now));
    }

    [Fact]
    public void The_same_version_in_both_manifests_takes_stable_and_notes_a_different_package()
    {
        var same = UpdateSelection.Choose(
            [Judge(UpdateChannels.Stable, Manifest(UpdateChannels.Stable, "1.1.0"), "1.0.0"), Judge(UpdateChannels.Preview, Manifest(UpdateChannels.Preview, "1.1.0"), "1.0.0")],
            new UpdateState(), Now)!;
        Assert.Equal((UpdateChannels.Stable, ""), (same.Feed, same.Note));

        var differs = UpdateSelection.Choose(
            [Judge(UpdateChannels.Stable, Manifest(UpdateChannels.Stable, "1.1.0"), "1.0.0"), Judge(UpdateChannels.Preview, Manifest(UpdateChannels.Preview, "1.1.0", sha: new string('b', 64)), "1.0.0")],
            new UpdateState(), Now)!;
        Assert.Equal(UpdateChannels.Stable, differs.Feed);
        Assert.Equal(new string('a', 64), differs.Check.Package!.Sha256);
        Assert.Contains("different package", differs.Note, StringComparison.Ordinal);
    }

    // ---- replay marks per channel (MQ-10) --------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Switching_from_preview_to_stable_after_a_newer_preview_manifest_still_accepts_the_stable_one()
    {
        // The preview manifest was signed after the latest Stable one; its sequence raised only the Preview mark.
        var marks = new UpdateMarks().Raise(UpdateChannels.Stable, 1_797_000_000).Raise(UpdateChannels.Preview, 1_799_000_000);

        var stable = Judge(UpdateChannels.Stable, Manifest(UpdateChannels.Stable, "1.0.1", sequence: 1_797_500_000), "1.0.0", marks);

        Assert.Equal(UpdateOutcome.Available, stable.Check.Outcome);   // with one shared mark this was "replay" (MQ-10)
    }

    [Fact]
    public void A_replayed_manifest_of_either_channel_is_refused_against_its_own_mark()
    {
        var marks = new UpdateMarks(Stable: 500, Preview: 900);

        Assert.Equal("replay", Judge(UpdateChannels.Stable, Manifest(UpdateChannels.Stable, "1.0.1", sequence: 499), "1.0.0", marks).Check.Reason);
        Assert.Equal("replay", Judge(UpdateChannels.Preview, Manifest(UpdateChannels.Preview, "1.1.0-rc1", sequence: 899), "1.0.0", marks).Check.Reason);
        Assert.Equal(UpdateOutcome.Available, Judge(UpdateChannels.Preview, Manifest(UpdateChannels.Preview, "1.1.0-rc1", sequence: 900), "1.0.0", marks).Check.Outcome);
    }

    [Fact]
    public void Marks_only_rise_and_the_old_shared_mark_goes_once_to_the_channel_selected_now()
    {
        var marks = new UpdateMarks(Stable: 500);
        Assert.Equal(500, marks.Raise(UpdateChannels.Stable, 400).Stable);
        Assert.Equal(600, marks.Raise(UpdateChannels.Stable, 600).Stable);
        Assert.Equal(0, marks.Raise(UpdateChannels.Stable, 600).Preview);

        Assert.Equal(new UpdateMarks(Stable: 700), UpdateMarks.Migrate(0, 0, 700, UpdateChannels.Stable));
        Assert.Equal(new UpdateMarks(Preview: 700), UpdateMarks.Migrate(0, 0, 700, UpdateChannels.Preview));
        Assert.Equal(new UpdateMarks(10, 20), UpdateMarks.Migrate(10, 20, 700, UpdateChannels.Preview));   // already separate: untouched
        Assert.Equal(new UpdateMarks(), UpdateMarks.Migrate(0, 0, 0, UpdateChannels.Stable));
    }

    [Fact]
    public void A_downgrade_is_never_offered_on_either_channel()
    {
        Assert.Equal(UpdateOutcome.UpToDate, Offer("1.2.0", "1.1.0", "1.1.5-rc1").Check.Outcome);
        Assert.Equal(UpdateOutcome.UpToDate, Offer("1.2.0", "1.1.0", null).Check.Outcome);
    }
}
