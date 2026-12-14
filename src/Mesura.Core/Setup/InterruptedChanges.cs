using Mesura.Core.Windows;

namespace Mesura.Core.Setup;

/// <summary>What an interrupted run's record holds, for the words the window says about it (1.0 F3, F3-05 corrective).</summary>
public enum InterruptedShape
{
    /// <summary>Only ordinary changes: each was found in place, or holds another value now or couldn't be read (the words from before F3-05).</summary>
    Ordinary,

    /// <summary>Only changes left for undo (<see cref="RecordedChange.LeftForUndo"/>): nothing of the run was found in place.</summary>
    LeftForUndoOnly,

    /// <summary>Both: the ordinary changes are worded as before, the ones left for undo apart from them.</summary>
    Mixed,
}

/// <summary>
/// 1.0 F3 (F3-05 corrective): the changes an interrupted run's record kept, split into the ordinary ones and the ones recovery kept marked
/// <see cref="RecordedChange.LeftForUndo"/> (an AMD Anti-Lag or frame-rate-target write a crash interrupted: its switch reads as before, the settings beside it may not).
/// A change left for undo was <i>not</i> found in place and does <i>not</i> hold the value the run wrote, so the words for ordinary changes ("found in place", "still holds
/// the value the run wrote") must never be said of it; and a switch reading as before is not a restore of its group. Pure: it reads the record only.
/// </summary>
public sealed record InterruptedChanges(int Kept, int LeftForUndo)
{
    /// <summary>The ordinary changes kept (found in place, or another value now, or unreadable).</summary>
    public int Ordinary => Kept - LeftForUndo;

    public InterruptedShape Shape => LeftForUndo == 0 ? InterruptedShape.Ordinary : Ordinary == 0 ? InterruptedShape.LeftForUndoOnly : InterruptedShape.Mixed;

    /// <summary>The kept changes of the records' Windows steps.</summary>
    public static InterruptedChanges Of(IEnumerable<SetupRun> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var changes = records.SelectMany(r => r.WindowsSteps).SelectMany(s => s.Changes).ToList();
        return new InterruptedChanges(changes.Count, changes.Count(c => c.LeftForUndo));
    }

    public static InterruptedChanges Of(SetupRun record) => Of([record]);

    /// <summary>
    /// Whether a step is unfinished: every change it kept is left for undo. Its recorded status (Applied, as recovery records every step of an interrupted apply) must not be
    /// shown as done for it.
    /// </summary>
    public static bool Unfinished(WindowsOpOutcome step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.Changes.Count > 0 && step.Changes.All(c => c.LeftForUndo);
    }
}
