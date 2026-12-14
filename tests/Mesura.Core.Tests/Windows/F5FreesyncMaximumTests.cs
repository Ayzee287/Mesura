using Mesura.Core.GpuControl;
using Mesura.Core.Hardware;
using Mesura.Core.Profiles;
using Mesura.Core.Setup;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Windows;

/// <summary>
/// 1.0 F5-01, decision D2 = A (FreeSync is in Maximum), within OD-3 (policy 11) and OD-5/D1 (an AMD writer not validated on hardware stays held back). One place that pins the chosen
/// composition and walks what the brief asks of it: the entry and its conditions, how the planner treats the FreeSync, frame-rate-target and Windows parts of one run, journal-first write,
/// exact undo, recovery of an interrupted run, drift when its conditions stop holding, and that nothing of it reaches the product while its switch is off. In-memory Windows and a model of
/// the AMD driver only: model validation, never hardware validation (HW-A5 is still to run). Tests run with every switch off.
/// </summary>
public sealed class F5FreesyncMaximumTests
{
    private const string Id = "gpu.amd-freesync-on";

    private static GpuFeatureReading Amd(string? state, bool? supported = true, int? display = 0) =>
        new(GpuAvailability.Available, "AMD Radeon RX 9070 XT", 0, supported, null, null, null, GpuTarget.Gaming, null, state, display);

    /// <summary>One Radeon, one display at its highest refresh rate that supports FreeSync, with FreeSync off (the case the entry exists for).</summary>
    private static FakeWindows AmdPcFreesyncOff()
    {
        var pc = new FakeWindows
        {
            DisplaySync = SyncFixtures.Met(GpuRoles.AmdVendorId) with { Vrr = SyncFixtures.Vrr("AMD", (@"\\.\DISPLAY1", true, false)) },
        };
        pc.GpuValues["amd freesync"] = Amd("off");
        pc.GpuValues["amd frtc"] = Amd("off");
        pc.GpuValues["amd sam"] = Amd("off");
        return pc;
    }

    private static HardwareProfile Radeon() => new(
        new WindowsPlatform(26100, "Professional", "24H2", true), DeviceForm.Desktop, new PowerPlatform(false, false, true),
        new CpuProfile("Intel Core", CpuMaker.Intel, 8, 16, false), 32UL << 30,
        [new GpuProfile("AMD Radeon RX 9070 XT", GpuMaker.Amd, 0x1002, 1, "1.0", false)],
        [new DiskProfile("NVMe", StorageClass.Nvme, 1, true, Mesura.Core.Raw.BusKind.Nvme)],
        [new NetworkProfile("Ethernet", AdapterKind.Ethernet, "Realtek", true)]);

    /// <summary>Maximum planned with the held-back entries present, as it would be with the AMD switch on.</summary>
    private static ProfilePlan PlanFull(FakeWindows pc) =>
        ProfilePlanner.Plan(OptimizationProfiles.Full.ById("maximum-performance")!, WindowsCatalog.Full, Radeon(), pc,
            id => WindowsCatalog.Full.ById(id) is { } op ? WindowsEvaluator.Evaluate(op, pc) : null);

    private static WindowsOpOutcome Apply(FakeWindows pc, IChangeJournal? journal = null) =>
        HeldBackEngine.Unguarded(pc, pc).Apply([WindowsCatalog.Full.ById(Id)!], TestContext.Current.CancellationToken, journal ?? new MemoryJournal()).Single();

    // Composition: D2 = A.

    [Fact]
    public void Option_a_freesync_is_a_default_entry_of_maximum_for_a_radeon_only_with_its_cost_shown_and_not_in_reference()
    {
        var entry = Assert.Single(OptimizationProfiles.Full.ById("maximum-performance")!.Entries, e => e.OperationId == Id);
        Assert.Equal(EntryRole.Default, entry.Role);                // A: in Maximum by default (B would be optional, C absent)
        Assert.Equal("amd", entry.When!.Gpu);
        Assert.True(entry.SideEffects);

        foreach (var id in new[] { "recommended-gaming", "reference-performance", "reference-privacy", "reference-convenience" })
        {
            if (OptimizationProfiles.Full.ById(id) is { } profile)
            {
                Assert.DoesNotContain(profile.Entries, e => e.OperationId == Id); // Reference is unchanged (policy 11 §2)
            }
        }
    }

