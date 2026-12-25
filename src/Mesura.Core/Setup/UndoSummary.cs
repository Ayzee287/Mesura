using Mesura.Core.Windows;

namespace Mesura.Core.Setup;

/// <summary>What may be said of an undo as a whole.</summary>
public enum UndoVerdict
{
    /// <summary>A new reading showed every value from before the run, and nothing of the run is left.</summary>
    Done,

    /// <summary>Everything went back, and Windows completes some of it (an optional feature) only at the next restart, so it couldn't be read back yet.</summary>
    AfterRestart,

    /// <summary>What this entry changed is back; the same run was interrupted, and what it changed then is in entries of its own that still offer their undo.</summary>
    OtherEntries,

    /// <summary>Something failed, was left as it is, couldn't be confirmed, or has no previous value in the record.</summary>
    Partial,
}

/// <summary>
/// The one judgement of an undo that the window and the command line both use (2026-12-25): "the previous values are back" is said only when a reading confirmed all of them. Pure: it reads only records.
/// </summary>
/// <param name="NoPreviousValue">
/// Steps of the run that ended as applied without a change recorded: their value was already stored when the run came to them. Mesura has nothing to put back for them, so they stay as they are.
/// </param>
/// <param name="OtherEntries">Records of the same run (its own, or one of an interruption) that still have something to undo.</param>
public sealed record UndoSummary(UndoVerdict Verdict, IReadOnlyList<WindowsOpOutcome> NoPreviousValue, int OtherEntries)
{
    /// <param name="undo">The undo of <paramref name="run"/>, or <c>null</c> when it put nothing back.</param>
    /// <param name="history">The recorded runs; the undo may or may not be among them yet.</param>
    /// <param name="unrecorded">
    /// Whether a journal of the same run is still there: it holds changes that are in no record yet, so nothing can be said to be complete (<see cref="UndoVerdict.Partial"/>).
    /// </param>
    public static UndoSummary Of(SetupRun run, SetupRun? undo, IReadOnlyList<SetupRun> history, bool unrecorded = false)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(history);
        var family = RunJournal.Family(run.Id);
        var elsewhere = history.Where(r => r.Id != run.Id && RunJournal.Family(r.Id) == family).SelectMany(r => r.WindowsSteps).Where(s => s.Changes.Count > 0)
            .Select(s => s.OperationId).ToHashSet(StringComparer.OrdinalIgnoreCase); // changed by an interrupted sitting, whose record holds the value from before
        var noPrevious = UndoHistory.IsUndo(run) ? []
            : run.WindowsSteps.Where(s => s.Status == WindowsOpStatus.Applied && s.Changes.Count == 0 && !elsewhere.Contains(s.OperationId)).ToList();
        var others = Others(run, undo, history);
        var verdict = undo is null || unrecorded || noPrevious.Count > 0 || !AllBack(undo) ? UndoVerdict.Partial
            : others > 0 ? UndoVerdict.OtherEntries
            : FinishesAtRestart(undo) ? UndoVerdict.AfterRestart
            : UndoVerdict.Done;
        return new UndoSummary(verdict, noPrevious, others);
    }

    /// <summary>Whether an undo put something back that Windows completes only at a restart, so no reading confirmed it when the undo was recorded.</summary>
    public static bool FinishesAtRestart(SetupRun undo)
    {
        ArgumentNullException.ThrowIfNull(undo);
        return undo.WindowsSteps.Any(s => s.Changes.Any(c => c.Kind == ChangeKind.Feature));
    }

    private static bool AllBack(SetupRun undo) =>
        undo.WindowsSteps.All(s => s.Ok && (s.Left is { } left ? left.All(l => l.Why == LeftReason.AlreadyBack) : s.Status != WindowsOpStatus.RevertSkipped))
        && undo.Config.All(c => c.Status is ConfigImportStatus.Applied or ConfigImportStatus.Unchanged && !c.NotConfirmed);

    private static int Others(SetupRun run, SetupRun? undo, IReadOnlyList<SetupRun> history)
    {
        var from = RunJournal.Family(run.Id);
        var runs = undo is null || history.Any(r => r.Id == undo.Id) ? history : [.. history, undo];
        var back = UndoHistory.PutBack(runs);
        return runs.Count(r => r.Id != run.Id && RunJournal.Family(r.Id) == from && !UndoHistory.IsUndo(r) && UndoHistory.CanBePutBack(r) && !back.ContainsKey(r.Id));
    }
}
