using Mesura.Core.GpuControl;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Platform.Tests.Gpu;
using Mesura.Platform.Windows.Gpu;
using Mesura.Platform.Windows.Gpu.Adlx;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Gpu;
using Mesura.Setup.Windows.Windows;

namespace Mesura.Setup.Tests.Gpu;

/// <summary>
/// 1.0 F3 (F3-05), end to end on the window's route over the fake ADLX with the real ABI: the window dies while the command line writes an AMD Anti-Lag or frame-rate-target change, the driver has
/// moved settings beside the switch while the switch still reads as before, and the writer's record is left Written. Recovery (the real <see cref="RunRecovery"/>) keeps the change in the
/// interrupted run's record, marked; the engine's Undo (the real <see cref="WindowsConfigurator"/> with the real <see cref="WindowsWriter"/>, under a write lock of its own name) goes through
/// <see cref="GpuCommandLineRunner"/> to the command line's AMD undo, whose new session reads Chill, Boost, Enhanced Sync, the frame rate target and its value and decides. The command line is a
/// stand-in that does what <c>GpuCli</c> does, with the same reader and writer and the same printed words. Synthetic: no real GPU, no real driver write, never a hardware validation (HW-A1).
/// </summary>
[Collection("fake-adlx")]
public sealed class AmdLeftForUndoTests : IDisposable
{
    private const string RunId = "20261204T120000Z-windows-apply";
    private static readonly DateTimeOffset Started = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    private static readonly GpuRoleAssessment RadeonDesktop = GpuRoles.Assess(
        [new GpuAdapterFact("A", "AMD Radeon RX 9070 XT", 0x1002, 0x7550, 0xC0, Integrated: false, Hardware: true, "32.0.21025.1001", 16UL << 30)], null, ["A"]);

    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-amd-left-").FullName;
    private readonly SystemWriteLock _lock = new($@"Global\Mesura.Test.{Guid.NewGuid():N}");
    private readonly List<IReadOnlyList<string>> _asked = [];
    private long _tick;

    /// <summary>What the command line's driver does beside the switch when it dies (set per test); <c>null</c>: it doesn't die.</summary>
    private Action? _dies;

    public AmdLeftForUndoTests()
    {
        GpuCommandLineRunner.RunOverride = args => { _asked.Add(args); return Cli(args); };
        GpuRoleReader.ReadOverride = () => RadeonDesktop;
    }

    public void Dispose()
    {
        GpuCommandLineRunner.RunOverride = null;
        GpuRoleReader.ReadOverride = null;
        FakeAdlx.BeforeWrite = null;
        Directory.Delete(_dir, recursive: true);
    }

    private SetupStore Store => new(_dir, legacyRoot: null);

    private AmdGpuChanger Changer() =>
        new(Store, static () => FakeAdlx.EntryPoints(), () => Started.AddMilliseconds(++_tick), static () => RadeonDesktop);

    private static FakeGpu Gpu0 => FakeAdlx.Gpus[0];

    private static GpuChangeRecord Record(SetupStore store, string id) => GpuChangeRecord.FromJson(store.ReadGpuChange(id)!)!;

    /// <summary>A Radeon with Anti-Lag off and the group beside it on: Chill, Boost, Enhanced Sync, the frame rate target at 141 FPS.</summary>
    private static FakeGpu Radeon()
    {
        var gpu = new FakeGpu { Name = "AMD Radeon RX 9070 XT", DeviceId = "7550", AntiLagLevel = 0, FrtcFps = 141 };
        gpu.Features["antilag"] = new FakeFeature(Enabled: false);
        gpu.Features["chill"] = new FakeFeature(Enabled: true);
        gpu.Features["boost"] = new FakeFeature(Enabled: true);
        gpu.Features["enhancedsync"] = new FakeFeature(Enabled: true);
        gpu.Features["frtc"] = new FakeFeature(Enabled: true);
        return gpu;
    }

    private static void Set(string feature, bool on) => Gpu0.Features[feature] = Gpu0.Features[feature] with { Enabled = on };

    /// <summary>The window's process dying (it is not caught by anything on the way out, as a killed process isn't).</summary>
    private sealed class WindowDied : Exception
    {
        public WindowDied()
            : base("The window's process ended.")
        {
        }
    }

