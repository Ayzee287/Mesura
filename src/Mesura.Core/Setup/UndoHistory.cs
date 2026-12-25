using Mesura.Core.Windows;

namespace Mesura.Core.Setup;

/// <summary>Where the value a change found (its "before") came from, when another recorded run had written it and it was in force then: it isn't one the user set.</summary>
/// <param name="Between">That run wrote it between two sittings of the run being undone.</param>
/// <param name="GoneSince">
/// That run was undone since, and what stood before it (followed further back through runs undone too) is the very value this change wrote: going back to the value found would bring back what is undone, and
/// the setting already is as it was before both.
/// </param>
public sealed record ValueOrigin(bool Between, bool GoneSince);

/// <summary>What the history says about the settings of a run besides its own record: an undo reads it to know where a value it would bring back comes from.</summary>
/// <param name="Origins">The changes of the run whose value from before another run wrote.</param>
/// <param name="LaterPlanSwitches">Power plan switches of runs made since this one began, none of them reversed: the undo of one that is in effect goes back to the plan it left, so that plan must stay.</param>
public sealed record UndoSurroundings(IReadOnlyDictionary<RecordedChange, ValueOrigin> Origins, IReadOnlyList<RecordedChange> LaterPlanSwitches)
{
    public static UndoSurroundings None { get; } = new(new Dictionary<RecordedChange, ValueOrigin>(), []);
}

/// <summary>
/// Which recorded runs a later undo already put back (product quality, Phase 2, MQ-16), so Activity says "put back" instead of "can be undone" on them and
/// offers no Undo that would find nothing. Pure: it reads only the records.
/// <para>
/// An undo puts a run back when it names the run (<see cref="SetupRun.UndoOf"/>, written since) or, for an undo recorded before that, when it holds the exact
/// reverse of every Windows change the run made; it must also have ended well, with nothing left but settings already as before. An undo that was itself
/// undone puts nothing back: the run's values are in place again, so the run's own Undo is offered again. Neither does one from before the run last changed something
/// (<see cref="SetupRun.ChangedUtc"/>): a setup continued after its undo wrote its values again.
/// </para>
/// </summary>
public static class UndoHistory
{
    private static readonly string[] UndoOperations = ["undo", "windows-revert", "config-restore"];

    /// <summary>
    /// For each run that later undos put back completely, the newest of them, by the run's id. A run is looked at in parts, its Windows changes and each app whose files it wrote, because
    /// Backups can put one app's settings back on its own: of each part the newest undo that dealt with it decides, and that undo counts only while the same part of it wasn't undone in turn.
    /// </summary>
    public static IReadOnlyDictionary<string, SetupRun> PutBack(IEnumerable<SetupRun> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);
        var ordered = Ordered(runs);
        var putBack = new Dictionary<string, SetupRun>(StringComparer.Ordinal);
        var back = new HashSet<(string Run, string Part)>();
        for (var i = ordered.Count - 1; i >= 0; i--)   // newest first: whether a later undo was itself undone is known before it is used
        {
            var run = ordered[i];
            var parts = Changed(run).ToList();
            SetupRun? newest = null;
            var open = new HashSet<string>(parts, StringComparer.OrdinalIgnoreCase);   // the parts no undo has decided yet
            for (var j = ordered.Count - 1; j > i && open.Count > 0; j--)
            {
                var undo = ordered[j];
                if (!Undoes(undo, run))
                {
                    continue;
                }

                foreach (var part in open.Where(p => DealtWith(undo, p)).ToList())
                {
                    open.Remove(part);
                    if (Complete(undo, part) && !back.Contains((undo.Id, Key(part))))
                    {
                        back.Add((run.Id, Key(part)));
                        newest ??= undo;
                    }
                }
            }

            if (newest is not null && parts.All(p => back.Contains((run.Id, Key(p)))))
            {
                putBack[run.Id] = newest;
            }
        }