    [Fact]
    public void The_operation_turns_freesync_on_and_nothing_else_under_od3s_display_conditions()
    {
        var op = WindowsCatalog.Full.ById(Id)!;

        var setting = Assert.Single(op.GpuSettings);
        Assert.Equal(("amd", "freesync", true), (setting.Vendor, setting.Feature, setting.Enabled));
        Assert.Null(setting.Value);                                 // no range, no refresh value: only on
        Assert.False(setting.Computed);
        Assert.Equal([DeviceRequirement.SingleDisplay, DeviceRequirement.DisplayOnGamingGpu], op.Requirements);
        Assert.Empty(op.Registry);
    }

    // OD-3 in one run: FreeSync off at planning means the frame rate target and the Windows switch wait for the next run.

    [Fact]
    public void With_freesync_off_maximum_plans_freesync_and_leaves_the_frame_rate_target_and_the_windows_switch_for_a_later_run()
    {
        var plan = PlanFull(AmdPcFreesyncOff());

        Assert.True(plan.Entry(Id)!.Included);
        Assert.False(plan.Entry("gpu.amd-frtc-vrr-cap")!.Included);   // "VRR available but off": the set isn't planned in this run (policy 11 §3)
        Assert.False(plan.Entry("display.windows-vrr-on")!.Included); // its condition is a display with variable refresh on, read before the run
        Assert.DoesNotContain(plan.Entries, e => e.OperationId.StartsWith("gpu.nvidia-", StringComparison.Ordinal) && e.Included);
    }

    [Fact]
    public void With_freesync_already_on_nothing_is_written_for_it()
    {
        var pc = AmdPcFreesyncOff();
        pc.GpuValues["amd freesync"] = Amd("on");

        Assert.False(PlanFull(pc).Entry(Id)!.Included);
        Assert.Equal(WindowsOpStatus.AlreadyApplied, Apply(pc).Status);
        Assert.Empty(pc.GpuRequests);
    }

    public static TheoryData<string> Unmet() => ["two-displays", "display-on-other-gpu", "displays-unread", "not-supported"];

    [Theory]
    [MemberData(nameof(Unmet))]
    public void Freesync_is_never_planned_or_written_when_a_condition_of_maximum_does_not_hold(string condition)
    {
        var pc = AmdPcFreesyncOff();
        switch (condition)
        {
            case "two-displays": pc.DisplaySync = pc.DisplaySync! with { Displays = [SyncFixtures.Display(), SyncFixtures.Display(output: @"\\.\DISPLAY2")] }; break;
            case "display-on-other-gpu": pc.DisplaySync = pc.DisplaySync! with { Displays = [SyncFixtures.Display(luid: SyncFixtures.OtherLuid)] }; break;
            case "displays-unread": pc.DisplaySync = pc.DisplaySync! with { Displays = null, DisplaysProblem = "unread" }; break;
            case "not-supported": pc.GpuValues["amd freesync"] = Amd("off", supported: false); break; // also a monitor whose own menu has FreeSync off
        }

        Assert.False(PlanFull(pc).Entry(Id)!.Included, condition);
        Assert.NotEqual(WindowsOpStatus.Applied, Apply(pc).Status);
        Assert.Empty(pc.GpuRequests);                                // the conditions are read again at the write
    }

    // The write, its undo, an interrupted run and drift.