    /// <summary>What <c>mesura gpu amd ...</c> prints, from the same reader and writer.</summary>
    private (int Exit, string Text)? Cli(IReadOnlyList<string> args)
    {
        if (args is not ["gpu", "amd", ..])
        {
            return (2, "Usage");
        }

        switch (args.Skip(2).ToArray())
        {
            case ["--json"]:
                return (0, "Windows catalog: built-in.\n" + AmdCommandLine.ToJson(AmdGpuReader.Read(FakeAdlx.EntryPoints())));
            case ["set", "antilag", var word, "--gpu", var gpu, "--change", var changeId, "--apply"]:
                return Write(new AmdChange(GpuFeature.AntiLag, int.Parse(gpu, System.Globalization.CultureInfo.InvariantCulture), null, word == "on"), changeId);
            case ["undo", var id, "--apply"]:
                return (0, Print(Changer().Revert(id, apply: true)));
            default:
                return (2, "Usage");
        }
    }

    private (int Exit, string Text) Write(AmdChange change, string changeId)
    {
        if (_dies is not { } dies)
        {
            var outcome = Changer().Apply(change, changeId);
            return (outcome.Status is GpuChangeStatus.Failed or GpuChangeStatus.NotConfirmed ? 1 : 0, Print(outcome));
        }

        // The record as it stood when the driver was about to be touched, left as the crash leaves it; the driver's state as the crash leaves it; then the window dies.
        string? atWrite = null;
        FakeAdlx.BeforeWrite = () => atWrite ??= Store.ReadGpuChange(changeId);
        _ = Changer().Apply(change, changeId);
        FakeAdlx.BeforeWrite = null;
        Store.WriteGpuChange(changeId, atWrite!);
        dies();
        throw new WindowDied();
    }

    private static string Print(AmdChangeOutcome outcome) => outcome.Message + (outcome.Record is { } r ? $"\nChange {r.Id}: {r.Status}." : string.Empty);

    /// <summary>The window's reader of the GPU settings: the command line (the other settings aren't read by these steps).</summary>
    private sealed class WindowReader : ISystemReader
    {
        public int Build => 26200;

        public bool IsElevated => true;   // the driver's settings are machine-wide: the window is elevated for them (the command line's own write is the stand-in here)

        public UserContext User { get; } = new("S-1-5-21-1-1-1-1001", "PC-owner", "", ProcessIsUser: true);

        public bool? HasBattery => false;

        public bool? ModernStandby => false;

        public bool? PolicyEdition => true;

        public RegistryReading ReadRegistry(string hive, string path, string name) => throw new InvalidOperationException("not read in these steps");

        public ServiceReading ReadService(string name) => throw new InvalidOperationException("not read in these steps");

        public FeatureState ReadFeature(string name) => throw new InvalidOperationException("not read in these steps");

        public FeatureState ReadTask(string path) => throw new InvalidOperationException("not read in these steps");

        public PowerReading ReadPower() => throw new InvalidOperationException("not read in these steps");

        public uint? ReadPowerSetting(string scheme, string subgroup, string setting) => throw new InvalidOperationException("not read in these steps");

        public GpuFeatureReading? ReadGpuFeature(string vendor, string feature) => GpuCommandLineRunner.ReadFeature(vendor, feature);
    }

    private readonly WindowReader _reader = new();

    /// <summary>The window's writer: no AMD writer in this process (the command line writes), its records read from this test's folder, the lock of its own name.</summary>
    private WindowsWriter Writer() => new(_reader.User, null, static _ => true, _lock) { GpuRecords = () => Store };

    // 1.0.0 Stable: Anti-Lag is held back, so the engine would refuse it; these tests drive its writer through the engine on purpose (HeldBackWriterCheck, internal).
    private WindowsConfigurator Engine() => new(_reader, Writer(), WindowsCatalog.Default) { HeldBackWriterCheck = static _ => null };

