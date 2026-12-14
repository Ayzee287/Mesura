using Mesura.Core.Setup;

namespace Mesura.Core.Windows;

/// <summary>What a drift finding offers (1.0 F1-02; research 11 §6). Only these two, and each is the user's own ordinary step: nothing is changed by the finding.</summary>
public enum DriftOffer
{
    /// <summary>Undo the run that made the change, in Activity (the ordinary undo, with its "changed since" protection).</summary>
    UndoRun,

    /// <summary>Plan the setting again, as an ordinary change with its own confirmation and Undo.</summary>
    Replan,
}

/// <summary>
/// One drift or condition finding: a change Mesura made and still owns, which no longer stands as it was made. Built only from a Mesura record and a fresh reading (<see cref="ChangeDriftModel"/>);
/// never from a reading alone.
/// </summary>
/// <param name="Code">One of the <see cref="DriftFindings"/> codes.</param>
/// <param name="RunId">The run whose record owns the change(s): the run its Undo is offered for.</param>
/// <param name="Drifts">The changes of that run's operation this finding is about, each with where it stands now.</param>
/// <param name="English">The finding in English, for the log, the command line and tests.</param>
public sealed record DriftFinding(string Code, string RunId, DateTimeOffset? RunStarted, string OperationId, IReadOnlyList<ChangeDrift> Drifts, IReadOnlyList<DriftOffer> Offers, string English);

/// <summary>
/// 1.0 F1 (F1-02): the drift and condition findings of research 11 §6 and 07 H.1 #2, from the F0 drift model only (no second classification):
/// <list type="bullet">
/// <item><see cref="LimitMismatch"/>: the frame limit Mesura worked out no longer matches the refresh rate (offers a new plan, or Undo of the set);</item>
/// <item><see cref="SecondDisplay"/>: a second display appeared, so the set's one-display condition no longer holds (offers Undo of the set);</item>
/// <item><see cref="VrrOff"/>: variable refresh was turned off (offers Undo of the set);</item>
/// <item><see cref="ConditionsChanged"/>: another condition of the set no longer holds (offers Undo of the set);</item>
/// <item><see cref="Changed"/>: "Mesura set X, now Y" (offers a new plan; Undo leaves a later value alone);</item>
/// <item><see cref="BackToBefore"/>: back to the value from before, cause unknown (offers a new plan);</item>
/// <item><see cref="LikelyReset"/>: back to the value from before after the same card's driver version changed (offers a new plan).</item>
/// </list>
/// A change is Mesura's only while the newest run that touched its setting is an apply, not an undo: a setting Mesura put back is not Mesura's any more, so it raises nothing. A setting that can't be
/// read, no longer applies or isn't offered raises no finding (it isn't a confirmed condition); it is still shown where drift is shown in detail (Activity). Nothing here writes.
/// </summary>
public static class DriftFindings
{
    public const string LimitMismatch = "drift-limit-mismatch";
    public const string SecondDisplay = "drift-second-display";
    public const string VrrOff = "drift-vrr-off";
    public const string ConditionsChanged = "drift-conditions";
    public const string Changed = "drift-changed";
    public const string BackToBefore = "drift-back";
    public const string LikelyReset = "drift-reset";

    /// <summary>The finding codes, for the window's string tables.</summary>
    public static IReadOnlyList<string> Codes { get; } = [LimitMismatch, SecondDisplay, VrrOff, ConditionsChanged, Changed, BackToBefore, LikelyReset];

    /// <summary>One change Mesura still owns: the newest apply that touched the setting, with its run and operation.</summary>
    public sealed record OwnedChange(SetupRun Run, string OperationId, RecordedChange Change);

    /// <summary>
    /// The GPU settings and Windows graphics tokens Mesura changed and still owns, from the history (any order): for each setting, the newest run that touched it decides. An undo run that touched
    /// it means Mesura put it back, so it is no longer Mesura's.
    /// </summary>
    public static IReadOnlyList<OwnedChange> Owned(IEnumerable<SetupRun> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);
        var latest = new Dictionary<string, (OwnedChange Change, bool Undo, string Order)>(StringComparer.OrdinalIgnoreCase);
        foreach (var run in runs.Where(r => r is not null).OrderBy(r => r.StartedUtc, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal))
        {
            var undo = run.Operation is "windows-revert" or "undo";
            foreach (var step in run.WindowsSteps)
            {
                foreach (var change in step.Changes)
                {
                    if (Key(change) is { } key)
                    {
                        latest[key] = (new OwnedChange(run, step.OperationId, change), undo, run.StartedUtc);
                    }
                }
            }
        }