    [Fact]
    public void The_change_is_on_disk_before_the_write_and_an_interrupted_run_keeps_it_only_if_the_pc_shows_it()
    {
        var pc = AmdPcFreesyncOff();
        pc.CrashAtWrite = 1;
        var journal = new MemoryJournal();

        Assert.Throws<SimulatedCrash>(() => Apply(pc, journal));

        var entry = Assert.Single(RunJournal.Parse(journal.Text)!.Entries);
        Assert.Equal(("amd freesync", "off", "on"), (entry.Change.Name, entry.Change.Before, entry.Change.After));
        var engine = HeldBackEngine.Unguarded(pc, pc);
        Assert.Equal(ChangeState.NotMade, engine.Check(entry.Change));
        Assert.Null(RunJournal.Recover(RunJournal.Parse(journal.Text)!, engine.Check, null, "2026-12-05T10:00:00.0000000Z", out _)?.WindowsSteps.SingleOrDefault(s => s.Changes.Count > 0));

        pc.GpuValues["amd freesync"] = Amd("on");                    // had the driver taken it before the process died
        Assert.Equal(ChangeState.InPlace, engine.Check(entry.Change));
        var run = RunJournal.Recover(RunJournal.Parse(journal.Text)!, engine.Check, null, "2026-12-05T10:00:00.0000000Z", out _);
        Assert.Equal("amd freesync", Assert.Single(Assert.Single(run!.WindowsSteps).Changes).Name);
    }

    [Fact]
    public void It_is_written_for_the_one_display_and_undo_puts_freesync_back_off()
    {
        var pc = AmdPcFreesyncOff();

        var outcome = Apply(pc);

        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        var request = Assert.Single(pc.GpuRequests);
        Assert.Equal(("amd", "freesync", 0, true), (request.Vendor, request.Feature, request.DisplayIndex, request.Enabled));
        Assert.Equal(("off", "on"), (outcome.Changes.Single().Before, outcome.Changes.Single().After));

        var reverted = HeldBackEngine.Unguarded(pc, pc, WindowsCatalog.Default).Revert([outcome], new MemoryJournal()).Single();
        Assert.Equal(WindowsOpStatus.Reverted, reverted.Status);    // a held-back operation's record still undoes
        Assert.Equal("off", pc.GpuValues["amd freesync"].State);
    }

    [Fact]
    public void A_second_display_after_the_change_is_a_broken_condition_and_nothing_is_written_by_reading_it()
    {
        var pc = AmdPcFreesyncOff();
        var outcome = Apply(pc);
        var run = SetupRun.Create("20261205T100000Z-windows-apply", "windows-apply", null, "s", "f", [], [], [outcome]);
        pc.DisplaySync = pc.DisplaySync! with { Displays = [SyncFixtures.Display(), SyncFixtures.Display(output: @"\\.\DISPLAY2")] };
        var writes = pc.WriteCalls;

        var drift = Assert.Single(ChangeDriftModel.ForRun(run, pc, WindowsCatalog.Default));

        Assert.Contains(drift.Broken, c => c.Code == ChangeDrift.ConditionSingleDisplay);
        Assert.Equal(writes, pc.WriteCalls);
    }

    // OD-5 and D1: the writer is not validated on hardware, so the product does not offer it.

    [Fact]
    public void With_its_switch_off_freesync_reaches_no_level_no_list_and_no_graphics_page_and_is_not_called_validated()
    {
        Assert.True(WindowsCatalog.IsHeldBack(Id));
        Assert.Null(WindowsCatalog.Default.ById(Id));
        Assert.DoesNotContain(OptimizationProfiles.Default.ById("maximum-performance")!.Entries, e => e.OperationId == Id);
        Assert.DoesNotContain(GraphicsFunctions.Offered(WindowsCatalog.Full, WindowsCatalog.IsHeldBack), o => o.Id == Id);

        var pc = AmdPcFreesyncOff();
        var plan = ProfilePlanner.Plan(OptimizationProfiles.Default.ById("maximum-performance")!, WindowsCatalog.Default, Radeon(), pc,
            id => WindowsCatalog.Default.ById(id) is { } op ? WindowsEvaluator.Evaluate(op, pc) : null);
        Assert.Null(plan.Entry(Id));
        Assert.DoesNotContain(Id, plan.OperationIds);

        var validation = GraphicsValidation.For(Id)!;
        Assert.Equal((ValidationStatus.ModelVerified, "HW-A5"), (validation.Status, validation.Procedure));
        Assert.False(GraphicsValidation.Releasable(Id));
        Assert.Contains("held back until HW-A5", GraphicsValidation.Sentence(Id), StringComparison.Ordinal);
    }
}
