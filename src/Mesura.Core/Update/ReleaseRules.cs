namespace Mesura.Core.Update;

/// <summary>
/// The publication rules of the two update channels (product quality, Phase 3, MQ-21; audit spec 02 §4), checked before a manifest is published and on what is
/// published. Copies on Preview from 0.4 to 1.0.0 read only <c>update-preview.json</c>, forever, so that file must always exist and name the newest release of
/// either channel. Pure: it reads manifests that were already parsed; signatures are checked elsewhere (<see cref="UpdateSignature"/>).
/// </summary>
public static class ReleaseRules
{
    /// <summary>R5: a manifest is never published, and never left published, with fewer days than this before it expires.</summary>
    public const int MinimumDaysLeft = 90;

    /// <summary>The rules a published pair must keep (R1, R4, R5, and each manifest's own channel).</summary>
    public static IReadOnlyList<string> CheckPair(UpdateManifest? stable, UpdateManifest? preview, DateTimeOffset now)
    {
        var problems = new List<string>();
        if (stable is null)
        {
            problems.Add("update-stable.json is missing: Stable copies get no update (R1).");
        }

        if (preview is null)
        {
            problems.Add("update-preview.json is missing: copies on Preview, including 0.4 to 1.0.0 which read only that file, get no update (R1).");
        }

        foreach (var (manifest, channel) in new[] { (stable, UpdateChannels.Stable), (preview, UpdateChannels.Preview) })
        {
            if (manifest is null)
            {
                continue;
            }

            if (!string.Equals(manifest.Channel, channel, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"update-{channel}.json says channel '{manifest.Channel}'.");
            }

            if (manifest.ExpiresUtc - now < TimeSpan.FromDays(MinimumDaysLeft))
            {
                problems.Add($"update-{channel}.json expires {manifest.ExpiresUtc:yyyy-MM-dd}, less than {MinimumDaysLeft} days from now: re-sign it (R5).");
            }

            if (AppVersion.TryParse(manifest.Version) is null)
            {
                problems.Add($"update-{channel}.json names '{manifest.Version}', which is not a version.");
            }
        }

        if (stable is not null && AppVersion.TryParse(stable.Version) is { IsPrerelease: true })
        {
            problems.Add($"update-stable.json names the pre-release {stable.Version}; Stable copies refuse it.");
        }

        if (stable is not null && preview is not null && AppVersion.TryParse(stable.Version) is { } s && AppVersion.TryParse(preview.Version) is { } p)
        {
            if (p < s)
            {
                problems.Add($"update-preview.json names {preview.Version}, older than Stable {stable.Version}: re-sign it to name {stable.Version}, so copies on Preview that read only this file are offered it (R1).");
            }

            if (p.Equals(s) && !SamePackages(stable, preview))
            {
                problems.Add($"Both manifests name {stable.Version} with different packages (R4: one version, one package).");
            }
        }

        return problems;
    }

    /// <summary>
    /// D-105 (2026-12-18): what is published is signed by a production key, never by the TEST key of the end-to-end runs (which only a test-key build trusts).
    /// The signature is checked against the production keys alone, whatever this build trusts; a test signature is named as such.
    /// </summary>
    public static IReadOnlyList<string> CheckSignature(string name, byte[] manifest, string signature) =>
        CheckSignature(name, manifest, signature, UpdateKeys.Production, UpdateKeys.Test);

    /// <summary>The same with the keys given (tests use stand-in pairs: no real private key is available to them).</summary>
    public static IReadOnlyList<string> CheckSignature(string name, byte[] manifest, string signature, IReadOnlyList<string> production, string test)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(production);
        if (UpdateSignature.Verify(manifest, signature, production))
        {
            return [];
        }

        return UpdateSignature.Verify(manifest, signature, [test])
            ? [$"{name} is signed with the TEST key of the end-to-end runs: a test-signed manifest is never published (D-105). Sign it with the production key."]
            : [$"{name}: its signature verifies against no production key (wrong key, or the file was changed after signing); every copy would refuse it."];
    }

    /// <summary>
    /// The rules a new manifest must keep against what is published now (R2, R4, R5, R6), then the pair it would leave (<see cref="CheckPair"/>): a Stable release
    /// that overtakes the current preview needs the Preview manifest re-signed too.
    /// </summary>
    public static IReadOnlyList<string> CheckCandidate(UpdateManifest candidate, UpdateManifest? stable, UpdateManifest? preview, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var problems = new List<string>();
        var isPreview = UpdateChannels.IsPreview(candidate.Channel);
        var previous = isPreview ? preview : stable;
        if (previous is not null && candidate.Sequence <= previous.Sequence)
        {
            problems.Add($"The new {candidate.Channel} manifest's sequence {candidate.Sequence} isn't above the published one's {previous.Sequence}: copies that saw it would refuse it as a replay (R6).");
        }

        if (isPreview && AppVersion.TryParse(candidate.Version) is { IsPrerelease: true } offered && stable is not null && AppVersion.TryParse(stable.Version) is { } latest && offered <= latest)
        {
            problems.Add($"The preview {candidate.Version} isn't above the latest Stable {stable.Version}: a preview comes after the Stable release it contains (R2).");
        }

        var other = isPreview ? stable : preview;
        if (other is not null && string.Equals(other.Version, candidate.Version, StringComparison.OrdinalIgnoreCase) && !SamePackages(other, candidate))
        {
            problems.Add($"{candidate.Version} is already published on {other.Channel} with a different package (R4: one version, one package).");
        }

        problems.AddRange(CheckPair(isPreview ? stable : candidate, isPreview ? candidate : preview, now));
        return problems;
    }

    private static bool SamePackages(UpdateManifest a, UpdateManifest b) =>
        a.Packages.Count == b.Packages.Count
        && a.Packages.All(x => b.Packages.Any(y => string.Equals(x.Url, y.Url, StringComparison.Ordinal)
            && string.Equals(x.Sha256, y.Sha256, StringComparison.OrdinalIgnoreCase) && x.Size == y.Size
            && string.Equals(x.Architecture, y.Architecture, StringComparison.OrdinalIgnoreCase) && string.Equals(x.Language, y.Language, StringComparison.OrdinalIgnoreCase)));
}
