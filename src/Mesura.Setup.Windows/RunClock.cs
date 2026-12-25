using System.Globalization;
using Mesura.Core.Setup;

namespace Mesura.Setup.Windows;

/// <summary>
/// The clock of a run's later sittings and of its undos (2026-12-25). Which came first, an undo or the values written again, is told by the times in the records, and a PC's clock can go back between
/// two of them (a restart into another system, Windows setting the time right). So time never goes back within one run: what is recorded of it, its interruptions and its undos, is always before now.
/// </summary>
public static class RunClock
{
    /// <summary><paramref name="clock"/>, but never at or before anything recorded of this run.</summary>
    public static Func<DateTimeOffset> After(SetupStore store, string runId, Func<DateTimeOffset> clock)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(clock);
        var family = RunJournal.Family(runId);
        var last = store.ReadRuns()
            .Where(r => RunJournal.Family(r.Id) == family || (r.UndoOf is { } of && RunJournal.Family(of) == family))
            .SelectMany(r => new[] { Time(r.StartedUtc), Time(r.FinishedUtc) })
            .Max();
        return last is not { } floor ? clock : () => clock() is var now && now > floor ? now : floor.AddMilliseconds(1);
    }

    /// <summary>A record's time, or <c>null</c> when it can't be read.</summary>
    internal static DateTimeOffset? Time(string stamp) =>
        DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : null;
}
