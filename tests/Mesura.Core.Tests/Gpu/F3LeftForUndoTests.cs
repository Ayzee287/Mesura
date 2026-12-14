using System.Text.Json;
using Mesura.Core.GpuControl;
using Mesura.Core.Setup;
using Mesura.Core.Tests.Windows;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.AmdF3;

/// <summary>
/// 1.0 F3 (F3-05) in the engine and the pure rules: an AMD Anti-Lag or frame-rate-target change a crash interrupted, whose switch reads as before while the writer's record is still open, is kept in
/// the interrupted run's record marked left for undo; the engine's Undo reaches the writer's own undo for it (which reads the whole group in a new session) until the writer's record says it is
/// closed; drift words it without a finding. Against the in-memory Windows; the writer and the driver are stand-ins, so this is model validation only, never a hardware validation (OD-5).
/// </summary>
public sealed class F3LeftForUndoTests
{
    private const string Stamp = "2026-12-04T12:00:00.0000000Z";

    private static WindowsOperation AntiLag => WindowsCatalog.Full.ById("gpu.amd-anti-lag-on")!;

    private static FakeWindows Pc() => new() { Gpu = new GpuFeatureReading(GpuAvailability.Available, "AMD Radeon RX 9070 XT", 0, true, false, 0, null, GpuTarget.Gaming) };

    /// <summary>The run dies at the GPU write call (after the journal, before the writer reported anything): the journal holds the change and the switch still reads "off".</summary>
    private static MemoryJournal Crashed(FakeWindows pc, string operation = "windows-apply")
    {
        pc.CrashAtWrite = 1;
        var journal = new MemoryJournal("20261204T120000Z-" + operation, operation);
        Assert.Throws<SimulatedCrash>(() => HeldBackEngine.Unguarded(pc, pc).Apply([AntiLag], TestContext.Current.CancellationToken, journal));
        pc.CrashAtWrite = null;
        Assert.False(pc.Gpu!.Enabled);
        return journal;
    }

    private static SetupRun? Recover(FakeWindows pc, MemoryJournal journal, out RunJournalFindings findings, Func<RecordedChange, bool>? leftForUndo) =>
        RunJournal.Recover(RunJournal.Parse(journal.Text)!, HeldBackEngine.Unguarded(pc, pc).Check, null, Stamp, out findings, leftForUndo);

    private static WindowsOpOutcome Undo(FakeWindows pc, SetupRun run) =>
        HeldBackEngine.Unguarded(pc, pc, WindowsCatalog.Default).Revert(run.WindowsSteps, new MemoryJournal()).Single();

