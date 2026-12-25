using Mesura.Core.Update;

namespace Mesura.Core.Tests.Update;

/// <summary>
/// Product quality, Phase 3 (MQ-21; audit spec 02 §4): the rules a publication must keep so no copy is stranded. Copies on Preview from 0.4 to 1.0.0 read only
/// update-preview.json, so it must exist and name the newest release of either channel (R1); a preview is above the latest Stable (R2); one version, one package
/// (R4); 90 days to expiry (R5); a channel's sequence only rises (R6).
/// </summary>
public sealed class ReleaseRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    private static UpdateManifest M(string channel, string version, long sequence = 100, int days = 180, string sha = "") =>
        new(UpdateManifest.CurrentSchema, channel, version, sequence, Now.AddDays(-1), Now.AddDays(days), new Dictionary<string, string> { ["en"] = "n" },
            [new UpdatePackage("msi", "x64", $"https://example.org/Mesura-{version}.msi", sha.Length > 0 ? sha : new string('a', 64), 1234, "en")]);

    [Fact]
    public void Todays_state_with_no_preview_manifest_breaks_r1()
    {
        var problems = ReleaseRules.CheckPair(M("stable", "1.0.0"), null, Now);

        Assert.Contains(problems, p => p.Contains("update-preview.json is missing", StringComparison.Ordinal) && p.Contains("(R1)", StringComparison.Ordinal));
    }

    [Fact]
    public void A_pair_whose_preview_names_the_newest_release_keeps_the_rules()
    {
        Assert.Empty(ReleaseRules.CheckPair(M("stable", "1.0.0"), M("preview", "1.0.0"), Now));          // the remedy for MQ-02: preview re-signed to name Stable
        Assert.Empty(ReleaseRules.CheckPair(M("stable", "1.0.1"), M("preview", "1.1.0-rc1"), Now));
    }

    [Fact]
    public void A_preview_older_than_stable_a_short_expiry_and_two_packages_for_one_version_are_each_named()
    {
        Assert.Contains(ReleaseRules.CheckPair(M("stable", "1.1.0"), M("preview", "1.1.0-rc1"), Now), p => p.Contains("older than Stable", StringComparison.Ordinal));
        Assert.Contains(ReleaseRules.CheckPair(M("stable", "1.0.0", days: 30), M("preview", "1.0.0"), Now), p => p.Contains("(R5)", StringComparison.Ordinal));
        Assert.Contains(ReleaseRules.CheckPair(M("stable", "1.0.0"), M("preview", "1.0.0", sha: new string('b', 64)), Now), p => p.Contains("(R4", StringComparison.Ordinal));
        Assert.Contains(ReleaseRules.CheckPair(M("stable", "1.1.0-rc1"), M("preview", "1.1.0-rc1"), Now), p => p.Contains("pre-release", StringComparison.Ordinal));
        Assert.Contains(ReleaseRules.CheckPair(M("preview", "1.0.0"), M("preview", "1.0.0"), Now), p => p.Contains("says channel 'preview'", StringComparison.Ordinal));
    }

    [Fact]
    public void A_new_manifest_must_raise_its_channels_sequence_and_a_preview_must_be_above_stable()
    {
        var stable = M("stable", "1.0.1", sequence: 500);
        var preview = M("preview", "1.1.0-rc1", sequence: 600);

        Assert.Contains(ReleaseRules.CheckCandidate(M("preview", "1.1.0-rc2", sequence: 600), stable, preview, Now), p => p.Contains("(R6)", StringComparison.Ordinal));
        Assert.Contains(ReleaseRules.CheckCandidate(M("preview", "1.0.1-rc1", sequence: 700), stable, preview, Now), p => p.Contains("(R2)", StringComparison.Ordinal));
        Assert.Empty(ReleaseRules.CheckCandidate(M("preview", "1.1.0-rc2", sequence: 700), stable, preview, Now));
    }

    [Fact]
    public void A_stable_release_that_overtakes_the_preview_is_flagged_until_the_preview_manifest_is_re_signed()
    {
        var stable = M("stable", "1.0.1", sequence: 500);
        var preview = M("preview", "1.1.0-rc1", sequence: 600);
        var release = M("stable", "1.1.0", sequence: 700);

        Assert.Contains(ReleaseRules.CheckCandidate(release, stable, preview, Now), p => p.Contains("re-sign it to name 1.1.0", StringComparison.Ordinal));
        Assert.Empty(ReleaseRules.CheckCandidate(M("preview", "1.1.0", sequence: 710), release, preview, Now));   // the re-signed preview names the same package
        Assert.Contains(ReleaseRules.CheckCandidate(M("preview", "1.1.0", sequence: 710, sha: new string('c', 64)), release, preview, Now),
            p => p.Contains("different package", StringComparison.Ordinal));
    }
}
