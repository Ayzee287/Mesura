namespace Mesura.Core.Update;

/// <summary>
/// The two update channels and the manifests each reads (product quality, Phase 3; audit spec 02). Stable reads only the Stable manifest. Preview reads the Stable
/// manifest and the Preview manifest and is offered the newer of the two, so a Preview user never misses a Stable release. Each manifest is judged under the channel
/// name it is signed with: a Stable manifest is never taken as a Preview one or the other way round.
/// </summary>
public static class UpdateChannels
{
    public const string Stable = "stable";
    public const string Preview = "preview";

    public static bool IsPreview(string channel) => string.Equals(channel, Preview, StringComparison.OrdinalIgnoreCase);

    /// <summary>The manifests a channel reads, Stable first.</summary>
    public static IReadOnlyList<string> Feeds(string channel) => IsPreview(channel) ? [Stable, Preview] : [Stable];
}

/// <summary>
/// The highest manifest sequence accepted so far, per channel (MQ-10): a manifest older than one already accepted <b>from the same channel</b> is a replay and is
/// refused. The two feeds are signed independently, so their sequences are never compared with each other; switching Preview → Stable can't make a valid Stable
/// manifest look like a replay. A mark only ever rises.
/// </summary>
public sealed record UpdateMarks(long Stable = 0, long Preview = 0)
{
    public long For(string feed) => UpdateChannels.IsPreview(feed) ? Preview : Stable;

    public UpdateMarks Raise(string feed, long sequence) => UpdateChannels.IsPreview(feed)
        ? this with { Preview = Math.Max(Preview, sequence) }
        : this with { Stable = Math.Max(Stable, sequence) };

    /// <summary>
    /// The marks of an installation that kept one shared mark (1.0.0 and earlier): the old value goes to the channel selected now, the other starts at 0. The old
    /// value was raised by manifests of the selected channel (or of one selected earlier; then it is at worst too high for this one, which is what every check did
    /// before, and resolves at the next signing). Marks already kept separately are never changed by this.
    /// </summary>
    public static UpdateMarks Migrate(long stable, long preview, long legacy, string selected) =>
        stable == 0 && preview == 0 && legacy > 0 ? new UpdateMarks().Raise(selected, legacy) : new UpdateMarks(stable, preview);
}

/// <summary>One manifest's verdict, with the channel (feed) it came from.</summary>
public sealed record FeedCheck(string Feed, UpdateCheck Check);

/// <summary>What a check offers: the chosen manifest's verdict and feed, and a note for the log (empty when there is nothing to note).</summary>
public sealed record UpdateChoice(string Feed, UpdateCheck Check, string Note);

/// <summary>
/// Chooses what a check offers from the manifests it judged (spec 02 §3.1). Each was judged by <see cref="UpdatePolicy.Evaluate"/> with "skip" and "remind me later"
/// left out; they are applied here, after the choice, so skipping a preview never hides a Stable fix and skipping a Stable never hides a newer preview.
/// </summary>
public static class UpdateSelection
{
    /// <summary>The state to judge one feed's manifest with: that feed's replay mark, and no skip or reminder (they are applied by <see cref="Choose"/>).</summary>
    public static UpdateState JudgeState(UpdateMarks marks, string feed) => new(null, null, marks.For(feed));

    /// <returns>The choice, or <c>null</c> when nothing was judged.</returns>
    public static UpdateChoice? Choose(IReadOnlyList<FeedCheck> checks, UpdateState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(checks);
        ArgumentNullException.ThrowIfNull(state);
        if (checks.Count == 0)
        {
            return null;
        }

        var stableFirst = checks.OrderBy(c => UpdateChannels.IsPreview(c.Feed) ? 1 : 0).ToList();
        var offers = stableFirst.Where(c => c.Check.Outcome == UpdateOutcome.Available && Version(c) is not null).ToList();
        var skipped = state.SkippedVersion is { } s ? AppVersion.TryParse(s) : null;
        var wanted = offers.Where(c => !IsSkipped(Version(c)!, skipped)).ToList();

        if (wanted.Count > 0)
        {
            // The newest version; on a tie Stable is taken (it was listed first and only a strictly newer one replaces it).
            var best = wanted[0];
            foreach (var other in wanted.Skip(1))
            {
                if (Version(other)! > Version(best)!)
                {
                    best = other;
                }
            }

            var note = Tie(wanted, best);
            var outcome = state.RemindAfterUtc is { } remind && remind > now ? UpdateOutcome.Postponed : UpdateOutcome.Available;
            return new UpdateChoice(best.Feed, best.Check with { Outcome = outcome }, note);
        }

        if (offers.Count > 0)
        {
            var newest = offers.OrderByDescending(c => Version(c)).First();
            return new UpdateChoice(newest.Feed, newest.Check with { Outcome = UpdateOutcome.Skipped }, "");
        }

        if (stableFirst.FirstOrDefault(c => c.Check.Outcome == UpdateOutcome.UpToDate) is { } upToDate)
        {
            return new UpdateChoice(upToDate.Feed, upToDate.Check, "");
        }

        var rejected = stableFirst[0];   // every manifest was refused: Stable's reason is reported
        return new UpdateChoice(rejected.Feed, rejected.Check, "");
    }

    /// <summary>
    /// Whether "skip this version" covers a version: everything up to the skipped one, except that skipping a preview never hides a finished release (spec 02 §3.2:
    /// a user who skipped 1.1.0-rc1 is still offered the Stable fix 1.0.1).
    /// </summary>
    private static bool IsSkipped(AppVersion version, AppVersion? skipped) =>
        skipped is not null && version <= skipped && !(skipped.IsPrerelease && !version.IsPrerelease);

    private static AppVersion? Version(FeedCheck c) => c.Check.Manifest is { } m ? AppVersion.TryParse(m.Version) : null;

    /// <summary>Release rule R4: one version, one package. Two manifests naming the same version with different packages are noted; Stable's is used.</summary>
    private static string Tie(IReadOnlyList<FeedCheck> wanted, FeedCheck best)
    {
        var same = wanted.Where(c => !ReferenceEquals(c, best) && Version(c)!.Equals(Version(best))).ToList();
        return same.Any(c => !string.Equals(c.Check.Package?.Sha256, best.Check.Package?.Sha256, StringComparison.OrdinalIgnoreCase))
            ? $"The {string.Join(" and ", same.Select(c => c.Feed))} manifest names a different package for {best.Check.Manifest!.Version}; the {best.Feed} one is used."
            : "";
    }
}
