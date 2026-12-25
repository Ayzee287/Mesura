using Mesura.Core.Apps;
using Mesura.Core.Nvidia;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Nvidia;
using Mesura.Setup.Windows.Profiles;
using Mesura.Setup.Windows.Workflow;

namespace Mesura.Setup.Tests;

/// <summary>
/// What is left of a setup's original values when it is interrupted, stopped, continued and undone, in any order (2026-12-25). An in-memory registry (<see cref="MemoryRegistry"/>) and a temporary history
/// stand in for the PC; everything between them is the product's own code: the setup, the engine, the journal, the recovery and the undo. "The PC as before" is always compared value by value,
/// never read off a message.
/// </summary>
public sealed class InterruptedSetupTests : IDisposable
{
    private static readonly string[] Four = ["explorer.show-extensions", "explorer.autoplay-off", "explorer.classic-context-menu", "lockscreen.no-spotlight-ads"];

    /// <summary>The four settings that are stored at once and used by Windows only after a restart or a sign-out: the effect Windows reports, what it says while the old value is in use, and an old value.</summary>
    public static TheoryData<string, string, string> Waiting => new()
    {
        { "gpuScheduling", "disabled", "1" },
        { "ntfsLastAccess", "enabled", "2147483650" },
        { "accessibilityHotkeys", "enabled", "126" },
        { "pointerAcceleration", "enabled", "1" },
    };

    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-interrupted-").FullName;
    private readonly MemoryRegistry _pc = new();
    private readonly SetupStore _store;
    private readonly WindowsConfigurator _engine;
    private readonly SetupContext _context;
    private DateTimeOffset _now = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);

    public InterruptedSetupTests()
    {
        _store = new SetupStore(Path.Combine(_dir, "store"));
        _engine = new WindowsConfigurator(_pc, _pc);
        _context = new SetupContext(new AppInstallService(new NoWinget()), AppCatalog.Default, WindowsCatalog.Default, _engine, _store, new NoNvidia(), Clock, ConfigBundle: null, Locate: _ => [], IsRunning: _ => false);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class Crash : Exception;

    private sealed class NoWinget : IWingetRunner
    {
        public bool IsAvailable() => false;

        public WingetRunResult List(AppPackage package) => throw new NotSupportedException();

        public WingetRunResult Upgrade(AppPackage package, Action<string>? onOutput, CancellationToken cancellationToken) => throw new NotSupportedException();

        public WingetRunResult Install(AppPackage package, Action<string>? onOutput, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class NoNvidia : INvidiaTools
    {
        public NvAutomationOutcome AutomateDriver(NvidiaTarget target, string nvCleanstallPath, NvPreflight preflight, Func<NvInstallChecklist, bool> confirmInstall, Action<string> progress,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public string? FindNvCleanstall() => null;

        public string? LaunchNvCleanstall(string path) => throw new NotSupportedException();

        public ProfileInspector? FindProfileInspector() => null;

        public ProfileExport Export(ProfileInspector inspector, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ProfileExport ExportTrusted(ProfileInspector inspector, CancellationToken cancellationToken) => throw new NotSupportedException();

        public string? MergeImport(ProfileInspector inspector, string nipPath, ImportCheck check, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private DateTimeOffset Clock() => _now = _now.AddMinutes(1);

    private static WindowsOperation Op(string id) => WindowsCatalog.Default.ById(id)!;

    private static WindowsOperation WithEffect(string kind) => WindowsCatalog.Default.Operations.First(o => string.Equals(o.Effect?.Kind.ToString(), kind, StringComparison.OrdinalIgnoreCase));

    /// <summary>Gives every value of these operations a value of the user's own.</summary>
    private Dictionary<string, (RegistryKind, string)> UserHas(string value, params string[] ops)
    {
        foreach (var (op, setting) in ops.Select(Op).SelectMany(o => o.Registry.Select(s => (o, s))))
        {
            _pc.Values[MemoryRegistry.Key(setting)] = (setting.Kind, setting.Kind == RegistryKind.DWord || op.Effect is not null ? value : "mine");
        }

        return _pc.Copy();
    }

    private PendingSetup Setup(params string[] ops) =>
        PendingSetup.Create("20261225T090000Z-setup", SetupRun.Stamp(_now), null, "none", [new SetupStep(StepKind.Windows, ops)], null);

    private SetupSitting Sit(PendingSetup setup) => SetupWorkflowRunner.Run(setup, _context, null, TestContext.Current.CancellationToken);

    private PendingSetup Unfinished => SetupWorkflowRunner.Pending(_store)!;

    /// <summary>Mesura dies at a write, as a killed process does: nothing after it runs.</summary>
    private void DieAt(int write, PendingSetup setup)
    {
        var at = _pc.Writes + write;
        _pc.After = n =>
        {
            if (n == at)
            {
                throw new Crash();
            }
        };
        Assert.Throws<Crash>(() => Sit(setup));
        _pc.After = null;
    }

    /// <summary>Cancel pressed while the first setting is written: the step stops after it.</summary>
    private SetupSitting CancelAfterTheFirst(PendingSetup setup)
    {
        using var cancel = new CancellationTokenSource();
        _pc.After = _ => cancel.Cancel();
        var sitting = SetupWorkflowRunner.Run(setup, _context, null, cancel.Token);
        _pc.After = null;
        Assert.Equal(StepState.Pending, sitting.Setup.Next!.State);
        return sitting;
    }

    /// <summary>Mesura starts again: what the dead one left becomes a record.</summary>
    private RecoveryReport Restart()
    {
        var report = RunRecovery.Recover(_store, _engine.Check, (_, _) => false, Clock);
        Assert.Empty(report.Problems);
        return report;
    }

    private SetupRun Record(string id = "20261225T090000Z-setup") => SetupRun.FromJson(_store.ReadRunRecord(id)!);

    /// <summary>Undo of one entry of Activity, recorded as the window records it.</summary>
    private (SetupRun? Undo, IReadOnlyList<WindowsOpOutcome> Windows) Undo(SetupRun run)
    {
        var undone = RunUndo.Run(_store, _engine, run, Clock);
        if (undone.Undo is { } undo)
        {
            _store.WriteRunRecord(undo.Id, undo.ToJson());
        }

        return (undone.Undo, undone.Windows);
    }

    private IReadOnlyList<SetupRun> OfferingUndo()
    {
        var runs = _store.ReadRuns();
        var back = UndoHistory.PutBack(runs);
        return [.. runs.Where(r => r.Operation is not ("undo" or "windows-revert" or "config-restore") && r.WindowsSteps.Any(s => s.Changes.Count > 0) && !back.ContainsKey(r.Id))];
    }

    /// <summary>Undo of every entry that offers it, newest first, as a user would go down the list.</summary>
    private void UndoAll()
    {
        foreach (var run in OfferingUndo())
        {
            Undo(run);
        }
    }

    // ---- not interrupted at all -----------------------------------------------------------------------------------------

    [Fact]
    public void A_setup_that_simply_runs_records_each_change_once_and_its_undo_leaves_nothing_to_explain()
    {
        var original = UserHas("7", Four);
        Sit(Setup(Four));
        var changes = Record().WindowsSteps.SelectMany(w => w.Changes).ToList();
        Assert.Equal(changes.Count, changes.Select(c => c with { WrittenUtc = null }).Distinct().Count());
        Assert.Equal(Four.Sum(id => Op(id).Registry.Count), changes.Count);

        var undone = Undo(Record());
        Assert.Empty(_pc.NotAsIn(original));
        Assert.All(undone.Windows, w => Assert.Empty(w.Left ?? []));
    }

    [Fact]
    public void A_journal_that_outlived_its_record_adds_no_second_entry()
    {
        UserHas("7", Four);
        CancelAfterTheFirst(Setup(Four));
        var journal = Path.Combine(_dir, "store", "history", "20261225T090000Z-setup", "journal.jsonl");
        byte[]? last = null;
        _pc.After = _ => last = File.ReadAllBytes(journal);
        Sit(Unfinished);
        _pc.After = null;
        File.WriteAllBytes(journal, last!); // Mesura died after the record was written and before the journal was removed
        Restart();
        Assert.Single(_store.ReadRuns());
        Assert.False(File.Exists(journal));
    }

    [Fact]
    public void A_change_made_again_after_an_undo_is_not_taken_for_the_one_already_recorded()
    {
        // Stopped, undone, continued while the record can't be written, then the driver step ended: the record now ends after the journal began and still holds only the change that was undone.
        var original = UserHas("7", Four);
        var setup = PendingSetup.Create("20261225T090000Z-setup", SetupRun.Stamp(_now), null, "none", [new SetupStep(StepKind.Windows, Four), new SetupStep(StepKind.NvidiaDriver, [])], null);
        CancelAfterTheFirst(setup);
        UndoAll();
        Assert.Empty(_pc.NotAsIn(original));
        DieAt(1, Unfinished);

        Assert.Null(SetupWorkflowRunner.FinishDriver(Unfinished, _context, "600.00", skipped: false).RecordError);
        Restart();

        UndoAll();
        Assert.Empty(_pc.NotAsIn(original));
    }

    // ---- a PC setup from Backups, stopped with Cancel -------------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_restored_pc_setup_reads_as_done_only_when_nothing_of_it_was_left_out(bool cancelled)
    {
        UserHas("7", Four);
        var file = $$"""{ "kind": "Mesura.SetupProfile", "schemaVersion": 1, "name": "mine", "windows": [{{string.Join(", ", Four.Select(id => $"\"{id}\""))}}] }""";
        var plan = ProfileRunner.Plan(SetupProfile.Parse(file, AppCatalog.Default), _dir, AppCatalog.Default, _context.Installer, TestPlanning.For(_pc, TestPlanning.Desktop()), _store);
        Assert.Equal(4, plan.Windows.Count);
        using var cancel = new CancellationTokenSource();
        _pc.After = _ => { if (cancelled) { cancel.Cancel(); } };

        var run = ProfileRunner.Run(plan, _context.Installer, _store, Clock, null, cancel.Token, _engine);

        var kept = Assert.Single(_store.ReadRuns());
        Assert.Equal(cancelled ? 1 : 4, kept.WindowsSteps.Count);
        Assert.Equal(cancelled ? RunStatus.Stopped : RunStatus.Succeeded, RunFollowUp.Status(kept));
        Assert.Equal(!cancelled, run.Ok);
        Assert.Equal(cancelled, RunFollowUp.For(kept, id => id).Any(f => f.Kind == FollowUpKind.Stopped));
    }

    // ---- interrupted, continued, interrupted again ----------------------------------------------------------------------

    [Fact]
    public void A_setup_interrupted_twice_gives_every_original_value_back()
    {
        var original = UserHas("7", Four);
        DieAt(2, Setup(Four));
        Restart();
        DieAt(1, Unfinished);
        Restart();
        Sit(Unfinished);
        Assert.All(Four, id => Assert.NotEmpty(_pc.NotAsIn(original).Intersect(Op(id).Registry.Select(MemoryRegistry.Key)))); // all four are in place

        // Every changed setting is in some entry, with the value it had before Mesura touched it.
        var kept = _store.ReadRuns().SelectMany(r => r.WindowsSteps).SelectMany(s => s.Changes).ToList();
        Assert.Equal(_pc.NotAsIn(original), kept.Select(c => MemoryRegistry.Key(c.Hive!, c.Path!, c.Name!)).Distinct().Order(StringComparer.Ordinal));
        Assert.All(kept, c => Assert.Equal(original[MemoryRegistry.Key(c.Hive!, c.Path!, c.Name!)].Item2, c.Before));

        UndoAll();
        Assert.Empty(_pc.NotAsIn(original));
        Assert.Empty(OfferingUndo());
    }

    [Fact]
    public void Five_interruptions_in_a_row_lose_nothing()
    {
        string[] five = [.. Four, "privacy.no-advertising-id"];
        var original = UserHas("7", five);
        DieAt(1, Setup(five));
        for (var i = 0; i < 4; i++)
        {
            Restart();
            DieAt(1, Unfinished);
        }

        Assert.Single(Restart().Recovered);
        Assert.Equal(5, _store.ReadRuns().Count);
        UndoAll();
        Assert.Empty(_pc.NotAsIn(original));
    }

    /// <summary>Recovery couldn't run (another Mesura change held the lock) and the user continued: the setup's own first act is to keep what the dead sitting left.</summary>
    [Fact]
    public void A_setup_continued_before_anything_was_recovered_keeps_what_the_dead_sitting_changed()
    {
        var original = UserHas("7", Four);
        DieAt(2, Setup(Four));

        Assert.Null(Sit(Unfinished).SaveError);

        Assert.Empty(_store.ReadJournals());
        UndoAll();
        Assert.Empty(_pc.NotAsIn(original));
    }

    /// <summary>What the dead sitting left can't be put into a record (the folder can't be written): then nothing more is changed, and the journal stays.</summary>
    [Fact]
    public void A_setup_doesnt_continue_over_a_journal_it_cannot_keep()
    {
        UserHas("7", Four);
        DieAt(2, Setup(Four));
        var journal = Assert.Single(_store.ReadJournals()).Text;
        var before = _pc.Copy();
        var blocked = Path.Combine(_store.HistoryFolder, "20261225T090000Z-setup-interrupted");
        File.WriteAllText(blocked, "a file where the folder would be");

        var sitting = Sit(Unfinished);

        Assert.NotNull(sitting.SaveError);
        Assert.Empty(_pc.NotAsIn(before));
        Assert.Equal(journal, Assert.Single(_store.ReadJournals()).Text);
        Assert.Equal(StepState.Pending, Unfinished.Next!.State);

        File.Delete(blocked);
        Assert.Null(Sit(Unfinished).SaveError);
    }

    /// <summary>The step's record couldn't be written, so its journal is all there is; the same Mesura then continues the setup.</summary>
    [Fact]
    public void Changes_that_never_got_into_the_record_survive_a_sitting_that_continues_in_the_same_process()
    {
        var original = UserHas("7", Four);
        var record = Directory.CreateDirectory(Path.Combine(_store.HistoryFolder, "20261225T090000Z-setup", "run.json.mesura-tmp")).FullName; // no file can be written there
        var first = CancelAfterTheFirst(Setup(Four));
        Assert.NotNull(first.RecordError);
        Assert.Null(_store.ReadRunRecord(first.Setup.RunId));
        Directory.Delete(record);

        Sit(Unfinished);

        UndoAll();
        Assert.Empty(_pc.NotAsIn(original));
    }

    [Fact]
    public void Discarding_a_setup_keeps_the_journal_of_a_sitting_nobody_recovered_yet()
    {
        var original = UserHas("7", Four);
        CancelAfterTheFirst(Setup(Four));
        DieAt(1, Unfinished);

        SetupWorkflowRunner.Discard(_store);
        Restart();

        UndoAll();
        Assert.Empty(_pc.NotAsIn(original));
    }

    [Fact]
    public void Ending_the_driver_step_keeps_the_journal_of_a_sitting_nobody_recovered_yet()
    {
        var original = UserHas("7", Four);
        var setup = PendingSetup.Create("20261225T090000Z-setup", SetupRun.Stamp(_now), null, "none", [new SetupStep(StepKind.Windows, Four), new SetupStep(StepKind.NvidiaDriver, [])], null);
        DieAt(2, setup);

        Assert.Null(SetupWorkflowRunner.FinishDriver(Unfinished, _context, "600.00", skipped: false).RecordError);
        Restart();

        UndoAll();
        Assert.Empty(_pc.NotAsIn(original));
    }

    // ---- stopped with Cancel, continued ---------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Waiting))]
    public void A_setting_that_waits_for_a_restart_keeps_its_original_when_a_stopped_setup_continues(string effect, string stillUsed, string mine)
    {
        var op = WithEffect(effect);
        _pc.Effects[effect] = stillUsed;
        var original = UserHas(mine, op.Id, "explorer.show-extensions");
        var first = CancelAfterTheFirst(Setup(op.Id, "explorer.show-extensions"));
        var changes = first.Run.WindowsSteps.Single(s => s.OperationId == op.Id).Changes;
        Assert.NotEmpty(changes);

        Sit(Unfinished);

        var step = Record().WindowsSteps.Single(s => s.OperationId == op.Id);
        Assert.Equal(WindowsOpStatus.Applied, step.Status);
        Assert.Equal(changes, step.Changes); // the same changes, with the time they were made

        // Undone while it still waits for the restart.
        var (undo, windows) = Undo(Record());
        Assert.All(windows, w => Assert.Equal(WindowsOpStatus.Reverted, w.Status));
        Assert.Empty(_pc.NotAsIn(original));
        Assert.Equal(undo!.Id, UndoHistory.PutBack(_store.ReadRuns())[Record().Id].Id);
    }

    [Theory]
    [MemberData(nameof(Waiting))]
    public void The_same_after_two_stops_and_after_the_restart_put_it_in_effect(string effect, string stillUsed, string mine)
    {
        var op = WithEffect(effect);
        _pc.Effects[effect] = stillUsed;
        var original = UserHas(mine, [op.Id, .. Four]);
        CancelAfterTheFirst(Setup([op.Id, .. Four]));
        CancelAfterTheFirst(Unfinished);
        CancelAfterTheFirst(Unfinished);
        _pc.Effects[effect] = stillUsed == "enabled" ? "disabled" : "enabled"; // Windows was restarted
        Sit(Unfinished);

        Assert.Equal(WindowsOpStatus.Applied, Record().WindowsSteps.Single(s => s.OperationId == op.Id).Status);
        Undo(Record());
        Assert.Empty(_pc.NotAsIn(original));
    }

    /// <summary>A setting that failed after it had changed something is retried when the setup continues; whatever the retry says, the first sitting's values stay to be undone.</summary>
    [Fact]
    public void A_retry_that_fails_doesnt_drop_what_the_first_sitting_changed()
    {
        var original = UserHas("7", Four);
        CancelAfterTheFirst(Setup(Four));
        var first = Op(Four[0]).Registry.Select(MemoryRegistry.Key).Single();
        _pc.Values[first] = (RegistryKind.DWord, "5"); // changed by the user meanwhile, and now nobody may write it
        _pc.Refused.Add(Op(Four[0]).Registry.Single().Name);

        Sit(Unfinished);

        var step = Record().WindowsSteps.Single(s => s.OperationId == Four[0]);
        Assert.Equal(WindowsOpStatus.Failed, step.Status);
        Assert.Equal("7", Assert.Single(step.Changes).Before);
        _pc.Refused.Clear();
        _pc.Values[first] = (RegistryKind.DWord, step.Changes[0].After!);
        Undo(Record());
        Assert.Empty(_pc.NotAsIn(original));
    }

    // ---- undone, then continued ------------------------------------------------------------------------------------------

    /// <summary>The undo of the first sitting says nothing about what a later sitting wrote again: Activity must offer the run's Undo again.</summary>
    [Fact]
    public void A_setup_undone_and_then_continued_can_be_undone_again()
    {
        var original = UserHas("7", Four);
        CancelAfterTheFirst(Setup(Four));
        Undo(Record());
        Assert.Empty(_pc.NotAsIn(original));
        Assert.Empty(OfferingUndo());

        Sit(Unfinished);

        Assert.NotEmpty(_pc.NotAsIn(original));
        Assert.Equal(Record().Id, Assert.Single(OfferingUndo()).Id);
        Undo(Record());
        Assert.Empty(_pc.NotAsIn(original));
        Assert.Empty(OfferingUndo());
    }

    [Fact]
    public void A_setup_undone_continued_and_interrupted_keeps_the_values_it_wrote_again()
    {
        var original = UserHas("7", Four);
        CancelAfterTheFirst(Setup(Four));
        Undo(Record());
        DieAt(1, Unfinished); // the same change as the one the record holds, made again

        Restart();

        Assert.NotEmpty(OfferingUndo());
        UndoAll();
        Assert.Empty(_pc.NotAsIn(original));
    }

    // ---- an undo that doesn't go through -----------------------------------------------------------------------------------

    /// <summary>Two ways an undo fails: Windows refuses the write, or takes it and keeps the other value. Neither is recorded as undone, and the next try finishes it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_undo_that_failed_says_so_keeps_the_original_and_works_the_next_time(bool refused)
    {
        var original = UserHas("7", Four);
        Sit(Setup(Four));
        var stuck = Op(Four[1]).Registry[0];
        (refused ? _pc.Refused : _pc.Ignored).Add(stuck.Name);

        var (undo, windows) = Undo(Record());

        Assert.Equal(WindowsOpStatus.Failed, windows.Single(w => w.OperationId == Four[1]).Status);
        Assert.False(undo!.Ok);
        Assert.Equal(UndoVerdict.Partial, UndoSummary.Of(Record(), undo, _store.ReadRuns()).Verdict);
        Assert.Contains(MemoryRegistry.Key(stuck), _pc.NotAsIn(original));
        Assert.DoesNotContain(undo.WindowsSteps.SelectMany(s => s.Changes), c => c.Name == stuck.Name); // the undo claims nothing it didn't see
        Assert.Equal(Record().Id, Assert.Single(OfferingUndo()).Id);

        _pc.Refused.Clear();
        _pc.Ignored.Clear();
        var (again, _) = Undo(Record());
        Assert.Empty(_pc.NotAsIn(original));
        Assert.Equal(UndoVerdict.Done, UndoSummary.Of(Record(), again!, _store.ReadRuns()).Verdict);
        Assert.Empty(OfferingUndo());
    }

    [Fact]
    public void An_undo_that_dies_half_way_can_be_run_again()
    {
        var original = UserHas("7", Four);
        Sit(Setup(Four));
        var at = _pc.Writes + 2;
        _pc.After = n =>
        {
            if (n == at)
            {
                throw new Crash();
            }
        };
        Assert.Throws<Crash>(() => Undo(Record()));
        _pc.After = null;
        Restart();

        Assert.Contains(Record().Id, OfferingUndo().Select(r => r.Id)); // the interrupted undo never counts as done
        Undo(Record());
        Assert.Empty(_pc.NotAsIn(original));
    }

    // ---- what is said ------------------------------------------------------------------------------------------------------

    /// <summary>Undoing one entry of a setup that was interrupted isn't the undo of the setup: the others are named until they are undone too.</summary>
    [Fact]
    public void Undoing_one_entry_of_an_interrupted_setup_says_the_others_are_still_in_place()
    {
        UserHas("7", Four);
        DieAt(2, Setup(Four));
        Restart();
        Sit(Unfinished);
        var entries = OfferingUndo();
        Assert.Equal(2, entries.Count);

        var one = Undo(entries[0]).Undo!;
        var summary = UndoSummary.Of(entries[0], one, _store.ReadRuns());
        Assert.Equal((UndoVerdict.OtherEntries, 1), (summary.Verdict, summary.OtherEntries));

        var two = Undo(entries[1]).Undo!;
        Assert.Equal(UndoVerdict.Done, UndoSummary.Of(entries[1], two, _store.ReadRuns()).Verdict);
    }

    /// <summary>A setting whose value was already stored when the run came to it has no previous value in the record, so its undo can't be called complete.</summary>
    [Fact]
    public void A_setting_the_run_has_no_previous_value_for_is_named_and_the_undo_is_not_called_complete()
    {
        var op = WithEffect("accessibilityHotkeys");
        UserHas("7", "explorer.show-extensions");
        foreach (var setting in op.Registry)
        {
            _pc.Values[MemoryRegistry.Key(setting)] = (setting.Kind, setting.Value); // stored by someone before this run, and not in use yet
        }

        _pc.Effects["accessibilityHotkeys"] = "enabled";
        Sit(Setup(op.Id, "explorer.show-extensions"));

        var undo = Undo(Record()).Undo!;

        var summary = UndoSummary.Of(Record(), undo, _store.ReadRuns());
        Assert.Equal(UndoVerdict.Partial, summary.Verdict);
        Assert.Equal(op.Id, Assert.Single(summary.NoPreviousValue).OperationId);
    }

    // ---- found in the review of the fix (2026-12-25) ---------------------------------------------------------------------

    /// <summary>
    /// The PC's clock went back (a restart into another system) and the setup is interrupted twice after that: until this test both interruptions got the same time, were taken for one, and the
    /// second record was written over the first with the only copy of its original values.
    /// </summary>
    [Fact]
    public void Two_interruptions_while_the_clock_is_behind_keep_a_record_each()
    {
        var original = UserHas("7", Four);
        CancelAfterTheFirst(Setup(Four));
        _now = _now.AddHours(-3);
        DieAt(1, Unfinished);
        Restart();
        DieAt(1, Unfinished);
        Restart();

        var interrupted = _store.ReadRuns().Where(r => r.WasInterrupted).ToList();
        Assert.Equal(2, interrupted.Count);
        Assert.Equal(2, interrupted.Select(r => r.StartedUtc).Distinct().Count());
        UndoAll();
        Assert.Empty(_pc.NotAsIn(original));
        Assert.Empty(OfferingUndo());
    }

    /// <summary>The same interruption looked at twice (Mesura ended between its record and the removal of its journal) stays one record; a second one with other changes never takes its place, whatever the times say.</summary>
    [Fact]
    public void An_interruption_record_is_only_ever_used_again_for_the_same_changes()
    {
        UserHas("7", Four);
        DieAt(2, Setup(Four));
        var journal = Assert.Single(_store.ReadJournals());
        Restart();
        var id = journal.RunId + "-interrupted";
        var first = _store.ReadRunRecord(id);

        _store.AppendJournal(journal.RunId, journal.Text.TrimEnd('\n').Split('\n')[0]);
        foreach (var line in journal.Text.TrimEnd('\n').Split('\n').Skip(1))
        {
            _store.AppendJournal(journal.RunId, line);
        }

        Restart();
        Assert.Equal(first, _store.ReadRunRecord(id));
        Assert.Null(_store.ReadRunRecord(id + "-2"));

        // The same header, another change: a record of its own.
        var other = Op(Four[2]).Registry.Single();
        _pc.Values[MemoryRegistry.Key(other)] = (other.Kind, other.Value);
        _store.AppendJournal(journal.RunId, journal.Text.Split('\n')[0]);
        _store.AppendJournal(journal.RunId, RunJournal.EntryLine(Four[2], "x", Op(Four[2]).Activation,
            new RecordedChange(ChangeKind.Registry, "x", other.Hive, other.Path, other.Name, other.Kind, "mine", other.Value)));
        Restart();
        Assert.Equal(first, _store.ReadRunRecord(id));
        Assert.NotNull(_store.ReadRunRecord(id + "-2"));
    }

    /// <summary>The undo itself runs on a clock that is behind the setup's: it still counts as later than what it put back.</summary>
    [Fact]
    public void An_undo_made_while_the_clock_is_behind_counts()
    {
        var original = UserHas("7", Four);
        CancelAfterTheFirst(Setup(Four));
        Sit(Unfinished);
        _now = _now.AddHours(-3);

        var undo = Undo(Record()).Undo!;

        Assert.Empty(_pc.NotAsIn(original));
        Assert.Equal(undo.Id, UndoHistory.PutBack(_store.ReadRuns())[Record().Id].Id);
        Assert.Empty(OfferingUndo());
    }

    /// <summary>The second sitting's changes are only in its journal (its record couldn't be written) and the user undoes the setup in the same window: that isn't all of it, and it must not be called done.</summary>
    [Fact]
    public void An_undo_isnt_called_complete_while_a_journal_of_the_setup_holds_more()
    {
        var original = UserHas("7", Four);
        CancelAfterTheFirst(Setup(Four));
        var block = Directory.CreateDirectory(Path.Combine(_store.HistoryFolder, "20261225T090000Z-setup", "run.json.mesura-tmp")).FullName;
        Assert.NotNull(Sit(Unfinished).RecordError);
        Directory.Delete(block);

        var undo = Undo(Record()).Undo!;

        Assert.NotEmpty(_pc.NotAsIn(original));
        Assert.NotEqual(UndoVerdict.Done, UndoSummary.Of(Record(), undo, _store.ReadRuns()).Verdict);
        Assert.NotEmpty(OfferingUndo()); // the rest is offered now, without a restart of Mesura
        UndoAll();
        Assert.Empty(_pc.NotAsIn(original));
    }

    /// <summary>The user undid the setup and set a value of their own before going on: the undo brings that value back, and that is all there is to do.</summary>
    [Fact]
    public void An_undo_that_brings_back_the_users_later_value_is_complete()
    {
        UserHas("7", Four);
        CancelAfterTheFirst(Setup(Four));
        var first = MemoryRegistry.Key(Op(Four[0]).Registry.Single());
        _pc.Values[first] = (RegistryKind.DWord, "9");
        var mine = _pc.Copy();
        Sit(Unfinished);

        var undo = Undo(Record()).Undo!;

        Assert.Empty(_pc.NotAsIn(mine));
        Assert.Equal(UndoVerdict.Done, UndoSummary.Of(Record(), undo, _store.ReadRuns()).Verdict);
        Assert.Empty(OfferingUndo());
        Assert.All(Undo(Record()).Windows.SelectMany(w => w.Left ?? []), l => Assert.Equal(LeftReason.AlreadyBack, l.Why)); // asked for once more: nothing is called changed since
    }

    /// <summary>
    /// The same, but the value between the two sittings was written by another recorded run (one of Mesura's power plans over the other, for example), not by the user. Going back to it isn't going back to
    /// before Mesura: the undo mustn't be called complete, and the entry that alone knows the original keeps its Undo.
    /// </summary>
    [Fact]
    public void An_undo_that_brings_back_another_runs_value_isnt_complete()
    {
        UserHas("7", Four);
        CancelAfterTheFirst(Setup(Four));
        var step = Record().WindowsSteps.Single(s => s.OperationId == Four[0]);
        var change = Assert.Single(step.Changes);
        _pc.Values[MemoryRegistry.Key(Op(Four[0]).Registry.Single())] = (RegistryKind.DWord, "9");
        var now = SetupRun.Stamp(Clock());
        var other = SetupRun.Create("20261225T093000Z-windows-apply", "windows-apply", null, now, now, [], [],
            [step with { Changes = [change with { Before = change.After, After = "9" }] }]);
        _store.WriteRunRecord(other.Id, other.ToJson());
        Sit(Unfinished);

        var undo = Undo(Record()).Undo!;

        Assert.Equal("9", _pc.Values[MemoryRegistry.Key(Op(Four[0]).Registry.Single())].Value);
        Assert.Equal(UndoVerdict.Partial, RunUndo.Summary(_store, Record(), undo).Verdict);
        Assert.Contains(undo.WindowsSteps.SelectMany(s => s.Left ?? []), l => l.Why == LeftReason.Changed);
        Assert.Contains(OfferingUndo(), r => r.Id == Record().Id);
        Assert.NotEqual(UndoVerdict.Done, RunUndo.Summary(_store, Record(), Undo(Record()).Undo).Verdict); // nor when asked again
        Assert.Contains(OfferingUndo(), r => r.Id == Record().Id);

        // The way on that Activity offers: the other run undone (it goes back to what the setup had written), then the setup once more. That is the value from before both, not the other run's again.
        Undo(other);
        var last = Undo(Record()).Undo;

        Assert.Equal("7", _pc.Values[MemoryRegistry.Key(Op(Four[0]).Registry.Single())].Value);
        Assert.Equal(UndoVerdict.Done, RunUndo.Summary(_store, Record(), last).Verdict);
        Assert.Empty(OfferingUndo());
    }

    /// <summary>A run from long ago, undone since, once wrote the value the user now set by hand between two sittings: it is still the user's own, and the undo brings it back.</summary>
    [Fact]
    public void An_old_run_that_once_wrote_the_users_value_doesnt_make_it_foreign()
    {
        UserHas("7", Four);
        var first = MemoryRegistry.Key(Op(Four[0]).Registry.Single());
        var made = _engine.Apply([Op(Four[0])], TestContext.Current.CancellationToken, new MemoryJournal2()).Single();
        _engine.Revert([made], new MemoryJournal2());
        var old = SetupRun.Create("20260101T090000Z-windows-apply", "windows-apply", null, "2026-01-01T09:00:00Z", "2026-01-01T09:01:00Z", [], [], [made with { Changes = [made.Changes[0] with { After = "9" }] }]);
        var undone = SetupRun.Create("20260102T090000Z-windows-revert", "windows-revert", null, "2026-01-02T09:00:00Z", "2026-01-02T09:01:00Z", [], [],
            [made with { Status = WindowsOpStatus.Reverted, Changes = [made.Changes[0] with { Before = "9", After = made.Changes[0].Before }] }], undoOf: old.Id);
        _store.WriteRunRecord(old.Id, old.ToJson());
        _store.WriteRunRecord(undone.Id, undone.ToJson());
        CancelAfterTheFirst(Setup(Four));
        _pc.Values[first] = (RegistryKind.DWord, "9");
        Sit(Unfinished);

        var undo = Undo(Record()).Undo;

        Assert.Equal("9", _pc.Values[first].Value);
        Assert.Equal(UndoVerdict.Done, RunUndo.Summary(_store, Record(), undo).Verdict);
    }

    private sealed class MemoryJournal2 : IChangeJournal
    {
        public void Record(string operationId, string operationName, Activation activation, RecordedChange change)
        {
        }
    }

    /// <summary>
    /// A setup that was killed or cancelled, another run that wrote the same setting, and the setup continued: whatever order a user presses the offered Undo buttons in, the values from before all of it come
    /// back, and until then nothing says they have.
    /// </summary>
    [Theory]
    [MemberData(nameof(Orders))]
    public void Whatever_the_order_of_the_undos_the_values_from_before_come_back(bool killed, int turn, bool backwards, string besides)
    {
        var original = UserHas("7", Four);
        if (killed)
        {
            DieAt(1, Setup(Four));
            Restart();
        }
        else
        {
            CancelAfterTheFirst(Setup(Four));
        }

        var step = _store.ReadRuns().Single().WindowsSteps.Single(s => s.OperationId == Four[0]);
        var change = Assert.Single(step.Changes);
        var first = MemoryRegistry.Key(Op(Four[0]).Registry.Single());
        _pc.Values[first] = (RegistryKind.DWord, "9");
        // The other run can also have changed a setting of its own: one its undo brings back, or one that something changed since, so that the run can never be put back as a whole.
        var stray = change with { Target = @"HKCU\Software\Else\Stray", Path = @"Software\Else", Name = "Stray", Before = "1", After = "2" };
        _pc.Values[MemoryRegistry.Key(stray.Hive!, stray.Path!, stray.Name!)] = (RegistryKind.DWord, besides == "changed since" ? "3" : "2");
        original[MemoryRegistry.Key(stray.Hive!, stray.Path!, stray.Name!)] = (RegistryKind.DWord, besides == "changed since" ? "3" : besides == "its own" ? "1" : "2");
        var now = SetupRun.Stamp(Clock());
        List<WindowsOpOutcome> did = [step with { Changes = [change with { Before = change.After, After = "9" }] }];
        if (besides != "nothing")
        {
            did.Add(step with { OperationId = "something.else", Changes = [stray] });
        }

        var other = SetupRun.Create("20261225T093000Z-windows-apply", "windows-apply", null, now, now, [], [], did);
        _store.WriteRunRecord(other.Id, other.ToJson());
        Sit(Unfinished);

        for (var pressed = 0; pressed < 12 && OfferingUndo() is { Count: > 0 } offered; pressed++)
        {
            var run = offered[(backwards ? turn + (11 * pressed) : turn + pressed) % offered.Count];
            var undo = Undo(run).Undo;
            if (run.Id != other.Id && RunUndo.Summary(_store, run, undo).Verdict == UndoVerdict.Done)
            {
                Assert.Empty(_pc.NotAsIn(original));
            }
        }

        Assert.Empty(_pc.NotAsIn(original));
    }

    public static TheoryData<bool, int, bool, string> Orders =>
        [.. from killed in new[] { false, true } from turn in new[] { 0, 1, 2 } from backwards in new[] { false, true } from besides in new[] { "nothing", "its own", "changed since" } select (killed, turn, backwards, besides)];

    /// <summary>A setting that waits for a restart was changed by the interrupted sitting, and that record holds its value from before: the setup's own entry must not say there is none.</summary>
    [Fact]
    public void A_value_from_before_that_is_in_the_interruption_record_isnt_said_to_be_missing()
    {
        var op = WithEffect("accessibilityHotkeys");
        _pc.Effects["accessibilityHotkeys"] = "enabled";
        var original = UserHas("126", op.Id, "explorer.show-extensions");
        DieAt(op.Registry.Count, Setup(op.Id, "explorer.show-extensions"));
        Restart();
        Sit(Unfinished);
        Assert.Empty(Record().WindowsSteps.Single(s => s.OperationId == op.Id).Changes);

        Undo(Record(Record().Id + "-interrupted"));
        var undo = Undo(Record()).Undo!;

        Assert.Empty(_pc.NotAsIn(original));
        var summary = UndoSummary.Of(Record(), undo, _store.ReadRuns());
        Assert.Empty(summary.NoPreviousValue);
        Assert.Equal(UndoVerdict.Done, summary.Verdict);
    }

    // ---- the copies of app settings --------------------------------------------------------------------------------------

    /// <summary>
    /// A run's copy of an app's settings file is the only place the user's own settings are left in. A later sitting of the same run finds the file changed (by the run itself, by the app) and would
    /// have copied that over it (2026-12-25): it refuses instead, and the file stays as it is.
    /// </summary>
    [Fact]
    public void A_runs_copy_of_a_settings_file_is_never_replaced_by_a_later_one()
    {
        var file = Path.Combine(_dir, "Preferences");
        byte[] mine = [.. "mine"u8], written = [.. "written"u8], since = [.. "since"u8];
        File.WriteAllBytes(file, mine);
        var backup = _store.ReplaceAppConfig(file, written, "run", "app.json", expected: mine);
        File.WriteAllBytes(file, since);

        Assert.Throws<IOException>(() => _store.ReplaceAppConfig(file, written, "run", "app.json", expected: since));

        Assert.Equal(mine, File.ReadAllBytes(backup));
        Assert.Equal(since, File.ReadAllBytes(file));

        // The same content again (the first try ended before the file was touched) uses the copy that is there; another run has its own.
        File.WriteAllBytes(file, mine);
        _store.ReplaceAppConfig(file, written, "run", "app.json", expected: mine);
        _store.ReplaceAppConfig(file, since, "another", "app.json", expected: written);
        Assert.Equal(mine, _store.ReadBackupBytes("run", "app.json"));
        Assert.Equal(written, _store.ReadBackupBytes("another", "app.json"));
        Assert.Equal(since, File.ReadAllBytes(file));
    }

    /// <summary>A file that isn't what was read a moment ago is left alone, and so is the run's copy.</summary>
    [Fact]
    public void A_settings_file_changed_meanwhile_leaves_no_copy_and_no_write()
    {
        var file = Path.Combine(_dir, "Preferences");
        File.WriteAllText(file, "changed");

        Assert.Throws<IOException>(() => _store.ReplaceAppConfig(file, [.. "new"u8], "run", "app.json", expected: [.. "read"u8]));

        Assert.Equal("changed", File.ReadAllText(file));
        Assert.Null(_store.ReadBackupBytes("run", "app.json"));
    }
}