    /// <summary>The engine's Anti-Lag apply on the window's route, killed while the command line writes: the journal entry is on disk, the writer's record says Written.</summary>
    private string CrashedAntiLagApply(Action driverAfterCrash)
    {
        FakeAdlx.Reset(Radeon());
        _dies = driverAfterCrash;
        var journal = new RunJournalFile(Store, RunId, "windows-apply", Started);

        IReadOnlyList<WindowsOpOutcome>? finished = null;
        var died = Xunit.Record.Exception(() => finished = Engine().Apply([WindowsCatalog.Full.ById("gpu.amd-anti-lag-on")!], TestContext.Current.CancellationToken, journal));
        Assert.True(died is WindowDied, died?.ToString() ?? $"no crash: {finished?.Single().Status}: {finished?.Single().Detail}");

        _dies = null;
        var id = Assert.Single(Store.ListGpuChanges());
        Assert.Equal(GpuChangeStatus.Written, Record(Store, id).Status);
        Assert.False(Gpu0.Features["antilag"].Enabled);   // the switch reads as before
        return id;
    }

    /// <summary>The driver took Anti-Lag's side effects and not the switch: Chill, Boost and Enhanced Sync off, the frame rate target off at 60.</summary>
    private static void GroupMoved()
    {
        Set("antilag", false);
        Set("chill", false);
        Set("boost", false);
        Set("enhancedsync", false);
        Set("frtc", false);
        Gpu0.FrtcFps = 60;
    }

    private RecoveryReport Recover() => RunRecovery.Recover(Store, Engine().Check, static (_, _) => false, () => Started.AddMinutes(5), _lock);

    private SetupRun Interrupted()
    {
        var recovered = Assert.Single(Recover().Recovered);
        Assert.NotNull(recovered.Record);
        var onDisk = SetupRun.FromJson(Store.ReadRunRecord(recovered.Record!.Id)!);   // kept in history, not only in memory
        Assert.Equal(recovered.Record.ToJson(), onDisk.ToJson());
        return onDisk;
    }

    private int _undoRuns;

    private WindowsOpOutcome Undo(SetupRun run, WindowsOpStatus? expected = null)
    {
        var outcome = Engine().Revert(run.WindowsSteps, new RunJournalFile(Store, $"20261204T13{++_undoRuns:D2}00Z-windows-revert", "windows-revert", Started.AddHours(1))).Single();
        Assert.True(expected is null || outcome.Status == expected, $"{outcome.Status}: {outcome.Detail}");
        return outcome;
    }

    private static void AssertGroupAsBefore()
    {
        Assert.False(Gpu0.Features["antilag"].Enabled);
        Assert.True(Gpu0.Features["chill"].Enabled);
        Assert.True(Gpu0.Features["boost"].Enabled);
        Assert.True(Gpu0.Features["enhancedsync"].Enabled);
        Assert.True(Gpu0.Features["frtc"].Enabled);
        Assert.Equal(141, Gpu0.FrtcFps);
    }