        return [.. latest.Values.Where(v => !v.Undo).Select(v => v.Change)];
    }

    /// <summary>
    /// The findings for the history, read afresh through <paramref name="reader"/> (an evaluation pass is enough: nothing is written). Several changes of one operation in one run (the variable-refresh
    /// set's two halves) that raise the same finding are one finding.
    /// </summary>
    public static IReadOnlyList<DriftFinding> From(IEnumerable<SetupRun> runs, ISystemReader reader, WindowsCatalog? catalog)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var drifts = Owned(runs).Select(o => (o.Run, o.OperationId, Drift: ChangeDriftModel.Of(o.OperationId, o.Change, reader, catalog))).ToList();
        return Of(drifts.Select(d => (d.Run, d.Drift)));
    }

    /// <summary>The findings from drifts already read (pure): the codes a drift raises, grouped per run, operation and code.</summary>
    public static IReadOnlyList<DriftFinding> Of(IEnumerable<(SetupRun Run, ChangeDrift Drift)> drifts)
    {
        ArgumentNullException.ThrowIfNull(drifts);
        var found = new List<DriftFinding>();
        foreach (var group in drifts
            .SelectMany(d => CodesOf(d.Drift).Select(code => (d.Run, d.Drift, Code: code)))
            .GroupBy(x => (x.Run.Id, x.Drift.OperationId, x.Code)))
        {
            var first = group.First();
            var list = group.Select(g => g.Drift).ToList();
            found.Add(new DriftFinding(first.Code, first.Run.Id, Started(first.Run), first.Drift.OperationId, list, OffersOf(first.Code), English(first.Code, list)));
        }

        return found;
    }

    /// <summary>What a finding offers: Undo of the set while Mesura's value is still in place, a new plan where the value or the conditions call for one. Never anything else.</summary>
    public static IReadOnlyList<DriftOffer> OffersOf(string code) => code switch
    {
        LimitMismatch => [DriftOffer.Replan, DriftOffer.UndoRun],
        SecondDisplay or VrrOff or ConditionsChanged => [DriftOffer.UndoRun],
        _ => [DriftOffer.Replan],
    };

    private static IEnumerable<string> CodesOf(ChangeDrift drift)
    {
        switch (drift.State)
        {
            case DriftState.ConditionsChanged:
                var broken = drift.Broken.Select(c => c.Code).ToList();
                if (broken.Contains(ChangeDrift.ConditionLimitMatches))
                {
                    yield return LimitMismatch;
                }

                if (broken.Contains(ChangeDrift.ConditionSingleDisplay))
                {
                    // With several displays every per-display condition reads false as a consequence (DisplaySync): the second display is the finding, not three.
                    yield return SecondDisplay;
                    break;
                }

                if (broken.Contains(ChangeDrift.ConditionVrrActive))
                {
                    yield return VrrOff;
                }

                if (broken.Any(c => c is ChangeDrift.ConditionOnGamingGpu or ChangeDrift.ConditionHighestRefresh))
                {
                    yield return ConditionsChanged;
                }

                break;
            case DriftState.ChangedExternally:
                yield return Changed;
                break;
            case DriftState.BackToBefore:
                yield return BackToBefore;
                break;
            case DriftState.LikelyReset:
                yield return LikelyReset;
                break;
        }
    }

    private static string English(string code, IReadOnlyList<ChangeDrift> drifts)
    {
        var what = string.Join(", ", drifts.Select(d => d.Change.Target).Distinct());
        var text = code switch
        {
            LimitMismatch => "the frame limit Mesura worked out no longer matches the display's refresh rate now",
            SecondDisplay => "a second display is active now; the set was made for one",
            VrrOff => "variable refresh is off now; the set was made for it on",
            ConditionsChanged => "a condition the set was made under no longer holds",
            Changed => "Mesura set it, and it holds another value now",
            BackToBefore => "it is back to its value from before Mesura's change; what put it back can't be told",
            _ => "it is back to its value from before Mesura's change, and the graphics driver changed since: likely reset by the driver update, though that isn't certain",
        };
        var offers = OffersOf(code).Select(o => o == DriftOffer.UndoRun ? "undo that run in Activity" : "plan it again as an ordinary change");
        return $"{what}: {text}. Nothing is changed on its own; you can {string.Join(" or ", offers)}.";
    }

    private static DateTimeOffset? Started(SetupRun run) =>
        DateTimeOffset.TryParse(run.StartedUtc, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    /// <summary>The setting a change touches: a GPU setting by maker and name, a token by its value and name. Other kinds are not drift findings.</summary>
    private static string? Key(RecordedChange change) => change.Kind switch
    {
        ChangeKind.GpuFeature when change.Name is { Length: > 0 } name => "gpu|" + name,
        ChangeKind.RegistryToken when change.Token is { Length: > 0 } token => $"token|{change.Hive}|{change.Path}|{change.Name}|{token}",
        _ => null,
    };
}