    // ---- recovery ------------------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_crash_before_the_write_finished_keeps_the_change_in_the_interrupted_record_marked_left_for_undo()
    {
        var pc = Pc();
        var journal = Crashed(pc);

        var run = Recover(pc, journal, out var findings, _ => true);

        Assert.NotNull(run);
        Assert.Equal((0, 0, 1), (findings.InPlace, findings.NotMade, findings.Other));
        var step = Assert.Single(run!.WindowsSteps);
        var change = Assert.Single(step.Changes);
        Assert.True(change.LeftForUndo);
        Assert.Equal(("off", "on"), (change.Before, change.After));
        Assert.Contains(RunJournal.LeftForUndoNote, step.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("the others hold another value", step.Detail, StringComparison.Ordinal);   // no false "changed since"
        Assert.True(GpuChangeId.IsValid(change.Path), change.Path);   // the engine's id, journaled before the writer was called
        Assert.Empty(pc.GpuChangeIds);                                  // the process died before the writer reported anything
    }

    [Fact]
    public void Without_the_writers_word_the_change_reading_as_before_is_dropped_as_in_0_8()
    {
        var pc = Pc();
        var journal = Crashed(pc);

        Assert.Null(Recover(pc, journal, out var none, _ => false));
        Assert.Equal(1, none.NotMade);
        Assert.Null(Recover(pc, journal, out var legacy, null));   // a caller that doesn't ask (every path before F3-05) recovers as before
        Assert.Equal(1, legacy.NotMade);
    }

    [Fact]
    public void A_change_in_place_or_holding_a_third_value_is_never_asked_about_or_marked()
    {
        var pc = Pc();
        var journal = Crashed(pc);
        var asked = 0;
        pc.Gpu = pc.Gpu! with { Enabled = true };   // the driver took it after all

        var run = Recover(pc, journal, out var findings, _ => { asked++; return true; });

        Assert.Equal(0, asked);
        Assert.Equal(1, findings.InPlace);
        Assert.False(Assert.Single(run!.WindowsSteps.SelectMany(s => s.Changes)).LeftForUndo);
    }

    [Fact]
    public void An_interrupted_undo_is_recovered_as_before_and_never_marked()
    {
        var pc = Pc();
        var journal = Crashed(pc, "windows-revert");
        var asked = 0;

        Assert.Null(Recover(pc, journal, out var findings, _ => { asked++; return true; }));
        Assert.Equal(0, asked);
        Assert.Equal(1, findings.NotMade);
    }

    [Fact]
    public void The_mark_is_written_only_when_set_so_older_records_keep_their_shape()
    {
        var change = new RecordedChange(ChangeKind.GpuFeature, "x", null, "20261204T1200000000001Z-gpu-antilag", "amd antilag", null, "off", "on");
        var plain = JsonSerializer.Serialize(change);
        var marked = JsonSerializer.Serialize(change with { LeftForUndo = true });

        Assert.DoesNotContain("LeftForUndo", plain, StringComparison.Ordinal);
        Assert.Contains("\"LeftForUndo\":true", marked, StringComparison.Ordinal);
        Assert.True(JsonSerializer.Deserialize<RecordedChange>(marked)!.LeftForUndo);
        Assert.False(JsonSerializer.Deserialize<RecordedChange>(plain)!.LeftForUndo);
    }

    // ---- the engine's undo -----------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Undo_of_a_marked_change_reading_as_before_reaches_the_writers_own_undo()
    {
        var pc = Pc();
        var run = Recover(pc, Crashed(pc), out _, _ => true)!;
        var id = run.WindowsSteps.Single().Changes.Single().Path!;

        var undo = Undo(pc, run);

        Assert.Equal(WindowsOpStatus.Reverted, undo.Status);
        Assert.Equal($"gpu undo {id}", pc.Writes[^1]);
        var restore = Assert.Single(undo.Changes);
        Assert.False(restore.LeftForUndo);                                   // the undo's own record is not a crash-left change
        Assert.Equal(("on", "off"), (restore.Before, restore.After));
        Assert.False(pc.Gpu!.Enabled);
    }

    [Fact]
    public void The_same_change_without_the_mark_keeps_its_old_undo_behaviour()
    {
        var pc = Pc();
        var run = Recover(pc, Crashed(pc), out _, _ => true)!;
        var plain = run.WindowsSteps.Select(s => s with { Changes = [.. s.Changes.Select(c => c with { LeftForUndo = false })] }).ToList();
        var writes = pc.Writes.Count;

        var undo = HeldBackEngine.Unguarded(pc, pc, WindowsCatalog.Default).Revert(plain, new MemoryJournal()).Single();

        Assert.Equal(WindowsOpStatus.RevertSkipped, undo.Status);   // as in 0.8 to 1.0 P7: a switch reading as before is not Mesura's to touch
        Assert.Equal(writes, pc.Writes.Count);
    }

    [Fact]
    public void A_refused_undo_fails_and_a_retry_reaches_the_writer_again()
    {
        var pc = Pc();
        var run = Recover(pc, Crashed(pc), out _, _ => true)!;
        var id = run.WindowsSteps.Single().Changes.Single().Path!;
        pc.GpuUndoRefuses.Add(id);
        pc.GpuOpen[id] = true;

        var refused = Undo(pc, run);

        Assert.Equal(WindowsOpStatus.Failed, refused.Status);
        Assert.False(refused.Ok);
        Assert.Empty(refused.Changes);                                   // nothing claimed as put back
        Assert.Contains("was not put back", refused.Detail, StringComparison.Ordinal);

        pc.GpuUndoRefuses.Clear();
        var retried = Undo(pc, run);                                     // the run's own record is unchanged, so its Undo can run again

        Assert.Equal(WindowsOpStatus.Reverted, retried.Status);
        Assert.Equal(2, pc.Writes.Count(w => w == $"gpu undo {id}"));
    }

    [Fact]
    public void A_second_undo_after_a_confirmed_one_writes_nothing()
    {
        var pc = Pc();
        var run = Recover(pc, Crashed(pc), out _, _ => true)!;
        Assert.Equal(WindowsOpStatus.Reverted, Undo(pc, run).Status);
        var writes = pc.Writes.Count;

        var again = Undo(pc, run);

        Assert.Equal(WindowsOpStatus.RevertSkipped, again.Status);     // the writer's record is closed (Reverted): nothing to undo
        Assert.Equal(writes, pc.Writes.Count);
        Assert.Empty(again.Changes);
    }

    [Fact]
    public void A_writer_record_already_closed_or_a_switch_someone_else_changed_is_left_alone()
    {
        var closed = Pc();
        var run = Recover(closed, Crashed(closed), out _, _ => true)!;
        closed.GpuOpen[run.WindowsSteps.Single().Changes.Single().Path!] = false;   // undone from the command line since
        var writes = closed.Writes.Count;

        Assert.Equal(WindowsOpStatus.RevertSkipped, Undo(closed, run).Status);
        Assert.Equal(writes, closed.Writes.Count);

        // A different Anti-Lag level is still "off" at the switch; a switch turned on by the user since is the run's After, which the ordinary rule undoes; only a third value is someone else's.
        var third = Pc();
        var thirdRun = Recover(third, Crashed(third), out _, _ => true)!;
        third.Gpu = third.Gpu! with { Availability = GpuAvailability.Available, Enabled = null, State = "unknown" };
        var thirdWrites = third.Writes.Count;

        Assert.Equal(WindowsOpStatus.RevertSkipped, Undo(third, thirdRun).Status);
        Assert.Equal(thirdWrites, third.Writes.Count);
    }

    [Fact]
    public void A_switch_that_cannot_be_read_now_goes_to_the_writer_which_reads_it_in_its_own_session()
    {
        var pc = Pc();
        var run = Recover(pc, Crashed(pc), out _, _ => true)!;
        var id = run.WindowsSteps.Single().Changes.Single().Path!;
        pc.Gpu = GpuFeatureReading.None(GpuAvailability.Unreadable, "ADLX did not start.");

        var undo = Undo(pc, run);

        Assert.Contains($"gpu undo {id}", pc.Writes);
        Assert.Equal(WindowsOpStatus.Reverted, undo.Status);
    }

    [Fact]
    public void Recovery_check_is_unchanged_by_the_mark()
    {
        var pc = Pc();
        var change = Recover(pc, Crashed(pc), out _, _ => true)!.WindowsSteps.Single().Changes.Single();

        Assert.Equal(ChangeState.NotMade, HeldBackEngine.Unguarded(pc, pc).Check(change));   // recovery's own rule is not widened: the mark comes only from the writer's record
    }

    // ---- drift -----------------------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Drift_words_a_marked_change_without_a_finding_and_an_unmarked_one_as_before()
    {
        var pc = Pc();
        var run = Recover(pc, Crashed(pc), out _, _ => true)!;
        var writes = pc.WriteCalls;

        var drift = Assert.Single(ChangeDriftModel.ForRun(run, pc, WindowsCatalog.Default));

        Assert.Equal(DriftState.LeftForUndo, drift.State);
        Assert.Equal("Drift.LeftForUndo", ChangeDriftWords.State(drift).Key);
        Assert.Contains("Undo reads them all in a new session", drift.English, StringComparison.Ordinal);
        Assert.Empty(DriftFindings.From([run], pc, WindowsCatalog.Default));   // not a return to the old value, not someone else's change: nothing to act on
        Assert.Equal(writes, pc.WriteCalls);

        var plain = SetupRun.Create(run.Id, run.Operation, null, Stamp, Stamp, [], [],
            [.. run.WindowsSteps.Select(s => s with { Changes = [.. s.Changes.Select(c => c with { LeftForUndo = false })] })]);
        Assert.Equal(DriftState.BackToBefore, Assert.Single(ChangeDriftModel.ForRun(plain, pc, WindowsCatalog.Default)).State);   // the existing rule is not weakened

        pc.Gpu = pc.Gpu! with { Enabled = true };
        Assert.Equal(DriftState.AsSet, Assert.Single(ChangeDriftModel.ForRun(run, pc, WindowsCatalog.Default)).State);           // the mark doesn't hide a switch that reads as written
    }

    // ---- F3-05 corrective: what the window says of an interrupted record -----------------------------------------------------------------------------------------

    [Fact]
    public void A_record_holding_only_a_change_left_for_undo_is_unfinished_and_never_found_in_place()
    {
        var pc = Pc();
        var run = Recover(pc, Crashed(pc), out _, _ => true)!;

        var kept = InterruptedChanges.Of(run);

        Assert.Equal(InterruptedShape.LeftForUndoOnly, kept.Shape);
        Assert.Equal((1, 1, 0), (kept.Kept, kept.LeftForUndo, kept.Ordinary));
        Assert.True(InterruptedChanges.Unfinished(run.WindowsSteps.Single()));              // its recorded status (Applied) is not shown as done
        Assert.Equal(WindowsOpStatus.Applied, run.WindowsSteps.Single().Status);              // the record itself is unchanged: the engine's undo reads it as before
        Assert.True(RunActionsCanUndo(run));                                                  // Undo stays offered
    }

    [Fact]
    public void An_ordinary_interrupted_record_keeps_its_words_and_its_steps_are_not_unfinished()
    {
        var pc = Pc();
        var journal = Crashed(pc);
        pc.Gpu = pc.Gpu! with { Enabled = true };   // in place: the ordinary case
        var run = Recover(pc, journal, out _, _ => true)!;

        var kept = InterruptedChanges.Of(run);

        Assert.Equal(InterruptedShape.Ordinary, kept.Shape);
        Assert.Equal(0, kept.LeftForUndo);
        Assert.False(InterruptedChanges.Unfinished(run.WindowsSteps.Single()));
        Assert.Equal(InterruptedShape.Ordinary, InterruptedChanges.Of([]).Shape);
    }

    [Fact]
    public void A_record_with_both_counts_the_ordinary_changes_apart_from_the_one_left_for_undo()
    {
        var left = new RecordedChange(ChangeKind.GpuFeature, "AMD Radeon RX 9070 XT: Anti-Lag", null, "20261204T1200000000001Z-gpu-antilag", "amd antilag", null, "off", "on", LeftForUndo: true);
        var ordinary = new RecordedChange(ChangeKind.Registry, @"HKCU\Software\X\Y", "HKCU", @"Software\X", "Y", RegistryKind.DWord, "0", "1");
        var steps = new[]
        {
            new WindowsOpOutcome("gpu.amd-anti-lag-on", "Anti-Lag", WindowsOpStatus.Applied, "Interrupted.", Activation.Immediate, [left]),
            new WindowsOpOutcome("explorer.show-extensions", "Extensions", WindowsOpStatus.Applied, "Interrupted.", Activation.Immediate, [ordinary]),
            new WindowsOpOutcome("x.both", "Both", WindowsOpStatus.Applied, "Interrupted.", Activation.Immediate, [left, ordinary]),
        };
        var run = SetupRun.Create("20261204T120000Z-windows-apply-interrupted", "windows-apply", null, Stamp, Stamp, [], [], steps);

        var kept = InterruptedChanges.Of(run);

        Assert.Equal(InterruptedShape.Mixed, kept.Shape);
        Assert.Equal((4, 2, 2), (kept.Kept, kept.LeftForUndo, kept.Ordinary));
        Assert.Equal([true, false, false], steps.Select(InterruptedChanges.Unfinished));   // a step with an ordinary change keeps its ordinary words
    }

    // ---- F3-05 corrective: the title of an interrupted run, from the kinds of what it kept -------------------------------------------------------------------------

    private static readonly RecordedChange GpuChange =
        new(ChangeKind.GpuFeature, "AMD Radeon RX 9070 XT: Anti-Lag", null, "20261204T1200000000001Z-gpu-antilag", "amd antilag", null, "off", "on");

    private static readonly RecordedChange WindowsChange = new(ChangeKind.Registry, @"HKCU\Software\X\Y", "HKCU", @"Software\X", "Y", RegistryKind.DWord, "0", "1");

    private static SetupRun Interrupted(params WindowsOpOutcome[] steps) =>
        SetupRun.Create("20261204T120000Z-windows-apply-interrupted", "windows-apply", null, Stamp, Stamp, [], [], steps);

    private static WindowsOpOutcome Step(string id, params RecordedChange[] changes) => new(id, id, WindowsOpStatus.Applied, "Interrupted.", Activation.Immediate, changes);

    [Fact]
    public void An_interrupted_run_of_windows_settings_only_reads_as_windows()
    {
        var content = RunContent.Of(Interrupted(Step("explorer.show-extensions", WindowsChange), Step("x.two", WindowsChange, WindowsChange)));

        Assert.Equal(RunContentKind.Windows, content.Kind);
        Assert.Equal((2, 0), (content.WindowsSteps, content.GpuSteps));
    }

    [Fact]
    public void An_interrupted_run_of_graphics_driver_changes_only_reads_as_gpu_with_or_without_the_mark()
    {
        var plain = RunContent.Of(Interrupted(Step("gpu.amd-anti-lag-on", GpuChange)));
        var marked = RunContent.Of(Interrupted(Step("gpu.amd-anti-lag-on", GpuChange with { LeftForUndo = true }), Step("gpu.amd-frtc-vrr-cap", GpuChange with { Name = "amd frtc" })));

        Assert.Equal((RunContentKind.Gpu, 0, 1), (plain.Kind, plain.WindowsSteps, plain.GpuSteps));   // the kind comes from the change, not from a mark
        Assert.Equal((RunContentKind.Gpu, 0, 2), (marked.Kind, marked.WindowsSteps, marked.GpuSteps));
    }

    [Fact]
    public void An_interrupted_run_of_both_reads_as_mixed_and_a_step_that_kept_nothing_is_not_counted()
    {
        var steps = Interrupted(Step("gpu.amd-anti-lag-on", GpuChange), Step("explorer.show-extensions", WindowsChange), Step("x.empty"));
        var both = Interrupted(Step("x.both", GpuChange, WindowsChange));

        Assert.Equal((RunContentKind.Mixed, 1, 1), (RunContent.Of(steps).Kind, RunContent.Of(steps).WindowsSteps, RunContent.Of(steps).GpuSteps));
        Assert.Equal(RunContentKind.Mixed, RunContent.Of(both).Kind);
        Assert.Equal(RunContentKind.Windows, RunContent.Of(Interrupted()).Kind);   // nothing kept: the title from before
    }

    [Fact]
    public void A_crash_left_amd_record_reads_as_gpu_from_its_recorded_change()
    {
        var pc = Pc();
        var run = Recover(pc, Crashed(pc), out _, _ => true)!;

        var content = RunContent.Of(run);

        Assert.True(run.WindowsSteps.Single().Changes.Single().LeftForUndo);
        Assert.Equal(ChangeKind.GpuFeature, run.WindowsSteps.Single().Changes.Single().Kind);
        Assert.Equal((RunContentKind.Gpu, 1), (content.Kind, content.GpuSteps));
        Assert.Equal(InterruptedShape.LeftForUndoOnly, InterruptedChanges.Of(run).Shape);   // the earlier corrective fix still holds
    }

    // ---- F3-05 corrective 3: the title of every Windows apply or undo, finished or interrupted (RunTitle) ------------------------------------------------------------

    private static readonly RecordedChange NvidiaChange =
        new(ChangeKind.GpuFeature, "NVIDIA GeForce RTX 4070: Power management mode", null, "20261204T1200000000002Z-gpu-nvidia", "nvidia power-mode", null, "adaptive", "max");

    private static SetupRun Finished(string operation, WindowsOpStatus status, params WindowsOpOutcome[] steps) =>
        SetupRun.Create($"20261204T120000Z-{operation}", operation, null, Stamp, Stamp, [], [], steps.Select(s => s with { Status = status }).ToList());

    private static SetupRun Cut(string operation, params WindowsOpOutcome[] steps) =>
        SetupRun.Create($"20261204T120000Z-{operation}-interrupted", operation, null, Stamp, Stamp, [], [], steps) with { Interrupted = true };   // as RunJournal.Recover writes it

    public static TheoryData<string, string, string, int?> Titles() => new()
    {
        // operation, what the record kept, expected key, expected count
        { "windows-apply", "windows", "Activity.WindowsApplied", 2 },
        { "windows-apply", "amd", "Activity.GpuApplied", 1 },
        { "windows-apply", "nvidia", "Activity.GpuApplied", 1 },
        { "windows-apply", "amd+nvidia", "Activity.GpuApplied", 2 },
        { "windows-apply", "mixed", "Activity.MixedApplied", null },
        { "windows-revert", "windows", "Activity.WindowsReverted", 2 },
        { "windows-revert", "amd", "Activity.GpuReverted", 1 },
        { "windows-revert", "nvidia", "Activity.GpuReverted", 1 },
        { "windows-revert", "mixed", "Activity.MixedReverted", null },
    };

    private static WindowsOpOutcome[] Kept(string what) => what switch
    {
        "windows" => [Step("explorer.show-extensions", WindowsChange), Step("x.two", WindowsChange)],
        "amd" => [Step("gpu.amd-anti-lag-on", GpuChange)],
        "nvidia" => [Step("gpu.nvidia-power-max", NvidiaChange)],
        "amd+nvidia" => [Step("gpu.amd-anti-lag-on", GpuChange), Step("gpu.nvidia-power-max", NvidiaChange)],
        "mixed" => [Step("gpu.amd-anti-lag-on", GpuChange), Step("gpu.nvidia-power-max", NvidiaChange), Step("explorer.show-extensions", WindowsChange)],
        _ => throw new ArgumentOutOfRangeException(nameof(what)),
    };

    [Theory]
    [MemberData(nameof(Titles))]
    public void A_finished_run_is_titled_by_the_kinds_of_what_it_kept(string operation, string what, string key, int? count)
    {
        var run = Finished(operation, operation == "windows-apply" ? WindowsOpStatus.Applied : WindowsOpStatus.Reverted, Kept(what));

        Assert.False(run.WasInterrupted);
        Assert.Equal(new RunTitle(key, count), RunTitle.For(run));
    }

    [Theory]
    [InlineData("windows-apply", "windows", "Activity.WindowsApplied", 2)]        // Windows only: the title from before, interrupted or not
    [InlineData("windows-apply", "amd", "Activity.InterruptedGpu", 1)]
    [InlineData("windows-apply", "nvidia", "Activity.InterruptedGpu", 1)]
    [InlineData("windows-apply", "mixed", "Activity.InterruptedMixed", null)]
    [InlineData("windows-revert", "amd", "Activity.InterruptedGpuUndo", 1)]
    [InlineData("windows-revert", "nvidia", "Activity.InterruptedGpuUndo", 1)]
    [InlineData("windows-revert", "mixed", "Activity.InterruptedMixedUndo", null)]
    public void An_interrupted_run_keeps_its_unfinished_title(string operation, string what, string key, int? count)
    {
        var run = Cut(operation, Kept(what));

        Assert.True(run.WasInterrupted);
        Assert.Equal(new RunTitle(key, count), RunTitle.For(run));
    }

    [Fact]
    public void The_title_never_reads_a_mark_or_the_status_and_a_crash_left_record_is_still_gpu()
    {
        var marked = Finished("windows-apply", WindowsOpStatus.Applied, Step("gpu.amd-anti-lag-on", GpuChange with { LeftForUndo = true }));
        var pc = Pc();
        var crashLeft = Recover(pc, Crashed(pc), out _, _ => true)!;

        Assert.Equal(new RunTitle("Activity.GpuApplied", 1), RunTitle.For(marked));
        Assert.Equal(new RunTitle("Activity.InterruptedGpu", 1), RunTitle.For(crashLeft));
        // A failed attempt that kept nothing has no change to name, so it keeps the attempt's title; other operations are not this title's business.
        Assert.Equal(new RunTitle("Activity.WindowsTried", 1), RunTitle.For(Finished("windows-apply", WindowsOpStatus.Failed, Step("gpu.amd-anti-lag-on"))));
        Assert.Null(RunTitle.For(SetupRun.Create("20261204T120000Z-apps-install", "apps-install", null, Stamp, Stamp, [], [], [])));
    }

    [Fact]
    public void Every_key_a_title_can_take_is_listed()
    {
        var produced = new HashSet<string>();
        foreach (var operation in new[] { "windows-apply", "windows-revert" })
        {
            foreach (var what in new[] { "windows", "amd", "nvidia", "mixed" })
            {
                produced.Add(RunTitle.For(Finished(operation, operation == "windows-apply" ? WindowsOpStatus.Applied : WindowsOpStatus.Reverted, Kept(what)))!.Key);
                produced.Add(RunTitle.For(Cut(operation, Kept(what)))!.Key);
            }
        }

        produced.Add(RunTitle.For(Finished("windows-apply", WindowsOpStatus.Failed, Step("x.none")))!.Key);
        Assert.Equal(produced.Order(), RunTitle.All.Select(t => t.Key).Order());
    }

    /// <summary>The window's rule (RunActions.CanUndo, App): any Windows step with a change.</summary>
    private static bool RunActionsCanUndo(SetupRun run) => run.WindowsSteps.Any(w => w.Changes.Count > 0) || run.Config.Any(c => c.Written.Count > 0);

    // ---- the window's wording of an undo the writer didn't confirm ---------------------------------------------------------------------------------------------

    private static GpuChangeRecord Record(GpuFeature feature, GpuChangeStatus status, GpuFeatureState before, GpuFeatureState? after,
        Dictionary<string, GpuFeatureState> relatedBefore, Dictionary<string, GpuFeatureState>? relatedAfter) =>
        new("20261204T1200000000001Z-gpu-antilag", DateTimeOffset.UnixEpoch, "AMD", feature, "AMD Radeon RX 9070 XT", 1, null, null, true, before, relatedBefore, status, null, after, relatedAfter);

    [Fact]
    public void Gaps_name_each_member_that_differs_or_was_not_read_and_nothing_for_a_confirmed_undo()
    {
        var before = new Dictionary<string, GpuFeatureState>
        {
            ["Chill"] = new(true, true),
            ["Boost"] = new(true, false),
            ["EnhancedSync"] = new(true, true),
            ["FrameRateTarget"] = new(true, true, Value: 141),
        };
        var after = new Dictionary<string, GpuFeatureState>
        {
            ["Chill"] = new(true, false),                       // the driver turned it off with Anti-Lag; not put back
            ["Boost"] = new(true, false),
            ["EnhancedSync"] = new(true, null),                 // not read
            ["FrameRateTarget"] = new(true, true, Value: 60),   // the value moved
        };

        var gaps = GpuUndoGaps.Of(Record(GpuFeature.AntiLag, GpuChangeStatus.RevertIncomplete, new(true, false, 0), new(true, false, 0), before, after));

        Assert.Equal(
            [new GpuUndoGap("Chill", GpuUndoGapKind.Differs), new GpuUndoGap("EnhancedSync", GpuUndoGapKind.Unread), new GpuUndoGap(GpuUndoGaps.FrameRateTargetValue, GpuUndoGapKind.Differs)],
            gaps);
        Assert.Empty(GpuUndoGaps.Of(Record(GpuFeature.AntiLag, GpuChangeStatus.Reverted, new(true, false, 0), new(true, false, 0), before, before)));
        Assert.Empty(GpuUndoGaps.Of(Record(GpuFeature.AntiLag, GpuChangeStatus.Written, new(true, false, 0), null, before, null)));   // no undo read-back yet: nothing claimed
    }

    [Fact]
    public void Gaps_of_a_failed_read_back_say_unread_never_put_back()
    {
        var before = new Dictionary<string, GpuFeatureState> { ["AntiLag"] = new(true, false, 0), ["EnhancedSync"] = new(true, false) };

        var gaps = GpuUndoGaps.Of(Record(GpuFeature.FrameRateTarget, GpuChangeStatus.RevertIncomplete, new(true, false, Value: 141), null, before, null));

        Assert.Equal(
            [new GpuUndoGap("FrameRateTarget", GpuUndoGapKind.Unread), new GpuUndoGap("AntiLag", GpuUndoGapKind.Unread), new GpuUndoGap("EnhancedSync", GpuUndoGapKind.Unread)],
            gaps);

        var switchOnly = GpuUndoGaps.Of(Record(GpuFeature.FrameRateTarget, GpuChangeStatus.RevertIncomplete, new(true, true, Value: 141), new(true, true, Value: 90), [], []));
        Assert.Equal([new GpuUndoGap(GpuUndoGaps.FrameRateTargetValue, GpuUndoGapKind.Differs)], switchOnly);
    }
}