    // ---- recovery --------------------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_crash_while_the_write_ran_is_recovered_into_the_run_record_with_the_change_marked_and_undo_offered()
    {
        var id = CrashedAntiLagApply(GroupMoved);
        var recordBytes = Store.ReadGpuChange(id);
        var writes = FakeAdlx.Writes.Count;

        var report = Recover();

        var recovered = Assert.Single(report.Recovered);
        Assert.Equal(VendorSettlementOutcome.LeftForUndo, Assert.Single(recovered.Vendor!).Outcome);   // the writer's record is left as it is
        Assert.Equal(recordBytes, Store.ReadGpuChange(id));
        Assert.Equal(writes, FakeAdlx.Writes.Count);                                                    // recovery writes nothing to the driver
        var run = SetupRun.FromJson(Store.ReadRunRecord(recovered.Record!.Id)!);                         // kept in history, not only in memory
        var change = Assert.Single(run.WindowsSteps.SelectMany(s => s.Changes));
        Assert.Equal(id, change.Path);
        Assert.True(change.LeftForUndo);
        Assert.Contains(run.WindowsSteps, s => s.Changes.Count > 0);                                 // what Activity's Undo button is offered on (RunActions.CanUndo)
        Assert.Contains(RunJournal.LeftForUndoNote, run.WindowsSteps.Single().Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_crash_before_the_writer_kept_its_record_leaves_nothing_in_history()
    {
        FakeAdlx.Reset(Radeon());
        var journal = new RunJournalFile(Store, RunId, "windows-apply", Started);
        GpuCommandLineRunner.RunOverride = args => args is [_, _, "set", ..] ? throw new WindowDied() : Cli(args);

        Assert.Throws<WindowDied>(() => Engine().Apply([WindowsCatalog.Full.ById("gpu.amd-anti-lag-on")!], TestContext.Current.CancellationToken, journal));

        Assert.Empty(Store.ListGpuChanges());
        var recovered = Assert.Single(Recover().Recovered);
        Assert.Null(recovered.Record);                    // no record, so nothing can have reached the driver: dropped, as before F3-05
        Assert.Equal(1, recovered.Findings.NotMade);
        Assert.Empty(FakeAdlx.Writes);
    }

    // ---- undo from the run record --------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Undo_goes_through_the_command_line_and_a_new_session_confirms_the_whole_group()
    {
        var id = CrashedAntiLagApply(GroupMoved);
        var run = Interrupted();
        var before = FakeAdlx.Writes.Count;
        _asked.Clear();

        var undo = Undo(run);

        Assert.Equal(WindowsOpStatus.Reverted, undo.Status);
        Assert.Contains(_asked, a => a.SequenceEqual(["gpu", "amd", "undo", id, "--apply"]));   // the existing AMD undo, through GpuCommandLineRunner
        AssertGroupAsBefore();
        Assert.Contains("frtc.fps=141", FakeAdlx.Writes.Skip(before));
        Assert.DoesNotContain(FakeAdlx.Writes.Skip(before), w => w.StartsWith("antilag=", StringComparison.Ordinal));   // the switch already read as before: not written
        var record = Record(Store, id);
        Assert.Equal(GpuChangeStatus.Reverted, record.Status);
        Assert.Equal(["Chill", "Boost", "EnhancedSync", "FrameRateTarget"], record.RelatedAfter!.Keys);   // what the new session read
        Assert.Equal(141, record.RelatedAfter["FrameRateTarget"].Value);
        Assert.Empty(GpuUndoGaps.Of(record));
        Assert.False(Assert.Single(undo.Changes).LeftForUndo);
    }

    [Fact]
    public void A_second_undo_after_success_makes_no_driver_write_and_asks_no_command_line_to_write()
    {
        CrashedAntiLagApply(GroupMoved);
        var run = Interrupted();
        Assert.Equal(WindowsOpStatus.Reverted, Undo(run).Status);
        var writes = FakeAdlx.Writes.Count;
        _asked.Clear();

        var again = Undo(run);

        Assert.Equal(WindowsOpStatus.RevertSkipped, again.Status);
        Assert.Equal(writes, FakeAdlx.Writes.Count);
        Assert.DoesNotContain(_asked, a => a.Contains("undo"));
        Assert.Empty(again.Changes);
    }

    [Fact]
    public void A_driver_that_refuses_the_put_back_is_no_success_and_the_retry_finishes_it()
    {
        var id = CrashedAntiLagApply(GroupMoved);
        var run = Interrupted();
        Gpu0.Features["chill"] = Gpu0.Features["chill"] with { WriteResult = AdlxResult.Fail };   // the driver refuses Chill

        var refused = Undo(run);

        Assert.Equal(WindowsOpStatus.Failed, refused.Status);
        Assert.Empty(refused.Changes);                                    // nothing claimed as put back
        Assert.Contains("was not put back", refused.Detail, StringComparison.Ordinal);
        var record = Record(Store, id);
        Assert.Equal(GpuChangeStatus.RevertIncomplete, record.Status);
        Assert.Equal([new GpuUndoGap("Chill", GpuUndoGapKind.Differs)], GpuUndoGaps.Of(record));   // the window names exactly what is left
        Assert.Equal(141, Gpu0.FrtcFps);                                  // the rest of the group is back: a partial restore, said as such
        Assert.True(Gpu0.Features["boost"].Enabled);
        Assert.False(Gpu0.Features["chill"].Enabled);

        Gpu0.Features["chill"] = Gpu0.Features["chill"] with { WriteResult = AdlxResult.Ok };
        var retried = Undo(run);                                          // the interrupted run's record is unchanged, so its Undo is offered again

        Assert.Equal(WindowsOpStatus.Reverted, retried.Status);
        AssertGroupAsBefore();
        Assert.Equal(GpuChangeStatus.Reverted, Record(Store, id).Status);
    }

    [Fact]
    public void A_read_back_that_fails_is_no_success_and_names_what_was_not_read()
    {
        var id = CrashedAntiLagApply(GroupMoved);
        var run = Interrupted();
        Gpu0.Features["enhancedsync"] = Gpu0.Features["enhancedsync"] with { EnabledResult = AdlxResult.Fail };   // the new session can't read Enhanced Sync

        var undo = Undo(run);

        Assert.Equal(WindowsOpStatus.Failed, undo.Status);
        Assert.Empty(undo.Changes);
        var record = Record(Store, id);
        Assert.NotEqual(GpuChangeStatus.Reverted, record.Status);
        Assert.Contains(GpuUndoGaps.Of(record), g => g.Member == "EnhancedSync" && g.Kind == GpuUndoGapKind.Unread);
        Assert.DoesNotContain(GpuUndoGaps.Of(record), g => g.Kind == GpuUndoGapKind.Differs && g.Member != "EnhancedSync");

        Gpu0.Features["enhancedsync"] = Gpu0.Features["enhancedsync"] with { EnabledResult = AdlxResult.Ok };
        Assert.Equal(WindowsOpStatus.Reverted, Undo(run).Status);         // readable again: the retry confirms it
        AssertGroupAsBefore();
    }

    [Fact]
    public void When_nothing_beside_the_switch_moved_the_undo_confirms_it_with_no_driver_write()
    {
        var id = CrashedAntiLagApply(static () => { Set("antilag", false); Set("chill", true); });   // this driver turns Chill off with Anti-Lag; here nothing stays moved
        var run = Interrupted();
        var writes = FakeAdlx.Writes.Count;

        Assert.Equal(WindowsOpStatus.Reverted, Undo(run).Status);         // the new session read every member as before
        Assert.Equal(writes, FakeAdlx.Writes.Count);
        Assert.Equal(GpuChangeStatus.Reverted, Record(Store, id).Status);
        AssertGroupAsBefore();
    }

    // ---- the frame rate target -------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_frame_rate_target_write_a_crash_interrupted_is_kept_and_its_value_is_put_back()
    {
        FakeAdlx.Reset(Radeon());
        Set("frtc", false);
        Gpu0.FrtcFps = 120;
        const string id = "20261204T1200000000001Z-gpu-frameratetarget";
        new RunJournalFile(Store, RunId, "windows-apply", Started).Record("gpu.amd-frtc-vrr-cap", "AMD frame rate target", Activation.Immediate,
            new RecordedChange(ChangeKind.GpuFeature, "AMD Radeon RX 9070 XT: frame rate target", null, id, "amd frtc", null, "off", "on:141"));
        string? atWrite = null;
        FakeAdlx.BeforeWrite = () => atWrite ??= Store.ReadGpuChange(id);
        _ = Changer().Apply(new AmdChange(GpuFeature.FrameRateTarget, 0, null, true, 141), id);
        FakeAdlx.BeforeWrite = null;
        Store.WriteGpuChange(id, atWrite!);
        Set("frtc", false);                                               // the crash: the switch reads as before, the value was moved
        Assert.Equal(141, Gpu0.FrtcFps);

        var run = Interrupted();
        Assert.True(Assert.Single(run.WindowsSteps.SelectMany(s => s.Changes)).LeftForUndo);

        var undo = Undo(run);

        Assert.Equal(WindowsOpStatus.Reverted, undo.Status);
        Assert.Equal(120, Gpu0.FrtcFps);
        Assert.False(Gpu0.Features["frtc"].Enabled);
        Assert.Equal(GpuChangeStatus.Reverted, Record(Store, id).Status);
    }

    // ---- records from before 1.0 ---------------------------------------------------------------------------------------------------------------------------------

    private const string Legacy09Id = "20261104T120000123Z-gpu-antilag";

    /// <summary>0.6 to 0.9: Anti-Lag only, the writer's own id in milliseconds, Chill beside it, no frame rate target or Enhanced Sync in the record.</summary>
    private const string Legacy09Record = """
        {
          "Id": "20261104T120000123Z-gpu-antilag",
          "CreatedUtc": "2026-11-04T12:00:00.123+00:00",
          "Vendor": "AMD",
          "Feature": "AntiLag",
          "GpuName": "AMD Radeon RX 9070 XT",
          "GpuUniqueId": 2560,
          "DisplayName": null,
          "DisplayIndex": null,
          "Requested": true,
          "Before": { "Supported": true, "Enabled": false, "Level": 0, "Note": null },
          "RelatedBefore": { "Chill": { "Supported": true, "Enabled": true, "Level": null, "Note": null } },
          "Status": "Written",
          "Detail": "Recorded before the write.",
          "After": null,
          "RelatedAfter": null
        }
        """;

    [Fact]
    public void A_0_9_journal_recovered_by_1_0_gets_the_window_undo_and_its_record_puts_chill_back()
    {
        FakeAdlx.Reset(Radeon());
        Set("chill", false);                                              // what 0.9's interrupted write left beside the switch
        new RunJournalFile(Store, RunId, "windows-apply", Started).Record("gpu.amd-anti-lag-on", "Anti-Lag", Activation.Immediate,
            new RecordedChange(ChangeKind.GpuFeature, "AMD Radeon RX 9070 XT: Anti-Lag", null, Legacy09Id, "amd antilag", null, "off", "on"));
        Store.WriteGpuChange(Legacy09Id, Legacy09Record);

        var run = Interrupted();
        Assert.True(Assert.Single(run.WindowsSteps.SelectMany(s => s.Changes)).LeftForUndo);

        Undo(run, WindowsOpStatus.Reverted);

        Assert.True(Gpu0.Features["chill"].Enabled);
        Assert.Equal(["chill=True"], FakeAdlx.Writes);                    // only what its record covers; nothing it didn't record is touched
        Assert.Equal(GpuChangeStatus.Reverted, Record(Store, Legacy09Id).Status);
    }

    [Fact]
    public void An_orphaned_0_9_record_without_a_journal_stays_command_line_only()
    {
        FakeAdlx.Reset(Radeon());
        Store.WriteGpuChange(Legacy09Id, Legacy09Record);

        var report = Recover();

        Assert.Empty(report.Recovered);                                   // no journal names it: no history is searched or made up for it
        Assert.Empty(Store.ListRuns());
        Assert.Equal(Legacy09Record, Store.ReadGpuChange(Legacy09Id));
        Assert.Empty(FakeAdlx.Writes);
    }

    [Fact]
    public void A_0_9_run_record_in_history_undoes_as_before()
    {
        // The change recorded after the write (Applied in the writer's record), in a run record with no mark: the switch reads as before, so Undo leaves it, as in 0.9 and 1.0 P7.
        FakeAdlx.Reset(Radeon());
        var legacy = new RecordedChange(ChangeKind.GpuFeature, "AMD Radeon RX 9070 XT: Anti-Lag", null, Legacy09Id, "amd antilag", null, "off", "on");
        Store.WriteGpuChange(Legacy09Id, Legacy09Record.Replace("\"Written\"", "\"Applied\"", StringComparison.Ordinal));
        var step = new WindowsOpOutcome("gpu.amd-anti-lag-on", "Anti-Lag", WindowsOpStatus.Applied, "Applied.", Activation.Immediate, [legacy]);
        var run = SetupRun.Create("20261104T120000Z-windows-apply", "windows-apply", null, "s", "f", [], [], [step]);

        var undo = Undo(run);

        Assert.Equal(WindowsOpStatus.RevertSkipped, undo.Status);
        Assert.Empty(FakeAdlx.Writes);
        Assert.DoesNotContain(_asked, a => a.Contains("undo"));

        Set("antilag", true);                                             // in place: the ordinary undo, through the command line, as before
        Undo(run, WindowsOpStatus.Reverted);
        Assert.False(Gpu0.Features["antilag"].Enabled);
    }

    // ---- drift -------------------------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Drift_raises_no_finding_for_the_recovered_change_and_writes_nothing()
    {
        CrashedAntiLagApply(GroupMoved);
        var run = Interrupted();
        var writes = FakeAdlx.Writes.Count;

        var drift = Assert.Single(ChangeDriftModel.ForRun(run, _reader, WindowsCatalog.Default));

        Assert.Equal(DriftState.LeftForUndo, drift.State);
        Assert.Empty(DriftFindings.From([run], _reader, WindowsCatalog.Default));
        Assert.Equal(writes, FakeAdlx.Writes.Count);
        Assert.DoesNotContain(_asked, a => a.Contains("--apply") && a.Contains("undo"));
    }
}