        return putBack;
    }

    /// <summary>
    /// What the recorded runs say about the settings of <paramref name="run"/>. Asked of each change, not of the run it belongs to: a setup of several sittings changed some settings before another run and
    /// some after it, and a run that can never be put back as a whole can still have undone this one change.
    /// </summary>
    public static UndoSurroundings Around(SetupRun run, IReadOnlyList<SetupRun> history)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(history);
        var family = RunJournal.Family(run.Id);
        var ordered = Ordered(history);
        var began = ordered.Where(r => !IsUndo(r) && RunJournal.Family(r.Id) == family).Append(run).Select(r => r.StartedUtc).Min(StringComparer.Ordinal);
        var made = ordered.SelectMany((r, at) => IsUndo(r) ? [] : r.WindowsSteps.SelectMany(s => s.Changes).Select(c => (Change: c, At: at, Time: Written(r, c)))).ToList();
        bool Own(int at) => RunJournal.Family(ordered[at].Id) == family;

        // The recorded change whose value this one, made at that time, found.
        (RecordedChange Change, int At, string Time)? FoundFrom(RecordedChange change, string time) => made
            .Where(o => string.CompareOrdinal(o.Time, time) < 0 && WindowsConfigurator.Setting(o.Change) == WindowsConfigurator.Setting(change) && Same(o.Change.After, change.Before)
                && !Undone(ordered, o.At, o.Change, before: time))
            .OrderByDescending(o => o.Time, StringComparer.Ordinal).Select(o => ((RecordedChange, int, string)?)o).FirstOrDefault();

        Dictionary<RecordedChange, ValueOrigin> origins = [];
        foreach (var change in run.WindowsSteps.SelectMany(s => s.Changes))
        {
            if (FoundFrom(change, Written(run, change)) is not { } writer || Own(writer.At))
            {
                continue;
            }

            var stood = writer;
            var before = change.Before;
            while (Undone(ordered, stood.At, stood.Change))
            {
                before = stood.Change.Before;
                if (FoundFrom(stood.Change, stood.Time) is not { } earlier)
                {
                    break;
                }

                stood = earlier;
            }

            origins[change] = new ValueOrigin(string.CompareOrdinal(writer.Time, began) >= 0, Undone(ordered, writer.At, writer.Change) && Same(before, change.After));
        }

        // A switch its undo found "already as before" can be in effect again since; only one that was really reversed has nothing left to go back to.
        return new UndoSurroundings(origins, [.. made.Where(o => !Own(o.At) && o.Change.Kind == ChangeKind.PowerScheme && string.CompareOrdinal(o.Time, run.StartedUtc) >= 0
            && !Undone(ordered, o.At, o.Change, foundAsBefore: false)).Select(o => o.Change)]);
    }

    private static bool Same(string? one, string? other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    /// <summary>When a change was made, to the sitting: a setup of several sittings keeps the time of each with its changes.</summary>
    private static string Written(SetupRun run, RecordedChange change) => change.WrittenUtc ?? LastChanged(run);

    private static string LastChanged(SetupRun run) => run.ChangedUtc ?? run.FinishedUtc;

    private static List<SetupRun> Ordered(IEnumerable<SetupRun> runs) => [.. runs.OrderBy(r => r.StartedUtc, StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal)];

    /// <param name="foundAsBefore">Whether an undo that found the setting already as before counts.</param>
    /// <param name="before">Only undos begun before this time are looked at: whether the change was still in force then.</param>
    /// <summary>Whether a later undo put this one change of a run back, or found it as before, and wasn't itself undone in that; the newest undo that says anything about it decides.</summary>
    private static bool Undone(List<SetupRun> ordered, int at, RecordedChange change, bool foundAsBefore = true, string? before = null)
    {
        var run = ordered[at];
        for (var i = ordered.Count - 1; i > at; i--)
        {
            var undo = ordered[i];
            var named = undo.UndoOf is not null;
            if ((before is not null && string.CompareOrdinal(undo.StartedUtc, before) >= 0) || (named ? undo.UndoOf != run.Id : !IsUndo(undo)) || string.CompareOrdinal(undo.StartedUtc, Written(run, change)) < 0)
            {
                continue;
            }

            if (undo.WindowsSteps.SelectMany(s => s.Changes).FirstOrDefault(r => Reverses(r, change)) is { } restore)
            {
                return !Undone(ordered, i, restore, foundAsBefore, before);
            }

            if (foundAsBefore && named && undo.WindowsSteps.SelectMany(s => s.Left ?? []).Where(l => string.Equals(l.Target, change.Target, StringComparison.Ordinal)).ToList() is { Count: > 0 } left
                && left.All(l => l.Why == LeftReason.AlreadyBack)) // a run of several sittings can leave one setting for two reasons, and the record doesn't say which change each is about
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The part that stands for a run's Windows changes; every other part is an app's port id.</summary>
    private const string Windows = "";

    /// <summary>Whether a run is itself an undo.</summary>
    internal static bool IsUndo(SetupRun run) => run.UndoOf is not null || UndoOperations.Contains(run.Operation, StringComparer.Ordinal);

    /// <summary>Whether a run changed something an undo can put back.</summary>
    internal static bool CanBePutBack(SetupRun run) => Changed(run).Any();

    private static string Key(string part) => part.ToUpperInvariant();

    private static IEnumerable<string> Changed(SetupRun run) =>
        [.. run.WindowsSteps.Any(w => w.Changes.Count > 0) ? [Windows] : Array.Empty<string>(),
            .. run.Config.Where(c => c.Written.Count > 0).Select(c => c.PortId).Distinct(StringComparer.OrdinalIgnoreCase)];

    private static bool DealtWith(SetupRun undo, string part) => part == Windows ? undo.WindowsSteps.Count > 0 : Of(undo, part).Any();

    private static IEnumerable<ConfigImportOutcome> Of(SetupRun undo, string port) => undo.Config.Where(c => c.PortId.Equals(port, StringComparison.OrdinalIgnoreCase));

    private static bool Undoes(SetupRun undo, SetupRun run)
    {
        if (undo.UndoOf is not null)
        {
            return string.Equals(undo.UndoOf, run.Id, StringComparison.Ordinal) && (run.ChangedUtc is null || string.CompareOrdinal(undo.StartedUtc, run.ChangedUtc) >= 0);
        }

        // An undo recorded before UndoOf existed: only Windows changes can be matched, by their exact reverse.
        if (!UndoOperations.Contains(undo.Operation, StringComparer.Ordinal) || run.Config.Any(c => c.Written.Count > 0)
            || string.CompareOrdinal(undo.StartedUtc, run.FinishedUtc) < 0)
        {
            return false;
        }

        var restores = undo.WindowsSteps.SelectMany(w => w.Changes).ToList();
        return run.WindowsSteps.SelectMany(w => w.Changes).All(change => restores.Any(r => Reverses(r, change)));
    }

    /// <summary>Whether a restore recorded by an undo is the reverse of a change (the undo records each change the other way round).</summary>
    private static bool Reverses(RecordedChange restore, RecordedChange change) =>
        restore.Kind == change.Kind
        && string.Equals(restore.Target, change.Target, StringComparison.Ordinal)
        && string.Equals(restore.Hive, change.Hive, StringComparison.OrdinalIgnoreCase)
        && string.Equals(restore.Path, change.Path, StringComparison.OrdinalIgnoreCase)
        && string.Equals(restore.Name, change.Name, StringComparison.OrdinalIgnoreCase)
        && string.Equals(restore.Scheme, change.Scheme, StringComparison.OrdinalIgnoreCase)
        && restore.Dc == change.Dc
        && (change.Kind == ChangeKind.RegistryToken
            ? string.Equals(restore.TokenBefore, change.TokenAfter, StringComparison.Ordinal) && string.Equals(restore.TokenAfter, change.TokenBefore, StringComparison.Ordinal)
            : string.Equals(restore.Before, change.After, StringComparison.Ordinal) && string.Equals(restore.After, change.Before, StringComparison.Ordinal));

    /// <summary>An undo that ended well for this part of the run and left nothing but settings already as before: nothing of it is left for the run's Undo.</summary>
    private static bool Complete(SetupRun undo, string part) =>
        !undo.WasInterrupted
        && (part == Windows
            ? undo.WindowsSteps.All(w => w.Ok && (w.Left is { } left ? left.All(l => l.Why == LeftReason.AlreadyBack) : w.Status != WindowsOpStatus.RevertSkipped))
            : Of(undo, part).All(c => c.Status is ConfigImportStatus.Applied or ConfigImportStatus.Unchanged));
}
