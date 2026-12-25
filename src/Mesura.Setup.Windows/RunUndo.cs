using Mesura.Core.Apps;
using Mesura.Core.Config;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Setup.Windows.Config;

namespace Mesura.Setup.Windows;

/// <summary>
/// How an undo of a whole run went. <paramref name="Undo"/> is <c>null</c> when there was nothing to put back; the outcomes then say why each part was left. It isn't recorded yet: whoever asked
/// for the undo writes the record.
/// </summary>
public sealed record UndoneRun(SetupRun? Undo, IReadOnlyList<WindowsOpOutcome> Windows, IReadOnlyList<ConfigImportOutcome> Config);

/// <summary>
/// Undo of one recorded run, one implementation for the window and the tests (2026-12-25; before, it lived inside the window and no test could reach it): Windows settings back to their recorded values
/// where they still hold what the run wrote, app settings back from the run's backups. The caller holds the machine-wide write lock.
/// </summary>
public static class RunUndo
{
    public static UndoneRun Run(SetupStore store, WindowsConfigurator windows, SetupRun run, Func<DateTimeOffset> clock,
        Func<ConfigPortDefinition, IReadOnlyList<LocatedConfigFile>>? locate = null, Func<string, bool>? isRunning = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(clock);

        // What a sitting of this run changed and only its journal holds (its record couldn't be written) gets its record now, so it is offered for undo too and this undo isn't taken for all of it. When
        // that doesn't work the journal stays, the summary says so (Summary), and what this record holds is put back all the same.
        _ = RunRecovery.BeforeContinuing(store, RunJournal.Family(run.Id), windows.Check, clock, locate);
        clock = RunClock.After(store, run.Id, clock);
        var started = clock();
        var steps = run.WindowsSteps.Where(s => s.Changes.Count > 0).ToList();
        var config = run.Config.Where(c => c.Written.Count > 0).ToList();
        var operation = steps.Count > 0 && config.Count > 0 ? "undo" : steps.Count > 0 ? "windows-revert" : "config-restore";
        var id = store.NewRunId(started, operation);
        var journal = new RunJournalFile(store, id, operation, started);
        var reverted = steps.Count > 0 ? windows.Revert(steps, journal, UndoHistory.Around(run, store.ReadRuns())) : [];
        var restored = config.Select(c => ConfigCatalog.ById(c.PortId) is { } port
                ? ConfigService.RestoreBackups(port, run.Id, c.Written, store, id, locate, isRunning, journal: journal)
                : new ConfigImportOutcome(c.PortId, c.AppName, ConfigImportStatus.Failed, [], [], [], [], "This app has no configuration support in this build."))
            .ToList();

        var nothing = reverted.All(o => o.Status == WindowsOpStatus.RevertSkipped)
            && restored.All(o => o.Written.Count == 0 && o.Status is ConfigImportStatus.Unchanged or ConfigImportStatus.ChangedSince);
        return new UndoneRun(nothing ? null
            : SetupRun.Create(id, operation, null, SetupRun.Stamp(started), SetupRun.Stamp(clock()), [], restored, reverted, undoOf: run.Id), reverted, restored);
    }

    /// <summary>What may be said of an undo (<see cref="UndoSummary"/>), with everything the history holds of its run: the records, and a journal nobody could make a record of yet.</summary>
    public static UndoSummary Summary(SetupStore store, SetupRun run, SetupRun? undo)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(run);
        return UndoSummary.Of(run, undo, store.ReadRuns(), Unrecorded(store, run));
    }

    /// <summary>Whether a journal of the same run is still there after the undo: changes that are in no record.</summary>
    public static bool Unrecorded(SetupStore store, SetupRun run)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(run);
        return store.HasJournal(RunJournal.Family(run.Id));
    }
}
